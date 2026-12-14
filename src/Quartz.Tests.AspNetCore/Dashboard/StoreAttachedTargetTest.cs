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

using System.Globalization;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Configuration;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// A dashboard pointed at a database, showing the scheduler another process runs out of it.
/// </summary>
/// <remarks>
/// <para>
/// This is <see href="https://github.com/quartznet/quartznet/issues/3772">#3772</see> end to end: a real
/// scheduler writes into a SQLite database — its job, its trigger, its firing, its execution history,
/// and a check-in row — and a second container that has never heard of it lists it as a window, reads
/// its schedule, its nodes and its history, and refuses everything that belongs to the process running
/// it.
/// </para>
/// <para>
/// The check-in row is written by hand because SQLite refuses to be clustered, so no store can write one
/// against this database. The row is what a clustered node would have written and is in exactly the
/// format the delegate reads: the check-in as UTC ticks and the interval as whole milliseconds. The
/// window's reading of it is the point of the case, not who put it there.
/// </para>
/// </remarks>
public sealed class StoreAttachedTargetTest
{
    private const string Target = "test";
    private const string ClusterScheduler = "reporting";
    private const string NodeA = "node-a";

    private static readonly TimeSpan CheckInInterval = TimeSpan.FromSeconds(30);

    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("store-attached");
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database.Dispose();
    }

    /// <summary>
    /// A window is listed under its bare name, and the dashboard's client asks the scheduler policy about it with the
    /// target its store was attached under, as the HTTP API and MCP do (#4245 review): a policy deciding by target
    /// decides a window named by its bare name.
    /// </summary>
    [Test]
    public async Task AWindowNamedByItsBareNameIsAskedAboutWithItsStoresTarget()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        TestSchedulerAuthorizationService authorization = new();
        authorization.Allowed.Add(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(
            database,
            services => services.Configure<QuartzDashboardOptions>(options => options.SchedulerAuthorizationPolicy = "Schedulers"),
            authorization: authorization);

        await dashboard.Client.QueryJobs(ClusterScheduler, new DashboardJobQuery());

        authorization.Asked.Select(static x => x.Resource).OfType<SchedulerResource>()
            .Should().Contain(resource => resource.SchedulerName == ClusterScheduler && resource.Target == Target)
            .And.NotContain(resource => resource.SchedulerName == ClusterScheduler && resource.Target == null,
                "the bare name reaches the scheduler behind the store's target");
    }

    [Test]
    public async Task AWindowShowsTheClustersSchedule()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        await RecordExecution(node, "import");

        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IQuartzApiClient client = dashboard.Client;

        List<SchedulerHeaderDto> schedulers = await client.GetSchedulers();
        SchedulerHeaderDto window = schedulers.Should().ContainSingle(x => x.SchedulerName == ClusterScheduler).Subject;

        window.Origin.Should().Be(SchedulerOrigin.Window,
            "nothing in this process runs it - it was found in a database, not registered");
        window.Target.Should().Be(Target, "the target says which database the name was found in");
        window.DisplayName.Should().Be("test/reporting",
            "a window's identity is the target and the scheduler name, and the dashboard spells it that way");
        window.Status.Should().Be(SchedulerStatus.Running,
            "a node is checking in, and the cluster's check-ins are the only liveness a shared store carries - "
            + "the window's own scheduler has never been started and never will be");

        PagedResult<JobKeyDto> jobs = await client.QueryJobs(ClusterScheduler, new DashboardJobQuery());
        jobs.Items.Should().ContainSingle(x => x.Name == "nightly",
            "the store is the contract: the job the other process stored is readable here without it being asked");

        PagedResult<TriggerHeaderDto> triggers = await client.QueryTriggers(ClusterScheduler, new DashboardTriggerQuery());
        triggers.Items.Should().ContainSingle(x => x.Name == "at-midnight" && x.Group == "nightly");

        List<ClusterNodeDto> nodes = await client.QueryClusterNodes(ClusterScheduler);
        nodes.Should().ContainSingle().Which.InstanceId.Should().Be(NodeA,
            "the window is not one of the cluster's nodes and must never be listed as one: it writes no "
            + "check-in row and can run nothing");
        nodes[0].State.Should().Be(ClusterNodeState.Alive);
        nodes[0].IsCurrentNode.Should().BeFalse("no row here belongs to the process reading them");

        PagedResult<DashboardHistoryEntry> executions = await client.QueryExecutions(
            new DashboardHistoryQuery { SchedulerName = ClusterScheduler });

        executions.Items.Should().ContainSingle()
            .Which.Should().Match<DashboardHistoryEntry>(
                entry => entry.JobName == "import" && entry.SchedulerInstanceId == NodeA,
                "the history is in the database the nodes share, so a window reads what they ran - which is the "
                + "whole reason the ADO history store exists");
    }

    /// <summary>
    /// A window declares nothing itself, and what each node declares is the node's own, so it cannot say whether
    /// the next start stores a trigger again (#4412).
    /// </summary>
    [Test]
    public async Task AWindowCannotSayWhetherATriggerIsDeclared()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        (await dashboard.Client.IsTriggerDeclaredAtStartup(ClusterScheduler, new TriggerKeyDto("nightly", "at-midnight"))).Should().BeNull(
            "false would say an edit lasts, which only the node that declares the trigger knows");
    }

    /// <summary>
    /// The pages address a window by its key, <c>test/reporting</c>, and the history tables are keyed by
    /// the scheduler's own name, <c>reporting</c>: every history read has to ask the store for the name.
    /// </summary>
    [Test]
    public async Task AWindowsHistoryIsReadByItsKey()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        await RecordExecution(node, "import");
        await RecordMisfire(node);

        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IQuartzApiClient client = dashboard.Client;

        SchedulerHeaderDto window = (await client.GetSchedulers()).Should().ContainSingle(x => x.SchedulerName == ClusterScheduler).Subject;
        window.Key.Should().Be("test/reporting", "the key is what the picker holds and every page addresses the window by");

        PagedResult<DashboardHistoryEntry> executions = await client.QueryExecutions(new DashboardHistoryQuery { SchedulerName = window.Key });
        executions.Items.Should().ContainSingle(
            "the rows are keyed by the scheduler's own name, which is what the store has to be asked for")
            .Which.JobName.Should().Be("import");

        (await client.CountMisfires(window.Key, DateTimeOffset.UtcNow.AddHours(-1))).Should().Be(1);

        List<JobRunStatus> statuses = await client.GetJobRunStatuses(window.Key, [new JobKeyDto("batch", "import")]);
        statuses.Should().ContainSingle().Which.RunCount.Should().Be(1);

        // The Overview's failing jobs read a window's statuses by its key too (#4411).
        (await client.QueryJobRunStatuses(new JobRunStatusQuery { SchedulerName = window.Key }))
            .Items.Should().ContainSingle().Which.Job.Name.Should().Be("import");
        (await client.QueryJobRunStatuses(new JobRunStatusQuery { SchedulerName = window.Key, Failing = true }))
            .Items.Should().BeEmpty("the one run recorded succeeded");

        PagedResult<TriggerRunStatus> triggers = await client.QueryTriggerRunStatuses(new TriggerRunStatusQuery
        {
            SchedulerName = window.Key,
            Triggers = [new TriggerKey("at-midnight", "nightly")]
        });
        triggers.Items.Should().ContainSingle("the trigger statuses are keyed by the scheduler's own name too")
            .Which.SchedulerName.Should().Be(ClusterScheduler);
    }

    /// <summary>
    /// A window reads each node's version off its row (#4411), so halfway through a rolling upgrade the
    /// Cluster page names the node still on the old one and what it costs.
    /// </summary>
    [Test]
    public async Task AWindowReadsEachNodesVersionAndSaysWhatAMixedClusterCosts()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow, version: "4.9.0");
        WriteCheckIn(ClusterScheduler, "node-b", DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        List<ClusterNodeDto> nodes = await dashboard.Client.QueryClusterNodes(ClusterScheduler);
        nodes.Single(x => x.InstanceId == NodeA).QuartzVersion.Should().Be("4.9.0");
        nodes.Single(x => x.InstanceId == "node-b").QuartzVersion.Should().BeNull("node-b's row has no stamp: it is older than 4.6");

        bool reports = NodeVersions.Reports(nodes, isWindow: true);
        NodeVersions.Label(nodes.Single(x => x.InstanceId == "node-b"), reports, answeringVersion: null).Should().Be("older than 4.6");

        MixedVersions mixed = NodeVersions.Mixed(nodes, reports)!;
        mixed.Should().NotBeNull("two live nodes run different versions");
        mixed.Groups.Select(group => group.Version).Should().Equal(["older than 4.6", "4.9.0"], "oldest first");
        mixed.Costs.Should().ContainSingle().Which.Should().Contain("node node-b").And.Contain("TRIGGER_ACCESS").And.Contain("never answered");
    }

    /// <summary>
    /// Trigger Detail's diagnosis reads a window as it reads a scheduler (#4411): the status from the
    /// cluster's check-ins, the job group's pause from the store, and the firing of the job a node is running,
    /// through the firing listing's job filter.
    /// </summary>
    [Test]
    public async Task AWindowIsDiagnosedFromTheStoreTheClusterShares()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        IScheduler nodeScheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await nodeScheduler.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupEquals("batch"), new PauseDetails { Reason = "quarter close", RequestedBy = "finance" });
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow, version: "4.9.0");
        WriteExecutingFiring("node-a-1", NodeA);
        WriteExecutingFiring("node-b-1", "node-b", jobName: "other");

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        SchedulerHeaderDto window = (await dashboard.Client.GetSchedulers()).Single(x => x.SchedulerName == ClusterScheduler);
        ITrigger trigger = await dashboard.Client.GetTrigger(window.Key, new TriggerKeyDto("nightly", "at-midnight"));
        TriggerState state = await dashboard.Client.GetTriggerState(window.Key, new TriggerKeyDto("nightly", "at-midnight"));

        TriggerDiagnosisFacts facts = await TriggerDiagnosis.Read(
            dashboard.Client,
            new DiagnosisSubject(window.Key, trigger, state, Pause: null, ContinuationParentExists: true, DateTimeOffset.UtcNow) { IsWindow = true });
        List<DiagnosisCheck> checks = TriggerDiagnosis.Evaluate(facts, value => value?.ToString("u", CultureInfo.InvariantCulture) ?? "-");

        state.Should().Be(TriggerState.Paused, "pausing the job group pauses its triggers");
        checks.Single(check => check.Name == "Scheduler").Text.Should().Be("Running: a node of the cluster checked in within its interval.");
        checks.Single(check => check.Name == "Job group").Text.Should().StartWith("'batch' is paused by finance at").And.Contain("(quarter close)");
        checks.Single(check => check.Name == "Its job's firings").Text.Should().StartWith("One running: on node " + NodeA,
            "the job filter finds the firing the node wrote for this job, and not node-b's of another");
    }

    /// <summary>
    /// A window whose database has no trigger status table, which the window validated when it opened but which is
    /// gone now: the read says so with <see cref="NotSupportedException" />, which the Triggers listing answers by
    /// leaving its last-run column out, rather than failing the page.
    /// </summary>
    [Test]
    public async Task AWindowOntoADatabaseWithoutTheTriggerStatusTableSaysWhichScriptCreatesIt()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        SchedulerHeaderDto window = (await dashboard.Client.GetSchedulers()).Should().ContainSingle(x => x.SchedulerName == ClusterScheduler).Subject;

        using (SqliteConnection connection = new(database.ConnectionString))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE QRTZ_TRIGGER_STATUS";
            command.ExecuteNonQuery();
        }

        Func<Task> read = async () => await dashboard.Client.QueryTriggerRunStatuses(new TriggerRunStatusQuery
        {
            SchedulerName = window.Key,
            Triggers = [new TriggerKey("at-midnight", "nightly")]
        });

        await read.Should().ThrowAsync<NotSupportedException>().WithMessage("*QRTZ_TRIGGER_STATUS*4.9/add_trigger_status_sqlite.sql*");
    }

    [Test]
    public async Task AWindowWithNoLiveNodeIsNotRunning()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        // The row a node that died an hour ago left behind: written, then never renewed. A node that shuts
        // down cleanly deletes its row instead (#4374).
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow - TimeSpan.FromHours(1));

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        List<SchedulerHeaderDto> schedulers = await dashboard.Client.GetSchedulers();
        schedulers.Should().ContainSingle(x => x.SchedulerName == ClusterScheduler)
            .Which.Status.Should().Be(SchedulerStatus.Shutdown,
                "every node that ever checked in has stopped, and a window judges a row by the interval the row "
                + "itself promised rather than by how long this process has been up");

        List<ClusterNodeDto> nodes = await dashboard.Client.QueryClusterNodes(ClusterScheduler);
        nodes.Should().ContainSingle().Which.State.Should().Be(ClusterNodeState.Failed);
    }

    [Test]
    public async Task AWindowWithNoCheckInRowSaysSoRatherThanGuessing()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        List<SchedulerHeaderDto> schedulers = await dashboard.Client.GetSchedulers();
        schedulers.Should().ContainSingle(x => x.SchedulerName == ClusterScheduler)
            .Which.Status.Should().Be(SchedulerStatus.Unknown,
                "a scheduler whose store is not clustered writes no check-in row at all, so there is nothing to "
                + "judge - and reporting it as stopped would be the false-dead reading shared-storage dashboards "
                + "are known for");
    }

    [Test]
    public async Task AWindowRefusesWhatBelongsToOneProcess()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IQuartzApiClient client = dashboard.Client;

        Func<Task> start = async () => await client.Start(ClusterScheduler);
        await start.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*window*",
                "starting a window would start the never-started scheduler this process built, and the nodes "
                + "doing the work would not notice");

        Func<Task> standby = async () => await client.Standby(ClusterScheduler);
        await standby.Should().ThrowAsync<NotSupportedException>();

        Func<Task> shutdown = async () => await client.Shutdown(ClusterScheduler);
        await shutdown.Should().ThrowAsync<NotSupportedException>();

        (await client.InterruptFireInstance(ClusterScheduler, "whatever")).Should().BeFalse(
            "from 4.7 an interrupt is a write to the firing's row, which a window can make; nothing runs under this id");

        // And the other half of the promise: what the store is, the window can do.
        bool paused = await client.PauseTrigger(ClusterScheduler, new TriggerKeyDto("nightly", "at-midnight"));
        paused.Should().BeTrue("pausing a trigger is a write to the shared tables, and any node will honour it");

        TriggerState state = await client.GetTriggerState(ClusterScheduler, new TriggerKeyDto("nightly", "at-midnight"));
        state.Should().Be(TriggerState.Paused);
    }

    /// <summary>
    /// A running firing's log is read where the firing runs, and a window runs nothing (#4437): the client answers
    /// <see cref="FireInstanceLogStatus.Unreachable" /> and asks the window nothing. Asked, the window would say it
    /// runs no such firing under its own id, which the page would read as another node running it.
    /// </summary>
    [Test]
    public async Task AWindowCannotFollowARunningFiringsLog()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        FireInstanceLogDto log = await dashboard.Client.GetFireInstanceLog(ClusterScheduler, new DashboardFireInstanceLogQuery
        {
            FireInstanceId = "running-on-node-a",
            After = 4,
            SchedulerInstanceId = NodeA,
        });

        log.Status.Should().Be(FireInstanceLogStatus.Unreachable);
        log.SchedulerInstanceId.Should().BeNull("the window is no node, and a NotRunning under its id would read as another node");
        log.Entries.Should().BeEmpty();
        log.Next.Should().Be(4, "the reader's cursor comes back as it went");
    }

    /// <summary>
    /// A window records an interrupt on the firing's row (#4141), as a 4.6 node does for a peer's firing, and
    /// the listing reads it back, so the page can say one is pending.
    /// </summary>
    [Test]
    public async Task AWindowRecordsAnInterruptForAFiringOnALiveNodeThatReadsOne()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow, version: "4.7.0");
        WriteExecutingFiring("fire-1", NodeA);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IQuartzApiClient client = dashboard.Client;

        FireInstanceDto before = (await client.QueryFireInstances(ClusterScheduler, new DashboardFireInstanceQuery())).Items.Should().ContainSingle().Subject;
        before.InterruptRequestedUtc.Should().BeNull("nobody has asked yet");

        (await client.InterruptFireInstance(ClusterScheduler, "fire-1")).Should().BeTrue(
            "node-a checks in, stamped 4.7, so it reads the request at its next check-in");

        InterruptRequestedTicks("fire-1").Should().NotBeNull("the request is a write to the firing's row");

        FireInstanceDto after = (await client.QueryFireInstances(ClusterScheduler, new DashboardFireInstanceQuery())).Items.Should().ContainSingle().Subject;
        after.InterruptRequestedUtc.Should().NotBeNull("the listing reads the request back, which is what Currently Executing shows");
    }

    [Test]
    public async Task AWindowRecordsAnInterruptForEveryRunningFiringOfAJob()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow, version: "4.7.0");
        WriteExecutingFiring("fire-1", NodeA);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        (await dashboard.Client.Interrupt(ClusterScheduler, new JobKeyDto("batch", "nightly"))).Should().BeTrue();
        InterruptRequestedTicks("fire-1").Should().NotBeNull("the job's running firing carries the request");
    }

    /// <summary>
    /// A node that would never read the request is refused by name rather than recorded and left to wait:
    /// the window, unlike a node, has no check-in to have learned that from, so it reads the row as it asks.
    /// </summary>
    [TestCase(false, null, 0, "writes no check-in row, which a node that is not clustered never does")]
    [TestCase(true, null, 0, "runs Quartz older than 4.6")]
    [TestCase(true, "4.5.3", 0, "runs Quartz 4.5.3")]
    [TestCase(true, "4.7.0", 2, "has not checked in since")]
    public async Task AWindowRefusesAnInterruptForAFiringOnANodeThatNeverReadsOne(bool checksIn, string? version, int hoursSilent, string reason)
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        if (checksIn)
        {
            WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow - TimeSpan.FromHours(hoursSilent), version);
        }

        WriteExecutingFiring("fire-1", NodeA);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        Func<Task> interrupt = async () => await dashboard.Client.InterruptFireInstance(ClusterScheduler, "fire-1");

        (await interrupt.Should().ThrowAsync<SchedulerException>())
            .WithMessage($"*'fire-1'*the node running it, '{NodeA}', {reason}*HTTP API or its agent*");
        InterruptRequestedTicks("fire-1").Should().BeNull("a request nobody will read is not recorded");
    }

    /// <summary>
    /// The trigger editor, the listing filters and the bulk actions are all writes and reads of the shared
    /// tables, so a window offers every one of them and the nodes read what it wrote.
    /// </summary>
    [Test]
    public async Task AWindowEditsFiltersAndActsOnASelectionThroughTheStore()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IQuartzApiClient client = dashboard.Client;
        TriggerKeyDto trigger = new("nightly", "at-midnight");

        (await client.UpdateTriggerDetails(ClusterScheduler, trigger, new TriggerDetailsUpdate()
            .WithDescription("edited through the window")
            .WithOverlapPolicy(OverlapPolicy.Skip))).Should().BeTrue(
            "an edit in place is an UPDATE of the trigger's row, which any node honours");

        IScheduler nodeScheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        ITrigger stored = (await nodeScheduler.GetTrigger(new TriggerKey("at-midnight", "nightly")))!;
        stored.Description.Should().Be("edited through the window", "the node reads what the window wrote");
        stored.OverlapPolicy.Should().Be(OverlapPolicy.Skip);

        PagedResult<TriggerHeaderDto> byJob = await client.QueryTriggers(
            ClusterScheduler, new DashboardTriggerQuery { Job = new JobKeyDto("batch", "nightly"), NameContains = "midnight" });
        byJob.Items.Should().ContainSingle().Which.Name.Should().Be("at-midnight");

        (await client.PauseTriggers(ClusterScheduler, [trigger])).Should().Equal([trigger]);
        (await client.GetTriggerState(ClusterScheduler, trigger)).Should().Be(TriggerState.Paused);
        (await client.ResumeTriggers(ClusterScheduler, [trigger])).Should().Equal([trigger]);
        (await client.UnscheduleJobs(ClusterScheduler, [trigger])).Should().Equal([trigger]);
        (await nodeScheduler.GetTrigger(new TriggerKey("at-midnight", "nightly"))).Should().BeNull();
    }

    /// <summary>
    /// A window computes the agenda in this process, from the tables the nodes share, and lists what the node itself
    /// would (#4438).
    /// </summary>
    [Test]
    public async Task AWindowListsTheSameAgendaAsTheNode()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        IScheduler nodeScheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset start = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(10);
        await nodeScheduler.ScheduleJob(TriggerBuilder.Create()
            .WithIdentity("every-20", "nightly")
            .ForJob(new JobKey("nightly", "batch"))
            .StartAt(start.AddMinutes(30))
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(20)).RepeatForever())
            .Build());
        WriteCheckIn(ClusterScheduler, NodeA, DateTimeOffset.UtcNow);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        UpcomingFiresDto window = await dashboard.Client.QueryUpcomingFires(ClusterScheduler, new DashboardUpcomingFiresQuery { From = start, To = start.AddHours(2) });
        Quartz.Impl.UpcomingFiresOutcome atTheNode = await Quartz.Impl.UpcomingFires.Query(
            nodeScheduler, new Quartz.Impl.UpcomingFiresQuery(start, start.AddHours(2), null, 1000), CancellationToken.None);

        window.Fires.Select(fire => (fire.FireTimeUtc, fire.Trigger.Group, fire.Trigger.Name)).Should().Equal(
            atTheNode.Result!.Fires.Select(fire => (fire.FireTimeUtc, fire.TriggerKey.Group, fire.TriggerKey.Name)),
            "the window reads the node's triggers out of the database they share");
        window.Fires.Select(fire => fire.FireTimeUtc - start).Should().Equal(
            [TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(50), TimeSpan.FromMinutes(70), TimeSpan.FromMinutes(90), TimeSpan.FromMinutes(110)]);
    }

    /// <summary>
    /// A window onto a store attached without <c>UseExecutionHistory()</c> says there is no history
    /// there, naming the store and the window, rather than showing this process's own history.
    /// </summary>
    [Test]
    public async Task AWindowOntoAStoreWithoutHistorySaysWhichStoreHasNone()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(database, history: false);

        Func<Task> read = async () => await dashboard.Client.QueryExecutions(
            new DashboardHistoryQuery { SchedulerName = ClusterScheduler });

        await read.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("The store attached as 'test', which 'reporting' is a window onto, keeps no execution history*UseExecutionHistory()*",
                "the page shows this text as it stands, so it has to say which store has no history and which "
                + "window reads through it - in a sentence that parses");
    }

    /// <summary>
    /// The window itself answers <c>GetExecutionHistoryStore()</c> with the attached database's history, the rows
    /// the dashboard reads for it (#4584).
    /// </summary>
    [Test]
    public async Task AWindowHandsOutTheHistoryOfTheDatabaseItIsAWindowOnto()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        await RecordExecution(node, "import");

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IScheduler window = dashboard.Provider.GetRequiredService<ISchedulerRepository>().Lookup(ClusterScheduler)!;

        IExecutionHistoryStore? history = await window.GetExecutionHistoryStore();

        history.Should().NotBeNull("the store was attached with UseExecutionHistory()");
        PagedResult<ExecutionHistoryEntry> page = await history!.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = ClusterScheduler });
        page.Items.Should().ContainSingle("the node's row, in the database the window is onto")
            .Which.Should().Match<ExecutionHistoryEntry>(entry => entry.JobName == "import" && entry.SchedulerInstanceId == NodeA);
    }

    /// <summary>
    /// The window hands out the very history object the dashboard reads for it: the attached store's, which only
    /// reads, so it applies only the ages the application stated (#4585). Not a store of the window's own container,
    /// which knew no options and kept 24 hours (#4584 review). The nodes keep 30 days and the run is 3 days old: a
    /// stated 30 days shows it, stating nothing bounds nothing and shows it, and a stated 2 days hides it, which a
    /// store of the window's own container, knowing no stated age, would not.
    /// </summary>
    [TestCase(30, 1, TestName = "{m}(30 days stated)")]
    [TestCase(null, 1, TestName = "{m}(nothing stated)")]
    [TestCase(2, 0, TestName = "{m}(2 days stated)")]
    public async Task AWindowHandsOutTheHistoryTheDashboardReads(int? statedRetentionDays, int expectedRows)
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler, historyRetention: TimeSpan.FromDays(30));
        await RecordExecution(node, "import", firedAtUtc: DateTimeOffset.UtcNow.AddDays(-3));

        await using DashboardHost dashboard = await DashboardHost.Attached(database, services =>
        {
            if (statedRetentionDays is { } days)
            {
                services.AddQuartzExecutionHistory(options => options.Retention = TimeSpan.FromDays(days));
            }
        });
        IScheduler window = dashboard.Provider.GetRequiredService<ISchedulerRepository>().Lookup(ClusterScheduler)!;
        AttachedStores attached = dashboard.Provider.GetRequiredService<AttachedStores>();
        IExecutionHistoryStore? lookedUp = ExecutionHistoryLookup.Find(
            dashboard.Provider,
            attached,
            dashboard.Provider.GetRequiredService<IExecutionHistoryStore>(),
            ClusterScheduler,
            out _,
            out _);

        IExecutionHistoryStore? handedOut = await window.GetExecutionHistoryStore();

        ExecutionHistoryQuery query = new() { SchedulerName = ClusterScheduler };
        (await lookedUp!.QueryExecutions(query)).Items.Should().HaveCount(expectedRows, "what the dashboard shows of a run 3 days old");
        (await handedOut!.QueryExecutions(query)).Items.Should().HaveCount(expectedRows,
            "the window reads as the dashboard does, not by what a store of its own container knows");
        handedOut.Should().BeSameAs(lookedUp, "one history for the window, whoever asks")
            .And.BeSameAs(attached.HistoryFor(ClusterScheduler));
        handedOut.Should().BeOfType<Quartz.Impl.AdoJobStore.AdoExecutionHistoryStore>()
            .Which.OnlyReads.Should().BeTrue("the shared object is the attached store's, which only reads");
    }

    /// <summary>
    /// Nothing a window does reaches its history's writers, which refuse (#4585): its start is refused before any
    /// firing, skip or misfire could happen, and resuming a trigger whose fire time has passed applies no misfire,
    /// because a store applies one on resume only while its scheduler runs. So its recorder is told nothing to write.
    /// A write through the store it hands out is refused (#4584).
    /// </summary>
    [Test]
    public async Task NothingAWindowDoesWritesItsHistory()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);
        IScheduler nodeScheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        TriggerKey late = new("late", "nightly");
        await nodeScheduler.ScheduleJob(TriggerBuilder.Create()
            .WithIdentity(late)
            .ForJob(new JobKey("nightly", "batch"))
            .StartAt(DateTimeOffset.UtcNow.AddHours(-2))
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromDays(1)).RepeatForever())
            .Build());
        await nodeScheduler.PauseTrigger(late);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);
        IScheduler window = dashboard.Provider.GetRequiredService<ISchedulerRepository>().Lookup(ClusterScheduler)!;
        SchedulerErrors errors = new();
        window.ListenerManager.AddSchedulerListener(errors);
        window.ListenerManager.GetTriggerListeners().Should().Contain(listener => listener is Quartz.Impl.ExecutionHistoryPlugin,
            "the window has a recorder, which would write a misfire it was told of");
        DateTimeOffset? lateFireTime = (await window.GetTrigger(late))!.NextFireTimeUtc;

        Func<Task> start = async () => await window.Start();
        await start.Should().ThrowAsync<SchedulerException>("a window is a cluster observer, and its start is refused");
        await window.ResumeTrigger(late);

        (await window.GetTriggerState(late)).Should().Be(TriggerState.Normal);
        (await window.GetTrigger(late))!.NextFireTimeUtc.Should().Be(lateFireTime, "no misfire was applied");
        errors.Seen.Should().BeEmpty("the recorder was told of no misfire, so it wrote nothing and nothing was refused");

        IExecutionHistoryStore history = (await window.GetExecutionHistoryStore())!;
        Func<Task> write = async () => await history.AddMisfire(new MisfireHistoryEntry(
            ClusterScheduler, AttachedStore.WindowInstanceId, late.Group, late.Name, new JobKey("nightly", "batch"), DateTimeOffset.UtcNow, lateFireTime));
        await write.Should().ThrowAsync<NotSupportedException>().WithMessage("*window*");
    }

    private sealed class SchedulerErrors : ISchedulerListener
    {
        public List<string> Seen { get; } = [];

        public ValueTask SchedulerError(IScheduler scheduler, SchedulerErrorContext error, CancellationToken cancellationToken = default)
        {
            Seen.Add(error.Message + " :: " + error.Exception?.Message);
            return default;
        }
    }

    /// <summary>
    /// A window onto a store attached without <c>UseExecutionHistory()</c> hands out no history, as the dashboard
    /// shows none for it, rather than this process's own (#4584).
    /// </summary>
    [Test]
    public async Task AWindowOntoAStoreWithoutHistoryHandsOutNone()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(database, history: false);
        IScheduler window = dashboard.Provider.GetRequiredService<ISchedulerRepository>().Lookup(ClusterScheduler)!;

        window.Should().NotBeNull();
        (await window.GetExecutionHistoryStore()).Should().BeNull(
            "the lookup refuses a window with no history rather than answering with this process's shared store");
    }

    [Test]
    public async Task AWindowHasNoLiveEventStream()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(database);

        SchedulerEventLookup.For(dashboard.Provider, ClusterScheduler).Should().BeNull(
            "a database carries a schedule, not a feed of what happened to it - and answering with this "
            + "process's own broker would show another cluster's name over this process's firings");

        SchedulerEventLookup.For(dashboard.Provider, "local").Should().NotBeNull(
            "a scheduler of this process still has the one the container registered");
    }

    [Test]
    public async Task ANameThisProcessAlreadyUsesIsRefusedNamingBoth()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        await using DashboardHost dashboard = await DashboardHost.Attached(
            database,
            services => services.AddQuartz(ClusterScheduler, q => q.UseInMemoryStore()));

        AttachedStore store = dashboard.Provider.GetRequiredService<AttachedStores>().Stores.Should().ContainSingle().Subject;

        store.Refusals.Should().ContainKey(ClusterScheduler)
            .WhoseValue.Should().Contain("test/reporting").And.Contain("'reporting'",
                "a scheduler in the database that cannot be shown must say so naming both the window it would "
                + "have been and the scheduler already wearing the name");

        List<SchedulerHeaderDto> schedulers = await dashboard.Client.GetSchedulers();
        schedulers.Should().ContainSingle(x => x.SchedulerName == ClusterScheduler)
            .Which.Origin.Should().Be(SchedulerOrigin.Container,
                "the scheduler under that name is this container's, and it keeps the name");
    }

    [Test]
    public async Task RediscoveryPicksUpASchedulerThatAppearsLater()
    {
        await using ServiceProvider node = await StartNode(ClusterScheduler);

        FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using DashboardHost dashboard = await DashboardHost.Attached(
            database,
            services => services.AddSingleton<TimeProvider>(clock));

        (await dashboard.Client.GetSchedulers()).Should().NotContain(x => x.SchedulerName == "billing");

        // A second service starts scheduling into the same tables, which is the case a one-off discovery
        // would never notice.
        await using ServiceProvider later = await StartNode("billing");

        clock.Advance(TimeSpan.FromMinutes(1));

        List<SchedulerHeaderDto> schedulers = [];
        await Eventually.Until(() =>
        {
            schedulers = dashboard.Client.GetSchedulers().AsTask().GetAwaiter().GetResult();
            return schedulers.Exists(x => x.SchedulerName == "billing");
        });

        schedulers.Should().ContainSingle(x => x.SchedulerName == "billing")
            .Which.Origin.Should().Be(SchedulerOrigin.Window);
    }

    /// <summary>
    /// A scheduler of another process: a real container, a real store, a job and a trigger in the shared
    /// database.
    /// </summary>
    private async ValueTask<ServiceProvider> StartNode(string schedulerName, TimeSpan? historyRetention = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        if (historyRetention is { } retention)
        {
            // The node's own sweep starts at its first write, and would delete an older row by the default 24 hours.
            services.AddQuartzExecutionHistory(options => options.Retention = retention);
        }

        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options =>
            {
                options.InstanceName = schedulerName;
                options.InstanceId = NodeA;
            });

            quartz.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.UseExecutionHistory();
            });
        });

        ServiceProvider provider = services.BuildServiceProvider();

        // Creating the scheduler provisions the schema; scheduling is what puts this scheduler's name in
        // the tables the dashboard discovers it from.
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await scheduler.ScheduleJob(
            JobBuilder.Create<NightlyJob>().WithIdentity("nightly", "batch").StoreDurably().Build(),
            TriggerBuilder.Create()
                .WithIdentity("at-midnight", "nightly")
                .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                .Build());

        return provider;
    }

    /// <summary>
    /// What a firing leaves behind, written through the store the nodes share.
    /// </summary>
    /// <remarks>
    /// Written rather than fired, for the reason <c>DashboardDatabaseHistoryTest</c> writes its rows: the
    /// case is about what a window can read out of the database, and a real firing would make it about
    /// how long a job takes to start.
    /// </remarks>
    private static ValueTask RecordExecution(IServiceProvider node, string jobName, DateTimeOffset? firedAtUtc = null)
    {
        return node.GetRequiredService<IExecutionHistoryStore>().AddExecution(new ExecutionHistoryEntry(
            SchedulerName: ClusterScheduler,
            SchedulerInstanceId: NodeA,
            JobGroup: "batch",
            JobName: jobName,
            TriggerGroup: "nightly",
            TriggerName: "at-midnight",
            FiredAtUtc: firedAtUtc ?? DateTimeOffset.UtcNow.AddMinutes(-1),
            Duration: TimeSpan.FromSeconds(2),
            Succeeded: true,
            ExceptionMessage: null));
    }

    /// <summary>
    /// A missed firing, written the way <see cref="RecordExecution" /> writes a run.
    /// </summary>
    private static ValueTask RecordMisfire(IServiceProvider node)
    {
        return node.GetRequiredService<IExecutionHistoryStore>().AddMisfire(new MisfireHistoryEntry(
            SchedulerName: ClusterScheduler,
            SchedulerInstanceId: NodeA,
            TriggerGroup: "nightly",
            TriggerName: "at-midnight",
            JobKey: new JobKey("import", "batch"),
            MisfiredAtUtc: DateTimeOffset.UtcNow.AddMinutes(-2),
            ScheduledFireTimeUtc: null));
    }

    /// <summary>
    /// The check-in row a clustered node writes, in the format <c>StdAdoDelegate</c> reads it back in:
    /// the timestamp as UTC ticks, the interval as whole milliseconds.
    /// </summary>
    private void WriteCheckIn(string schedulerName, string instanceId, DateTimeOffset checkedInAt, string? version = null)
    {
        using SqliteConnection connection = new(database.ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL, QUARTZ_VERSION) "
            + "VALUES (@scheduler, @instance, @checkin, @interval, @version)";
        command.Parameters.AddWithValue("@scheduler", schedulerName);
        command.Parameters.AddWithValue("@instance", instanceId);
        command.Parameters.AddWithValue("@checkin", checkedInAt.UtcTicks);
        command.Parameters.AddWithValue(
            "@interval",
            (long) CheckInInterval.TotalMilliseconds);
        command.Parameters.AddWithValue("@version", (object?) version ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// The row a node writes for a firing it is running, as the node itself would: <c>EXECUTING</c>, with
    /// the job's key. Written by hand for the reason the check-in row is: nothing here runs the job.
    /// </summary>
    private void WriteExecutingFiring(string entryId, string instanceId, string jobName = "nightly")
    {
        using SqliteConnection connection = new(database.ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO QRTZ_FIRED_TRIGGERS (SCHED_NAME, ENTRY_ID, TRIGGER_NAME, TRIGGER_GROUP, INSTANCE_NAME, FIRED_TIME, SCHED_TIME, PRIORITY, STATE, JOB_NAME, JOB_GROUP, IS_NONCONCURRENT, REQUESTS_RECOVERY) "
            + "VALUES (@scheduler, @entry, 'at-midnight', 'nightly', @instance, @fired, @fired, 5, 'EXECUTING', @job, 'batch', 0, 0)";
        command.Parameters.AddWithValue("@scheduler", ClusterScheduler);
        command.Parameters.AddWithValue("@entry", entryId);
        command.Parameters.AddWithValue("@instance", instanceId);
        command.Parameters.AddWithValue("@fired", DateTimeOffset.UtcNow.UtcTicks);
        command.Parameters.AddWithValue("@job", jobName);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// <c>INTERRUPT_REQUESTED_TIME</c> on a firing's row, as ticks, or <see langword="null" /> when no request
    /// was recorded.
    /// </summary>
    private long? InterruptRequestedTicks(string entryId)
    {
        using SqliteConnection connection = new(database.ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT INTERRUPT_REQUESTED_TIME FROM QRTZ_FIRED_TRIGGERS WHERE ENTRY_ID = @entry";
        command.Parameters.AddWithValue("@entry", entryId);
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A dashboard process: its container, its discovery started, and the client its pages read through.
    /// </summary>
    private sealed class DashboardHost : IAsyncDisposable
    {
        private DashboardHost(ServiceProvider provider, IQuartzApiClient client)
        {
            Provider = provider;
            Client = client;
        }

        public ServiceProvider Provider { get; }

        public IQuartzApiClient Client { get; }

        public static async ValueTask<DashboardHost> Attached(
            SqliteTestDatabase database,
            Action<IServiceCollection>? configure = null,
            bool history = true,
            TestSchedulerAuthorizationService? authorization = null)
        {
            ServiceCollection services = new();
            services.AddLogging();

            // A scheduler of this process, so that every case says something about the difference between
            // one of these and a window.
            services.AddQuartz("local", q => q.UseInMemoryStore());

            services.AddQuartzDashboard(options => options.AttachStore(
                Target,
                store =>
                {
                    store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);

                    if (history)
                    {
                        store.UseExecutionHistory();
                    }
                }));

            configure?.Invoke(services);

            ServiceProvider provider = services.BuildServiceProvider();

            // The hosted service the dashboard registers, run on its own: the rest of what a host starts
            // needs mapped endpoints, and this case is about what discovery does.
            AttachedStoreDiscovery discovery = provider.GetServices<IHostedService>()
                .OfType<AttachedStoreDiscovery>()
                .Single();

            await discovery.StartAsync(CancellationToken.None);

            IOptions<QuartzDashboardOptions> options = provider.GetRequiredService<IOptions<QuartzDashboardOptions>>();
            InProcessQuartzApiClient client = new(
                provider.GetRequiredService<ISchedulerRepository>(),
                provider.GetRequiredService<ISchedulerRegistry>(),
                options,
                provider.GetRequiredService<IExecutionHistoryStore>(),
                provider,
                new SchedulerAuthorization(options, authorization ?? new TestSchedulerAuthorizationService(), new TestAuthenticationStateProvider()),
                provider.GetRequiredService<AttachedStores>());

            return new DashboardHost(provider, client);
        }

        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
        }
    }

    private sealed class NightlyJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
