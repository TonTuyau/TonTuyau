namespace TonTuyau.Application.Sync;

/// <summary>A held run lock. Renewed in the background; disposing it releases the lock.</summary>
public interface ISyncLease : IAsyncDisposable
{
    SyncLockInfo Info { get; }

    /// <summary>Cancelled if the lease couldn't be renewed (someone else holds the lock now): the run must stop.</summary>
    CancellationToken Lost { get; }
}

/// <summary>
/// The runs' state, shared by every process (2.0: in PostgreSQL): the history, the lock, the pictures to copy again.
/// </summary>
public interface ISyncStateStore
{
    /// <summary>
    /// Takes the lock if it's free or its lease has expired (a crashed holder).
    /// </summary>
    /// <returns>The lease, or null when another live process holds the lock.</returns>
    Task<ISyncLease?> TryAcquireLockAsync(SyncMode mode, SyncTrigger trigger, CancellationToken cancellationToken);

    Task<SyncLockInfo?> GetLockAsync(CancellationToken cancellationToken);

    Task SaveRunAsync(SyncRun run, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the runs recorded as going on that nobody runs any more (2.3.1): a run holds the lock while it goes on, so
    /// with the lock free or its lease over, the backend crashed or lost its database before it recorded their end.
    /// Failed, saying so: left <see cref="SyncOutcome.Running"/>, they'd keep the scheduled sync from ever starting.
    /// </summary>
    /// <returns>The runs ended; none while the lock is held.</returns>
    Task<IReadOnlyList<SyncRun>> CloseInterruptedRunsAsync(CancellationToken cancellationToken);

    Task<SyncRun?> GetRunAsync(string id, CancellationToken cancellationToken);

    /// <returns>Most recent first.</returns>
    Task<IReadOnlyList<SyncRun>> GetRecentRunsAsync(int count, CancellationToken cancellationToken);

    /// <returns>TubeArchivist cache paths of art that failed to copy and must be retried.</returns>
    Task<IReadOnlySet<string>> GetPendingArtAsync(CancellationToken cancellationToken);

    Task SavePendingArtAsync(IReadOnlySet<string> paths, CancellationToken cancellationToken);
}

/// <summary>Lock timing. Production: 10 min lease renewed every minute (SYNC_DESIGN.md); tests use seconds.</summary>
public sealed record SyncLockSettings(TimeSpan Lease, TimeSpan RenewEvery)
{
    public static readonly SyncLockSettings Default = new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1));
}
