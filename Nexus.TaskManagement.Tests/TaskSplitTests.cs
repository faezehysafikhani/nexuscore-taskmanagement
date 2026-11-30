using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Application.Dtos;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;

namespace Nexus.TaskManagement.Tests;

/// <summary>
/// Splitting a task into several: the parts are tasks of their own, the split task stays but is locked, and its
/// status follows its parts. Against real SQL Server and real disk storage (skipped where there is none).
/// </summary>
[Collection("sqlserver")]
public sealed class TaskSplitTests(SqlServerFixture fixture)
{
    private static readonly DateOnly Due = new(2026, 10, 10);
    private bool Skip => !fixture.Available;

    private async Task<TaskDto> NewTaskAsync(string title = "Big job")
    {
        var created = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>()
            .CreateAsync(new CreateTaskRequest(title, Due, AssignedUserId: fixture.OwnerUserId, Description: "Do it all"), default));
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Message : null);
        return created.Value!;
    }

    private SplitTaskRequest TwoParts(DateOnly? due = null, IReadOnlyList<Guid>? files = null) => new(
    [
        new SplitTaskPart("Part A", "First half", due, ResponsibleUserIds: [fixture.OwnerUserId], FileLinkIds: files),
        new SplitTaskPart("Part B", null, null, ResponsibleUserIds: [fixture.OtherUserId]),
    ], "Split for speed");

    private Task<NexusCore.SharedKernel.Results.Result<SplitTaskResultDto>> SplitAsync(Guid id, SplitTaskRequest request) =>
        fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskSplitService>().SplitAsync(id, request, default));

    private Task<NexusCore.SharedKernel.Results.Result<TaskDto>> GetAsync(Guid id) =>
        fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>().GetAsync(id, default));

    [Fact]
    public async Task Splitting_MakesTheParts_MarksTheTask_AndKeepsTheLink()
    {
        if (Skip) return;
        var task = await NewTaskAsync();

        var split = await SplitAsync(task.Id, TwoParts());
        Assert.True(split.IsSuccess, split.IsFailure ? split.Error.Message : null);
        Assert.Equal(2, split.Value!.PartIds.Count);

        var parent = (await GetAsync(task.Id)).Value!;
        Assert.NotNull(parent.Split?.SplitAtUtc);
        Assert.Equal(2, parent.Split!.Parts.Count);
        Assert.Equal(2, parent.Split.TotalParts);
        Assert.Equal(0, parent.Split.CompletedParts);
        Assert.False(parent.Split.FromSplit);

        var part = (await GetAsync(split.Value.PartIds[0])).Value!;
        Assert.Equal(task.Id, part.Split?.Source?.Id);
        Assert.True(part.Split!.FromSplit);
        Assert.Equal("Part A", part.Title);
        Assert.Equal("First half", part.Description);
        Assert.Equal(Due, part.DueDate);   // not given: the split task's own
    }

    [Fact]
    public async Task ASplitTask_RefusesEveryChange_ButStaysReadable()
    {
        if (Skip) return;
        var task = await NewTaskAsync();
        await SplitAsync(task.Id, TwoParts());

        var update = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>()
            .UpdateAsync(task.Id, new UpdateTaskRequest("Renamed", Due, TaskPriority.Medium), default));
        Assert.True(update.IsFailure);
        Assert.Equal("conflict", update.Error.Code);

        var status = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>()
            .ChangeStatusAsync(task.Id, new ChangeTaskStatusRequest(TaskItemStatus.InProgress), default));
        Assert.Equal("conflict", status.Error.Code);

        var delete = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>().DeleteAsync(task.Id, default));
        Assert.Equal("conflict", delete.Error.Code);

        var comment = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskCommentService>()
            .CreateAsync(task.Id, new CreateTaskCommentRequest("hello"), default));
        Assert.Equal("conflict", comment.Error.Code);

        var again = await SplitAsync(task.Id, TwoParts());
        Assert.Equal("conflict", again.Error.Code);

        Assert.True((await GetAsync(task.Id)).IsSuccess);
        Assert.Equal("Big job", (await GetAsync(task.Id)).Value!.Title);
    }

    [Fact]
    public async Task APartCannotBeDueAfterTheSplitTask_AndNothingIsCreatedThen()
    {
        if (Skip) return;
        var task = await NewTaskAsync();

        var late = await SplitAsync(task.Id, TwoParts(due: Due.AddDays(1)));
        Assert.True(late.IsFailure);
        Assert.Contains("بخش 1", late.Error.Message);

        Assert.Null((await GetAsync(task.Id)).Value!.Split);
        var count = await fixture.ScopedAsync(sp => sp.GetRequiredService<TaskManagementDbContext>().Tasks.CountAsync(t => t.SplitFromTaskId == task.Id));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task OnePartIsNotASplit()
    {
        if (Skip) return;
        var task = await NewTaskAsync();
        var one = await SplitAsync(task.Id, new SplitTaskRequest([new SplitTaskPart("Only", ResponsibleUserIds: [fixture.OwnerUserId])]));
        Assert.True(one.IsFailure);
    }

    [Fact]
    public async Task SplittingPutsTheTaskUnderWay_AndAPausedOrFinishedTaskCannotBeSplit()
    {
        if (Skip) return;
        var task = await NewTaskAsync();
        Assert.Equal(TaskItemStatus.Todo, task.Status);
        await SplitAsync(task.Id, TwoParts());
        Assert.Equal(TaskItemStatus.InProgress, (await GetAsync(task.Id)).Value!.Status);

        foreach (var status in new[] { TaskItemStatus.Paused, TaskItemStatus.Completed })
        {
            var other = await NewTaskAsync("Other " + status);
            Assert.True((await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>()
                .ChangeStatusAsync(other.Id, new ChangeTaskStatusRequest(status), default))).IsSuccess);
            var refused = await SplitAsync(other.Id, TwoParts());
            Assert.True(refused.IsFailure);
            Assert.Equal("validation.error", refused.Error.Code);
        }
    }

    [Fact]
    public async Task WhenAllPartsAreDone_TheSplitTaskWaitsForApproval_AndOnlyThenIsFinished()
    {
        if (Skip) return;
        var task = await NewTaskAsync();
        var parts = (await SplitAsync(task.Id, TwoParts())).Value!.PartIds;

        async Task SetAsync(Guid id, TaskItemStatus status) =>
            Assert.True((await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskService>()
                .ChangeStatusAsync(id, new ChangeTaskStatusRequest(status), default))).IsSuccess);
        Task<NexusCore.SharedKernel.Results.Result> ApproveAsync() =>
            fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskSplitService>().ApproveAsync(task.Id, default));

        // Not approvable while a part is open.
        await SetAsync(parts[0], TaskItemStatus.Completed);
        var half = (await GetAsync(task.Id)).Value!;
        Assert.Equal(TaskItemStatus.InProgress, half.Status);
        Assert.Equal(1, half.Split!.CompletedParts);
        Assert.True((await ApproveAsync()).IsFailure);

        // All done: still not finished by itself.
        await SetAsync(parts[1], TaskItemStatus.Completed);
        Assert.Equal(TaskItemStatus.InProgress, (await GetAsync(task.Id)).Value!.Status);

        // Approved: finished.
        Assert.True((await ApproveAsync()).IsSuccess);
        Assert.Equal(TaskItemStatus.Completed, (await GetAsync(task.Id)).Value!.Status);
        Assert.Equal("conflict", (await ApproveAsync()).Error.Code);

        // A part opened again after that opens the split task again.
        await SetAsync(parts[1], TaskItemStatus.InProgress);
        Assert.Equal(TaskItemStatus.InProgress, (await GetAsync(task.Id)).Value!.Status);
    }

    [Fact]
    public async Task ChosenAttachments_AreCopiedToThePart_AndDeletingTheCopyKeepsTheOriginal()
    {
        if (Skip) return;
        var task = await NewTaskAsync();
        var upload = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskFileService>()
            .UploadToTaskAsync(task.Id, new UploadFileRequest("spec.pdf", "application/pdf", TestFiles.Pdf(500)), default));
        Assert.True(upload.IsSuccess);

        var parts = (await SplitAsync(task.Id, TwoParts(files: [upload.Value!.LinkId]))).Value!.PartIds;
        var copied = (await GetAsync(parts[0])).Value!.Files.Single();
        Assert.Equal("spec.pdf", copied.FileName);
        Assert.NotEqual(upload.Value.FileId, copied.FileId);
        Assert.Empty((await GetAsync(parts[1])).Value!.Files);   // the second part was given none

        var deleted = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskFileService>().DeleteAsync(copied.LinkId, default));
        Assert.True(deleted.IsSuccess);
        var original = await fixture.ScopedAsync(sp => sp.GetRequiredService<ITaskFileService>().DownloadAsync(upload.Value.FileId, default));
        Assert.True(original.IsSuccess);
    }
}
