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

using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

[assembly: SupportedOSPlatform("browser")]

namespace Quartz.Documentation.Playground;

/// <summary>
/// What <c>docs/_content/assets/playground/worker.js</c> calls.
/// </summary>
internal static partial class Program
{
    private static void Main()
    {
        // The runtime needs an entry point. The worker calls Preview.
    }

    /// <summary>
    /// The preview of a cron expression, as JSON.
    /// </summary>
    [JSExport]
    internal static string Preview(string expression, bool unix, string timeZone)
    {
        SchedulePreview preview = SchedulePreview.Create(
            expression,
            unix ? CronFormat.Unix : CronFormat.Quartz,
            timeZone,
            TimeProvider.System.GetUtcNow());

        using MemoryStream stream = new();
        using (Utf8JsonWriter json = new(stream))
        {
            json.WriteStartObject();
            json.WriteString("error", preview.Error);
            json.WriteString("errorField", preview.ErrorField);
            json.WriteString("expression", preview.Expression);
            json.WriteString("description", preview.Description);
            json.WriteBoolean("everySecond", preview.EverySecond);
            json.WriteString("fluent", preview.FluentCode);
            json.WriteString("attribute", preview.AttributeCode);
            WriteRuns(json, "runs", preview.Runs);
            if (preview.ClockChange is { } change)
            {
                json.WriteStartObject("clockChange");
                json.WriteNumber("minutes", change.Shift.TotalMinutes);
                json.WriteString("at", SchedulePreview.Format(change.At));
                WriteRuns(json, "runs", change.Runs);
                json.WriteEndObject();
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int) stream.Length);
    }

    private static void WriteRuns(Utf8JsonWriter json, string name, List<DateTimeOffset> runs)
    {
        json.WriteStartArray(name);
        foreach (DateTimeOffset run in runs)
        {
            json.WriteStringValue(SchedulePreview.Format(run));
        }

        json.WriteEndArray();
    }
}
