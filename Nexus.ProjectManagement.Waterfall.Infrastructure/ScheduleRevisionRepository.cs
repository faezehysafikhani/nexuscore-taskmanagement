using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Infrastructure;

public sealed class ScheduleRevisionRepository(WaterfallDbContext dbContext, NexusCore.SharedKernel.Interfaces.ICurrentUserContext? currentUser = null) : IScheduleRevisionRepository
{
    public Task<ScheduleRevision?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        // By id, only within the signed-in user's organization (no user, e.g. a background job: unrestricted).
        var tenant = currentUser?.TenantId;
        return dbContext.ScheduleRevisions.SingleOrDefaultAsync(revision => revision.Id == id && (tenant == null || revision.TenantId == tenant), cancellationToken);
    }

    public async Task<IReadOnlyList<ScheduleRevisionBrief>> ListBriefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var tenant = currentUser?.TenantId;
        return await dbContext.ScheduleRevisions.AsNoTracking()
            .Where(revision => ids.Contains(revision.Id) && (tenant == null || revision.TenantId == tenant))
            .Select(revision => new ScheduleRevisionBrief(revision.Id, revision.ProjectId, revision.AddedCount, revision.ChangedCount, revision.RemovedCount, revision.Status))
            .ToListAsync(cancellationToken);
    }

    public Task<ScheduleRevision?> GetPendingAsync(Guid projectId, CancellationToken cancellationToken) =>
        dbContext.ScheduleRevisions.FirstOrDefaultAsync(
            revision => revision.ProjectId == projectId && revision.Status == ScheduleRevisionStatus.Pending, cancellationToken);

    public async Task<ScheduleRevision?> GetLastUnappliedAsync(Guid projectId, CancellationToken cancellationToken)
    {
        // The newest decided revision of the project, when it was not applied (an applied one after it supersedes the refusal).
        var rows = await dbContext.ScheduleRevisions.AsNoTracking()
            .Where(revision => revision.ProjectId == projectId && revision.Status != ScheduleRevisionStatus.Pending)
            .Select(revision => new { revision.Id, revision.Status, revision.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var newest = rows.OrderByDescending(row => row.CreatedAtUtc).FirstOrDefault();
        if (newest is null || newest.Status == ScheduleRevisionStatus.Applied)
        {
            return null;
        }

        return await dbContext.ScheduleRevisions.AsNoTracking().SingleAsync(revision => revision.Id == newest.Id, cancellationToken);
    }

    public Task<bool> HasPendingAsync(Guid projectId, CancellationToken cancellationToken) =>
        dbContext.ScheduleRevisions.AsNoTracking().AnyAsync(
            revision => revision.ProjectId == projectId && revision.Status == ScheduleRevisionStatus.Pending, cancellationToken);

    public async Task AddAsync(ScheduleRevision revision, CancellationToken cancellationToken) =>
        await dbContext.ScheduleRevisions.AddAsync(revision, cancellationToken);
}
