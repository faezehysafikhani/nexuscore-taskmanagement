using Nexus.Integrations.ProjectAccess.Application.Dtos;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.ProjectAccess.Application;

public interface IProjectAccessService
{
    /// <summary>The per-project permissions and each role's default template, for the signed-in user's tenant.</summary>
    Task<Result<ProjectAccessTemplatesDto>> GetTemplatesAsync(CancellationToken cancellationToken);

    Task<Result<RoleTemplateDto>> SetTemplateAsync(string roleKey, SetRoleTemplateRequest request, CancellationToken cancellationToken);

    /// <summary>What each role may do in the project, and where the project differs from the default.</summary>
    Task<Result<ProjectAccessMatrixDto>> GetProjectAsync(Guid projectId, CancellationToken cancellationToken);

    Task<Result<ProjectRoleAccessDto>> SetOverridesAsync(Guid projectId, string roleKey, SetRoleOverridesRequest request, CancellationToken cancellationToken);

    /// <summary>Back to the default for one role, or for every role when <paramref name="roleKey"/> is null.</summary>
    Task<Result> ResetOverridesAsync(Guid projectId, string? roleKey, CancellationToken cancellationToken);

    /// <summary>The per-project permissions the signed-in user holds in the project (for the UI to show or hide actions).</summary>
    Task<Result<IReadOnlyList<string>>> GetMyPermissionsAsync(Guid projectId, CancellationToken cancellationToken);
}
