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

using System.Text;

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A stored trigger whose row can no longer be read back into a trigger costs that trigger, not the
/// scheduler.
/// </summary>
/// <remarks>
/// <para>
/// A cron expression the parser refuses — one carried over from a version that read it, a row edited by
/// hand — failed the read of every trigger beside it, and once due it is first in fire-time order on every
/// pass. Every acquisition round threw, so nothing fired at all; the misfire pass and a serial job's
/// completion met it the same way. The store now reads the triggers one at a time when a read fails so,
/// stores the one that fails <c>ERROR</c>, logs event 3064 naming the expression, tells the listeners, and
/// goes on with the rest.
/// </para>
/// <para>
/// One store on a SQLite file, driven by hand, with the row spoiled by an <c>UPDATE</c> as a hand edit
/// would. Run with the shipped SQLite delegate, whose rounds read their candidates through the store's own
/// read, and with a delegate of someone's own, whose rounds read them through <c>SelectTriggers</c>.
/// </para>
/// </remarks>
[TestFixture(true)]
[TestFixture(false)]
public sealed class UnreadableStoredTriggerSqliteTest : UnreadableStoredTriggerSqliteTestBase
{
    public UnreadableStoredTriggerSqliteTest(bool shippedDelegate) : base(shippedDelegate)
    {
    }

    [Test]
    public async Task AnAcquisitionRoundStoresTheUnreadableTriggerErrorAndAcquiresTheOthers()
    {
        await ScheduleCron("spoiled", "0 0 12 1 JAN ?");
        await ScheduleOneOff("healthy", Epoch.AddSeconds(2));
        await Spoil("spoiled", "0 0 12 1 JAN/13 ?", nextFireTime: Epoch.AddSeconds(1));

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(Request());

        acquired.Select(x => x.Key.Name).Should().Equal(["healthy"],
            "the row that cannot be read is left out, and the trigger due beside it is acquired as if it were not there");
        (await StateOf("spoiled")).Should().Be("ERROR", "stored ERROR, so that no later round reads it again");
        A.CallTo(() => Signaler.NotifySchedulerListenersTriggerInError(new TriggerKey("spoiled", Group), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        Logs.Entries.Should().ContainSingle(x => x.EventId.Id == UnreadableTriggerParkedInError)
            .Which.Message.Should().Contain("spoiled");
        Logs.Entries.Single(x => x.EventId.Id == UnreadableTriggerParkedInError).Exception!.ToString()
            .Should().Contain("0 0 12 1 JAN/13 ?", "the log names the stored expression an operator has to fix");

        await Store.ReleaseAcquiredTrigger(acquired[0]);
        (await Store.AcquireNextTriggers(Request())).Select(x => x.Key.Name).Should().Equal(["healthy"],
            "the next round meets no unreadable row at all");
    }

    /// <summary>
    /// The failure's message goes to the dashboard and the HTTP API, whose readers may not be allowed to see job data
    /// (<c>MaskedJobDataKeys</c>). A read under the store's guard and one that is not keep the stored JSON out of it alike.
    /// </summary>
    [Test]
    public async Task AFailureToReadStoredJobDataQuotesItInTheInnerExceptionOnly()
    {
        await ScheduleOneOff("damaged", Epoch.AddSeconds(1));
        await SpoilJobData("damaged", """{"password":"hunter2","region":""");

        Func<Task>[] reads =
        [
            () => Store.GetJob(new JobKey("damaged", Group)).AsTask(),
            () => Store.GetTrigger(new TriggerKey("damaged", Group)).AsTask(),
            () => Store.GetTriggersForJob(new JobKey("damaged", Group)).AsTask(),
        ];

        using AssertionScope scope = new();
        foreach (Func<Task> read in reads)
        {
            JobPersistenceException failure = (await read.Should().ThrowAsync<JobPersistenceException>()).Which;

            failure.Message.Should().EndWith("the stored JSON could not be deserialized, and the inner exception quotes it")
                .And.NotContain("hunter2");
            failure.ToString().Should().Contain("hunter2", "the log has the whole diagnostic of a corrupt value");
        }
    }

    /// <summary>
    /// A trigger whose row in its type table is missing cannot be read either, and is parked the same way, with
    /// a reason that names the trigger, its type and the table (#4603).
    /// </summary>
    [Test]
    public async Task AnAcquisitionRoundStoresATriggerWithoutItsTypeRowErrorAndAcquiresTheOthers()
    {
        await ScheduleOneOff("orphaned", Epoch.AddSeconds(1));
        await ScheduleOneOff("healthy", Epoch.AddSeconds(2));
        await DeleteTypeRow("QRTZ_SIMPLE_TRIGGERS", "orphaned");

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(Request());

        acquired.Select(x => x.Key.Name).Should().Equal(["healthy"]);
        (await StateOf("orphaned")).Should().Be("ERROR");
        Logs.Entries.Single(x => x.EventId.Id == UnreadableTriggerParkedInError).Exception!.Message
            .Should().Contain($"'{Group}.orphaned'").And.Contain("SIMPLE").And.Contain("QRTZ_SIMPLE_TRIGGERS");
    }

    [Test]
    public async Task ARoundOfOneUnreadableTriggerParksItWithoutFailing()
    {
        await ScheduleCron("spoiled", "0 0 12 1 JAN ?");
        await Spoil("spoiled", "0 0 12 1 JAN/13 ?", nextFireTime: Epoch.AddSeconds(1));

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(Request());

        acquired.Should().BeEmpty("the only candidate cannot be read");
        (await StateOf("spoiled")).Should().Be("ERROR");
    }

    [Test]
    public async Task ASerialJobsCompletionStoresItsUnreadableLateTriggerErrorAndCompletes()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("serial", Group).DisallowConcurrentExecution().StoreDurably().Build();
        await Store.AddJob(job);
        await ScheduleOneOff("runs", Epoch.AddSeconds(1), job);
        await ScheduleCron("late", "0 0 12 1 JAN ?", job);

        IOperableTrigger running = (await Store.AcquireNextTriggers(Request())).Should().ContainSingle().Subject;
        TriggerFiredBundle fired = (await Store.TriggersFired([running])).Should().ContainSingle().Subject.TriggerFiredBundle!;
        (await StateOf("late")).Should().Be("BLOCKED", "the premise: the run holds the job's other trigger back");

        // Late while it was held back, and spoiled.
        await Spoil("late", "0 0 12 1 JAN/13 ?", nextFireTime: Epoch.AddMinutes(-10));

        Func<Task> complete = () => Store.TriggeredJobComplete(fired.Trigger, fired.JobDetail, SchedulerInstruction.NoInstruction).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30));

        await complete.Should().NotThrowAsync(
            "a completion that read the job's late triggers failed on the unreadable one, and was retried for ever");
        (await StateOf("late")).Should().Be("ERROR");
    }
}

/// <summary>
/// The misfire pass stores an unreadable late trigger <c>ERROR</c> and recovers the others.
/// </summary>
/// <remarks>
/// A delegate Quartz ships only: the pass reads its batch in one statement, and falls back to the keys that
/// statement names, which only the shipped delegate answers without turning the rows into triggers.
/// </remarks>
public sealed class UnreadableMisfiredTriggerSqliteTest : UnreadableStoredTriggerSqliteTestBase
{
    public UnreadableMisfiredTriggerSqliteTest() : base(shippedDelegate: true)
    {
    }

    [Test]
    public async Task TheMisfirePassStoresTheUnreadableTriggerErrorAndRecoversTheOthers()
    {
        await ScheduleCron("spoiled", "0 0 12 1 JAN ?");
        await ScheduleRepeating("healthy", Epoch.AddMinutes(-5));
        await Spoil("spoiled", "0 0 12 1 JAN/13 ?", nextFireTime: Epoch.AddMinutes(-10));

        RecoverMisfiredJobsResult pass = await Store.RecoverMisfires(Guid.NewGuid());

        pass.ProcessedMisfiredTriggerCount.Should().Be(1, "the healthy late trigger is recovered");
        A.CallTo(() => Signaler.NotifyTriggerListenersMisfired(A<ITrigger>.That.Matches(x => x.Key.Name == "healthy"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        (await StateOf("spoiled")).Should().Be("ERROR", "the earliest misfire, which led every pass, no longer does");
        Logs.Entries.Should().ContainSingle(x => x.EventId.Id == UnreadableTriggerParkedInError);
    }

    /// <summary>
    /// A late trigger whose row in its type table is missing, of a type read apart from its trigger row, is stored
    /// <c>ERROR</c> and the others are recovered (#4603). The pass left it out with event 3154 on every pass, and it
    /// stayed <c>WAITING</c>.
    /// </summary>
    [Test]
    public async Task TheMisfirePassStoresALateTriggerWithoutItsTypeRowErrorAndRecoversTheOthers()
    {
        await ScheduleCalendarInterval("orphaned", Epoch.AddMinutes(-10));
        await ScheduleRepeating("healthy", Epoch.AddMinutes(-5));
        await DeleteTypeRow("QRTZ_SIMPROP_TRIGGERS", "orphaned");

        RecoverMisfiredJobsResult pass = await Store.RecoverMisfires(Guid.NewGuid());

        pass.ProcessedMisfiredTriggerCount.Should().Be(1, "the healthy late trigger is recovered");
        A.CallTo(() => Signaler.NotifyTriggerListenersMisfired(A<ITrigger>.That.Matches(x => x.Key.Name == "healthy"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        string? state = await StateOf("orphaned");
        using (new AssertionScope())
        {
            state.Should().Be("ERROR", "the pass meets it no more, where it skipped it on every pass");
            Logs.Entries.Should().NotContain(x => x.EventId.Id == MisfiredTriggerHasNoTypeRow, "it is not taken for a trigger deleted meanwhile");
        }

        Logs.Entries.Single(x => x.EventId.Id == UnreadableTriggerParkedInError).Exception!.Message
            .Should().Contain($"'{Group}.orphaned'").And.Contain("CAL_INT").And.Contain("QRTZ_SIMPROP_TRIGGERS");
    }
}

/// <summary>
/// A driver delegate of someone's own has no misfire fallback (#4550): a late trigger whose row in its type table is
/// missing fails the whole misfire pass, and with it the recovery a scheduler that is not clustered runs as it starts
/// (#4603).
/// </summary>
/// <remarks>
/// What the migration guide says of such a delegate. Before #4603 the pass left a trigger of a type read apart from
/// its trigger row out, with event 3154, and recovered the others.
/// </remarks>
public sealed class UnreadableMisfiredTriggerOwnDelegateSqliteTest : UnreadableStoredTriggerSqliteTestBase
{
    public UnreadableMisfiredTriggerOwnDelegateSqliteTest() : base(shippedDelegate: false)
    {
    }

    [Test]
    public async Task TheMisfirePassFailsOnALateTriggerWithoutItsTypeRowAndRecoversNoOther()
    {
        await LateTriggerWithoutItsTypeRowBesideAHealthyOne();

        Func<Task> pass = () => Store.RecoverMisfires(Guid.NewGuid()).AsTask();

        // The pass wraps what failed it, which names the trigger.
        (await pass.Should().ThrowAsync<JobPersistenceException>())
            .Which.GetBaseException().Message.Should().Contain($"'{Group}.orphaned'").And.Contain("CAL_INT").And.Contain("QRTZ_SIMPROP_TRIGGERS");
        // The pass fails as a whole, the healthy late trigger beside it included.
        A.CallTo(() => Signaler.NotifyTriggerListenersMisfired(A<ITrigger>._, A<CancellationToken>._)).MustNotHaveHappened();
        (await StateOf("orphaned")).Should().Be("WAITING");
    }

    [Test]
    public async Task ASchedulerThatIsNotClusteredFailsToStart()
    {
        await LateTriggerWithoutItsTypeRowBesideAHealthyOne();

        Func<Task> start = () => Store.SchedulerStarted().AsTask();

        await start.Should().ThrowAsync<SchedulerConfigException>().WithMessage("Failure occurred during job recovery*",
            "the recovery a start runs reads every late trigger, and fails on this one");
    }

    private async Task LateTriggerWithoutItsTypeRowBesideAHealthyOne()
    {
        await ScheduleCalendarInterval("orphaned", Epoch.AddMinutes(-10));
        await ScheduleRepeating("healthy", Epoch.AddMinutes(-5));
        await DeleteTypeRow("QRTZ_SIMPROP_TRIGGERS", "orphaned");
    }
}

/// <summary>
/// The store, the database and the spoiling of a row, for the tests above.
/// </summary>
public abstract class UnreadableStoredTriggerSqliteTestBase
{
    protected const string Group = "unreadable";
    private const string SchedulerName = "UnreadableStoredTriggerSqliteTest";

    /// <summary>Log event <c>AdoJobStoreLog.UnreadableTriggerParkedInError</c>.</summary>
    protected const int UnreadableTriggerParkedInError = 3064;

    /// <summary>Log event <c>AdoJobStoreLog.MisfiredTriggerHasNoTypeRow</c>.</summary>
    protected const int MisfiredTriggerHasNoTypeRow = 3154;

    /// <summary>On the hour, UTC, far from any machine's own clock.</summary>
    protected static readonly DateTimeOffset Epoch = new(2031, 6, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly bool shippedDelegate;
    private SqliteTestDatabase database = null!;
    private ILoggerFactory loggerFactory = null!;

    protected UnreadableStoredTriggerSqliteTestBase(bool shippedDelegate)
    {
        this.shippedDelegate = shippedDelegate;
    }

    private protected LocalTransactionJobStore Store { get; private set; } = null!;

    protected ISchedulerSignaler Signaler { get; private set; } = null!;

    private protected RecordingLoggerProvider Logs { get; private set; } = null!;

    [SetUp]
    public async Task BuildStore()
    {
        database = new SqliteTestDatabase("unreadable-trigger");
        await using (SqliteConnection connection = new(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using SqliteCommand command = new(LoadSqliteTableScript(), connection);
            await command.ExecuteNonQueryAsync();
        }

        Signaler = A.Fake<ISchedulerSignaler>();
        Logs = new RecordingLoggerProvider();
        loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));

        Store = new LocalTransactionJobStore(TestJobStores.Dependencies(
            signaler: Signaler,
            timeProvider: new FakeTimeProvider(Epoch),
            schedulerOptions: TestJobStores.SchedulerOptions(instanceName: SchedulerName, instanceId: "node-a"),
            storeOptions: TestJobStores.StoreOptions("unreadable-trigger"),
            dbProvider: new DbProvider("SQLite-Microsoft", database.ConnectionString),
            driverDelegate: shippedDelegate ? new SQLiteDelegate() : new OwnSqliteDelegate(),
            loggerFactory: loggerFactory));

        // Initialized but not started, so no misfire loop or recovery moves a row a test reads.
        await Store.Initialize(TestJobStores.Identity(instanceName: SchedulerName, instanceId: "node-a"));
    }

    [TearDown]
    public async Task ShutDownStore()
    {
        await Store.Shutdown();
        loggerFactory.Dispose();
        Logs.Dispose();
        database.Dispose();
    }

    private protected static TriggerAcquisitionRequest Request() => new()
    {
        NoLaterThan = Epoch.AddMinutes(1),
        MaxCount = 5,
        TimeWindow = TimeSpan.FromMinutes(1),
    };

    protected async Task ScheduleCron(string name, string cronExpression, IJobDetail? job = null)
    {
        job = await JobFor(name, job);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(Epoch)
            .WithCronSchedule(cronExpression, x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await Store.AddTrigger(trigger);
    }

    protected async Task ScheduleOneOff(string name, DateTimeOffset at, IJobDetail? job = null)
    {
        job = await JobFor(name, job);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().WithIdentity(name, Group).ForJob(job).StartAt(at).Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await Store.AddTrigger(trigger);
    }

    protected async Task ScheduleRepeating(string name, DateTimeOffset at)
    {
        IJobDetail job = await JobFor(name, job: null);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(at)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(1)).RepeatForever())
            .Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await Store.AddTrigger(trigger);
    }

    /// <summary>
    /// Rewrites a stored cron row as a hand edit or an older version would have left it, and moves its fire
    /// time to <paramref name="nextFireTime" />.
    /// </summary>
    protected async Task Spoil(string name, string cronExpression, DateTimeOffset nextFireTime)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE QRTZ_CRON_TRIGGERS SET CRON_EXPRESSION = @expression WHERE TRIGGER_NAME = @name; "
                              + "UPDATE QRTZ_TRIGGERS SET NEXT_FIRE_TIME = @next WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@expression", cronExpression);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@next", nextFireTime.UtcTicks);
        (await command.ExecuteNonQueryAsync()).Should().Be(2, "the premise: both rows of the trigger are rewritten");
    }

    /// <summary>
    /// A trigger on a calendar interval, whose schedule is stored in <c>QRTZ_SIMPROP_TRIGGERS</c> and read apart from
    /// its trigger row.
    /// </summary>
    protected async Task ScheduleCalendarInterval(string name, DateTimeOffset at)
    {
        IJobDetail job = await JobFor(name, job: null);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(at)
            .WithCalendarIntervalSchedule(x => x.WithInterval(1, IntervalUnit.Day))
            .Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await Store.AddTrigger(trigger);
    }

    /// <summary>Takes a trigger's row out of its type table, as a damaged file can (#4603).</summary>
    protected async Task DeleteTypeRow(string typeTable, string name)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {typeTable} WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        (await command.ExecuteNonQueryAsync()).Should().Be(1, "the premise: the trigger had its type row");
    }

    /// <summary>Leaves the job's and the trigger's stored data as a write that was cut off would have.</summary>
    protected async Task SpoilJobData(string name, string json)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE QRTZ_JOB_DETAILS SET JOB_DATA = @data WHERE JOB_NAME = @name; "
                              + "UPDATE QRTZ_TRIGGERS SET JOB_DATA = @data WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@data", Encoding.UTF8.GetBytes(json));
        command.Parameters.AddWithValue("@name", name);
        (await command.ExecuteNonQueryAsync()).Should().Be(2, "the premise: the job and its trigger are both rewritten");
    }

    protected async Task<string?> StateOf(string name)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        return (string?) await command.ExecuteScalarAsync();
    }

    private async Task<IJobDetail> JobFor(string name, IJobDetail? job)
    {
        if (job is not null)
        {
            return job;
        }

        IJobDetail created = JobBuilder.Create<NoOpJob>().WithIdentity(name, Group).StoreDurably().Build();
        await Store.AddJob(created);
        return created;
    }

    private static string LoadSqliteTableScript()
    {
        string path = File.Exists("../../../../database/tables/tables_sqlite.sql")
            ? "../../../../database/tables/tables_sqlite.sql"
            : "../../../../../database/tables/tables_sqlite.sql";

        return File.ReadAllText(path);
    }

    /// <summary>A delegate of someone's own: the shipped one subclassed, so the store does not count it shipped.</summary>
    private sealed class OwnSqliteDelegate : SQLiteDelegate;

    protected sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
