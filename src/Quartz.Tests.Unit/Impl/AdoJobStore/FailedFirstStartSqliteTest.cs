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

using System.Data.Common;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// The persistent store's start failing at each of its stages, and the next start continuing it: the store
/// released what the failed start had set up, the next one runs what had not run and nothing twice, and the
/// scheduler then recovers, handles a misfire and, clustered, checks in.
/// </summary>
/// <remarks>
/// <para>
/// Each test begins with a firing an earlier run left in flight, an <c>ACQUIRED</c> trigger and its fired-trigger
/// row, which only the start-up recovery undoes: unclustered, <c>RecoverJobs</c>; clustered, the first check-in.
/// A misfired trigger is stored after the failed start, so the start that completes has to handle it.
/// </para>
/// <para>
/// A database that is down, and one that fails in the middle of recovery, are real failures, injected through the
/// connection provider and the driver delegate. A store that is clustered reports a failed first check-in and goes
/// on, so no database fault fails its start; the two stages after its loops have started fail through the store's
/// own seams, as a thread that cannot be created would. SQLite is never clustered, so the store is told it is once
/// it has initialized; its locks are in process, which one node is all a test needs.
/// </para>
/// </remarks>
public sealed class FailedFirstStartSqliteTest
{
    private const string SchedulerName = "orders";
    private const string InstanceId = "node-a";
    private const string Group = "nightly";

    /// <summary>Event id of <c>ClusterLog.SchedulerStateKeptForRunningCheckIn</c>.</summary>
    private const int SchedulerStateKeptForRunningCheckIn = 3524;

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private SqliteTestDatabase database = null!;
    private ServiceProvider? provider;
    private IScheduler scheduler = null!;
    private FaultyStartStore store = null!;
    private FaultySqliteDelegate driverDelegate = null!;
    private FlakyDbProvider connections = null!;
    private MisfireListener misfires = null!;
    private RecordingLoggerProvider logs = null!;

    /// <summary>Where the first start fails.</summary>
    public enum Stage
    {
        /// <summary>The database refuses every connection: the recovery cannot begin.</summary>
        DatabaseDown,

        /// <summary>The recovery fails part-way, after it has reset the trigger, which its rollback undoes.</summary>
        InRecovery,

        /// <summary>A clustered store's check-in loop has started, and has checked in and recovered.</summary>
        AfterClusterManager,

        /// <summary>The misfire handler's loop has started, as last of all.</summary>
        AfterMisfireHandler,
    }

    [SetUp]
    public void CreateDatabase()
    {
        database = new SqliteTestDatabase("failed-first-start");
        logs = new RecordingLoggerProvider();
    }

    [TearDown]
    public async Task ShutDown()
    {
        if (provider is not null)
        {
            await scheduler.Shutdown();
            await provider.DisposeAsync();
            provider = null;
        }

        logs.Dispose();
        database.Dispose();
    }

    [TestCase(Stage.DatabaseDown)]
    [TestCase(Stage.InRecovery)]
    [TestCase(Stage.AfterMisfireHandler)]
    public async Task AnUnclusteredStartThatFailedIsContinuedByTheNext(Stage stage)
    {
        await FailThenStart(stage, clustered: false);

        driverDelegate.RecoveryRuns.Should().Be(stage == Stage.InRecovery ? 2 : 1,
            "a recovery that committed is not run again, and one that rolled back runs in full");
    }

    [TestCase(Stage.AfterClusterManager)]
    [TestCase(Stage.AfterMisfireHandler)]
    public async Task AClusteredStartThatFailedIsContinuedByTheNext(Stage stage)
    {
        await FailThenStart(stage, clustered: true);

        store.ClusterManagers.Should().HaveCount(2, "the failed start's check-in loop was stopped, and the next start runs one again");
        (await CheckInRow()).Should().NotBeNull("the next start's first check-in wrote the node's row");
    }

    /// <summary>
    /// A shutdown after a start that failed, with no start after it, finds nothing of that start running: the
    /// store stopped the loops it had started when the start failed, and the node had left the cluster.
    /// </summary>
    [Test]
    public async Task AShutdownAfterAFailedStartLeavesNothingRunning()
    {
        await Build(clustered: true);
        await SeedAFiringInFlight(clustered: true);
        store.FailOnceAfter(Stage.AfterMisfireHandler);

        Func<Task> failed = () => scheduler.Start().AsTask().WaitAsync(patience);
        await failed.Should().ThrowAsync<InvalidOperationException>();
        await NothingOfTheStartRuns(clustered: true);

        await scheduler.Shutdown().AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        store.RunningMisfireHandler.Should().BeNull();
        store.RunningClusterManager.Should().BeNull();
        store.MisfireHandlers.Should().AllSatisfy(x => x.ScansEnded.Should().BeTrue());
        store.ClusterManagers.Should().AllSatisfy(x => x.CheckInsEnded.Should().BeTrue());
        (await CheckInRow()).Should().BeNull();
    }

    /// <summary>
    /// A start-up that returns after the store was shut down beside it, as one past the scheduler's wait for it
    /// does, stops the loop it then started and fails as a start the shutdown ended.
    /// </summary>
    [Test]
    public async Task AStartUpTheStoreWasShutDownBesideStopsWhatItStarted()
    {
        await Build(clustered: false);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        store.HoldBeforeTheMisfireHandler(entered, release);

        Task start = Task.Run(() => store.SchedulerStarted().AsTask());
        await entered.Task.WaitAsync(patience);
        await store.Shutdown();
        release.Set();

        Func<Task> ended = () => start.WaitAsync(patience);
        await ended.Should().ThrowAsync<SchedulerStartCancelledException>().WithMessage("*shut down while its store was starting*");
        store.RunningMisfireHandler.Should().BeNull("the start-up stopped the misfire handler it started after the store had shut down");
        await Until(() => store.MisfireHandlers.TrueForAll(x => x.ScansEnded));
    }

    /// <summary>
    /// A clustered store shut down during its first check-in, by a shutdown whose token ran out, as a host's stop
    /// past its budget does: the check-in ends on the shutdown, no check-in thread is left, and no row either.
    /// </summary>
    /// <remarks>
    /// The check-in loop's thread is a foreground one unless <c>UseBackgroundThreads</c> is set, so a thread left
    /// here keeps the process from exiting after the host has stopped.
    /// </remarks>
    [Test]
    public async Task AClusteredStoreShutDownDuringItsFirstCheckInLeavesNoThreadAndNoRow()
    {
        await Build(clustered: true);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driverDelegate.HoldTheNextCheckInRead(entered, release);

        Task start = scheduler.Start().AsTask();
        await entered.Task.WaitAsync(patience);

        await scheduler.Shutdown(cancellationToken: new CancellationToken(canceled: true)).AsTask().WaitAsync(patience);
        release.TrySetResult();

        Func<Task> ended = () => start.WaitAsync(patience);
        await ended.Should().ThrowAsync<OperationCanceledException>();
        store.ClusterManagers.Should().ContainSingle().Which.ThreadReleased.Should().BeTrue(
            "the check-in returned after the shutdown, and a thread made then is released");
        await Until(() => store.MisfireHandlers.TrueForAll(x => x.ScansEnded));
        (await CheckInRow()).Should().BeNull("a node that never started leaves no row for its peers to recover");
    }

    /// <summary>
    /// A first check-in that ignores its cancellation and outlasts the cluster manager's wait for it, as one on a
    /// provider with its commit under way does: the store says it keeps the node's row (event 3524), since the
    /// check-in may still write it, for a peer to recover; and no thread is left.
    /// </summary>
    /// <remarks>
    /// Over SQLite the check-in writes nothing once released: the store's shutdown has closed the in-process lock
    /// it holds. A provider whose lock is in the database can commit it, which is the row the log speaks of.
    /// </remarks>
    [Test]
    public async Task AFirstCheckInPastTheShutdownsWaitIsSaidAndLeavesNoThread()
    {
        await Build(clustered: true);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driverDelegate.HoldTheNextCheckInRead(entered, release, ignoresCancellation: true);

        Task start = scheduler.Start().AsTask();
        await entered.Task.WaitAsync(patience);

        await scheduler.Shutdown(cancellationToken: new CancellationToken(canceled: true)).AsTask().WaitAsync(patience);
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == SchedulerStateKeptForRunningCheckIn,
            "the shutdown stopped waiting for a check-in that may still write the node's row");
        release.TrySetResult();

        Func<Task> ended = () => start.WaitAsync(patience);
        await ended.Should().ThrowAsync<OperationCanceledException>();
        store.ClusterManagers.Should().ContainSingle().Which.ThreadReleased.Should().BeTrue(
            "the check-in returned after the shutdown, and Initialize made no thread then");
    }

    /// <summary>
    /// A misfire handler whose loop never started, as one a failed start created and left, shuts down: its thread
    /// is released, and there is no loop to wait for.
    /// </summary>
    [Test]
    public async Task AMisfireHandlerWhoseLoopNeverStartedShutsDown()
    {
        MisfireHandler handler = new(TestJobStores.Tx(), NullLogger<MisfireHandler>.Instance);

        Func<Task> shutdown = () => handler.Shutdown().AsTask();

        await shutdown.Should().NotThrowAsync();
        handler.ScansEnded.Should().BeTrue();
    }

    /// <summary>
    /// A cluster manager whose start failed before it made its thread shuts down, with nothing to stop.
    /// </summary>
    [Test]
    public async Task AClusterManagerWhoseLoopNeverStartedShutsDown()
    {
        ClusterManager manager = new(TestJobStores.Tx(), NullLogger<ClusterManager>.Instance);

        Func<Task> shutdown = () => manager.Shutdown();

        await shutdown.Should().NotThrowAsync();
        manager.CheckInsEnded.Should().BeTrue();
    }

    /// <summary>
    /// A loop its thread never picked up, as one a start that failed at once after queueing it leaves when the store
    /// disposes the thread, has ended once its token is cancelled: it never runs, and is never completed either.
    /// </summary>
    [Test]
    public void ALoopCancelledBeforeItsThreadStartedItNeverRuns()
    {
        Task<Task> queued = new(() => Task.CompletedTask);
        queued.Start(new NeverRunningScheduler());
        using CancellationTokenSource loop = new();

        MisfireHandler.NeverRuns(queued, loop.Token).Should().BeFalse("a loop still queued may yet run while its token is not cancelled");

        loop.Cancel();

        queued.Status.Should().Be(TaskStatus.WaitingToRun, "the premise: the thread never picked it up");
        MisfireHandler.NeverRuns(queued, loop.Token).Should().BeTrue("picked up now, it finds its token cancelled and does nothing");
        MisfireHandler.NeverRuns(Task.FromResult(Task.CompletedTask), loop.Token).Should().BeFalse("a loop that started is judged by its own completion");
        MisfireHandler.NeverRuns(dispatch: null, loop.Token).Should().BeFalse("a loop never created is judged by its missing task");
    }

    private async Task FailThenStart(Stage stage, bool clustered)
    {
        await Build(clustered);
        await SeedAFiringInFlight(clustered);

        switch (stage)
        {
            case Stage.DatabaseDown:
                connections.Down = true;
                break;
            case Stage.InRecovery:
                driverDelegate.FailRecoveryOnce();
                break;
            default:
                store.FailOnceAfter(stage);
                break;
        }

        Func<Task> failed = () => scheduler.Start().AsTask().WaitAsync(patience);
        await failed.Should().ThrowAsync<Exception>();

        scheduler.Status.Should().Be(SchedulerStatus.Created);
        (await scheduler.GetMetadata()).RunningSince.Should().BeNull();
        await NothingOfTheStartRuns(clustered);
        if (stage == Stage.InRecovery)
        {
            (await TriggerState("in-flight")).Should().Be("ACQUIRED", "the recovery rolled back");
        }

        connections.Down = false;
        await StoreAMisfiredTrigger();

        await scheduler.Start().AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        store.RunningMisfireHandler.Should().NotBeNull().And.BeSameAs(store.MisfireHandlers[^1]);
        store.MisfireHandlers.Count(x => !x.ScansEnded).Should().Be(1, "one misfire handler runs, the next start's");
        if (clustered)
        {
            store.RunningClusterManager.Should().NotBeNull().And.BeSameAs(store.ClusterManagers[^1]);
            store.ClusterManagers.Count(x => !x.CheckInsEnded).Should().Be(1, "one check-in loop runs, the next start's");
        }
        else
        {
            store.ClusterManagers.Should().BeEmpty();
        }

        (await TriggerState("in-flight")).Should().Be("WAITING", "the earlier run's firing was recovered");
        (await FiredRowCount()).Should().Be(0);
        await misfires.Heard.Task.WaitAsync(patience);
    }

    /// <summary>
    /// Nothing the failed start set up is running: no misfire handler, no check-in loop, no node row, and the
    /// scheduler's own loop never started.
    /// </summary>
    private async Task NothingOfTheStartRuns(bool clustered)
    {
        store.RunningMisfireHandler.Should().BeNull("the store stopped the misfire handler its failed start had started");
        store.RunningClusterManager.Should().BeNull("the store stopped the check-in loop its failed start had started");
        await Until(() => store.MisfireHandlers.All(x => x.ScansEnded) && store.ClusterManagers.All(x => x.CheckInsEnded));
        ((StdScheduler) scheduler).scheduler.schedThread.Running.Should().BeFalse("the loop starts only once the whole start has completed");

        if (clustered)
        {
            (await CheckInRow()).Should().BeNull("a node whose start failed is not running, and has left the cluster");
        }
    }

    private async Task Build(bool clustered)
    {
        driverDelegate = new FaultySqliteDelegate();
        misfires = new MisfireListener();

        ServiceCollection services = new();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = InstanceId;
            });

            // First wins: the persistent store below is configured, and this is the store built.
            q.UseJobStore(serviceProvider => store = ActivatorUtilities.CreateInstance<FaultyStartStore>(serviceProvider));
            q.UsePersistentStore(persistent =>
            {
                // Before UseSqlite, whose delegate registration is try-add.
                persistent.UseDriverDelegate(_ => driverDelegate);
                persistent.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                persistent.UseConnectionProvider(_ => connections = new FlakyDbProvider(new DbProvider("SQLite-Microsoft", database.ConnectionString)));
                persistent.ProvisionSchema();
            });
        });

        provider = services.BuildServiceProvider();
        scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        scheduler.ListenerManager.AddTriggerListener(misfires);
        store.Clustered = clustered;
    }

    /// <summary>
    /// A firing an earlier run of this node left in flight: an <c>ACQUIRED</c> trigger and its fired-trigger row,
    /// and, clustered, the node's row from that run, long lapsed.
    /// </summary>
    private async Task SeedAFiringInFlight(bool clustered)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("close", Group).StoreDurably().Build();
        await scheduler.ScheduleJob(job, TriggerBuilder.Create().WithIdentity("in-flight", Group).ForJob(job).StartAt(now.AddYears(1)).Build());
        await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = now.AddYears(2),
            MaxCount = 1,
            TimeWindow = TimeSpan.FromDays(1),
        });

        (await TriggerState("in-flight")).Should().Be("ACQUIRED", "the premise: a firing is in flight");

        if (clustered)
        {
            await Execute(
                "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL, QUARTZ_VERSION) "
                + "VALUES (@scheduler, @node, @checkedIn, 7500, '4.10.1')",
                ("@scheduler", SchedulerName),
                ("@node", InstanceId),
                ("@checkedIn", now.AddHours(-1).UtcTicks));
        }
    }

    /// <summary>
    /// A repeating trigger ten minutes past its next fire time, which the misfire threshold of a minute misfires:
    /// as a scheduler that was down leaves one. Written into its row, since storing a repeating simple trigger
    /// moves a start in the past to now. Its policy moves it to its next hour, so it does not fire in the test.
    /// </summary>
    private async Task StoreAMisfiredTrigger()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("late", Group).Build();
        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("late", Group)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .Build();
        await scheduler.ScheduleJob(job, trigger);
        await Execute(
            "UPDATE QRTZ_TRIGGERS SET NEXT_FIRE_TIME = @late WHERE TRIGGER_NAME = 'late'",
            ("@late", DateTimeOffset.UtcNow.AddMinutes(-10).UtcTicks));
    }

    private static async Task Until(Func<bool> condition)
    {
        DateTime giveUp = DateTime.UtcNow.Add(patience);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(giveUp);
            await Task.Delay(10);
        }
    }

    private async Task<long?> CheckInRow()
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT LAST_CHECKIN_TIME FROM QRTZ_SCHEDULER_STATE WHERE SCHED_NAME = @scheduler AND INSTANCE_NAME = @node";
        command.Parameters.AddWithValue("@scheduler", SchedulerName);
        command.Parameters.AddWithValue("@node", InstanceId);
        object? value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private async Task<long> FiredRowCount()
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM QRTZ_FIRED_TRIGGERS";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task<string> TriggerState(string name)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        return (string) (await command.ExecuteScalarAsync())!;
    }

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

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    /// <summary>
    /// The shipped store, keeping every check-in loop and misfire handler a start made, and failing a start once
    /// one of them has started when told to.
    /// </summary>
    private sealed class FaultyStartStore(AdoJobStoreDependencies dependencies) : LocalTransactionJobStore(dependencies)
    {
        private int failAfter = -1;

        public List<ClusterManager> ClusterManagers { get; } = [];

        public List<MisfireHandler> MisfireHandlers { get; } = [];

        public void FailOnceAfter(Stage stage) => Volatile.Write(ref failAfter, (int) stage);

        private (TaskCompletionSource Entered, ManualResetEventSlim Release)? hold;

        /// <summary>Blocks the start-up just before it creates the misfire handler, until released.</summary>
        public void HoldBeforeTheMisfireHandler(TaskCompletionSource entered, ManualResetEventSlim release) => hold = (entered, release);

        internal override async ValueTask StartClusterManager(CancellationToken cancellationToken)
        {
            await base.StartClusterManager(cancellationToken);
            ClusterManagers.Add(RunningClusterManager!);
            FailIf(Stage.AfterClusterManager);
        }

        internal override void StartMisfireHandler()
        {
            if (hold is { } held)
            {
                held.Entered.TrySetResult();
                held.Release.Wait(patience);
            }

            base.StartMisfireHandler();
            MisfireHandlers.Add(RunningMisfireHandler!);
            FailIf(Stage.AfterMisfireHandler);
        }

        private void FailIf(Stage stage)
        {
            if (Interlocked.CompareExchange(ref failAfter, -1, (int) stage) == (int) stage)
            {
                throw new InvalidOperationException($"The start failed {stage}: a thread could not be created.");
            }
        }
    }

    /// <summary>SQLite's delegate, counting the start-up recoveries and failing one part-way when told to.</summary>
    private sealed class FaultySqliteDelegate : SQLiteDelegate
    {
        private int recoveryRuns;
        private int failRecovery;

        /// <summary>How many times the recovery's first statement ran, which resets the acquired triggers.</summary>
        public int RecoveryRuns => Volatile.Read(ref recoveryRuns);

        public void FailRecoveryOnce() => Volatile.Write(ref failRecovery, 1);

        private (TaskCompletionSource Entered, TaskCompletionSource Release, bool IgnoresCancellation)? holdCheckInRead;

        /// <summary>
        /// Holds the next read of the check-in rows, as a database that does not answer does, until released or until
        /// the read's token is cancelled.
        /// </summary>
        public void HoldTheNextCheckInRead(TaskCompletionSource entered, TaskCompletionSource release, bool ignoresCancellation = false)
            => holdCheckInRead = (entered, release, ignoresCancellation);

        public override async ValueTask<List<SchedulerStateRecord>> SelectSchedulerStateRecords(
            ConnectionAndTransactionHolder conn,
            string? instanceId,
            CancellationToken cancellationToken = default)
        {
            if (holdCheckInRead is { } hold)
            {
                holdCheckInRead = null;
                hold.Entered.TrySetResult();
                await (hold.IgnoresCancellation ? hold.Release.Task : hold.Release.Task.WaitAsync(cancellationToken)).ConfigureAwait(false);
            }

            return await base.SelectSchedulerStateRecords(conn, instanceId, cancellationToken).ConfigureAwait(false);
        }

        public override ValueTask<int> UpdateTriggerStatesFromOtherStates(
            ConnectionAndTransactionHolder conn,
            StoredTriggerState newState,
            IReadOnlyCollection<StoredTriggerState> oldStates,
            CancellationToken cancellationToken = default)
        {
            if (newState == StoredTriggerState.Waiting && oldStates.Contains(StoredTriggerState.Acquired))
            {
                Interlocked.Increment(ref recoveryRuns);
            }

            return base.UpdateTriggerStatesFromOtherStates(conn, newState, oldStates, cancellationToken);
        }

        /// <summary>The recovery deletes the stale fired-trigger rows after it has reset their triggers.</summary>
        public override ValueTask<int> DeleteFiredTriggers(ConnectionAndTransactionHolder conn, FiredTriggerQuery query, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref failRecovery, 0) == 1)
            {
                throw new InvalidOperationException("The connection dropped in the middle of recovery.");
            }

            return base.DeleteFiredTriggers(conn, query, cancellationToken);
        }
    }

    /// <summary>A task scheduler that takes tasks and never runs them, as a disposed dispatch thread does.</summary>
    private sealed class NeverRunningScheduler : TaskScheduler
    {
        protected override IEnumerable<Task> GetScheduledTasks() => [];

        protected override void QueueTask(Task task)
        {
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
    }

    /// <summary>A connection provider that refuses every connection while the database is down.</summary>
    private sealed class FlakyDbProvider(IDbProvider inner) : IDbProvider
    {
        private volatile bool down;

        public bool Down
        {
            get => down;
            set => down = value;
        }

        public string ConnectionString => inner.ConnectionString;

        public DbMetadata Metadata => inner.Metadata;

        public DbCommand CreateCommand() => inner.CreateCommand();

        public DbConnection CreateConnection() => down ? throw new InvalidOperationException("The database is down.") : inner.CreateConnection();

        public void Shutdown() => inner.Shutdown();
    }

    private sealed class MisfireListener : ITriggerListener
    {
        public string Name => nameof(MisfireListener);

        public TaskCompletionSource Heard { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask TriggerMisfired(ITrigger trigger, IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            if (trigger.Key.Name == "late")
            {
                Heard.TrySetResult();
            }

            return default;
        }
    }
}
