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

using AwesomeAssertions.Execution;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A store that is not clustered, over a scheduler name a clustered node checks in under (#4582): its start
/// refuses on proof that the node is live, goes on when the node's row only looks recent, and once running
/// says so when a node checks in after all.
/// </summary>
/// <remarks>
/// <para>
/// A store that is not clustered writes no check-in row, so a row under its name is a clustered node's, and
/// the store's start-up recovery would reset that node's acquired triggers and delete its in-flight firings.
/// Only an advancing check-in proves the node live: a recent row is also what a node that stopped seconds ago
/// leaves.
/// </para>
/// <para>
/// SQLite is never clustered, which is the store under test; the clustered node is the row an
/// <c>INSERT</c> writes. The store's clock is a <see cref="FakeTimeProvider" />, so a start that waits waits
/// for the test.
/// </para>
/// </remarks>
public sealed class UnclusteredStoreBesideClusteredNodeSqliteTest
{
    private const string SchedulerName = "orders";
    private const string Group = "nightly";

    /// <summary>Event ids of <c>ClusterLog</c>.</summary>
    private const int WaitingForRecentCheckIns = 3526;
    private const int UnclusteredStartRefused = 3527;
    private const int StartingAfterCheckInsLapsed = 3528;
    private const int ClusteredNodeBesideUnclusteredScheduler = 3529;
    private const int CheckInsUnreadable = 3530;
    private const int StartingWithoutReadingCheckIns = 3533;

    /// <summary>Event id of <c>MisfireLog.ScanningForMisfires</c>, the first line of every misfire pass.</summary>
    private const int ScanningForMisfires = 3606;

    private static readonly DateTimeOffset Epoch = new(2031, 6, 17, 10, 0, 0, TimeSpan.Zero);

    private SqliteTestDatabase database = null!;
    private RecordingLoggerProvider logs = null!;
    private ILoggerFactory loggerFactory = null!;
    private FakeTimeProvider clock = null!;
    private LocalTransactionJobStore store = null!;

    [SetUp]
    public async Task BuildStore()
    {
        database = new SqliteTestDatabase("unclustered-beside-clustered");
        await using (SqliteConnection connection = new(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using SqliteCommand command = new(LoadSqliteTableScript(), connection);
            await command.ExecuteNonQueryAsync();
        }

        logs = new RecordingLoggerProvider();
        loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        clock = new FakeTimeProvider(Epoch);

        store = new LocalTransactionJobStore(TestJobStores.Dependencies(
            timeProvider: clock,
            schedulerOptions: TestJobStores.SchedulerOptions(instanceName: SchedulerName, instanceId: "NON_CLUSTERED"),
            storeOptions: TestJobStores.StoreOptions("unclustered-beside-clustered"),
            dbProvider: new DbProvider("SQLite-Microsoft", database.ConnectionString),
            driverDelegate: new SQLiteDelegate(),
            loggerFactory: loggerFactory));

        await store.Initialize(TestJobStores.Identity(instanceName: SchedulerName, instanceId: "NON_CLUSTERED"));

        // The firing a live node is in the middle of, which recovery would undo: an ACQUIRED trigger and
        // its fired-trigger row.
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("close", Group).StoreDurably().Build();
        await store.AddJob(job);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().WithIdentity("at-ten", Group).ForJob(job).StartAt(Epoch).Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await store.AddTrigger(trigger);
        (await store.AcquireNextTriggers(new TriggerAcquisitionRequest { NoLaterThan = Epoch, MaxCount = 1, TimeWindow = TimeSpan.Zero }))
            .Should().ContainSingle("the premise: a firing is in flight");
    }

    [TearDown]
    public async Task ShutDownStore()
    {
        await store.Shutdown();
        loggerFactory.Dispose();
        logs.Dispose();
        database.Dispose();
    }

    /// <summary>
    /// A row that advances while the start waits is a node checking in: the start is refused before recovery
    /// touches the firing in flight.
    /// </summary>
    [Test]
    public async Task AStartIsRefusedWhenANodeChecksInWhileItWaits()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await WriteCheckIn("node-b", Epoch.AddSeconds(6));
        await DriveClockUntil(start);

        using AssertionScope scope = new();
        (await TriggerState()).Should().Be("ACQUIRED", "recovery would have put the node's trigger back to WAITING");
        (await FiredRowCount()).Should().Be(1, "and deleted the node's fired-trigger row, which lets its firing run twice");
        Func<Task> refused = () => start;
        await refused.Should().ThrowAsync<SchedulerStartRefusedException>()
            .WithMessage("*'orders' is not clustered*'node-b'*UseClusterObserver()*");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == UnclusteredStartRefused)
            .Which.Level.Should().Be(LogLevel.Error);
    }

    /// <summary>
    /// A row that appears while the start waits is a node checking in for the first time, which is proof too.
    /// </summary>
    [Test]
    public async Task AStartIsRefusedWhenANodeChecksInForTheFirstTimeWhileItWaits()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await WriteCheckIn("node-c", Epoch.AddSeconds(1));
        await DriveClockUntil(start);

        Func<Task> refused = () => start;
        await refused.Should().ThrowAsync<SchedulerStartRefusedException>().WithMessage("*'node-c'*");
        (await FiredRowCount()).Should().Be(1);
    }

    /// <summary>
    /// A recent row that does not advance by the time the cluster would judge its node failed is a node that
    /// stopped: the start goes on, says so, and recovers.
    /// </summary>
    [Test]
    public async Task AStartGoesOnWhenARecentCheckInLapses()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await DriveClockUntil(start);

        using AssertionScope scope = new();
        Func<Task> started = () => start;
        await started.Should().NotThrowAsync("a row that only looks recent is no proof, and a false refusal costs a restart");
        clock.GetUtcNow().Should().BeOnOrAfter(Epoch.AddSeconds(13),
            "it waited until the row lapsed: its check-in, its 7.5 second interval and the 7.5 second threshold");
        (await TriggerState()).Should().Be("WAITING", "and then recovered, as a store that is not clustered does at start");
        (await FiredRowCount()).Should().Be(0);
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == StartingAfterCheckInsLapsed)
            .Which.Message.Should().Contain("node-b");
        logs.Entries.Should().NotContain(x => x.EventId.Id == UnclusteredStartRefused);
    }

    /// <summary>
    /// A node whose check-in interval is long is waited on until its row lapses, however long that is: a
    /// start that gave up earlier would recover beside a node that is live and only not due to check in yet.
    /// </summary>
    [Test]
    public async Task AStartWaitsOutALongCheckInInterval()
    {
        // Lapses 2 s before its minute's interval and the 7.5 s threshold are up: Epoch + 65.5 s.
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2), checkInInterval: TimeSpan.FromMinutes(1));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await AdvanceClockTo(Epoch.AddSeconds(60), start);

        start.IsCompleted.Should().BeFalse("a minute in, the node has not had its interval and the threshold to check in");
        (await FiredRowCount()).Should().Be(1, "and recovery has not run");

        await WriteCheckIn("node-b", Epoch.AddSeconds(58));
        await DriveClockUntil(start);

        Func<Task> refused = () => start;
        await refused.Should().ThrowAsync<SchedulerStartRefusedException>().WithMessage("*'node-b'*");
        (await FiredRowCount()).Should().Be(1);
    }

    /// <summary>
    /// And a long interval that does lapse lets the start go on once it has, and not before.
    /// </summary>
    [Test]
    public async Task AStartGoesOnOnceALongCheckInIntervalLapses()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2), checkInInterval: TimeSpan.FromMinutes(1));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
        await DriveClockUntil(start);

        Func<Task> started = () => start;
        await started.Should().NotThrowAsync();
        clock.GetUtcNow().Should().BeOnOrAfter(Epoch.AddSeconds(65.5), "the row lapses at its check-in, a minute and 7.5 seconds");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == StartingAfterCheckInsLapsed)
            .Which.Message.Should().Contain("check-in interval and the misfire threshold");
    }

    /// <summary>
    /// A row stamped ahead of this clock is waited on for one check-in interval and the threshold from the
    /// start's first read, in which a live node checks in, rather than until its stamp says it lapses.
    /// </summary>
    [Test]
    public async Task ARowStampedAheadOfThisClockIsWaitedOnForOneIntervalAndTheThreshold()
    {
        await WriteCheckIn("node-b", Epoch.AddMinutes(10));

        Task start = store.SchedulerStarted().AsTask();
        await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);

        // To just past the deadline a second at a time, then in small steps, so that the clock cannot run far
        // ahead of a store still reading the rows.
        await AdvanceClockTo(Epoch.AddSeconds(16), start);
        await DriveClockUntil(start, TimeSpan.FromMilliseconds(10));

        Func<Task> started = () => start;
        await started.Should().NotThrowAsync();
        clock.GetUtcNow().Should().BeBefore(Epoch.AddSeconds(30),
            "7.5 seconds of interval and 7.5 of threshold from the first read, not the ten minutes the stamp claims");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == StartingAfterCheckInsLapsed);
    }

    /// <summary>
    /// A start that comes after the store has shut down ends at once as a cancellation, before it reads:
    /// <c>Shutdown</c> disposed what the check links in, and nothing reads it afterwards.
    /// </summary>
    [Test]
    public async Task AStartAfterTheStoreHasShutDownIsACancellation()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));
        await store.Shutdown();

        Func<Task> start = () => store.SchedulerStarted().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        await start.Should().ThrowAsync<SchedulerStartCancelledException>().WithMessage("*'orders' was shut down*");
        (await FiredRowCount()).Should().Be(1, "nothing of the start-up ran");
    }

    /// <summary>
    /// A cancellation that lands during the first read ends the start as one landing during the wait does: a
    /// <see cref="SchedulerStartCancelledException" />, after which the scheduler can be started again.
    /// </summary>
    [Test]
    public async Task ACancellationDuringTheFirstReadIsACancellation()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));
        BlockingReadDelegate reads = new();
        LocalTransactionJobStore blocked = await StoreWith(reads);
        try
        {
            using CancellationTokenSource cancellation = new();
            Task start = blocked.SchedulerStarted(cancellation.Token).AsTask();
            await reads.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

            await cancellation.CancelAsync();

            Func<Task> cancelled = () => start.WaitAsync(TimeSpan.FromSeconds(30));
            await cancelled.Should().ThrowAsync<SchedulerStartCancelledException>().WithMessage("*'orders' was cancelled*");
            (await FiredRowCount()).Should().Be(1, "nothing of the start-up ran");
        }
        finally
        {
            await blocked.Shutdown();
        }
    }

    /// <summary>
    /// And a shutdown that lands during the first read ends it too.
    /// </summary>
    [Test]
    public async Task AShutdownDuringTheFirstReadEndsIt()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));
        BlockingReadDelegate reads = new();
        LocalTransactionJobStore blocked = await StoreWith(reads);

        Task start = blocked.SchedulerStarted().AsTask();
        await reads.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await blocked.Shutdown().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Func<Task> ended = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await ended.Should().ThrowAsync<SchedulerStartCancelledException>().WithMessage("*'orders' was shut down*");
        (await FiredRowCount()).Should().Be(1);
    }

    /// <summary>
    /// A wait in which every read fails has not looked, so it does not say it saw no check-in: it starts, and
    /// says it starts without knowing, as event 3533 at warning, rather than event 3528.
    /// </summary>
    [Test]
    public async Task AStartThatCouldNotReadTheRowsWhileItWaitedSaysSo()
    {
        await WriteCheckIn("node-b", Epoch.AddSeconds(-2));
        LocalTransactionJobStore unreadable = await StoreWith(new FailingAfterTheFirstReadDelegate());
        try
        {
            Task start = unreadable.SchedulerStarted().AsTask();
            await Until(() => Logged(WaitingForRecentCheckIns) > 0, start);
            await DriveClockUntil(start);

            Func<Task> started = () => start;
            await started.Should().NotThrowAsync("a wait that cannot read is no evidence of a live node, and the recovery after it needs the database too");

            using AssertionScope scope = new();
            logs.Entries.Should().ContainSingle(x => x.EventId.Id == StartingWithoutReadingCheckIns)
                .Which.Level.Should().Be(LogLevel.Warning);
            logs.Entries.Single(x => x.EventId.Id == StartingWithoutReadingCheckIns).Message.Should().Contain("node-b");
            logs.Entries.Should().NotContain(x => x.EventId.Id == StartingAfterCheckInsLapsed,
                "3528 says the rows did not advance, which a start that read none of them cannot say");
            logs.Entries.Should().Contain(x => x.EventId.Id == CheckInsUnreadable, "each failed read is logged at debug");
        }
        finally
        {
            await unreadable.Shutdown();
        }
    }

    /// <summary>
    /// A second store over the same file, through <paramref name="driverDelegate" />, initialized and not
    /// started, on the fixture's clock and logs.
    /// </summary>
    private async Task<LocalTransactionJobStore> StoreWith(IDriverDelegate driverDelegate)
    {
        LocalTransactionJobStore other = new(TestJobStores.Dependencies(
            timeProvider: clock,
            schedulerOptions: TestJobStores.SchedulerOptions(instanceName: SchedulerName, instanceId: "NON_CLUSTERED"),
            storeOptions: TestJobStores.StoreOptions("unclustered-beside-clustered-other"),
            dbProvider: new DbProvider("SQLite-Microsoft", database.ConnectionString),
            driverDelegate: driverDelegate,
            loggerFactory: loggerFactory));
        await other.Initialize(TestJobStores.Identity(instanceName: SchedulerName, instanceId: "NON_CLUSTERED"));
        return other;
    }

    /// <summary>A delegate whose reads of the check-in rows wait until they are cancelled.</summary>
    private sealed class BlockingReadDelegate : SQLiteDelegate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<List<SchedulerStateRecord>> SelectSchedulerStateRecords(
            ConnectionAndTransactionHolder conn,
            string? instanceId,
            CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return [];
        }
    }

    /// <summary>A delegate that reads the check-in rows once, and then fails every read, as a database that went away.</summary>
    private sealed class FailingAfterTheFirstReadDelegate : SQLiteDelegate
    {
        private int reads;

        public override ValueTask<List<SchedulerStateRecord>> SelectSchedulerStateRecords(
            ConnectionAndTransactionHolder conn,
            string? instanceId,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                return base.SelectSchedulerStateRecords(conn, instanceId, cancellationToken);
            }

            throw new InvalidOperationException("The database stopped answering.");
        }
    }

    /// <summary>
    /// A row that lapsed before the start costs it nothing: no wait and nothing said.
    /// </summary>
    [Test]
    public async Task AStartOverALapsedCheckInDoesNotWait()
    {
        await WriteCheckIn("node-b", Epoch.AddMinutes(-5));

        await store.SchedulerStarted().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        clock.GetUtcNow().Should().Be(Epoch, "the clock was never advanced, so the start did not wait on it");
        logs.Entries.Should().NotContain(x => x.EventId.Id >= WaitingForRecentCheckIns && x.EventId.Id <= ClusteredNodeBesideUnclusteredScheduler);
        (await TriggerState()).Should().Be("WAITING");
    }

    /// <summary>
    /// A clustered node that starts after this store is seen on a misfire pass, and reported once.
    /// </summary>
    [Test]
    public async Task ARunningStoreReportsANodeThatChecksInAfterItOnce()
    {
        await WriteCheckIn("node-b", Epoch.AddMinutes(-5));
        await store.SchedulerStarted().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        await MisfirePasses(1);
        logs.Entries.Should().NotContain(x => x.EventId.Id == ClusteredNodeBesideUnclusteredScheduler,
            "a row that has not moved since the store last read it is no node checking in");

        await WriteCheckIn("node-b", Epoch.AddMinutes(1));
        await MisfirePasses(2);
        await WriteCheckIn("node-b", Epoch.AddMinutes(2));
        await MisfirePasses(2);

        logs.Entries.Should().ContainSingle(x => x.EventId.Id == ClusteredNodeBesideUnclusteredScheduler,
                "once per node, however often it checks in")
            .Which.Message.Should().Contain("node-b").And.Contain("'orders'");
    }

    /// <summary>
    /// The rows are read at most once per misfire frequency, a minute here, however close together the passes
    /// run: a backlog of misfires runs them fifty milliseconds apart.
    /// </summary>
    /// <remarks>
    /// Called directly, on a store that was initialized and never started, so that no misfire handler calls
    /// it as well.
    /// </remarks>
    [Test]
    public async Task TheRowsAreReadAtMostOncePerMisfireFrequency()
    {
        await WriteCheckIn("node-b", Epoch.AddMinutes(-5));
        await store.WatchForClusteredNodes();
        await WriteCheckIn("node-b", Epoch);

        clock.Advance(TimeSpan.FromSeconds(30));
        await store.WatchForClusteredNodes();
        logs.Entries.Should().NotContain(x => x.EventId.Id == ClusteredNodeBesideUnclusteredScheduler,
            "half a minute after the last read, the pass does not read again");

        clock.Advance(TimeSpan.FromSeconds(30));
        await store.WatchForClusteredNodes();
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == ClusteredNodeBesideUnclusteredScheduler,
            "a minute after it, the pass reads, and finds the row advanced");
    }

    /// <summary>
    /// The misfire passes after the start: the first runs as the store starts, each later one when the clock
    /// reaches the misfire handler's frequency. Waits for <paramref name="count" /> passes to have begun after
    /// the call, so every pass before them has finished.
    /// </summary>
    private async Task MisfirePasses(int count)
    {
        int target = Logged(ScanningForMisfires) + count;
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (Logged(ScanningForMisfires) < target)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "the misfire handler should run a pass each time its frequency elapses");
            clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(20);
        }
    }

    /// <summary>
    /// Moves the store's clock a second at a time to <paramref name="target" />, with <paramref name="start" />
    /// still running, giving it a moment after each second to read the rows.
    /// </summary>
    private async Task AdvanceClockTo(DateTimeOffset target, Task start)
    {
        while (clock.GetUtcNow() < target && !start.IsCompleted)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(start, Task.Delay(20));
        }
    }

    /// <summary>
    /// Moves the store's clock a second at a time until <paramref name="start" /> has finished, which a start
    /// that waits needs: it reads the rows again each second.
    /// </summary>
    private async Task DriveClockUntil(Task start, TimeSpan? step = null)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!start.IsCompleted)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "a start waits at most until the last recent row lapses");
            clock.Advance(step ?? TimeSpan.FromSeconds(1));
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

    /// <summary>
    /// Writes a clustered node's check-in row as its check-in would, inserting it the first time with
    /// <paramref name="checkInInterval" />, 7.5 seconds unless given.
    /// </summary>
    private async Task WriteCheckIn(string instanceId, DateTimeOffset checkedIn, TimeSpan? checkInInterval = null)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL, QUARTZ_VERSION) "
            + "VALUES (@scheduler, @node, @checkedIn, @interval, '4.11') "
            + "ON CONFLICT (SCHED_NAME, INSTANCE_NAME) DO UPDATE SET LAST_CHECKIN_TIME = @checkedIn";
        command.Parameters.AddWithValue("@scheduler", SchedulerName);
        command.Parameters.AddWithValue("@node", instanceId);
        command.Parameters.AddWithValue("@checkedIn", checkedIn.UtcTicks);
        command.Parameters.AddWithValue("@interval", (long) (checkInInterval ?? TimeSpan.FromMilliseconds(7500)).TotalMilliseconds);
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

    private static string LoadSqliteTableScript()
    {
        string path = File.Exists("../../../../database/tables/tables_sqlite.sql")
            ? "../../../../database/tables/tables_sqlite.sql"
            : "../../../../../database/tables/tables_sqlite.sql";

        return File.ReadAllText(path);
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}