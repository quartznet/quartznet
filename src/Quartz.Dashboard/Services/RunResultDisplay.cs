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

using System.Text.Json;

namespace Quartz.Dashboard.Services;

/// <summary>
/// How the pages say what a run achieved, why a firing did not happen, and what a run measured.
/// </summary>
/// <remarks>
/// One place, so the History page, an execution's page, a job's page and the Jobs listing say the same
/// thing in the same words.
/// </remarks>
internal static class RunResultDisplay
{
    /// <summary>
    /// The results the History page offers as a filter, in the order it offers them.
    /// </summary>
    public static readonly JobRunResult[] Offered = [JobRunResult.Succeeded, JobRunResult.Skipped, JobRunResult.Failed, JobRunResult.Cancelled];

    /// <summary>
    /// A row's result, with a failure the trigger is going to retry told apart from one it gave up on.
    /// </summary>
    /// <remarks>
    /// A page that called both "Failed" made a job under a retry policy look several times as broken as it
    /// was. A row written before 4.4 answers through its success.
    /// </remarks>
    public static string Label(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.EffectiveResult == JobRunResult.Failed && entry.RetryScheduled
            ? "Failed (retrying)"
            : Label(entry.EffectiveResult);
    }

    public static string Label(JobRunResult result) => result switch
    {
        JobRunResult.Succeeded => "Succeeded",
        JobRunResult.Failed => "Failed",
        JobRunResult.Cancelled => "Cancelled",
        JobRunResult.Skipped => "Skipped",

        // A result a newer host appended, shown as what it is rather than as one it is not.
        _ => result.ToString()
    };

    /// <summary>
    /// The History row's chip for a run with failed items, <c>1 failed</c>; <see langword="null" /> for a run with none
    /// failed, or with no items.
    /// </summary>
    /// <remarks>
    /// The failures alone, so the chip reads the same in the result column at every width, <c>1,234 failed</c>
    /// included; how many items there were is its title, <see cref="ItemCountLine" />.
    /// </remarks>
    public static string? FailedItemsChip(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry is { ItemCount: not null, FailedItemCount: { } failed and > 0 }
            ? Count(failed) + " failed"
            : null;
    }

    /// <summary>
    /// What an execution's Result row adds for a run with failed items, <c>1 of 20 items failed</c>;
    /// <see langword="null" /> for a run with none failed, or with no items.
    /// </summary>
    public static string? FailedItemsText(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry is { ItemCount: { } count, FailedItemCount: { } failed and > 0 }
            ? Count(failed) + " of " + Items(count) + " failed"
            : null;
    }

    /// <summary>
    /// The class of the chip that counts a run's failed items: the warning tint on a run that counts as a success,
    /// which only the items say went partly wrong, and the danger tint on one that failed.
    /// </summary>
    public static string FailedItemsChipClass(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.EffectiveResult is JobRunResult.Succeeded or JobRunResult.Skipped
            ? "qz-item-chip qz-item-chip-warning"
            : "qz-item-chip qz-item-chip-danger";
    }

    /// <summary>
    /// A run's items in one line, <c>20 items: 18 succeeded, 1 skipped, 1 failed</c>; <see langword="null" /> for a run
    /// with no items.
    /// </summary>
    /// <remarks>
    /// Each result is counted from the items when all of them are at hand. A listing carries only the counts, and a
    /// run with more items than its row keeps lists only some of them, so then the line says how many failed, which
    /// the row counts whole.
    /// </remarks>
    public static string? ItemCountLine(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ItemCount is not { } count)
        {
            return null;
        }

        if (count == 0)
        {
            return "No items";
        }

        if (entry.Items is not { } items || items.Count != count)
        {
            return Items(count) + ": " + Count(entry.FailedItemCount ?? 0) + " failed";
        }

        // The successes first and the failures last, as a reader tallies them: most went well, these did not.
        List<string> parts = [];
        foreach (JobRunResult result in (JobRunResult[]) [JobRunResult.Succeeded, JobRunResult.Skipped, JobRunResult.Cancelled, JobRunResult.Failed])
        {
            int n = items.Count(item => item.Result == result);
            if (n > 0)
            {
                parts.Add(Count(n) + " " + Label(result).ToLowerInvariant());
            }
        }

        int other = items.Count(item => item.Result is not (JobRunResult.Succeeded or JobRunResult.Skipped or JobRunResult.Cancelled or JobRunResult.Failed));
        if (other > 0)
        {
            parts.Add(Count(other) + " other");
        }

        return Items(count) + ": " + string.Join(", ", parts);
    }

    /// <summary>
    /// What an execution's Items section says of a list its row kept only part of,
    /// <c>Showing 464 of 2,000 items; every failed item is listed first.</c>; <see langword="null" /> when every item is
    /// listed.
    /// </summary>
    public static string? PartialItemsNote(DashboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry is not { Items: { } items, ItemCount: { } count } || count <= items.Count)
        {
            return null;
        }

        string shown = "Showing " + Count(items.Count) + " of " + Count(count) + " items";
        return (entry.FailedItemCount ?? 0) <= items.Count
            ? shown + "; every failed item is listed first."
            : shown + ", all of them failed; " + Count((entry.FailedItemCount ?? 0) - items.Count) + " more failed items are left off.";
    }

    private static string Items(int count) => Count(count) + (count == 1 ? " item" : " items");

    private static string Count(int count) => count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    public static string Label(MisfireReason reason) => reason switch
    {
        MisfireReason.Overlap => "Overlap",
        MisfireReason.Vetoed => "Vetoed",
        _ => "Misfire"
    };

    /// <summary>
    /// A run's metrics as name and text pairs, in the order the job reported them; empty when there are
    /// none or the text is not a JSON object.
    /// </summary>
    /// <remarks>
    /// A string shows without its quotes; any other value shows as its JSON.
    /// </remarks>
    public static List<KeyValuePair<string, string>> Metrics(string? metricsJson)
    {
        List<KeyValuePair<string, string>> metrics = [];
        if (string.IsNullOrWhiteSpace(metricsJson))
        {
            return metrics;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(metricsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return metrics;
            }

            foreach (JsonProperty metric in document.RootElement.EnumerateObject())
            {
                string text = metric.Value.ValueKind == JsonValueKind.String
                    ? metric.Value.GetString() ?? string.Empty
                    : metric.Value.GetRawText();

                metrics.Add(new KeyValuePair<string, string>(metric.Name, text));
            }
        }
        catch (JsonException)
        {
            // A store of an application's own may keep anything in the column; its row still shows.
            metrics.Clear();
        }

        return metrics;
    }
}
