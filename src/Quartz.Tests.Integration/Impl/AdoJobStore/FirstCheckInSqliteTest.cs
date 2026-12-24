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

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Listener;
using Quartz.Logging;
using Quartz.Spi;
using Quartz.Tests.Unit.Impl.AdoJobStore;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A clustered node whose first check-in fails: its start completes, and it acquires nothing until a check-in
/// has succeeded, so that check-in recovers what the node's last run left and never what this run is doing.
/// </summary>
/// <remarks>
/// A SQLite store refuses to be configured clustered, so the store says it is once it has initialized. Only the
/// read of the check-in rows fails: everything a firing needs answers, which is what let the node fire. The idle
/// wait is longer than a test waits, so a job that runs once the check-in succeeds runs because the check-in woke
/// the scheduling loop. Non-parallelizable because the store, its delegate and the process-wide
/// <see cref="LogProvider" /> are reached through statics.
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class FirstCheckInSqliteTest
{
    private const string Group = "nightly";

    /// <summary>The start of the warning the wait begins with.</summary>
    private const string WaitBegins = "The first check-in of this scheduler instance (node-a) failed";

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private string databaseFile;
    private string connectionString;
    private RecordingLogProvider logs;
    private IScheduler scheduler;
    private ErrorListener errors;

    [SetUp]
    public async Task CreateClusteredNode()
    {
        SerialJob.Reset();
        CheckInFaultDelegate.Reset();
        ClusteredSqliteStore.Reset();

        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-first-check-in-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        await Scalar(File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql")));

        logs = new RecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
        await BuildScheduler();
    }

    private async Task BuildScheduler()
    {
        SchedulerBuilder config = SchedulerBuilder.Create("node-a", "first-check-in");
        config.SetProperty("quartz.scheduler.idleWaitTime", "600000");
        config.SetProperty("quartz.jobStore.clusterCheckinInterval", "200");
        config.SetProperty("quartz.jobStore.dbRetryInterval", "200");
        config.UsePersistentStore<ClusteredSqliteStore>(store =>
        {
            store.UseMicrosoftSQLite(connectionString);
            store.UseSystemTextJsonSerializer();
        });
        config.SetProperty("quartz.jobStore.driverDelegateType", typeof(CheckInFaultDelegate).AssemblyQualifiedName);

        scheduler = await config.BuildScheduler();
        errors = new ErrorListener();
        scheduler.ListenerManager.AddSchedulerListener(errors);
    }

    [TearDown]
    public async Task ShutDown()
    {
        SerialJob.Release();
        await scheduler.Shutdown(waitForJobsToComplete: true);
        LogProvider.SetCurrentLogProvider(null);

        // A shutdown waits a second for a check-in under way, which on a busy machine can hold the file for longer.
        await Until(DatabaseIsDeleted);
    }

    private bool DatabaseIsDeleted()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(databaseFile);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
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
        CheckInFaultDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => SerialJob.Started > 0 || (CheckInFaultDelegate.FailedCheckIns >= 3 && ClusteredSqliteStore.Acquisitions > 0));

        scheduler.IsStarted.Should().BeTrue("a failed first check-in does not fail the start");
        SerialJob.Started.Should().Be(0, "the node has not checked in");
        (await Count("QRTZ_FIRED_TRIGGERS")).Should().Be(0, "a peer's first check-in would recover the firings of a node with no row as orphaned");
        (await TriggerState("first")).Should().Be("WAITING", "it is left for a node that has checked in");
        (await Count("QRTZ_SCHEDULER_STATE")).Should().Be(0, "the premise: no check-in of this node has succeeded");

        CheckInFaultDelegate.CheckInsFail = false;
        await Until(() => SerialJob.Started > 0);
        int checkIns = CheckInFaultDelegate.CheckIns;
        await Until(() => CheckInFaultDelegate.CheckIns >= checkIns + 3);

        SerialJob.Started.Should().Be(1);
        SerialJob.MostAtOnce.Should().Be(1, "the job disallows concurrent execution");
        (await Count("QRTZ_FIRED_TRIGGERS")).Should().Be(1);
        (await TriggerState("second")).Should().Be("BLOCKED", "the first firing is still running");
        ClusteredSqliteStore.Recoveries.Should().Be(0, "no firing was left by an earlier run");
    }

    /// <summary>What the node's last run left is recovered by the check-in that succeeds, as by one that never failed.</summary>
    [Test]
    public async Task TheCheckInThatSucceedsRecoversWhatTheLastRunLeft()
    {
        await ScheduleASerialJobTwice();
        IReadOnlyCollection<IOperableTrigger> left = await ClusteredSqliteStore.Current.AcquireNextTriggers(DateTimeOffset.UtcNow, 1, TimeSpan.Zero);
        string acquired = left.Should().ContainSingle("a store that was never started has no check-in to wait for").Which.Key.Name;
        ClusteredSqliteStore.Reset(keepCurrent: true);
        CheckInFaultDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => CheckInFaultDelegate.FailedCheckIns >= 3 && ClusteredSqliteStore.Acquisitions > 0);
        (await TriggerState(acquired)).Should().Be("ACQUIRED", "no check-in has recovered it");

        CheckInFaultDelegate.CheckInsFail = false;
        await Until(() => SerialJob.Started > 0);

        ClusteredSqliteStore.Recoveries.Should().Be(1);
        SerialJob.Release();
        await Until(() => SerialJob.Started == 2);
        SerialJob.MostAtOnce.Should().Be(1);
    }

    /// <summary>The wait is said once as it begins, in the log and to the scheduler listeners.</summary>
    [Test]
    public async Task TheWaitForTheFirstCheckInIsSaidOnce()
    {
        CheckInFaultDelegate.CheckInsFail = true;

        await scheduler.Start();
        await Until(() => CheckInFaultDelegate.FailedCheckIns >= 3);
        CheckInFaultDelegate.CheckInsFail = false;
        await Until(() => CheckInFaultDelegate.CheckIns >= 3);

        logs.Entries.Should().ContainSingle(x => x.Message.StartsWith(WaitBegins));
        errors.Heard.Should().ContainSingle("no acquisition fails to tell the listeners while the node acquires nothing")
            .Which.GetBaseException().Message.Should().Be(CheckInFaultDelegate.Failure);
    }

    [Test]
    public async Task ANodeWhoseFirstCheckInSucceedsSaysNothingOfIt()
    {
        await scheduler.Start();
        await Until(() => CheckInFaultDelegate.CheckIns >= 3);

        logs.Entries.Should().NotContain(x => x.Message.StartsWith(WaitBegins));
        errors.Heard.Should().BeEmpty();
    }

    /// <summary>
    /// A listener that takes its time over the failed check-in, as one that sends an alert does, does not keep the
    /// node out of the cluster meanwhile.
    /// </summary>
    [Test]
    public async Task TheCheckInIsRetriedWhileAListenerHearsOfTheFailedOne()
    {
        TaskCompletionSource<bool> heard = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        errors.OnError = () =>
        {
            heard.TrySetResult(true);
            return answer.Task;
        };
        CheckInFaultDelegate.CheckInsFail = true;

        Task start = scheduler.Start();
        try
        {
            await WithPatience(heard.Task);
            CheckInFaultDelegate.CheckInsFail = false;
            await Until(() => CheckInFaultDelegate.CheckIns > 0);
        }
        finally
        {
            answer.TrySetResult(true);
        }

        await WithPatience(start);
        scheduler.IsStarted.Should().BeTrue();
    }

    /// <summary>
    /// A listener that shuts the scheduler down when it hears of the failed check-in ends the start, and leaves no
    /// loop running.
    /// </summary>
    [Test]
    public async Task AListenerCanShutTheSchedulerDownWhenItHearsOfTheFailedCheckIn()
    {
        errors.OnError = () => scheduler.Shutdown();
        CheckInFaultDelegate.CheckInsFail = true;

        Func<Task> start = () => WithPatience(scheduler.Start());

        await start.Should().ThrowAsync<OperationCanceledException>();
        scheduler.IsShutdown.Should().BeTrue();
        int checkIns = CheckInFaultDelegate.FailedCheckIns;
        int sweeps = ClusteredSqliteStore.MisfireSweeps;
        await Task.Delay(1000);
        CheckInFaultDelegate.FailedCheckIns.Should().Be(checkIns);
        ClusteredSqliteStore.MisfireSweeps.Should().Be(sweeps);
    }

    /// <summary>
    /// A start that overlaps the first one sets the scheduling loop going while the first is still probing for the
    /// optional columns, as it is when the database was down as the scheduler was built. The node waits all the same.
    /// </summary>
    [Test]
    public async Task AStartThatOverlapsTheFirstFiresNothingEither()
    {
        await scheduler.Shutdown();
        CheckInFaultDelegate.Probe = () => throw new InvalidOperationException("The database is down.");
        await BuildScheduler();
        await ScheduleASerialJobTwice();

        TaskCompletionSource<bool> probing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> probed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CheckInFaultDelegate.Probe = () =>
        {
            probing.TrySetResult(true);
            return probed.Task;
        };
        CheckInFaultDelegate.CheckInsFail = true;

        Task first = scheduler.Start();
        try
        {
            await WithPatience(probing.Task);
            await WithPatience(scheduler.Start());
            await Until(() => ClusteredSqliteStore.AcquisitionsBegun > 0);
        }
        finally
        {
            probed.TrySetResult(true);
        }

        await WithPatience(first);
        await Until(() => SerialJob.Started > 0 || CheckInFaultDelegate.FailedCheckIns >= 3);
        SerialJob.Started.Should().Be(0, "the node has not checked in");

        CheckInFaultDelegate.CheckInsFail = false;
        await Until(() => SerialJob.Started > 0);
        int checkIns = CheckInFaultDelegate.CheckIns;
        await Until(() => CheckInFaultDelegate.CheckIns >= checkIns + 3);
        SerialJob.Started.Should().Be(1);
        ClusteredSqliteStore.Recoveries.Should().Be(0);
    }

    /// <summary>
    /// A shutdown while the start still probes for the optional columns ends it before its first check-in, which
    /// would write the row of a node that has left the cluster.
    /// </summary>
    [Test]
    public async Task AShutdownWhileTheStartProbesEndsItBeforeItChecksIn()
    {
        await scheduler.Shutdown();
        CheckInFaultDelegate.Probe = () => throw new InvalidOperationException("The database is down.");
        await BuildScheduler();
        TaskCompletionSource<bool> probing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> probed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CheckInFaultDelegate.Probe = () =>
        {
            probing.TrySetResult(true);
            return probed.Task;
        };
        StoreThreads threads = new StoreThreads();

        Task start = threads.Watch(() => scheduler.Start());
        try
        {
            await WithPatience(probing.Task);
            await WithPatience(scheduler.Shutdown());
        }
        finally
        {
            probed.TrySetResult(true);
        }

        Func<Task> ended = () => WithPatience(start);
        await ended.Should().ThrowAsync<OperationCanceledException>();
        CheckInFaultDelegate.CheckIns.Should().Be(0);
        (await Count("QRTZ_SCHEDULER_STATE")).Should().Be(0);
        (await threads.LeftBehind()).Should().BeEmpty();
    }

    /// <summary>
    /// A store of an application's own that replaces the check-in, <c>virtual</c> on this branch, and leaves
    /// <c>firstCheckIn</c> as it found it, fires once its check-in returns.
    /// </summary>
    [Test]
    public async Task AStoreWithACheckInOfItsOwnFires()
    {
        await ScheduleASerialJobTwice();
        ClusteredSqliteStore.ReplaceTheCheckIn = true;

        await scheduler.Start();

        await Until(() => SerialJob.Started > 0);
    }

    /// <summary>
    /// A job that disallows concurrent execution and asks to be recovered, with two triggers: the first is due, and
    /// its firing blocks the second, which is due as well.
    /// </summary>
    private async Task ScheduleASerialJobTwice()
    {
        IJobDetail job = JobBuilder.Create<SerialJob>().WithIdentity("close", Group).RequestRecovery().StoreDurably().Build();
        await scheduler.AddJob(job, replace: false);
        await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("first", Group).ForJob(job).StartNow().Build());
        await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("second", Group).ForJob(job).StartNow().Build());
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

    /// <summary>Awaits a task that a regression could leave waiting. Task.WaitAsync is not on net472.</summary>
    private static async Task WithPatience(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(patience))).Should().BeSameAs(task, "nothing here waits for long");
        await task;
    }

    private async Task<string> TriggerState(string name)
    {
        return (string) await Scalar("SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name", name);
    }

    private async Task<int> Count(string table) => Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM " + table));

    private async Task<object> Scalar(string sql, string name = null)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        if (name != null)
        {
            command.Parameters.AddWithValue("@name", name);
        }

        return await command.ExecuteScalarAsync();
    }

    private static string ResolveRepositoryFile(params string[] pathSegments)
    {
        string relativePath = Path.Combine(pathSegments);
        DirectoryInfo current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current != null)
        {
            string candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"Could not find '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>A serial job that runs until the test releases it, counting how many run and how many at once.</summary>
    [DisallowConcurrentExecution]
    public sealed class SerialJob : IJob
    {
        private static readonly object counts = new object();
        private static TaskCompletionSource<bool> release;
        private static int started;
        private static int running;
        private static int mostAtOnce;

        public static int Started => Volatile.Read(ref started);

        public static int MostAtOnce => Volatile.Read(ref mostAtOnce);

        public static void Release() => release.TrySetResult(true);

        public static void Reset()
        {
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            started = running = mostAtOnce = 0;
        }

        public async Task Execute(IJobExecutionContext context)
        {
            lock (counts)
            {
                running++;
                mostAtOnce = Math.Max(mostAtOnce, running);
                started++;
            }

            try
            {
                await release.Task;
            }
            finally
            {
                lock (counts)
                {
                    running--;
                }
            }
        }
    }

    /// <summary>The shipped store over SQLite, clustered from the moment it has initialized.</summary>
    public sealed class ClusteredSqliteStore : JobStoreTX
    {
        private static int acquisitions;
        private static int acquisitionsBegun;
        private static int misfireSweeps;
        private static int recoveries;

        public static ClusteredSqliteStore Current { get; private set; }

        /// <summary>How many times the scheduling loop has asked for triggers and been answered.</summary>
        public static int Acquisitions => Volatile.Read(ref acquisitions);

        /// <summary>How many times it has asked, one still unanswered included.</summary>
        public static int AcquisitionsBegun => Volatile.Read(ref acquisitionsBegun);

        public static int MisfireSweeps => Volatile.Read(ref misfireSweeps);

        /// <summary>How many check-ins found an instance to recover, this node's last run included.</summary>
        public static int Recoveries => Volatile.Read(ref recoveries);

        /// <summary>Whether the check-in is one that does nothing and leaves <c>firstCheckIn</c> alone.</summary>
        public static bool ReplaceTheCheckIn { get; set; }

        public static void Reset(bool keepCurrent = false)
        {
            Current = keepCurrent ? Current : null;
            ReplaceTheCheckIn = false;
            acquisitions = acquisitionsBegun = misfireSweeps = recoveries = 0;
        }

        public override async Task Initialize(ITypeLoadHelper loadHelper, ISchedulerSignaler signaler, CancellationToken cancellationToken = default)
        {
            await base.Initialize(loadHelper, signaler, cancellationToken);
            LockHandler = new WriteLockOfTheTransaction();
            Clustered = true;
            Current = this;
        }

        public override async Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTriggers(
            DateTimeOffset noLaterThan,
            int maxCount,
            TimeSpan timeWindow,
            Dictionary<string, int?> executionLimits,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref acquisitionsBegun);
            IReadOnlyCollection<IOperableTrigger> acquired = await base.AcquireNextTriggers(noLaterThan, maxCount, timeWindow, executionLimits, cancellationToken);
            Interlocked.Increment(ref acquisitions);
            return acquired;
        }

        public override Task<RecoverMisfiredJobsResult> RecoverMisfiredJobs(ConnectionAndTransactionHolder conn, bool recovering, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref misfireSweeps);
            return base.RecoverMisfiredJobs(conn, recovering, cancellationToken);
        }

        protected override Task ClusterRecover(ConnectionAndTransactionHolder conn, IReadOnlyList<SchedulerStateRecord> failedInstances, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref recoveries);
            return base.ClusterRecover(conn, failedInstances, cancellationToken);
        }

        protected internal override Task<bool> DoCheckin(Guid requestorId, CancellationToken cancellationToken = default)
        {
            return ReplaceTheCheckIn ? Task.FromResult(false) : base.DoCheckin(requestorId, cancellationToken);
        }

        /// <summary>
        /// The lock of a SQLite node: the transaction itself, which holds the file's write lock from its start and
        /// so excludes every other transaction.
        /// </summary>
        /// <remarks>
        /// The store's own semaphore for SQLite is a gate in the process, taken before the transaction starts. A
        /// check-in takes its lock with its transaction open, as row locks are taken. With the gate, it can wait for
        /// an operation that has the gate and waits for the check-in's transaction to end, until SQLite gives up
        /// after 30 seconds.
        /// </remarks>
        private sealed class WriteLockOfTheTransaction : ISemaphore
        {
            public bool RequiresConnection => true;

            public Task<bool> ObtainLock(Guid requestorId, ConnectionAndTransactionHolder conn, string lockName, CancellationToken cancellationToken = default)
                => Task.FromResult(true);

            public Task ReleaseLock(Guid requestorId, string lockName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }

    /// <summary>SQLite's delegate, whose read of the check-in rows fails while told to, and which counts the check-ins.</summary>
    public sealed class CheckInFaultDelegate : SQLiteDelegate
    {
        public const string Failure = "The check-in rows cannot be read.";

        private static volatile bool checkInsFail;
        private static int failedCheckIns;
        private static int checkIns;

        public static bool CheckInsFail
        {
            get => checkInsFail;
            set => checkInsFail = value;
        }

        /// <summary>What the probe for the optional columns begins with.</summary>
        public static Func<Task> Probe { get; set; }

        public static int FailedCheckIns => Volatile.Read(ref failedCheckIns);

        /// <summary>How many check-ins have written this node's row, each with one update.</summary>
        public static int CheckIns => Volatile.Read(ref checkIns);

        public static void Reset()
        {
            checkInsFail = false;
            Probe = () => Task.CompletedTask;
            failedCheckIns = checkIns = 0;
        }

        public override async Task VerifyTriggersTableReachable(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken = default)
        {
            await Probe();
            await base.VerifyTriggersTableReachable(conn, cancellationToken);
        }

        public override Task<IReadOnlyCollection<SchedulerStateRecord>> SelectSchedulerStateRecords(
            ConnectionAndTransactionHolder conn,
            string instanceName,
            CancellationToken cancellationToken = default)
        {
            if (checkInsFail)
            {
                Interlocked.Increment(ref failedCheckIns);
                throw new InvalidOperationException(Failure);
            }

            return base.SelectSchedulerStateRecords(conn, instanceName, cancellationToken);
        }

        public override Task<int> UpdateSchedulerState(
            ConnectionAndTransactionHolder conn,
            string instanceId,
            DateTimeOffset checkInTime,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref checkIns);
            return base.UpdateSchedulerState(conn, instanceId, checkInTime, cancellationToken);
        }
    }

    /// <summary>Keeps the errors it hears of, and does what it was given to do about each.</summary>
    private sealed class ErrorListener : SchedulerListenerSupport
    {
        private readonly ConcurrentQueue<SchedulerException> heard = new ConcurrentQueue<SchedulerException>();

        public IReadOnlyList<SchedulerException> Heard => heard.ToList();

        public Func<Task> OnError { get; set; }

        public override Task SchedulerError(string msg, SchedulerException cause, CancellationToken cancellationToken = default)
        {
            heard.Enqueue(cause);
            return OnError?.Invoke() ?? Task.CompletedTask;
        }
    }
}
