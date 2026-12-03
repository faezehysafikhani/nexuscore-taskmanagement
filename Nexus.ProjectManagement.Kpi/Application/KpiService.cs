using Nexus.ProjectManagement.Deliverables.Application;
using Nexus.ProjectManagement.Kpi.Application.Dtos;
using Nexus.ProjectManagement.Kpi.Domain;
using Nexus.ProjectManagement.Kpi.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Kpi.Application;

public sealed class KpiService(
    IKpiRepository repository,
    IDeliverableRepository deliverableRepository,
    IKpiUnitOfWork unitOfWork,
    IScopedPermissionAuthorizer? permissions = null) : IKpiService
{
    public async Task<Result<IReadOnlyList<KpiDefinitionDto>>> ListByProjectAsync(Guid projectId, Guid? deliverableId, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, projectId, KpiPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<KpiDefinitionDto>>(notAllowed);
        }

        var kpis = await repository.ListByProjectAsync(projectId, deliverableId, cancellationToken);
        return Result.Success<IReadOnlyList<KpiDefinitionDto>>(kpis.Select(ToDto).ToList());
    }

    public async Task<Result<KpiDefinitionDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var kpi = await repository.GetByIdAsync(id, cancellationToken);
        if (kpi is null)
        {
            return Result.Failure<KpiDefinitionDto>(Error.NotFound("KPI not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, kpi.ProjectId, KpiPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<KpiDefinitionDto>(notAllowed);
        }

        return Result.Success(ToDto(kpi));
    }

    public async Task<Result<KpiDefinitionDto>> CreateAsync(CreateKpiDefinitionRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, KpiPermissions.Create, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<KpiDefinitionDto>(notAllowed);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<KpiDefinitionDto>(Error.Validation("Description is required."));
        }

        // The permission was asked in request.ProjectId, so the deliverable must be that project's own: otherwise a KPI could be hung on
        // another project's deliverable, one the person may not even see.
        if (await deliverableRepository.GetByIdAsync(request.DeliverableId, cancellationToken) is not { } deliverable
            || deliverable.ProjectId != request.ProjectId)
        {
            return Result.Failure<KpiDefinitionDto>(Error.Validation("Deliverable was not found."));
        }

        var kpi = new KpiDefinition(Guid.NewGuid(), request.TenantId, request.ProjectId, request.DeliverableId, request.Type, request.Description);
        kpi.UpdateDetails(request.Description, request.Formula, request.TargetValue);

        await repository.AddAsync(kpi, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(kpi));
    }

    public async Task<Result<KpiDefinitionDto>> UpdateAsync(Guid id, UpdateKpiDefinitionRequest request, CancellationToken cancellationToken)
    {
        var kpi = await repository.GetByIdAsync(id, cancellationToken);
        if (kpi is null)
        {
            return Result.Failure<KpiDefinitionDto>(Error.NotFound("KPI not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, kpi.ProjectId, KpiPermissions.Edit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<KpiDefinitionDto>(notAllowed);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<KpiDefinitionDto>(Error.Validation("Description is required."));
        }

        kpi.UpdateDetails(request.Description, request.Formula, request.TargetValue);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(kpi));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var kpi = await repository.GetByIdAsync(id, cancellationToken);
        if (kpi is null)
        {
            return Result.Failure(Error.NotFound("KPI not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, kpi.ProjectId, KpiPermissions.Delete, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        await repository.RemoveAsync(kpi, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static KpiDefinitionDto ToDto(KpiDefinition kpi) => new(
        kpi.Id, kpi.TenantId, kpi.ProjectId, kpi.DeliverableId, kpi.Type, kpi.Description, kpi.Formula, kpi.TargetValue);
}
