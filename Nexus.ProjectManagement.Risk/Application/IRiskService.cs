using Nexus.ProjectManagement.RiskManagement.Application.Dtos;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.RiskManagement.Application;

public interface IRiskService
{
    Task<Result<IReadOnlyList<RiskDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken);
    /// <summary>The risks of several projects in one call.</summary>
    Task<Result<IReadOnlyList<RiskDto>>> ListForProjectsAsync(ListRisksForProjectsRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Moves a risk's response along (Planning, InProgress, OnHold, Completed). Only an approved risk has a response to report on.</summary>
    Task<Result<RiskDto>> ChangeResponseStatusAsync(Guid id, ChangeRiskResponseStatusRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>
    /// Moves a risk's response along for a report that was already allowed: made by someone permitted to report it, or verified by its
    /// approver. Unlike <see cref="ChangeResponseStatusAsync"/> it does not ask for the per-project edit permission again, because
    /// neither of them need hold it (the approver is not necessarily in the project at all).
    /// </summary>
    Task<Result<RiskDto>> ApplyVerifiedResponseStatusAsync(Guid id, ChangeRiskResponseStatusRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<Result<RiskSettingsDto>> GetSettingsAsync(Guid projectId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<Result<IReadOnlyList<RiskSettingsDto>>> GetSettingsForProjectsAsync(RiskSettingsForProjectsRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<Result<RiskSettingsDto>> SaveSettingsAsync(SaveRiskSettingsRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<Result<RiskMatrixDto>> GetMatrixAsync(Guid projectId, CancellationToken cancellationToken);
    Task<Result<RiskDto>> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<Result<RiskDto>> CreateAsync(CreateRiskRequest request, CancellationToken cancellationToken);
    Task<Result<RiskDto>> UpdateAsync(Guid id, UpdateRiskRequest request, CancellationToken cancellationToken);
    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task<Result<RiskDto>> SubmitForApprovalAsync(Guid id, CancellationToken cancellationToken);
}
