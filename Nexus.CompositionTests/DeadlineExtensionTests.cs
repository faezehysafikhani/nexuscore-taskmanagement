using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.CommercialWork;
using Nexus.TaskManagement.Domain;
using NexusCore.Application;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.CompositionTests;

public sealed class DeadlineExtensionGatingTests
{
    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService) builder.Services.AddApplication();
        builder.Services.AddScoped<IDeadlineExtensionService, Stub>();
        builder.Services.AddScoped<ICurrentUserContext, NoUser>();
        var app = builder.Build();
        app.MapDeadlineExtensionEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").Where(r => r.StartsWith("/api/deadline-extensions", StringComparison.Ordinal)).ToList();
    }

    [Fact] public void WithoutTheEdition_NothingIsMapped() => Assert.Empty(Routes(true));
    [Fact] public void WithNoEditionService_NothingIsMapped_EvenForCommercial() => Assert.Empty(Routes(false, ("Edition:Commercial", "true")));
    [Fact] public void TheCommercialHost_MapsThem() => Assert.NotEmpty(Routes(true, ("Edition:Commercial", "true")));
    [Fact] public void ItCanBeSwitchedOffOnACommercialHost() => Assert.Empty(Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:DeadlineExtensions", "false")));

    private sealed class Stub : IDeadlineExtensionService
    {
        public Task<NexusCore.SharedKernel.Results.Result<ExtensionRequestDto>> CreateAsync(Guid t, Guid u, CreateExtensionRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<ExtensionRequestDto>> ApproveAsync(Guid t, Guid u, Guid i, DecideExtensionRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<ExtensionRequestDto>> RejectAsync(Guid t, Guid u, Guid i, DecideExtensionRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<ExtensionRequestDto>> CancelAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<IReadOnlyList<ExtensionRequestDto>>> ListAsync(Guid t, Guid u, string s, bool p, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<IReadOnlyList<ExtensionRequestDto>>> ForTaskAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
    }

    private sealed class NoUser : ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }
}

public sealed class DeadlineExtensionTests : IDisposable
{
    private readonly CommercialWorkKit _k = new();
    private static Guid T => CommercialWorkKit.Tenant;
    private static DateOnly Day(TaskItem _, int plus) => CommercialWorkKit.Today.AddDays(5 + plus);
    public void Dispose() => _k.Dispose();

    [Fact]
    public async Task TheResponsiblePerson_AsksAndTheRequestWaitsForTheCreator()
    {
        var task = _k.AddTask();
        var result = await _k.Extensions().CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), " مریض بودم "), default);
        Assert.True(result.IsSuccess, result.Error.Message);
        var dto = result.Value!;
        Assert.Equal(("Pending", "مریض بودم", "سازنده", "مسئول"), (dto.Status, dto.Reason, dto.DecisionMakerName, dto.RequestedByName));
        Assert.Equal(task.DueDate, dto.CurrentDueDate);
        Assert.Equal(task.DueDate, _k.Tasks.Tasks.Single().DueDate); // nothing moves until it is approved
        Assert.Contains(_k.Activity.Calls, c => c.Action == "Deadline extension requested");
    }

    [Fact]
    public async Task OnlyTheResponsible_MayAsk_AndNotTheCreator()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        Assert.Equal("forbidden", (await service.CreateAsync(T, _k.Other, new(task.Id, Day(task, 3), "x"), default)).Error.Code);
        Assert.Equal("forbidden", (await service.CreateAsync(T, _k.Creator, new(task.Id, Day(task, 3), "x"), default)).Error.Code);
        // The creator who is also responsible changes the date directly instead.
        var own = _k.AddTask(responsible: _k.Creator);
        Assert.Equal("validation.error", (await service.CreateAsync(T, _k.Creator, new(own.Id, Day(own, 3), "x"), default)).Error.Code);
        Assert.Equal("not_found", (await service.CreateAsync(T, _k.Assignee, new(Guid.NewGuid(), Day(task, 3), "x"), default)).Error.Code);
    }

    [Fact]
    public async Task ImpossibleRequests_AreRejected()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        foreach (var request in new[] { new CreateExtensionRequest(task.Id, Day(task, 3), "  "), new(task.Id, Day(task, 0), "x"), new(task.Id, Day(task, -1), "x"), new(task.Id, Day(task, 366), "x") })
        {
            Assert.Equal("validation.error", (await service.CreateAsync(T, _k.Assignee, request, default)).Error.Code);
        }

        var done = _k.AddTask();
        done.ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        _k.Tasks.SaveChanges();
        Assert.Equal("validation.error", (await service.CreateAsync(T, _k.Assignee, new(done.Id, Day(done, 3), "x"), default)).Error.Code);
    }

    [Fact]
    public async Task OnlyOneRequestIsOpenPerTask()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        Assert.True((await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 3), "x"), default)).IsSuccess);
        Assert.Equal("conflict", (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 4), "y"), default)).Error.Code);
    }

    [Fact]
    public async Task TheCreatorApproves_AndTheDueDateMoves()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        var id = (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), "x"), default)).Value!.Id;

        var approved = await service.ApproveAsync(T, _k.Creator, id, new(null, null), default);
        Assert.True(approved.IsSuccess, approved.Error.Message);
        Assert.Equal(("Approved", Day(task, 7)), (approved.Value!.Status, approved.Value.ApprovedDueDate!.Value));
        Assert.Equal(Today(task, 7), _k.Tasks.Tasks.Single().DueDate);
        Assert.Contains(_k.Activity.Calls, c => c.Action == "Deadline extension approved");
        // A second decision finds it already decided.
        Assert.Equal("conflict", (await service.RejectAsync(T, _k.Creator, id, new("no", null), default)).Error.Code);
    }

    private DateOnly Today(TaskItem task, int plus) => CommercialWorkKit.Today.AddDays(5 + plus);

    [Fact]
    public async Task TheCreator_MayGiveLessThanAsked_ButNotMore()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        var id = (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), "x"), default)).Value!.Id;
        Assert.Equal("validation.error", (await service.ApproveAsync(T, _k.Creator, id, new(null, Day(task, 8)), default)).Error.Code);
        Assert.Equal("validation.error", (await service.ApproveAsync(T, _k.Creator, id, new(null, Day(task, 0)), default)).Error.Code);
        var ok = await service.ApproveAsync(T, _k.Creator, id, new("سه روز", Day(task, 3)), default);
        Assert.Equal(Day(task, 3), _k.Tasks.Tasks.Single().DueDate);
        Assert.Equal(Day(task, 3), ok.Value!.ApprovedDueDate);
    }

    [Fact]
    public async Task NobodyButTheCreator_CanDecide()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        var id = (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), "x"), default)).Value!.Id;
        Assert.Equal("not_found", (await service.ApproveAsync(T, _k.Assignee, id, new(null, null), default)).Error.Code);
        Assert.Equal("not_found", (await service.RejectAsync(T, _k.Other, id, new("no", null), default)).Error.Code);
        Assert.Equal("not_found", (await service.ApproveAsync(Guid.NewGuid(), _k.Creator, id, new(null, null), default)).Error.Code);
        Assert.Equal(task.DueDate, _k.Tasks.Tasks.Single().DueDate);
    }

    [Fact]
    public async Task ARejection_NeedsAReason_AndLeavesTheDateAlone()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        var id = (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), "x"), default)).Value!.Id;
        Assert.Equal("validation.error", (await service.RejectAsync(T, _k.Creator, id, new(" ", null), default)).Error.Code);
        var rejected = await service.RejectAsync(T, _k.Creator, id, new("زمان نداریم", null), default);
        Assert.Equal(("Rejected", "زمان نداریم"), (rejected.Value!.Status, rejected.Value.DecisionNote));
        Assert.Equal(CommercialWorkKit.Today.AddDays(5), _k.Tasks.Tasks.Single().DueDate);
        // After a rejection a new request may be made.
        Assert.True((await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 2), "again"), default)).IsSuccess);
    }

    [Fact]
    public async Task TheRequester_MayCancelWhileItWaits_NotAfter()
    {
        var task = _k.AddTask();
        var service = _k.Extensions();
        var id = (await service.CreateAsync(T, _k.Assignee, new(task.Id, Day(task, 7), "x"), default)).Value!.Id;
        Assert.Equal("not_found", (await service.CancelAsync(T, _k.Creator, id, default)).Error.Code);
        Assert.Equal("Cancelled", (await service.CancelAsync(T, _k.Assignee, id, default)).Value!.Status);
        Assert.Equal("conflict", (await service.CancelAsync(T, _k.Assignee, id, default)).Error.Code);
        Assert.Equal("conflict", (await service.ApproveAsync(T, _k.Creator, id, new(null, null), default)).Error.Code);
    }

    [Fact]
    public async Task Lists_ShowEachPersonTheirOwn()
    {
        var one = _k.AddTask("یک");
        var two = _k.AddTask("دو", owner: _k.Other);
        var service = _k.Extensions();
        await service.CreateAsync(T, _k.Assignee, new(one.Id, Day(one, 3), "x"), default);
        await service.CreateAsync(T, _k.Assignee, new(two.Id, Day(two, 3), "y"), default);

        Assert.Equal(2, (await service.ListAsync(T, _k.Assignee, "mine", false, default)).Value!.Count);
        Assert.Empty((await service.ListAsync(T, _k.Creator, "mine", false, default)).Value!);
        Assert.Equal(["یک"], (await service.ListAsync(T, _k.Creator, "decide", true, default)).Value!.Select(r => r.TaskTitle));
        Assert.Equal(["دو"], (await service.ListAsync(T, _k.Other, "decide", true, default)).Value!.Select(r => r.TaskTitle));
        Assert.Empty((await service.ListAsync(T, _k.Assignee, "decide", true, default)).Value!);
        Assert.Equal("validation.error", (await service.ListAsync(T, _k.Assignee, "all", false, default)).Error.Code);
        Assert.Single((await service.ForTaskAsync(T, _k.Creator, one.Id, default)).Value!);
    }
}
