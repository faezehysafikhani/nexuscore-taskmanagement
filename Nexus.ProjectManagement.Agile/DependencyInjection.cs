using Nexus.ProjectManagement.Core.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nexus.ProjectManagement.Agile.Application;
using Nexus.ProjectManagement.Agile.Application.Dtos;
using Nexus.ProjectManagement.Agile.Application.EventHandlers;
using Nexus.ProjectManagement.Agile.Application.Validators;
using Nexus.ProjectManagement.Agile.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Domain;

namespace Nexus.ProjectManagement.Agile;

public static class DependencyInjection
{
    /// <summary>Requires AddProjectManagementCore(). Optional: AddWorkflowApplication() and
    /// any IAgileTaskGenerator. Agile Planning has no reference to Waterfall Planning and
    /// is never required to run it - the two are independent siblings under Core.</summary>
    public static IServiceCollection AddAgilePlanning(this IServiceCollection services)
    {
        
        services.AddScoped<NexusCore.Application.Approvals.IApprovalSubjectLocator, AgileSubjectLocator>();
        services.AddScoped<IProjectDeletionParticipant, AgileProjectDeletionParticipant>();services.AddScoped<IAgileTaskService, AgileTaskService>();
        services.AddScoped<ISprintService, SprintService>();
        services.AddScoped<IAgileBoardService, AgileBoardService>();
        services.AddScoped<ISprintChartService, SprintChartService>();
        services.AddScoped<IAgileChecklistService, AgileChecklistService>();
        services.AddScoped<IAgileTaskStatusSubmissionService, AgileTaskStatusSubmissionService>();
        services.AddScoped<Nexus.ProjectManagement.Core.Application.IProjectProgressSource, AgileProjectProgressSource>();
        services.AddScoped<Nexus.ProjectManagement.Core.Application.ITaskCenterCountSource, AgileTaskCenterCountSource>();
        services.AddScoped<SprintTracker>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IValidator<CreateAgileTaskRequest>, CreateAgileTaskRequestValidator>();
        services.AddScoped<IValidator<UpdateAgileTaskRequest>, UpdateAgileTaskRequestValidator>();
        services.AddScoped<IValidator<SetStoryPointsRequest>, SetStoryPointsRequestValidator>();
        services.AddScoped<IValidator<CreateSprintRequest>, CreateSprintRequestValidator>();
        services.AddScoped<IValidator<UpdateSprintRequest>, UpdateSprintRequestValidator>();
        services.AddScoped<IValidator<CreateChecklistItemRequest>, CreateChecklistItemRequestValidator>();
        services.AddScoped<IValidator<UpdateChecklistItemRequest>, UpdateChecklistItemRequestValidator>();
        services.AddSingleton<IPermissionCatalog, AgilePermissionCatalog>();

        services.AddScoped<IDomainEventHandler<ApprovalGranted>, AgileTaskApprovalGrantedHandler>();
        services.AddScoped<IDomainEventHandler<ApprovalRejected>, AgileTaskApprovalRejectedHandler>();
        services.AddScoped<IDomainEventHandler<ApprovalGranted>, AgileTaskStatusApprovalGrantedHandler>();
        services.AddScoped<IDomainEventHandler<ApprovalRejected>, AgileTaskStatusApprovalRejectedHandler>();

        services.AddAuthorization(options =>
        {
            foreach (var permission in AgilePermissions.All)
            {
                options.AddPolicy(permission.Name, policy =>
                    policy.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission.Name)));
            }
        });

        return services;
    }
}
