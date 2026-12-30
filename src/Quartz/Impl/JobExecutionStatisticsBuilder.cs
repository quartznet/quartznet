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

namespace Quartz.Impl;

/// <summary>
/// Counts and times execution rows per job and ranks the jobs, for a store that holds the rows in memory and for
/// the default <c>QueryJobExecutionStatistics</c>, which reads them through <c>QueryExecutions</c>.
/// </summary>
internal sealed class JobExecutionStatisticsBuilder
{
    private readonly Dictionary<(string Group, string Name), Tally> jobs = [];

    /// <summary>Counts one run for its job.</summary>
    public void Add(ExecutionHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        (string, string) job = (entry.JobGroup, entry.JobName);
        if (!jobs.TryGetValue(job, out Tally? tally))
        {
            tally = new Tally();
            jobs.Add(job, tally);
        }

        tally.Runs++;
        tally.TotalTicks += entry.Duration.Ticks;
        tally.MaxTicks = Math.Max(tally.MaxTicks, entry.Duration.Ticks);
        if (ExecutionStatisticsBuilder.ResultOf(entry) == JobRunResult.Failed)
        {
            tally.Failed++;
        }
    }

    /// <summary>The first jobs of the ranking <paramref name="query" /> asks for.</summary>
    /// <param name="query">The order, and how many jobs.</param>
    /// <param name="truncated">Whether the rows counted were not every row the query matched.</param>
    public JobExecutionStatistics Build(JobExecutionStatisticsQuery query, bool truncated)
    {
        List<JobExecutionStatisticsEntry> ranked = [];
        foreach (((string group, string name), Tally tally) in jobs)
        {
            if (query.Order == JobExecutionStatisticsOrder.MostFailures && tally.Failed == 0)
            {
                continue;
            }

            ranked.Add(new JobExecutionStatisticsEntry(new JobKey(name, group))
            {
                RunCount = tally.Runs,
                FailedCount = tally.Failed,
                TotalDuration = TimeSpan.FromTicks(tally.TotalTicks),
                MaxDuration = TimeSpan.FromTicks(tally.MaxTicks)
            });
        }

        Sort(ranked, query.Order);
        if (ranked.Count > query.Take)
        {
            ranked.RemoveRange(query.Take, ranked.Count - query.Take);
        }

        return new JobExecutionStatistics { Jobs = ranked, Truncated = truncated };
    }

    /// <summary>
    /// Ranks <paramref name="jobs" />: by <paramref name="order" />, the most first, then by group and name, ordinally.
    /// </summary>
    internal static void Sort(List<JobExecutionStatisticsEntry> jobs, JobExecutionStatisticsOrder order)
    {
        jobs.Sort((left, right) =>
        {
            int byFigure = order == JobExecutionStatisticsOrder.LongestTotalDuration
                ? right.TotalDuration.CompareTo(left.TotalDuration)
                : right.FailedCount.CompareTo(left.FailedCount);
            if (byFigure != 0)
            {
                return byFigure;
            }

            int byGroup = string.CompareOrdinal(left.Job.Group, right.Job.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(left.Job.Name, right.Job.Name);
        });
    }

    private sealed class Tally
    {
        public long Runs { get; set; }

        public long Failed { get; set; }

        public long TotalTicks { get; set; }

        public long MaxTicks { get; set; }
    }
}
