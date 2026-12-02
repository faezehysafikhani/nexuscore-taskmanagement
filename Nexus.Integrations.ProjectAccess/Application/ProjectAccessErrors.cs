using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.ProjectAccess.Application;

public static class ProjectAccessErrors
{
    public static Error ProjectNotFound { get; } = Error.NotFound("پروژه پیدا نشد.");

    public static Error UnknownRole { get; } = Error.NotFound("نقش پروژه پیدا نشد.");

    public static Error NoTenant { get; } = Error.Unauthorized();

    public static Error NotAllowed { get; } = Error.Forbidden("برای تغییر یا مشاهده دسترسی نقش‌ها در این پروژه مجاز نیستید.");

    public static Error NotPerProject(IEnumerable<string> names) =>
        Error.Validation($"این دسترسی‌ها در سطح پروژه تعیین نمی‌شوند: {string.Join("، ", names)}");
}
