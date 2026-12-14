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

using System.Globalization;
using System.Text;

using Quartz.Util;

namespace Quartz.Impl;

/// <summary>
/// What a finished firing's history row says it achieved.
/// </summary>
/// <param name="Result">The result, decided by <see cref="JobRunClassifier.Classify" />.</param>
/// <param name="Summary">
/// The summary to record, uncut: the job's own, after a tally of its failed items when any failed
/// (<see cref="JobRunClassifier.SummaryOf" />).
/// </param>
/// <param name="Metrics">The job's own metrics, unwritten.</param>
/// <param name="Items">
/// The job's own items, uncut and in its order, or <see langword="null" /> when it reported none or reading them threw.
/// </param>
/// <param name="ItemsUnreadable">
/// What reading the job's items threw, which cost the run its items, or <see langword="null" />.
/// </param>
internal readonly record struct JobRunClassification(
    JobRunResult Result,
    string? Summary,
    IReadOnlyDictionary<string, object?>? Metrics,
    IReadOnlyList<JobRunItem>? Items,
    Exception? ItemsUnreadable = null);

/// <summary>
/// Decides a finished firing's <see cref="JobRunResult" />.
/// </summary>
internal static class JobRunClassifier
{
    /// <summary>
    /// The first of these that holds: the firing was cancelled; the job threw; the job set an
    /// <see cref="IJobRunReport" /> as <see cref="IJobExecutionContext.Result" />, which answers; otherwise
    /// it succeeded.
    /// </summary>
    /// <remarks>
    /// The report's summary, metrics and items are kept whichever rule decided. Any other
    /// <see cref="IJobExecutionContext.Result" /> is ignored — <c>NativeJob</c> keeps an exit code there.
    /// </remarks>
    /// <param name="context">The firing, settled by the run shell.</param>
    /// <param name="jobException">
    /// What the job threw, the run shell's wrapper of a failure the job reported, or <see langword="null" />.
    /// </param>
    internal static JobRunClassification Classify(IJobExecutionContext context, JobExecutionException? jobException)
    {
        IJobRunReport? report = context.Result as IJobRunReport;
        IReadOnlyList<JobRunItem>? items = ItemsOf(report, out Exception? itemsUnreadable);
        string? summary = TalliedSummary(report?.Summary, items);

        // Cancelled like any cancellation, and told apart by its summary rather than by a result of its
        // own: the occurrence has not ended, a recovery trigger will run it again (#4014).
        if (context is JobExecutionContextImpl { HandedBack: true })
        {
            summary = summary is null ? HandedBackSummary : HandedBackSummary + " " + summary;
        }

        return new JobRunClassification(ResultOf(context.Outcome, report, jobException), summary, report?.Metrics, items, itemsUnreadable);
    }

    /// <summary>
    /// The summary a run records, and its listeners and span are handed for a reported failure: the report's own,
    /// after a tally of the items that failed when any did, <c>1 of 20 items failed: acme. nightly</c>.
    /// </summary>
    /// <remarks>
    /// The tally comes first, so it survives the cut to <see cref="JobRunReport.MaxSummaryLength" />, and it is how
    /// the failed items reach every reader of the summary: <see cref="JobRunStatus.LastFailureMessage" />, the health
    /// reason, MCP and a 4.9 node or dashboard. It names at most three keys, each cut to
    /// <see cref="JobRunReport.MaxItemKeyLength" />.
    /// </remarks>
    /// <param name="report">The job's report, or <see langword="null" />.</param>
    internal static string? SummaryOf(IJobRunReport? report) => TalliedSummary(report?.Summary, ItemsOf(report));

    /// <summary>
    /// The summary <see cref="SummaryOf(IJobRunReport?)" /> says, from items already read by <see cref="ItemsOf(IJobRunReport?)" />,
    /// so a history row's tally counts the items the row keeps.
    /// </summary>
    private static string? TalliedSummary(string? summary, IReadOnlyList<JobRunItem>? items)
    {
        if (items is not { Count: > 0 } || TallyOf(items) is not { } tally)
        {
            return summary;
        }

        return string.IsNullOrWhiteSpace(summary) ? tally : tally + " " + summary;
    }

    /// <summary>
    /// The report's <see cref="IJobRunReport.Items" /> as every reader takes them: a list nothing changes and that
    /// holds no <see langword="null" />, or <see langword="null" /> when there are none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="JobRunReport" /> already keeps such a copy, so its list is taken as it is. A report of another
    /// class is read once, into a copy, with a <see langword="null" /> item left out.
    /// </para>
    /// <para>
    /// Never throws: that report's code runs here, after the job has returned, and a getter that throws, or a list
    /// the job goes on changing from a task it left running, costs the run its items and nothing else, as a
    /// metric whose text throws costs it its metrics.
    /// </para>
    /// </remarks>
    /// <param name="report">The job's report, or <see langword="null" />.</param>
    internal static IReadOnlyList<JobRunItem>? ItemsOf(IJobRunReport? report) => ItemsOf(report, out _);

    /// <summary>
    /// The items <see cref="ItemsOf(IJobRunReport?)" /> says, and what reading them threw, if anything did: the
    /// history row's builder logs that, once per run, as event <c>1063</c>.
    /// </summary>
    /// <param name="report">The job's report, or <see langword="null" />.</param>
    /// <param name="unreadable">What reading the items threw, or <see langword="null" />.</param>
    private static IReadOnlyList<JobRunItem>? ItemsOf(IJobRunReport? report, out Exception? unreadable)
    {
        unreadable = null;
        if (report is null or JobRunReport)
        {
            // JobRunReport's list is already a copy that holds no null.
            return report?.Items;
        }

        try
        {
            if (report.Items is not { } items)
            {
                return null;
            }

            List<JobRunItem> copy = new(Math.Min(items.Count, 64));
            foreach (JobRunItem? item in items)
            {
                if (item is not null)
                {
                    copy.Add(item);
                }
            }

            return copy;
        }
        catch (Exception e)
        {
            unreadable = e;
            return null;
        }
    }

    /// <summary>
    /// <c>{f} of {n} items failed: {k1}, {k2}, {k3} and {m} more.</c>, or <see langword="null" /> when no item failed.
    /// </summary>
    private static string? TallyOf(IReadOnlyList<JobRunItem> items)
    {
        const int Named = 3;

        int failed = 0;
        string[] keys = new string[Named];
        foreach (JobRunItem item in items)
        {
            if (item.Result == JobRunResult.Failed)
            {
                if (failed < Named)
                {
                    keys[failed] = TextCut.ToFit(item.Key, JobRunReport.MaxItemKeyLength)!;
                }

                failed++;
            }
        }

        if (failed == 0)
        {
            return null;
        }

        StringBuilder tally = new();
        tally.Append(CultureInfo.InvariantCulture, $"{failed} of {items.Count} {(items.Count == 1 ? "item" : "items")} failed: ");

        int named = Math.Min(failed, Named);
        for (int i = 0; i < named; i++)
        {
            if (i > 0)
            {
                // "a and b", "a, b and c", and with more failed than named "a, b, c and 2 more".
                tally.Append(i == named - 1 && failed == named ? " and " : ", ");
            }

            tally.Append(keys[i]);
        }

        if (failed > named)
        {
            tally.Append(CultureInfo.InvariantCulture, $" and {failed - named} more");
        }

        return tally.Append('.').ToString();
    }

    /// <summary>
    /// The summary of a firing the scheduler's shutdown cancelled and handed back for recovery, ahead of
    /// any summary the job set itself.
    /// </summary>
    internal const string HandedBackSummary = "Handed back for recovery: the scheduler shut down while it ran.";

    /// <summary>
    /// The result alone, by the rule <see cref="Classify" /> states, for a caller that has the firing's
    /// outcome before the run shell has settled it on the context.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The duration histogram is recorded before the completion notifications, and so before
    /// <see cref="IJobExecutionContext.Outcome" /> is written; the run shell hands it the outcome it is
    /// about to settle, and the histogram's <c>quartz.job.result</c> is then the history row's result.
    /// </para>
    /// <para>
    /// A failure the job reported reaches here with its wrapper as <paramref name="jobException" />, and the
    /// outcome <see cref="ExecutionOutcome.Failed" />, so it is <see cref="JobRunResult.Failed" /> either way.
    /// </para>
    /// </remarks>
    /// <param name="outcome">How the firing ended.</param>
    /// <param name="report">The job's <see cref="IJobRunReport" />, or <see langword="null" />.</param>
    /// <param name="jobException">
    /// What the job threw, the run shell's wrapper of a failure the job reported, or <see langword="null" />.
    /// </param>
    internal static JobRunResult ResultOf(ExecutionOutcome outcome, IJobRunReport? report, Exception? jobException)
    {
        return ResultOf(outcome == ExecutionOutcome.Cancelled, report, jobException);
    }

    /// <summary>
    /// The result by the rule <see cref="Classify" /> states, for the run shell, which knows whether the firing
    /// was cancelled and what the job threw before there is an outcome: the outcome is
    /// <see cref="OutcomeOf" /> this result.
    /// </summary>
    /// <param name="cancelled">Whether the job stopped because its firing was cancelled.</param>
    /// <param name="report">The job's <see cref="IJobRunReport" />, or <see langword="null" />.</param>
    /// <param name="jobException">
    /// What the job threw, the run shell's wrapper of a failure the job reported, or <see langword="null" />:
    /// either is <see cref="JobRunResult.Failed" />.
    /// </param>
    internal static JobRunResult ResultOf(bool cancelled, IJobRunReport? report, Exception? jobException)
    {
        if (cancelled)
        {
            return JobRunResult.Cancelled;
        }

        if (jobException is not null)
        {
            return JobRunResult.Failed;
        }

        return report?.Result ?? JobRunResult.Succeeded;
    }

    /// <summary>
    /// The outcome of a run that ended with <paramref name="result" />: what the run shell settles a firing with,
    /// and what a wait reads back from a history row, by one rule (#4503).
    /// </summary>
    /// <remarks>
    /// <see cref="JobRunResult.Failed" /> is <see cref="ExecutionOutcome.Failed" /> whether the job threw or
    /// reported it, and <see cref="JobRunResult.Cancelled" /> is <see cref="ExecutionOutcome.Cancelled" />.
    /// <see cref="JobRunResult.Succeeded" />, <see cref="JobRunResult.Skipped" /> and a value outside the enum
    /// are <see cref="ExecutionOutcome.Succeeded" />.
    /// </remarks>
    internal static ExecutionOutcome OutcomeOf(JobRunResult result) => result switch
    {
        JobRunResult.Failed => ExecutionOutcome.Failed,
        JobRunResult.Cancelled => ExecutionOutcome.Cancelled,
        _ => ExecutionOutcome.Succeeded
    };

    /// <summary>
    /// Whether a result counts as a success: <see cref="JobRunResult.Succeeded" /> or
    /// <see cref="JobRunResult.Skipped" />.
    /// </summary>
    internal static bool IsSuccess(JobRunResult result) => result is JobRunResult.Succeeded or JobRunResult.Skipped;
}
