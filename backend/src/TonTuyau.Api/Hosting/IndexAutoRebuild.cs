using TonTuyau.Application.Store;
using TonTuyau.Application.Sync;

namespace TonTuyau.Api.Hosting;

/// <summary>
/// After an upgrade whose index definitions changed, or a rebuild cut short (2.3.1: the backend was killed), rebuilds
/// the indices once the backend has started (QA10 M5-10), in the background: the site keeps serving the current
/// generation meanwhile, readiness stays up. It's a run like the others (same lock, history, log), and since 2.0 it
/// reads only PostgreSQL: it starts with TubeArchivist down or gone. It waits while another run holds the lock, or a
/// killed backend's lease lasts. If it fails, the next import, or `tontuyau index rebuild`, rebuilds first until it
/// succeeds.
/// </summary>
internal sealed partial class IndexAutoRebuild(
    SyncService sync,
    TimeProvider clock,
    ILogger<IndexAutoRebuild> logger) : BackgroundService
{
    /// <summary>How long to wait between checks while Elasticsearch, the indices or the lock aren't there yet.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Never holds up startup: the checks below go to the network.
        await Task.Yield();
        try
        {
            bool waiting = false;
            while (await CheckAsync(stoppingToken).ConfigureAwait(false) == true
                && !await TryRebuildAsync(waiting, stoppingToken).ConfigureAwait(false))
            {
                waiting = true;
                await Task.Delay(RetryDelay, clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <param name="waiting">It waits for the lock already: logged once.</param>
    /// <returns>
    /// False when it's to try again: another run holds the lock (and may rebuild the indices itself), or the database
    /// can't be reached.
    /// </returns>
    private async Task<bool> TryRebuildAsync(bool waiting, CancellationToken stoppingToken)
    {
        if (!waiting)
        {
            LogStarting();
        }

        SyncRun run;
        try
        {
            run = await sync.RebuildAsync(SyncTrigger.Startup, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SyncBusyException || DatabaseErrors.IsOne(ex))
        {
            if (!waiting)
            {
                LogBusy(ex.Message);
            }

            return false;
        }

        if (run.Outcome == SyncOutcome.Succeeded)
        {
            LogDone(run.Id);
        }
        else
        {
            // No error: canceled, i.e. the backend stopped.
            LogFailed(run.Id, run.Error ?? "canceled: the backend stopped");
        }

        return true;
    }

    /// <returns>Whether a rebuild is pending; null when the backend stops before Elasticsearch could be asked.</returns>
    private async Task<bool?> CheckAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                return await sync.IsRebuildPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (SearchStoreException ex)
            {
                LogRetry(ex.Message, RetryDelay.TotalSeconds);
            }

            try
            {
                await Task.Delay(RetryDelay, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The index definitions changed, or a rebuild was cut short: rebuilding the indices now, in the "
            + "background (users keep the current ones meanwhile).")]
    private partial void LogStarting();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Index rebuild {RunId} done: users now read the new indices.")]
    private partial void LogDone(string runId);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Index rebuild {RunId} failed ({Reason}): users keep the current indices; the next import tries "
            + "again.")]
    private partial void LogFailed(string runId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Index rebuild not started now, it waits: {Reason}")]
    private partial void LogBusy(string reason);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Index check not possible yet ({Reason}); retrying in {Seconds} s.")]
    private partial void LogRetry(string reason, double seconds);
}
