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
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Logging;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// Two processes over one store that disagree on <c>UseProperties</c> (the flat key
/// <c>quartz.jobStore.useProperties</c>), each direction, for both serializers (#4582, #4597 on 4.x).
/// </summary>
/// <remarks>
/// A store written by one process and read by another is a SQLite file and two <see cref="JobStoreTX" />s
/// built over it one after the other: the second is the process that reads what the first wrote. Both are
/// initialized and never started, so no misfire loop or recovery moves a row a test reads. 3.x logs without
/// event ids, so an entry is known by its message. Non-parallelizable because the process-wide
/// <see cref="LogProvider" /> is handed a recorder.
/// </remarks>
[TestFixture(typeof(SystemTextJsonObjectSerializer))]
[TestFixture(typeof(JsonObjectSerializer))]
[NonParallelizable]
[Category("db-sqlite")]
public sealed class StoreJobDataAsStringsMismatchSqliteTest
{
    private const string SchedulerName = "StoreJobDataAsStringsMismatchSqliteTest";
    private const string Group = "mismatch";

    /// <summary>What JobStoreSupport logs when a firing cannot load its job; 3.x's counterpart of event 3026.</summary>
    private const string JobRetrievalFailed = "Error retrieving job, setting trigger state to ERROR.";

    /// <summary>What JobStoreSupport logs when it parks a trigger it cannot read; 3.x's counterpart of event 3064.</summary>
    private const string UnreadableTriggerParkedInError = "cannot be read back into a trigger and is stored ERROR";

    /// <summary>The start of the warning a converted entry gets; 3.x's counterpart of event 3065.</summary>
    private const string JobDataReadAsStrings = "A job data map read as strings";

    private readonly Type serializerType;
    private readonly List<JobStoreTX> stores = new List<JobStoreTX>();
    private string databaseFile;
    private string connectionString;
    private string dataSource;
    private RecordingLogProvider logs;
    private DateTimeOffset now;

    public StoreJobDataAsStringsMismatchSqliteTest(Type serializerType)
    {
        this.serializerType = serializerType;
    }

    [SetUp]
    public void CreateDatabase()
    {
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-job-data-mismatch-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();

        dataSource = $"job-data-mismatch-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

        logs = new RecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
        now = DateTimeOffset.UtcNow;
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        foreach (JobStoreTX store in stores)
        {
            await store.Shutdown();
        }

        stores.Clear();
        LogProvider.SetCurrentLogProvider(null);

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    [Test]
    public async Task AMapWrittenWithTheSettingOffIsReadWithItOnWithEveryEntryAsAString()
    {
        JobStoreTX writer = await CreateStore(useProperties: false);
        JobDataMap typed = new JobDataMap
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

        JobStoreTX reader = await CreateStore(useProperties: true);
        logs.Clear();
        IJobDetail job = await reader.RetrieveJob(new JobKey("typed", Group));
        IOperableTrigger trigger = await reader.RetrieveTrigger(new TriggerKey("typed", Group));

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
            Convert.ToDecimal(map["decimal"], CultureInfo.InvariantCulture).Should().Be(1.5m, label);
            map.GetBoolean("bool").Should().BeTrue(label);
        }

        LogEntry said = logs.Entries.Where(x => x.Message.StartsWith(JobDataReadAsStrings, StringComparison.Ordinal))
            .Should().ContainSingle("the disagreement is said once, not on every read: two maps were read here")
            .Which;
        said.Level.Should().Be(LogLevel.Warn);
        said.Message.Should().Contain("UseProperties").And.Contain("quartz.jobStore.useProperties");
    }

    [Test]
    public async Task AMapWrittenWithTheSettingOnIsReadWithItOffAsStrings()
    {
        JobStoreTX writer = await CreateStore(useProperties: true);
        JobDataMap asStrings = new JobDataMap();
        asStrings.PutAsString("int", 123);
        asStrings.PutAsString("long", 9_000_000_000L);
        asStrings.PutAsString("double", 12.34);

        // 3.x has no PutAsString(string, decimal); this is the invariant text such an overload stores.
        asStrings["decimal"] = 1.5m.ToString(CultureInfo.InvariantCulture);
        asStrings.PutAsString("bool", true);
        asStrings["string"] = "home";
        asStrings["null"] = null;
        await Schedule(writer, "strings", asStrings);

        JobStoreTX reader = await CreateStore(useProperties: false);
        logs.Clear();
        IJobDetail job = await reader.RetrieveJob(new JobKey("strings", Group));
        IOperableTrigger trigger = await reader.RetrieveTrigger(new TriggerKey("strings", Group));

        foreach ((string label, JobDataMap map) in new[] { ("job detail", job.JobDataMap), ("trigger", trigger.JobDataMap) })
        {
            map["int"].Should().BeOfType<string>("{0}: the job gets the strings it was stored with", label);
            map["null"].Should().Be("", "{0}: the strings writer stores a null as the empty string", label);

            map.GetInt("int").Should().Be(123, "{0}: the typed readers parse the strings", label);
            map.GetLong("long").Should().Be(9_000_000_000L, label);
            map.GetDouble("double").Should().Be(12.34, label);
            Convert.ToDecimal(map["decimal"], CultureInfo.InvariantCulture).Should().Be(1.5m, label);
            map.GetBoolean("bool").Should().BeTrue(label);
            map.GetString("string").Should().Be("home", label);
        }

        logs.Entries.Should().NotContain(x => x.Message.StartsWith(JobDataReadAsStrings, StringComparison.Ordinal),
            "nothing was converted: every stored token was a string");
    }

    [Test]
    public async Task AJobDetailMapWithANestedValueIsReadNamingTheSetting()
    {
        JobStoreTX writer = await CreateStore(useProperties: false);
        await Schedule(writer, "nested", jobData: Nested(), triggerData: new JobDataMap());

        JobStoreTX reader = await CreateStore(useProperties: true);
        logs.Clear();

        Func<Task> retrieve = async () => await reader.RetrieveJob(new JobKey("nested", Group));
        (await retrieve.Should().ThrowAsync<JobPersistenceException>()).Which.ToString().Should()
            .Contain("UseProperties")
            .And.Contain("quartz.jobStore.useProperties")
            .And.Contain("'map'");

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(reader);
        IOperableTrigger due = acquired.Should().ContainSingle("the trigger's own map is empty, so it is acquired").Subject;
        IReadOnlyCollection<TriggerFiredResult> fired = await reader.TriggersFired(new[] { due });

        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().BeNull("the job's map cannot be read, so it does not fire");
        (await StateOf("nested")).Should().Be("ERROR");
        logs.Entries.Should().ContainSingle(x => x.Message == JobRetrievalFailed)
            .Which.Exception.ToString().Should()
            .Contain("UseProperties", "the log says which setting the processes disagree on")
            .And.Contain("'map'");
    }

    [Test]
    public async Task ATriggerMapWithANestedValueIsParkedNamingTheSetting()
    {
        JobStoreTX writer = await CreateStore(useProperties: false);
        await Schedule(writer, "nested", jobData: new JobDataMap(), triggerData: Nested());

        JobStoreTX reader = await CreateStore(useProperties: true);
        logs.Clear();

        (await Acquire(reader)).Should().BeEmpty("the only trigger's map cannot be read");

        (await StateOf("nested")).Should().Be("ERROR");
        logs.Entries.Should().ContainSingle(x => x.Message.Contains(UnreadableTriggerParkedInError))
            .Which.Exception.ToString().Should()
            .Contain("UseProperties", "the log says which setting the processes disagree on")
            .And.Contain("quartz.jobStore.useProperties")
            .And.Contain("'map'");
    }

    private static JobDataMap Nested() => new JobDataMap
    {
        { "string", "home" },
        { "map", new Dictionary<string, string> { ["one"] = "1" } },
    };

    private Task Schedule(JobStoreTX store, string name, JobDataMap data) => Schedule(store, name, data, data);

    private async Task Schedule(JobStoreTX store, string name, JobDataMap jobData, JobDataMap triggerData)
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(name, Group).StoreDurably().UsingJobData(jobData).Build();
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .UsingJobData(triggerData)
            .StartAt(now.AddSeconds(1))
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreJob(job, replaceExisting: false);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    private async Task<JobStoreTX> CreateStore(bool useProperties)
    {
        IObjectSerializer serializer = (IObjectSerializer) Activator.CreateInstance(serializerType);
        serializer.Initialize();

        JobStoreTX store = new JobStoreTX
        {
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = SchedulerName,
            InstanceId = "node",
            DriverDelegateType = typeof(SQLiteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
            UseProperties = useProperties ? "true" : "false",
        };

        await store.Initialize(new SimpleTypeLoadHelper(), A.Fake<ISchedulerSignaler>());
        stores.Add(store);
        return store;
    }

    private Task<IReadOnlyCollection<IOperableTrigger>> Acquire(JobStoreTX store)
    {
        return store.AcquireNextTriggers(now.AddMinutes(1), 5, TimeSpan.FromMinutes(1));
    }

    private async Task<string> StateOf(string name)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        return (string) await command.ExecuteScalarAsync();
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
