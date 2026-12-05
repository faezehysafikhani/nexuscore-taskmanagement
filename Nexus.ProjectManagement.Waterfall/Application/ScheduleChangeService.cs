using System.Text.Json;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Application.Scheduling;
using Nexus.ProjectManagement.Waterfall.Domain;
using Nexus.ProjectManagement.Waterfall.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.Application.Platform.Interfaces;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Application;

/// <summary>
/// Saves a project's schedule edits as one unit (see <see cref="IScheduleChangeService"/>). The user's edits live in the browser until
/// they press save; this is where they arrive, are checked as a whole against the stored schedule (parents, loops, links, figures, who is
/// responsible, that the schedule can still be calculated) and either applied in a single transaction or - when the project's schedule
/// has an approval chain - stored untouched-by-the-plan as a <see cref="ScheduleRevision"/> that the approvers decide.
/// </summary>
public sealed class ScheduleChangeService(
    IActivityRepository activities,
    IActivityDependencyRepository dependencies,
    IScheduleRevisionRepository revisions,
    IProjectRepository projectRepository,
    IScheduleService scheduleService,
    IWorkingDayCalendarProvider calendarProvider,
    IWaterfallUnitOfWork unitOfWork,
    IApprovalRequester approvalRequester,
    TimeProvider timeProvider,
    ICurrentUserContext? currentUser = null,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null,
    IItemResponsibleValidator? responsibleValidator = null,
    IApprovalTracker? approvalTracker = null,
    IPlatformService? platformService = null,
    WaterfallOptions? options = null) : IScheduleChangeService
{
    /// <summary>What the approval engine files a proposal under (its group in the project's workflow settings is "schedule").</summary>
    public const string SubjectType = "ProjectSchedule";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The fields a change set may carry for an activity.</summary>
    internal static readonly string[] FieldNames =
        ["name", "description", "parentId", "responsibleUserId", "approverUserId", "durationDays", "manHours", "weight", "isMilestone", "cost", "importance", "complexity", "position"];

    private sealed record StoredChangeSet(
        List<ScheduleActivityChange> Activities, List<Guid> DeletedActivityIds, List<ScheduleDependencyChange> Dependencies);

    // ------------------------------------------------------------------------------------------------ save

    public async Task<Result<SaveScheduleChangesResult>> SaveAsync(SaveScheduleChangesRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, WaterfallPermissions.Edit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<SaveScheduleChangesResult>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<SaveScheduleChangesResult>(locked);
        }

        var sent = new StoredChangeSet(
            (request.Activities ?? []).ToList(), (request.DeletedActivityIds ?? []).Distinct().ToList(), (request.Dependencies ?? []).ToList());

        // What the change set does decides which of the project's permissions it needs, besides editing.
        var needed = new List<string>();
        if (sent.Activities.Any(a => a.Id is null))
        {
            needed.Add(WaterfallPermissions.Create);
        }

        if (sent.DeletedActivityIds.Count > 0)
        {
            needed.Add(WaterfallPermissions.Delete);
        }

        if (sent.Dependencies.Count > 0)
        {
            needed.Add(WaterfallPermissions.ManageSchedule);
        }

        foreach (var permission in needed)
        {
            if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, permission, cancellationToken) is { } missing)
            {
                return Result.Failure<SaveScheduleChangesResult>(missing);
            }
        }

        var project = await projectRepository.GetByIdAsync(request.ProjectId, cancellationToken);
        if (project is null)
        {
            return Result.Failure<SaveScheduleChangesResult>(Error.NotFound("Project not found."));
        }

        if (project.Type != ProjectType.Waterfall)
        {
            return Result.Failure<SaveScheduleChangesResult>(Error.Validation("Only a waterfall project has a schedule."));
        }

        if (await revisions.GetPendingAsync(project.Id, cancellationToken) is not null)
        {
            return Result.Failure<SaveScheduleChangesResult>(ScheduleErrors.PendingApproval);
        }

        var stored = await activities.ListByProjectAsync(project.Id, cancellationToken);
        var links = await dependencies.ListByProjectAsync(project.Id, cancellationToken);
        var version = ScheduleVersion.Of(stored, links);
        if (string.IsNullOrWhiteSpace(request.BaseVersion))
        {
            return Result.Failure<SaveScheduleChangesResult>(Error.Validation("baseVersion is required: the version of the schedule the changes were made on."));
        }

        if (!string.Equals(request.BaseVersion, version, StringComparison.Ordinal))
        {
            return Result.Failure<SaveScheduleChangesResult>(ScheduleErrors.Stale);
        }

        var built = await BuildAsync(project, stored, links, sent, checkResponsible: true, cancellationToken);
        if (built.IsFailure)
        {
            return Result.Failure<SaveScheduleChangesResult>(built.Error);
        }

        var model = built.Value!;
        if (model.Added == 0 && model.Changed == 0 && model.Removed == 0)
        {
            return Result.Success(new SaveScheduleChangesResult(
                ScheduleSaveOutcome.Unchanged, null, new Dictionary<string, Guid>(), await PlanAsync(project.Id, cancellationToken)));
        }

        var now = timeProvider.GetUtcNow();
        var revision = new ScheduleRevision(
            Guid.NewGuid(), project.TenantId, project.Id, currentUser?.UserId, version, JsonSerializer.Serialize(model.Normalised, Json),
            model.Added, model.Changed, model.Removed);

        var subject = new ApprovalSubject(SubjectType, revision.Id, project.TenantId, ScopeType: "Project", ScopeId: project.Id);
        ApprovalRequestOutcome outcome;
        try
        {
            outcome = await approvalRequester.RequestApprovalAsync(subject, cancellationToken);
        }
        catch (ApprovalRefusedException refused)
        {
            // Nothing was started (a step nobody fills ...): nothing is saved either.
            return Result.Failure<SaveScheduleChangesResult>(new Error(refused.Code, refused.Message));
        }

        if (outcome == ApprovalRequestOutcome.Submitted)
        {
            // The proposal is kept as it is; the project's activities are not touched until the approvers decide.
            await revisions.AddAsync(revision, cancellationToken);
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch when (approvalTracker is not null)
            {
                await approvalTracker.WithdrawAsync(subject, CancellationToken.None);
                throw;
            }

            await AuditAsync("waterfall_schedule.submit_for_approval", revision.Id, $"{model.Added} added, {model.Changed} changed, {model.Removed} removed", cancellationToken);
            return Result.Success(new SaveScheduleChangesResult(
                ScheduleSaveOutcome.SubmittedForApproval, revision.Id, new Dictionary<string, Guid>(), await PlanAsync(project.Id, cancellationToken)));
        }

        // No approval is required: every change is applied now, with the record of the save, in one transaction.
        await CommitAsync(project, stored, links, model, cancellationToken);
        revision.MarkApplied(now);
        await revisions.AddAsync(revision, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync("waterfall_schedule.save", revision.Id, $"{model.Added} added, {model.Changed} changed, {model.Removed} removed", cancellationToken);
        return Result.Success(new SaveScheduleChangesResult(
            ScheduleSaveOutcome.Saved, revision.Id, model.NewIds, await PlanAsync(project.Id, cancellationToken)));
    }

    // ------------------------------------------------------------------------------------------------ the proposal

    public async Task<Result<IReadOnlyList<ScheduleRevisionBriefDto>>> GetRevisionBriefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().Take(500).ToList();
        if (wanted.Count == 0)
        {
            return Result.Success<IReadOnlyList<ScheduleRevisionBriefDto>>([]);
        }

        var briefs = await revisions.ListBriefsAsync(wanted, cancellationToken);
        var allowed = (await permissions.FilterAsync(PermissionScope.Project, briefs.Select(b => b.ProjectId).Distinct(), WaterfallPermissions.View, cancellationToken)).ToHashSet();
        return Result.Success<IReadOnlyList<ScheduleRevisionBriefDto>>(
            briefs.Where(b => allowed.Contains(b.ProjectId)).Select(b => new ScheduleRevisionBriefDto(b.Id, b.ProjectId, b.AddedCount, b.ChangedCount, b.RemovedCount)).ToList());
    }

    public async Task<Result<ScheduleRevisionDto>> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var revision = await revisions.GetByIdAsync(revisionId, cancellationToken);
        if (revision is null)
        {
            return Result.Failure<ScheduleRevisionDto>(Error.NotFound("The schedule proposal was not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, revision.ProjectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ScheduleRevisionDto>(notAllowed);
        }

        using var document = JsonDocument.Parse(revision.PayloadJson);
        return Result.Success(new ScheduleRevisionDto(
            revision.Id, revision.ProjectId, revision.SubmittedByUserId, revision.CreatedAtUtc, revision.Status,
            revision.AddedCount, revision.ChangedCount, revision.RemovedCount, revision.DecisionComment, revision.DecidedAtUtc,
            revision.BaseVersion, document.RootElement.Clone()));
    }

    public async Task<Result> ApplyApprovedAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var revision = await revisions.GetByIdAsync(revisionId, cancellationToken);
        if (revision is null || revision.Status != ScheduleRevisionStatus.Pending)
        {
            return Result.Success(); // decided already (a decision delivered twice changes nothing)
        }

        var now = timeProvider.GetUtcNow();
        var failure = await TryApplyAsync(revision, cancellationToken);
        if (failure is null)
        {
            revision.MarkApplied(now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await AuditAsync("waterfall_schedule.applied", revision.Id, "Approved: all changes applied", cancellationToken);
            return Result.Success();
        }

        // Nothing of it was applied; the schedule is unlocked and the proposal stays for correction.
        revision.MarkFailed(failure.Message, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync("waterfall_schedule.apply_failed", revision.Id, failure.Message, cancellationToken);
        return Result.Failure(failure);
    }

    /// <summary>Builds and applies the proposal in memory; the caller saves. Null when it was applied, the reason when it could not be.</summary>
    private async Task<Error?> TryApplyAsync(ScheduleRevision revision, CancellationToken cancellationToken)
    {
        var project = await projectRepository.GetByIdAsync(revision.ProjectId, cancellationToken);
        if (project is null)
        {
            return Error.NotFound("Project not found.");
        }

        var stored = await activities.ListByProjectAsync(project.Id, cancellationToken);
        var links = await dependencies.ListByProjectAsync(project.Id, cancellationToken);
        if (!string.Equals(revision.BaseVersion, ScheduleVersion.Of(stored, links), StringComparison.Ordinal))
        {
            return new Error(ScheduleErrors.Stale.Code, "زمان‌بندی پس از ارسال این تغییرات تغییر کرده بود؛ تغییرات تأییدشده اعمال نشد.");
        }

        var sent = JsonSerializer.Deserialize<StoredChangeSet>(revision.PayloadJson, Json)
            ?? new StoredChangeSet([], [], []);
        // The sender's rights were checked when they saved; an approved proposal is applied as decided, so the responsible people are not asked again.
        var built = await BuildAsync(project, stored, links, sent, checkResponsible: false, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error;
        }

        await CommitAsync(project, stored, links, built.Value!, cancellationToken);
        return null;
    }

    public async Task RejectAsync(Guid revisionId, string? comment, CancellationToken cancellationToken)
    {
        var revision = await revisions.GetByIdAsync(revisionId, cancellationToken);
        if (revision is null || revision.Status != ScheduleRevisionStatus.Pending)
        {
            return;
        }

        revision.MarkRejected(comment, timeProvider.GetUtcNow());
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync("waterfall_schedule.rejected", revision.Id, comment ?? string.Empty, cancellationToken);
    }

    // ------------------------------------------------------------------------------------------------ building the final schedule

    private sealed class Working
    {
        public Guid Id;
        public Activity? Entity;
        public string? ClientId;
        public Guid? ParentId;
        public string Name = string.Empty;
        public string? Description;
        public Guid? ResponsibleUserId;
        public Guid? ApproverUserId;
        public int? DurationDays;
        public decimal? ManHours;
        public decimal Weight;
        public bool IsMilestone;
        public decimal? Cost;
        public ActivityLevel Importance = ActivityLevel.Medium;
        public ActivityLevel Complexity = ActivityLevel.Medium;
        public int Position;
        public DateOnly? StartDate;
        public DateOnly? EndDate;
        public bool IsNew => Entity is null;
        public bool Changed;
        public bool FieldsChanged;
    }

    private sealed record Link(Guid Predecessor, Guid Successor, DependencyType Type, int Lag);

    private sealed class Model
    {
        public List<Working> Items = [];
        public List<Guid> Deleted = [];
        public Dictionary<Guid, Link> IncomingBySuccessor = [];
        public HashSet<Guid> SuccessorsWithChangedLinks = [];
        public Dictionary<string, Guid> NewIds = [];
        public int Added, Changed, Removed;
        public StoredChangeSet Normalised = new([], [], []);
    }

    private async Task<Result<Model>> BuildAsync(
        Project project, IReadOnlyList<Activity> stored, IReadOnlyList<ActivityDependency> links, StoredChangeSet sent,
        bool checkResponsible, CancellationToken cancellationToken)
    {
        var model = new Model();
        var byId = stored.ToDictionary(a => a.Id);
        var working = stored.ToDictionary(a => a.Id, a => new Working
        {
            Id = a.Id, Entity = a, ParentId = a.ParentActivityId, Name = a.Name, Description = a.Description,
            ResponsibleUserId = a.ResponsibleUserId, ApproverUserId = a.ApproverUserId, DurationDays = a.DurationDays, ManHours = a.ManHours,
            Weight = a.Weight, IsMilestone = a.IsMilestone, Cost = a.Cost, Importance = a.Importance, Complexity = a.Complexity,
            Position = a.Position, StartDate = a.StartDate, EndDate = a.EndDate
        });

        // ---- the ids: existing ones must belong to this project, new ones get a client id that is not an id and is not used twice
        var clientIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var seenExisting = new HashSet<Guid>();
        foreach (var change in sent.Activities)
        {
            if (change.Id is { } existingId)
            {
                if (!byId.ContainsKey(existingId))
                {
                    return Result.Failure<Model>(Error.Validation("An activity in the changes does not belong to this project."));
                }

                if (!seenExisting.Add(existingId))
                {
                    return Result.Failure<Model>(Error.Validation("An activity appears twice in the changes."));
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(change.ClientId) || Guid.TryParse(change.ClientId, out _))
                {
                    return Result.Failure<Model>(Error.Validation("A new activity needs a clientId that is not an id."));
                }

                if (!clientIds.TryAdd(change.ClientId, Guid.NewGuid()))
                {
                    return Result.Failure<Model>(Error.Validation($"The clientId '{change.ClientId}' is used twice."));
                }
            }
        }

        if (sent.DeletedActivityIds.Any(id => !byId.ContainsKey(id)))
        {
            return Result.Failure<Model>(Error.Validation("An activity to delete does not belong to this project."));
        }

        if (sent.DeletedActivityIds.Any(seenExisting.Contains))
        {
            return Result.Failure<Model>(Error.Validation("An activity cannot be both changed and deleted."));
        }

        Guid? Resolve(string? reference, out bool known)
        {
            known = true;
            if (reference is null)
            {
                return null;
            }

            if (Guid.TryParse(reference, out var id))
            {
                known = byId.ContainsKey(id);
                return id;
            }

            known = clientIds.TryGetValue(reference, out var created);
            return known ? created : null;
        }

        // ---- the activities, field by field
        var nextPosition = stored.Count == 0 ? 1 : stored.Max(a => a.Position) + 1;
        var responsibleToCheck = new HashSet<Guid>();
        foreach (var change in sent.Activities)
        {
            Working item;
            if (change.Id is { } id)
            {
                item = working[id];
            }
            else
            {
                item = new Working { Id = clientIds[change.ClientId!], ClientId = change.ClientId, Position = nextPosition++ };
                working[item.Id] = item;
            }

            foreach (var (name, value) in change.Fields ?? [])
            {
                var error = ApplyField(item, name, value, Resolve);
                if (error is not null)
                {
                    return Result.Failure<Model>(error);
                }
            }

            if (item.IsNew && string.IsNullOrWhiteSpace(item.Name))
            {
                return Result.Failure<Model>(Error.Validation("Name is required."));
            }

            item.Name = item.Name.Trim();
            if (item.Name.Length is 0 or > 200)
            {
                return Result.Failure<Model>(Error.Validation("An activity's name is required and cannot be longer than 200 characters."));
            }

            if (item.Weight is < 0 or > 100)
            {
                return Result.Failure<Model>(Error.Validation("A weight must be between 0 and 100."));
            }

            if (item.DurationDays is < 0 or > ScheduleCalculator.MaxDurationDays)
            {
                return Result.Failure<Model>(Error.Validation($"A duration must be between 0 and {ScheduleCalculator.MaxDurationDays} days."));
            }

            if (item.Entity is null || item.ResponsibleUserId != item.Entity.ResponsibleUserId)
            {
                if (item.ResponsibleUserId is { } responsible)
                {
                    responsibleToCheck.Add(responsible);
                }
            }
        }

        // Only a changed responsible person is checked (a project keeps working on activities assigned before the rule): the same people-of-the-project rule as everywhere.
        if (checkResponsible && responsibleValidator is not null)
        {
            foreach (var responsible in responsibleToCheck)
            {
                if (await responsibleValidator.CheckAsync(project.Id, responsible, cancellationToken) is { } badResponsible)
                {
                    return Result.Failure<Model>(badResponsible);
                }
            }
        }

        // ---- deletions
        var deleted = sent.DeletedActivityIds.ToHashSet();
        foreach (var id in deleted)
        {
            working.Remove(id);
        }

        model.Deleted = deleted.ToList();

        // ---- the tree after the change: parents exist, no loop, a milestone has no children, nothing is left under a deleted activity
        foreach (var item in working.Values)
        {
            if (item.ParentId is { } parentId)
            {
                if (deleted.Contains(parentId))
                {
                    return Result.Failure<Model>(Error.Conflict("Delete or reassign the sub-activities first."));
                }

                if (!working.TryGetValue(parentId, out var parent))
                {
                    return Result.Failure<Model>(Error.Validation("The parent activity must exist in the same project."));
                }

                if (parent.IsMilestone)
                {
                    return Result.Failure<Model>(Error.Validation("A milestone cannot have sub-activities."));
                }
            }
        }

        foreach (var item in working.Values)
        {
            var seen = new HashSet<Guid> { item.Id };
            for (var cursor = item.ParentId; cursor is { } next; cursor = working[next].ParentId)
            {
                if (!seen.Add(next))
                {
                    return Result.Failure<Model>(Error.Conflict("An activity cannot be placed under itself or one of its own sub-activities."));
                }
            }
        }

        var parentsInFinal = working.Values.Where(a => a.ParentId is not null).Select(a => a.ParentId!.Value).ToHashSet();

        // ---- the links after the change: each activity has at most the one predecessor the change names; links of deleted activities go
        var incoming = links.Where(l => !deleted.Contains(l.PredecessorActivityId) && !deleted.Contains(l.SuccessorActivityId))
            .GroupBy(l => l.SuccessorActivityId).ToDictionary(g => g.Key, g => g.Select(l => new Link(l.PredecessorActivityId, l.SuccessorActivityId, l.Type, l.LagDays)).ToList());
        var changedSuccessors = new HashSet<Guid>();
        foreach (var change in sent.Dependencies)
        {
            var successor = Resolve(change.SuccessorId, out var successorKnown);
            if (!successorKnown || successor is null || !working.ContainsKey(successor.Value))
            {
                return Result.Failure<Model>(Error.NotFound("The activity of a dependency must exist in the project."));
            }

            if (!changedSuccessors.Add(successor.Value))
            {
                return Result.Failure<Model>(Error.Validation("An activity appears twice among the dependencies."));
            }

            if (change.PredecessorId is null)
            {
                incoming.Remove(successor.Value);
                continue;
            }

            var predecessor = Resolve(change.PredecessorId, out var predecessorKnown);
            if (!predecessorKnown || predecessor is null || !working.ContainsKey(predecessor.Value))
            {
                return Result.Failure<Model>(Error.NotFound("Both activities of a dependency must exist in the project."));
            }

            if (predecessor == successor)
            {
                return Result.Failure<Model>(Error.Validation("An activity cannot depend on itself."));
            }

            if (!Enum.IsDefined(change.Type) || change.LagDays is < -365 or > 365)
            {
                return Result.Failure<Model>(Error.Validation("A dependency's type or lag is not valid."));
            }

            if (parentsInFinal.Contains(predecessor.Value) || parentsInFinal.Contains(successor.Value))
            {
                return Result.Failure<Model>(Error.Validation("Dependencies connect activities without sub-activities."));
            }

            incoming[successor.Value] = [new Link(predecessor.Value, successor.Value, change.Type, change.LagDays)];
        }

        if (options?.ValidateActivityHierarchy == true)
        {
            // With the strict hierarchy rule an activity that gains sub-activities cannot carry links.
            var wasParent = stored.Where(a => a.ParentActivityId is not null).Select(a => a.ParentActivityId!.Value).ToHashSet();
            var gained = parentsInFinal.Where(id => !wasParent.Contains(id)).ToHashSet();
            if (incoming.Values.SelectMany(l => l).Any(l => gained.Contains(l.Predecessor) || gained.Contains(l.Successor)))
            {
                return Result.Failure<Model>(Error.Conflict("An activity with dependencies cannot gain sub-activities; remove its dependencies first."));
            }
        }

        var allLinks = incoming.Values.SelectMany(l => l).ToList();
        if (DependencyGraph.TopologicalOrder(working.Keys, allLinks.Select(l => (l.Predecessor, l.Successor))) is null)
        {
            return Result.Failure<Model>(Error.Conflict("The dependencies contain a circular reference."));
        }

        // ---- the schedule must still be calculable (durations, a work calendar with working days ...)
        var calendar = await calendarProvider.GetAsync(project.TenantId, project.WorkCalendarId, cancellationToken) ?? (IWorkingDayCalendar)AllDaysCalendar.Instance;
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var inputs = working.Values.Select(w => new ScheduleActivityInput(
            w.Id, w.ParentId, w.Name, w.IsMilestone, w.DurationDays, w.StartDate, w.EndDate, w.Weight,
            w.Entity?.PlannedProgress ?? 0, w.Entity?.ActualProgress ?? 0)).ToList();
        var calculated = ScheduleCalculator.Compute(
            inputs, allLinks.Select(l => new ScheduleLinkInput(l.Predecessor, l.Successor, l.Type, l.Lag)).ToList(), calendar, project.StartDate, today);
        if (calculated.IsFailure)
        {
            return Result.Failure<Model>(calculated.Error);
        }

        // ---- what really differs from the stored schedule (a value put back as it was is not a change)
        model.Items = working.Values.ToList();
        var normalisedActivities = new List<ScheduleActivityChange>();
        foreach (var change in sent.Activities)
        {
            var item = working[change.Id ?? clientIds[change.ClientId!]];
            if (item.IsNew)
            {
                item.Changed = true;
                item.FieldsChanged = true;
                model.Added++;
                model.NewIds[item.ClientId!] = item.Id;
                normalisedActivities.Add(change with { Fields = change.Fields });
                continue;
            }

            var differing = (change.Fields ?? []).Where(pair => Differs(item.Entity!, item, pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (differing.Count > 0)
            {
                item.Changed = true;
                item.FieldsChanged = true;
                model.Changed++;
                normalisedActivities.Add(new ScheduleActivityChange(item.Id, null, differing));
            }
        }

        var normalisedLinks = new List<ScheduleDependencyChange>();
        foreach (var change in sent.Dependencies)
        {
            var successor = Resolve(change.SuccessorId, out _)!.Value;
            var current = links.Where(l => l.SuccessorActivityId == successor && !deleted.Contains(l.PredecessorActivityId)).ToList();
            var predecessor = change.PredecessorId is null ? (Guid?)null : Resolve(change.PredecessorId, out _);
            var same = predecessor is null
                ? current.Count == 0
                : current.Count == 1 && current[0].PredecessorActivityId == predecessor && current[0].Type == change.Type && current[0].LagDays == change.LagDays;
            if (same)
            {
                continue;
            }

            model.SuccessorsWithChangedLinks.Add(successor);
            normalisedLinks.Add(change);
            if (working.TryGetValue(successor, out var owner) && !owner.IsNew && !owner.Changed)
            {
                owner.Changed = true;
                model.Changed++;
            }
        }

        model.Removed = deleted.Count;
        model.IncomingBySuccessor = incoming.Where(pair => pair.Value.Count > 0).ToDictionary(pair => pair.Key, pair => pair.Value[0]);
        model.Normalised = new StoredChangeSet(normalisedActivities, deleted.ToList(), normalisedLinks);
        return Result.Success(model);
    }

    private static bool Differs(Activity current, Working item, string field) => field switch
    {
        "name" => current.Name != item.Name,
        "description" => current.Description != item.Description,
        "parentId" => current.ParentActivityId != item.ParentId,
        "responsibleUserId" => current.ResponsibleUserId != item.ResponsibleUserId,
        "approverUserId" => current.ApproverUserId != item.ApproverUserId,
        "durationDays" => current.DurationDays != item.DurationDays,
        "manHours" => current.ManHours != item.ManHours,
        "weight" => current.Weight != item.Weight,
        "isMilestone" => current.IsMilestone != item.IsMilestone,
        "cost" => current.Cost != item.Cost,
        "importance" => current.Importance != item.Importance,
        "complexity" => current.Complexity != item.Complexity,
        "position" => current.Position != item.Position,
        _ => false
    };

    private delegate Guid? Resolver(string? reference, out bool known);

    private static Error? ApplyField(Working item, string name, JsonElement value, Resolver resolve)
    {
        Error Bad() => Error.Validation($"The value of '{name}' is not valid.");
        var isNull = value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        try
        {
            switch (name)
            {
                case "name":
                    item.Name = isNull ? string.Empty : value.GetString() ?? string.Empty;
                    break;
                case "description":
                    item.Description = isNull ? null : value.GetString();
                    break;
                case "parentId":
                    var parent = resolve(isNull ? null : value.GetString(), out var known);
                    if (!known)
                    {
                        return Error.Validation("The parent activity must exist in the same project.");
                    }

                    if (parent == item.Id)
                    {
                        return Error.Validation("An activity cannot be its own parent.");
                    }

                    item.ParentId = parent;
                    break;
                case "responsibleUserId":
                    item.ResponsibleUserId = isNull ? null : value.GetGuid();
                    break;
                case "approverUserId":
                    item.ApproverUserId = isNull ? null : value.GetGuid();
                    break;
                case "durationDays":
                    item.DurationDays = isNull ? null : value.GetInt32();
                    break;
                case "manHours":
                    item.ManHours = isNull ? null : value.GetDecimal();
                    break;
                case "weight":
                    item.Weight = isNull ? 0 : value.GetDecimal();
                    break;
                case "isMilestone":
                    item.IsMilestone = value.GetBoolean();
                    break;
                case "cost":
                    item.Cost = isNull ? null : Math.Max(value.GetDecimal(), 0);
                    break;
                case "importance":
                    item.Importance = Level(value.GetInt32(), out var importanceOk);
                    return importanceOk ? null : Bad();
                case "complexity":
                    item.Complexity = Level(value.GetInt32(), out var complexityOk);
                    return complexityOk ? null : Bad();
                case "position":
                    item.Position = value.GetInt32();
                    break;
                default:
                    return Error.Validation($"'{name}' is not a field of an activity. Use any of: {string.Join(", ", FieldNames)}.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or OverflowException)
        {
            return Bad();
        }

        return null;
    }

    private static ActivityLevel Level(int value, out bool ok)
    {
        ok = Enum.IsDefined(typeof(ActivityLevel), value);
        return ok ? (ActivityLevel)value : ActivityLevel.Medium;
    }

    // ------------------------------------------------------------------------------------------------ writing it

    /// <summary>Puts the built schedule on the tracked entities; one SaveChanges by the caller makes it all happen or none of it.</summary>
    private async Task CommitAsync(
        Project project, IReadOnlyList<Activity> stored, IReadOnlyList<ActivityDependency> links, Model model, CancellationToken cancellationToken)
    {
        var byId = stored.ToDictionary(a => a.Id);
        var deleted = model.Deleted.ToHashSet();

        // Links first: those of removed activities, and the ones the change replaces.
        var linksToRemove = links.Where(l => deleted.Contains(l.PredecessorActivityId) || deleted.Contains(l.SuccessorActivityId)).ToList();
        var keptLinks = new HashSet<Guid>();
        var linksToAdd = new List<ActivityDependency>();
        foreach (var successor in model.SuccessorsWithChangedLinks)
        {
            var existingIncoming = links.Where(l => l.SuccessorActivityId == successor && !linksToRemove.Contains(l)).ToList();
            if (!model.IncomingBySuccessor.TryGetValue(successor, out var wanted))
            {
                linksToRemove.AddRange(existingIncoming);
                continue;
            }

            var kept = existingIncoming.FirstOrDefault(l => l.PredecessorActivityId == wanted.Predecessor);
            if (kept is not null)
            {
                kept.Update(wanted.Type, wanted.Lag);
                keptLinks.Add(kept.Id);
                linksToRemove.AddRange(existingIncoming.Where(l => l != kept));
            }
            else
            {
                linksToRemove.AddRange(existingIncoming);
                linksToAdd.Add(new ActivityDependency(Guid.NewGuid(), project.TenantId, project.Id, wanted.Predecessor, wanted.Successor, wanted.Type, wanted.Lag));
            }
        }

        if (linksToRemove.Count > 0)
        {
            await dependencies.RemoveRangeAsync(linksToRemove.Distinct().ToList(), cancellationToken);
        }

        foreach (var item in model.Items.Where(i => i.FieldsChanged))
        {
            Activity activity;
            if (item.IsNew)
            {
                activity = new Activity(item.Id, project.TenantId, project.Id, item.Name, item.ParentId);
                await activities.AddAsync(activity, cancellationToken);
            }
            else
            {
                activity = byId[item.Id];
            }

            activity.UpdateDetails(
                item.Name, item.Description, item.ParentId, activity.DeliverableId, item.ResponsibleUserId, item.ApproverUserId,
                item.StartDate, item.EndDate, item.DurationDays, item.ManHours, item.Weight);
            activity.SetEstimates(item.Cost, item.Importance, item.Complexity);
            if (item.IsMilestone || activity.IsMilestone)
            {
                // Turning a milestone on (or leaving it on after the figures changed) zeroes its duration and puts its end on its start.
                activity.SetMilestone(item.IsMilestone);
            }

            if (item.IsNew || activity.Position != item.Position)
            {
                activity.SetPosition(item.Position);
            }
        }

        foreach (var link in linksToAdd)
        {
            await dependencies.AddAsync(link, cancellationToken);
        }

        foreach (var id in deleted)
        {
            await activities.RemoveAsync(byId[id], cancellationToken);
        }
    }

    private async Task<ProjectPlanDto> PlanAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var plan = await scheduleService.GetPlanAsync(projectId, forEditing: true, cancellationToken);
        return plan.IsSuccess ? plan.Value! : throw new InvalidOperationException(plan.Error.Message);
    }

    private Task AuditAsync(string action, Guid revisionId, string details, CancellationToken cancellationToken) =>
        platformService is null
            ? Task.CompletedTask
            : platformService.AuditAsync(action, nameof(ScheduleRevision), revisionId.ToString(), details, cancellationToken);
}
