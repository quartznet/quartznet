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
/// One execution that has finished, as the scheduler that ran it reported.
/// </summary>
/// <remarks>
/// <see cref="Duration" /> is a <see cref="TimeSpan" />, as every other duration Quartz reports is.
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
/// Whether the run counts as a success: <see cref="Result" /> is <see cref="JobRunResult.Succeeded" /> or
/// <see cref="JobRunResult.Skipped" />. On a row written before 4.4, whether the job completed without
/// throwing.
/// </param>
/// <param name="ExceptionMessage">
/// The message of what the job threw, or <see langword="null" /> when it did not throw. The scheduler's
/// recorder writes the job's own message, not that of the wrapper the scheduler reports it in.
/// </param>
public sealed record ExecutionHistoryEntry(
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
    /// the <c>n</c>-th retry under its <see cref="IJobExecutionContext.RetryPolicy" />.
    /// </summary>
    /// <remarks>
    /// A non-positional <c>init</c> property, so the record's constructor is unchanged and a store
    /// written against 4.1 still compiles. <c>0</c> for every execution no policy applies to, which is
    /// the default.
    /// </remarks>
    public int RetryAttempt { get; init; }

    /// <summary>
    /// Whether the trigger answered this failure with another attempt, so the occurrence was not
    /// finished when this row was written.
    /// </summary>
    /// <remarks>
    /// This is what tells a row that says "failed, and will be tried again" from one that says
    /// "failed, and that was the last word". A row with <see cref="Succeeded" /> false and this false
    /// is a <em>final</em> failure — which is what <see cref="ExecutionHistoryQuery.FailedFinally" /> selects
    /// and what the dashboard offers to run again.
    /// </remarks>
    public bool RetryScheduled { get; init; }

    /// <summary>
    /// What names this row among the scheduler's history, and what
    /// <see cref="Extensibility.IExecutionHistoryStore.GetExecution" /> reads it back by; or
    /// <see langword="null" /> on a row nothing has named.
    /// </summary>
    /// <remarks>
    /// The recorder names every row it writes, and the shipped stores name one that arrives without, so
    /// every row they return carries one. A store written against 4.2 may return rows without, and a
    /// reader then has no way to ask for one of them alone.
    /// </remarks>
    public string? EntryId { get; init; }

    /// <summary>
    /// The lines the job logged while it ran, oldest first, or <see langword="null" /> when nothing was
    /// captured.
    /// </summary>
    /// <remarks>
    /// Kept only for a scheduler that calls <c>UseExecutionLogCapture()</c>, bounded by
    /// <see cref="ExecutionLogCaptureOptions" />. A listing is entitled to leave it out — the persistent
    /// store and the HTTP API do, so that a page of history does not carry every row's log — and
    /// <see cref="Extensibility.IExecutionHistoryStore.GetExecution" /> always carries it.
    /// </remarks>
    public string? Log { get; init; }

    /// <summary>
    /// What the run achieved, or <see langword="null" /> on a row written before 4.4.
    /// </summary>
    /// <remarks>
    /// Read <see cref="EffectiveResult" />, which answers for the older rows too.
    /// </remarks>
    public JobRunResult? Result { get; init; }

    /// <summary>
    /// <see cref="Result" />, or on a row written before 4.4 what <see cref="Succeeded" /> implies:
    /// <see cref="JobRunResult.Succeeded" /> or <see cref="JobRunResult.Failed" />.
    /// </summary>
    /// <remarks>
    /// What every result filter, retention tier and status is decided by.
    /// </remarks>
    public JobRunResult EffectiveResult => Result ?? (Succeeded ? JobRunResult.Succeeded : JobRunResult.Failed);

    /// <summary>
    /// The job's own one line about the run, from <see cref="IJobRunReport.Summary" />, or
    /// <see langword="null" />. At most <see cref="JobRunReport.MaxSummaryLength" /> characters.
    /// </summary>
    public string? Summary { get; init; }

    /// <summary>
    /// What the run measured, from <see cref="IJobRunReport.Metrics" />, as one JSON object; or
    /// <see langword="null" /> when the job reported none, or more than
    /// <see cref="JobRunReport.MaxMetricsLength" /> characters of it.
    /// </summary>
    public string? MetricsJson { get; init; }

    /// <summary>
    /// The items the run reported through <see cref="JobRunReport.Items" />, failed ones first, as many as fit
    /// <see cref="JobRunReport.MaxItemsLength" />; or <see langword="null" /> when it reported none, on a row written
    /// before 4.10, and in a listing that leaves them out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Keys and messages are cut to <see cref="JobRunReport.MaxItemKeyLength" /> and
    /// <see cref="JobRunReport.MaxItemMessageLength" />. Within each result the job's order is kept: failed, then
    /// cancelled, skipped and succeeded. <see cref="ItemCount" /> above their count means some were left off.
    /// </para>
    /// <para>
    /// A listing is entitled to leave them out, as it leaves out <see cref="Log" />: the persistent store and the
    /// HTTP API do, and carry <see cref="ItemCount" /> and <see cref="FailedItemCount" /> instead.
    /// <see cref="Extensibility.IExecutionHistoryStore.GetExecution" /> carries them.
    /// </para>
    /// </remarks>
    public List<JobRunItem>? Items { get; init; }

    /// <summary>
    /// How many items the run reported, every one, listed in <see cref="Items" /> or not; or
    /// <see langword="null" /> when it reported none, or on a row written before 4.10.
    /// </summary>
    public int? ItemCount { get; init; }

    /// <summary>
    /// How many of the run's items failed, every one, listed in <see cref="Items" /> or not; or
    /// <see langword="null" /> as <see cref="ItemCount" /> is.
    /// </summary>
    /// <remarks>
    /// What <see cref="ExecutionHistoryQuery.HasFailedItems" /> selects on. Above zero on a row whose
    /// <see cref="Result" /> is <see cref="JobRunResult.Succeeded" /> when the job chose to count the run a success
    /// with failed items.
    /// </remarks>
    public int? FailedItemCount { get; init; }

    /// <summary>
    /// Whether the run was asked for with <see cref="IScheduler.TriggerJob" /> rather than fired by a
    /// schedule.
    /// </summary>
    /// <remarks>
    /// Read from <see cref="SchedulerConstants.ManualTrigger" /> on the firing trigger's
    /// <see cref="JobDataMap" />. <see langword="false" /> on a row written before 4.4.
    /// </remarks>
    public bool Manual { get; init; }

    /// <summary>
    /// When the run was due: the occurrence it serves, or <see langword="null" /> on a row written
    /// before 4.9.
    /// </summary>
    /// <remarks>
    /// The occurrence, not the attempt: a retry is due when its occurrence was, and a backfill when its
    /// slot was. The lateness is <see cref="StartDelay" />, measured from when the attempt itself was
    /// due, so the two are not fired-minus-due on a retry or a backfill.
    /// </remarks>
    public DateTimeOffset? DueTimeUtc { get; init; }

    /// <summary>
    /// How late the run's job started, as the run shell measured it: from when the attempt was due
    /// until the job was called, never below zero; or <see langword="null" /> on a row written before
    /// 4.9, or on one whose firing never ran through the run shell.
    /// </summary>
    /// <remarks>
    /// The same number <c>quartz.job.execution.start_delay</c> records, measured at the same point and
    /// from the same due time, so the history and the histogram agree.
    /// </remarks>
    public TimeSpan? StartDelay { get; init; }

    /// <summary>
    /// Why the run ran: on its trigger's schedule, because somebody asked for it, or as a backfill of a
    /// slot the schedule had; or <see langword="null" /> on a row written before 4.9.
    /// </summary>
    /// <remarks>
    /// Read from <see cref="JobExecutionContextOccurrenceExtensions.GetOccurrence" />, which is what
    /// tells a backfill from a scheduled run. <see cref="Manual" /> stays beside it, for compatibility.
    /// </remarks>
    public FiringOrigin? Origin { get; init; }

    /// <summary>
    /// Who asked for the run, from <see cref="FiringOccurrence.RequestedBy" />: a user name or an application's
    /// own audit entry id, cut to <see cref="TriggerJobOptions.MaxRequestedByLength" />. <see langword="null" />
    /// on a scheduled run, on a manual or backfill run nobody named, and on a row written before 4.10.
    /// </summary>
    /// <remarks>
    /// Opaque to Quartz. The HTTP API, MCP and the dashboard record their caller here when a run is asked for
    /// through them; an application names whoever it likes with <see cref="TriggerJobOptions.RequestedBy" />.
    /// </remarks>
    public string? RequestedBy { get; init; }

    /// <summary>
    /// The full name of the type of what the job threw, or <see langword="null" /> when it did not
    /// throw, or on a row written before 4.9.
    /// </summary>
    /// <remarks>
    /// The type alone, never the stack trace: every <c>View</c> role reads the history. What groups
    /// failures by cause, where <see cref="ExceptionMessage" /> alone cannot tell a
    /// <c>TimeoutException</c> from an <c>HttpRequestException</c> that says a similar thing.
    /// </remarks>
    public string? ExceptionType { get; init; }

    /// <summary>
    /// The firing's <see cref="IJobExecutionContext.FireInstanceId" />, which links the row to the
    /// firing's span and log scope; or <see langword="null" /> on a row written before 4.4.
    /// </summary>
    /// <remarks>
    /// Not a key: a fire instance id is unique among the firings in flight, and may repeat after a
    /// restart.
    /// </remarks>
    public string? FireInstanceId { get; init; }

    /// <summary>
    /// The input the run was given — the string the scheduler stored under
    /// <see cref="SchedulerConstants.JobInput" /> — or <see langword="null" /> when none was recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Recorded only with <see cref="ExecutionHistoryOptions.RecordInput" />, because a job's input can
    /// hold secrets, and only up to <see cref="ExecutionHistoryOptions.MaxInputBytes" />. Passing it back
    /// under <see cref="SchedulerConstants.JobInput" /> to <see cref="IScheduler.TriggerJob" /> runs the job
    /// with what it had, which is what the dashboard's <em>Run again</em> does.
    /// </para>
    /// <para>
    /// A listing is entitled to leave it out, as it leaves out <see cref="Log" />, and
    /// <see cref="Extensibility.IExecutionHistoryStore.GetExecution" /> always carries it.
    /// </para>
    /// </remarks>
    public string? Input { get; init; }

    /// <summary>
    /// Whether the run had an input over <see cref="ExecutionHistoryOptions.MaxInputBytes" />, which was
    /// then not recorded at all.
    /// </summary>
    /// <remarks>
    /// Nothing rather than a cut input, because a cut payload is a different input: run again with it, a
    /// job would do something it was never asked to.
    /// </remarks>
    public bool InputTooLarge { get; init; }
}
