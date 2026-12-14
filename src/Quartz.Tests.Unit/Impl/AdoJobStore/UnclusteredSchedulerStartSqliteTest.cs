#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

#nullable enable

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Extensibility;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A scheduler whose store is not clustered, started while a clustered node's check-in row under its name is
/// recent (#4582), through <see cref="IScheduler.Start" /> and the hosted service rather than the store alone:
/// a start that is refused, cancelled or ended by a shutdown leaves the scheduler as it was, and a cancelled
/// one stays a cancellation.
/// </summary>
/// <remarks>
/// Each test begins with a firing in flight, an <c>ACQUIRED</c> trigger and its fired-trigger row, which only
/// the store's start-up recovery undoes: a later start that recovers them ran the full start-up, and one that
/// leaves them took the resume path.
/// </remarks>
public sealed class UnclusteredSchedulerStartSqliteTest
{
    private const string SchedulerName = "orders";

    /// <summary>Event ids of <c>ClusterLog</c>.</summary>
    private const int WaitingForRecentCheckIns = 3526;
    private const int UnclusteredStartRefused = 3527;

    /// <summary>Event ids of <c>ConfigurationLog</c>: the hosted service's failed start, and its stopping the host.</summary>
    private const int DeferredStartFailed = 4038;
    private const int StoppingHost = 4039;

    private static readonly DateTimeOffset Epoch = new(2031, 6, 17, 10, 0, 0, TimeSpan.Zero);

    private SqliteTestDatabase database = null!;
    private RecordingLoggerProvider logs = null!;
    private FakeTimeProvider clock = null!;
    private ServiceProvider provider = null!;
    private IScheduler scheduler = null!;

    [SetUp]
    public async Task BuildScheduler()
    {
        database = new SqliteTestDatabase("unclustered-scheduler-start");
        logs = new RecordingLoggerProvider();
        clock = new FakeTimeProvider(Epoch);

        ServiceCollection services = new();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = SchedulerName);
            q.UseTimeProvider(clock);
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
            });
        });

        provider = services.BuildServiceProvider();
        scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await scheduler.ScheduleJob(
            JobBuilder.Create<NoOpJob>().WithIdentity("close", "nightly").Build(),
            TriggerBuilder.Create().WithIdentity("at-ten", "nightly").StartAt(Epoch.AddYears(1)).Build());
        await provider.GetRequiredService<IJobStore>().AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = Epoch.AddYears(2),
            MaxCount = 1,
            TimeWindow = TimeSpan.FromDays(1),
        });
        (await TriggerState()).Should().Be("ACQUIRED", "the premise: a firing is in flight");

        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        await scheduler.Shutdown();
        await provider.DisposeAsync();
        logs.Dispose();
        database.Dispose();
    }

    /// <summary>
    /// A start cancelled while it waits is a cancellation, not a refusal, and the next start runs the full
    /// start-up rather than the resume path a latched start marker would send it down.
    /// </summary>
    [Test]
    public async Task ACancelledStartIsACancellationAndTheNextStartRunsInFull()
    {
        using CancellationTokenSource cancellation = new();
        Task start = scheduler.Start(cancellation.Token).AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);

        await cancellation.CancelAsync();

        Func<Task> cancelled = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await cancelled.Should().ThrowAsync<OperationCanceledException>("a cancelled start stays a cancellation");
        scheduler.Status.Should().Be(SchedulerStatus.Created);
        (await TriggerState()).Should().Be("ACQUIRED", "nothing of the start-up ran");

        await DeleteCheckIns();
        await scheduler.Start();

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        (await TriggerState()).Should().Be("WAITING", "the next start recovered, which only the full start-up does");
        (await FiredRowCount()).Should().Be(0);
    }

    /// <summary>
    /// A refused start leaves the scheduler <see cref="SchedulerStatus.Created" />, and once the clustered node
    /// has gone a start runs in full.
    /// </summary>
    [Test]
    public async Task ARefusedStartCanBeStartedAgainOnceTheNodeIsGone()
    {
        Task start = scheduler.Start().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await WriteCheckIn("node-b", Epoch.AddSeconds(5));
        await DriveClockUntil(start);

        Func<Task> refused = () => start;
        await refused.Should().ThrowAsync<SchedulerException>().WithMessage("*'node-b'*");
        scheduler.Status.Should().Be(SchedulerStatus.Created);

        // The node shuts down cleanly, which deletes its row.
        await DeleteCheckIns();
        await scheduler.Start();

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        (await TriggerState()).Should().Be("WAITING", "the full start-up ran, recovery included");
    }

    /// <summary>
    /// A shutdown while the start waits ends the wait, rather than leaving it to read a store that is closing
    /// until the row lapses.
    /// </summary>
    [Test]
    public async Task AShutdownWhileTheStartWaitsEndsIt()
    {
        Task start = scheduler.Start().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);

        await scheduler.Shutdown().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Func<Task> ended = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await ended.Should().ThrowAsync<OperationCanceledException>("the clock never moved, so only the shutdown can have ended the wait");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        (await TriggerState()).Should().Be("ACQUIRED", "nothing of the start-up ran");
    }

    /// <summary>
    /// A hosted service that starts its scheduler inline, as one with <c>AwaitApplicationStarted = false</c>
    /// does, swallows a start the host cancels, as it does any cancelled start.
    /// </summary>
    [Test]
    public async Task AHostedServiceStartingInlineSwallowsACancelledStart()
    {
        QuartzHostedService hosted = new(
            new Lifetime(),
            provider,
            new Monitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        using CancellationTokenSource cancellation = new();
        Task starting = hosted.StartAsync(cancellation.Token);
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, starting);

        await cancellation.CancelAsync();

        Func<Task> act = () => starting.WaitAsync(TimeSpan.FromSeconds(30));
        await act.Should().NotThrowAsync("a cancelled start is a cancellation, and the host's start is not failed for it");
        scheduler.Status.Should().Be(SchedulerStatus.Created);

        await hosted.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// Under the hosted default, <c>AwaitApplicationStarted</c>, the start runs once the application has
    /// started, and a refusal fails that background start as any failure of a start does: the host goes on
    /// running, the scheduler stays <see cref="SchedulerStatus.Created" />, nothing retries, and events 3527 and
    /// 4038 say why, the second naming the scheduler and carrying the refusal. What <c>operations.md</c> tells
    /// an operator to look for.
    /// </summary>
    [Test]
    public async Task UnderTheHostedDefaultARefusedStartLeavesTheApplicationRunningAndTheSchedulerCreated()
    {
        Lifetime lifetime = new();
        QuartzHostedService hosted = new(lifetime, provider, new Monitor(new QuartzHostedServiceOptions()));

        await RefuseTheHostedStart(hosted, lifetime);

        scheduler.Status.Should().Be(SchedulerStatus.Created, "the refusal leaves the scheduler as it was, and nothing starts it again");
        logs.Entries.Single(x => x.EventId.Id == UnclusteredStartRefused).Level.Should().Be(LogLevel.Error);
        LogEntry failure = logs.Entries.Single(x => x.EventId.Id == DeferredStartFailed);
        failure.Level.Should().Be(LogLevel.Error);
        failure.Message.Should().Contain($"'{SchedulerName}'");
        failure.Exception.Should().BeOfType<Quartz.Core.SchedulerStartRefusedException>();
        Logged(StoppingHost).Should().Be(0, "Ignore, the default, keeps the application running");
        lifetime.StopRequested.Should().BeFalse();

        Func<Task> stop = () => hosted.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        await stop.Should().NotThrowAsync("the host stops as it would after any start that failed in the background");
    }

    /// <summary>
    /// The same refusal under <see cref="SchedulerStartFailureBehavior.StopHost" />: 4038, then 4039 and a request
    /// to stop the host, whose stop shuts the scheduler down and then throws the refusal, so the process exits
    /// non-zero.
    /// </summary>
    [Test]
    public async Task UnderStopHostARefusedStartStopsTheHost_AndItsStopThrowsTheRefusal()
    {
        Lifetime lifetime = new();
        QuartzHostedService hosted = new(
            lifetime,
            provider,
            new Monitor(new QuartzHostedServiceOptions { StartFailureBehavior = SchedulerStartFailureBehavior.StopHost }));

        await RefuseTheHostedStart(hosted, lifetime);

        Logged(DeferredStartFailed).Should().Be(1);
        logs.Entries.Single(x => x.EventId.Id == StoppingHost).Level.Should().Be(LogLevel.Critical);
        lifetime.StopRequested.Should().BeTrue("StopHost asks the host to stop");

        Func<Task> stop = () => hosted.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        await stop.Should().ThrowAsync<Quartz.Core.SchedulerStartRefusedException>("the host's stop fails with the refusal, so it does not look like a clean stop");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "the scheduler is shut down before the refusal is thrown");
    }

    /// <summary>
    /// A scheduler the application shuts down while its hosted start waits for a clustered node's row: the
    /// start ends cancelled by the store's shutdown, while the host's stopping token is unsignalled. Not a
    /// failed start: no 4038, and <see cref="SchedulerStartFailureBehavior.StopHost" /> does not stop the host.
    /// </summary>
    [Test]
    public async Task ASchedulerShutDownDuringTheHostedStartWaitIsNotAFailedStart()
    {
        Lifetime lifetime = new();
        QuartzHostedService hosted = new(
            lifetime,
            provider,
            new Monitor(new QuartzHostedServiceOptions { StartFailureBehavior = SchedulerStartFailureBehavior.StopHost }));

        await hosted.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        lifetime.SetStarted();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, hosted.startupTask!);

        await scheduler.Shutdown().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Func<Task> deferred = () => hosted.startupTask!.WaitAsync(TimeSpan.FromSeconds(30));
        await deferred.Should().NotThrowAsync("the clock never moved, so only the shutdown can have ended the wait, and the hosted service observes it");

        Logged(DeferredStartFailed).Should().Be(0, "the application shut the scheduler down: nothing failed");
        Logged(StoppingHost).Should().Be(0);
        lifetime.StopRequested.Should().BeFalse();

        Func<Task> stop = () => hosted.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        await stop.Should().NotThrowAsync();
    }

    /// <summary>
    /// Starts the hosted service, lets the application start, and has a clustered node check in while the start
    /// waits, so the start is refused; returns once the hosted service has handled the refusal.
    /// </summary>
    private async Task RefuseTheHostedStart(QuartzHostedService hosted, Lifetime lifetime)
    {
        await hosted.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        lifetime.SetStarted();

        await Until(() => Logged(WaitingForRecentCheckIns) > 0, hosted.startupTask!);
        await WriteCheckIn("node-b", Epoch.AddSeconds(5));
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (Logged(UnclusteredStartRefused) == 0)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "the start reads the rows each second and is refused on the advance");
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(hosted.startupTask!, Task.Delay(20));
        }

        // The deferred start ends once it has logged the refusal and acted on it.
        await hosted.startupTask!.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private async Task DriveClockUntil(Task start)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!start.IsCompleted)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "a start waits at most until the last recent row lapses");
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(start, Task.Delay(20));
        }
    }

    private static async Task Until(Func<bool> condition, Task start)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            start.IsCompleted.Should().BeFalse("the start should be waiting, not finished");
            DateTime.UtcNow.Should().BeBefore(giveUp);
            await Task.Delay(10);
        }
    }

    private int Logged(int eventId) => logs.Entries.Count(x => x.EventId.Id == eventId);

    private async Task WriteCheckIn(string instanceId, DateTimeOffset checkedIn)
    {
        await Execute(
            "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL, QUARTZ_VERSION) "
            + "VALUES (@scheduler, @node, @checkedIn, 7500, '4.11') "
            + "ON CONFLICT (SCHED_NAME, INSTANCE_NAME) DO UPDATE SET LAST_CHECKIN_TIME = @checkedIn",
            ("@scheduler", SchedulerName),
            ("@node", instanceId),
            ("@checkedIn", checkedIn.UtcTicks));
    }

    private Task DeleteCheckIns() => Execute("DELETE FROM QRTZ_SCHEDULER_STATE");

    private async Task Execute(string sql, params (string Name, object Value)[] parameters)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> FiredRowCount()
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM QRTZ_FIRED_TRIGGERS";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task<string> TriggerState()
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = 'at-ten'";
        return (string) (await command.ExecuteScalarAsync())!;
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource started = new();

        public CancellationToken ApplicationStarted => started.Token;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public bool StopRequested { get; private set; }

        public void SetStarted() => started.Cancel();

        public void StopApplication() => StopRequested = true;
    }

    private sealed class Monitor(QuartzHostedServiceOptions options) : IOptionsMonitor<QuartzHostedServiceOptions>
    {
        public QuartzHostedServiceOptions CurrentValue => options;

        public QuartzHostedServiceOptions Get(string? name) => options;

        public IDisposable? OnChange(Action<QuartzHostedServiceOptions, string?> listener) => null;
    }
}
