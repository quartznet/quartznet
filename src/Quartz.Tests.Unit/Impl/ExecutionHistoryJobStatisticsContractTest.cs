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
/// The ranking of jobs half of the history contract: the run statistics' rows and filters, grouped by job.
/// </summary>
/// <remarks>
/// Over the fixture of <see cref="RunsAreCountedByResultAndTimedPerBucket" />: <c>reports.hourly</c> ran five times
/// for 2,000 ms with one failure, <c>reports.daily</c> twice for 200 ms with one failure, a retried one, and
/// <c>other.elsewhere</c> once for 70 ms.
/// </remarks>
public abstract partial class ExecutionHistoryStoreContractTest
{
    [Test]
    public async Task JobsAreRankedByTheirFailures()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await RecordStatisticsFixture(store);
        await store.AddExecution(Timed(Start.AddMinutes(-1), "hourly", 0, JobRunResult.Failed));

        JobExecutionStatistics ranking = await store.QueryJobExecutionStatistics(Ranking());

        ranking.Truncated.Should().BeFalse("a shipped store counts every run it holds");
        ranking.Jobs.Select(job => job.Job).Should().Equal(
            [new JobKey("hourly", JobGroup), new JobKey("daily", JobGroup)],
            "most failures is the default order, and a job without one is left out");

        JobExecutionStatisticsEntry hourly = ranking.Jobs[0];
        hourly.RunCount.Should().Be(6, "every result is a run");
        hourly.FailedCount.Should().Be(2, "a cancelled run is not a failed one");
        hourly.TotalDuration.Should().Be(TimeSpan.FromMilliseconds(2000));
        hourly.MaxDuration.Should().Be(TimeSpan.FromMilliseconds(1000));
        hourly.AverageDuration.Should().Be(TimeSpan.FromTicks(TimeSpan.FromMilliseconds(2000).Ticks / 6), "whole ticks, on every store");
        ranking.Jobs[1].FailedCount.Should().Be(1, "a failure that was retried is one");
    }

    [Test]
    public async Task JobsAreRankedByTheirTotalDuration()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await RecordStatisticsFixture(store);

        JobExecutionStatistics ranking = await store.QueryJobExecutionStatistics(Ranking() with { Order = JobExecutionStatisticsOrder.LongestTotalDuration });

        ranking.Jobs.Select(job => (job.Job.ToString(), job.RunCount, job.FailedCount, job.TotalDuration.TotalMilliseconds, job.AverageDuration.TotalMilliseconds, job.MaxDuration.TotalMilliseconds))
            .Should().Equal(
                [
                    ("reports.hourly", 5L, 1L, 2000d, 400d, 1000d),
                    ("reports.daily", 2L, 1L, 200d, 100d, 150d),
                    ("other.elsewhere", 1L, 0L, 70d, 70d, 70d)
                ],
                "a job without a failure has a run time as any other");
    }

    [TestCase(JobExecutionStatisticsOrder.MostFailures)]
    [TestCase(JobExecutionStatisticsOrder.LongestTotalDuration)]
    public async Task JobsThatTieAreOrderedByGroupAndNameAndTheRankingStopsAtTake(JobExecutionStatisticsOrder order)
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        foreach ((string group, string name) in new[] { ("b", "a"), ("a", "c"), ("a", "b"), ("c", "a") })
        {
            await store.AddExecution(Timed(Start, name, 100, JobRunResult.Failed) with { JobGroup = group });
        }

        await store.AddExecution(Timed(Start, "z", 200, JobRunResult.Failed) with { JobGroup = "z" });
        await store.AddExecution(Timed(Start.AddSeconds(-1), "z", 200, JobRunResult.Failed) with { JobGroup = "z" });

        (await RankedKeys(store, Ranking() with { Order = order })).Should().Equal("z.z", "a.b", "a.c", "b.a", "c.a");
        (await RankedKeys(store, Ranking() with { Order = order, Take = 3 })).Should().Equal(["z.z", "a.b", "a.c"],
            "the first of the tied jobs make the last places");
        (await RankedKeys(store, Ranking() with { Order = order, Take = 1 })).Should().Equal("z.z");
    }

    /// <summary>Every filter narrows the ranking to the runs the statistics count with it.</summary>
    [Test]
    public async Task JobsAreRankedThroughTheStatisticsFilters()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await RecordStatisticsFixture(store);
        await store.AddExecution(Timed(NineOClock.AddMinutes(1), "fired", 5, JobRunResult.Succeeded) with
        {
            TriggerGroup = "nights",
            TriggerName = "midnight",
            FireInstanceId = "node-a-17"
        });

        Func<ExecutionStatisticsQuery, ExecutionStatisticsQuery>[] filters =
        [
            query => query,
            query => query with { Job = new JobKey("hourly", JobGroup) },
            query => query with { JobGroup = "other" },
            query => query with { JobGroup = JobGroup },
            query => query with { JobContains = "daily" },
            query => query with { TriggerContains = "midni" },
            query => query with { Trigger = new TriggerKey("midnight", "nights") },
            query => query with { FireInstanceId = "node-a-17" },
            query => query with { FiredFrom = NineOClock.AddHours(1), FiredBefore = Start },
            query => query with { Results = [JobRunResult.Failed, JobRunResult.Cancelled] },
            query => query with { SchedulerInstanceId = "node-b" },
            query => query with { FailedFinally = true },
            query => query with { FailedFinally = false }
        ];

        for (int i = 0; i < filters.Length; i++)
        {
            ExecutionStatisticsQuery counted = filters[i](new ExecutionStatisticsQuery { SchedulerName = SchedulerName });
            ExecutionStatistics statistics = await store.QueryExecutionStatistics(counted);
            JobExecutionStatistics ranking = await store.QueryJobExecutionStatistics(
                JobExecutionStatisticsQuery.Of(counted) with { Order = JobExecutionStatisticsOrder.LongestTotalDuration });

            long runs = statistics.Buckets.Sum(bucket => bucket.RunCount);
            runs.Should().BePositive("filter {0} matches something", i);
            ranking.Jobs.Sum(job => job.RunCount).Should().Be(runs, "filter {0} counts the same runs", i);
            ranking.Jobs.Sum(job => job.FailedCount).Should().Be(statistics.Buckets.Sum(bucket => bucket.FailedCount), "filter {0} counts the same failures", i);
            ranking.Jobs.Max(job => job.MaxDuration).Should().Be(statistics.Buckets.Max(bucket => bucket.MaxDuration), "filter {0} times the same runs", i);
        }

        (await RankedKeys(store, Ranking() with { JobGroup = "other", Order = JobExecutionStatisticsOrder.LongestTotalDuration })).Should().Equal("other.elsewhere");
    }

    [Test]
    public async Task ARankingOfNoRunsIsEmpty()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await RecordStatisticsFixture(store);

        foreach (JobExecutionStatisticsOrder order in Enum.GetValues<JobExecutionStatisticsOrder>())
        {
            (await RankedKeys(store, Ranking() with { Order = order, SchedulerName = "Nobody" })).Should().BeEmpty();
            (await RankedKeys(store, Ranking() with { Order = order, Results = [] })).Should().BeEmpty("an empty set of results counts nothing");
        }

        (await RankedKeys(store, Ranking() with { JobGroup = "other" })).Should().BeEmpty("its one run did not fail");
    }

    [Test]
    public async Task ATriggersBackfilledSlotsAreRankedWithItWhenAsked()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await AddBackfillNeighbours(store);

        JobExecutionStatisticsQuery query = Ranking() with
        {
            Trigger = new TriggerKey("t", "g"),
            Order = JobExecutionStatisticsOrder.LongestTotalDuration
        };

        (await store.QueryJobExecutionStatistics(query)).Jobs.Sum(job => job.RunCount).Should().Be(1);
        (await store.QueryJobExecutionStatistics(query with { IncludeBackfills = true })).Jobs.Sum(job => job.RunCount).Should().Be(3,
            "the trigger's own run and its two slots', as the statistics count them");
    }

    /// <summary>A row without a result, as a node before 4.4 wrote it, fails as its success flag says.</summary>
    [Test]
    public async Task ARowWithoutAResultIsRankedAsItsSucceededFlagSays()
    {
        IExecutionHistoryStore store = await CreateStore(_ => { });
        await store.AddExecution(Execution(Start, "legacy-ok"));
        await store.AddExecution(Execution(Start, "legacy-failed") with { Succeeded = false });

        (await store.QueryJobExecutionStatistics(Ranking())).Jobs.Should().ContainSingle().Which.Job.Name.Should().Be("legacy-failed");
    }

    private static JobExecutionStatisticsQuery Ranking() => new() { SchedulerName = SchedulerName };

    private static async Task<List<string>> RankedKeys(IExecutionHistoryStore store, JobExecutionStatisticsQuery query)
    {
        return (await store.QueryJobExecutionStatistics(query)).Jobs.Select(job => job.Job.ToString()).ToList();
    }
}
