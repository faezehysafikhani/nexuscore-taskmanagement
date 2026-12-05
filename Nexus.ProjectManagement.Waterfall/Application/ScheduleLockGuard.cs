using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Application;

/// <summary>
/// The lock on a project's schedule while a saved change set is with the approvers: every path that changes its structure or plan
/// (activities, links, calculation applied, import) asks this first, so the proposal under review cannot be changed or added to.
/// Reporting progress is deliberately not one of them. Nothing is installed in a host without schedule approvals: the guard is optional
/// everywhere it is asked.
/// </summary>
public interface IScheduleLockGuard
{
    /// <summary>The error to refuse with when the project's schedule is locked; null when it may be changed.</summary>
    Task<Error?> CheckAsync(Guid projectId, CancellationToken cancellationToken);
}

public sealed class ScheduleLockGuard(IScheduleRevisionRepository revisions) : IScheduleLockGuard
{
    public async Task<Error?> CheckAsync(Guid projectId, CancellationToken cancellationToken) =>
        await revisions.HasPendingAsync(projectId, cancellationToken) ? ScheduleErrors.PendingApproval : null;
}

/// <summary>Stable codes (with Persian messages) the schedule routes answer with.</summary>
public static class ScheduleErrors
{
    public static Error PendingApproval { get; } = new("schedule.pending_approval",
        "تغییرات زمان‌بندی پروژه در انتظار تأیید است. تا پایان فرآیند تأییدات، امکان تغییر زمان‌بندی وجود ندارد.");

    public static Error Stale { get; } = new("schedule.stale",
        "زمان‌بندی پروژه پس از باز شدن این صفحه تغییر کرده است. صفحه را دوباره باز کنید و تغییرات خود را روی نسخه‌ی تازه اعمال کنید.");

    public static Error NothingToSave { get; } = new("schedule.nothing_to_save", "تغییری برای ذخیره وجود ندارد.");
}
