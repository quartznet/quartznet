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

using System.Data.Common;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// What a store checks is there before it starts, and what it does when one of them is not.
/// </summary>
/// <remarks>
/// <para>
/// The database is a real one: SQLite is a file, so a schema installed from
/// <c>database/tables/tables_sqlite.sql</c> — the script a reader is told to run — costs a temporary
/// path, and the store that validates it runs in this process. Nothing here needs a container, which
/// is why the case is a unit test rather than one more dialect in <c>SchemaProvisioningTest</c>.
/// </para>
/// <para>
/// Installing the script and then dropping one table is the shape of the real failure this guards
/// against: a database that is almost right. <c>SchemaScriptTest</c> is the other half, and compares
/// the list against every dialect's script without needing a database at all.
/// </para>
/// </remarks>
public sealed class SchemaValidationTest
{
    /// <summary>The tables the cases below drop one at a time.</summary>
    private static readonly string[] EveryValidatedTable = AdoConstants.AllTableNames;

    private SqliteTestDatabase database = null!;
    private ServiceProvider? container;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("validation");
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
            container = null;
        }

        database.Dispose();
    }

    /// <summary>
    /// The twelve tables, spelled out rather than counted.
    /// </summary>
    /// <remarks>
    /// A count would have passed all along: <c>QRTZ_SIMPROP_TRIGGERS</c> was missing from the list
    /// because its name lived on the delegate that writes it rather than on <c>AdoConstants</c>, and
    /// eleven was what everything downstream agreed the answer was (#3564). Naming them is what makes
    /// a thirteenth table, or a twelfth that goes missing again, a failing test here rather than an
    /// insert against a table nobody checked for.
    /// </remarks>
    [Test]
    public void TheStoreValidatesEveryTableOfTheSchema()
    {
        AdoConstants.AllTableNames.Should().Equal(
            [
                "JOB_DETAILS",
                "TRIGGERS",
                "SIMPLE_TRIGGERS",
                "SIMPROP_TRIGGERS",
                "CRON_TRIGGERS",
                "BLOB_TRIGGERS",
                "FIRED_TRIGGERS",
                "CALENDARS",
                "PAUSED_TRIGGER_GRPS",
                "PAUSED_JOB_GRPS",
                "LOCKS",
                "SCHEDULER_STATE"
            ],
            "these are the tables the schema has, in the order the scripts create them, and the list is "
            + "the whole of what SchemaProvisioning.Validate probes at startup");
    }

    /// <summary>
    /// The control: an untouched schema starts.
    /// </summary>
    /// <remarks>
    /// Without it, a harness that installed nothing — a script that failed to run, a path that moved —
    /// would make every case below pass for the wrong reason, since a database with no tables at all
    /// also refuses to start.
    /// </remarks>
    [Test]
    public async Task AStoreStartsAgainstTheSchemaTheFreshInstallScriptCreates()
    {
        InstallSchemaFromFreshInstallScript();

        Func<Task> act = async () => await (await GetScheduler(
            nameof(AStoreStartsAgainstTheSchemaTheFreshInstallScriptCreates))).Shutdown();

        await act.Should().NotThrowAsync(
            "the twelve tables database/tables/tables_sqlite.sql creates are the twelve the store "
            + "validates, so a schema installed straight from it needs nothing else");
    }

    /// <summary>
    /// Every table on the list is one a database can be missing and be refused for.
    /// </summary>
    /// <remarks>
    /// Running the case for all twelve is what makes the list mean something: a name added to
    /// <c>AllTableNames</c> that no statement can query — a view, a misspelling, a table only some
    /// dialects have — would pass the two tests above and fail here.
    /// </remarks>
    [TestCaseSource(nameof(EveryValidatedTable))]
    public async Task AStoreRefusesToStartWhenATableIsMissing(string table)
    {
        InstallSchemaFromFreshInstallScript();
        Execute($"DROP TABLE QRTZ_{table}");

        Func<Task> act = () => GetScheduler(nameof(AStoreRefusesToStartWhenATableIsMissing));

        SchedulerException failure = (await act.Should().ThrowAsync<SchedulerException>(
                "a database missing a table Quartz writes to has to be a startup failure, not a "
                + "scheduler that runs until something schedules the trigger type that needs it"))
            .WithMessage("*schema validation failed*")
            .Which;

        MessagesOf(failure).Should().ContainMatch($"*QRTZ_{table}*",
            "the message names the table that is missing, since the reader's next move is to run the "
            + "migration or the fresh-install script that creates it");

        failure.Message.Should().Contain("database/migrations/4.0/schema_30_to_40_upgrade_sqlite.sql",
            "far more readers of this message are upgrading from 3.x than are installing fresh, and "
            + "nothing else Quartz says at run time points at database/migrations/ at all");
    }

    /// <summary>
    /// The scripts the message sends a reader to are named for the database in front of them, and the
    /// SQL Server one carries a warning of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>database/tables/tables_sqlServer.sql</c> begins <c>USE [enter_db_name_here];</c> and answers
    /// <c>Msg 911</c> as it ships. The reader who most needs to know that is the one this message sent
    /// there, and the placeholder appeared in no page and in no message until the rc.1 rehearsal ran
    /// the script it was told to run.
    /// </para>
    /// <para>
    /// The connection goes nowhere on purpose: what is under test is which file the message names,
    /// which the store decides from the driver delegate rather than from anything it reads. Port 1 is
    /// closed, and a one-second connect timeout keeps the case as quick as the rest of them.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheMessageNamesTheScriptForTheDatabaseInFrontOfIt()
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = nameof(TheMessageNamesTheScriptForTheDatabaseInFrontOfIt);
                options.InstanceId = "one";
            });

            q.UsePersistentStore(store =>
                store.UseSqlServer("Server=127.0.0.1,1;Database=quartz;Connect Timeout=1;Encrypt=False"));
        });

        container = services.BuildServiceProvider();

        Func<Task> act = async () => await container.GetRequiredService<ISchedulerFactory>().GetScheduler();

        SchedulerException failure = (await act.Should().ThrowAsync<SchedulerException>(
                "a store that cannot read its schema has to refuse to start whatever the reason"))
            .WithMessage("*schema validation failed*")
            .Which;

        failure.Message.Should().Contain("database/tables/tables_sqlServer.sql")
            .And.Contain("database/migrations/4.0/schema_30_to_40_upgrade_sqlServer.sql")
            .And.Contain("USE [enter_db_name_here];",
                "the first statement of that script fails as it ships, and this message is what sent "
                + "the reader to it");
    }

    /// <summary>
    /// Validation asks whether each table and each column is there without reading a row of any of them.
    /// </summary>
    /// <remarks>
    /// A probe that reads rows waits behind any row another node holds locked. On a clustered SQL Server
    /// without READ_COMMITTED_SNAPSHOT, <c>SELECT 1 FROM QRTZ_JOB_DETAILS</c> did, until it timed out and
    /// refused to start a node whose schema was complete (#4609). SQLite cannot hold one row locked against
    /// a reader, so what is checked is the statements: <c>WHERE 1 = 0</c> is the plan every dialect answers
    /// without reading a row.
    /// </remarks>
    [Test]
    public async Task ValidationReadsNoRowOfAnyTable()
    {
        InstallSchemaFromFreshInstallScript();
        CountingDbProvider provider = new(new DbProvider("SQLite-Microsoft", database.ConnectionString), emulateBatches: false);
        LocalTransactionJobStore store = Store(provider, nameof(ValidationReadsNoRowOfAnyTable), SchemaProvisioning.Validate);

        try
        {
            await store.Initialize(TestJobStores.Identity(instanceName: nameof(ValidationReadsNoRowOfAnyTable), instanceId: "one"));
        }
        finally
        {
            await store.Shutdown();
        }

        List<string> statements = [.. provider.RoundTrips.SelectMany(roundTrip => roundTrip.Statements)];
        statements.Should().Contain(AdoConstants.AllTableNames.Select(table => $"SELECT 1 FROM QRTZ_{table} WHERE 1 = 0"),
            "every table is still probed, for whether its name resolves");
        statements.Where(statement => statement.StartsWith("SELECT ", StringComparison.Ordinal)).Should().OnlyContain(
            statement => statement.EndsWith(" WHERE 1 = 0", StringComparison.Ordinal),
            "a probe that reads rows waits behind a row another node holds locked, and times out on a schema that is complete");
    }

    /// <summary>
    /// Provisioning refuses a schema 4.x did not create on the database's word that a column is not
    /// there, never on a probe the database did not answer.
    /// </summary>
    /// <remarks>
    /// Before, any failure of the probe counted as the column missing, so a SQL Server timeout on a
    /// complete 4.x schema was refused as one 3.x made, and the message sent the reader to run a migration
    /// the database had already had (#4609). The probe fails every time here, as against a database that
    /// stays unresponsive, so the start fails with the message validation gives for a check the database
    /// did not answer.
    /// </remarks>
    [TestCaseSource(nameof(FailuresThatAnswerNothing))]
    public async Task AProbeTheDatabaseDidNotAnswerIsNotTakenForAMissingColumn(Exception noAnswer)
    {
        InstallSchemaFromFreshInstallScript();
        (string table, string column, _) = AdoConstants.MigratedColumnNames[0];
        string columnProbe = $"SELECT {column} FROM QRTZ_{table} WHERE 1 = 0";
        CountingDbProvider provider = new(new DbProvider("SQLite-Microsoft", database.ConnectionString), emulateBatches: false)
        {
            BeforeCommand = (sql, _, _) => sql == columnProbe ? Task.FromException(noAnswer) : Task.CompletedTask,
        };
        LocalTransactionJobStore store = Store(provider, nameof(AProbeTheDatabaseDidNotAnswerIsNotTakenForAMissingColumn), SchemaProvisioning.CreateIfMissing);

        SchedulerException failure;
        try
        {
            Func<Task> act = async () => await store.Initialize(
                TestJobStores.Identity(instanceName: nameof(AProbeTheDatabaseDidNotAnswerIsNotTakenForAMissingColumn), instanceId: "one"));

            failure = (await act.Should().ThrowAsync<SchedulerException>(
                "a store that cannot tell whether its schema is complete has to refuse to start")).Which;
        }
        finally
        {
            await store.Shutdown();
        }

        MessagesOf(failure).Should().NotContain(message => message.Contains("was not created by Quartz 4.x"),
            "the database never said the column is missing, and the schema is the one the 4.x fresh-install script makes");
        failure.Message.Should().Contain("did not complete").And.Contain("nothing is known to be missing.",
            "provisioning's check of whose schema this is says what validation's says when the database does not answer");
        ChainOf(failure).Should().Contain(noAnswer,
            "the start fails with what the database did say, which is where the reader has to look next");
        MessagesOf(failure).Should().ContainMatch($"*QRTZ_{table}.{column}*",
            "and names what it was asking about when the database did not answer");
    }

    /// <summary>
    /// A probe the database did not answer once is asked again, as any store call that failed for a
    /// passing reason is, and provisioning goes on: a node whose probe lost a lock to a peer creating the
    /// schema is not refused for it.
    /// </summary>
    /// <remarks>
    /// The database is empty, so the probe that fails is the first one provisioning sends to ask whose
    /// schema it has found. Before, the failure read as "no such table" and the round went on; now the
    /// store runs the round again, so that table's probe is sent once more before anything is created.
    /// </remarks>
    [Test]
    public async Task AProbeTheDatabaseDidNotAnswerOnceIsAskedAgainAndProvisioningGoesOn()
    {
        (string table, _, _) = AdoConstants.MigratedColumnNames[0];
        string tableProbe = $"SELECT 1 FROM QRTZ_{table} WHERE 1 = 0";
        bool creating = false;
        int askedBeforeCreating = 0;
        CountingDbProvider provider = new(new DbProvider("SQLite-Microsoft", database.ConnectionString), emulateBatches: false)
        {
            BeforeCommand = (sql, _, _) =>
            {
                creating |= sql.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase);
                if (sql != tableProbe || creating)
                {
                    return Task.CompletedTask;
                }

                askedBeforeCreating++;
                return askedBeforeCreating == 1 ? Task.FromException(new SqliteException("database is locked", 5)) : Task.CompletedTask;
            },
        };
        LocalTransactionJobStore store = Store(provider, nameof(AProbeTheDatabaseDidNotAnswerOnceIsAskedAgainAndProvisioningGoesOn), SchemaProvisioning.CreateIfMissing);

        try
        {
            Func<Task> act = async () => await store.Initialize(
                TestJobStores.Identity(instanceName: nameof(AProbeTheDatabaseDidNotAnswerOnceIsAskedAgainAndProvisioningGoesOn), instanceId: "one"));

            await act.Should().NotThrowAsync("the database answered the second time, so provisioning creates the schema and validates it");
        }
        finally
        {
            await store.Shutdown();
        }

        int askedInARound = AdoConstants.MigratedColumnNames.Count(c => c.Table == table);
        askedBeforeCreating.Should().Be(1 + askedInARound,
            "the round the database did not answer is asked again in full, rather than the probe being read as \"no such table\"");
    }

    /// <summary>
    /// A database failure leaves the schema unknown, so validation must
    /// report the failure without recommending schema changes.
    /// </summary>
    [TestCaseSource(nameof(FailuresThatAnswerNothing))]
    public async Task AValidationTimeoutDoesNotRecommendSchemaChanges(DbException cause)
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = nameof(AValidationTimeoutDoesNotRecommendSchemaChanges) + cause.GetType().Name;
                options.InstanceId = "one";
            });

            q.UsePersistentStore(store =>
            {
                store.UseDriverDelegate<FailingValidationDelegate>();
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
            });
        });

        container = services.BuildServiceProvider();

        Func<Task> act = async () =>
            await container.GetRequiredService<ISchedulerFactory>().GetScheduler();

        FailingValidationDelegate.Failure.Value = cause;
        SchedulerException failure;

        try
        {
            failure = (await act.Should().ThrowAsync<SchedulerException>(
                "because the scheduler cannot start without completing validation")).Which;
        }
        finally
        {
            FailingValidationDelegate.Failure.Value = null;
        }

        failure.Message.Should().Contain(
            "Database schema validation under table prefix 'QRTZ_' did not complete",
            "because the operator needs to know which schema check failed");

        failure.Message.Should().Contain(
            "nothing is known to be missing.",
            "because the database failure prevents a schema assessment");

        failure.Message.Should().NotContain("is needed",
            "because a database that could not be opened may still have to be created, schema and all");

        failure.Message.Should().Contain("AdoJobStoreOptions.CommandTimeout",
            "because the operator may need to allow more time for validation");

        failure.Message.Should().Contain("quartz.jobStore.commandTimeout",
            "because existing applications may use the legacy configuration key");

        failure.Message.Should().Contain("SchemaProvisioning to None",
            "because the operator can explicitly skip validation");

        failure.Message.Should().NotContain("database/tables",
            "because a failed probe does not justify running migration scripts");

        failure.Message.Should().NotContain("ProvisionSchema",
            "because the required tables may already exist");

        failure.GetBaseException().Should().BeSameAs(cause.GetBaseException(),
            "because the original database failure must remain available for diagnosis");
    }

    /// <summary>
    /// Runs <c>database/tables/tables_sqlite.sql</c>, the script the documentation tells a reader to
    /// run, against the empty file.
    /// </summary>
    /// <remarks>
    /// The whole text goes to one command: SQLite's own parser splits it, which is the only splitter
    /// that gets the <c>CREATE TRIGGER … BEGIN … END;</c> blocks right.
    /// </remarks>
    private void InstallSchemaFromFreshInstallScript()
    {
        string path = Path.Combine(RepositoryRoot.Find().FullName, "database", "tables", "tables_sqlite.sql");

        Execute(File.ReadAllText(path));
    }

    private void Execute(string sql)
    {
        using SqliteConnection connection = new(database.ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private async Task<IScheduler> GetScheduler(string schedulerName)
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = schedulerName;
                options.InstanceId = "one";
            });

            // No ProvisionSchema(): SchemaProvisioning.Validate is the default, and validating what
            // somebody else installed is the whole subject here.
            q.UsePersistentStore(store => store.UseSqlite(SqliteFactory.Instance, database.ConnectionString));
        });

        container = services.BuildServiceProvider();

        return await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
    }

    /// <summary>
    /// A store built directly rather than by the container, so that a test can put a
    /// <see cref="CountingDbProvider" /> between it and the database.
    /// </summary>
    private static LocalTransactionJobStore Store(CountingDbProvider provider, string schedulerName, SchemaProvisioning provisioning)
    {
        return new LocalTransactionJobStore(TestJobStores.Dependencies(
            schedulerOptions: TestJobStores.SchedulerOptions(instanceName: schedulerName, instanceId: "one"),
            storeOptions: TestJobStores.StoreOptions("validation", configure: options =>
            {
                options.SchemaProvisioning = provisioning;

                // A transient failure is retried at once, so the cases that fail every time stay quick.
                options.TransientRetryInterval = TimeSpan.Zero;
            }),
            dbProvider: provider,
            driverDelegate: new SQLiteDelegate()));
    }

    /// <summary>
    /// Failures of a statement that say nothing about whether what it asked for is there: SQL Server's
    /// command timeout, which #4609 reported, a driver's timeout wrapped as Npgsql wraps it, and a SQLite
    /// database too busy to answer.
    /// </summary>
    private static IEnumerable<TestCaseData> FailuresThatAnswerNothing()
    {
        yield return new TestCaseData(new SqlTimeoutException()).SetArgDisplayNames("SQL Server command timeout");
        yield return new TestCaseData(new WrappedTimeoutException()).SetArgDisplayNames("wrapped timeout");
        yield return new TestCaseData(new SqliteException("database is locked", 5)).SetArgDisplayNames("SQLite busy");
    }

    /// <summary>An exception chain, outermost first.</summary>
    private static List<Exception> ChainOf(Exception exception)
    {
        List<Exception> chain = [];

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            chain.Add(current);
        }

        return chain;
    }

    /// <summary>Every message in an exception chain, outermost first.</summary>
    private static List<string> MessagesOf(Exception exception) => [.. ChainOf(exception).Select(current => current.Message)];

    private sealed class FailingValidationDelegate : StdAdoDelegate
    {
        public static readonly AsyncLocal<DbException?> Failure = new();

        public override ValueTask<int> ValidateSchema(
            ConnectionAndTransactionHolder conn,
            CancellationToken cancellationToken = default)
        {
            throw new JobPersistenceException(
                "Unable to query against table QRTZ_JOB_DETAILS",
                Failure.Value!);
        }
    }

    private sealed class WrappedTimeoutException : DbException
    {
        public WrappedTimeoutException()
            : base("Exception while reading from stream", new TimeoutException())
        {
        }
    }

    /// <summary>
    /// What SQL Server's driver throws for a command timeout, as Quartz reads it: error -2 among the
    /// <c>Errors</c>, each with a <c>Number</c>.
    /// </summary>
    private sealed class SqlTimeoutException : DbException
    {
        public SqlError[] Errors { get; } = [new SqlError(-2)];
    }

    private sealed record SqlError(int Number);
}
