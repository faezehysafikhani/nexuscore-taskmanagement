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

public sealed class OkrGatingTests
{
    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService) builder.Services.AddApplication();
        builder.Services.AddScoped<IOkrService, Stub>();
        builder.Services.AddScoped<ICurrentUserContext, NoUser>();
        var app = builder.Build();
        app.MapOkrEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").Where(r => r.StartsWith("/api/okr", StringComparison.Ordinal)).ToList();
    }

    [Fact] public void WithoutTheEdition_NothingIsMapped() => Assert.Empty(Routes(true));
    [Fact] public void WithNoEditionService_NothingIsMapped_EvenForCommercial() => Assert.Empty(Routes(false, ("Edition:Commercial", "true")));
    [Fact] public void TheCommercialHost_MapsIt() => Assert.NotEmpty(Routes(true, ("Edition:Commercial", "true")));
    [Fact] public void ItCanBeGivenOnItsOwn_OrSwitchedOff() { Assert.NotEmpty(Routes(true, ("Edition:Features:Okr", "true"))); Assert.Empty(Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:Okr", "false"))); }

    private sealed class Stub : IOkrService
    {
        public Task<Result<IReadOnlyList<ObjectiveDto>>> ListAsync(Guid t, Guid u, string s, bool m, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> CreateObjectiveAsync(Guid t, Guid u, SaveObjectiveRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> UpdateObjectiveAsync(Guid t, Guid u, Guid i, SaveObjectiveRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> SetClosedAsync(Guid t, Guid u, Guid i, bool x, CancellationToken c) => throw new NotSupportedException();
        public Task<Result> DeleteObjectiveAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> AddKeyResultAsync(Guid t, Guid u, Guid i, SaveKeyResultRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> UpdateKeyResultAsync(Guid t, Guid u, Guid i, SaveKeyResultRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> DeleteKeyResultAsync(Guid t, Guid u, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> CheckInAsync(Guid t, Guid u, Guid i, CheckInRequest r, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<IReadOnlyList<CheckInDto>>> CheckInsAsync(Guid t, Guid i, CancellationToken c) => throw new NotSupportedException();
        public Task<Result<ObjectiveDto>> LinkTasksAsync(Guid t, Guid u, Guid i, LinkTasksRequest r, CancellationToken c) => throw new NotSupportedException();
    }

    private sealed class NoUser : ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }
}

public sealed class OkrTests : IDisposable
{
    private readonly CommercialWorkKit _k = new();
    private static Guid T => CommercialWorkKit.Tenant;
    private static readonly DateOnly Today = CommercialWorkKit.Today;
    public void Dispose() => _k.Dispose();

    private static SaveObjectiveRequest Period(string title = "رشد فروش", Guid? owner = null) => new(title, "توضیح", Today.AddDays(-30), Today.AddDays(60), owner);

    private async Task<ObjectiveDto> ObjectiveAsync(Guid? owner = null) => (await _k.Okr().CreateObjectiveAsync(T, _k.Creator, Period(owner: owner), default)).Value!;

    [Fact]
    public async Task AnObjective_HasItsOwnerAndPeriod_AndStartsEmpty()
    {
        var o = await ObjectiveAsync();
        Assert.Equal(("رشد فروش", "سازنده", "Active", null, true), (o.Title, o.OwnerName, o.Status, o.Progress, o.CanEdit));
        Assert.Empty(o.KeyResults);
        Assert.Equal(0.3333, o.ExpectedProgress, 3); // 30 of 90 days have passed
        // The owner may be someone else; the creator can still edit.
        var other = await ObjectiveAsync(owner: _k.Assignee);
        Assert.Equal("مسئول", other.OwnerName);
        Assert.Equal("Active", other.Status);
    }

    [Fact]
    public async Task ImpossibleObjectives_AreRejected()
    {
        var service = _k.Okr();
        foreach (var request in new[]
        {
            Period(" "), Period(new string('x', 301)), new SaveObjectiveRequest("x", null, Today, Today.AddDays(-1), null),
            new SaveObjectiveRequest("x", null, Today, Today.AddYears(4), null), Period(owner: Guid.NewGuid()),
        })
        {
            Assert.Equal("validation.error", (await service.CreateObjectiveAsync(T, _k.Creator, request, default)).Error.Code);
        }
    }

    [Fact]
    public async Task AMetricResult_MovesFromStartToTarget_WithCheckInHistory()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        var withKr = (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("فروش ماهانه", "Metric", 100, 300, "میلیون"), default)).Value!;
        var kr = withKr.KeyResults.Single();
        Assert.Equal(0, kr.Progress);

        var after = (await service.CheckInAsync(T, _k.Creator, kr.Id, new(200, "اردیبهشت"), default)).Value!;
        Assert.Equal(0.5, after.KeyResults.Single().Progress);
        Assert.Equal(0.5, after.Progress);
        await service.CheckInAsync(T, _k.Creator, kr.Id, new(500, null), default); // beyond the target stays at 100%
        Assert.Equal(1, (await service.ListAsync(T, _k.Other, "active", false, default)).Value!.Single().KeyResults.Single().Progress);
        var history = (await service.CheckInsAsync(T, kr.Id, default)).Value!;
        Assert.Equal([500, 200], history.Select(h => h.Value));
        Assert.Equal("سازنده", history[0].UserName);
    }

    [Fact]
    public async Task ADecreasingTarget_IsMeasuredToo()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        var kr = (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("کاهش خطا", "Metric", 50, 10, "٪"), default)).Value!.KeyResults.Single();
        Assert.Equal(0.5, (await service.CheckInAsync(T, _k.Creator, kr.Id, new(30, null), default)).Value!.KeyResults.Single().Progress);
    }

    [Fact]
    public async Task ATaskResult_IsTheShareOfLinkedTasksThatAreDone()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        var kr = (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("انجام پروژه‌ها", "Tasks", 0, 0, null), default)).Value!.KeyResults.Single();
        Assert.Null(kr.Progress); // nothing linked yet: nothing to measure

        var a = _k.AddTask("الف"); var b = _k.AddTask("ب"); var c = _k.AddTask("ج"); var gone = _k.AddTask("بایگانی");
        var linked = (await service.LinkTasksAsync(T, _k.Creator, kr.Id, new([a.Id, b.Id, c.Id, gone.Id]), default)).Value!.KeyResults.Single();
        Assert.Equal((4, 0, 0.0), (linked.LinkedTasks, linked.DoneTasks, linked.Progress));

        a.ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        gone.Archive(_k.Creator, DateTimeOffset.UtcNow); // an archived task no longer counts
        _k.Tasks.SaveChanges();
        var now = (await service.ListAsync(T, _k.Creator, "active", false, default)).Value!.Single().KeyResults.Single();
        Assert.Equal((3, 1), (now.LinkedTasks, now.DoneTasks));
        Assert.Equal(0.3333, now.Progress!.Value, 3);

        // Linking replaces the set.
        var replaced = (await service.LinkTasksAsync(T, _k.Creator, kr.Id, new([a.Id]), default)).Value!.KeyResults.Single();
        Assert.Equal((1, 1, 1.0), (replaced.LinkedTasks, replaced.DoneTasks, replaced.Progress));
        Assert.Equal("validation.error", (await service.LinkTasksAsync(T, _k.Creator, kr.Id, new([Guid.NewGuid()]), default)).Error.Code);
        Assert.Equal("validation.error", (await service.CheckInAsync(T, _k.Creator, kr.Id, new(1, null), default)).Error.Code);
    }

    [Fact]
    public async Task ObjectiveProgress_IsTheAverageOfTheMeasuredResults()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        var first = (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("یک", "Metric", 0, 10, null), default)).Value!.KeyResults.Single();
        await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("دو", "Metric", 0, 10, null), default);
        await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("بدون پیوند", "Tasks", 0, 0, null), default); // unmeasured: left out
        var result = (await service.CheckInAsync(T, _k.Creator, first.Id, new(10, null), default)).Value!;
        Assert.Equal(0.5, result.Progress);
    }

    [Fact]
    public async Task OnlyTheOwnerOrCreator_Changes_ButEveryoneReads()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync(owner: _k.Assignee);
        Assert.Equal("forbidden", (await service.UpdateObjectiveAsync(T, _k.Other, o.Id, Period("x"), default)).Error.Code);
        Assert.Equal("forbidden", (await service.AddKeyResultAsync(T, _k.Other, o.Id, new("x", "Metric", 0, 1, null), default)).Error.Code);
        Assert.Equal("forbidden", (await service.SetClosedAsync(T, _k.Other, o.Id, true, default)).Error.Code);
        Assert.Equal("forbidden", (await service.DeleteObjectiveAsync(T, _k.Other, o.Id, default)).Error.Code);
        Assert.True((await service.AddKeyResultAsync(T, _k.Assignee, o.Id, new("x", "Metric", 0, 1, null), default)).IsSuccess); // the owner
        Assert.True((await service.UpdateObjectiveAsync(T, _k.Creator, o.Id, Period("عنوان تازه"), default)).IsSuccess);      // the creator

        var seen = (await service.ListAsync(T, _k.Other, "active", false, default)).Value!.Single();
        Assert.False(seen.CanEdit);
        Assert.Equal("عنوان تازه", seen.Title);
        Assert.Empty((await service.ListAsync(T, _k.Other, "active", true, default)).Value!);
        Assert.Empty((await service.ListAsync(Guid.NewGuid(), _k.Other, "all", false, default)).Value!); // another organization
        Assert.Equal("not_found", (await service.UpdateObjectiveAsync(Guid.NewGuid(), _k.Creator, o.Id, Period(), default)).Error.Code);
    }

    [Fact]
    public async Task ClosingAnObjective_FreezesIt_AndItCanBeReopened()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        var kr = (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("x", "Metric", 0, 10, null), default)).Value!.KeyResults.Single();
        Assert.Equal("Closed", (await service.SetClosedAsync(T, _k.Creator, o.Id, true, default)).Value!.Status);
        Assert.Equal("validation.error", (await service.CheckInAsync(T, _k.Creator, kr.Id, new(5, null), default)).Error.Code);
        Assert.Equal("validation.error", (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("y", "Metric", 0, 1, null), default)).Error.Code);
        Assert.Empty((await service.ListAsync(T, _k.Creator, "active", false, default)).Value!);
        Assert.Single((await service.ListAsync(T, _k.Creator, "closed", false, default)).Value!);
        await service.SetClosedAsync(T, _k.Creator, o.Id, false, default);
        Assert.True((await service.CheckInAsync(T, _k.Creator, kr.Id, new(5, null), default)).IsSuccess);
        Assert.Equal("validation.error", (await service.ListAsync(T, _k.Creator, "nope", false, default)).Error.Code);
    }

    [Fact]
    public async Task KeyResults_AreValidated_UpdatedAndDeleted_WithEverythingUnderThem()
    {
        var service = _k.Okr();
        var o = await ObjectiveAsync();
        Assert.Equal("validation.error", (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("", "Metric", 0, 1, null), default)).Error.Code);
        Assert.Equal("validation.error", (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("x", "Metric", 5, 5, null), default)).Error.Code);
        Assert.Equal("validation.error", (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("x", "Metric", 0, double.NaN, null), default)).Error.Code);
        for (var i = 0; i < 10; i++) await service.AddKeyResultAsync(T, _k.Creator, o.Id, new($"k{i}", "Metric", 0, 10, null), default);
        Assert.Equal("validation.error", (await service.AddKeyResultAsync(T, _k.Creator, o.Id, new("one more", "Metric", 0, 10, null), default)).Error.Code);

        var kr = (await service.ListAsync(T, _k.Creator, "active", false, default)).Value!.Single().KeyResults.First();
        await service.CheckInAsync(T, _k.Creator, kr.Id, new(4, null), default);
        var updated = (await service.UpdateKeyResultAsync(T, _k.Creator, kr.Id, new("تازه", "Tasks", 0, 20, "عدد"), default)).Value!.KeyResults.Single(r => r.Id == kr.Id);
        Assert.Equal(("تازه", "Metric", 0.2), (updated.Title, updated.Kind, updated.Progress)); // the kind cannot change; the target did
        Assert.Equal(9, (await service.DeleteKeyResultAsync(T, _k.Creator, kr.Id, default)).Value!.KeyResults.Count);
        Assert.Equal("not_found", (await service.CheckInsAsync(T, kr.Id, default)).Error.Code);

        Assert.True((await service.DeleteObjectiveAsync(T, _k.Creator, o.Id, default)).IsSuccess);
        Assert.Empty((await service.ListAsync(T, _k.Creator, "all", false, default)).Value!);
        Assert.Empty(_k.Work.KeyResults);
    }
}
