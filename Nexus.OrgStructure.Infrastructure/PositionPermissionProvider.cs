using Microsoft.EntityFrameworkCore;
using NexusCore.Application.Identity.Interfaces;

namespace Nexus.OrgStructure.Infrastructure;

/// <summary>
/// The permissions a user gets from the posts they hold now (the position's and the post's own), and,
/// while a stand-in (جانشین) is on, from the post they stand in for. Several posts: all of them
/// together. Nothing comes from the position above, from a post not held yet or already left, or from
/// an inactive position. It is asked on every request, so an appointment that starts or ends on a set
/// day changes access by itself on that day.
/// </summary>
public sealed class PositionPermissionProvider(OrgStructureDbContext dbContext, TimeProvider? clock = null) : IPositionPermissionProvider
{
    public Task<IReadOnlyList<string>> GetPermissionNamesAsync(Guid userId, CancellationToken cancellationToken) =>
        GetPermissionNamesAsync(userId, null, cancellationToken);

    /// <summary>
    /// Asked on every authenticated request, so it is the short path: the posts that count (held now, plus stood in for) are decided
    /// by the same rules as <see cref="GrantsAsync"/>, but the names are read in ONE statement and no titles or labels are fetched
    /// (only the "who granted this" screen needs those). A user with no post costs one query.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetPermissionNamesAsync(Guid userId, IReadOnlyCollection<Guid>? onlyPosts, CancellationToken cancellationToken)
    {
        var (heldPosts, standingForPosts) = await CountingPostsAsync(userId, onlyPosts, cancellationToken);
        var postIds = heldPosts.Concat(standingForPosts).ToList();
        if (postIds.Count == 0)
        {
            return [];
        }

        // Only an active position's posts count, and a position's permission only for the company the post is in while the
        // position is still for that company (a leftover row never counts).
        var posts = dbContext.UnitPositions.IgnoreQueryFilters().Where(x => postIds.Contains(x.Id))
            .Join(dbContext.Positions.IgnoreQueryFilters().Where(p => p.IsActive), x => x.PositionId, p => p.Id, (x, p) => x);
        var byPosition = posts.Join(
                dbContext.PositionPermissions.IgnoreQueryFilters()
                    .Where(pp => dbContext.PositionCompanies.IgnoreQueryFilters().Any(link => link.PositionId == pp.PositionId && link.CompanyId == pp.CompanyId)),
                x => new { x.PositionId, x.CompanyId }, pp => new { pp.PositionId, pp.CompanyId }, (x, pp) => pp.PermissionName);
        var byPost = posts.Join(dbContext.UnitPositionPermissions.IgnoreQueryFilters(), x => x.Id, up => up.UnitPositionId, (x, up) => up.PermissionName);
        return await byPosition.Concat(byPost).Distinct().ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetGrantingPositionsAsync(Guid userId, CancellationToken cancellationToken) =>
        (await GrantsAsync(userId, null, cancellationToken))
            .GroupBy(grant => grant.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group.Select(grant => grant.Label).Distinct().OrderBy(label => label).ToList(), StringComparer.Ordinal);

    private sealed record Grant(string Name, string Label);

    /// <summary>The posts whose permissions count now: those held, and those stood in for (by the rules in the class summary).</summary>
    private async Task<(List<Guid> Held, List<Guid> StandingFor)> CountingPostsAsync(Guid userId, IReadOnlyCollection<Guid>? onlyPosts, CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();

        // The posts held now. Not filtered by organization: the user id alone names them.
        var held = await dbContext.UserPositions.IgnoreQueryFilters()
            .Where(x => x.UserId == userId && (x.StartDate == null || x.StartDate <= now) && (x.EndDate == null || now < x.EndDate))
            .Select(x => x.UnitPositionId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (held.Count == 0)
        {
            return ([], []);
        }

        // Working as one post (or one unit's posts): only those count, and only the stand-ins they carry. A choice
        // that matches nothing held now (left, ended) is ignored, so it can narrow but never add.
        if (onlyPosts is { Count: > 0 } && held.Where(onlyPosts.Contains).ToList() is { Count: > 0 } chosen)
        {
            held = chosen;
        }

        // Posts stood in for: a dated stand-in in its time, an undated one while the vacant post has no holder.
        var standIns = await dbContext.PostActings.IgnoreQueryFilters().AsNoTracking()
            .Where(x => held.Contains(x.ActingPostId))
            .ToListAsync(cancellationToken);
        var undated = standIns.Where(x => !x.IsDated).Select(x => x.VacantPostId).Distinct().ToList();
        var occupied = undated.Count == 0
            ? new HashSet<Guid>()
            : (await dbContext.UserPositions.IgnoreQueryFilters()
                .Where(x => undated.Contains(x.UnitPositionId) && (x.StartDate == null || x.StartDate <= now) && (x.EndDate == null || now < x.EndDate))
                .Select(x => x.UnitPositionId)
                .Distinct()
                .ToListAsync(cancellationToken)).ToHashSet();
        var standingFor = standIns
            .Where(x => x.IsOnAt(now, postVacant: !occupied.Contains(x.VacantPostId)))
            .Select(x => x.VacantPostId)
            .Distinct()
            .Except(held)
            .ToList();

        return (held, standingFor);
    }

    private async Task<List<Grant>> GrantsAsync(Guid userId, IReadOnlyCollection<Guid>? onlyPosts, CancellationToken cancellationToken)
    {
        var (held, standingFor) = await CountingPostsAsync(userId, onlyPosts, cancellationToken);
        var postIds = held.Concat(standingFor).ToList();
        if (postIds.Count == 0)
        {
            return [];
        }

        var posts = await dbContext.UnitPositions.IgnoreQueryFilters()
            .Where(x => postIds.Contains(x.Id))
            .Join(dbContext.Positions.IgnoreQueryFilters().Where(p => p.IsActive), x => x.PositionId, p => p.Id,
                (x, p) => new { PostId = x.Id, x.PositionId, x.CompanyId, p.Title, x.Code })
            .ToListAsync(cancellationToken);
        if (posts.Count == 0)
        {
            return [];
        }

        var positionIds = posts.Select(x => x.PositionId).Distinct().ToList();
        var activePostIds = posts.Select(x => x.PostId).ToList();
        // A position's permissions are per company: only the ones of the company the post is in count.
        var companyIds = posts.Select(x => x.CompanyId).Distinct().ToList();
        // ...and only while the position is still for that company (a leftover row never counts).
        var byPosition = await dbContext.PositionPermissions.IgnoreQueryFilters()
            .Where(x => positionIds.Contains(x.PositionId) && companyIds.Contains(x.CompanyId)
                && dbContext.PositionCompanies.IgnoreQueryFilters().Any(link => link.PositionId == x.PositionId && link.CompanyId == x.CompanyId))
            .Select(x => new { x.CompanyId, x.PositionId, x.PermissionName })
            .ToListAsync(cancellationToken);
        var byPost = await dbContext.UnitPositionPermissions.IgnoreQueryFilters()
            .Where(x => activePostIds.Contains(x.UnitPositionId))
            .Select(x => new { x.UnitPositionId, x.PermissionName })
            .ToListAsync(cancellationToken);

        var grants = new List<Grant>();
        foreach (var post in posts)
        {
            var prefix = standingFor.Contains(post.PostId) ? "جانشین " : string.Empty;
            var label = $"{prefix}{post.Title}" + (string.IsNullOrWhiteSpace(post.Code) ? string.Empty : $" ({post.Code})");
            grants.AddRange(byPosition.Where(x => x.PositionId == post.PositionId && x.CompanyId == post.CompanyId).Select(x => new Grant(x.PermissionName, label)));
            grants.AddRange(byPost.Where(x => x.UnitPositionId == post.PostId).Select(x => new Grant(x.PermissionName, label)));
        }

        return grants;
    }
}
