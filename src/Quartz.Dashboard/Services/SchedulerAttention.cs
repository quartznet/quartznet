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

namespace Quartz.Dashboard.Services;

/// <summary>
/// What needs attention in one scheduler: its overdue triggers, and its jobs.
/// </summary>
/// <param name="OverdueCutoff">A waiting trigger due before this is overdue.</param>
/// <param name="Overdue">How many waiting triggers are overdue, or <see langword="null" /> when the source cannot say.</param>
/// <param name="Health">The jobs needing attention, or <see langword="null" /> when the source cannot say.</param>
/// <param name="Failing">
/// The failing jobs, read where <paramref name="Health" /> could not be, or <see langword="null" /> when it was or the
/// source cannot say either.
/// </param>
internal sealed record SchedulerAttention(
    DateTimeOffset OverdueCutoff,
    int? Overdue,
    List<JobHealth>? Health,
    PagedResult<JobRunStatus>? Failing)
{
    /// <summary>How many jobs need attention, or are failing; <see langword="null" /> when the source cannot say.</summary>
    public int? Jobs => Health?.Count ?? Failing?.TotalCount ?? Failing?.Items.Count;

    /// <summary>The overdue count and the jobs needing attention: one read each, and one more for a source that cannot say.</summary>
    public static async Task<SchedulerAttention> Read(
        IQuartzApiClient api,
        string schedulerKey,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset cutoff = now - TriggerDiagnosis.OverdueAfter;

        int? overdue;
        try
        {
            // "Due" is a waiting trigger past its fire time, as the due-backlog gauges of #4401 count it, here
            // by more than the cutoff. Take = 0 counts without listing.
            PagedResult<TriggerHeaderDto> late = await api.QueryTriggers(
                schedulerKey,
                new DashboardTriggerQuery { State = TriggerState.Normal, NextFireTimeBefore = cutoff, Take = 0 },
                cancellationToken).ConfigureAwait(true);
            overdue = late.TotalCount ?? late.Items.Count;
        }
        catch (NotSupportedException)
        {
            // A host older than 4.3 cannot filter on the next fire time.
            overdue = null;
        }

        List<JobHealth>? health;
        try
        {
            health = await api.GetJobHealth(schedulerKey, new JobHealthQuery(), cancellationToken).ConfigureAwait(true);
        }
        catch (NotSupportedException)
        {
            // A host older than 4.10, a client of your own, or a history that keeps no per-job status: the failing
            // jobs are read the 4.9 way, which says whether the history can answer at all.
            health = null;
        }

        PagedResult<JobRunStatus>? failing = null;
        if (health is null)
        {
            try
            {
                failing = await api.QueryJobRunStatuses(
                    new JobRunStatusQuery { SchedulerName = schedulerKey, Failing = true, IncludeTotalCount = true },
                    cancellationToken).ConfigureAwait(true);
            }
            catch (NotSupportedException)
            {
                // A history that keeps no per-job status: the part is left out.
            }
        }

        return new SchedulerAttention(cutoff, overdue, health, failing);
    }
}
