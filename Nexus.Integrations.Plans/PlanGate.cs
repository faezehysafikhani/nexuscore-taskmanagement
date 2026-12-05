using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using NexusCore.Application.Editions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.Plans;

/// <summary>
/// The commercial host's per-organization gate: reads the signed-in organization's plan once per request (kept for the
/// feature checks of that request), refuses the routes of a feature the plan does not include, and, past the grace days,
/// refuses changes to work. Edition flags stay the upper bound: a feature the host does not run is never given by a plan.
/// </summary>
public sealed class PlanGateMiddleware(RequestDelegate next, PlanStateStore store)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && context.RequestServices.GetService(typeof(ICurrentUserContext)) is ICurrentUserContext { TenantId: { } tenantId })
        {
            var state = await store.GetAsync(tenantId, context.RequestAborted);
            context.Items[PlanAccess.ItemKey] = state;

            var path = context.Request.Path.Value;
            if (PlanRoutes.FeatureFor(path) is { } feature && !PlanAccess.Allows(state, feature))
            {
                await Refuse(context, "plan_feature_required", "این قابلیت در پلن فعلی سازمان شما نیست؛ برای استفاده از آن پلن را ارتقا دهید.");
                return;
            }

            if (state.Status == PlanStatus.ReadOnly && PlanRoutes.BlockedWhenReadOnly(context.Request.Method, path))
            {
                await Refuse(context, "subscription_expired", "اشتراک سازمان شما تمام شده است و فقط می‌توانید اطلاعات را ببینید؛ برای ادامه اشتراک را تمدید کنید.");
                return;
            }
        }

        await next(context);
    }

    private static Task Refuse(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new { code, message }));
    }
}

/// <summary>The edition answer for the request in hand: the host's flag, narrowed by the signed-in organization's plan.</summary>
public sealed class PlanAwareEditionFeatures(IConfiguration configuration, IHttpContextAccessor http) : IEditionFeatures
{
    public bool IsEnabled(string feature) =>
        EditionFeatures.IsEnabled(configuration, feature)
        && PlanAccess.Allows(http.HttpContext?.Items[PlanAccess.ItemKey] as PlanState, feature);
}

public static class PlanGateExtensions
{
    /// <summary>After authentication, before authorization.</summary>
    public static IApplicationBuilder UsePlanGate(this IApplicationBuilder app) =>
        // Without the store (the host did not turn Plans on) there is no gate.
        app.ApplicationServices.GetService(typeof(PlanStateStore)) is null ? app : app.UseMiddleware<PlanGateMiddleware>();
}
