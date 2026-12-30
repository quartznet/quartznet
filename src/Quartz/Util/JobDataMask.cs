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
using System.IO.Enumeration;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Quartz.Extensibility;

namespace Quartz.Util;

/// <summary>
/// Hides the values of the job data keys a surface is told to mask: the dashboard, the HTTP API and the agent each
/// make one of their own <c>MaskedJobDataKeys</c> (#4321).
/// </summary>
/// <remarks>
/// <para>
/// A pattern is matched against the whole key, whatever its case; <c>*</c> stands for any text and <c>?</c> for one
/// character. A key Quartz sets itself (<c>QRTZ_</c>) is never masked, because its readers need it, but the typed
/// input under <see cref="SchedulerConstants.JobInput" /> is JSON of the application's, and its properties are matched
/// as keys are.
/// </para>
/// <para>
/// Nothing given to it is changed: a map or a trigger with something to hide is copied, and one without is answered as
/// it is, so a surface that masks nothing pays nothing.
/// </para>
/// </remarks>
internal sealed class JobDataMask
{
    /// <summary>What stands in for a masked value.</summary>
    internal const string MaskedText = "••••••";

    /// <summary>The mask that hides nothing.</summary>
    internal static readonly JobDataMask None = new([]);

    // The text is data inside another document or an encoded page, so only what JSON itself needs is escaped: the
    // default encoder would write the mask as six \u2022.
    private static readonly JsonWriterOptions writerOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string[] patterns;

    private JobDataMask(string[] patterns)
    {
        this.patterns = patterns;
    }

    /// <summary>The mask for <paramref name="patterns" />, or <see cref="None" /> when there are none.</summary>
    internal static JobDataMask Create(IReadOnlyCollection<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);

        return patterns.Count == 0 ? None : new JobDataMask([.. patterns]);
    }

    /// <summary>
    /// Whether every pattern has something in it. A blank one matches no key, so a host that wrote one believes a
    /// value is hidden that is not: the options that carry the patterns refuse to start with it.
    /// </summary>
    internal static bool AreValid(IReadOnlyCollection<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);

        return patterns.All(static pattern => !string.IsNullOrWhiteSpace(pattern));
    }

    /// <summary>Whether it hides nothing.</summary>
    internal bool IsEmpty => patterns.Length == 0;

    /// <summary>Whether the value under <paramref name="key" /> is hidden.</summary>
    internal bool IsMasked(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return !key.StartsWith(SchedulerConstants.ReservedKeyPrefix, StringComparison.Ordinal) && Matches(key);
    }

    /// <summary>
    /// <paramref name="map" /> with its masked values as <see cref="MaskedText" />, or itself when it has none.
    /// </summary>
    internal JobDataMap Mask(JobDataMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        if (IsEmpty)
        {
            return map;
        }

        JobDataMap? masked = null;
        foreach (KeyValuePair<string, object?> entry in map)
        {
            object? shown = MaskValue(entry.Key, entry.Value);
            if (!ReferenceEquals(shown, entry.Value))
            {
                masked ??= new JobDataMap((IDictionary<string, object?>) map);
                masked[entry.Key] = shown;
            }
        }

        return masked ?? map;
    }

    /// <summary>
    /// <paramref name="trigger" /> with its job data masked, or itself when it has nothing to hide.
    /// </summary>
    internal ITrigger Mask(ITrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        JobDataMap masked = Mask(trigger.JobDataMap);
        if (ReferenceEquals(masked, trigger.JobDataMap))
        {
            return trigger;
        }

        // A clone shares its map with the trigger it was made of, so the copy is put in its place. A trigger that takes
        // none cannot be shown masked, and is not shown.
        if (trigger.Clone() is not IMutableTrigger copy)
        {
            throw new InvalidOperationException($"Trigger {trigger.Key} has masked job data, and its type {trigger.GetType()} takes no other job data map.");
        }

        copy.JobDataMap = masked;
        return copy;
    }

    /// <summary>
    /// What <paramref name="value" /> under <paramref name="key" /> is shown as: <see cref="MaskedText" />, a typed
    /// input with its masked properties hidden, or the value itself.
    /// </summary>
    internal object? MaskValue(string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (IsMasked(key))
        {
            return MaskedText;
        }

        return value is string input && string.Equals(key, SchedulerConstants.JobInput, StringComparison.Ordinal)
            ? MaskInput(input)
            : value;
    }

    /// <summary>
    /// A run's typed input with the value of every property that matches hidden, at any depth, or
    /// <paramref name="input" /> itself when none does.
    /// </summary>
    /// <remarks>
    /// An input that is not JSON, which a serializer of the application's own may write, has no names to match, so it
    /// is hidden whole.
    /// </remarks>
    internal string MaskInput(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (IsEmpty)
        {
            return input;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(input);
            ArrayBufferWriter<byte> buffer = new();
            bool hidden;
            using (Utf8JsonWriter writer = new(buffer, writerOptions))
            {
                hidden = Write(document.RootElement, writer);
            }

            return hidden ? Encoding.UTF8.GetString(buffer.WrittenSpan) : input;
        }
        catch (JsonException)
        {
            return MaskedText;
        }
    }

    /// <summary>Writes <paramref name="element" /> with what matches hidden, and says whether anything was.</summary>
    private bool Write(JsonElement element, Utf8JsonWriter writer)
    {
        bool hidden = false;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (Matches(property.Name))
                    {
                        writer.WriteStringValue(MaskedText);
                        hidden = true;
                    }
                    else
                    {
                        hidden |= Write(property.Value, writer);
                    }
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    hidden |= Write(item, writer);
                }

                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }

        return hidden;
    }

    /// <summary>
    /// The first key of <paramref name="map" /> that has the mask for its value, or <see langword="null" />: whoever
    /// was given a map masked and sends it back would have the mask stored in the value's place.
    /// </summary>
    internal string? FindMaskedText(JobDataMap? map)
    {
        if (IsEmpty || map is null)
        {
            return null;
        }

        foreach (KeyValuePair<string, object?> entry in map)
        {
            bool sentBack = string.Equals(entry.Key, SchedulerConstants.JobInput, StringComparison.Ordinal)
                ? InputHoldsMask(entry.Value)
                : entry.Value is MaskedText && IsMasked(entry.Key);
            if (sentBack)
            {
                return entry.Key;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a typed input has the mask where <see cref="MaskInput" /> puts it, however its JSON spells the dots.
    /// </summary>
    private bool InputHoldsMask(object? input)
    {
        switch (input)
        {
            // Sent as a JSON object rather than as its text, which is how a map reads one.
            case Dictionary<string, string> members:
                return members.Any(member => string.Equals(member.Value, MaskedText, StringComparison.Ordinal) && Matches(member.Key));

            case string text:
                try
                {
                    using JsonDocument document = JsonDocument.Parse(text);
                    JsonElement root = document.RootElement;

                    // An input hidden whole may come back as a JSON string.
                    return root.ValueKind == JsonValueKind.String ? root.ValueEquals(MaskedText) : HoldsMask(root);
                }
                catch (JsonException)
                {
                    return string.Equals(text, MaskedText, StringComparison.Ordinal);
                }

            default:
                return false;
        }
    }

    private bool HoldsMask(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Any(property => Matches(property.Name)
                ? property.Value.ValueKind == JsonValueKind.String && property.Value.ValueEquals(MaskedText)
                : HoldsMask(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Any(HoldsMask),
            _ => false
        };
    }

    private bool Matches(string name)
    {
        foreach (string pattern in patterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }
}
