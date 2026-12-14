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

using Quartz.Extensibility;

namespace Quartz;

/// <summary>
/// What a reschedule does with the pause of the trigger it replaces. Added in 4.11.
/// </summary>
/// <remarks>
/// <para>
/// <see langword="default" /> is what <see cref="IScheduler.RescheduleJob" /> does: the replacement takes the
/// state its groups and its job give it, so a trigger paused on its own is resumed.
/// </para>
/// <para>
/// The store decides the pause in the operation that replaces the trigger, under its lock, from the trigger
/// it replaces. A pause or a resume made while the reschedule runs is either before the replace, which reads
/// it, or after it, which the replacement takes; neither is lost.
/// </para>
/// </remarks>
/// <seealso cref="IScheduler.RescheduleJobWith" />
/// <seealso cref="IJobStore.ReplaceTriggerWith" />
public readonly record struct RescheduleJobOptions
{
    // What Paused was set to, apart from the two texts: either of them says paused too.
    private readonly bool paused;

    /// <summary>
    /// The name for <c>new RescheduleJobOptions { KeepPause = true }</c>.
    /// </summary>
    public static RescheduleJobOptions KeepingPause => new() { KeepPause = true };

    /// <summary>
    /// Whether the replacement keeps the pause of the trigger it replaces: stored paused, with the pause's
    /// reason, requester and time, when the stored trigger is paused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stored trigger is paused when <see cref="IScheduler.GetTriggerState" /> answers
    /// <see cref="TriggerState.Paused" />, whatever paused it, and the record kept is the one
    /// <see cref="IScheduler.GetTriggerPause" /> answers: the trigger's own, or its group's when it has none.
    /// A trigger paused only through its group stays paused under its own key either way, because its group
    /// is still paused; renamed into a group that is not paused, it is paused on its own.
    /// </para>
    /// <para>
    /// A stored trigger that is not paused has no pause to keep, and the replacement takes the state it would
    /// have taken without this. That includes a trigger in <c>Error</c> or <c>Complete</c> and one blocked
    /// behind a running execution of its job. A replacement whose job is running is stored paused-blocked.
    /// A continuation is stored waiting for its parent whatever this says.
    /// </para>
    /// <para>
    /// <see cref="Paused" />, or either of the texts, wins: the replacement is stored with that pause instead.
    /// </para>
    /// </remarks>
    public bool KeepPause { get; init; }

    /// <summary>
    /// Whether the replacement is stored paused, in the operation that replaces the trigger, whatever the
    /// trigger it replaces was. Reads <see langword="true" /> when <see cref="PauseReason" /> or
    /// <see cref="PauseRequestedBy" /> is set.
    /// </summary>
    /// <remarks>
    /// As <see cref="ScheduleJobOptions.Paused" />: the replacement is never acquirable before it is paused,
    /// it is paused-blocked while its job runs, and the scheduler refuses a continuation stored paused. It wins
    /// over <see cref="KeepPause" />.
    /// </remarks>
    public bool Paused
    {
        get => paused || !string.IsNullOrWhiteSpace(PauseReason) || !string.IsNullOrWhiteSpace(PauseRequestedBy);
        init => paused = value;
    }

    /// <summary>
    /// Why the replacement is stored paused, recorded as <see cref="PauseInfo.Reason" />. Setting it stores it
    /// paused. Blank reads as unset; longer than <see cref="PauseDetails.MaxReasonLength" /> is cut.
    /// </summary>
    public string? PauseReason { get; init; }

    /// <summary>
    /// Who asked for the replacement to be stored paused, recorded as <see cref="PauseInfo.RequestedBy" />.
    /// Setting it stores it paused. Blank reads as unset; longer than
    /// <see cref="PauseDetails.MaxRequestedByLength" /> is cut.
    /// </summary>
    public string? PauseRequestedBy { get; init; }

    /// <summary>
    /// The pause these options ask for, or <see langword="null" /> when they ask for none. Details that
    /// <see cref="PauseDetails.SaysNothing">say nothing</see> are the reasonless pause.
    /// </summary>
    internal PauseDetails? Pause => Paused ? new PauseDetails { Reason = PauseReason, RequestedBy = PauseRequestedBy } : null;

    /// <summary>
    /// Whether these options ask for nothing <see cref="IScheduler.RescheduleJob" /> does not already do.
    /// </summary>
    internal bool SaysNothing => !KeepPause && !Paused;

    /// <summary>
    /// The pause a replacement is stored with when it cannot be decided in the replace itself: these options'
    /// own, or the one read from the trigger being replaced when it is to be kept.
    /// </summary>
    /// <remarks>
    /// The fallback of the default members, which read the pause, replace and pause again in three calls:
    /// correct, and not atomic.
    /// </remarks>
    /// <returns>Whether the replacement is to be paused, and with what.</returns>
    internal async ValueTask<(bool Pause, PauseDetails? Details)> PauseToApplyAfterReplace(
        Func<ValueTask<TriggerState>> readState,
        Func<ValueTask<PauseInfo?>> readPause)
    {
        if (Paused)
        {
            return (true, Pause);
        }

        if (!KeepPause || await readState().ConfigureAwait(false) != TriggerState.Paused)
        {
            return (false, null);
        }

        PauseInfo? kept = await readPause().ConfigureAwait(false);
        return (true, kept is null ? null : new PauseDetails { Reason = kept.Reason, RequestedBy = kept.RequestedBy });
    }
}
