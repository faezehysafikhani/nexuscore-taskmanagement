namespace NexusCore.Application.Identity.Dtos;

/// <param name="Scope">"Global" or "Project" (see <c>PermissionScope</c>); a string so the wire format does not depend on the host's JSON enum settings. "Global" when omitted.</param>
public sealed record PermissionDto(Guid Id, string Name, string Module, string Description, string Scope = "Global");
public sealed record PermissionGroupDto(string Module, IReadOnlyList<PermissionDto> Permissions);
