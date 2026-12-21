using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TonTuyau.Application.Sync;
using TonTuyau.Infrastructure.Accounts;
using TonTuyau.Infrastructure.Runs;
using TonTuyau.IntegrationTests.Support;

namespace TonTuyau.IntegrationTests.Steps;

[Binding]
public sealed class SyncStateSteps(ScenarioState state) : IAsyncDisposable
{
    private ISyncLease? _first;
    private ISyncLease? _second;
    private bool _tried;

    private ISyncStateStore Store => state.Backend.Services.GetRequiredService<ISyncStateStore>();

    [Given("leases last {int} seconds and are renewed every {int} ms")]
    public void LeaseTiming(int leaseSeconds, int renewMs)
    {
        SyncLockSettings timing = new(TimeSpan.FromSeconds(leaseSeconds), TimeSpan.FromMilliseconds(renewMs));
        state.ServiceOverrides.Add(services => services.Replace(ServiceDescriptor.Singleton(timing)));

        // The Background already started a backend: restart it so the new timing applies.
        state.StopBackend();
        Assert.Equal(timing, state.Backend.Services.GetRequiredService<SyncLockSettings>());
    }

    [Given("a run holds the lock")]
    public async Task ASyncHoldsTheLock()
    {
        _first = await Store.TryAcquireLockAsync(SyncMode.Import, SyncTrigger.Cli, CancellationToken.None);
        Assert.NotNull(_first);
    }

    [Given("a run crashed while holding the lock, and its lease expired a minute ago")]
    public Task CrashedExpired() => WriteLockAsync(DateTimeOffset.UtcNow.AddMinutes(-1));

    [Given("a run crashed while holding the lock, and its lease runs for another {int} minutes")]
    public Task CrashedRunning(int minutes) => WriteLockAsync(DateTimeOffset.UtcNow.AddMinutes(minutes));

    [Given("a run crashed while holding the lock, and its lease runs for another {int} seconds")]
    public Task CrashedRunningSeconds(int seconds) => WriteLockAsync(DateTimeOffset.UtcNow.AddSeconds(seconds));

    [When("another run tries to take the lock")]
    public async Task AnotherSyncTries()
    {
        _second = await Store.TryAcquireLockAsync(SyncMode.Import, SyncTrigger.Cli, CancellationToken.None);
        _tried = true;
    }

    [When("the first run releases the lock")]
    public async Task FirstReleases()
    {
        await _first!.DisposeAsync();
        _first = null;
    }

    [When("{int} seconds pass")]
    public static Task SecondsPass(int seconds) => Task.Delay(TimeSpan.FromSeconds(seconds));

    [When("another process overwrites the lock")]
    public Task Overwrite() => WriteLockAsync(DateTimeOffset.UtcNow.AddMinutes(10));

    [Then("it gets the lock")]
    public void GetsIt()
    {
        Assert.True(_tried);
        Assert.NotNull(_second);
    }

    [Then("it doesn't get the lock")]
    public void DoesNotGetIt()
    {
        Assert.True(_tried);
        Assert.Null(_second);
    }

    [Then("the lock still belongs to the first run")]
    public async Task StillFirst()
    {
        SyncLockInfo? holder = await Store.GetLockAsync(CancellationToken.None);
        Assert.Equal(_first!.Info.Owner, holder?.Owner);
        Assert.True(holder!.LeaseUntil > DateTimeOffset.UtcNow);
        Assert.False(_first.Lost.IsCancellationRequested);
    }

    [Then("another run still can't take the lock")]
    public async Task StillCannot()
    {
        await AnotherSyncTries();
        DoesNotGetIt();
    }

    [Then("the first run is told within {int} seconds that it lost the lock")]
    public async Task ToldLost(int seconds)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!_first!.Lost.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.True(_first.Lost.IsCancellationRequested);
    }

    [When("these runs are saved:")]
    public async Task SaveRuns(DataTable table)
    {
        foreach (DataTableRow? row in table.Rows)
        {
            SyncRun run = new()
            {
                Id = row["id"],
                Mode = Enum.Parse<SyncMode>(row["mode"], ignoreCase: true),
                Trigger = SyncTrigger.Cli,
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(
                    -int.Parse(row["started minutes ago"], System.Globalization.CultureInfo.InvariantCulture)),
                Outcome = Enum.Parse<SyncOutcome>(row["outcome"], ignoreCase: true),
            };
            await Store.SaveRunAsync(run, CancellationToken.None);
        }
    }

    /// <summary>What a backend killed in the middle of a run leaves: the run recorded as going on.</summary>
    [Given("the backend crashed in the middle of the {word} run {string}, started at {string}")]
    public Task Crashed(string mode, string id, string startedAt) =>
        Store.SaveRunAsync(
            new SyncRun
            {
                Id = id,
                Mode = Enum.Parse<SyncMode>(mode, ignoreCase: true),
                Trigger = SyncTrigger.Scheduler,
                StartedAt = DateTimeOffset.Parse(startedAt, System.Globalization.CultureInfo.InvariantCulture),
                Outcome = SyncOutcome.Running,
            },
            CancellationToken.None);

    [When("the interrupted runs are closed")]
    public Task CloseInterrupted() => Store.CloseInterruptedRunsAsync(CancellationToken.None);

    [Then("the run {string} is {word}")]
    public async Task RunIs(string id, string outcome)
    {
        SyncRun? run = await Store.GetRunAsync(id, CancellationToken.None);
        Assert.NotNull(run);
        Assert.Equal(Enum.Parse<SyncOutcome>(outcome, ignoreCase: true), run.Outcome);
        Assert.Equal(run.Outcome == SyncOutcome.Running, run.FinishedAt is null);
    }

    [Then("the run {string} becomes {word} within {int} seconds")]
    public async Task RunBecomes(string id, string outcome, int seconds)
    {
        SyncOutcome expected = Enum.Parse<SyncOutcome>(outcome, ignoreCase: true);
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while ((await Store.GetRunAsync(id, CancellationToken.None))?.Outcome != expected
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        await RunIs(id, outcome);
    }

    [Then("the run {string} says it was interrupted")]
    public async Task RunSaysWhy(string id)
    {
        SyncRun? run = await Store.GetRunAsync(id, CancellationToken.None);
        Assert.StartsWith("Interrupted:", run?.Error, StringComparison.Ordinal);
    }

    [Then("the recent runs are {string}")]
    public async Task RecentRuns(string ids)
    {
        IReadOnlyList<SyncRun> runs = await Store.GetRecentRunsAsync(10, CancellationToken.None);
        Assert.Equal(ids, string.Join(", ", runs.Select(r => r.Id)));
    }

    [When("the art {string} is pending")]
    public Task ArtPending(string paths) =>
        Store.SavePendingArtAsync(Split(paths).ToHashSet(StringComparer.Ordinal), CancellationToken.None);

    [Then("the pending art is {string}")]
    public async Task PendingArtIs(string paths)
    {
        IReadOnlySet<string> pending = await Store.GetPendingArtAsync(CancellationToken.None);
        Assert.Equal(Split(paths), pending.Order(StringComparer.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        if (_first is not null)
        {
            await _first.DisposeAsync();
        }

        if (_second is not null)
        {
            await _second.DisposeAsync();
        }
    }

    private static string[] Split(string list) =>
        list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Writes the lock's row directly, as another (or a crashed) process would have left it.</summary>
    private async Task WriteLockAsync(DateTimeOffset leaseUntil)
    {
        await using AsyncServiceScope scope = state.Backend.Services.CreateAsyncScope();
        TonTuyauDbContext db = scope.ServiceProvider.GetRequiredService<TonTuyauDbContext>();
        await db.SyncLock
            .Where(l => l.Id == SyncLockRow.OnlyId)
            .ExecuteDeleteAsync();
        db.SyncLock.Add(new SyncLockRow
        {
            Owner = "crashed-host/4242/deadbeef",
            Mode = SyncMode.Import,
            Trigger = SyncTrigger.Cli,
            AcquiredAt = leaseUntil.AddMinutes(-10),
            LeaseUntil = leaseUntil,
        });
        await db.SaveChangesAsync();
    }
}
