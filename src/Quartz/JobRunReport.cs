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

namespace Quartz;

/// <summary>
/// A job's report of what its run achieved: set it as <see cref="IJobExecutionContext.Result" />.
/// </summary>
/// <remarks>
/// <code>
/// context.Result = JobRunReport.Skipped("no stale reservations").With("released", 0);
/// </code>
/// <para>
/// <inheritdoc cref="IJobRunReport" path="/remarks/para[2]" />
/// </para>
/// </remarks>
public sealed record JobRunReport : IJobRunReport
{
    /// <summary>
    /// The longest <see cref="Summary" /> the history keeps: 1,000 characters. A longer one is cut,
    /// never between the two halves of a surrogate pair.
    /// </summary>
    public const int MaxSummaryLength = 1000;

    /// <summary>
    /// The longest the <see cref="Metrics" /> may be as JSON: 4,000 characters. A larger object is
    /// dropped whole, and log event <c>1059</c> says so.
    /// </summary>
    /// <remarks>
    /// The JSON escapes every character outside ASCII, so the limit is also 4,000 bytes.
    /// </remarks>
    public const int MaxMetricsLength = 4000;

    /// <summary>
    /// The most the recorded <see cref="Items" /> may come to as JSON: 16 KB. Past it, the failed items are kept
    /// first, the rest is left off, and the recorded counts still count every item.
    /// </summary>
    /// <remarks>
    /// The JSON escapes every character outside ASCII, so the limit is also 16 KB of bytes.
    /// </remarks>
    public const int MaxItemsLength = 16 * 1024;

    /// <summary>
    /// The longest <see cref="JobRunItem.Key" /> the history keeps: 200 characters, the width of a job's name. A
    /// longer one is cut, never between the two halves of a surrogate pair.
    /// </summary>
    public const int MaxItemKeyLength = 200;

    /// <summary>
    /// The longest <see cref="JobRunItem.Message" /> the history keeps: 500 characters. A longer one is cut, never
    /// between the two halves of a surrogate pair.
    /// </summary>
    public const int MaxItemMessageLength = 500;

    private readonly JobRunItem[]? items;

    /// <inheritdoc />
    public JobRunResult Result { get; init; }

    /// <inheritdoc />
    public string? Summary { get; init; }

    /// <inheritdoc />
    /// <remarks>
    /// A value is written as a JSON string, number, boolean or null: numbers stay numbers (a non-finite
    /// <see cref="double" /> or <see cref="float" /> is a string), dates are round-trip (<c>"O"</c>)
    /// strings, a <see cref="TimeSpan" /> is its constant (<c>"c"</c>) form, an enum is its name, and
    /// anything else is its invariant-culture text. A value whose text throws drops the metrics, with log
    /// event <c>1060</c>; the run is still recorded.
    /// </remarks>
    public IReadOnlyDictionary<string, object?>? Metrics { get; init; }

    /// <summary>
    /// What the run achieved for each of the things it worked through, or <see langword="null" />. Recorded on the
    /// history row with their counts. They never change <see cref="Result" />: <see cref="FromItems" /> decides one
    /// from them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The report keeps a copy of the list it is given, so a list the job goes on filling changes nothing recorded.
    /// </para>
    /// <para>
    /// When an item failed, the recorded <see cref="Summary" /> starts with a tally of the failures,
    /// <c>1 of 20 items failed: acme.</c>, ahead of the job's own summary, and so does the message the job
    /// listeners and the span are handed for a failed run. The history keeps the failed items first, up to
    /// <see cref="MaxItemsLength" /> of JSON, and counts every item.
    /// </para>
    /// <para>
    /// A report class of your own carries items by implementing <see cref="IJobRunReport.Items" />, and they are
    /// recorded the same way.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The list holds a <see langword="null" /> item.</exception>
    public IReadOnlyList<JobRunItem>? Items
    {
        get => items;
        init => items = Copy(value);
    }

    /// <summary>
    /// A report that the run did its work.
    /// </summary>
    /// <param name="summary">One line for a reader of the history, or <see langword="null" />.</param>
    public static JobRunReport Succeeded(string? summary = null) => new() { Result = JobRunResult.Succeeded, Summary = summary };

    /// <summary>
    /// A report that the run found nothing to do. It counts as a success.
    /// </summary>
    /// <param name="summary">One line for a reader of the history, or <see langword="null" />.</param>
    public static JobRunReport Skipped(string? summary = null) => new() { Result = JobRunResult.Skipped, Summary = summary };

    /// <summary>
    /// A report that the run failed.
    /// </summary>
    /// <remarks>
    /// A failure to everything that hears of the run, as a thrown one is: the history,
    /// <see cref="IJobExecutionContext.Outcome" />, <c>OnFailure</c> continuations, the job listeners (handed a
    /// <see cref="JobExecutionException" /> around a <see cref="JobReportedFailureException" />, with the summary
    /// as its message), a wait's <see cref="FiringResult.Outcome" />, the span and the duration histogram. The
    /// scheduler does not retry it or count it against a retry policy: to have it retried, throw.
    /// </remarks>
    /// <param name="summary">What went wrong, for a reader of the history, or <see langword="null" />.</param>
    public static JobRunReport Failed(string? summary = null) => new() { Result = JobRunResult.Failed, Summary = summary };

    /// <summary>
    /// A copy of this report with one more metric. A name already present takes the new value.
    /// </summary>
    /// <param name="name">The metric's name, the key in the recorded JSON object.</param>
    /// <param name="value">What was measured.</param>
    /// <returns>A new report; this one is unchanged.</returns>
    public JobRunReport With(string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(name);

        Dictionary<string, object?> metrics = Metrics is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(Metrics, StringComparer.Ordinal);

        metrics[name] = value;
        return this with { Metrics = metrics };
    }

    /// <summary>
    /// A copy of this report with one more item. An item already present under <paramref name="key" /> is
    /// replaced where it stands. <see cref="Result" /> is unchanged.
    /// </summary>
    /// <remarks>
    /// Each call copies the list: for many items, or items collected in parallel, build a list and use
    /// <see cref="FromItems" /> or <c>with { Items = list }</c>.
    /// </remarks>
    /// <param name="key">What names the item to a reader: a tenant id, a file name.</param>
    /// <param name="result">What the run achieved for it.</param>
    /// <param name="message">One line for a reader, or <see langword="null" />.</param>
    /// <returns>A new report; this one is unchanged.</returns>
    /// <exception cref="ArgumentException"><paramref name="key" /> is null, empty or white space.</exception>
    public JobRunReport WithItem(string key, JobRunResult result, string? message = null)
    {
        JobRunItem item = new(key, result, message);

        List<JobRunItem> list = items is null ? new List<JobRunItem>(1) : new List<JobRunItem>(items);
        int existing = list.FindIndex(x => string.Equals(x.Key, key, StringComparison.Ordinal));
        if (existing >= 0)
        {
            list[existing] = item;
        }
        else
        {
            list.Add(item);
        }

        return this with { Items = list };
    }

    /// <summary>
    /// A report whose result is decided by its items: <see cref="JobRunResult.Failed" /> when any failed, otherwise
    /// <see cref="JobRunResult.Succeeded" /> when any succeeded, otherwise <see cref="JobRunResult.Skipped" /> (no
    /// items, or only skipped and cancelled ones).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run with one failed item is then a failure everywhere a reported failure is: the history, the job's status
    /// and health, <c>OnFailure</c> continuations, the listeners and the span. To keep a run with failed items a
    /// success, report <c>JobRunReport.Succeeded() with { Items = items }</c>: its items are recorded all the same.
    /// </para>
    /// </remarks>
    /// <param name="items">What the run achieved for each thing it worked through, in the order to show them.</param>
    /// <param name="summary">One line for a reader of the history, or <see langword="null" />.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException"><paramref name="items" /> holds a <see langword="null" /> item.</exception>
    public static JobRunReport FromItems(IEnumerable<JobRunItem> items, string? summary = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        JobRunReport report = new() { Items = [.. items], Summary = summary };

        bool anySucceeded = false;
        foreach (JobRunItem item in report.items!)
        {
            if (item.Result == JobRunResult.Failed)
            {
                return report with { Result = JobRunResult.Failed };
            }

            anySucceeded |= item.Result == JobRunResult.Succeeded;
        }

        return report with { Result = anySucceeded ? JobRunResult.Succeeded : JobRunResult.Skipped };
    }

    /// <summary>
    /// The members <c>ToString</c> prints, as the compiler would print them but for <see cref="Items" />, which it
    /// would print as the type of the array: how many items there were and how many failed, <c>Items = 20 (1 failed)</c>.
    /// </summary>
    /// <remarks>
    /// The history-logging plugins log a run's result as its text, so this is the line an operator reads.
    /// </remarks>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Result = ").Append(Result.ToString());
        builder.Append(", Summary = ").Append(Summary);
        builder.Append(", Metrics = ").Append(Metrics);
        builder.Append(", Items = ");

        if (items is not null)
        {
            int failed = 0;
            foreach (JobRunItem item in items)
            {
                if (item.Result == JobRunResult.Failed)
                {
                    failed++;
                }
            }

            builder.Append(CultureInfo.InvariantCulture, $"{items.Length} ({failed} failed)");
        }

        return true;
    }

    private static JobRunItem[]? Copy(IReadOnlyList<JobRunItem>? value)
    {
        if (value is null)
        {
            return null;
        }

        JobRunItem[] copy = new JobRunItem[value.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = value[i] ?? throw new ArgumentException("An item of a run report cannot be null.", nameof(value));
        }

        return copy;
    }
}
