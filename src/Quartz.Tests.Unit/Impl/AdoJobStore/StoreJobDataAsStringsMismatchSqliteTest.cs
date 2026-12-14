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

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// Two processes over one store that disagree on <c>StoreJobDataAsStrings</c> (the flat key
/// <c>quartz.jobStore.useProperties</c>), each direction, for both serializers (#4582).
/// </summary>
/// <remarks>
/// A store written by one process and read by another is a SQLite file and two stores built over it
/// one after the other: the second is the process that reads what the first wrote.
/// </remarks>
[TestFixture(typeof(SystemTextJsonObjectSerializer))]
[TestFixture(typeof(NewtonsoftJsonObjectSerializer))]
public sealed class StoreJobDataAsStringsMismatchSqliteTest
{
    private const string SchedulerName = "StoreJobDataAsStringsMismatchSqliteTest";
    private const string Group = "mismatch";

    private const int JobRetrievalFailed = 3026;
    private const int UnreadableTriggerParkedInError = 3064;
    private const int JobDataReadAsStrings = 3065;

    private static readonly DateTimeOffset Epoch = new(2031, 6, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly Type serializerType;
    private SqliteTestDatabase database = null!;
    private readonly List<(LocalTransactionJobStore Store, ILoggerFactory LoggerFactory)> stores = [];

    public StoreJobDataAsStringsMismatchSqliteTest(Type serializerType)
    {
        this.serializerType = serializerType;
    }

    [SetUp]
    public async Task CreateDatabase()
    {
        database = new SqliteTestDatabase("job-data-mismatch");
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = new(LoadSqliteTableScript(), connection);
        await command.ExecuteNonQueryAsync();
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        foreach ((LocalTransactionJobStore store, ILoggerFactory loggerFactory) in stores)
        {
            await store.Shutdown();
            loggerFactory.Dispose();
        }

        stores.Clear();
        database.Dispose();
    }

    [Test]
    public async Task AMapWrittenWithTheSettingOffIsReadWithItOnWithEveryEntryAsAString()
    {
        (LocalTransactionJobStore writer, _) = await CreateStore(storeJobDataAsStrings: false);
        JobDataMap typed = new()
        {
            { "int", 123 },
            { "long", 9_000_000_000L },
            { "double", 12.34 },
            { "decimal", 1.5m },
            { "bool", true },
            { "string", "home" },
            { "null", null },
        };
        await Schedule(writer, "typed", typed);

        (LocalTransactionJobStore reader, RecordingLoggerProvider logs) = await CreateStore(storeJobDataAsStrings: true);
        IJobDetail job = (await reader.GetJob(new JobKey("typed", Group)))!;
        IOperableTrigger trigger = (await reader.GetTrigger(new TriggerKey("typed", Group)))!;

        foreach ((string label, JobDataMap map) in new[] { ("job detail", job.JobDataMap), ("trigger", trigger.JobDataMap) })
        {
            map.Keys.Should().BeEquivalentTo(typed.Keys, "{0}: no entry is dropped because it was not written as a string", label);
            map["int"].Should().Be("123", label);
            map["long"].Should().Be("9000000000", label);
            map["double"].Should().Be("12.34", label);
            map["decimal"].Should().Be("1.5", label);
            map["bool"].Should().Be("True", label);
            map["string"].Should().Be("home", label);
            map["null"].Should().BeNull(label);

            map.GetInt("int").Should().Be(123, label);
            map.GetLong("long").Should().Be(9_000_000_000L, label);
            map.GetDouble("double").Should().Be(12.34, label);
            map.Get<decimal>("decimal").Should().Be(1.5m, label);
            map.GetBoolean("bool").Should().BeTrue(label);
        }

        LogEntry said = logs.Entries.Should().ContainSingle(x => x.EventId.Id == JobDataReadAsStrings,
                "the disagreement is said once, not on every read: two maps were read here")
            .Which;
        said.Level.Should().Be(LogLevel.Warning);
        said.Message.Should().Contain("StoreJobDataAsStrings").And.Contain("quartz.jobStore.useProperties");
    }

    [Test]
    public async Task AMapWrittenWithTheSettingOnIsReadWithItOffAsStrings()
    {
        (LocalTransactionJobStore writer, _) = await CreateStore(storeJobDataAsStrings: true);
        JobDataMap asStrings = new();
        asStrings.PutAsString("int", 123);
        asStrings.PutAsString("long", 9_000_000_000L);
        asStrings.PutAsString("double", 12.34);
        asStrings.PutAsString("decimal", 1.5m);
        asStrings.PutAsString("bool", true);
        asStrings["string"] = "home";
        asStrings["null"] = null;
        await Schedule(writer, "strings", asStrings);

        (LocalTransactionJobStore reader, RecordingLoggerProvider logs) = await CreateStore(storeJobDataAsStrings: false);
        IJobDetail job = (await reader.GetJob(new JobKey("strings", Group)))!;
        IOperableTrigger trigger = (await reader.GetTrigger(new TriggerKey("strings", Group)))!;

        foreach ((string label, JobDataMap map) in new[] { ("job detail", job.JobDataMap), ("trigger", trigger.JobDataMap) })
        {
            map["int"].Should().BeOfType<string>("{0}: the job gets the strings it was stored with", label);
            map["null"].Should().Be("", "{0}: the strings writer stores a null as the empty string", label);

            map.GetInt("int").Should().Be(123, "{0}: the typed readers parse the strings", label);
            map.GetLong("long").Should().Be(9_000_000_000L, label);
            map.GetDouble("double").Should().Be(12.34, label);
            map.Get<decimal>("decimal").Should().Be(1.5m, label);
            map.GetBoolean("bool").Should().BeTrue(label);
            map.GetString("string").Should().Be("home", label);
        }

        logs.Entries.Should().NotContain(x => x.EventId.Id == JobDataReadAsStrings,
            "nothing was converted: every stored token was a string");
    }

    [Test]
    public async Task AJobDetailMapWithANestedValueIsReadNamingTheSetting()
    {
        (LocalTransactionJobStore writer, _) = await CreateStore(storeJobDataAsStrings: false);
        await Schedule(writer, "nested", jobData: Nested(), triggerData: new JobDataMap());

        (LocalTransactionJobStore reader, RecordingLoggerProvider logs) = await CreateStore(storeJobDataAsStrings: true);

        Func<Task> retrieve = async () => await reader.GetJob(new JobKey("nested", Group));
        (await retrieve.Should().ThrowAsync<JobPersistenceException>()).Which.ToString().Should()
            .Contain("StoreJobDataAsStrings")
            .And.Contain("quartz.jobStore.useProperties")
            .And.Contain("'map'");

        List<IOperableTrigger> acquired = await reader.AcquireNextTriggers(Request());
        IOperableTrigger due = acquired.Should().ContainSingle("the trigger's own map is empty, so it is acquired").Subject;
        List<TriggerFiredResult> fired = await reader.TriggersFired([due]);

        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().BeNull("the job's map cannot be read, so it does not fire");
        (await StateOf("nested")).Should().Be("ERROR");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == JobRetrievalFailed)
            .Which.Exception.ToString().Should()
            .Contain("StoreJobDataAsStrings", "event 3026 says which setting the processes disagree on")
            .And.Contain("'map'");
    }

    [Test]
    public async Task ATriggerMapWithANestedValueIsParkedNamingTheSetting()
    {
        (LocalTransactionJobStore writer, _) = await CreateStore(storeJobDataAsStrings: false);
        await Schedule(writer, "nested", jobData: new JobDataMap(), triggerData: Nested());

        (LocalTransactionJobStore reader, RecordingLoggerProvider logs) = await CreateStore(storeJobDataAsStrings: true);

        (await reader.AcquireNextTriggers(Request())).Should().BeEmpty("the only trigger's map cannot be read");

        (await StateOf("nested")).Should().Be("ERROR");
        logs.Entries.Should().ContainSingle(x => x.EventId.Id == UnreadableTriggerParkedInError)
            .Which.Exception.ToString().Should()
            .Contain("StoreJobDataAsStrings", "event 3064 says which setting the processes disagree on")
            .And.Contain("quartz.jobStore.useProperties")
            .And.Contain("'map'");
    }

    private static JobDataMap Nested() => new()
    {
        { "string", "home" },
        { "map", new Dictionary<string, string> { ["one"] = "1" } },
    };

    private Task Schedule(LocalTransactionJobStore store, string name, JobDataMap data) => Schedule(store, name, data, data);

    private static async Task Schedule(LocalTransactionJobStore store, string name, JobDataMap jobData, JobDataMap triggerData)
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(name, Group).UsingJobData(jobData).Build();
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .UsingJobData(triggerData)
            .StartAt(Epoch.AddSeconds(1))
            .Build();
        trigger.ComputeFirstFireTimeUtc(calendar: null);
        await store.AddJob(job);
        await store.AddTrigger(trigger);
    }

    private async Task<(LocalTransactionJobStore Store, RecordingLoggerProvider Logs)> CreateStore(bool storeJobDataAsStrings)
    {
        RecordingLoggerProvider logs = new();
        ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));

        LocalTransactionJobStore store = new(TestJobStores.Dependencies(
            signaler: A.Fake<ISchedulerSignaler>(),
            timeProvider: new FakeTimeProvider(Epoch),
            schedulerOptions: TestJobStores.SchedulerOptions(instanceName: SchedulerName, instanceId: "node"),
            storeOptions: TestJobStores.StoreOptions("job-data-mismatch", configure: x => x.StoreJobDataAsStrings = storeJobDataAsStrings),
            serializer: (IObjectSerializer) Activator.CreateInstance(serializerType)!,
            dbProvider: new DbProvider("SQLite-Microsoft", database.ConnectionString),
            driverDelegate: new SQLiteDelegate(),
            loggerFactory: loggerFactory));

        // Initialized but not started, so no misfire loop or recovery moves a row a test reads.
        await store.Initialize(TestJobStores.Identity(instanceName: SchedulerName, instanceId: "node"));
        stores.Add((store, loggerFactory));
        return (store, logs);
    }

    private static TriggerAcquisitionRequest Request() => new()
    {
        NoLaterThan = Epoch.AddMinutes(1),
        MaxCount = 5,
        TimeWindow = TimeSpan.FromMinutes(1),
    };

    private async Task<string?> StateOf(string name)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        return (string?) await command.ExecuteScalarAsync();
    }

    private static string LoadSqliteTableScript()
    {
        string path = File.Exists("../../../../database/tables/tables_sqlite.sql")
            ? "../../../../database/tables/tables_sqlite.sql"
            : "../../../../../database/tables/tables_sqlite.sql";

        return File.ReadAllText(path);
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
