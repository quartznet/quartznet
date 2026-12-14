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

using Quartz.Core;

namespace Quartz;

/// <summary>
/// Reads why a stored trigger's firings run, and who asked for them, before they run: a page listing the
/// manual runs and backfills still queued, from <see cref="SchedulerQueryExtensions.GetTriggersOfJob" />, or a test.
/// </summary>
/// <remarks>
/// <para>
/// Extensions rather than members of <see cref="ITrigger" />, so that every hand-written trigger keeps
/// compiling. They answer what <see cref="JobExecutionContextOccurrenceExtensions.GetOccurrence" /> answers
/// once the trigger fires, because both read the trigger's own <see cref="JobDataMap" /> the same way.
/// </para>
/// <para>
/// A trigger with no data map is read without creating one (#3802).
/// </para>
/// </remarks>
public static class TriggerFiringOriginExtensions
{
    /// <summary>
    /// Why <paramref name="trigger" />'s firings run: <see cref="FiringOrigin.Backfill" /> for a trigger a
    /// backfill scheduled for a slot, <see cref="FiringOrigin.Manual" /> for the one
    /// <see cref="IScheduler.TriggerJob" /> stores, and <see cref="FiringOrigin.Schedule" /> for any other.
    /// </summary>
    /// <remarks>
    /// The origin <see cref="FiringOccurrence.Origin" /> names when the trigger fires. A backfill of a manual
    /// firing carries both marks and is a backfill. A cluster's recovery trigger carries the data of the trigger
    /// it recovers, so it answers the same origin and requester, as its firing does.
    /// </remarks>
    /// <param name="trigger">The trigger, as a store or <see cref="IScheduler.GetTrigger" /> handed it back.</param>
    /// <exception cref="ArgumentNullException"><paramref name="trigger" /> is <see langword="null" />.</exception>
    public static FiringOrigin GetFiringOrigin(this ITrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        return OriginOf(trigger, out _);
    }

    /// <summary>
    /// Who asked for <paramref name="trigger" />'s firing: what <see cref="TriggerJobOptions.RequestedBy" /> or
    /// <see cref="BackfillOptions.RequestedBy" /> named, cut to <see cref="TriggerJobOptions.MaxRequestedByLength" />.
    /// <see langword="null" /> when nobody was named, and for a trigger whose origin is
    /// <see cref="FiringOrigin.Schedule" />.
    /// </summary>
    /// <remarks>
    /// The requester <see cref="FiringOccurrence.RequestedBy" /> names when the trigger fires.
    /// </remarks>
    /// <param name="trigger">The trigger, as a store or <see cref="IScheduler.GetTrigger" /> handed it back.</param>
    /// <exception cref="ArgumentNullException"><paramref name="trigger" /> is <see langword="null" />.</exception>
    public static string? GetRequestedBy(this ITrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        return RequesterOf(trigger, OriginOf(trigger, out _));
    }

    /// <summary>
    /// The one decision of a trigger's origin, which <see cref="JobExecutionContextOccurrenceExtensions.GetOccurrence" />
    /// makes too: a backfill slot first, then the manual mark.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="slot">The backfill's slot for <see cref="FiringOrigin.Backfill" />; <see langword="default" /> otherwise.</param>
    internal static FiringOrigin OriginOf(ITrigger trigger, out DateTimeOffset slot)
    {
        if (JobExecutionContextBackfillExtensions.SlotOf(trigger) is { } backfillSlot)
        {
            slot = backfillSlot;
            return FiringOrigin.Backfill;
        }

        slot = default;
        return ManualFiring.IsMarked(trigger) ? FiringOrigin.Manual : FiringOrigin.Schedule;
    }

    /// <summary>
    /// The requester of a trigger of <paramref name="origin" />: none for a scheduled one, which pays no
    /// lookup for one, whatever its map holds.
    /// </summary>
    internal static string? RequesterOf(ITrigger trigger, FiringOrigin origin)
    {
        return origin == FiringOrigin.Schedule ? null : ManualFiring.RequesterOf(trigger);
    }
}
