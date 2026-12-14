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

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Impl;

namespace Quartz.Tests.Unit.Configuration;

/// <summary>
/// Discovering the schedulers in a database, and the windows opened onto them.
/// </summary>
/// <remarks>
/// A file-backed SQLite database rather than a container, because everything here is about SQL a
/// dialect-neutral statement issues and about what the listing says afterwards. The dashboard's own
/// end-to-end case is <c>StoreAttachedTargetTest</c>.
/// </remarks>
public sealed class AttachedStoreTest
{
    /// <summary>The key the application's data source is registered under, as a node's recipe names it.</summary>
    private const string DataSourceKey = "scheduler";

    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("attached-store");
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database.Dispose();
    }

    [Test]
    public async Task DiscoveryFindsEverySchedulerNameTheDatabaseHolds()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);
        await using ServiceProvider beta = await Node("beta", schedule: false);

        await using ServiceProvider application = Application();
        await using AttachedStore store = new("prod", Recipe, application);

        List<string> names = await store.Discover();

        names.Should().Equal(["alpha", "beta"],
            "a scheduler leaves a trace in three tables and no one of them is enough - 'beta' scheduled "
            + "nothing at all and is still a scheduler this database holds");
    }

    [Test]
    public async Task ADiscoveredSchedulerBecomesAWindowInTheListing()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application();
        await using AttachedStore store = new("prod", Recipe, application);

        List<string> added = await store.Synchronize();
        added.Should().Equal(["alpha"]);

        List<SchedulerRegistration> listing = await application.GetRequiredService<ISchedulerRegistry>().QuerySchedulers();

        SchedulerRegistration window = listing.Should().ContainSingle(x => x.Name == "alpha").Subject;
        window.Origin.Should().Be(SchedulerOrigin.Window,
            "it was discovered in a database rather than registered, and nothing here runs it");
        window.Target.Should().Be("prod", "the target says which database the name was found in");
        window.SchedulerInstanceId.Should().BeNull(
            "a window is not a node, and the id its store carries is one this process invented - reporting "
            + "it would put a node in the listing that does not exist");

        (await store.Synchronize()).Should().BeEmpty(
            "a second round costs one query and opens nothing: a name that already has a window is left alone");
    }

    [Test]
    public async Task AnObserverIsNeverOneOfTheNodesItReads()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application();
        await using AttachedStore store = new("prod", Recipe, application);
        await store.Synchronize();

        IScheduler window = application.GetRequiredService<Extensibility.ISchedulerRepository>().Lookup("alpha")!;

        (await window.QueryClusterNodes()).Should().BeEmpty(
            "nothing has checked in under this scheduler's name, and an observer must not answer with "
            + "itself - it writes no check-in row and can run nothing");

        window.Status.Should().Be(SchedulerStatus.Created,
            "a window is built and never started, which is what makes deriving its reported status from "
            + "the cluster's check-ins necessary rather than a refinement");
    }

    /// <summary>
    /// Starting a window is refused by its store, before recovery has touched a single row.
    /// </summary>
    /// <remarks>
    /// The reviewer's evidence for the defect, kept as its regression test. A start used to run the
    /// cluster's start-up as though this process were one of its nodes: recovery put the node's
    /// <c>ACQUIRED</c> trigger back to <c>WAITING</c> and deleted its fired-trigger row, so a firing a live
    /// node was in the middle of could be run a second time. Anything that reaches the scheduler object —
    /// the HTTP API, <see cref="Extensibility.ISchedulerRepository" />, an application's own code — could
    /// do it, which is why the refusal is the store's rather than a page's.
    /// </remarks>
    [Test]
    public async Task StartingAWindowIsRefusedAndLeavesTheNodesFiringAlone()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        IJobStore nodeStore = alpha.GetRequiredService<IJobStore>();
        await nodeStore.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddYears(2),
            MaxCount = 1,
            TimeWindow = TimeSpan.FromDays(1)
        });

        (await FiredRowCount()).Should().Be(1, "the node has acquired its trigger and is about to fire it");
        (await TriggerState()).Should().Be("ACQUIRED");

        await using ServiceProvider application = Application();
        await using AttachedStore store = new("prod", Recipe, application);
        await store.Synchronize();

        IScheduler window = application.GetRequiredService<Extensibility.ISchedulerRepository>().Lookup("alpha")!;

        Func<Task> start = async () => await window.Start();

        await start.Should().ThrowAsync<SchedulerException>()
            .WithMessage("*'alpha'*window*",
                "the refusal names the scheduler and says what it is, so whoever pressed start learns why "
                + "nothing happened");

        await start.Should().ThrowAsync<SchedulerException>(
            "a refused start leaves the scheduler as it was built, so asking again is refused again rather "
            + "than sliding down the resume path that skips the store's start-up hook");

        using AssertionScope scope = new();
        window.Status.Should().Be(SchedulerStatus.Created, "a window is never started");
        (await TriggerState()).Should().Be("ACQUIRED",
            "recovery would have put the node's trigger back to WAITING for this process to acquire");
        (await FiredRowCount()).Should().Be(1,
            "recovery would have deleted the node's fired-trigger row, which is what lets a firing run twice");
    }

    [Test]
    public async Task AWindowIsNotAHealthCheckTarget()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz("core", q => q.UseInMemoryStore());
        services.AddHealthChecks().AddQuartz("alpha");

        await using ServiceProvider application = services.BuildServiceProvider();
        await using AttachedStore store = new("prod", Recipe, application);
        await store.Synchronize();

        HealthReport report = await application.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Name == "quartz-scheduler-alpha");

        HealthReportEntry entry = report.Entries["quartz-scheduler-alpha"];
        entry.Status.Should().Be(HealthStatus.Unhealthy);
        entry.Description.Should().Contain("window").And.Contain("prod",
            "a window is in the repository like every other scheduler, so the check would otherwise report "
            + "'created but never started' for a cluster that is running perfectly well elsewhere");
    }

    /// <summary>
    /// A name this process already uses is refused for good, naming both, and the rest of the database
    /// is still shown.
    /// </summary>
    [Test]
    public async Task ANameThisProcessAlreadyUsesIsRefusedForGood()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);
        await using ServiceProvider beta = await Node("beta", schedule: false);

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz("alpha", q => q.UseInMemoryStore());

        await using ServiceProvider application = services.BuildServiceProvider();
        await using AttachedStore store = new("prod", Recipe, application);

        (await store.Synchronize()).Should().Equal(["beta"]);

        store.Refusals.Should().ContainKey("alpha")
            .WhoseValue.Should().Contain("prod/alpha").And.Contain("registered with the container");

        (await store.Synchronize()).Should().BeEmpty(
            "a taken name stays taken, so it is decided once rather than tried and logged every round");
    }

    /// <summary>
    /// A window that fails to build for any reason but a taken name is tried again next round, and does
    /// not cost the round the names after it.
    /// </summary>
    /// <remarks>
    /// <see cref="ISchedulerRuntime.Add" /> reports a taken name and a recipe that would not build as the
    /// same <see cref="SchedulerConfigException" />, so a validation failure used to be recorded as a
    /// permanent "two schedulers under one name" refusal — and anything that was not a
    /// <see cref="SchedulerConfigException" /> escaped the round and skipped every name after it. Both
    /// failures are raised here by the runtime the store builds through, which lets the case say exactly
    /// which name fails and when.
    /// </remarks>
    [TestCase(typeof(SchedulerConfigException))]
    [TestCase(typeof(InvalidOperationException))]
    public async Task AWindowThatFailsToOpenIsTriedAgainAndTheRoundGoesOn(Type failure)
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);
        await using ServiceProvider beta = await Node("beta", schedule: false);

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz("core", q => q.UseInMemoryStore());
        services.AddSingleton<ISchedulerRuntime>(provider =>
        {
            ISchedulerRuntime runtime = A.Fake<ISchedulerRuntime>(options => options.Wrapping(
                provider.GetRequiredService<SchedulerRuntime>()));

            A.CallTo(() => runtime.Add("alpha", A<Action<IQuartzBuilder>>._, A<SchedulerAddOptions>._, A<CancellationToken>._))
                .Throws(() => (Exception) Activator.CreateInstance(failure, "alpha's options did not validate this time")!)
                .Once();

            return runtime;
        });

        await using ServiceProvider application = services.BuildServiceProvider();
        await using AttachedStore store = new("prod", Recipe, application);

        (await store.Synchronize()).Should().Equal(["beta"],
            "one name that could not be opened this round does not cost the operator the rest of the database");

        store.Refusals.Should().BeEmpty(
            "nothing about the failure says the name is taken, and recording it as a collision would hide "
            + "the scheduler for the life of the process");

        (await store.Synchronize()).Should().Equal(["alpha"],
            "a window that failed to build is tried again, and opens once whatever stopped it has passed");
    }

    [Test]
    public void ADelegateThatCannotDiscoverSchedulerNamesSaysSo()
    {
        IDriverDelegate driverDelegate = A.Fake<IDriverDelegate>();
        A.CallTo(() => driverDelegate.SelectSchedulerNames(A<ConnectionAndTransactionHolder>._, A<CancellationToken>._))
            .CallsBaseMethod();

        Func<Task> discover = async () => await driverDelegate.SelectSchedulerNames(null!);

        discover.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*StdAdoDelegate*",
                "every other member of the interface is scoped to one scheduler's rows, so there is no "
                + "cross-scheduler statement for a default body to borrow - and answering with nothing would "
                + "show an empty dashboard for a database full of schedulers");
    }

    [Test]
    public async Task ASecondStoreUnderOneNameIsRefused()
    {
        await using ServiceProvider application = Application();
        await using AttachedStores stores = new(
            application.GetRequiredService<SchedulerWindowRegistry>(),
            application.GetRequiredService<SchedulerTargets>());

        stores.Add(new AttachedStore("prod", Recipe, application));

        Action second = () => stores.Add(new AttachedStore("PROD", Recipe, application));

        second.Should().Throw<SchedulerConfigException>()
            .WithMessage("*prod*",
                "the target's name is half of every window's identity, so two databases under one name "
                + "would give two schedulers one spelling");
    }

    /// <summary>
    /// The nodes' own recipe attaches as written when its connections come from the application's
    /// container: discovery finds the scheduler, a window opens onto it, and the window reads the store.
    /// </summary>
    /// <remarks>
    /// The probe and each window are containers Quartz builds beside the application's, and neither holds
    /// the application's registrations. All three shapes used to fail the probe on discovery's first round,
    /// so no window ever opened (#4518).
    /// </remarks>
    [TestCase(RegisteredDataSource.Keyed)]
    [TestCase(RegisteredDataSource.Factory)]
    [TestCase(RegisteredDataSource.Unkeyed)]
    public async Task ADataSourceTheApplicationRegisteredOpensAWindowThatReadsTheStore(RegisteredDataSource shape)
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application(services => RegisterDataSource(services, shape));
        await using AttachedStore store = new("prod", RecipeOver(shape), application);

        (await store.Synchronize()).Should().Equal(["alpha"],
            "the probe finds the scheduler through the data source the application registered");

        IScheduler window = application.GetRequiredService<ISchedulerRepository>().Lookup("alpha")!;

        (await window.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().Equal([new JobKey("nightly", "batch")],
            "the window reads the node's rows through the same data source");

        ApplicationDataSource(application, shape).ConnectionsCreated.Should().BePositive(
            "the connections are the application's data source's, not those of a copy the recipe made");
    }

    /// <summary>
    /// A connection string named in the application's configuration reaches the probe and the windows too,
    /// for the same reason: neither container holds the application's <see cref="IConfiguration" />.
    /// </summary>
    [Test]
    public async Task AConnectionStringNamedInTheApplicationsConfigurationOpensAWindow()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application(services => services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder()
                .AddInMemoryCollection([new KeyValuePair<string, string>("ConnectionStrings:scheduler", database.ConnectionString)])
                .Build()));

        await using AttachedStore store = new(
            "prod",
            static store => store.UseSqlite(db => db.ConnectionStringName = "scheduler"),
            application);

        (await store.Synchronize()).Should().Equal(["alpha"]);

        IScheduler window = application.GetRequiredService<ISchedulerRepository>().Lookup("alpha")!;
        (await window.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().Equal([new JobKey("nightly", "batch")]);
    }

    /// <summary>
    /// A data source factory that reads the application's own settings reads them in the probe and in each
    /// window too, not a defaulted copy.
    /// </summary>
    /// <remarks>
    /// The options framework answers for any options type in any container, configured or not, so asking
    /// the probe's or a window's container first handed such a factory a fresh default instance, and the
    /// recipe that works on the nodes read no connection string at all.
    /// </remarks>
    [Test]
    public async Task ADataSourceFactoryReadingTheApplicationsOptionsOpensAWindow()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application(services =>
            services.Configure<SchedulerDatabaseSettings>(options => options.ConnectionString = database.ConnectionString));

        await using AttachedStore store = new("prod", static store => store.UseSqlite(db =>
            db.DataSourceFactory = provider => new RecordingDataSource(
                provider.GetRequiredService<IOptions<SchedulerDatabaseSettings>>().Value.ConnectionString)), application);

        (await store.Synchronize()).Should().Equal(["alpha"],
            "the factory reads the connection string the application configured, as it does on the nodes");

        IScheduler window = application.GetRequiredService<ISchedulerRepository>().Lookup("alpha")!;
        (await window.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().Equal([new JobKey("nightly", "batch")]);
    }

    /// <summary>
    /// An options type the recipe configures itself is the recipe's, in the probe as in a window, ahead of
    /// the application's.
    /// </summary>
    [Test]
    public async Task AnOptionsTypeTheRecipeConfiguresIsTheRecipesInTheProbeAndTheWindow()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        // The application's settings name a database with no Quartz tables in it, so reading them would
        // fail discovery outright.
        using SqliteTestDatabase elsewhere = new("attached-store-elsewhere");
        await using ServiceProvider application = Application(services =>
            services.Configure<SchedulerDatabaseSettings>(options => options.ConnectionString = elsewhere.ConnectionString));

        string connectionString = database.ConnectionString;
        await using AttachedStore store = new("prod", store =>
        {
            store.Services.Configure<SchedulerDatabaseSettings>(options => options.ConnectionString = connectionString);
            store.UseSqlite(db => db.DataSourceFactory = provider => new RecordingDataSource(
                provider.GetRequiredService<IOptions<SchedulerDatabaseSettings>>().Value.ConnectionString));
        }, application);

        (await store.Synchronize()).Should().Equal(["alpha"],
            "the recipe configured these settings, so they are the ones its own containers read");

        IScheduler window = application.GetRequiredService<ISchedulerRepository>().Lookup("alpha")!;
        (await window.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().Equal([new JobKey("nightly", "batch")]);
    }

    /// <summary>
    /// A data source taken from the application stays the application's: closing a window, disposing the
    /// probe and attaching the store again leave it open, and the next window reads through it.
    /// </summary>
    /// <remarks>
    /// The window's container and the probe's are disposed when they are done with, and a container
    /// disposes what it created. Neither created this data source, so neither may dispose it — a window
    /// closing must not cut the application's own connections.
    /// </remarks>
    [TestCase(RegisteredDataSource.Keyed)]
    [TestCase(RegisteredDataSource.Factory)]
    [TestCase(RegisteredDataSource.Unkeyed)]
    public async Task TheApplicationsDataSourceOutlivesTheWindowsAndTheProbe(RegisteredDataSource shape)
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true);

        await using ServiceProvider application = Application(services => RegisterDataSource(services, shape));
        RecordingDataSource dataSource = ApplicationDataSource(application, shape);
        ISchedulerRuntime runtime = application.GetRequiredService<ISchedulerRuntime>();

        await using (AttachedStore first = new("prod", RecipeOver(shape), application))
        {
            (await first.Synchronize()).Should().Equal(["alpha"]);
            (await first.Synchronize()).Should().BeEmpty("a rediscovery round leaves an open window alone");

            (await runtime.Remove("alpha")).Should().BeTrue("the window is a runtime scheduler, and removing it closes it");
        }

        dataSource.Disposed.Should().BeFalse(
            "the closed window's container and the disposed probe's both reached this data source, and neither created it");

        await using AttachedStore second = new("prod", RecipeOver(shape), application);

        (await second.Synchronize()).Should().Equal(["alpha"],
            "the store attached again rediscovers the scheduler through the same data source");

        IScheduler window = application.GetRequiredService<ISchedulerRepository>().Lookup("alpha")!;
        (await window.GetJobKeys(GroupMatcher<JobKey>.AnyGroup())).Should().ContainSingle();

        (await runtime.Remove("alpha")).Should().BeTrue();
        dataSource.Disposed.Should().BeFalse("the application's data source is the application's to dispose");
    }

    /// <summary>
    /// A window's history shows what the nodes keep, bounded only by a retention the dashboard's application
    /// stated (#4585).
    /// </summary>
    /// <remarks>
    /// The nodes keep their history for 30 days. The window writes and sweeps nothing, so the 24 hours of
    /// bounds nobody configured in the dashboard used to hide all but a day of it.
    /// </remarks>
    [TestCase(null, 2)]
    [TestCase(2, 1)]
    public async Task AWindowShowsTheHistoryTheNodesKeepUnlessItsApplicationStatedARetention(int? statedDays, int shown)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await using ServiceProvider alpha = await Node("alpha", schedule: true, history: true);
        IExecutionHistoryStore nodeHistory = alpha.GetRequiredService<IExecutionHistoryStore>();
        await nodeHistory.AddExecution(HistoryRow("alpha", now.AddHours(-1)));
        await nodeHistory.AddExecution(HistoryRow("alpha", now.AddDays(-10)));

        await using ServiceProvider application = Application(services => services.AddQuartzExecutionHistory(options =>
        {
            if (statedDays is { } days)
            {
                options.Retention = TimeSpan.FromDays(days);
            }
        }));
        await using AttachedStore store = new("prod", recipe =>
        {
            Recipe(recipe);
            recipe.UseExecutionHistory();
        }, application);
        await store.Discover();

        PagedResult<ExecutionHistoryEntry> rows = await store.History!.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = "alpha",
            IncludeTotalCount = true,
        });

        rows.TotalCount.Should().Be(shown, statedDays is null
            ? "a dashboard that stated no retention shows every row the nodes keep"
            : "a retention the dashboard's application stated is applied to what it shows");
    }

    /// <summary>
    /// A window's history refuses every write, so the dashboard's process never records into the nodes' history
    /// nor starts sweeping it by its own bounds.
    /// </summary>
    [Test]
    public async Task AWindowsHistoryRefusesEveryWrite()
    {
        await using ServiceProvider alpha = await Node("alpha", schedule: true, history: true);
        IExecutionHistoryStore nodeHistory = alpha.GetRequiredService<IExecutionHistoryStore>();
        await nodeHistory.AddExecution(HistoryRow("alpha", DateTimeOffset.UtcNow.AddHours(-1)));

        await using ServiceProvider application = Application(services => services.AddQuartzExecutionHistory());
        await using AttachedStore store = new("prod", recipe =>
        {
            Recipe(recipe);
            recipe.UseExecutionHistory();
        }, application);
        await store.Discover();

        store.History.Should().BeOfType<AdoExecutionHistoryStore>().Which.OnlyReads.Should().BeTrue();
        await ReadOnlyHistory.EveryWriteIsRefused(store.History!, "alpha", "it is a dashboard's window onto the attached store 'prod'");

        PagedResult<ExecutionHistoryEntry> rows = await nodeHistory.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = "alpha",
            IncludeTotalCount = true,
        });
        rows.TotalCount.Should().Be(1, "the refused writes left the node's history as it was");
    }

    /// <summary>
    /// A scheduler of another process, which is what leaves rows in the shared database.
    /// </summary>
    /// <param name="schedulerName">The scheduler's name.</param>
    /// <param name="schedule">Whether it schedules a trigger, or stores a durable job alone.</param>
    /// <param name="history">Whether it keeps its execution history in the database, for 30 days.</param>
    private async ValueTask<ServiceProvider> Node(string schedulerName, bool schedule, bool history = false)
    {
        ServiceCollection services = new();
        services.AddLogging();
        if (history)
        {
            services.AddQuartzExecutionHistory(options => options.Retention = TimeSpan.FromDays(30));
        }

        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options => options.InstanceName = schedulerName);
            quartz.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                if (history)
                {
                    store.UseExecutionHistory();
                }
            });
        });

        ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        if (schedule)
        {
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity("nightly", "batch").StoreDurably().Build(),
                TriggerBuilder.Create()
                    .WithIdentity("at-midnight", "nightly")
                    .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                    .Build());
        }
        else
        {
            // A durable job and no trigger, which is the case one table alone would miss.
            await scheduler.AddJob(
                JobBuilder.Create<NoOpJob>().WithIdentity("on-demand", "batch").StoreDurably().Build());
        }

        return provider;
    }

    /// <summary>
    /// The container the windows are added to: a scheduler of its own, and whatever else the case says the
    /// application registered.
    /// </summary>
    private static ServiceProvider Application(Action<IServiceCollection> configure = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz("core", q => q.UseInMemoryStore());
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Registers the application's data source in the shape the case names, through a factory so that the
    /// application's container owns it.
    /// </summary>
    private void RegisterDataSource(IServiceCollection services, RegisteredDataSource shape)
    {
        string connectionString = database.ConnectionString;
        switch (shape)
        {
            case RegisteredDataSource.Keyed:
                services.AddKeyedSingleton<DbDataSource>(DataSourceKey, (_, _) => new RecordingDataSource(connectionString));
                break;
            case RegisteredDataSource.Factory:
                // The concrete type, as an application resolves NpgsqlDataSource: a factory is how a data
                // source registered as anything but DbDataSource is reached.
                services.AddKeyedSingleton(DataSourceKey, (_, _) => new RecordingDataSource(connectionString));
                break;
            case RegisteredDataSource.Unkeyed:
                services.AddSingleton<DbDataSource>(_ => new RecordingDataSource(connectionString));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }
    }

    /// <summary>
    /// The nodes' own recipe for a data source of that shape, written exactly as a node writes it.
    /// </summary>
    private static Action<IPersistentStoreBuilder> RecipeOver(RegisteredDataSource shape)
    {
        return store => store.UseSqlite(db =>
        {
            switch (shape)
            {
                case RegisteredDataSource.Keyed:
                    db.DataSourceServiceKey = DataSourceKey;
                    break;
                case RegisteredDataSource.Factory:
                    db.DataSourceFactory = provider => provider.GetRequiredKeyedService<RecordingDataSource>(DataSourceKey);
                    break;
                case RegisteredDataSource.Unkeyed:
                    db.UseRegisteredDataSource = true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
            }
        });
    }

    private static RecordingDataSource ApplicationDataSource(IServiceProvider application, RegisteredDataSource shape)
    {
        return shape switch
        {
            RegisteredDataSource.Keyed => (RecordingDataSource) application.GetRequiredKeyedService<DbDataSource>(DataSourceKey),
            RegisteredDataSource.Factory => application.GetRequiredKeyedService<RecordingDataSource>(DataSourceKey),
            _ => (RecordingDataSource) application.GetRequiredService<DbDataSource>(),
        };
    }

    private void Recipe(IPersistentStoreBuilder store)
    {
        store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
    }

    /// <summary>A run of the scheduled job, as a node's recorder writes one.</summary>
    private static ExecutionHistoryEntry HistoryRow(string schedulerName, DateTimeOffset firedAt) => new(
        SchedulerName: schedulerName,
        SchedulerInstanceId: "node-a",
        JobGroup: "batch",
        JobName: "nightly",
        TriggerGroup: "nightly",
        TriggerName: "at-midnight",
        FiredAtUtc: firedAt,
        Duration: TimeSpan.FromMilliseconds(5),
        Succeeded: true,
        ExceptionMessage: null);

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

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            return default;
        }
    }

    /// <summary>
    /// An application's own settings, which a data source factory reads its connection string from.
    /// </summary>
    private sealed class SchedulerDatabaseSettings
    {
        public string ConnectionString { get; set; }
    }

    /// <summary>
    /// How the application hands a store its connections, in the three shapes that reach the application's
    /// container (#4518).
    /// </summary>
    public enum RegisteredDataSource
    {
        /// <summary><c>DataSourceServiceKey</c>: a keyed <see cref="DbDataSource" />.</summary>
        Keyed,

        /// <summary><c>DataSourceFactory</c>, resolving the data source from the provider it is handed.</summary>
        Factory,

        /// <summary><c>UseRegisteredDataSource</c>: the container's one unkeyed <see cref="DbDataSource" />.</summary>
        Unkeyed,
    }
}
