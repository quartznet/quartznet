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

using Quartz.Extensibility;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// The 4.9 half of the exact-trigger lookup: a trigger's history with the slots backfilled for it, which
/// are rows of triggers of their own, keyed <c>backfill:{group}</c> and <c>{name}@{slot}</c>.
/// </summary>
/// <remarks>
/// Run against the in-memory store and the database-backed one, as the rest of the contract is.
/// </remarks>
public abstract partial class ExecutionHistoryStoreContractTest
{
    private const string BackfillGroup = SchedulerConstants.BackfillGroupPrefix + "g";

    [Test]
    public async Task ATriggersBackfilledSlotsAreListedWithItWhenAsked()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await AddBackfillNeighbours(store);

        ExecutionHistoryQuery exact = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeTotalCount = true
        };

        (await store.QueryExecutions(exact)).Items.Select(row => row.FireInstanceId).Should().Equal(
            ["own"],
            "Trigger alone is matched exactly, as its documentation promises");

        PagedResult<ExecutionHistoryEntry> withBackfills = await store.QueryExecutions(exact with { IncludeBackfills = true });
        withBackfills.Items.Select(row => row.FireInstanceId).Should().Equal(
            ["own", "slot-1", "slot-2"],
            "a slot backfilled for g.t is a trigger of backfill:g named t@ and the slot; t@x, its slots, and "
            + "the slots of other.t are not");
        withBackfills.TotalCount.Should().Be(3, "the count reads the same predicate as the page");
    }

    [Test]
    public async Task ATriggerWhoseNameHoldsAnAtSignOwnsOnlyItsOwnSlots()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await AddBackfillNeighbours(store);

        PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t@x", "g"),
            IncludeBackfills = true
        });

        page.Items.Select(row => row.FireInstanceId).Should().Equal(
            ["named", "named-slot"],
            "the slot is after the last @, so t@x@{slot} is a slot of t@x, and t@{slot} is not");
    }

    [Test]
    public async Task IncludeBackfillsWithoutATriggerIsNoFilter()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await AddBackfillNeighbours(store);

        PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = SchedulerName,
            IncludeBackfills = true,
            IncludeTotalCount = true
        });

        page.TotalCount.Should().Be(8, "the option widens Trigger, and with no trigger there is nothing to widen");
    }

    [TestCase("50%_off", "50xyoff")]
    [TestCase("a!b", "ab")]
    [TestCase("[ab]c", "ac")]
    [TestCase("x_y", "xzy")]
    public async Task ATriggerNameIsMatchedLiterallyAgainstItsSlots(string name, string lookalike)
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });

        await store.AddExecution(Fired(Start, "g", name, "own"));
        await store.AddExecution(Fired(Start.AddSeconds(-1), BackfillGroup, name + "@2026-09-19T11:00:00Z", "slot"));
        await store.AddExecution(Fired(Start.AddSeconds(-2), BackfillGroup, lookalike + "@2026-09-19T11:00:00Z", "lookalike-slot"));

        PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey(name, "g"),
            IncludeBackfills = true
        });

        page.Items.Select(row => row.FireInstanceId).Should().Equal(
            ["own", "slot"],
            "%, _, the escape character ! and SQL Server's [ in a trigger's name are characters of the name, not a pattern");
    }

    [Test]
    public async Task ATriggersBackfilledSlotsAreCountedWithItWhenAsked()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await AddBackfillNeighbours(store);

        ExecutionStatisticsQuery query = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            BucketSize = TimeSpan.FromDays(1)
        };

        (await RunCount(store, query)).Should().Be(1);
        (await RunCount(store, query with { IncludeBackfills = true })).Should().Be(3,
            "the chart beside a trigger's history counts the rows that page lists");
    }

    [Test]
    public async Task ATriggersBackfilledSlotsMisfiresAreListedWithItWhenAsked()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });

        await store.AddMisfire(Misfire(Start, "t") with { TriggerGroup = "g" });
        await store.AddMisfire(Misfire(Start.AddSeconds(-1), "t@2026-09-19T11:00:00Z") with { TriggerGroup = BackfillGroup, Reason = MisfireReason.Overlap });
        await store.AddMisfire(Misfire(Start.AddSeconds(-2), "t@x") with { TriggerGroup = "g" });
        await store.AddMisfire(Misfire(Start.AddSeconds(-3), "t@x@2026-09-19T11:00:00Z") with { TriggerGroup = BackfillGroup });
        await store.AddMisfire(Misfire(Start.AddSeconds(-4), "t@2026-09-19T11:00:00Z") with { TriggerGroup = SchedulerConstants.BackfillGroupPrefix + "other" });

        MisfireHistoryQuery exact = new()
        {
            SchedulerName = SchedulerName,
            Trigger = new TriggerKey("t", "g"),
            IncludeTotalCount = true
        };

        (await store.QueryMisfires(exact)).Items.Should().ContainSingle("Trigger alone is matched exactly")
            .Which.TriggerName.Should().Be("t");

        PagedResult<MisfireHistoryEntry> withBackfills = await store.QueryMisfires(exact with { IncludeBackfills = true });
        withBackfills.Items.Select(row => (row.TriggerGroup, row.TriggerName)).Should().Equal(
            [("g", "t"), (BackfillGroup, "t@2026-09-19T11:00:00Z")],
            "a slot's misfire is recorded under the slot's key, as its executions are");
        withBackfills.TotalCount.Should().Be(2);
    }

    /// <summary>
    /// <c>g.t</c>'s own run and two of its slots, and five rows a looser match would take for its: a trigger
    /// named <c>t@x</c> and its slot, a same-named trigger of another group and its slot, and a slot of a
    /// trigger whose name only starts with <c>t</c>.
    /// </summary>
    private static async Task AddBackfillNeighbours(IExecutionHistoryStore store)
    {
        await store.AddExecution(Fired(Start, "g", "t", "own"));
        await store.AddExecution(Fired(Start.AddSeconds(-1), BackfillGroup, "t@2026-09-19T11:00:00Z", "slot-1"));
        await store.AddExecution(Fired(Start.AddSeconds(-2), BackfillGroup, "t@2026-09-19T10:00:00.5Z", "slot-2"));
        await store.AddExecution(Fired(Start.AddSeconds(-3), "g", "t@x", "named"));
        await store.AddExecution(Fired(Start.AddSeconds(-4), BackfillGroup, "t@x@2026-09-19T11:00:00Z", "named-slot"));
        await store.AddExecution(Fired(Start.AddSeconds(-5), "other", "t", "other"));
        await store.AddExecution(Fired(Start.AddSeconds(-6), SchedulerConstants.BackfillGroupPrefix + "other", "t@2026-09-19T11:00:00Z", "other-slot"));
        await store.AddExecution(Fired(Start.AddSeconds(-7), BackfillGroup, "tt@2026-09-19T11:00:00Z", "longer-slot"));
    }

    private static async Task<long> RunCount(IExecutionHistoryStore store, ExecutionStatisticsQuery query)
    {
        ExecutionStatistics statistics = await store.QueryExecutionStatistics(query);
        return statistics.Buckets.Sum(bucket => bucket.RunCount);
    }
}
