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

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// What a process that only reads the database history shows: the rows the writing nodes keep, bounded only by
/// an age it stated itself (#4585).
/// </summary>
/// <remarks>
/// Every case writes through a node that keeps its history for 30 days, as a cluster that sizes its history
/// does, and reads through a store whose process says it only reads. The reader's default of 24 hours used to
/// bound every read, so a dashboard window or an admin process showed one day of a history kept for a month.
/// </remarks>
public sealed partial class AdoExecutionHistoryStoreContractTest
{
    private static readonly DateTimeOffset TenDaysAgo = Start.AddDays(-10);
    private static readonly DateTimeOffset AnHourAgo = Start.AddHours(-1);

    [Test]
    public async Task AReaderShowsEveryRowTheWritersKeep()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(_ => { });

        (await Executions(reader)).TotalCount.Should().Be(2,
            "a reader writes and sweeps nothing, so its unstated 24 hours must not hide what the nodes keep");
        (await reader.GetExecution(SchedulerName, "ten-days-ago")).Should().NotBeNull(
            "a single read follows the listing's rule");
        (await Misfires(reader)).TotalCount.Should().Be(1, "the misfire feed follows the same rule");
        (await reader.CountMisfires(SchedulerName, Start.AddDays(-30))).Should().Be(1,
            "the count follows the listing, so it never disagrees with it");
        (await RunsCounted(reader)).Should().Be(2, "the statistics count the rows the listing shows");
    }

    /// <summary>
    /// A process that writes keeps flooring its reads by its windows, so a row past its retention does not
    /// reappear in the time between two sweeps.
    /// </summary>
    [Test]
    public async Task AWriterGoesOnHidingRowsPastItsRetentionBetweenSweeps()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore writer = StoreOver(new SQLiteDelegate());

        writer.OnlyReads.Should().BeFalse("a store without the observer flag is a writer, started or not");
        (await Executions(writer)).Items.Select(row => row.EntryId).Should().Equal(["an-hour-ago"],
            "a writer's unstated default is the retention it sweeps by, and it reads by it as before");
        (await writer.GetExecution(SchedulerName, "ten-days-ago")).Should().BeNull();
        (await Misfires(writer)).TotalCount.Should().Be(0);
        (await writer.CountMisfires(SchedulerName, Start.AddDays(-30))).Should().Be(0);
        (await RunsCounted(writer)).Should().Be(1);
    }

    [Test]
    public async Task AReaderAppliesTheRetentionItStated()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(options => options.Retention = TimeSpan.FromDays(2));

        (await Executions(reader)).Items.Select(row => row.EntryId).Should().Equal(["an-hour-ago"],
            "a retention the reader stated is its own choice of window, and it is applied");
        (await reader.GetExecution(SchedulerName, "ten-days-ago")).Should().BeNull();
        (await Misfires(reader)).TotalCount.Should().Be(0, "a stated Retention bounds misfires without MisfireRetention");
        (await reader.CountMisfires(SchedulerName, Start.AddDays(-30))).Should().Be(0);
    }

    /// <summary>
    /// Only the longest window bounds a read, so a reader that states the age of some results and leaves the
    /// rest to the default hides nothing.
    /// </summary>
    [Test]
    public async Task AReaderThatStatesSomeResultsOnlyLeavesEveryRowInView()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(options => options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromHours(1));

        (await Executions(reader)).TotalCount.Should().Be(2,
            "the results it did not name are kept for the unstated default, which bounds nothing for a reader");
    }

    [Test]
    public async Task AReaderThatStatesEveryResultIsBoundedByTheLongest()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(options =>
        {
            options.RetentionByResult[JobRunResult.Succeeded] = TimeSpan.FromDays(2);
            options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(3);
            options.RetentionByResult[JobRunResult.Cancelled] = TimeSpan.FromHours(1);
            options.RetentionByResult[JobRunResult.Skipped] = TimeSpan.FromHours(1);
        });

        (await Executions(reader)).Items.Select(row => row.EntryId).Should().Equal(["an-hour-ago"]);
        (await Misfires(reader)).TotalCount.Should().Be(1,
            "neither MisfireRetention nor Retention was stated, so nothing bounds the misfire feed");
    }

    [Test]
    public async Task AReaderThatStatesOnlyTheMisfireRetentionBoundsOnlyMisfires()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(options => options.MisfireRetention = TimeSpan.FromDays(2));

        (await Misfires(reader)).TotalCount.Should().Be(0, "the misfire feed is bounded by the age stated for it");
        (await reader.CountMisfires(SchedulerName, Start.AddDays(-30))).Should().Be(0);
        (await Executions(reader)).TotalCount.Should().Be(2, "executions are bounded by nothing, since no age was stated for them");
    }

    /// <summary>
    /// Retention set to its own default states nothing: configuration binding writes it back with that value
    /// whether or not a key names it, so the value is all there is to go on.
    /// </summary>
    [Test]
    public async Task AReaderWhoseRetentionIsSetToItsDefaultStatesNothing()
    {
        await WriteAsANodeKeepingAMonth();
        using AdoExecutionHistoryStore reader = ReaderOver(options => options.Retention = TimeSpan.FromHours(24));

        (await Executions(reader)).TotalCount.Should().Be(2);
    }

    /// <summary>
    /// A configuration section without a <c>Retention</c> key leaves it unstated, though the binder writes the
    /// property back; one with the key states it.
    /// </summary>
    [TestCase(null, 2)]
    [TestCase("2.00:00:00", 1)]
    public async Task AReadersRetentionIsStatedByAConfigurationKeyAndOnlyByOne(string? retention, int shown)
    {
        await WriteAsANodeKeepingAMonth();

        Dictionary<string, string?> settings = new() { ["History:MaxEntriesPerScheduler"] = "500" };
        if (retention is not null)
        {
            settings["History:Retention"] = retention;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        ServiceCollection services = new();
        services.Configure<ExecutionHistoryOptions>(configuration.GetSection("History"));
        await using ServiceProvider provider = services.BuildServiceProvider();
        IOptions<ExecutionHistoryOptions> bound = provider.GetRequiredService<IOptions<ExecutionHistoryOptions>>();

        bound.Value.MaxEntriesPerScheduler.Should().Be(500, "the section was bound");
        bound.Value.RetentionStated.Should().Be(retention is not null);

        using AdoExecutionHistoryStore reader = ReaderOver(bound);

        (await Executions(reader)).TotalCount.Should().Be(shown);
    }

    /// <summary>
    /// An admin process that says it is a cluster observer has a history store that only reads, through the
    /// registration <c>UseExecutionHistory()</c> makes and the flag <c>UseClusterObserver()</c> sets.
    /// </summary>
    [Test]
    public async Task AClusterObserversHistoryOnlyReads()
    {
        await WriteAsANodeKeepingAMonth();

        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new ClockWithoutHistorySweeps(Clock));
        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options => options.InstanceName = SchedulerName);
            quartz.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.UseExecutionHistory();
                store.UseClusterObserver();
            });
        });

        await using ServiceProvider admin = services.BuildServiceProvider();
        IExecutionHistoryStore history = admin.GetRequiredService<IExecutionHistoryStore>();

        (await Executions(history)).TotalCount.Should().Be(2,
            "an observer never starts, so it never writes or sweeps, and its default hides nothing");
        history.Should().BeOfType<AdoExecutionHistoryStore>().Which.OnlyReads.Should().BeTrue();
    }

    [Test]
    public void AStatedWindowIsTheLongestStatedAndAnUnstatedOneKeepsEverything()
    {
        ExecutionHistoryOptions unstated = new();
        AdoExecutionHistoryStore.LongestStatedWindow(unstated).Should().Be(TimeSpan.MaxValue);
        AdoExecutionHistoryStore.StatedMisfireWindow(unstated).Should().Be(TimeSpan.MaxValue);

        ExecutionHistoryOptions stated = new() { Retention = TimeSpan.FromDays(7) };
        stated.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(30);
        AdoExecutionHistoryStore.LongestStatedWindow(stated).Should().Be(TimeSpan.FromDays(30));
        AdoExecutionHistoryStore.StatedMisfireWindow(stated).Should().Be(TimeSpan.FromDays(7));

        stated.MisfireRetention = TimeSpan.FromDays(1);
        AdoExecutionHistoryStore.StatedMisfireWindow(stated).Should().Be(TimeSpan.FromDays(1));
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Provisions the schema through a node that keeps its history for 30 days, and writes two executions and a
    /// misfire through it: one execution an hour old, and one execution and the misfire ten days old.
    /// </summary>
    private async Task WriteAsANodeKeepingAMonth()
    {
        IExecutionHistoryStore node = await CreateStore(options => options.Retention = TimeSpan.FromDays(30));

        await node.AddExecution(Execution(AnHourAgo, "nightly") with { EntryId = "an-hour-ago" });
        await node.AddExecution(Execution(TenDaysAgo, "nightly") with { EntryId = "ten-days-ago" });
        await node.AddMisfire(Misfire(TenDaysAgo, "at-midnight"));

        (await Executions(node)).TotalCount.Should().Be(2, "the node keeps both");
    }

    /// <summary>
    /// A store over the contract's database whose process is a cluster observer, bounded as the case says.
    /// </summary>
    private AdoExecutionHistoryStore ReaderOver(Action<ExecutionHistoryOptions> configure)
    {
        ExecutionHistoryOptions options = new();
        configure(options);
        return ReaderOver(Options.Create(options));
    }

    private AdoExecutionHistoryStore ReaderOver(IOptions<ExecutionHistoryOptions> options)
    {
        IDbProvider dbProvider = new DbProvider("SQLite-Microsoft", database.ConnectionString);
        SQLiteDelegate driverDelegate = new();
        driverDelegate.Initialize(new DriverDelegateContext
        {
            TablePrefix = AdoConstants.DefaultTablePrefix,
            SchedulerName = SchedulerName,
            InstanceId = "admin",
            DbProvider = dbProvider,
            TypeLoader = new SimpleTypeLoader(),
        });

        AdoExecutionHistoryStore reader = new(
            dbProvider,
            driverDelegate,
            options,
            Options.Create(new QuartzSchedulerOptions { InstanceName = SchedulerName }),
            new ClockWithoutHistorySweeps(Clock),
            storeOptions: Options.Create(new AdoJobStoreOptions { ClusterObserver = true }));

        reader.OnlyReads.Should().BeTrue("the observer flag of the process's job store is what says it only reads");
        return reader;
    }

    private static async Task<long> RunsCounted(IExecutionHistoryStore store)
    {
        ExecutionStatistics statistics = await store.QueryExecutionStatistics(new ExecutionStatisticsQuery { SchedulerName = SchedulerName });
        return statistics.Buckets.Sum(bucket => bucket.RunCount);
    }
}
