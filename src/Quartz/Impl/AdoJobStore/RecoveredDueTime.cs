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

using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// When the attempt a recovery runs again was due, carried on the recovery trigger's data map so that a late
/// start is measured from it.
/// </summary>
/// <remarks>
/// <para>
/// A recovery trigger starts at the occurrence the attempt it stands in for served, which is what the job sees
/// as its scheduled fire time (#4272). For a plain firing that is also when the attempt was due. A retry was
/// due after its backoff, and a misfire catch-up when its misfire policy rescheduled it, both later than the
/// occurrence. Measured from the occurrence, a recovered retry's start delay would count its backoff and a
/// recovered catch-up's the time it missed, where every other firing's counts only how late that attempt
/// started.
/// </para>
/// <para>
/// So the recovery writes the fired-trigger row's <c>SCHED_TIME</c> beside the other recovery markers, and the
/// store reports it as the due time of the recovery trigger's first fire. A retry of the recovery is due when
/// its own retry was, and a recovery written by a node that did not carry the key is due at its start, as
/// before.
/// </para>
/// </remarks>
internal static class RecoveredDueTime
{
    /// <summary>
    /// Records when the attempt the recovery runs again was due.
    /// </summary>
    /// <param name="jobDataMap">The recovery trigger's data map.</param>
    /// <param name="dueTimeUtc">The fired-trigger row's <c>SCHED_TIME</c>.</param>
    internal static void Record(JobDataMap jobDataMap, DateTimeOffset dueTimeUtc)
    {
        jobDataMap[SchedulerConstants.FailedJobOriginalTriggerDueTime] = dueTimeUtc.ToString("O", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The due time a fire of <paramref name="trigger" /> is late against: the recorded one for a recovery
    /// trigger's first fire, and <paramref name="attemptDueUtc" /> for every other fire.
    /// </summary>
    /// <param name="trigger">The trigger being fired.</param>
    /// <param name="attemptDueUtc">The trigger's next fire time before the fire moved it on.</param>
    internal static DateTimeOffset? For(IOperableTrigger trigger, DateTimeOffset? attemptDueUtc)
    {
        // A recovery trigger fires once, at its start; a later fire of it is a retry of the recovery, due when
        // that retry was.
        if (trigger.Key.Group != SchedulerConstants.DefaultRecoveryGroup || attemptDueUtc != trigger.StartTimeUtc)
        {
            return attemptDueUtc;
        }

        return JobDataMaps.OrNull(trigger) is { } map
               && map.TryGetValue(SchedulerConstants.FailedJobOriginalTriggerDueTime, out object? value)
               && value is string text
               && DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset recorded)
            ? recorded
            : attemptDueUtc;
    }
}
