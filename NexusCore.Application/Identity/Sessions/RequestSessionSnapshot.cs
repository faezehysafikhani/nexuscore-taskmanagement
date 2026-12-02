namespace NexusCore.Application.Identity.Sessions;

/// <summary>
/// The session the per-request check (token validation) has already read, kept for the rest of that one request, so a handler that
/// needs the same row (<c>GET /sessions/current</c>) does not read it again. Scoped: one instance per request, never shared between
/// requests or users. Empty when nobody validated a session in this scope (a hub call, a background job): callers then read it.
/// </summary>
public sealed class RequestSessionSnapshot
{
    public Guid? SessionId { get; private set; }
    public Guid? UserId { get; private set; }

    /// <summary>The state as of this request, after the "touch" this request made (if it made one).</summary>
    public SessionValidation? State { get; private set; }

    public void Set(Guid userId, Guid sessionId, SessionValidation state)
    {
        UserId = userId;
        SessionId = sessionId;
        State = state;
    }

    private IReadOnlyList<string>? permissions;
    private Guid? permissionsUserId;

    /// <summary>The user's effective permissions as the per-request check just computed them (the token's claims are replaced by them).</summary>
    public void SetPermissions(Guid userId, IReadOnlyList<string> names)
    {
        permissionsUserId = userId;
        permissions = names;
    }

    /// <summary>The permissions computed at the start of this request, only for the same user; null otherwise (compute them).</summary>
    public IReadOnlyList<string>? PermissionsFor(Guid userId) => permissionsUserId == userId ? permissions : null;

    /// <summary>The snapshot, only when it is for exactly this user and session.</summary>
    public SessionValidation? For(Guid userId, Guid sessionId) => UserId == userId && SessionId == sessionId ? State : null;
}
