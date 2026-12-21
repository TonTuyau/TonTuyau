using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TonTuyau.Application.RunLogs;
using TonTuyau.Infrastructure.RunLogs;

namespace TonTuyau.Infrastructure.UnitTests;

/// <summary>The runs' log lines while PostgreSQL can't be reached (2.3.1): kept, and never the backend's end.</summary>
public sealed class RunLogWriterTests
{
    [Fact]
    public async Task Lines_wait_while_the_database_is_away_as_EF_Core_says_it()
    {
        AwayOnce repository = new();
        ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRunLogRepository>(repository)
            .BuildServiceProvider();
        await using (services)
        {
            using RunLogWriter writer = new(services.GetRequiredService<IServiceScopeFactory>(), services);
            await writer.StartAsync(TestContext.Current.CancellationToken);
            writer.Add(new RunLogLine(
                0,
                "run-20261221T080000Z-abcdef",
                DateTimeOffset.UnixEpoch,
                RunLogLevel.Information,
                "Listing."));

            await repository.Refused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await writer.StopAsync(TestContext.Current.CancellationToken);

            Assert.True(writer.ExecuteTask?.IsCompletedSuccessfully);
            Assert.Single(repository.Written);
        }
    }

    /// <summary>Refuses the first batch, the way EF Core reports a connection refused; takes the next ones.</summary>
    private sealed class AwayOnce : IRunLogRepository
    {
        public TaskCompletionSource Refused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<RunLogLine> Written { get; } = [];

        public Task AddAsync(IReadOnlyList<RunLogLine> lines, CancellationToken cancellationToken)
        {
            if (Refused.TrySetResult())
            {
                throw new InvalidOperationException(
                    "An exception has been raised that is likely due to a transient failure.",
                    new NpgsqlException("Failed to connect"));
            }

            Written.AddRange(lines);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<RunLogLine>> GetAsync(
            string runId,
            long afterId,
            int count,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RunLogLine>>(Written);
    }
}
