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

using System.Data.Common;
using System.Globalization;

using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// The optimizer hints MySQL's reads of one trigger's history carry name tables and indexes the server resolves, with
/// the plain prefix and with one qualified by the database. An execution page carries none.
/// </summary>
/// <remarks>
/// A hint that names a table or an index the server cannot resolve is dropped with a warning, and the read still returns
/// the right rows, only slower. So each hinted statement is run again on a connection of its own, and the server must
/// report no warning for it. A count and the run statistics must read the trigger index.
/// </remarks>
[TestFixture]
[NonParallelizable]
[Category("db-mysql")]
public sealed class MySqlHistoryIndexHintTest
{
    private const string ExecutionHistory = "QRTZ_" + AdoConstants.TableExecutionHistory;
    private const string MisfireHistory = "QRTZ_" + AdoConstants.TableMisfireHistory;

    private readonly List<DbCommand> issued = [];
    private string schedulerName;
    private FakeTimeProvider clock;
    private IDbProvider dbProvider;

    private DateTimeOffset Now => clock.GetUtcNow();

    [SetUp]
    public void NameThisCase()
    {
        schedulerName = "Hint_" + Guid.NewGuid().ToString("N")[..12];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        clock = new FakeTimeProvider(new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero));
        issued.Clear();
    }

    [Test]
    public async Task EveryHintOfATriggersHistoryNamesATableAndAnIndexTheServerResolves()
    {
        string connectionString = Environment.GetEnvironmentVariable("MYSQL_CONNECTION_STRING");
        connectionString.Should().NotBeNullOrWhiteSpace("the container this assembly starts sets it; run the fixture through the MySQL leg");
        dbProvider = new CapturingProvider(new DbProvider(DataSourceOptions.Providers.MySqlConnector, connectionString), issued);

        string database;
        await using (DbConnection connection = dbProvider.CreateConnection())
        {
            await connection.OpenAsync();
            database = connection.Database;
        }

        TriggerKey trigger = new("hinted", "outcome");
        using (AdoExecutionHistoryStore writer = CreateStore("QRTZ_"))
        {
            for (int i = 0; i < 3; i++)
            {
                await writer.AddExecution(Run(trigger.Group, trigger.Name, "own-" + i, Now.AddMinutes(-i)));
                await writer.AddMisfire(Misfire(trigger.Group, trigger.Name, Now.AddMinutes(-i)));
            }

            await writer.AddExecution(Run(SchedulerConstants.BackfillGroupPrefix + trigger.Group, trigger.Name + "@slot", "slot-0", Now.AddMinutes(-10)));
            await writer.AddMisfire(Misfire(SchedulerConstants.BackfillGroupPrefix + trigger.Group, trigger.Name + "@slot", Now.AddMinutes(-10)));
            await writer.AddExecution(Run(trigger.Group, "other", "other-0", Now));
        }

        foreach (string tablePrefix in (string[]) ["QRTZ_", database + ".QRTZ_"])
        {
            using AdoExecutionHistoryStore store = CreateStore(tablePrefix);
            foreach (bool includeBackfills in (bool[]) [false, true])
            {
                int rows = includeBackfills ? 4 : 3;
                string what = $"with the prefix {tablePrefix}, {(includeBackfills ? "with" : "without")} its backfills";
                ExecutionHistoryQuery executions = new() { SchedulerName = schedulerName, Trigger = trigger, IncludeBackfills = includeBackfills, Take = 25 };
                MisfireHistoryQuery misfires = new() { SchedulerName = schedulerName, Trigger = trigger, IncludeBackfills = includeBackfills, Take = 25 };

                (await Issue(() => store.QueryExecutions(executions))).Items.Should().HaveCount(rows);
                issued.Should().NotContain(command => command.CommandText.Contains("/*+ ", StringComparison.Ordinal),
                    "the execution page {0} carries no hint, which without the optional trigger index would leave it no ordered read", what);

                (await Issue(() => store.QueryExecutions(executions with { Take = 0, IncludeTotalCount = true }))).TotalCount.Should().Be(rows);
                await AssertResolved($"the execution count {what}", "INDEX", ExecutionHistory, readsIndex: "IDX_QRTZ_EH_TRIG_TIME");

                (await Issue(() => store.QueryMisfires(misfires))).Items.Should().HaveCount(rows);
                await AssertResolved($"the misfire page {what}", "NO_ORDER_INDEX", MisfireHistory, readsIndex: null);

                (await Issue(() => store.QueryMisfires(misfires with { Take = 0, IncludeTotalCount = true }))).TotalCount.Should().Be(rows);
                await AssertResolved($"the misfire count {what}", "INDEX", MisfireHistory, readsIndex: "IDX_QRTZ_MH_TRIG_TIME");

                ExecutionStatistics statistics = await Issue(() => store.QueryExecutionStatistics(new ExecutionStatisticsQuery
                {
                    SchedulerName = schedulerName, Trigger = trigger, IncludeBackfills = includeBackfills, BucketSize = TimeSpan.FromDays(1)
                }));
                statistics.Buckets.Sum(bucket => bucket.SucceededCount).Should().Be(rows);
                await AssertResolved($"the run statistics {what}", "INDEX", ExecutionHistory, readsIndex: "IDX_QRTZ_EH_TRIG_TIME");
            }
        }
    }

    /// <summary>Runs <paramref name="read" />, keeping only the statements it issues.</summary>
    private async Task<T> Issue<T>(Func<ValueTask<T>> read)
    {
        issued.Clear();
        return await read();
    }

    /// <summary>
    /// The read's statement carries <paramref name="hint" /> for <paramref name="table" />, the server reports no warning
    /// when it runs it, and every access of <paramref name="table" /> reads <paramref name="readsIndex" /> when one is named.
    /// </summary>
    private async Task AssertResolved(string read, string hint, string table, string readsIndex)
    {
        DbCommand statement = issued.Should().ContainSingle(command => command.CommandText.Contains("/*+ ", StringComparison.Ordinal), read).Subject;
        statement.CommandText.Should().Contain($"/*+ {hint}({table} ", "{0} hints its table, named as MySQL takes it", read);

        await using DbConnection connection = dbProvider.CreateConnection();
        await connection.OpenAsync();

        await using (DbCommand again = Copy(connection, statement, string.Empty))
        {
            await using DbDataReader reader = await again.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                // Every row is read, so a warning raised while reading them is counted too.
            }
        }

        List<string> warnings = await Rows(connection, "SHOW WARNINGS");
        warnings.Should().BeEmpty("the server resolves every table and index the hints of {0} name", read);

        if (readsIndex is null)
        {
            return;
        }

        await using DbCommand explain = Copy(connection, statement, "EXPLAIN FORMAT=TREE ");
        List<string> accesses = (await Rows(explain))
            .SelectMany(plan => plan.Split('\n'))
            .Where(line => line.Contains($" on {table} ", StringComparison.Ordinal))
            .ToList();

        accesses.Should().NotBeEmpty("{0} reads {1}", read, table)
            .And.OnlyContain(line => line.Contains($" using {readsIndex} ", StringComparison.Ordinal), "{0} reads {1} in every block", read, readsIndex);
    }

    private static DbCommand Copy(DbConnection connection, DbCommand statement, string prefix)
    {
        DbCommand copy = connection.CreateCommand();
        copy.CommandText = prefix + statement.CommandText;
        foreach (DbParameter parameter in statement.Parameters)
        {
            DbParameter value = copy.CreateParameter();
            value.ParameterName = parameter.ParameterName;
            value.Value = parameter.Value;
            value.DbType = parameter.DbType;
            copy.Parameters.Add(value);
        }

        return copy;
    }

    private static async Task<List<string>> Rows(DbConnection connection, string sql)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return await Rows(command);
    }

    private static async Task<List<string>> Rows(DbCommand command)
    {
        List<string> rows = [];
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount)
                .Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    private ExecutionHistoryEntry Run(string triggerGroup, string triggerName, string entryId, DateTimeOffset firedAt) => new(
        SchedulerName: schedulerName,
        SchedulerInstanceId: "node-a",
        JobGroup: "outcome",
        JobName: "nightly",
        TriggerGroup: triggerGroup,
        TriggerName: triggerName,
        FiredAtUtc: firedAt,
        Duration: TimeSpan.FromMilliseconds(1234),
        Succeeded: true,
        ExceptionMessage: null)
    {
        EntryId = entryId,
        Result = JobRunResult.Succeeded
    };

    private MisfireHistoryEntry Misfire(string triggerGroup, string triggerName, DateTimeOffset misfiredAt) => new(
        SchedulerName: schedulerName,
        SchedulerInstanceId: "node-a",
        TriggerGroup: triggerGroup,
        TriggerName: triggerName,
        JobKey: new JobKey("nightly", "outcome"),
        MisfiredAtUtc: misfiredAt,
        ScheduledFireTimeUtc: misfiredAt);

    private AdoExecutionHistoryStore CreateStore(string tablePrefix)
    {
        StdAdoDelegate driverDelegate = new MySQLDelegate();
        driverDelegate.Initialize(new DriverDelegateContext
        {
            TablePrefix = tablePrefix,
            SchedulerName = schedulerName,
            InstanceId = "node-a",
            DbProvider = dbProvider,
            TypeLoader = new SimpleTypeLoader(),
        });

        return new AdoExecutionHistoryStore(
            dbProvider,
            driverDelegate,
            Options.Create(new ExecutionHistoryOptions()),
            Options.Create(new QuartzSchedulerOptions { InstanceName = schedulerName }),
            new FrozenClock(clock),
            loggerFactory: null);
    }

    /// <summary>A provider that keeps every command the store creates, so a test can run its statement again.</summary>
    private sealed class CapturingProvider(IDbProvider inner, List<DbCommand> issued) : IDbProvider
    {
        public DbCommand CreateCommand()
        {
            DbCommand command = inner.CreateCommand();
            issued.Add(command);
            return command;
        }

        public DbConnection CreateConnection() => inner.CreateConnection();

        public string ConnectionString => inner.ConnectionString;

        public DbMetadata Metadata => inner.Metadata;

        public void Shutdown() => inner.Shutdown();
    }

    /// <summary>The case's frozen clock, with no timer that ever fires.</summary>
    private sealed class FrozenClock(FakeTimeProvider inner) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period) => new NeverFiringTimer();

        private sealed class NeverFiringTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => default;
        }
    }
}
