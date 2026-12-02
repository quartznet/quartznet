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

using System.Buffers;
using System.Text;
using System.Text.Json;

using Quartz.Util;

namespace Quartz.Impl;

/// <summary>
/// The items a history row keeps, and their counts.
/// </summary>
/// <param name="Items">
/// The items kept, failed first, keys and messages cut to their limits; or <see langword="null" /> when the run
/// reported none.
/// </param>
/// <param name="Count">How many items the run reported, every one; or <see langword="null" /> when it reported none.</param>
/// <param name="FailedCount">How many of them failed; or <see langword="null" /> when it reported none.</param>
internal readonly record struct RecordedItems(List<JobRunItem>? Items, int? Count, int? FailedCount);

/// <summary>
/// Writes a run's items as the JSON array its history row keeps, and reads the array back.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Utf8JsonWriter" /> and <see cref="JsonDocument" /> rather than a serializer, as
/// <see cref="ExecutionMetricsWriter" /> writes the metrics: no reflection for the trim and AOT analyzers to refuse.
/// Each item is <c>{"key":"acme","result":1,"message":"…"}</c>, the result as its integer, as the <c>RESULT</c>
/// column holds it, so a member added later reads back as itself. A null message is left out.
/// </para>
/// <para>
/// The writer's default encoder escapes every character outside ASCII, so the array's length in characters is its
/// length in UTF-8 bytes: a column that counts bytes holds whatever fits <see cref="JobRunReport.MaxItemsLength" />.
/// </para>
/// </remarks>
internal static class ExecutionItemsWriter
{
    // "[" and "]" around the items.
    private const int ArrayLength = 2;

    /// <summary>
    /// The items a row keeps, and the counts of all of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The failed items first, then the cancelled, the skipped and the succeeded ones, each in the job's order, with
    /// keys and messages cut to <see cref="JobRunReport.MaxItemKeyLength" /> and
    /// <see cref="JobRunReport.MaxItemMessageLength" />, until the next item would take the array past
    /// <see cref="JobRunReport.MaxItemsLength" />. The counts are taken before any item is left off.
    /// </para>
    /// <para>
    /// Never throws: a key and a message are strings, and nothing of the job's runs here.
    /// </para>
    /// </remarks>
    /// <param name="items">What the run reported, or <see langword="null" />.</param>
    internal static RecordedItems Fit(IReadOnlyList<JobRunItem>? items)
    {
        if (items is null)
        {
            return default;
        }

        int failed = 0;
        foreach (JobRunItem item in items)
        {
            if (item.Result == JobRunResult.Failed)
            {
                failed++;
            }
        }

        List<JobRunItem> kept = new(Math.Min(items.Count, 64));
        int length = ArrayLength;

        ArrayBufferWriter<byte> buffer = new(256);
        using Utf8JsonWriter writer = new(buffer);

        // OrderBy is stable, so the job's order holds within each result.
        foreach (JobRunItem item in items.OrderBy(Rank))
        {
            JobRunItem cut = Cut(item);

            buffer.Clear();
            writer.Reset(buffer);
            WriteItem(writer, cut);
            writer.Flush();

            int next = length + buffer.WrittenCount + (kept.Count == 0 ? 0 : 1);
            if (next > JobRunReport.MaxItemsLength)
            {
                break;
            }

            length = next;
            kept.Add(cut);
        }

        return new RecordedItems(kept, items.Count, failed);
    }

    /// <summary>
    /// The row a store keeps of <paramref name="entry" />: its items fitted as <see cref="Fit" /> fits them, and counted
    /// when the row came without its counts. The one rule both shipped stores apply to what they are handed.
    /// </summary>
    /// <remarks>
    /// The recorder's rows already carry both, and fit again unchanged. A row built elsewhere — a test, an import, a
    /// store adapter — may carry a list alone, and without its counts it would read as a run with no items: no count on
    /// the History page, no Items section on the run's page, and nothing for the failed-items filter. Counts it does
    /// carry are kept as given, for a list that is already only part of the run's items.
    /// </remarks>
    /// <param name="entry">The row as handed to the store.</param>
    internal static ExecutionHistoryEntry AsStored(ExecutionHistoryEntry entry)
    {
        if (entry.Items is not { } items)
        {
            return entry;
        }

        RecordedItems kept = Fit(items);
        return entry with
        {
            Items = kept.Items,
            ItemCount = entry.ItemCount ?? kept.Count,
            FailedItemCount = entry.FailedItemCount ?? kept.FailedCount
        };
    }

    /// <summary>
    /// The JSON array a row keeps of <paramref name="items" />, fitted as <see cref="Fit" /> fits them, or
    /// <see langword="null" /> when there are none.
    /// </summary>
    /// <remarks>
    /// A list <see cref="Fit" /> already fitted is written as it is, so a store handed the recorder's row writes what
    /// the recorder kept, and one handed a row from elsewhere still keeps the column within its budget.
    /// </remarks>
    /// <param name="items">The items, or <see langword="null" />.</param>
    internal static string? Write(IReadOnlyList<JobRunItem>? items)
    {
        if (Fit(items).Items is not { } kept)
        {
            return null;
        }

        ArrayBufferWriter<byte> buffer = new(256);
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            foreach (JobRunItem item in kept)
            {
                WriteItem(writer, item);
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// The items in a row's JSON array, or <see langword="null" /> for text that is not such an array.
    /// </summary>
    /// <remarks>
    /// Never throws: text an application wrote into the column by hand costs the row its items, not its read. A
    /// result outside the enum is read as its integer.
    /// </remarks>
    /// <param name="json">The column's text, or <see langword="null" />.</param>
    internal static List<JobRunItem>? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<JobRunItem> items = new(document.RootElement.GetArrayLength());
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (ReadItem(element) is not { } item)
                {
                    return null;
                }

                items.Add(item);
            }

            return items;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JobRunItem? ReadItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("key", out JsonElement key)
            || key.ValueKind != JsonValueKind.String
            || key.GetString() is not { } keyText
            || string.IsNullOrWhiteSpace(keyText)
            || !element.TryGetProperty("result", out JsonElement result)
            || result.ValueKind != JsonValueKind.Number
            || !result.TryGetInt32(out int resultValue))
        {
            return null;
        }

        string? message = null;
        if (element.TryGetProperty("message", out JsonElement messageElement))
        {
            if (messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString();
            }
            else if (messageElement.ValueKind != JsonValueKind.Null)
            {
                return null;
            }
        }

        return new JobRunItem(keyText, (JobRunResult) resultValue, message);
    }

    private static void WriteItem(Utf8JsonWriter writer, JobRunItem item)
    {
        writer.WriteStartObject();
        writer.WriteString("key", item.Key);
        writer.WriteNumber("result", (int) item.Result);
        if (item.Message is not null)
        {
            writer.WriteString("message", item.Message);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// The item with its key and message cut to what the history keeps; the item itself when both fit.
    /// </summary>
    private static JobRunItem Cut(JobRunItem item)
    {
        string key = TextCut.ToFit(item.Key, JobRunReport.MaxItemKeyLength)!;
        if (string.IsNullOrWhiteSpace(key))
        {
            // A key that is white space for as long as the limit: its text starts where the white space ends.
            key = TextCut.ToFit(item.Key.Trim(), JobRunReport.MaxItemKeyLength)!;
        }

        string? message = TextCut.ToFit(item.Message, JobRunReport.MaxItemMessageLength);

        return ReferenceEquals(key, item.Key) && ReferenceEquals(message, item.Message)
            ? item
            : new JobRunItem(key, item.Result, message);
    }

    /// <summary>
    /// Where an item goes in the kept list: failed first, as what a reader opens the run for, then cancelled, skipped
    /// and succeeded, and a result this version does not name last.
    /// </summary>
    private static int Rank(JobRunItem item) => item.Result switch
    {
        JobRunResult.Failed => 0,
        JobRunResult.Cancelled => 1,
        JobRunResult.Skipped => 2,
        JobRunResult.Succeeded => 3,
        _ => 4
    };
}
