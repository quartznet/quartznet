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

    /// <inheritdoc cref="ExecutionStatisticsQuery.SchedulerName" />
    public required string SchedulerName { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.SchedulerInstanceId" />
    public string? SchedulerInstanceId { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.JobContains" />
    public string? JobContains { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.TriggerContains" />
    public string? TriggerContains { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.FailedFinally" />
    public bool? FailedFinally { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.Job" />
    public JobKey? Job { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.Trigger" />
    public TriggerKey? Trigger { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.IncludeBackfills" />
    public bool IncludeBackfills { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.FireInstanceId" />
    public string? FireInstanceId { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.JobGroup" />
    public string? JobGroup { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.FiredFrom" />
    public DateTimeOffset? FiredFrom { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.FiredBefore" />
    public DateTimeOffset? FiredBefore { get; init; }

    /// <inheritdoc cref="ExecutionStatisticsQuery.Results" />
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
