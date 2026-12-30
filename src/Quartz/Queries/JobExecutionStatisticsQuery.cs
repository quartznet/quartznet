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

namespace Quartz;

/// <summary>
/// The jobs of a scheduler ranked by their runs, optionally narrowed as an <see cref="ExecutionStatisticsQuery" />
/// narrows what it counts.
/// </summary>
/// <remarks>
/// Every filter is <see cref="ExecutionStatisticsQuery" />'s and means what it means there, so a ranking beside a
/// chart is over the runs the chart counts.
/// </remarks>
/// <seealso cref="Extensibility.IExecutionHistoryStore.QueryJobExecutionStatistics" />
public sealed record JobExecutionStatisticsQuery
{
    /// <summary>
    /// How many jobs <see cref="Take" /> asks for when it is not set: 10.
    /// </summary>
    public const int DefaultTake = 10;

    /// <summary>
    /// The most jobs <see cref="Take" /> may ask for: 100.
    /// </summary>
    public const int MaximumTake = 100;

    /// <summary>
    /// The scheduler whose runs to count. Required: a store keeps every scheduler's rows together.
    /// </summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The node whose runs to count, or <see langword="null" /> for every node's.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Counts only the runs whose job key matches this, or every job's when null.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="ExecutionHistoryQuery" path="/remarks" />
    /// </remarks>
    public string? JobContains { get; init; }

    /// <summary>
    /// Counts only the runs whose trigger key matches this, or every trigger's when null.
    /// </summary>
    public string? TriggerContains { get; init; }

    /// <summary>
    /// Counts only the runs that failed for the last time (<see langword="true" />), or only the rest
    /// (<see langword="false" />). <see langword="null" />, the default, counts them all.
    /// </summary>
    /// <remarks>
    /// As <see cref="ExecutionHistoryQuery.FailedFinally" />.
    /// </remarks>
    public bool? FailedFinally { get; init; }

    /// <summary>
    /// Counts only the runs of this job, matched exactly, or every job's when null.
    /// </summary>
    public JobKey? Job { get; init; }

    /// <summary>
    /// Counts only the runs this trigger fired, matched exactly, or every trigger's when null.
    /// </summary>
    public TriggerKey? Trigger { get; init; }

    /// <summary>
    /// Whether <see cref="Trigger" /> also counts the runs of the slots backfilled for it. Ignored when
    /// <see cref="Trigger" /> is null.
    /// </summary>
    /// <remarks>
    /// As <see cref="ExecutionHistoryQuery.IncludeBackfills" />.
    /// </remarks>
    public bool IncludeBackfills { get; init; }

    /// <summary>
    /// Counts only the runs of this firing, matched exactly, or every firing's when null.
    /// </summary>
    public string? FireInstanceId { get; init; }

    /// <summary>
    /// Counts only the runs of the jobs in this group, matched exactly, or every group's when null.
    /// </summary>
    public string? JobGroup { get; init; }

    /// <summary>
    /// Counts only the runs that fired at or after this instant, or from the start of the history when null.
    /// </summary>
    public DateTimeOffset? FiredFrom { get; init; }

    /// <summary>
    /// Counts only the runs that fired before this instant, or up to now when null. Exclusive.
    /// </summary>
    public DateTimeOffset? FiredBefore { get; init; }

    /// <summary>
    /// Counts only the runs whose <see cref="ExecutionHistoryEntry.EffectiveResult" /> is one of these, or
    /// every result when null. An empty set counts nothing.
    /// </summary>
    public IReadOnlyCollection<JobRunResult>? Results { get; init; }

    /// <summary>
    /// What puts a job first. Defaults to <see cref="JobExecutionStatisticsOrder.MostFailures" />.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Not a defined order.</exception>
    public JobExecutionStatisticsOrder Order
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Not a defined order.");
            }

            field = value;
        }
    }

    /// <summary>
    /// How many jobs to answer with. Defaults to <see cref="DefaultTake" />; from one to <see cref="MaximumTake" />.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Less than one, or more than <see cref="MaximumTake" />.</exception>
    public int Take
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaximumTake);
            field = value;
        }
    } = DefaultTake;

    /// <summary>
    /// The jobs behind the runs <paramref name="filters" /> counts, ranked; its bucket size says nothing here.
    /// </summary>
    internal static JobExecutionStatisticsQuery Of(ExecutionStatisticsQuery filters) => new()
    {
        SchedulerName = filters.SchedulerName,
        SchedulerInstanceId = filters.SchedulerInstanceId,
        JobContains = filters.JobContains,
        TriggerContains = filters.TriggerContains,
        FailedFinally = filters.FailedFinally,
        Job = filters.Job,
        Trigger = filters.Trigger,
        IncludeBackfills = filters.IncludeBackfills,
        FireInstanceId = filters.FireInstanceId,
        JobGroup = filters.JobGroup,
        FiredFrom = filters.FiredFrom,
        FiredBefore = filters.FiredBefore,
        Results = filters.Results
    };

    /// <summary>
    /// The run statistics over the same runs, which is how every reader applies the filters: the two then narrow
    /// alike.
    /// </summary>
    internal ExecutionStatisticsQuery AsStatisticsQuery() => new()
    {
        SchedulerName = SchedulerName,
        SchedulerInstanceId = SchedulerInstanceId,
        JobContains = JobContains,
        TriggerContains = TriggerContains,
        FailedFinally = FailedFinally,
        Job = Job,
        Trigger = Trigger,
        IncludeBackfills = IncludeBackfills,
        FireInstanceId = FireInstanceId,
        JobGroup = JobGroup,
        FiredFrom = FiredFrom,
        FiredBefore = FiredBefore,
        Results = Results
    };
}
