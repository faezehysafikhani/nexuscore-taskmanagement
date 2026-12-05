using Microsoft.Extensions.DependencyInjection;
using NexusCore.Application.Identity.Permissions;

namespace NexusCore.Application.Editions;

/// <summary>
/// Permissions of the commercial edition's management views. They are defined (and seeded into the permission list) only by a host
/// that calls <see cref="CommercialPermissionsExtensions.AddCommercialPermissions"/>: the commercial host. Other hosts never see them.
/// A view needs its own permission as well as Tasks.View, so being an employee is not enough to open it.
/// </summary>
public static class CommercialPermissions
{
    public const string ViewDashboard = "Insights.ViewDashboard";
    public const string ViewTeamCapacity = "TeamCapacity.View";
    public const string ViewTeamPerformance = "TeamPerformance.View";
    public const string ViewTeamAttention = "TeamAttention.View";

    /// <summary>Ours, the seller's: the plan catalogue, every organization's orders and giving an organization a plan. Not for a customer's administrator.</summary>
    public const string ManagePlans = "Plans.Manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(ViewDashboard, "CommercialEdition", "مشاهده داشبورد اجرایی"),
        new(ViewTeamCapacity, "CommercialEdition", "مشاهده ظرفیت زیرمجموعه‌ها"),
        new(ViewTeamPerformance, "CommercialEdition", "مشاهده گزارش عملکرد زیرمجموعه‌ها"),
        new(ViewTeamAttention, "CommercialEdition", "مشاهده فهرست کارهای نیازمند توجه زیرمجموعه‌ها"),
        new(ManagePlans, "CommercialEdition", "مدیریت پلن‌ها و سفارش‌های همه‌ی سازمان‌ها (فروشنده)"),
    ];
}

public sealed class CommercialPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => CommercialPermissions.All;
}

public static class CommercialPermissionsExtensions
{
    public static IServiceCollection AddCommercialPermissions(this IServiceCollection services)
    {
        services.AddSingleton<IPermissionCatalog, CommercialPermissionCatalog>();
        services.AddAuthorization(options =>
        {
            foreach (var permission in CommercialPermissions.All)
            {
                options.AddPolicy(permission.Name, policy =>
                    policy.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission.Name)));
            }
        });
        return services;
    }
}
