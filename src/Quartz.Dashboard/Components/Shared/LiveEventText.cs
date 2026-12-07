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

namespace Quartz.Dashboard.Components.Shared;

/// <summary>
/// What a row of Live Logs says about one event the hub sent.
/// </summary>
internal static class LiveEventText
{
    private const string JobExecuted = "JobExecuted";

    /// <summary>The longest stretch of a payload a row shows.</summary>
    private const int PayloadLength = 180;

    /// <summary>
    /// The message a failed run's <c>JobExecuted</c> event carries, or <see langword="null" /> for a run that
    /// succeeded and for every other event.
    /// </summary>
    /// <remarks>
    /// The message is the last field of the payload, so a row that showed only the payload, cut to
    /// <see cref="PayloadLength" /> characters, never reached it, and the run read like a success (#3992).
    /// </remarks>
    internal static string? FailureMessageOf(string eventType, object? payload)
    {
        if (!string.Equals(eventType, JobExecuted, StringComparison.Ordinal)
            || payload is not JsonElement { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, "exceptionMessage", StringComparison.OrdinalIgnoreCase))
            {
                string? message = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                return string.IsNullOrEmpty(message) ? null : message;
            }
        }

        return null;
    }

    /// <summary>
    /// The row's text: the event type and its payload, cut to <see cref="PayloadLength" /> characters, with a
    /// failed run's message ahead of the payload, where the cut cannot hide it.
    /// </summary>
    internal static string Describe(string eventType, object? payload)
    {
        if (payload is null)
        {
            return eventType;
        }

        string payloadText = payload.ToString() ?? string.Empty;
        if (payloadText.Length > PayloadLength)
        {
            payloadText = payloadText.Substring(0, PayloadLength) + "…";
        }

        string? failure = FailureMessageOf(eventType, payload);
        if (failure is not null)
        {
            return eventType + ": failed: " + failure + " · " + payloadText;
        }

        if (string.IsNullOrWhiteSpace(payloadText))
        {
            return eventType;
        }

        return eventType + ": " + payloadText;
    }
}
