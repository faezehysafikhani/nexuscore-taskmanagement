using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Domain;
using NexusCore.Domain.Identity;
using Nexus.TaskManagement.Application;
using NexusCore.Application.Security;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.TaskManagement.Infrastructure;

/// <summary>
/// This module's own DbContext, owning the task_management schema on the shared
/// DefaultConnection database.
///
/// It also *maps* - but does not own - User, UserGroup and Tenant from the identity schema.
/// They are NexusCore shared infrastructure rather than another business module, so real
/// foreign keys into them are wanted, and EF needs the principal entity in this model to emit
/// those constraints. Every one of them is marked ExcludeFromMigrations in
/// SharedIdentityConfigurations, so this context references those tables and never creates,
/// alters or drops them - NexusCoreDbContext remains their single owner.
/// </summary>
public sealed class TaskManagementDbContext(
    DbContextOptions<TaskManagementDbContext> options,
    ITaskAccessScope? access = null,
    ITenantScope? tenantScope = null)
    : DbContext(options), ITaskManagementUnitOfWork
{
    // The organization of the signed-in user, or null when nothing confines the work (ITenantScope).
    private Guid? TenantFilterId => tenantScope?.FilterTenantIdFor(nameof(TaskManagementDbContext));

    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<SubTask> SubTasks => Set<SubTask>();
    public DbSet<RepetitiveTask> RepetitiveTasks => Set<RepetitiveTask>();
    public DbSet<TaskFileAsset> Files => Set<TaskFileAsset>();
    public DbSet<TaskFile> TaskFiles => Set<TaskFile>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<ReportSubscription> ReportSubscriptions => Set<ReportSubscription>();
    public DbSet<TaskRetentionSetting> TaskRetentionSettings => Set<TaskRetentionSetting>();
    public DbSet<TenantMembership> TenantMemberships => Set<TenantMembership>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<AutomationRule> AutomationRules => Set<AutomationRule>();
    public DbSet<AutomationLogEntry> AutomationLog => Set<AutomationLogEntry>();
    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();
    public DbSet<TimesheetSubmission> TimesheetSubmissions => Set<TimesheetSubmission>();
    public DbSet<TaskDependency> TaskDependencies => Set<TaskDependency>();
    public DbSet<TaskCriterion> TaskCriteria => Set<TaskCriterion>();
    public DbSet<TaskWipSetting> TaskWipSettings => Set<TaskWipSetting>();
    public DbSet<TaskTemplate> TaskTemplates => Set<TaskTemplate>();
    public DbSet<TaskStatusDefinition> TaskStatuses => Set<TaskStatusDefinition>();
    public DbSet<TaskTag> TaskTags => Set<TaskTag>();
    public DbSet<WorkTypeDefinition> WorkTypes => Set<WorkTypeDefinition>();
    public DbSet<CustomFieldDefinition> CustomFields => Set<CustomFieldDefinition>();
    public DbSet<TaskFieldValue> TaskFieldValues => Set<TaskFieldValue>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<TaskAssignee> TaskAssignees => Set<TaskAssignee>();
    public DbSet<SubTaskAssignee> SubTaskAssignees => Set<SubTaskAssignee>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<PendingTaskSms> PendingSms => Set<PendingTaskSms>();
    public DbSet<PendingTaskNotification> NotificationOutbox => Set<PendingTaskNotification>();

    // Read-only views onto the shared identity tables, for joins and FK targets only.
    public DbSet<User> Users => Set<User>();
    public DbSet<UserGroup> UserGroups => Set<UserGroup>();

    // Read per query from this context instance (EF parameterises them), so one cached model
    // serves every user. See ITaskAccessScope for the rule.
    private bool AccessRestricted => access?.IsRestricted ?? false;
    private Guid? AccessUserId => access?.UserId;
    /// <summary>
    /// Archived tasks are hidden from every query (see the task filter). The repository turns this on for the moment it
    /// reads the archive itself; nothing else sets it.
    /// </summary>
    public bool IncludeArchived { get; set; }

    private bool AccessReachLimited => access?.ReachUserIds is not null;
    private List<Guid> AccessReach => access?.ReachUserIds?.ToList() ?? [];

    // What may still change on a split task: its status (it follows its parts) and the bookkeeping columns that are written
    // without anybody working on the task. Everything else is refused - the services refuse it with a message first; this
    // is the net under any path that forgot to.
    private static readonly HashSet<string> SplitTaskOpenColumns =
    [
        nameof(TaskItem.Status), nameof(TaskItem.ActualCompletionDateUtc),
        nameof(TaskItem.DueSoonNotifiedFor), nameof(TaskItem.OverdueNotifiedFor),
        nameof(TaskItem.ModifiedAtUtc), nameof(TaskItem.ModifiedByUserId),
    ];

    private void RefuseChangesToSplitTasks()
    {
        foreach (var entry in ChangeTracker.Entries<TaskItem>())
        {
            if (entry.State is not (EntityState.Modified or EntityState.Deleted) || entry.OriginalValues[nameof(TaskItem.SplitAtUtc)] is null)
            {
                continue;
            }

            var changesTheTask = entry.State == EntityState.Deleted
                || entry.Properties.Any(p => p.IsModified && !SplitTaskOpenColumns.Contains(p.Metadata.Name));
            if (changesTheTask)
            {
                throw new TaskSplitLockedException();
            }
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RefuseChangesToSplitTasks();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <summary>
    /// Two people saving the same task: the second save finds the row changed and is refused, instead of overwriting
    /// the first person's work. Said in this module's own words, so the application layer needs no EF.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RefuseChangesToSplitTasks();
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new TaskConcurrencyException("The task was changed by someone else while you were editing it.", ex);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TaskManagementDbContext).Assembly);

        // Resource-level access, inside every query. A task the user may not reach is filtered
        // out, and everything hanging off it follows through its navigation: each of those
        // filters reads a non-key column of the task, so EF joins the (filtered) task instead of
        // short-circuiting to the foreign key.
        //
        // A task's team is its context, not a grant: the members who may see it are on its
        // access list (Assignees), so taking one off the list really takes the task away.
        //
        // A Tasks.ManageAll holder kept to their own company sees the tasks of its people.
        modelBuilder.Entity<TaskItem>().HasQueryFilter(task =>
            (TenantFilterId == null || task.TenantId == TenantFilterId)
            && (IncludeArchived || task.ArchivedAtUtc == null)
            && ((!AccessRestricted
                && (!AccessReachLimited
                    || (task.OwnerUserId != null && AccessReach.Contains(task.OwnerUserId.Value))
                    || (task.AssignedUserId != null && AccessReach.Contains(task.AssignedUserId.Value))
                    || task.Assignees.Any(assignee => AccessReach.Contains(assignee.UserId))))
            || (task.OwnerUserId == null && !task.OwnerHeldByPost)
            || task.OwnerUserId == AccessUserId
            || task.AssignedUserId == AccessUserId
            || task.Assignees.Any(assignee => assignee.UserId == AccessUserId)));

        modelBuilder.Entity<SubTask>().HasQueryFilter(subTask => subTask.Task!.Title != null);
        modelBuilder.Entity<RepetitiveTask>().HasQueryFilter(schedule => schedule.Task!.Title != null);
        modelBuilder.Entity<TaskComment>().HasQueryFilter(comment => comment.Task!.Title != null);
        modelBuilder.Entity<TaskFile>().HasQueryFilter(link =>
            (link.TaskId == null || link.Task!.Title != null)
            && (link.SubTaskId == null || link.SubTask!.Title != null)
            && (link.CommentId == null || link.Comment!.Text != null));
        modelBuilder.Entity<TaskTag>().HasQueryFilter(link =>
            (link.TaskId == null || link.Task!.Title != null)
            && (link.SubTaskId == null || link.SubTask!.Title != null));

        // The organization condition on everything else that belongs to one (tags, notes, files,
        // pending SMS...). What hangs off a task follows the task's own filter above.
        modelBuilder.ApplyTenantFilters(() => TenantFilterId);
    }
}
