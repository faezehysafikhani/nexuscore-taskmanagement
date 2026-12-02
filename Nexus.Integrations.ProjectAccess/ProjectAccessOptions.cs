using Microsoft.Extensions.Configuration;

namespace Nexus.Integrations.ProjectAccess;

/// <summary>
/// Feature switch for project roles, bound from configuration section "Features:ProjectAccess".
/// Off (the default, and when omitted): nothing of the feature is registered, no project-scoped permission is decided
/// per project and the host behaves exactly as if the module did not exist.
/// </summary>
public static class ProjectAccessOptions
{
    public const string SectionName = "Features:ProjectAccess";

    public static bool IsProjectAccessEnabled(this IConfiguration configuration) =>
        bool.TryParse(configuration[$"{SectionName}:Enabled"], out var enabled) && enabled;
}
