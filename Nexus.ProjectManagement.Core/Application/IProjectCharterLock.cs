using System.Collections.Concurrent;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// One change to a project's charter at a time: saving the charter and sending it for approval take the project's turn, so they
/// cannot interleave. Without it a save read before the charter was sent could be written after it was sent (changing what the
/// approvers are looking at), and two sends at the same moment could each start an approval. With it, whichever comes second sees
/// the state the first left (a charter already with the approvers is refused as always).
/// </summary>
public interface IProjectCharterLock
{
    /// <summary>Waits for the project's turn; null when it did not come in time (the project is being changed by someone else).</summary>
    Task<IAsyncDisposable?> EnterAsync(Guid projectId, CancellationToken cancellationToken);
}

/// <summary>Within this process only (one server, and the tests). The infrastructure registers the database-wide lock for SQL Server.</summary>
public sealed class InProcessProjectCharterLock : IProjectCharterLock
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    public static async Task<IAsyncDisposable?> TakeAsync(Guid projectId, TimeSpan wait, CancellationToken cancellationToken)
    {
        var gate = Gates.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        return await gate.WaitAsync(wait, cancellationToken) ? new Release(gate) : null;
    }

    public Task<IAsyncDisposable?> EnterAsync(Guid projectId, CancellationToken cancellationToken) => TakeAsync(projectId, Wait, cancellationToken);

    private sealed class Release(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}
