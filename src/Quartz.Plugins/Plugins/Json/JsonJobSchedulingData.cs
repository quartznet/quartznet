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
using System.Text.Json.Serialization;

namespace Quartz.Plugins.Json;

/// <summary>
/// The shape of <c>quartz_jobs.json</c> as metadata the compiler wrote, so that reading the file needs
/// no reflection over the types below.
/// </summary>
/// <remarks>
/// <para>
/// The three reader settings live here rather than on a <see cref="JsonSerializerOptions" /> instance,
/// because they are the file format: a hand-written schedule file is allowed comments, a trailing comma
/// and whatever casing its author chose, and that has been true of this plugin since it shipped.
/// </para>
/// <para>
/// <see cref="JsonSourceGenerationMode.Metadata" /> because the plugin only ever reads. Nothing writes
/// this shape, so the generated writers would be dead code.
/// </para>
/// </remarks>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(JsonJobSchedulingData))]
internal sealed partial class JsonSchedulingDataContext : JsonSerializerContext;

internal sealed class JsonJobSchedulingData
{
    public JsonPreProcessingCommands? PreProcessingCommands { get; set; }
    public JsonProcessingDirectives? ProcessingDirectives { get; set; }
    public JsonScheduleData? Schedule { get; set; }
}

internal sealed class JsonPreProcessingCommands
{
    public List<string>? DeleteJobsInGroup { get; set; }
    public List<string>? DeleteTriggersInGroup { get; set; }
    public List<JsonDeleteJobCommand>? DeleteJobs { get; set; }
    public List<JsonDeleteTriggerCommand>? DeleteTriggers { get; set; }
}

internal sealed class JsonDeleteJobCommand
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
}

internal sealed class JsonDeleteTriggerCommand
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
}

/// <remarks>
/// <see cref="OverwriteExistingData" /> is nullable so that "the document did not say" can be told from
/// "the document said true": a file that asks for duplicates to be ignored and says nothing about
/// overwriting is asking for the two of them to agree, and the default of <see langword="true" /> would
/// be the opposite answer to the same question.
/// </remarks>
internal sealed class JsonProcessingDirectives
{
    public bool? OverwriteExistingData { get; set; }
    public bool IgnoreDuplicates { get; set; }
    public bool ScheduleTriggerRelativeToReplacedTrigger { get; set; }
}

internal sealed class JsonScheduleData
{
    public List<JsonFileJobDefinition>? Jobs { get; set; }
    public List<JsonFileTriggerDefinition>? Triggers { get; set; }
}

internal sealed class JsonFileJobDefinition
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public string JobType { get; set; } = "";
    public string? Description { get; set; }
    public bool Durable { get; set; }
    public bool Recover { get; set; }
    public Dictionary<string, string>? JobDataMap { get; set; }
}

internal sealed class JsonFileTriggerDefinition
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public string JobName { get; set; } = "";
    public string? JobGroup { get; set; }
    public string? Description { get; set; }
    public int? Priority { get; set; }
    public string? CalendarName { get; set; }
    public string? ExecutionGroup { get; set; }

    /// <summary>
    /// The trigger's retry policy in its stored form, for example <c>fixed;3;00:00:30</c>.
    /// </summary>
    public string? RetryPolicy { get; set; }

    /// <summary>
    /// The cluster node the trigger prefers: a scheduler instance id, <c>*</c> for an automatic pin, or
    /// absent for no preference.
    /// </summary>
    public string? PreferredNode { get; set; }

    /// <summary>
    /// The trigger whose firing this one waits for, or absent when it waits for nothing. Named rather
    /// than resolved, so the parent may be declared later in the same file or be in the store already.
    /// </summary>
    public JsonFileTriggerKey? ContinuesAfter { get; set; }

    /// <summary>
    /// Which outcomes of that firing release the wait: <c>OnSuccess</c>, <c>OnFailure</c>,
    /// <c>OnCancellation</c>, <c>OnVeto</c> or <c>OnAnyOutcome</c>, joined with <c>|</c> for more than
    /// one. Absent means <c>OnSuccess</c>.
    /// </summary>
    public string? ContinuationCondition { get; set; }

    /// <summary>
    /// What the trigger does when one of its firings comes due while an earlier firing of it is still
    /// running: <c>Skip</c>, <c>BufferOne</c>, <c>CancelPrevious</c>, <c>AllowAll</c> or <c>Default</c>.
    /// Absent means <c>Default</c>. A setting rather than a kind of trigger, so any schedule can carry it.
    /// </summary>
    public string? OverlapPolicy { get; set; }

    /// <summary>
    /// How late the trigger may fire before it counts as misfired, as a <see cref="TimeSpan" /> in its
    /// invariant form — <c>00:05:00</c> for five minutes. Absent means the job store's own threshold.
    /// </summary>
    public string? MisfireThreshold { get; set; }

    /// <summary>
    /// How long a firing of the trigger may run before it is interrupted and reported as having timed out,
    /// as a <see cref="TimeSpan" /> in its invariant form — <c>00:05:00</c> for five minutes, <c>00:00:00</c>
    /// for no timeout, in <c>"c"</c> form. Absent means the job's, the job type's <c>[JobTimeout]</c> or the
    /// scheduler's default.
    /// </summary>
    public string? JobTimeout { get; set; }

    public string? StartTime { get; set; }
    public int? StartTimeSecondsInFuture { get; set; }
    public string? EndTime { get; set; }
    public Dictionary<string, string>? JobDataMap { get; set; }

    public JsonFileSimpleSchedule? Simple { get; set; }
    public JsonFileCronSchedule? Cron { get; set; }
    public JsonFileCalendarIntervalSchedule? CalendarInterval { get; set; }
    public JsonFileDailyTimeIntervalSchedule? DailyTimeInterval { get; set; }
    public JsonFileRecurrenceSchedule? Recurrence { get; set; }
}

/// <summary>
/// Another trigger, named by key: the same two members <see cref="JsonDeleteTriggerCommand" /> names one
/// by, because that is how this file has always referred to something it is not defining.
/// </summary>
internal sealed class JsonFileTriggerKey
{
    public string Name { get; set; } = "";
    public string? Group { get; set; }
}

internal sealed class JsonFileSimpleSchedule
{
    public int RepeatCount { get; set; }
    public string Interval { get; set; } = "00:00:00";
    public string? MisfireInstruction { get; set; }

    /// <summary>
    /// Whether the interval is measured from the previous run's completion rather than from its scheduled
    /// time. Absent means <see langword="false" />: a fixed rate.
    /// </summary>
    public bool MeasureIntervalFromCompletion { get; set; }
}

internal sealed class JsonFileCronSchedule
{
    public string Expression { get; set; } = "";
    public string? TimeZone { get; set; }
    public string? MisfireInstruction { get; set; }
}

internal sealed class JsonFileCalendarIntervalSchedule
{
    public int RepeatInterval { get; set; }
    public string RepeatIntervalUnit { get; set; } = "Day";
    public string? MisfireInstruction { get; set; }
}

/// <summary>
/// A schedule stated as an RFC 5545 recurrence rule.
/// </summary>
/// <remarks>
/// The rule says how the firings repeat and the trigger's own <c>StartTime</c> says what they repeat
/// from — a rule is anchored to a moment, exactly as <c>DTSTART</c> anchors an iCalendar one, so
/// <c>FREQ=WEEKLY;INTERVAL=2</c> means "every second week counted from the start time" and a trigger
/// given no start time is anchored to the moment the file was read.
/// </remarks>
internal sealed class JsonFileRecurrenceSchedule
{
    /// <summary>
    /// The RFC 5545 rule, for example <c>FREQ=WEEKLY;INTERVAL=2;BYDAY=MO</c>.
    /// </summary>
    public string Rule { get; set; } = "";

    public string? TimeZone { get; set; }
    public string? MisfireInstruction { get; set; }
}

internal sealed class JsonFileDailyTimeIntervalSchedule
{
    public int RepeatInterval { get; set; } = 1;
    public string RepeatIntervalUnit { get; set; } = "Minute";
    public int RepeatCount { get; set; } = -1;
    public string? StartTimeOfDay { get; set; }
    public string? EndTimeOfDay { get; set; }
    public List<string>? DaysOfWeek { get; set; }
    public string? TimeZone { get; set; }
    public string? MisfireInstruction { get; set; }
}
