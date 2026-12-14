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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// An admin process built with <c>UseClusterObserver()</c> over the store and scheduler name its nodes
/// use (#4519): it refuses <c>Start()</c> before the store's start-up touches the nodes' rows, and lists
/// the nodes that check in, never itself.
/// </summary>
/// <remarks>
/// The recipe the external-leader how-to teaches, through the public switch, where
/// <c>AttachedStoreTest</c> reaches the same flag through a dashboard window. SQLite is never clustered,
/// which is the harder case for both promises: a store that is not clustered recovers every fired-trigger
/// row of its scheduler name at start-up, and answers the node listing with itself alone.
/// </remarks>
public sealed class ClusterObserverSqliteTest
{
    private const string SchedulerName = "orders";
    private const string AdminInstanceId = "admin";

    /// <summary>Event id of <c>ClusterLog.ObservedSchedulerNameAbsent</c>.</summary>
    private const int ObservedSchedulerNameAbsent = 3531;

    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("cluster-observer");
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database.Dispose();
    }

    /// <summary>
    /// A stray <c>Start()</c> in the admin process is refused before recovery: the node's acquired trigger
    /// and its fired-trigger row are where the node left them.
    /// </summary>
    /// <remarks>
    /// <c>ZeroSizeThreadPool</c> alone does not do this. A start reaches the store's start-up before the
    /// pool is asked for anything, and recovery puts the trigger back to <c>WAITING</c> and deletes the row,
    /// so a firing the node is in the middle of can run twice. The data is asserted before the exception,
    /// so a start that is not refused fails on what it did to the rows.
    /// </remarks>
    [Test]
    public async Task AnAdminProcessStartIsRefusedBeforeRecoveryTouchesTheNodesRows()
    {
        await using ServiceProvider node = await Node();

        await node.GetRequiredService<IJobStore>().AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddYears(2),
            MaxCount = 1,
            TimeWindow = TimeSpan.FromDays(1)
        });

        (await TriggerState()).Should().Be("ACQUIRED", "the premise: the node has acquired its trigger");
        (await FiredRowCount()).Should().Be(1, "and holds its fired-trigger row while it fires it");

        await using ServiceProvider admin = AdminProcess();
        IScheduler scheduler = await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        SchedulerException? refusal = null;
        try
        {
            await scheduler.Start();
        }
        catch (SchedulerException exception)
        {
            refusal = exception;
        }

        using AssertionScope scope = new();
        (await TriggerState()).Should().Be("ACQUIRED",
            "recovery would have put the node's trigger back to WAITING, for whichever process acquires next");
        (await FiredRowCount()).Should().Be(1,
            "recovery would have deleted the node's fired-trigger row, which is what lets a firing run twice");
        refusal.Should().NotBeNull("an observer's store refuses the start before its start-up runs");
        refusal?.Message.Should().Contain($"'{SchedulerName}'").And.Contain("UseClusterObserver()",
            "the refusal names the scheduler and the switch, so whoever pressed start learns why");
        scheduler.Status.Should().Be(SchedulerStatus.Created,
            "the refusal came before anything was created, so the scheduler is where it was built");
    }

    /// <summary>
    /// And it can still do what an admin process is for: write the schedule the nodes run.
    /// </summary>
    [Test]
    public async Task AnAdminProcessWritesTheScheduleTheNodesRead()
    {
        await using ServiceProvider node = await Node();
        await using ServiceProvider admin = AdminProcess();
        IScheduler scheduler = await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await scheduler.PauseTrigger(new TriggerKey("at-midnight", "nightly"));

        (await TriggerState()).Should().Be("PAUSED",
            "an observer changes no writes: it refuses the start and nothing a scheduler that has not started does");
    }

    /// <summary>
    /// The listing is the rows the nodes wrote under this scheduler name, and no node is the current one —
    /// not even one whose instance id the admin process shares.
    /// </summary>
    /// <remarks>
    /// Without the switch the asking scheduler is listed first, checked in or not, which is what an admin
    /// process warning "no node is running this schedule" had to filter out for itself.
    /// </remarks>
    [TestCase(AdminInstanceId)]
    [TestCase("node-a")]
    public async Task AnAdminProcessListsTheClustersNodesAndNeverItself(string adminInstanceId)
    {
        // Built for the schema it provisions; never started, so it writes no check-in of its own.
        await using ServiceProvider node = await Node();

        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        await WriteCheckIn("node-a", now);
        await WriteCheckIn("node-b", now);
        await WriteCheckIn("node-of-another-scheduler", now, schedulerName: "billing");

        await using ServiceProvider admin = AdminProcess(adminInstanceId);
        IScheduler scheduler = await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        List<ClusterNode> nodes = await scheduler.QueryClusterNodes();

        nodes.Select(x => x.InstanceId).Should().Equal(["node-a", "node-b"],
            "the listing is the check-in rows under this scheduler's name, and the observer writes none");
        nodes.Should().OnlyContain(x => !x.IsCurrentNode,
            "an observer is none of the nodes it reads, whatever instance id it was given");
        nodes.Should().OnlyContain(x => x.State == ClusterNodeState.Alive);
    }

    /// <summary>
    /// A scheduler that is not clustered writes no check-in row, so observing one lists nothing rather than
    /// a node that is not there.
    /// </summary>
    [Test]
    public async Task AnAdminProcessOverASchedulerThatWritesNoCheckInsListsNoNodes()
    {
        await using ServiceProvider node = await Node();
        await using ServiceProvider admin = AdminProcess();
        IScheduler scheduler = await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        (await scheduler.QueryClusterNodes()).Should().BeEmpty(
            "nothing has checked in under this name, and the admin process is no node to list in its place");
    }

    /// <summary>
    /// An admin process given a scheduler name nothing is stored under reads an empty schedule, and what it
    /// schedules runs nowhere: it says so as it is built, and names the schedulers the database holds (#4582).
    /// </summary>
    [Test]
    public async Task AnAdminProcessUnderANameNothingIsStoredUnderNamesTheSchedulersThere()
    {
        await using ServiceProvider node = await Node();
        await WriteCheckIn("node-of-another-scheduler", TimeProvider.System.GetUtcNow(), schedulerName: "billing");

        RecordingLoggerProvider logs = new();
        await using ServiceProvider admin = AdminProcess(schedulerName: "order", logs: logs);
        IScheduler scheduler = await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        (await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().BeEmpty(
            "the premise: every statement the admin process issues is scoped to a name nothing is stored under");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == ObservedSchedulerNameAbsent)
            .Which.Message.Should().Contain("'order'").And.Contain("'billing', 'orders'",
                "the names a reader compares theirs with: the clustered one by its check-in, the other by its trigger");
    }

    /// <summary>
    /// Under its nodes' name, it says nothing, whether or not they check in: under an external leader
    /// election they never do, and a dashboard opens an observer for each scheduler it finds, clustered or not.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnAdminProcessUnderItsNodesNameIsNotWarned(bool nodesCheckIn)
    {
        await using ServiceProvider node = await Node();
        await WriteCheckIn("node-of-another-scheduler", TimeProvider.System.GetUtcNow(), schedulerName: "billing");
        if (nodesCheckIn)
        {
            await WriteCheckIn("node-a", TimeProvider.System.GetUtcNow());
        }

        RecordingLoggerProvider logs = new();
        await using ServiceProvider admin = AdminProcess(logs: logs);
        await admin.GetRequiredService<ISchedulerFactory>().GetScheduler();

        logs.Entries.Should().NotContain(x => x.EventId.Id == ObservedSchedulerNameAbsent);
    }

    /// <summary>
    /// A node of the scheduler, which is what leaves rows in the shared database: one trigger due in a year.
    /// Built and never started, so no loop races an assertion.
    /// </summary>
    private async ValueTask<ServiceProvider> Node()
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = "node-a";
            });

            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
            });
        });

        ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await scheduler.ScheduleJob(
            JobBuilder.Create<NoOpJob>().WithIdentity("nightly", "batch").Build(),
            TriggerBuilder.Create()
                .WithIdentity("at-midnight", "nightly")
                .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                .Build());

        return provider;
    }

    /// <summary>
    /// The admin process the external-leader how-to describes: the nodes' store and scheduler name, no
    /// threads, and the observer switch.
    /// </summary>
    private ServiceProvider AdminProcess(string instanceId = AdminInstanceId, string schedulerName = SchedulerName, RecordingLoggerProvider? logs = null)
    {
        ServiceCollection services = new();
        if (logs is not null)
        {
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        }

        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = schedulerName;
                options.InstanceId = instanceId;
            });

            q.UseThreadPool<ZeroSizeThreadPool>();

            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.UseClusterObserver();
            });
        });

        return services.BuildServiceProvider();
    }

    private async Task WriteCheckIn(string instanceId, DateTimeOffset checkedIn, string schedulerName = SchedulerName)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL) "
            + "VALUES (@scheduler, @node, @checkedIn, 7500)";
        command.Parameters.AddWithValue("@scheduler", schedulerName);
        command.Parameters.AddWithValue("@node", instanceId);
        command.Parameters.AddWithValue("@checkedIn", checkedIn.UtcTicks);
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
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = 'at-midnight'";

        return (string) (await command.ExecuteScalarAsync())!;
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
