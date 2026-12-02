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
/// One page of the execution history of a scheduler, optionally narrowed by node, job, trigger, firing,
/// fire time and result.
/// </summary>
/// <remarks>
/// A <c>Contains</c> filter matches a key's group, its name, or the two joined as <c>group.name</c>,
/// case-insensitively — the same reading the dashboard's history search has always had. Results are
/// newest first, which is the one ordering a history page is read in.
/// </remarks>
public sealed record ExecutionHistoryQuery : PagedQuery
{
    /// <summary>
    /// The scheduler whose history to list. Required: a store keeps every scheduler's rows together.
    /// </summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The node whose executions to list, or <see langword="null" /> for every node's.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Lists only the executions whose job key matches this, or every job's when null.
    /// </summary>
    public string? JobContains { get; init; }

    /// <summary>
    /// Lists only the executions whose trigger key matches this, or every trigger's when null.
    /// </summary>
    public string? TriggerContains { get; init; }

    /// <summary>
    /// Narrows the page to the executions that failed for the last time, or to everything else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="true" /> lists the rows where the job failed and the trigger did <em>not</em>
    /// answer with another attempt — <c>!Succeeded &amp;&amp; !RetryScheduled</c>, the occurrence's last
    /// word. <see langword="false" /> lists every other row: the successes, and the failures that are
    /// going to be tried again. <see langword="null" />, the default, lists them all.
    /// </para>
    /// <para>
    /// "Failed for the last time" is the question an operator opens a history page with, and it cannot
    /// be asked with <c>Succeeded</c> alone: a job under a retry policy writes a failed row per
    /// attempt, so filtering on failure shows the same occurrence three times over.
    /// </para>
    /// </remarks>
    public bool? FailedFinally { get; init; }

    /// <summary>
    /// Lists only the executions of this job, matched exactly, or every job's when null.
    /// </summary>
    public JobKey? Job { get; init; }

    /// <summary>
    /// Lists only the executions this trigger fired, matched exactly, or every trigger's when null.
    /// </summary>
    public TriggerKey? Trigger { get; init; }

    /// <summary>
    /// Whether <see cref="Trigger" /> also lists the executions of the slots backfilled for it. Ignored when
    /// <see cref="Trigger" /> is null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A backfill schedules each slot as a trigger of its own: group
    /// <see cref="SchedulerConstants.BackfillGroupPrefix" /> and the trigger's group, name the trigger's name,
    /// <c>@</c> and the slot. <see cref="Trigger" />, matched exactly, never lists those, where
    /// <see cref="Job" /> does, because a slot fires the same job.
    /// </para>
    /// <para>
    /// Matched on the key, so a row written before 4.9 is listed too. The slot is after the last <c>@</c>:
    /// a backfill of <c>a@b</c> is a slot of <c>a@b</c>, never of <c>a</c>. <see cref="Origin" /> narrows the
    /// rows written from 4.9 back to the trigger's own runs, or to the backfills alone.
    /// </para>
    /// </remarks>
    public bool IncludeBackfills { get; init; }

    /// <summary>
    /// Lists only the executions of this firing, matched exactly, or every firing's when null.
    /// </summary>
    /// <remarks>
    /// The id <see cref="IJobExecutionContext.FireInstanceId" /> carries, which a job listener,
    /// <see cref="IJobListener.JobProgressChanged" /> and <see cref="FireInstance" /> hand out, so a caller
    /// holding one can read that firing's outcome once it has run.
    /// </remarks>
    public string? FireInstanceId { get; init; }

    /// <summary>
    /// Lists only the executions that fired at or after this instant, or from the start when null.
    /// </summary>
    public DateTimeOffset? FiredFrom { get; init; }

    /// <summary>
    /// Lists only the executions that fired before this instant, or up to now when null.
    /// </summary>
    /// <remarks>
    /// Exclusive, so two windows that meet at an instant list each execution once.
    /// </remarks>
    public DateTimeOffset? FiredBefore { get; init; }

    /// <summary>
    /// Lists only the executions whose <see cref="ExecutionHistoryEntry.EffectiveResult" /> is one of
    /// these, or every result when null. An empty set lists nothing.
    /// </summary>
    /// <remarks>
    /// Matched against the effective result, so a row written before 4.4 is found by
    /// <see cref="JobRunResult.Succeeded" /> or <see cref="JobRunResult.Failed" />.
    /// </remarks>
    public IReadOnlyCollection<JobRunResult>? Results { get; init; }

    /// <summary>
    /// Lists only the executions that ran for this reason, or every origin when null. A row written
    /// before 4.9 carries no origin, and no origin lists it.
    /// </summary>
    public FiringOrigin? Origin { get; init; }

    /// <summary>
    /// Lists only the executions that failed with this exception type, matched exactly by its full name,
    /// or every failure when null. A row written before 4.9 carries no type, and no type lists it.
    /// </summary>
    public string? ExceptionType { get; init; }

    /// <summary>
    /// Lists only the executions with at least one failed item (<see langword="true" />), only the others
    /// (<see langword="false" />), or all of them (<see langword="null" />, the default).
    /// </summary>
    /// <remarks>
    /// Matched on <see cref="ExecutionHistoryEntry.FailedItemCount" />, whatever the row's result: a run the job
    /// counted a success with failed items is listed by <see langword="true" />. A row with no items, and a row written
    /// before 4.10, is listed by <see langword="false" />. A history store of an application's own may ignore it.
    /// </remarks>
    public bool? HasFailedItems { get; init; }
}
