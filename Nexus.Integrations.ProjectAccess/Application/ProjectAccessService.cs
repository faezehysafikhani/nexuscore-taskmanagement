using Nexus.Integrations.ProjectAccess.Application.Dtos;
using Nexus.Integrations.ProjectAccess.Domain;
using Nexus.Integrations.ProjectAccess.Permissions;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>
/// Reads and changes what each project role may do: the tenant's default templates, and where one project differs.
/// The templates are guarded by an endpoint policy (an organization-wide permission). A project's matrix is guarded here, by the
/// per-project permissions, so a project's owner and manager (who hold them by default) manage their own project.
/// A template becomes the tenant's own, stored in full, the first time it is edited; until then it follows the built-in defaults.
/// </summary>
public sealed class ProjectAccessService(
    IProjectAccessRepository repository,
    IProjectAccessUnitOfWork unitOfWork,
    IProjectRepository projects,
    ProjectScopedPermissions scoped,
    ProjectPermissionResolver resolver,
    ICurrentUserContext currentUser) : IProjectAccessService
{
    public async Task<Result<ProjectAccessTemplatesDto>> GetTemplatesAsync(CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<ProjectAccessTemplatesDto>(ProjectAccessErrors.NoTenant);
        }

        var stored = await repository.ListRolesAsync(tenantId, cancellationToken);
        var roles = ProjectRoleKeys.All.Select(key => ToTemplateDto(key, stored)).ToList();
        return Result.Success(new ProjectAccessTemplatesDto(PermissionInfos(), roles));
    }

    public async Task<Result<RoleTemplateDto>> SetTemplateAsync(string roleKey, SetRoleTemplateRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<RoleTemplateDto>(ProjectAccessErrors.NoTenant);
        }

        if (!ProjectRoleKeys.IsKnown(roleKey))
        {
            return Result.Failure<RoleTemplateDto>(ProjectAccessErrors.UnknownRole);
        }

        var notPerProject = request.PermissionNames.Where(name => !scoped.NamesFor(roleKey).Contains(name)).Distinct().ToList();
        if (notPerProject.Count > 0)
        {
            return Result.Failure<RoleTemplateDto>(ProjectAccessErrors.NotPerProject(notPerProject));
        }

        var stored = await EnsureRolesAsync(tenantId, cancellationToken);
        stored.Single(role => role.Key == roleKey).SetPermissions(request.PermissionNames);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(ToTemplateDto(roleKey, stored));
    }

    public async Task<Result<ProjectAccessMatrixDto>> GetProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await FindProjectAsync(projectId, cancellationToken);
        if (project is null)
        {
            return Result.Failure<ProjectAccessMatrixDto>(ProjectAccessErrors.ProjectNotFound);
        }

        if (!await resolver.HasAsync(projectId, ProjectAccessPermissions.View, cancellationToken)
            && !await resolver.HasAsync(projectId, ProjectAccessPermissions.ManageProject, cancellationToken))
        {
            return Result.Failure<ProjectAccessMatrixDto>(ProjectAccessErrors.NotAllowed);
        }

        var stored = await repository.ListRolesAsync(project.TenantId, cancellationToken);
        var overrides = await repository.ListOverridesAsync(projectId, cancellationToken);
        var roles = ProjectRoleKeys.All.Select(key => ToRoleAccessDto(key, stored, overrides)).ToList();
        return Result.Success(new ProjectAccessMatrixDto(projectId, PermissionInfos(), roles));
    }

    public async Task<Result<ProjectRoleAccessDto>> SetOverridesAsync(Guid projectId, string roleKey, SetRoleOverridesRequest request, CancellationToken cancellationToken)
    {
        if (!ProjectRoleKeys.IsKnown(roleKey))
        {
            return Result.Failure<ProjectRoleAccessDto>(ProjectAccessErrors.UnknownRole);
        }

        var project = await FindProjectAsync(projectId, cancellationToken);
        if (project is null)
        {
            return Result.Failure<ProjectRoleAccessDto>(ProjectAccessErrors.ProjectNotFound);
        }

        if (!await resolver.HasAsync(projectId, ProjectAccessPermissions.ManageProject, cancellationToken))
        {
            return Result.Failure<ProjectRoleAccessDto>(ProjectAccessErrors.NotAllowed);
        }

        var notPerProject = request.Cells.Select(cell => cell.PermissionName).Where(name => !scoped.NamesFor(roleKey).Contains(name)).Distinct().ToList();
        if (notPerProject.Count > 0)
        {
            return Result.Failure<ProjectRoleAccessDto>(ProjectAccessErrors.NotPerProject(notPerProject));
        }

        var stored = await EnsureRolesAsync(project.TenantId, cancellationToken);
        var role = stored.Single(candidate => candidate.Key == roleKey);
        var template = ProjectRoleTemplates.PermissionsOf(roleKey, stored, scoped);

        // Only real differences are kept; the last cell for a permission wins.
        var wanted = request.Cells
            .GroupBy(cell => cell.PermissionName, StringComparer.Ordinal)
            .Select(group => group.Last())
            .Where(cell => cell.Granted != template.Contains(cell.PermissionName))
            .ToDictionary(cell => cell.PermissionName, cell => cell.Granted, StringComparer.Ordinal);

        var current = (await repository.ListOverridesAsync(projectId, cancellationToken)).Where(row => row.RoleId == role.Id).ToList();
        repository.RemoveOverrides(current.Where(row => !wanted.ContainsKey(row.PermissionName)));
        foreach (var row in current.Where(row => wanted.ContainsKey(row.PermissionName)))
        {
            row.SetGranted(wanted[row.PermissionName]);
        }

        var held = current.Select(row => row.PermissionName).ToHashSet(StringComparer.Ordinal);
        await repository.AddOverridesAsync(
            wanted.Where(pair => !held.Contains(pair.Key))
                .Select(pair => new ProjectRoleOverride(Guid.NewGuid(), project.TenantId, projectId, role.Id, pair.Key, pair.Value)),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var overrides = await repository.ListOverridesAsync(projectId, cancellationToken);
        return Result.Success(ToRoleAccessDto(roleKey, stored, overrides));
    }

    public async Task<Result> ResetOverridesAsync(Guid projectId, string? roleKey, CancellationToken cancellationToken)
    {
        if (roleKey is not null && !ProjectRoleKeys.IsKnown(roleKey))
        {
            return Result.Failure(ProjectAccessErrors.UnknownRole);
        }

        var project = await FindProjectAsync(projectId, cancellationToken);
        if (project is null)
        {
            return Result.Failure(ProjectAccessErrors.ProjectNotFound);
        }

        if (!await resolver.HasAsync(projectId, ProjectAccessPermissions.ManageProject, cancellationToken))
        {
            return Result.Failure(ProjectAccessErrors.NotAllowed);
        }

        var stored = await repository.ListRolesAsync(project.TenantId, cancellationToken);
        var roleId = roleKey is null ? (Guid?)null : stored.FirstOrDefault(role => role.Key == roleKey)?.Id;
        var rows = (await repository.ListOverridesAsync(projectId, cancellationToken))
            .Where(row => roleKey is null || row.RoleId == roleId);
        repository.RemoveOverrides(rows);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<string>>> GetMyPermissionsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await FindProjectAsync(projectId, cancellationToken) is null)
        {
            return Result.Failure<IReadOnlyList<string>>(ProjectAccessErrors.ProjectNotFound);
        }

        var held = await resolver.ListAsync(projectId, cancellationToken);
        return Result.Success<IReadOnlyList<string>>(held.Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>A project of the signed-in user's own tenant, or null (another tenant's project is simply not found).</summary>
    private async Task<Project?> FindProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        return project is not null && currentUser.TenantId == project.TenantId ? project : null;
    }

    /// <summary>The tenant's stored roles, adding (not yet saving) any that are missing with the built-in defaults as their template.</summary>
    private async Task<IReadOnlyList<ProjectRoleDefinition>> EnsureRolesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var stored = (await repository.ListRolesAsync(tenantId, cancellationToken)).ToList();
        var missing = ProjectRoleKeys.All.Where(key => stored.All(role => role.Key != key))
            .Select(key => new ProjectRoleDefinition(Guid.NewGuid(), tenantId, key, ProjectRoleKeys.TitleOf(key), ProjectRoleKeys.OrderOf(key), scoped.DefaultsFor(key)))
            .ToList();

        if (missing.Count > 0)
        {
            await repository.AddRolesAsync(missing, cancellationToken);
            stored.AddRange(missing);
        }

        return stored;
    }

    private List<ProjectPermissionInfoDto> PermissionInfos() =>
        scoped.All.Select(definition => new ProjectPermissionInfoDto(definition.Name, definition.Module, definition.Description, definition.AppliesToItemResponsible)).ToList();

    private RoleTemplateDto ToTemplateDto(string roleKey, IReadOnlyList<ProjectRoleDefinition> stored) =>
        new(roleKey, ProjectRoleKeys.TitleOf(roleKey),
            ProjectRoleTemplates.PermissionsOf(roleKey, stored, scoped).Order(StringComparer.Ordinal).ToList(),
            stored.Any(role => role.Key == roleKey));

    private ProjectRoleAccessDto ToRoleAccessDto(string roleKey, IReadOnlyList<ProjectRoleDefinition> stored, IReadOnlyList<ProjectRoleOverride> overrides)
    {
        var template = ProjectRoleTemplates.PermissionsOf(roleKey, stored, scoped);
        var roleId = stored.FirstOrDefault(role => role.Key == roleKey)?.Id;
        var differences = roleId is null
            ? new Dictionary<string, bool>(StringComparer.Ordinal)
            : overrides.Where(row => row.RoleId == roleId).ToDictionary(row => row.PermissionName, row => row.IsGranted, StringComparer.Ordinal);

        var cells = scoped.All.Where(definition => scoped.NamesFor(roleKey).Contains(definition.Name)).Select(definition =>
        {
            var inTemplate = template.Contains(definition.Name);
            var granted = differences.TryGetValue(definition.Name, out var overridden) ? overridden : inTemplate;
            return new PermissionCellDto(definition.Name, granted, inTemplate, granted != inTemplate);
        }).ToList();

        return new ProjectRoleAccessDto(roleKey, ProjectRoleKeys.TitleOf(roleKey), cells, cells.Count(cell => cell.Overridden));
    }
}
