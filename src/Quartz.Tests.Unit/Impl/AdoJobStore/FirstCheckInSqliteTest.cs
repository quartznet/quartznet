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

using System.Collections.Concurrent;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A clustered node whose first check-in fails: its start completes, and it acquires nothing until a check-in
/// has succeeded, so that check-in recovers what the node's last run left and never what this run is doing.
/// </summary>
/// <remarks>
/// SQLite is never clustered, so the store is told it is once it has initialized, as in
/// <see cref="FailedFirstStartSqliteTest" />. Only the read of the check-in rows fails: everything a firing needs
/// answers, which is what let the node fire. The idle wait is longer than a test waits, so a job that runs once the
/// check-in succeeds runs because the check-in woke the scheduling loop.
/// </remarks>
public sealed class FirstCheckInSqliteTest
{
    private const string SchedulerName = "orders";
    private const string InstanceId = "node-a";
    private const string Group = "nightly";

    /// <summary>Event id of <c>ClusterLog.FailedInstancesDetected</c>, which a recovery begins with.</summary>
    private const int FailedInstancesDetected = 3503;

    /// <summary>Event ids of <c>ClusterLog.FiringAwaitsFirstCheckIn</c> and <c>ClusterLog.FirstCheckInSucceeded</c>.</summary>
    private const int FiringAwaitsFirstCheckIn = 3534;
    private const int FirstCheckInSucceeded = 3535;

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private SqliteTestDatabase database = null!;
    private RecordingLoggerProvider logs = null!;
    private ServiceProvider provider = null!;
    private IScheduler scheduler = null!;
    private LocalTransactionJobStore store = null!;
    private CheckInFaultDelegate driverDelegate = null!;
    private Runs runs = null!;

    [SetUp]
    public async Task CreateClusteredNode()
    {
        database = new SqliteTestDatabase("first-check-in");
        logs = new RecordingLoggerProvider();
        driverDelegate = new CheckInFaultDelegate();
        runs = new Runs();

        ServiceCollection services = new();
        services.AddSingleton(runs);
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.Configure<ClusteringOptions>(options => options.CheckinInterval = TimeSpan.FromMilliseconds(200));
        services.Configure<AdoJobStoreOptions>(options => options.DbRetryInterval = TimeSpan.FromMilliseconds(200));
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = InstanceId;
                options.IdleWaitTime = TimeSpan.FromMinutes(10);
            });

            // First wins: the persistent store below is configured, and this is the store built.
            q.UseJobStore(serviceProvider => store = ActivatorUtilities.CreateInstance<LocalTransactionJobStore>(serviceProvider));
            q.UsePersistentStore(persistent =>
            {
                // Before UseSqlite, whose delegate registration is try-add.
                persistent.UseDriverDelegate(_ => driverDelegate);
                persistent.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                persistent.ProvisionSchema();
            });
        });

        provider = services.BuildServiceProvider();
        scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        store.Clustered = true;
    }

    [TearDown]
    public async Task ShutDown()
    {
        runs.Release.TrySetResult();
        await scheduler.Shutdown();
        await provider.DisposeAsync();
        logs.Dispose();
        database.Dispose();
    }

    /// <summary>
    /// The node fires nothing while its check-ins fail, and the first to succeed wakes it: the job then runs once,
    /// and no check-in recovers the firing. A node that fired before it had checked in had that check-in take the
    /// firing for its last run's, and queue a second one beside it.
    /// </summary>
    [Test]
    public async Task ANodeFiresNothingUntilItHasCheckedIn()
    {
        await ScheduleASerialJobTwice();
        driverDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => runs.Started > 0 || (driverDelegate.FailedCheckIns >= 3 && LoopIsIdle));

        scheduler.Status.Should().Be(SchedulerStatus.Running, "a failed first check-in does not fail the start");
        runs.Started.Should().Be(0, "the node has not checked in");
        (await FiredRows()).Should().Be(0, "a peer's first check-in would recover the firings of a node with no row as orphaned");
        (await TriggerState("first")).Should().Be("WAITING", "it is left for a node that has checked in");
        (await CheckInRows()).Should().Be(0, "the premise: no check-in of this node has succeeded");
        (await store.AcquireNextTriggers(DueNow())).Should().BeEmpty("the member that acquires and does not fire waits as well");

        driverDelegate.CheckInsFail = false;
        await Until(() => runs.Started > 0);
        int checkIns = driverDelegate.CheckIns;
        await Until(() => driverDelegate.CheckIns >= checkIns + 3);

        runs.Started.Should().Be(1);
        runs.MostAtOnce.Should().Be(1, "the job disallows concurrent execution");
        (await FiredRows()).Should().Be(1);
        (await TriggerState("second")).Should().Be("BLOCKED", "the first firing is still running");
        logs.Entries.Should().NotContain(x => x.EventId.Id == FailedInstancesDetected, "no firing was left by an earlier run");
    }

    /// <summary>What the node's last run left is recovered by the check-in that succeeds, as by one that never failed.</summary>
    [Test]
    public async Task TheCheckInThatSucceedsRecoversWhatTheLastRunLeft()
    {
        await ScheduleASerialJobTwice();
        List<IOperableTrigger> left = await store.AcquireNextTriggers(DueNow());
        string acquired = left.Should().ContainSingle().Which.Key.Name;
        driverDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => driverDelegate.FailedCheckIns >= 3 && LoopIsIdle);
        (await TriggerState(acquired)).Should().Be("ACQUIRED", "no check-in has recovered it");

        driverDelegate.CheckInsFail = false;
        await Until(() => runs.Started > 0);

        logs.Entries.Should().ContainSingle(x => x.EventId.Id == FailedInstancesDetected);
        runs.Release.TrySetResult();
        await Until(() => runs.Started == 2);
        runs.MostAtOnce.Should().Be(1);
    }

    /// <summary>
    /// The wait is said once as it begins, in the log and to the scheduler listeners, and once as it ends.
    /// </summary>
    [Test]
    public async Task TheWaitForTheFirstCheckInIsSaidOnce()
    {
        ErrorListener listener = new();
        scheduler.ListenerManager.AddSchedulerListener(listener);
        driverDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => driverDelegate.FailedCheckIns >= 3);

        logs.Entries.Should().ContainSingle(x => x.EventId.Id == FiringAwaitsFirstCheckIn).Which.Message.Should().Contain(InstanceId);
        logs.Entries.Should().NotContain(x => x.EventId.Id == FirstCheckInSucceeded);

        driverDelegate.CheckInsFail = false;
        await Until(() => driverDelegate.CheckIns >= 3);

        logs.Entries.Should().ContainSingle(x => x.EventId.Id == FiringAwaitsFirstCheckIn);
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == FirstCheckInSucceeded);
        listener.Errors.Should().ContainSingle("no acquisition fails to tell the listeners while the node acquires nothing")
            .Which.Exception.GetBaseException().Message.Should().Be(CheckInFaultDelegate.Failure);
    }

    [Test]
    public async Task ANodeWhoseFirstCheckInSucceedsSaysNothingOfIt()
    {
        await scheduler.Start();
        await Until(() => driverDelegate.CheckIns >= 3);

        logs.Entries.Should().NotContain(x => x.EventId.Id == FiringAwaitsFirstCheckIn || x.EventId.Id == FirstCheckInSucceeded);
    }

    /// <summary>
    /// A listener that shuts the scheduler down when it hears of the failed check-in ends the start, and leaves no
    /// check-in thread behind.
    /// </summary>
    [Test]
    public async Task AListenerCanShutTheSchedulerDownWhenItHearsOfTheFailedCheckIn()
    {
        ClusterManager? manager = null;
        ErrorListener listener = new(async _ =>
        {
            manager = store.RunningClusterManager;
            await scheduler.Shutdown();
        });
        scheduler.ListenerManager.AddSchedulerListener(listener);
        driverDelegate.CheckInsFail = true;

        Func<Task> start = () => scheduler.Start().AsTask().WaitAsync(patience);

        await start.Should().ThrowAsync<OperationCanceledException>();
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        manager.Should().NotBeNull();
        manager!.ThreadReleased.Should().BeTrue();
        manager.CheckInsEnded.Should().BeTrue();
    }

    /// <summary>
    /// A listener that takes its time over the failed check-in, as one that sends an alert does, does not keep the
    /// node out of the cluster meanwhile.
    /// </summary>
    [Test]
    public async Task TheCheckInIsRetriedWhileAListenerHearsOfTheFailedOne()
    {
        TaskCompletionSource heard = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.ListenerManager.AddSchedulerListener(new ErrorListener(async _ =>
        {
            heard.TrySetResult();
            await answer.Task;
        }));
        driverDelegate.CheckInsFail = true;

        Task start = scheduler.Start().AsTask();
        try
        {
            await heard.Task.WaitAsync(patience);
            driverDelegate.CheckInsFail = false;
            await Until(() => driverDelegate.CheckIns > 0);
        }
        finally
        {
            answer.TrySetResult();
        }

        await start.WaitAsync(patience);
        scheduler.Status.Should().Be(SchedulerStatus.Running);
    }

    /// <summary>
    /// A shutdown cancels the listener that is hearing of the failed check-in, as it cancels every step of a start,
    /// so one with no token of its own does not wait for it.
    /// </summary>
    [Test]
    public async Task AShutdownEndsTheListenerThatHearsOfTheFailedCheckIn()
    {
        TaskCompletionSource heard = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource giveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.ListenerManager.AddSchedulerListener(new ErrorListener(async cancellationToken =>
        {
            heard.TrySetResult();
            await giveUp.Task.WaitAsync(cancellationToken);
        }));
        driverDelegate.CheckInsFail = true;

        Task start = scheduler.Start().AsTask();
        await heard.Task.WaitAsync(patience);
        try
        {
            await scheduler.Shutdown().AsTask().WaitAsync(patience);
        }
        finally
        {
            giveUp.TrySetResult();
        }

        await start.Awaiting(x => x.WaitAsync(patience)).Should().ThrowAsync<OperationCanceledException>();
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    /// <summary>Whether the scheduling loop has looked for triggers, acquired none and gone into its idle wait.</summary>
    private bool LoopIsIdle => ((StdScheduler) scheduler).scheduler.schedThread.NextLookUtc is not null;

    private static TriggerAcquisitionRequest DueNow() => new() { NoLaterThan = DateTimeOffset.UtcNow, MaxCount = 1, TimeWindow = TimeSpan.Zero };

    /// <summary>
    /// A job that disallows concurrent execution and asks to be recovered, with two triggers: the first is due, and
    /// its firing blocks the second, which is due as well.
    /// </summary>
    private async Task ScheduleASerialJobTwice()
    {
        IJobDetail job = JobBuilder.Create<SerialJob>().WithIdentity("close", Group).RequestRecovery().StoreDurably().Build();
        await scheduler.AddJob(job);
        await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("first", Group).ForJob(job).StartNow().Build());
        await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("second", Group).ForJob(job).StartNow().Build());
    }

    private static async Task Until(Func<bool> condition)
    {
        long started = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(patience);
            await Task.Delay(10);
        }
    }

    private Task<long> FiredRows() => Count("SELECT COUNT(*) FROM QRTZ_FIRED_TRIGGERS");

    private Task<long> CheckInRows() => Count("SELECT COUNT(*) FROM QRTZ_SCHEDULER_STATE");

    private async Task<long> Count(string sql) => Convert.ToInt64(await Scalar(sql));

    private async Task<string?> TriggerState(string name) => (string?) await Scalar("SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name", name);

    private async Task<object?> Scalar(string sql, string? name = null)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        if (name is not null)
        {
            command.Parameters.AddWithValue("@name", name);
        }

        return await command.ExecuteScalarAsync();
    }

    /// <summary>What the jobs did, and what holds them running.</summary>
    public sealed class Runs
    {
        private int started;
        private int running;
        private int mostAtOnce;

        public int Started => Volatile.Read(ref started);

        public int MostAtOnce => Volatile.Read(ref mostAtOnce);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task Run(CancellationToken cancellationToken)
        {
            int now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostAtOnce, now);
            Interlocked.Increment(ref started);
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen = Volatile.Read(ref target);
            while (value > seen)
            {
                int previous = Interlocked.CompareExchange(ref target, value, seen);
                if (previous == seen)
                {
                    return;
                }

                seen = previous;
            }
        }
    }

    [DisallowConcurrentExecution]
    public sealed class SerialJob(Runs runs) : IJob
    {
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => await runs.Run(cancellationToken);
    }

    /// <summary>Keeps the errors it hears of, and does what it was given to do about each.</summary>
    private sealed class ErrorListener(Func<CancellationToken, Task>? onError = null) : ISchedulerListener
    {
        private readonly ConcurrentQueue<SchedulerErrorContext> errors = new();

        public IReadOnlyCollection<SchedulerErrorContext> Errors => errors;

        public async ValueTask SchedulerError(IScheduler scheduler, SchedulerErrorContext errorContext, CancellationToken cancellationToken = default)
        {
            errors.Enqueue(errorContext);
            if (onError is not null)
            {
                await onError(cancellationToken);
            }
        }
    }

    /// <summary>SQLite's delegate, whose read of the check-in rows fails while told to, and which counts the check-ins.</summary>
    private sealed class CheckInFaultDelegate : SQLiteDelegate
    {
        public const string Failure = "The check-in rows cannot be read.";

        private volatile bool checkInsFail;
        private int failedCheckIns;
        private int checkIns;

        public bool CheckInsFail
        {
            get => checkInsFail;
            set => checkInsFail = value;
        }

        public int FailedCheckIns => Volatile.Read(ref failedCheckIns);

        /// <summary>How many check-ins have written this node's row, each with one update.</summary>
        public int CheckIns => Volatile.Read(ref checkIns);

        public override ValueTask<List<SchedulerStateRecord>> SelectSchedulerStateRecords(
            ConnectionAndTransactionHolder conn,
            string? instanceId,
            CancellationToken cancellationToken = default)
        {
            if (checkInsFail)
            {
                Interlocked.Increment(ref failedCheckIns);
                throw new InvalidOperationException(Failure);
            }

            return base.SelectSchedulerStateRecords(conn, instanceId, cancellationToken);
        }

        public override ValueTask<int> UpdateSchedulerState(
            ConnectionAndTransactionHolder conn,
            string instanceId,
            DateTimeOffset checkInTime,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref checkIns);
            return base.UpdateSchedulerState(conn, instanceId, checkInTime, cancellationToken);
        }
    }
}
