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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A recovered firing reports the scheduled fire time of the firing it runs again, to the tick, on both of
/// the paths that build a recovery trigger: cluster recovery of a dead node, and a node recovering its own
/// firing when it starts again. However late it comes round, it is never a misfire.
/// </summary>
/// <remarks>
/// <para>
/// Startup recovery always started its trigger at the fired-trigger row's scheduled time and ignored the
/// misfire policy. Cluster recovery started its trigger at the time the firing actually ran and fired it now
/// on a misfire. Its <see cref="TriggerFiredBundle.ScheduledFireTimeUtc" /> was the original's fire time
/// rather than its scheduled time, and a long job's recovery waited for the misfire handler and was announced
/// as a misfire of a firing nobody missed. It also left out the scheduled-fire-time marker startup recovery
/// writes.
/// </para>
/// <para>
/// The firing left behind runs ten seconds late, so its fire time and its scheduled time differ, and is due
/// a quarter second past the second, which the string markers on the recovery trigger's data cannot say.
/// The harness is <see cref="RecoveredExecutionGroupSqliteTest" />'s, with <see cref="SystemTime.UtcNow" />
/// as the clock. <c>main</c> runs a third path, the hand-back of a firing a shutdown cancels, which 3.x does
/// not have.
/// </para>
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class RecoveryScheduledFireTimeSqliteTest
{
    public enum RecoveryPath
    {
        ClusterRecovery,
        StartupRecovery
    }

    private const string SchedulerName = "recovery-scheduled-fire-time";

    private static readonly TimeSpan late = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan misfireThreshold = TimeSpan.FromMinutes(1);
    private static readonly JobKey jobKey = new JobKey("render", "recovery");
    private static readonly TriggerKey triggerKey = new TriggerKey("t-render", "recovery");
    private static readonly DateTimeOffset due = new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero).AddMilliseconds(250);

    private readonly List<JobStoreTX> stores = new List<JobStoreTX>();
    private string databaseFile;
    private string connectionString;
    private Func<DateTimeOffset> originalClock;
    private DateTimeOffset now;

    [SetUp]
    public void CreateDatabaseAndClock()
    {
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-recovery-scheduled-fire-time-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();

        originalClock = SystemTime.UtcNow;
        now = due;
        SystemTime.UtcNow = () => now;
    }

    [TearDown]
    public async Task DisposeNodesAndClock()
    {
        foreach (JobStoreTX store in stores)
        {
            await store.Shutdown();
        }

        stores.Clear();
        SystemTime.UtcNow = originalClock;

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    [TestCase(RecoveryPath.ClusterRecovery)]
    [TestCase(RecoveryPath.StartupRecovery)]
    public async Task ARecoveredFiringReportsTheOriginalsScheduledFireTime(RecoveryPath path)
    {
        (JobStoreTX node, _) = await StoreTheRecoveryTrigger(path);
        TriggerFiredBundle recovered = await Fire(node);

        recovered.Recovering.Should().BeTrue("the premise: this is the recovery trigger's firing");
        recovered.ScheduledFireTimeUtc.Should().Be(due,
            "a recovery runs the original firing again, so it reports the time that firing was scheduled for, "
            + "not the time it ran");
    }

    /// <summary>
    /// The markers on the recovery trigger name both times of the firing it replays, on either path, as
    /// <see cref="IJobExecutionContext.RecoveringTriggerKey" />'s neighbours do.
    /// </summary>
    [TestCase(RecoveryPath.ClusterRecovery)]
    [TestCase(RecoveryPath.StartupRecovery)]
    public async Task ARecoveryTriggerNamesTheScheduledFireTimeOfTheFiringItReplays(RecoveryPath path)
    {
        (JobStoreTX node, _) = await StoreTheRecoveryTrigger(path);
        TriggerFiredBundle recovered = await Fire(node);

        recovered.Trigger.JobDataMap.GetString(SchedulerConstants.FailedJobOriginalTriggerFiretime).Should().Be(
            Convert.ToString(due + late, CultureInfo.InvariantCulture), "the time the original firing ran");
        recovered.Trigger.JobDataMap.GetString(SchedulerConstants.FailedJobOriginalTriggerScheduledFiretime).Should().Be(
            Convert.ToString(due, CultureInfo.InvariantCulture),
            "and the time it was scheduled for, which startup recovery always wrote and cluster recovery left out");
    }

    /// <summary>
    /// A recovery sixty-five seconds after the original was due, which ran fifty-five seconds before: past the
    /// one-minute threshold counted from the due time, inside it counted from the fire time. A recovery is
    /// never a misfire, so neither count matters: the next acquisition takes it.
    /// </summary>
    [TestCase(RecoveryPath.ClusterRecovery)]
    public async Task ARecoveryJustPastTheThresholdIsAcquiredAtOnceAndIsNoMisfire(RecoveryPath path)
    {
        await TheRecoveryIsAcquiredAtOnceAndIsNoMisfire(path, misfireThreshold - late + TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A recovery ten minutes after the original fired, as a long job's cluster recovery is: far past the
    /// threshold, and still taken by the next acquisition, with no misfire raised for a firing nobody missed.
    /// </summary>
    [TestCase(RecoveryPath.ClusterRecovery)]
    public async Task ARecoveryLongAfterTheOriginalFiredIsAcquiredAtOnceAndIsNoMisfire(RecoveryPath path)
    {
        await TheRecoveryIsAcquiredAtOnceAndIsNoMisfire(path, TimeSpan.FromMinutes(10));
    }

    /// <summary>
    /// Stores <paramref name="path" />'s recovery trigger, moves the clock on, and runs what a scheduler runs: a
    /// misfire pass, then an acquisition. The recovery is acquired by it, reports the original's due time, and
    /// neither the pass nor the listeners saw a misfire.
    /// </summary>
    private async Task TheRecoveryIsAcquiredAtOnceAndIsNoMisfire(RecoveryPath path, TimeSpan afterTheOriginalFired)
    {
        (JobStoreTX node, ISchedulerSignaler signaler) = await StoreTheRecoveryTrigger(path);
        now += afterTheOriginalFired;

        RecoverMisfiredJobsResult pass = await node.DoRecoverMisfires(Guid.NewGuid(), CancellationToken.None);
        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(node);
        int misfiresAnnounced = Fake.GetCalls(signaler).Count(call => call.Method.Name == nameof(ISchedulerSignaler.NotifyTriggerListenersMisfired));

        using (new AssertionScope())
        {
            pass.ProcessedMisfiredTriggerCount.Should().Be(0, "a recovery trigger ignores the misfire policy, so the pass passes it over");
            misfiresAnnounced.Should().Be(0, "no TriggerMisfired is raised for a firing nobody missed");
            acquired.Should().ContainSingle("the next acquisition takes the recovery, however late it is")
                .Which.Key.Group.Should().Be(SchedulerConstants.DefaultRecoveryGroup);
        }

        TriggerFiredBundle recovered = (await node.TriggersFired(acquired)).Should().ContainSingle().Which.TriggerFiredBundle;
        recovered.FireTimeUtc.Should().Be(due + late + afterTheOriginalFired, "it runs now");
        recovered.ScheduledFireTimeUtc.Should().Be(due, "it reports the time the original firing was due, to the tick");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Helpers
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Leaves a firing behind and has <paramref name="path" /> store the recovery trigger for it, without
    /// firing it. Answers the node holding the trigger, and the signaler it reports misfires to.
    /// </summary>
    private async Task<(JobStoreTX Node, ISchedulerSignaler Signaler)> StoreTheRecoveryTrigger(RecoveryPath path)
    {
        if (path == RecoveryPath.StartupRecovery)
        {
            (JobStoreTX killed, _) = await BuildNode("one");
            await LeaveAFiringBehind(killed);
            await killed.Shutdown();
            stores.Remove(killed);

            // The store's own start: it recovers the node's own firing.
            (JobStoreTX restarted, ISchedulerSignaler restartedSignaler) = await BuildNode("one");
            await restarted.SchedulerStarted();
            return (restarted, restartedSignaler);
        }

        (JobStoreTX dead, _) = await BuildNode("node-a");
        await LeaveAFiringBehind(dead);

        // A SQLite store is not configured clustered, so it is told after it is built. Its first check-in finds
        // the dead node's row with no scheduler state beside it, and recovers it.
        (JobStoreTX survivor, ISchedulerSignaler survivorSignaler) = await BuildNode("node-b");
        survivor.Clustered = true;
        (await survivor.DoCheckin(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's firing");
        return (survivor, survivorSignaler);
    }

    /// <summary>
    /// What a node killed mid-execution leaves in the database: an hourly trigger's firing, due at
    /// <see cref="due" /> and fired ten seconds later, that asks to be recovered and is never completed.
    /// </summary>
    private async Task LeaveAFiringBehind(JobStoreTX node)
    {
        await node.StoreJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).RequestRecovery().StoreDurably().Build(), replaceExisting: false);

        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartAt(due)
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await node.StoreTrigger(trigger, replaceExisting: false);

        now += late;
        TriggerFiredBundle bundle = await Fire(node);
        bundle.ScheduledFireTimeUtc.Should().Be(due, "the premise: the original firing was due at the quarter second");
        bundle.FireTimeUtc.Should().Be(due + late, "and ran ten seconds later");
    }

    private Task<IReadOnlyCollection<IOperableTrigger>> Acquire(JobStoreTX store)
    {
        return store.AcquireNextTriggers(now.AddMinutes(1), 1, TimeSpan.Zero);
    }

    /// <summary>Acquires and fires the one trigger due, as the scheduler thread would.</summary>
    private async Task<TriggerFiredBundle> Fire(JobStoreTX store)
    {
        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(store);
        acquired.Should().ContainSingle("one trigger is due");

        IReadOnlyCollection<TriggerFiredResult> fired = await store.TriggersFired(acquired);
        return fired.Should().ContainSingle().Which.TriggerFiredBundle;
    }

    private async Task<(JobStoreTX Node, ISchedulerSignaler Signaler)> BuildNode(string instanceId)
    {
        // A data source per node, as two processes would have: a store's shutdown shuts its own down.
        string dataSource = $"recovery-scheduled-fire-time-{instanceId}-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

        SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
        serializer.Initialize();

        JobStoreTX store = new JobStoreTX
        {
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = SchedulerName,
            InstanceId = instanceId,
            DriverDelegateType = typeof(SQLiteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
            MisfireThreshold = misfireThreshold,
        };

        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        await store.Initialize(new SimpleTypeLoadHelper(), signaler);
        stores.Add(store);
        return (store, signaler);
    }

    private void InstallSchemaFromFreshInstallScript()
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql"));
        command.ExecuteNonQuery();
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

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
