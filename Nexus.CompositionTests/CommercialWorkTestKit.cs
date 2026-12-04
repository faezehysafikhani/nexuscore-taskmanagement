using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nexus.Integrations.CommercialWork;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Application.Dtos;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.Application.Identity.Interfaces;

namespace Nexus.CompositionTests;

/// <summary>A tenant with a creator, an assignee and an outsider, tasks in an in-memory module and the commercial tables in SQLite.</summary>
public sealed class CommercialWorkKit : IDisposable
{
    public static readonly Guid Tenant = Guid.NewGuid();
    public static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3.5));
    public readonly Guid Creator = Guid.NewGuid(), Assignee = Guid.NewGuid(), Other = Guid.NewGuid();
    public readonly SqliteConnection Connection = new("Data Source=:memory:");
    public readonly TaskManagementDbContext Tasks;
    public readonly CommercialWorkDbContext Work;
    public readonly RecordingActivity Activity = new();
    public readonly Directory Users = new();

    public CommercialWorkKit()
    {
        Connection.Open();
        Work = new CommercialWorkDbContext(new DbContextOptionsBuilder<CommercialWorkDbContext>().UseSqlite(Connection).Options);
        Work.Database.EnsureCreated();
        Tasks = new TaskManagementDbContext(new DbContextOptionsBuilder<TaskManagementDbContext>().UseInMemoryDatabase("work-" + Guid.NewGuid()).Options, new Everyone());
        foreach (var (id, name) in new[] { (Creator, "سازنده"), (Assignee, "مسئول"), (Other, "دیگری") })
        {
            Users.Items.Add(new UserContact(id, Tenant, name, null, null, null, null, false, true));
        }
    }

    public TaskItem AddTask(string title = "کار", int dueInDays = 5, Guid? owner = null, params Guid[] responsible)
    {
        var task = new TaskItem(Guid.NewGuid(), Tenant, title, Today.AddDays(dueInDays), TaskPriority.Medium, false, owner ?? Creator);
        task.SetResponsibleUsers(responsible.Length > 0 ? responsible : [Assignee]);
        Tasks.Tasks.Add(task);
        Tasks.SaveChanges();
        return task;
    }

    public OkrService Okr() => new(Work, Tasks, Users, TimeProvider.System);

    public TaskPoolService Pool() => new(Work, Tasks, Users, TimeProvider.System);

    public DeadlineExtensionService Extensions() => new(Work, new TaskRepository(Tasks), Tasks, Activity, Users, TimeProvider.System);

    public void Dispose()
    {
        Tasks.Dispose();
        Work.Dispose();
        Connection.Dispose();
    }

    public sealed class RecordingActivity : ITaskActivityService
    {
        public readonly List<(Guid TaskId, string Action, string? Details)> Calls = [];
        public Task<NexusCore.SharedKernel.Results.Result<IReadOnlyList<TaskActivityDto>>> GetForTaskAsync(Guid taskId, CancellationToken ct) => throw new NotSupportedException();

        public Task RecordAsync(Guid taskId, string action, string? details, CancellationToken ct, IReadOnlyCollection<Guid>? exceptUserIds = null)
        {
            Calls.Add((taskId, action, details));
            return Task.CompletedTask;
        }
    }

    public sealed class Directory : IUserDirectory
    {
        public readonly List<UserContact> Items = [];
        public Task<IReadOnlyList<UserContact>> GetUsersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Task.FromResult<IReadOnlyList<UserContact>>(Items.Where(u => ids.Contains(u.Id)).ToList());
        public Task<IReadOnlyList<UserContact>> GetActiveUsersInTenantAsync(Guid tenantId, CancellationToken ct) => Task.FromResult<IReadOnlyList<UserContact>>(Items);
        public Task<IReadOnlyList<Guid>> GetGroupMemberIdsAsync(Guid groupId, CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task<IReadOnlyList<Guid>> GetGroupIdsOfUserAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);
    }

    private sealed class Everyone : ITaskAccessScope
    {
        public bool IsRestricted => false;
        public Guid? UserId => null;
        public IReadOnlyList<Guid> GroupIds => [];
        public Task EnsureLoadedAsync(CancellationToken ct) => Task.CompletedTask;
        public bool CanManage(TaskItem task) => true;
    }
}
