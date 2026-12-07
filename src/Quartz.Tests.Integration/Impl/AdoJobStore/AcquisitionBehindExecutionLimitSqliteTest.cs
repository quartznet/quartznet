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
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

using CountingSqliteDelegate = Quartz.Tests.Integration.Impl.AdoJobStore.AcquisitionBehindExecutingJobSqliteTest.CountingSqliteDelegate;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A node reading one trigger at a time reaches the due rows behind an execution group at its limit
/// (#3928).
/// </summary>
/// <remarks>
/// <para>
/// The acquisition statement limits its rows to the count asked for, and the delegate then refused any
/// row whose execution group had no slot left. A refused row was dropped after the limit, so the store
/// saw a read that came back short and took it for the end of what is due; with one row a round, the
/// earliest due trigger of a full group hid everything behind it, and the read-past of #3926 never
/// applied because the store had not counted the row as skipped. The delegate now returns the row
/// flagged, the store skips it, and reads past it.
/// </para>
/// <para>
/// One <see cref="JobStoreTX" /> on a SQLite file, driven by hand, with the shipped SQLite delegate
/// recording how long each acquisition read was asked to be. The limits are what the scheduler thread
/// hands the store: the slots each group has left, none for the tenant. The two fixtures take the two
/// reads that apply limits: the preferred-node read a fresh 3.x schema gives, and the execution-limits
/// read a schema without the preferred-node columns gives.
/// </para>
/// </remarks>
[TestFixture(AcquisitionRead.PreferredNode)]
[TestFixture(AcquisitionRead.ExecutionLimitsOnly)]
[NonParallelizable]
[Category("db-sqlite")]
public sealed class AcquisitionBehindExecutionLimitSqliteTest
{
    public enum AcquisitionRead
    {
        PreferredNode,
        ExecutionLimitsOnly,
    }

    private const string Group = "at-limit";
    private const string Tenant = "tenant-acme";
    private static readonly JobKey TenantJobKey = new JobKey("tenant-job", Group);
    private static readonly JobKey OrdinaryJobKey = new JobKey("ordinary", Group);

    private readonly AcquisitionRead read;
    private string databaseFile;
    private string connectionString;
    private JobStoreTX store;
    private DateTimeOffset due;

    public AcquisitionBehindExecutionLimitSqliteTest(AcquisitionRead read)
    {
        this.read = read;
    }

    [SetUp]
    public async Task CreateNode()
    {
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-acquisition-behind-limit-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();
        if (read == AcquisitionRead.ExecutionLimitsOnly)
        {
            await ExecuteNonQuery("ALTER TABLE QRTZ_TRIGGERS DROP COLUMN PREFERRED_NODE_AUTO");
            await ExecuteNonQuery("ALTER TABLE QRTZ_TRIGGERS DROP COLUMN PREFERRED_NODE");
        }

        CountingSqliteDelegate.Reset();

        string dataSource = $"acquisition-behind-limit-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

        SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
        serializer.Initialize();

        store = new JobStoreTX
        {
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = "acquisition-behind-execution-limit",
            InstanceId = "node",
            DriverDelegateType = typeof(CountingSqliteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
        };

        // Initialized and never started: nothing here is left to a scheduler thread or a misfire pass.
        await store.Initialize(new SimpleTypeLoadHelper(), A.Fake<ISchedulerSignaler>());

        // Ahead of now by a known margin, so the misfire cutoff stays out of the acquisition read and
        // the fire-time order is the one each test schedules: the tenant's triggers first.
        due = DateTimeOffset.UtcNow.AddSeconds(30);
    }

    [TearDown]
    public async Task DisposeNode()
    {
        await store.Shutdown();

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    /// <summary>
    /// The issue's scenario: the earliest due rows belong to a group that is full, and an ordinary
    /// trigger is due behind them.
    /// </summary>
    [Test]
    public async Task ADueTriggerBehindAGroupAtItsLimitIsAcquiredByANodeReadingOneAtATime()
    {
        await AddJobs();
        await Schedule("tenant-1", TenantJobKey, due, Tenant);
        await Schedule("tenant-2", TenantJobKey, due.AddMilliseconds(1), Tenant);
        await Schedule("ordinary-1", OrdinaryJobKey, due.AddMilliseconds(2));
        CountingSqliteDelegate.Reset();

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(maxCount: 1, tenantSlots: 0);

        acquired.Should().ContainSingle().Which.Key.Name.Should().Be("ordinary-1",
            "the first trigger due whose group has a slot; the tenant's triggers sit first in the order with none");
        CountingSqliteDelegate.AcquisitionReadCounts.Should().Equal(new[] { 1, 3 },
            "the first read is the count asked for and came back with one refused row, so the next reaches past it; "
            + "it came back short of its limit, so the round ends there");
        (await StateOf("tenant-1")).Should().Be("WAITING", "refused for its group's limit, and left for when a slot frees");
        (await StateOf("ordinary-1")).Should().Be("ACQUIRED");
    }

    /// <summary>
    /// The control: an acquisition that refuses nothing costs what it always did, one read of the count
    /// asked for, limits given or not.
    /// </summary>
    [Test]
    public async Task AnAcquisitionThatRefusesNothingReadsOnce()
    {
        await AddJobs();
        await Schedule("tenant-1", TenantJobKey, due, Tenant);
        await Schedule("ordinary-1", OrdinaryJobKey, due.AddMilliseconds(1));
        CountingSqliteDelegate.Reset();

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(maxCount: 1, tenantSlots: 1);

        acquired.Should().ContainSingle().Which.Key.Name.Should().Be("tenant-1", "the tenant has its slot");
        CountingSqliteDelegate.AcquisitionReadCounts.Should().Equal(new[] { 1 }, "nothing was refused, so there was nothing to read past");
    }

    /// <summary>
    /// A full group with nothing due behind it is answered after one wider read, not three identical ones.
    /// </summary>
    [Test]
    public async Task AGroupAtItsLimitWithNothingDueBehindItStopsAfterOneWiderRead()
    {
        await AddJobs();
        await Schedule("tenant-1", TenantJobKey, due, Tenant);
        await Schedule("tenant-2", TenantJobKey, due.AddMilliseconds(1), Tenant);
        CountingSqliteDelegate.Reset();

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(maxCount: 1, tenantSlots: 0);

        acquired.Should().BeEmpty("the only rows due belong to the full group");
        CountingSqliteDelegate.AcquisitionReadCounts.Should().Equal(new[] { 1, 3 },
            "the wider read came back with the refused rows and nothing behind them, which is the answer");
    }

    /// <summary>
    /// A batch takes as many as it may from behind the refused rows, and no more.
    /// </summary>
    [Test]
    public async Task ABatchReadingPastRefusedRowsStillTakesNoMoreThanItsCount()
    {
        await AddJobs();
        await Schedule("tenant-1", TenantJobKey, due, Tenant);
        await Schedule("tenant-2", TenantJobKey, due.AddMilliseconds(1), Tenant);
        await Schedule("ordinary-1", OrdinaryJobKey, due.AddMilliseconds(2));
        await Schedule("ordinary-2", OrdinaryJobKey, due.AddMilliseconds(3));
        await Schedule("ordinary-3", OrdinaryJobKey, due.AddMilliseconds(4));
        CountingSqliteDelegate.Reset();

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire(maxCount: 2, tenantSlots: 0);

        acquired.Select(x => x.Key.Name).Should().Equal(new[] { "ordinary-1", "ordinary-2" },
            "two were asked for, and the two refused rows ahead of them do not count against that");
        CountingSqliteDelegate.AcquisitionReadCounts.Should().Equal(new[] { 2, 6 },
            "two refused rows filled the first read; the next reaches twice as far past the count");
        (await StateOf("ordinary-3")).Should().Be("WAITING", "the cap: two triggers were asked for");
    }

    private Task<IReadOnlyCollection<IOperableTrigger>> Acquire(int maxCount, int tenantSlots)
    {
        // What the scheduler thread hands the store: the slots each group has left.
        Dictionary<string, int?> limits = new Dictionary<string, int?> { [Tenant] = tenantSlots };

        // Wide enough that triggers due milliseconds apart make one batch.
        return store.AcquireNextTriggers(DateTimeOffset.UtcNow.AddMinutes(5), maxCount, TimeSpan.FromSeconds(5), limits);
    }

    private async Task AddJobs()
    {
        await store.StoreJob(JobBuilder.Create<TenantJob>().WithIdentity(TenantJobKey).StoreDurably().Build(), replaceExisting: true);
        await store.StoreJob(JobBuilder.Create<OrdinaryJob>().WithIdentity(OrdinaryJobKey).StoreDurably().Build(), replaceExisting: true);
    }

    private async Task Schedule(string name, JobKey job, DateTimeOffset at, string executionGroup = null)
    {
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(at)
            .WithExecutionGroup(executionGroup)
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    private async Task<string> StateOf(string triggerName)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", triggerName);
        return (string) await command.ExecuteScalarAsync();
    }

    private async Task ExecuteNonQuery(string sql)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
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

    public sealed class TenantJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    public sealed class OrdinaryJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
