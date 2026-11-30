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

using System.Globalization;

using Microsoft.Data.Sqlite;

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// A trigger's history with its backfills, which the database history reads as two branches of a
/// <c>UNION ALL</c>, pages as the one listing the two halves ORed would: the same rows in the same order, for
/// any skip and take, with ties on the fire time broken by the entry.
/// </summary>
public sealed partial class AdoExecutionHistoryStoreContractTest
{
    private const string SlotGroup = SchedulerConstants.BackfillGroupPrefix + "g";

    [Test]
    public async Task ATriggersHistoryWithItsBackfillsPagesAsTheOneListingItIs()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        List<ExecutionHistoryEntry> listing = await AddTriggerWithTiedSlots(store);

        ExecutionHistoryQuery query = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeBackfills = true
        };

        await AssertPagedAsOneListing(store, query, listing);

        PagedResult<ExecutionHistoryEntry> counted = await store.QueryExecutions(query with { Take = 0, IncludeTotalCount = true });
        counted.TotalCount.Should().Be(listing.Count, "the count reads the two branches the page reads");
        (await store.QueryExecutions(query with { Skip = 7, Take = 5, IncludeTotalCount = true })).TotalCount.Should().Be(listing.Count);

        (await EntryIds(store, query with { Take = PagedQuery.All })).Should().Equal(Ids(listing), "a page with no end reads both branches whole");
        (await EntryIds(store, query with { Skip = 5, Take = PagedQuery.All })).Should().Equal(Ids(listing.Skip(5)));

        PagedResult<ExecutionHistoryEntry> past = await store.QueryExecutions(query with { Skip = int.MaxValue - 1, Take = 5 });
        past.Items.Should().BeEmpty("a branch the page's end would take past int.MaxValue is read whole");
        past.HasMore.Should().BeFalse();
    }

    [Test]
    public async Task ATriggersHistoryWithItsBackfillsFiltersBothBranches()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        List<ExecutionHistoryEntry> listing = await AddTriggerWithTiedSlots(store);

        ExecutionHistoryQuery query = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeBackfills = true,
            IncludeTotalCount = true
        };

        List<ExecutionHistoryEntry> failed = listing.Where(row => row.Result == JobRunResult.Failed).ToList();
        failed.Should().Contain(row => row.TriggerGroup == "g").And.Contain(row => row.TriggerGroup == SlotGroup);
        await AssertPagedAsOneListing(store, query with { Results = [JobRunResult.Failed] }, failed);

        DateTimeOffset from = Start.AddMinutes(-7);
        DateTimeOffset before = Start.AddMinutes(-2);
        List<ExecutionHistoryEntry> window = listing.Where(row => row.FiredAtUtc >= from && row.FiredAtUtc < before).ToList();
        window.Should().Contain(row => row.TriggerGroup == "g").And.Contain(row => row.TriggerGroup == SlotGroup);
        await AssertPagedAsOneListing(store, query with { FiredFrom = from, FiredBefore = before }, window);
    }

    /// <summary>
    /// The run statistics of a trigger with its backfills count and time, bucket by bucket, the rows its listing
    /// lists, which the two halves ORed counted: every bucket mixes the trigger's own rows and a slot's, and
    /// their durations tie.
    /// </summary>
    [Test]
    public async Task ATriggersRunStatisticsWithItsBackfillsCountTheRowsItsListingLists()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        List<ExecutionHistoryEntry> listing = await AddTriggerWithTiedSlots(store);

        listing.GroupBy(row => row.FiredAtUtc).Should().OnlyContain(
            instant => instant.Any(row => row.TriggerGroup == "g") && instant.Any(row => row.TriggerGroup == SlotGroup),
            "a slot's run falls in the same bucket as the trigger's own, at every bucket size");

        ExecutionStatisticsQuery query = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeBackfills = true
        };

        foreach (TimeSpan bucketSize in (TimeSpan[]) [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromDays(1)])
        {
            await AssertCountedAsOneListing(store, query with { BucketSize = bucketSize }, listing);
        }

        query = query with { BucketSize = TimeSpan.FromMinutes(5) };

        List<ExecutionHistoryEntry> failed = listing.Where(row => row.Result == JobRunResult.Failed).ToList();
        failed.Should().Contain(row => row.TriggerGroup == "g").And.Contain(row => row.TriggerGroup == SlotGroup);
        await AssertCountedAsOneListing(store, query with { Results = [JobRunResult.Failed] }, failed);

        DateTimeOffset from = Start.AddMinutes(-7);
        DateTimeOffset before = Start.AddMinutes(-2);
        List<ExecutionHistoryEntry> window = listing.Where(row => row.FiredAtUtc >= from && row.FiredAtUtc < before).ToList();
        await AssertCountedAsOneListing(store, query with { FiredFrom = from, FiredBefore = before }, window);

        List<ExecutionHistoryEntry> inGroup = listing.Where(row => row.JobGroup == JobGroup).ToList();
        listing.Except(inGroup).Should().Contain(row => row.TriggerGroup == "g").And.Contain(row => row.TriggerGroup == SlotGroup,
            "the job group leaves out rows of both branches");
        await AssertCountedAsOneListing(store, query with { JobGroup = JobGroup }, inGroup);
    }

    /// <summary>
    /// The buckets of <paramref name="query" /> are those the in-memory store's arithmetic gives
    /// <paramref name="expected" />: the counts by result, the longest run and both percentiles.
    /// </summary>
    private static async Task AssertCountedAsOneListing(IExecutionHistoryStore store, ExecutionStatisticsQuery query, List<ExecutionHistoryEntry> expected)
    {
        ExecutionStatisticsBuilder oracle = new(query.BucketSize);
        foreach (ExecutionHistoryEntry row in expected)
        {
            oracle.Add(row);
        }

        ExecutionStatistics statistics = await store.QueryExecutionStatistics(query);
        statistics.Buckets.Should().Equal(oracle.Build(truncated: false).Buckets,
            "the {0} buckets count the {1} rows the listing lists", query.BucketSize, expected.Count);
    }

    /// <summary>
    /// Every page of <paramref name="query" />, at several sizes, is the matching slice of
    /// <paramref name="expected" />, and says whether more follow.
    /// </summary>
    private static async Task AssertPagedAsOneListing(IExecutionHistoryStore store, ExecutionHistoryQuery query, List<ExecutionHistoryEntry> expected)
    {
        foreach (int take in (int[]) [1, 2, 4, 7, expected.Count])
        {
            for (int skip = 0; skip <= expected.Count + 1; skip++)
            {
                PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(query with { Skip = skip, Take = take });

                page.Items.Select(row => row.EntryId).Should().Equal(Ids(expected.Skip(skip).Take(take)),
                    "the page at {0} of {1} is the listing's, newest first and the later entry first on a tie", skip, take);
                page.HasMore.Should().Be(skip + take < expected.Count, "at {0} of {1}", skip, take);
                if (query.IncludeTotalCount)
                {
                    page.TotalCount.Should().Be(expected.Count);
                }
            }
        }
    }

    /// <summary>
    /// Thirty rows of <c>g.t</c> and its slots, three to each instant, mixing the trigger's own rows and its
    /// slots' rows on every tie, and the rows beside them that the listing leaves out. Answers the listing newest
    /// first, ties broken by the entry.
    /// </summary>
    /// <remarks>
    /// The entries are a permutation of <c>r00</c> to <c>r29</c>, which every collation orders alike, so the order
    /// of a tie owes nothing to the order the rows were written in. Six durations repeat across the rows, and
    /// one row in five, of both kinds, belongs to another job group.
    /// </remarks>
    private static async Task<List<ExecutionHistoryEntry>> AddTriggerWithTiedSlots(IExecutionHistoryStore store)
    {
        List<ExecutionHistoryEntry> listing = [];
        for (int i = 0; i < 30; i++)
        {
            bool slot = i % 3 == 1;
            ExecutionHistoryEntry row = Execution(Start.AddMinutes(-(i / 3)), "nightly-report") with
            {
                EntryId = "r" + (i * 7 % 30).ToString("D2", CultureInfo.InvariantCulture),
                TriggerGroup = slot ? SlotGroup : "g",
                TriggerName = slot ? "t@2026-09-19T" + i.ToString("D2", CultureInfo.InvariantCulture) + ":00:00Z" : "t",
                JobGroup = i % 5 == 2 ? "elsewhere" : JobGroup,
                Duration = TimeSpan.FromMilliseconds(10 * (i % 6)),
                Result = i % 4 == 0 ? JobRunResult.Failed : JobRunResult.Succeeded,
                Succeeded = i % 4 != 0
            };

            listing.Add(row);
            await store.AddExecution(row);
        }

        // Tied with the listing's rows, and none of them its: a trigger named after it and its slot, the same
        // name in another group and its slot, a slot of a longer name, and a row and a slot past the age bound.
        await store.AddExecution(Execution(Start, "other") with { EntryId = "x1", TriggerGroup = "g", TriggerName = "t@x" });
        await store.AddExecution(Execution(Start, "other") with { EntryId = "x2", TriggerGroup = SlotGroup, TriggerName = "t@x@2026-09-19T00:00:00Z" });
        await store.AddExecution(Execution(Start.AddMinutes(-1), "other") with { EntryId = "x3", TriggerGroup = "other", TriggerName = "t" });
        await store.AddExecution(Execution(Start.AddMinutes(-1), "other") with { EntryId = "x4", TriggerGroup = SchedulerConstants.BackfillGroupPrefix + "other", TriggerName = "t@2026-09-19T00:00:00Z" });
        await store.AddExecution(Execution(Start.AddMinutes(-2), "other") with { EntryId = "x5", TriggerGroup = SlotGroup, TriggerName = "tt@2026-09-19T00:00:00Z" });
        await store.AddExecution(Execution(Start.AddDays(-2), "other") with { EntryId = "x6", TriggerGroup = "g", TriggerName = "t" });
        await store.AddExecution(Execution(Start.AddDays(-2), "other") with { EntryId = "x7", TriggerGroup = SlotGroup, TriggerName = "t@2026-09-17T00:00:00Z" });

        return listing
            .OrderByDescending(row => row.FiredAtUtc)
            .ThenByDescending(row => row.EntryId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// A trigger's misfires with its backfills, read as two branches as its executions are, page as the one
    /// listing the two halves ORed would: the rows the table holds for the trigger and its slots, in the order
    /// <c>MISFIRE_TIME DESC, ENTRY_ID DESC</c> reads them from the whole table, ties broken by the entry the store
    /// minted.
    /// </summary>
    [Test]
    public async Task ATriggersMisfiresWithItsBackfillsPageAsTheOneListingTheyAre()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        HashSet<string> overlaps = await AddMisfiresWithTiedSlots(store);
        List<string> listing = await MisfireListingInTableOrder();
        listing.Should().HaveCount(30, "the trigger's own misfires and its slots', and none of the rows beside them");

        MisfireHistoryQuery query = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeBackfills = true,
            IncludeTotalCount = true
        };

        await AssertMisfiresPagedAsOneListing(store, query, listing);

        List<string> overlapped = listing.Where(overlaps.Contains).ToList();
        overlapped.Should().Contain(label => label.EndsWith("own", StringComparison.Ordinal))
            .And.Contain(label => label.EndsWith("slot", StringComparison.Ordinal));
        await AssertMisfiresPagedAsOneListing(store, query with { Reasons = [MisfireReason.Overlap] }, overlapped);

        (await store.QueryMisfires(query with { Take = 0 })).TotalCount.Should().Be(listing.Count, "the count reads the two branches the page reads");
        (await store.QueryMisfires(query with { Skip = 5, Take = PagedQuery.All })).Items.Select(row => row.SchedulerInstanceId)
            .Should().Equal(listing.Skip(5), "a page with no end reads both branches whole");

        PagedResult<MisfireHistoryEntry> past = await store.QueryMisfires(query with { Skip = int.MaxValue - 1, Take = 5 });
        past.Items.Should().BeEmpty("a branch the page's end would take past int.MaxValue is read whole");
        past.HasMore.Should().BeFalse();
    }

    /// <summary>
    /// Every page of <paramref name="query" />, at several sizes, is the matching slice of <paramref name="expected" />,
    /// each row known by the node label it was written with.
    /// </summary>
    private static async Task AssertMisfiresPagedAsOneListing(IExecutionHistoryStore store, MisfireHistoryQuery query, List<string> expected)
    {
        foreach (int take in (int[]) [1, 2, 4, 7, expected.Count])
        {
            for (int skip = 0; skip <= expected.Count + 1; skip++)
            {
                PagedResult<MisfireHistoryEntry> page = await store.QueryMisfires(query with { Skip = skip, Take = take });

                page.Items.Select(row => row.SchedulerInstanceId).Should().Equal(expected.Skip(skip).Take(take),
                    "the page at {0} of {1} is the listing's, newest first and the later entry first on a tie", skip, take);
                page.HasMore.Should().Be(skip + take < expected.Count, "at {0} of {1}", skip, take);
                page.TotalCount.Should().Be(expected.Count);
            }
        }
    }

    /// <summary>
    /// Thirty misfires of <c>g.t</c> and its slots, three to each instant, the trigger's own and a slot's on every
    /// tie, each with a node label of its own, and the misfires beside them that the listing leaves out. Answers the
    /// labels of the ones whose reason is <see cref="MisfireReason.Overlap" />.
    /// </summary>
    private static async Task<HashSet<string>> AddMisfiresWithTiedSlots(IExecutionHistoryStore store)
    {
        HashSet<string> overlaps = [];
        for (int i = 0; i < 30; i++)
        {
            bool slot = i % 3 == 1;
            string label = "m" + i.ToString("D2", CultureInfo.InvariantCulture) + (slot ? "slot" : "own");
            MisfireReason reason = i % 4 == 0 ? MisfireReason.Overlap : MisfireReason.Missed;
            if (reason == MisfireReason.Overlap)
            {
                overlaps.Add(label);
            }

            await store.AddMisfire(Misfire(Start.AddMinutes(-(i / 3)), slot ? "t@2026-09-19T" + i.ToString("D2", CultureInfo.InvariantCulture) + ":00:00Z" : "t", label) with
            {
                TriggerGroup = slot ? SlotGroup : "g",
                Reason = reason
            });
        }

        // Tied with the listing's rows, and none of them its, as AddTriggerWithTiedSlots writes beside the executions.
        await store.AddMisfire(Misfire(Start, "t@x", "x1") with { TriggerGroup = "g" });
        await store.AddMisfire(Misfire(Start, "t@x@2026-09-19T00:00:00Z", "x2") with { TriggerGroup = SlotGroup });
        await store.AddMisfire(Misfire(Start.AddMinutes(-1), "t", "x3") with { TriggerGroup = "other" });
        await store.AddMisfire(Misfire(Start.AddMinutes(-1), "t@2026-09-19T00:00:00Z", "x4") with { TriggerGroup = SchedulerConstants.BackfillGroupPrefix + "other" });
        await store.AddMisfire(Misfire(Start.AddMinutes(-2), "tt@2026-09-19T00:00:00Z", "x5") with { TriggerGroup = SlotGroup });
        await store.AddMisfire(Misfire(Start.AddDays(-2), "t", "x6") with { TriggerGroup = "g" });
        await store.AddMisfire(Misfire(Start.AddDays(-2), "t@2026-09-17T00:00:00Z", "x7") with { TriggerGroup = SlotGroup });

        return overlaps;
    }

    /// <summary>
    /// The labels of the listing's misfires in the order the whole table gives them, read past the store: the
    /// entries are minted at random, so only the table knows how a tie falls.
    /// </summary>
    private async Task<List<string>> MisfireListingInTableOrder()
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = new(
            "SELECT INSTANCE_NAME FROM QRTZ_MISFIRE_HISTORY WHERE INSTANCE_NAME LIKE 'm%' ORDER BY MISFIRE_TIME DESC, ENTRY_ID DESC",
            connection);

        List<string> labels = [];
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            labels.Add(reader.GetString(0));
        }

        return labels;
    }

    private static async Task<List<string?>> EntryIds(IExecutionHistoryStore store, ExecutionHistoryQuery query)
    {
        return (await store.QueryExecutions(query)).Items.Select(row => row.EntryId).ToList();
    }

    private static List<string?> Ids(IEnumerable<ExecutionHistoryEntry> rows) => rows.Select(row => row.EntryId).ToList();
}
