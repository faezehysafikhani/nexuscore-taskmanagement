using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.CommercialWork;
using Nexus.TaskManagement.Domain;
using NexusCore.Application;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

public sealed class TaskPoolGatingTests
{
    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService) builder.Services.AddApplication();
        builder.Services.AddScoped<ITaskPoolService, Stub>();
        builder.Services.AddScoped<ICurrentUserContext, NoUser>();
        var app = builder.Build();
        app.MapTaskPoolEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").Where(r => r.StartsWith("/api/task-pool", StringComparison.Ordinal)).ToList();
    }

    [Fact] public void WithoutTheEdition_NothingIsMapped() => Assert.Empty(Routes(true));
    [Fact] public void WithNoEditionService_NothingIsMapped_EvenForCommercial() => Assert.Empty(Routes(false, ("Edition:Commercial", "true")));
    [Fact] public void TheCommercialHost_MapsIt() => Assert.NotEmpty(Routes(true, ("Edition:Commercial", "true")));
    [Fact] public void ItCanBeGivenOnItsOwn_OrSwitchedOff() { Assert.NotEmpty(Routes(true, ("Edition:Features:TaskPool", "true"))); Assert.Empty(Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:TaskPool", "false"))); }

    private sealed class Stub : ITaskPoolService
    {
        public Task<Result<IReadOnlyList<PoolTaskDto>>> ListAsync(Guid t, Guid u, string s, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<PoolTaskDto>> PostAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<PoolTaskDto>> CreateAsync(Guid t, Guid u, CreatePoolTaskRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ClaimResultDto>> ClaimAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<PoolTaskDto>> ReleaseAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result> WithdrawAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
    }

    private sealed class NoUser : ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }
}

public sealed class TaskPoolTests : IDisposable
{
    private readonly CommercialWorkKit _k = new();
    private static Guid T => CommercialWorkKit.Tenant;
    public void Dispose() => _k.Dispose();

    private TaskItem Unassigned(string title = "برای استخر", int? estimate = null)
    {
        var task = _k.AddTask(title);
        task.SetResponsibleUsers([]);
        task.SetEstimate(estimate);
        _k.Tasks.SaveChanges();
        return task;
    }

    [Fact]
    public async Task TheCreatorPostsATaskNobodyHolds_AndItShowsInTheOpenPool()
    {
        var task = Unassigned();
        var pool = _k.Pool();
        var posted = await pool.PostAsync(T, _k.Creator, task.Id, default);
        Assert.True(posted.IsSuccess, posted.Error.Message);
        Assert.Equal(("برای استخر", "سازنده", null), (posted.Value!.Title, posted.Value.PostedByName, posted.Value.ClaimedByUserId));
        Assert.Single((await pool.ListAsync(T, _k.Other, "open", default)).Value!);
        Assert.Single((await pool.ListAsync(T, _k.Creator, "posted", default)).Value!);
        Assert.Empty((await pool.ListAsync(T, _k.Other, "posted", default)).Value!);
        Assert.Equal("conflict", (await pool.PostAsync(T, _k.Creator, task.Id, default)).Error.Code);
    }

    [Fact]
    public async Task OnlyTheCreator_MayPost_AndOnlyAnOpenTaskWithNobodyResponsible()
    {
        var pool = _k.Pool();
        var task = Unassigned();
        Assert.Equal("forbidden", (await pool.PostAsync(T, _k.Other, task.Id, default)).Error.Code);
        Assert.Equal("validation.error", (await pool.PostAsync(T, _k.Creator, _k.AddTask().Id, default)).Error.Code); // someone else is responsible
        var done = Unassigned("تمام");
        done.ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        _k.Tasks.SaveChanges();
        Assert.Equal("validation.error", (await pool.PostAsync(T, _k.Creator, done.Id, default)).Error.Code);
        Assert.Equal("not_found", (await pool.PostAsync(T, _k.Creator, Guid.NewGuid(), default)).Error.Code);
        Assert.Equal("not_found", (await pool.PostAsync(Guid.NewGuid(), _k.Creator, task.Id, default)).Error.Code);
    }

    [Fact]
    public async Task TheFirstToTake_BecomesTheOnlyResponsible_AndTheSecondIsTurnedAway()
    {
        var task = Unassigned();
        var pool = _k.Pool();
        await pool.PostAsync(T, _k.Creator, task.Id, default);

        var taken = await pool.ClaimAsync(T, _k.Assignee, task.Id, default);
        Assert.True(taken.IsSuccess, taken.Error.Message);
        Assert.False(taken.Value!.OverCapacity);
        Assert.Equal("مسئول", taken.Value.Task.ClaimedByName);
        Assert.Equal([_k.Assignee], _k.Tasks.Tasks.Single().ResponsibleUserIds);

        Assert.Equal("conflict", (await pool.ClaimAsync(T, _k.Other, task.Id, default)).Error.Code);
        Assert.Equal([_k.Assignee], _k.Tasks.Tasks.Single().ResponsibleUserIds);
        Assert.Empty((await pool.ListAsync(T, _k.Other, "open", default)).Value!);
        Assert.Single((await pool.ListAsync(T, _k.Assignee, "claimed", default)).Value!);
    }

    [Fact]
    public async Task ATaskNotInThePool_OrOfAnotherOrganization_CannotBeTaken()
    {
        var pool = _k.Pool();
        var loose = Unassigned();
        Assert.Equal("not_found", (await pool.ClaimAsync(T, _k.Assignee, loose.Id, default)).Error.Code);
        await pool.PostAsync(T, _k.Creator, loose.Id, default);
        Assert.Equal("not_found", (await pool.ClaimAsync(Guid.NewGuid(), _k.Assignee, loose.Id, default)).Error.Code);
        Assert.Empty((await pool.ListAsync(Guid.NewGuid(), _k.Assignee, "open", default)).Value!);
        Assert.Equal("forbidden", (await pool.ClaimAsync(T, Guid.NewGuid(), loose.Id, default)).Error.Code); // not a user of the organization
        Assert.Empty(_k.Tasks.Tasks.Single().ResponsibleUserIds);
    }

    [Fact]
    public async Task TakingMoreThanAWeekHolds_IsAllowedButWarned()
    {
        var pool = _k.Pool();
        // The taker already holds 43 hours; two more do not fit in a 44-hour week.
        var heavy = _k.AddTask("سنگین");
        heavy.SetEstimate(43 * 60);
        _k.Tasks.SaveChanges();
        var task = Unassigned("دو ساعته", estimate: 120);
        await pool.PostAsync(T, _k.Creator, task.Id, default);
        var taken = await pool.ClaimAsync(T, _k.Assignee, task.Id, default);
        Assert.True(taken.IsSuccess);
        Assert.True(taken.Value!.OverCapacity);
        Assert.Equal(60, taken.Value.FreeMinutesBefore);
    }

    [Fact]
    public async Task TheTaker_MayGiveItBack_Once_AndOnlyWhileItIsTheirs()
    {
        var task = Unassigned();
        var pool = _k.Pool();
        await pool.PostAsync(T, _k.Creator, task.Id, default);
        await pool.ClaimAsync(T, _k.Assignee, task.Id, default);

        Assert.Equal("not_found", (await pool.ReleaseAsync(T, _k.Other, task.Id, default)).Error.Code);
        var back = await pool.ReleaseAsync(T, _k.Assignee, task.Id, default);
        Assert.True(back.IsSuccess, back.Error.Message);
        Assert.Empty(_k.Tasks.Tasks.Single().ResponsibleUserIds);
        Assert.Single((await pool.ListAsync(T, _k.Other, "open", default)).Value!);
        Assert.Equal("not_found", (await pool.ReleaseAsync(T, _k.Assignee, task.Id, default)).Error.Code);

        // Someone else can now take it; and if the creator hands it to a third person meanwhile, the first taker cannot release it.
        await pool.ClaimAsync(T, _k.Other, task.Id, default);
        _k.Tasks.Tasks.Single().SetResponsibleUsers([_k.Assignee]);
        _k.Tasks.SaveChanges();
        // The list tells the first taker they are no longer responsible; "giving it back" then only clears their entry.
        var mine = (await pool.ListAsync(T, _k.Other, "claimed", default)).Value!.Single();
        Assert.False(mine.ClaimerStillResponsible);
        Assert.True((await pool.ReleaseAsync(T, _k.Other, task.Id, default)).IsSuccess);
        Assert.Empty((await pool.ListAsync(T, _k.Other, "claimed", default)).Value!);
        Assert.Equal([_k.Assignee], _k.Tasks.Tasks.Single().ResponsibleUserIds); // the new responsible keeps it
    }

    [Fact]
    public async Task OnlyThePoster_MayWithdraw_AndOnlyBeforeItIsTaken()
    {
        var task = Unassigned();
        var pool = _k.Pool();
        await pool.PostAsync(T, _k.Creator, task.Id, default);
        Assert.Equal("not_found", (await pool.WithdrawAsync(T, _k.Other, task.Id, default)).Error.Code);
        Assert.True((await pool.WithdrawAsync(T, _k.Creator, task.Id, default)).IsSuccess);
        Assert.Empty((await pool.ListAsync(T, _k.Other, "open", default)).Value!);

        await pool.PostAsync(T, _k.Creator, task.Id, default);
        await pool.ClaimAsync(T, _k.Assignee, task.Id, default);
        Assert.Equal("conflict", (await pool.WithdrawAsync(T, _k.Creator, task.Id, default)).Error.Code);
    }

    [Fact]
    public async Task ATaskFinishedOrArchivedInThePool_DisappearsFromIt()
    {
        var task = Unassigned();
        var pool = _k.Pool();
        await pool.PostAsync(T, _k.Creator, task.Id, default);
        task.Archive(_k.Creator, DateTimeOffset.UtcNow);
        _k.Tasks.SaveChanges();
        Assert.Empty((await pool.ListAsync(T, _k.Other, "open", default)).Value!);
        Assert.Equal("validation.error", (await pool.ClaimAsync(T, _k.Other, task.Id, default)).Error.Code);
        Assert.Equal("validation.error", (await pool.ListAsync(T, _k.Other, "nope", default)).Error.Code);
    }

    [Fact]
    public async Task ATaskTheCreatorIsResponsibleForThemself_CanBePosted_AndThenHasNoResponsible()
    {
        // Tasks cannot be created without a responsible person, so a creator puts their own name and then posts.
        var task = _k.AddTask("با نام خودم", responsible: _k.Creator);
        var pool = _k.Pool();
        Assert.True((await pool.PostAsync(T, _k.Creator, task.Id, default)).IsSuccess);
        Assert.Empty(_k.Tasks.Tasks.Single().ResponsibleUserIds);
        Assert.Equal("conflict", (await pool.PostAsync(T, _k.Creator, task.Id, default)).Error.Code);
        Assert.True((await pool.ClaimAsync(T, _k.Assignee, task.Id, default)).IsSuccess);
    }

    [Fact]
    public async Task ATaskCreatedStraightIntoThePool_HasNoResponsible_AndCanBeTaken()
    {
        var pool = _k.Pool();
        var created = await pool.CreateAsync(T, _k.Creator, new("گزارش ماهانه", " توضیح ", CommercialWorkKit.Today.AddDays(3), "High", 90), default);
        Assert.True(created.IsSuccess, created.Error.Message);
        Assert.Equal(("گزارش ماهانه", 90, "High", "سازنده"), (created.Value!.Title, created.Value.EstimatedMinutes, created.Value.Priority, created.Value.PostedByName));
        var stored = _k.Tasks.Tasks.Single();
        Assert.Empty(stored.ResponsibleUserIds);
        Assert.Equal(_k.Creator, stored.OwnerUserId);
        Assert.Single((await pool.ListAsync(T, _k.Other, "open", default)).Value!);

        var taken = await pool.ClaimAsync(T, _k.Assignee, stored.Id, default);
        Assert.True(taken.IsSuccess, taken.Error.Message);
        Assert.Equal([_k.Assignee], _k.Tasks.Tasks.Single().ResponsibleUserIds);
    }

    [Fact]
    public async Task ATaskCreatedIntoThePool_IsValidated()
    {
        var pool = _k.Pool();
        var due = CommercialWorkKit.Today.AddDays(2);
        foreach (var request in new[]
        {
            new CreatePoolTaskRequest(" ", null, due, null, null), new CreatePoolTaskRequest(new string('x', 201), null, due, null, null),
            new CreatePoolTaskRequest("x", null, CommercialWorkKit.Today.AddDays(-1), null, null), new CreatePoolTaskRequest("x", null, due, null, 0),
        })
        {
            Assert.Equal("validation.error", (await pool.CreateAsync(T, _k.Creator, request, default)).Error.Code);
        }

        Assert.Equal("forbidden", (await pool.CreateAsync(T, Guid.NewGuid(), new("x", null, due, null, null), default)).Error.Code);
        Assert.Empty(_k.Tasks.Tasks);
    }
}
