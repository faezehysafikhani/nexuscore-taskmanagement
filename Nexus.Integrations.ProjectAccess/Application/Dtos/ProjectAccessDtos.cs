namespace Nexus.Integrations.ProjectAccess.Application.Dtos;

/// <param name="AppliesToResponsible">The responsible-for-the-item role has a cell for this permission.</param>
public sealed record ProjectPermissionInfoDto(string Name, string Module, string Description, bool AppliesToResponsible = false);

/// <param name="IsCustomized">False while the tenant still follows the built-in defaults; true once its template was edited.</param>
public sealed record RoleTemplateDto(string Key, string Title, IReadOnlyList<string> PermissionNames, bool IsCustomized);

public sealed record ProjectAccessTemplatesDto(IReadOnlyList<ProjectPermissionInfoDto> Permissions, IReadOnlyList<RoleTemplateDto> Roles);

public sealed record SetRoleTemplateRequest(IReadOnlyList<string> PermissionNames);

/// <param name="Granted">What the role may do in this project now.</param>
/// <param name="TemplateGranted">What the default says.</param>
/// <param name="Overridden">True when this project differs from the default (<c>Granted != TemplateGranted</c>).</param>
public sealed record PermissionCellDto(string Name, bool Granted, bool TemplateGranted, bool Overridden);

public sealed record ProjectRoleAccessDto(string Key, string Title, IReadOnlyList<PermissionCellDto> Permissions, int OverrideCount);

public sealed record ProjectAccessMatrixDto(Guid ProjectId, IReadOnlyList<ProjectPermissionInfoDto> Permissions, IReadOnlyList<ProjectRoleAccessDto> Roles);

public sealed record RoleOverrideCell(string PermissionName, bool Granted);

/// <summary>
/// The whole set of cells where this project should differ from the role's default. Cells not listed follow the default, and a
/// listed cell equal to the default is dropped, so only real differences are stored.
/// </summary>
public sealed record SetRoleOverridesRequest(IReadOnlyList<RoleOverrideCell> Cells);
