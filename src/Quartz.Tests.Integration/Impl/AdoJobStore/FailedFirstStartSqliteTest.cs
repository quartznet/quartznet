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
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;

using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Listener;
using Quartz.Spi;
using Quartz.Tests.Unit.Impl.AdoJobStore;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A first start that fails on the database, and one that fails in a plugin once the store has started, each
/// continued by the next start: what an earlier run left behind is recovered, once, and the misfire handler runs.
/// </summary>
/// <remarks>
/// <para>
/// Each test begins with what a node killed mid-execution leaves: a firing of a job that asks for recovery, and an
/// <c>ACQUIRED</c> trigger. Only the start-up recovery undoes either. Before this, the next start after a failed one
/// took the resume path, which ran the loop over both and started no misfire handler.
/// </para>
/// <para>
/// The failures are the database's own: its file is not there, or a <c>RAISE</c> in a trigger aborts the
/// recovery's last statement, whose transaction then rolls back. A clustered store's failures need no database and
/// are in <c>FailedStoreStartTest</c> of the unit tests; a SQLite store is not configured clustered.
/// </para>
/// <para>
/// A start whose scheduler is shut down beside it is cancelled, and is the last one: a store started again after
/// its shutdown belongs to a new scheduler.
/// </para>
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class FailedFirstStartSqliteTest
{
    private const string SchedulerName = "failed-first-start";
    private const string InstanceId = "node-a";
    private const string Group = "nightly";

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private string databaseFile;
    private string connectionString;
    private IScheduler scheduler;
    private MisfireListener misfires;

    /// <summary>How the database fails the first start.</summary>
    public enum Fault
    {
        /// <summary>The database cannot be opened: the recovery cannot begin.</summary>
        DatabaseDown,

        /// <summary>The recovery's last statement fails, once it has reset the trigger and stored the recovery.</summary>
        InRecovery,
    }

    [SetUp]
    public async Task CreateDatabase()
    {
        RecoveredJob.Reset();
        ExclusiveJob.Reset();
        HeldJob.Reset();
        FailingOncePlugin.Reset();

        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-failed-first-start-{Guid.NewGuid():N}.db");

        // Not the default mode, which creates a file that is not there.
        connectionString = $"Data Source={databaseFile};Mode=ReadWrite";
        File.WriteAllBytes(databaseFile, Array.Empty<byte>());
        await Execute(File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql")));
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        if (scheduler != null)
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
            scheduler = null;
        }

        // The shutdown does not wait for an acquisition under way, which can hold the file a little longer.
        DateTime giveUp = DateTime.UtcNow.Add(patience);
        while (!DatabaseIsDeleted())
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "nothing holds the database for long after the shutdown");
            await Task.Delay(50);
        }
    }

    private bool DatabaseIsDeleted()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(databaseFile);
            File.Delete(databaseFile + ".down");
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    [TestCase(Fault.DatabaseDown)]
    [TestCase(Fault.InRecovery)]
    public async Task AStartAfterARecoveryThatFailedRecoversAndHandlesMisfires(Fault fault)
    {
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMilliseconds(200));
        await LeaveWhatAKilledNodeLeaves();
        await Break(fault);

        Func<Task> failed = () => WithPatience(scheduler.Start());
        await failed.Should().ThrowAsync<SchedulerConfigException>().WithMessage("Failure occurred during job recovery.");

        await Repair(fault);
        (await TriggerState("acquired")).Should().Be("ACQUIRED", "the premise: nothing has been recovered");
        (await Count("QRTZ_FIRED_TRIGGERS")).Should().Be(1);

        await WithPatience(scheduler.Start());

        (await TriggerState("acquired")).Should().Be("WAITING", "the start recovered what the killed node held");
        await WithPatience(RecoveredJob.Recovered);

        await StoreAMisfiredTrigger("late");
        await WithPatience(misfires.Misfired("late"));

        await WaitUntilNothingIsFired();
        RecoveredJob.Executions.Should().Be(1, "the interrupted firing is recovered once");
    }

    /// <summary>
    /// The store has started and recovered when a plugin fails the start. The next start does not run it again,
    /// and the scheduler is no longer in standby to the store after it, though a standby came between the two: a
    /// trigger resumed past its fire time is misfired then and there, which a store told of a standby leaves.
    /// </summary>
    [Test]
    public async Task AStartAfterAPluginThatFailedAndAStandbyFindsTheStoreRunning()
    {
        FailingOncePlugin.Fail = true;

        // No pass of the misfire handler's falls inside the test, so what misfires the trigger is the resume.
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMinutes(5));
        await LeaveWhatAKilledNodeLeaves();

        Func<Task> failed = () => WithPatience(scheduler.Start());
        await failed.Should().ThrowAsync<SchedulerException>().WithMessage(FailingOncePlugin.Message);
        (await TriggerState("acquired")).Should().Be("WAITING", "the premise: the store's own start completed, recovery included");
        await scheduler.Standby();

        await WithPatience(scheduler.Start());

        FailingOncePlugin.Starts.Should().Be(2, "the plugin that failed is started again");
        await WithPatience(RecoveredJob.Recovered);

        await StoreAMisfiredTrigger("resumed", paused: true);
        await scheduler.ResumeTrigger(new TriggerKey("resumed", Group));
        misfires.Misfired("resumed").IsCompleted.Should().BeTrue("a running scheduler's store applies the misfire as it resumes the trigger");

        await WaitUntilNothingIsFired();
        RecoveredJob.Executions.Should().Be(1, "the recovery the failed start committed is not repeated");
    }

    /// <summary>
    /// A start that overlaps one whose recovery then fails has set the scheduler running, and what the failed one
    /// stops leaves the store knowing it: a trigger resumed past its fire time is misfired then and there. With no
    /// misfire handler to do it later, one that is not would never fire.
    /// </summary>
    [Test]
    public async Task ARecoveryThatFailsBesideAnOverlappingStartLeavesTheStoreRunning()
    {
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMinutes(5));
        await LeaveWhatAKilledNodeLeaves();
        await Break(Fault.InRecovery);

        Task failing;
        using (SqliteConnection writer = new SqliteConnection(connectionString))
        {
            await writer.OpenAsync();

            // Holds the database's write lock, which the recovery waits for until this is disposed.
            using SqliteTransaction transaction = writer.BeginTransaction();

            // On a thread of its own, as the wait for a SQLite lock blocks.
            failing = Task.Run(() => scheduler.Start());
            await WaitUntilTheFirstStartHasBegun();
            await WithPatience(Task.Run(() => scheduler.Start()));
            failing.IsCompleted.Should().BeFalse("the premise: the recovery has yet to fail");
        }

        Func<Task> failed = () => WithPatience(failing);
        await failed.Should().ThrowAsync<SchedulerConfigException>().WithMessage("Failure occurred during job recovery.");
        await Repair(Fault.InRecovery);
        scheduler.InStandbyMode.Should().BeFalse("the overlapping start set the loop going");

        await StoreAMisfiredTrigger("resumed", paused: true);
        await scheduler.ResumeTrigger(new TriggerKey("resumed", Group));

        misfires.Misfired("resumed").IsCompleted.Should().BeTrue("a running scheduler's store applies the misfire as it resumes the trigger");
    }

    /// <summary>
    /// A shutdown during the recovery does not wait for it. The start then ends rather than start a misfire handler
    /// over a closed store, and plugins that have been shut down.
    /// </summary>
    [Test]
    public async Task AShutdownDuringTheRecoveryEndsTheStartAndLeavesNoThreadBehind()
    {
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMilliseconds(200));
        await LeaveWhatAKilledNodeLeaves();
        StoreThreads threads = new StoreThreads();

        Task starting;
        using (SqliteConnection writer = new SqliteConnection(connectionString))
        {
            await writer.OpenAsync();

            // Holds the database's write lock, which the recovery waits for until this is disposed.
            using SqliteTransaction transaction = writer.BeginTransaction();

            // On a thread of its own, as the wait for a SQLite lock blocks.
            starting = Task.Run(() => threads.Watch(() => scheduler.Start()));
            await WaitUntilTheFirstStartHasBegun();
            await WithPatience(Task.Run(() => scheduler.Shutdown()));
            starting.IsCompleted.Should().BeFalse("the premise: the shutdown did not wait for the start");
        }

        Exception failure = await FailureOf(starting);

        (await threads.LeftBehind()).Should().BeEmpty("nothing stops a misfire handler started after the shutdown looked for one");
        FailingOncePlugin.Starts.Should().Be(0, "the plugins have been shut down");
        ShouldSayTheSchedulerWasShutDown(failure);
    }

    /// <summary>
    /// A store that has shut down is started again by a new scheduler, as a hosted service that is stopped and
    /// started does when the container holds the store (<c>UsePersistentStore&lt;T&gt;</c>), and completes what it
    /// fires: a job that disallows concurrent execution fires more than once only if each firing is completed.
    /// </summary>
    [Test]
    public async Task AStoreGivenToANewSchedulerAfterItsShutdownCompletesWhatItFires()
    {
        JobStoreTX store = new JobStoreTX();
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMilliseconds(200), store);
        await WithPatience(scheduler.Start());
        await WithPatience(scheduler.Shutdown());

        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMilliseconds(200), store);
        StoreThreads threads = new StoreThreads();
        await WithPatience(threads.Watch(() => scheduler.Start()));

        IJobDetail job = JobBuilder.Create<ExclusiveJob>().WithIdentity("exclusive", Group).Build();
        await scheduler.ScheduleJob(job, TriggerBuilder.Create()
            .WithIdentity("exclusive", Group)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMilliseconds(100)).WithRepeatCount(2))
            .Build());
        await WithPatience(ExclusiveJob.FiredThreeTimes);
        await WaitUntilNothingIsFired();

        threads.Seen.Should().ContainSingle("the misfire handler runs again").Which.IsAlive.Should().BeTrue();
        await WithPatience(scheduler.Shutdown());
        (await threads.LeftBehind()).Should().BeEmpty();
    }

    private static void ShouldSayTheSchedulerWasShutDown(Exception failure)
    {
        failure.Should().BeOfType<OperationCanceledException>("the shutdown ended the start")
            .Which.Message.Should().Be("The Scheduler was shut down while it was starting.");
    }

    /// <summary>
    /// A scheduler with a generated instance id has another one after a restart. The store it takes over writes its
    /// firings under that id: under the last one, a cluster would recover them as those of a dead node while they run.
    /// </summary>
    [Test]
    public async Task AStoreGivenToANewSchedulerWritesItsFiringsUnderTheNewInstanceId()
    {
        JobStoreTX store = new JobStoreTX();
        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMinutes(1), store);
        await WithPatience(scheduler.Start());
        await WithPatience(scheduler.Shutdown());

        await BuildScheduler(misfireHandlerFrequency: TimeSpan.FromMinutes(1), store, instanceId: "node-b");
        await WithPatience(scheduler.Start());
        await scheduler.ScheduleJob(
            JobBuilder.Create<HeldJob>().WithIdentity("held", Group).Build(),
            TriggerBuilder.Create().WithIdentity("held", Group).WithExecutionGroup("batch").StartNow().Build());
        try
        {
            await WithPatience(HeldJob.Started);

            (await Scalar("SELECT INSTANCE_NAME FROM QRTZ_FIRED_TRIGGERS WHERE TRIGGER_NAME = 'held'")).Should().Be("node-b");
            (await Scalar("SELECT EXECUTION_GROUP FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = 'held'")).Should().Be("batch",
                "the optional columns are probed again for the new delegate, which would leave them out");
        }
        finally
        {
            HeldJob.Release();
        }

        await WaitUntilNothingIsFired();
    }

    /// <summary>What a start failed with, or <see langword="null" /> when it did not.</summary>
    private static async Task<Exception> FailureOf(Task start)
    {
        (await Task.WhenAny(start, Task.Delay(patience))).Should().BeSameAs(start, "nothing here waits for long");
        try
        {
            await start;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private async Task WaitUntilTheFirstStartHasBegun()
    {
        DateTime giveUp = DateTime.UtcNow.Add(patience);
        while ((await scheduler.GetMetaData()).RunningSince == null)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "the start marks the scheduler as it begins");
            await Task.Delay(10);
        }
    }

    private async Task BuildScheduler(TimeSpan misfireHandlerFrequency, IJobStore jobStore = null, string instanceId = InstanceId)
    {
        SchedulerBuilder config = SchedulerBuilder.Create(instanceId, SchedulerName);
        config.SetProperty("quartz.plugin.failingOnce.type", typeof(FailingOncePlugin).AssemblyQualifiedName);
        config.SetProperty("quartz.jobStore.misfireHandlerFrequency", ((int) misfireHandlerFrequency.TotalMilliseconds).ToString());
        config.UsePersistentStore(store =>
        {
            store.UseMicrosoftSQLite(connectionString);
            store.UseSystemTextJsonSerializer();
        });

        scheduler = jobStore is null
            ? await config.BuildScheduler()
            : await new FactoryOverOneStore(config.Properties, jobStore).GetScheduler();
        misfires = new MisfireListener();
        scheduler.ListenerManager.AddTriggerListener(misfires);
    }

    /// <summary>
    /// What a node killed mid-execution leaves: the fired row of a job that asks for recovery, and a trigger it had
    /// acquired. Both triggers are due in a year, so nothing but the recovery fires in the test.
    /// </summary>
    private async Task LeaveWhatAKilledNodeLeaves()
    {
        IJobDetail job = JobBuilder.Create<RecoveredJob>().WithIdentity("close", Group).StoreDurably().RequestRecovery().Build();
        await scheduler.AddJob(job, replace: false);
        foreach (string name in new[] { "acquired", "executing" })
        {
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity(name, Group).ForJob(job).StartAt(DateTimeOffset.UtcNow.AddYears(1)).Build());
        }

        await Execute("UPDATE QRTZ_TRIGGERS SET TRIGGER_STATE = 'ACQUIRED' WHERE TRIGGER_NAME = 'acquired'");
        await Execute(
            "INSERT INTO QRTZ_FIRED_TRIGGERS (SCHED_NAME, ENTRY_ID, TRIGGER_NAME, TRIGGER_GROUP, INSTANCE_NAME, FIRED_TIME, SCHED_TIME, PRIORITY, STATE, JOB_NAME, JOB_GROUP, IS_NONCONCURRENT, REQUESTS_RECOVERY) "
            + $"VALUES ('{SchedulerName}', 'killed-1', 'executing', '{Group}', '{InstanceId}', @fired, @fired, 5, 'EXECUTING', 'close', '{Group}', 0, 1)",
            ("@fired", DateTimeOffset.UtcNow.AddSeconds(-10).UtcTicks));
    }

    private async Task Break(Fault fault)
    {
        if (fault == Fault.InRecovery)
        {
            await Execute("CREATE TRIGGER fail_recovery BEFORE DELETE ON QRTZ_FIRED_TRIGGERS BEGIN SELECT RAISE(ABORT, 'The disk failed.'); END");
            return;
        }

        SqliteConnection.ClearAllPools();
        File.Move(databaseFile, databaseFile + ".down");
    }

    private async Task Repair(Fault fault)
    {
        if (fault == Fault.InRecovery)
        {
            await Execute("DROP TRIGGER fail_recovery");
            return;
        }

        File.Move(databaseFile + ".down", databaseFile);
    }

    /// <summary>
    /// A repeating trigger ten minutes past its fire time, which the misfire threshold of a minute misfires.
    /// Written into its row, since storing it moves a start in the past to now. Its policy moves it to its next
    /// hour, so it does not fire in the test.
    /// </summary>
    private async Task StoreAMisfiredTrigger(string name, bool paused = false)
    {
        IJobDetail job = JobBuilder.Create<RecoveredJob>().WithIdentity(name, Group).Build();
        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .StartAt(DateTimeOffset.UtcNow.AddHours(1))
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever().WithMisfireHandlingInstructionNextWithRemainingCount())
            .Build();
        await scheduler.ScheduleJob(job, trigger);
        if (paused)
        {
            await scheduler.PauseTrigger(trigger.Key);
        }

        await Execute(
            "UPDATE QRTZ_TRIGGERS SET START_TIME = @late, NEXT_FIRE_TIME = @late WHERE TRIGGER_NAME = @name",
            ("@late", DateTimeOffset.UtcNow.AddMinutes(-10).UtcTicks),
            ("@name", name));
    }

    private async Task WaitUntilNothingIsFired()
    {
        DateTime giveUp = DateTime.UtcNow.Add(patience);
        while (await Count("QRTZ_FIRED_TRIGGERS") > 0)
        {
            DateTime.UtcNow.Should().BeBefore(giveUp, "the recovered firing completes");
            await Task.Delay(50);
        }
    }

    private async Task<string> TriggerState(string name)
    {
        return (string) await Scalar("SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name", ("@name", name));
    }

    private async Task<int> Count(string table)
    {
        return Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM " + table));
    }

    private async Task<object> Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync();
    }

    private Task Execute(string sql, params (string Name, object Value)[] parameters) => Scalar(sql, parameters);

    /// <summary>Awaits a task that a regression could leave waiting. Task.WaitAsync is not on net472.</summary>
    private static async Task WithPatience(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(patience))).Should().BeSameAs(task, "nothing here waits for long");
        await task;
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

    /// <summary>A job that asks for recovery, counting its executions.</summary>
    public sealed class RecoveredJob : IJob
    {
        private static TaskCompletionSource<bool> recovered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private static int executions;

        public static Task Recovered => recovered.Task;

        public static int Executions => Volatile.Read(ref executions);

        public static void Reset()
        {
            recovered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            executions = 0;
        }

        public Task Execute(IJobExecutionContext context)
        {
            Interlocked.Increment(ref executions);
            if (context.Recovering)
            {
                recovered.TrySetResult(true);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A job that runs one execution at a time, and tells when it has run three.</summary>
    [DisallowConcurrentExecution]
    public sealed class ExclusiveJob : IJob
    {
        private static TaskCompletionSource<bool> firedThreeTimes = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private static int executions;

        public static Task FiredThreeTimes => firedThreeTimes.Task;

        public static void Reset()
        {
            firedThreeTimes = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            executions = 0;
        }

        public Task Execute(IJobExecutionContext context)
        {
            if (Interlocked.Increment(ref executions) == 3)
            {
                firedThreeTimes.TrySetResult(true);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A job that runs until it is released.</summary>
    public sealed class HeldJob : IJob
    {
        private static TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private static TaskCompletionSource<bool> released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public static Task Started => started.Task;

        public static void Release() => released.TrySetResult(true);

        public static void Reset()
        {
            started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task Execute(IJobExecutionContext context)
        {
            started.TrySetResult(true);
            return released.Task;
        }
    }

    /// <summary>A factory that builds each scheduler over the same store, as the container's does over its singleton.</summary>
    private sealed class FactoryOverOneStore : StdSchedulerFactory
    {
        private readonly IJobStore store;

        public FactoryOverOneStore(NameValueCollection properties, IJobStore store) : base(properties)
        {
            this.store = store;
        }

        protected override T InstantiateType<T>(Type implementationType)
        {
            return typeof(T) == typeof(IJobStore) ? (T) store : base.InstantiateType<T>(implementationType);
        }
    }

    /// <summary>A plugin whose first start fails when told to.</summary>
    public sealed class FailingOncePlugin : ISchedulerPlugin
    {
        public const string Message = "The plugin could not start.";

        private static int starts;

        public static bool Fail { get; set; }

        public static int Starts => Volatile.Read(ref starts);

        public static void Reset()
        {
            Fail = false;
            starts = 0;
        }

        public Task Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Start(CancellationToken cancellationToken = default)
        {
            return Interlocked.Increment(ref starts) == 1 && Fail ? throw new SchedulerException(Message) : Task.CompletedTask;
        }

        public Task Shutdown(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MisfireListener : TriggerListenerSupport
    {
        private readonly Dictionary<string, TaskCompletionSource<bool>> misfired = new Dictionary<string, TaskCompletionSource<bool>>();

        public override string Name => nameof(MisfireListener);

        /// <summary>Completes once the trigger of this name has misfired.</summary>
        public Task Misfired(string trigger) => Source(trigger).Task;

        public override Task TriggerMisfired(ITrigger trigger, CancellationToken cancellationToken = default)
        {
            Source(trigger.Key.Name).TrySetResult(true);
            return Task.CompletedTask;
        }

        private TaskCompletionSource<bool> Source(string trigger)
        {
            lock (misfired)
            {
                if (!misfired.TryGetValue(trigger, out TaskCompletionSource<bool> source))
                {
                    misfired[trigger] = source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                return source;
            }
        }
    }
}
