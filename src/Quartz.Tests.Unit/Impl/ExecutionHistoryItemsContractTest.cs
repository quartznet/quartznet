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

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// The 4.10 items of a run: kept with the row, counted in the listing, and filtered on (#4520).
/// </summary>
public abstract partial class ExecutionHistoryStoreContractTest
{
    [Test]
    public async Task ARunsItemsAreReadBackByTheSingleReadAndTheirCountsByTheListing()
    {
        IExecutionHistoryStore store = await CreateStore();
        List<JobRunItem> items = [JobRunItem.Failed("acme", "timed out"), JobRunItem.Succeeded("globex")];

        await store.AddExecution(Execution(Start.AddMinutes(-2), "tenants") with
        {
            Succeeded = false,
            Result = JobRunResult.Failed,
            Summary = "1 of 2 items failed: acme.",
            Items = items,
            ItemCount = 2,
            FailedItemCount = 1
        });
        await store.AddExecution(Execution(Start.AddMinutes(-1), "plain"));

        IReadOnlyList<ExecutionHistoryEntry> rows = (await Executions(store)).Items;
        ExecutionHistoryEntry listed = rows.Single(x => x.JobName == "tenants");
        ExecutionHistoryEntry plain = rows.Single(x => x.JobName == "plain");

        listed.ItemCount.Should().Be(2, "the listing carries the counts, which is what a History page's chip reads");
        listed.FailedItemCount.Should().Be(1);
        plain.ItemCount.Should().BeNull("a run that reported no items has no counts, as a row written before 4.10 has none");
        plain.FailedItemCount.Should().BeNull();
        plain.Items.Should().BeNull();

        ExecutionHistoryEntry single = (await store.GetExecution(SchedulerName, listed.EntryId!))!;
        single.Items.Should().Equal(items, "the single read carries the items, as it carries the log");
        single.ItemCount.Should().Be(2);
        single.FailedItemCount.Should().Be(1);
        (await store.GetExecution(SchedulerName, plain.EntryId!))!.Items.Should().BeNull();
    }

    [Test]
    public async Task AFullListOfItemsOutsideAsciiIsReadBackWhole()
    {
        IExecutionHistoryStore store = await CreateStore();
        RecordedItems recorded = ExecutionItemsWriter.Fit(Enumerable.Range(0, 2000)
            .Select(i => i % 500 == 7
                ? JobRunItem.Failed("Mandant-ä-" + i.ToString(CultureInfo.InvariantCulture), "Zeitüberschreitung \U0001F600")
                : JobRunItem.Succeeded("Mandant-ö-" + i.ToString(CultureInfo.InvariantCulture)))
            .ToList());

        await store.AddExecution(Execution(Start.AddMinutes(-1), "tenants") with
        {
            Items = recorded.Items,
            ItemCount = recorded.Count,
            FailedItemCount = recorded.FailedCount
        });

        ExecutionHistoryEntry listed = (await Executions(store)).Items.Should().ContainSingle().Subject;
        ExecutionHistoryEntry single = (await store.GetExecution(SchedulerName, listed.EntryId!))!;

        ExecutionItemsWriter.Write(recorded.Items)!.Length.Should().BeGreaterThan(JobRunReport.MaxItemsLength - 200,
            "the case is only worth having near the budget, where a 4,000-byte binding would fail");
        single.Items.Should().Equal(recorded.Items!, "a list of up to 16 KB is written and read through the large-text binding");
        single.ItemCount.Should().Be(2000);
        single.FailedItemCount.Should().Be(4);
    }

    /// <summary>
    /// A row built outside the recorder may carry items without their counts. The store counts them, so the listing,
    /// the filter and the run page all see a run with items rather than one without.
    /// </summary>
    [Test]
    public async Task ItemsRecordedWithoutTheirCountsAreCountedByTheStore()
    {
        IExecutionHistoryStore store = await CreateStore();

        await store.AddExecution(Execution(Start.AddMinutes(-1), "tenants") with
        {
            Result = JobRunResult.Succeeded,
            Items = [JobRunItem.Succeeded("globex"), JobRunItem.Failed("acme", "timed out"), JobRunItem.Skipped("initech")]
        });

        ExecutionHistoryEntry listed = (await Executions(store)).Items.Should().ContainSingle().Subject;
        listed.ItemCount.Should().Be(3, "a row with items has a count, whoever built it");
        listed.FailedItemCount.Should().Be(1);

        ExecutionHistoryEntry single = (await store.GetExecution(SchedulerName, listed.EntryId!))!;
        single.Items.Should().Equal(
            [JobRunItem.Failed("acme", "timed out"), JobRunItem.Skipped("initech"), JobRunItem.Succeeded("globex")],
            "the store keeps them as the recorder would have: failed first");
        single.ItemCount.Should().Be(3);
        single.FailedItemCount.Should().Be(1);

        (await store.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = SchedulerName, HasFailedItems = true }))
            .Items.Should().ContainSingle("the counted failure is what the filter reads");
    }

    [Test]
    public async Task ExecutionsCanBeNarrowedToTheRunsWithFailedItems()
    {
        IExecutionHistoryStore store = await CreateStore();

        await store.AddExecution(Execution(Start.AddMinutes(-4), "failed-by-items") with
        {
            Succeeded = false,
            Result = JobRunResult.Failed,
            ItemCount = 20,
            FailedItemCount = 1
        });
        await store.AddExecution(Execution(Start.AddMinutes(-3), "succeeded-with-failed-items") with
        {
            Result = JobRunResult.Succeeded,
            ItemCount = 20,
            FailedItemCount = 2
        });
        await store.AddExecution(Execution(Start.AddMinutes(-2), "all-items-fine") with
        {
            Result = JobRunResult.Succeeded,
            ItemCount = 3,
            FailedItemCount = 0
        });
        await store.AddExecution(Execution(Start.AddMinutes(-1), "no-items"));

        List<string> withFailed = await JobsListed(store, hasFailedItems: true);
        List<string> without = await JobsListed(store, hasFailedItems: false);
        List<string> every = await JobsListed(store, hasFailedItems: null);

        withFailed.Should().BeEquivalentTo(["failed-by-items", "succeeded-with-failed-items"],
            "the filter reads the failed-item count, whatever result the job chose");
        without.Should().BeEquivalentTo(["all-items-fine", "no-items"],
            "a run with no items, or with none failed, is one of the others");
        every.Should().HaveCount(4);
    }

    private static async Task<List<string>> JobsListed(IExecutionHistoryStore store, bool? hasFailedItems)
    {
        PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = SchedulerName,
            HasFailedItems = hasFailedItems,
            IncludeTotalCount = true
        });

        page.TotalCount.Should().Be(page.Items.Count, "the count is of the rows the filter keeps");
        return page.Items.Select(x => x.JobName).ToList();
    }
}
