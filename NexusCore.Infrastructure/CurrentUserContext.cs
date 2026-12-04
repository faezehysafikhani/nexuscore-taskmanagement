using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Http;
using NexusCore.SharedKernel.Interfaces;

namespace NexusCore.Infrastructure;

public sealed class CurrentUserContext(IHttpContextAccessor httpContextAccessor) : ICurrentUserContext
{
    private HttpContext? HttpContext => httpContextAccessor.HttpContext;

    public Guid? UserId => Guid.TryParse(HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var userId) ? userId : null;
    public Guid? TenantId => Guid.TryParse(HttpContext?.User.FindFirst("tenant_id")?.Value, out var tenantId) ? tenantId : null;
    public string? Email => HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Email)?.Value;
    public string? IpAddress => HttpContext?.Connection.RemoteIpAddress?.ToString();
    public Guid? SessionId => Guid.TryParse(HttpContext?.User.FindFirst("sid")?.Value, out var sessionId) ? sessionId : null;
    public string? UserAgent => HttpContext?.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;
    public IReadOnlyCollection<Guid>? ActivePostIds
    {
        get
        {
            if (HttpContext is not { } http || !http.Request.Headers.TryGetValue("X-Active-Posts", out var raw))
            {
                return null;
            }

            var ids = raw.ToString().Split(',', 50, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => Guid.TryParse(part, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().ToList();
            return ids.Count == 0 ? null : ids;
        }
    }

    public bool HasPermission(string permission) => HttpContext?.User.HasClaim("permission", permission) ?? false;
}
