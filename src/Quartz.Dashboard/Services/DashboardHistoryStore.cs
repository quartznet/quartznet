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

/// <remarks>
/// <see cref="Duration" /> is a <see cref="TimeSpan" />, as every other duration the dashboard shows
/// is; it used to be a count of whole milliseconds, which lost every execution shorter than one.
/// </remarks>
/// <param name="SchedulerName">The scheduler the execution belongs to.</param>
/// <param name="SchedulerInstanceId">
/// The node that ran it. Every node of a cluster keeps its own history of its own executions, so
/// without this a row cannot say which machine it came from — and a store shared across the cluster
/// cannot say it either.
/// </param>
/// <param name="JobGroup">The group of the job that ran.</param>
/// <param name="JobName">The name of the job that ran.</param>
/// <param name="TriggerGroup">The group of the trigger that fired it.</param>
/// <param name="TriggerName">The name of the trigger that fired it.</param>
/// <param name="FiredAtUtc">When the execution fired.</param>
/// <param name="Duration">How long the job took.</param>
/// <param name="Succeeded">
/// Whether the run counts as a success: its result is <see cref="JobRunResult.Succeeded" /> or
/// <see cref="JobRunResult.Skipped" />. On a row written before 4.4, whether the job completed without
/// throwing.
/// </param>
/// <param name="ExceptionMessage">What it threw, or <see langword="null" /> when it did not throw.</param>
public sealed record DashboardHistoryEntry(
    string SchedulerName,
    string SchedulerInstanceId,
    string JobGroup,
    string JobName,
    string TriggerGroup,
    string TriggerName,
    DateTimeOffset FiredAtUtc,
    TimeSpan Duration,
    bool Succeeded,
    string? ExceptionMessage)
{
    /// <summary>
    /// Which attempt at the occurrence this execution was: <c>0</c> on the regular fire, <c>n</c> on
    /// the <c>n</c>-th retry under its retry policy: the trigger's, the job type's or the scheduler's default.
    /// </summary>
    /// <remarks>
    /// Non-positional <c>init</c> properties, so the record's constructor is unchanged and a store an
    /// application wrote against 4.0 or 4.1 still compiles. Both are <c>0</c> and
    /// <see langword="false" /> for an execution with no retry policy behind it, which is the default.
    /// </remarks>
    public int RetryAttempt { get; init; }

    /// <summary>
    /// Whether the trigger answered this failure with another attempt, so the occurrence was not
    /// finished when this row was written.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="RetryAttempt" path="/remarks" />
    /// <para>
    /// A row that did not succeed and has this <see langword="false" /> is a final failure, which is
    /// what the history page labels "Failed" rather than "Failed (retrying)" and what it offers to run
    /// again.
    /// </para>
    /// </remarks>
    public bool RetryScheduled { get; init; }

    /// <summary>
    /// What names this row, which the execution-detail page reads it back by; <see langword="null" /> on
    /// a row nothing named, which the history page then shows without a link.
    /// </summary>
    /// <remarks>
    /// <see cref="ExecutionHistoryEntry.EntryId" />, carried over — a non-positional <c>init</c> property,
    /// as <see cref="Log" /> is.
    /// </remarks>
    public string? EntryId { get; init; }

    /// <summary>
    /// The lines the job logged, or <see langword="null" /> when nothing was captured. Read by
    /// <see cref="IQuartzApiClient.GetExecution" />; a listing may leave it out.
    /// </summary>
    public string? Log { get; init; }

    // The six members added in 4.4 are ExecutionHistoryEntry's, carried over, and read the same: each
    // inherits its documentation from there. Non-positional init properties, so the record's
    // constructor is unchanged. Where the run came from first, then what it reported, then its result.

    /// <inheritdoc cref="ExecutionHistoryEntry.FireInstanceId" />
    public string? FireInstanceId { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.Manual" />
    public bool Manual { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.MetricsJson" />
    public string? MetricsJson { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.Summary" />
    public string? Summary { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.Result" />
    public JobRunResult? Result { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.EffectiveResult" />
    public JobRunResult EffectiveResult => Result ?? (Succeeded ? JobRunResult.Succeeded : JobRunResult.Failed);

    /// <summary>
    /// The input the run was given, or <see langword="null" /> when none was recorded. Read by
    /// <see cref="IQuartzApiClient.GetExecution" />; a listing may leave it out, as it may <see cref="Log" />.
    /// </summary>
    /// <remarks>
    /// <see cref="ExecutionHistoryEntry.Input" />, carried over, and what the history page's <em>Run again</em>
    /// passes back to <see cref="IQuartzApiClient.TriggerJob" />. A non-positional <c>init</c> property,
    /// added in 4.4.
    /// </remarks>
    public string? Input { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.InputTooLarge" />
    public bool InputTooLarge { get; init; }

    // The four members added in 4.9 are ExecutionHistoryEntry's, carried over, and read the same: each
    // inherits its documentation from there. Non-positional init properties, so the record's
    // constructor is unchanged. When the run was due, how late it started, why it ran, and what type
    // of exception it threw.

    /// <inheritdoc cref="ExecutionHistoryEntry.DueTimeUtc" />
    public DateTimeOffset? DueTimeUtc { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.StartDelay" />
    public TimeSpan? StartDelay { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.Origin" />
    public FiringOrigin? Origin { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.ExceptionType" />
    public string? ExceptionType { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.RequestedBy" />
    /// <remarks>Added in 4.10, non-positional like the 4.9 members above (#4504).</remarks>
    public string? RequestedBy { get; init; }

    // The three members added for a run's items in 4.10 are ExecutionHistoryEntry's, carried over, and read the same
    // (#4520): the items on the read of one execution, their counts on every row.

    /// <inheritdoc cref="ExecutionHistoryEntry.Items" />
    public List<JobRunItem>? Items { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.ItemCount" />
    public int? ItemCount { get; init; }

    /// <inheritdoc cref="ExecutionHistoryEntry.FailedItemCount" />
    public int? FailedItemCount { get; init; }
}

/// <summary>
/// One trigger that missed its scheduled firing, as the scheduler reported it.
/// </summary>
/// <remarks>
/// A misfire is not an execution — nothing ran — so it is recorded beside the executions rather than
/// among them, under the same bounds.
/// </remarks>
/// <param name="SchedulerName">The scheduler the trigger belongs to.</param>
/// <param name="SchedulerInstanceId">The node that noticed the misfire.</param>
/// <param name="TriggerGroup">The group of the trigger that missed its firing.</param>
/// <param name="TriggerName">The name of the trigger that missed its firing.</param>
/// <param name="JobKey">
/// The job the trigger points at, or <see langword="null" /> when the trigger names none.
/// </param>
/// <param name="MisfiredAtUtc">When the misfire was noticed, on the scheduler's clock.</param>
/// <param name="ScheduledFireTimeUtc">
/// The firing that was missed, or <see langword="null" /> when the trigger had no next firing left to
/// name. The scheduler reports a misfire before it applies the trigger's misfire instruction, so this
/// is the time the trigger was still due at.
/// </param>
public sealed record DashboardMisfireEntry(
    string SchedulerName,
    string SchedulerInstanceId,
    string TriggerGroup,
    string TriggerName,
    JobKeyDto? JobKey,
    DateTimeOffset MisfiredAtUtc,
    DateTimeOffset? ScheduledFireTimeUtc)
{
    /// <summary>
    /// Why the firing did not happen: a misfire, a firing the trigger's overlap policy skipped, or one a
    /// trigger listener vetoed.
    /// </summary>
    public MisfireReason Reason { get; init; }
}

/// <summary>
/// Where the dashboard's execution history and misfire feed live.
/// </summary>
/// <remarks>
/// <para>
/// The dashboard's 4.0 seam, and it still works: register one of your own before
/// <c>AddQuartzDashboard()</c> and the recorder's rows are written into it, the dashboard's pages read
/// out of it, and the HTTP API's history routes answer out of it. What it is now is one side of a pair —
/// <see cref="Extensibility.IExecutionHistoryStore" /> is where Quartz itself keeps history, an adapter
/// joins the two, and a new implementation is better written against that one, which no surface but the
/// dashboard's depends on.
/// </para>
/// <para>
/// Both feeds carry the node that produced each row, which is what makes an implementation shared by a
/// whole cluster readable.
/// </para>
/// <para>
/// Two feeds, one verb each way: an execution and a misfire are both written with <c>Add*</c> and both
/// read with <c>Query*</c>, and the paged reads are named as <see cref="IQuartzApiClient" />'s are.
/// </para>
/// </remarks>
public interface IDashboardHistoryStore
{
    /// <summary>
    /// Records one execution, which the history page then reads back.
    /// </summary>
    ValueTask AddExecution(DashboardHistoryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of the recorded executions, newest first.
    /// </summary>
    ValueTask<PagedResult<DashboardHistoryEntry>> QueryExecutions(DashboardHistoryQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records one misfire, which the misfires page and the overview's tile then read back.
    /// </summary>
    ValueTask AddMisfire(DashboardMisfireEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of the recorded misfires, newest first.
    /// </summary>
    ValueTask<PagedResult<DashboardMisfireEntry>> QueryMisfires(DashboardMisfireQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many misfires the scheduler has recorded since <paramref name="since" />.
    /// </summary>
    /// <remarks>
    /// A count rather than a page, because a summary asks "how bad is it right now" and a store that
    /// keeps history in a database can answer that with one <c>COUNT(*)</c> instead of loading rows it
    /// would throw away.
    /// </remarks>
    ValueTask<int> CountMisfires(string schedulerName, DateTimeOffset since, CancellationToken cancellationToken = default);
}
