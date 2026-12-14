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

namespace Quartz;

/// <summary>
/// What happens to a job or a trigger that is declared up front and whose key the scheduler already
/// knows.
/// </summary>
/// <remarks>
/// <para>
/// This is <see cref="QuartzOptions.Scheduling" />, set in code or in the <c>Quartz:Scheduling</c>
/// configuration section, and it governs the jobs and triggers declared to the container: <c>AddJob</c>,
/// <c>AddTrigger</c> and <c>ScheduleJob</c> inside <c>AddQuartz(…)</c>, the <c>[CronTrigger]</c> and
/// <c>[SimpleTrigger]</c> declarations, and the <c>Quartz:Schedule</c> section. A scheduling file read by
/// the XML or JSON plugin answers these questions in its own processing directives, and
/// <see cref="PruneUndeclaredInGroups" /> is the one member that counts what such a file declares.
/// </para>
/// <para>
/// It says nothing about <see cref="IScheduler" />'s own members, which take their own
/// <see cref="AddJobOptions" /> and <see cref="ScheduleJobOptions" />.
/// </para>
/// </remarks>
public sealed class SchedulingOptions
{
    private bool overwriteExistingData = true;

    /// <summary>
    /// Whether a declared job or trigger replaces one already stored under the same key.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On by default. Turning it off makes a duplicate key an error, unless
    /// <see cref="IgnoreDuplicates" /> says to pass over it instead.
    /// </para>
    /// <para>
    /// The default is a default rather than a statement: setting <see cref="IgnoreDuplicates" /> and
    /// leaving this one alone turns it off, because "pass over what is already there" and "replace what
    /// is already there" cannot both be meant and only one of them was asked for. Setting both
    /// explicitly is still refused at startup.
    /// </para>
    /// </remarks>
    /// <seealso cref="IgnoreDuplicates" />
    public bool OverwriteExistingData
    {
        get => overwriteExistingData;
        set
        {
            overwriteExistingData = value;
            OverwriteExistingDataStated = true;
        }
    }

    /// <summary>
    /// Whether anything assigned <see cref="OverwriteExistingData" />, as opposed to leaving its default
    /// in place.
    /// </summary>
    /// <remarks>
    /// Configuration binding and a <c>Configure&lt;QuartzOptions&gt;</c> callback both go through the
    /// setter, and the binder assigns only the keys a configuration source actually carries — so "stated"
    /// is exactly what a user or a configuration file wrote.
    /// </remarks>
    internal bool OverwriteExistingDataStated { get; private set; }

    /// <summary>
    /// <see cref="OverwriteExistingData" /> as the scheduling paths read it: what was stated, or —
    /// when nothing stated it — the opposite of <see cref="IgnoreDuplicates" />.
    /// </summary>
    internal bool EffectiveOverwriteExistingData
        => OverwriteExistingDataStated ? overwriteExistingData : !IgnoreDuplicates;

    /// <summary>
    /// Whether a declared job or trigger whose key is already stored is passed over rather than
    /// reported.
    /// </summary>
    /// <remarks>
    /// Only consulted when <see cref="OverwriteExistingData" /> is off, since replacing is already an
    /// answer to a duplicate key — and setting this one is enough to turn it off, since its default is
    /// not a statement. Setting both explicitly is refused at startup rather than resolved silently in
    /// favour of replacing, which is the opposite of what asking for this one means.
    /// </remarks>
    /// <seealso cref="OverwriteExistingData"/>
    public bool IgnoreDuplicates { get; set; }

    /// <summary>
    /// What a start does with a declared trigger whose key is already stored, apart from its job:
    /// <see cref="ExistingTriggerHandling.Keep" /> leaves it as stored, so an operator's change to it lasts,
    /// while declared jobs are still replaced.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ExistingTriggerHandling.Default" />, the default, is what every start did before 4.11:
    /// <see cref="OverwriteExistingData" /> and <see cref="IgnoreDuplicates" /> answer for triggers as for jobs.
    /// <see cref="ExistingTriggerHandling.Replace" /> and <see cref="ExistingTriggerHandling.Keep" /> answer for
    /// triggers only; those two still answer for jobs. So <c>Keep</c> on its own replaces each declared job's
    /// detail at every start (its type, durability, flags and data are code) and leaves each stored trigger
    /// alone (its schedule, state, pause, data and calendar are the operator's after its first start).
    /// </para>
    /// <para>
    /// A declared trigger the store does not hold is created, whatever this says: a trigger an operator deleted
    /// is created again at the next start. A trigger of a declared job that no declaration names any more is not
    /// touched; <see cref="PruneUndeclaredInGroups" /> deletes it. One trigger says otherwise with
    /// <see cref="ITriggerConfigurator{TJob}.WithExistingTriggerHandling" />, in either direction.
    /// </para>
    /// <para>
    /// An undefined value is refused at start-up. The flat key is <c>quartz.scheduler.existingTriggers</c>.
    /// </para>
    /// </remarks>
    public ExistingTriggerHandling ExistingTriggers { get; set; }

    /// <summary>
    /// Whether a replaced trigger hands its firing history to the trigger replacing it.
    /// </summary>
    /// <remarks>
    /// Only consulted where a stored trigger is replaced: with <see cref="OverwriteExistingData" /> on, or
    /// <see cref="ExistingTriggerHandling.Replace" /> said for the trigger. The new trigger adopts the old
    /// one's last fire time, and computes its next fire time from there rather than from its own start
    /// time — so restarting an application does not re-fire a schedule that has already run.
    /// </remarks>
    public bool ScheduleTriggerRelativeToReplacedTrigger { get; set; }

    /// <summary>
    /// The groups the declarations own: at the scheduler's first start, every stored job and trigger in
    /// them that no declaration names is deleted. Empty by default, and nothing is pruned.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A group listed here is owned. The scope is every stored job in an owned group, with all its
    /// triggers; every stored trigger in an owned group, whatever its job's group; and every trigger of a
    /// declared job in an owned group, whatever the trigger's group. What a declaration names is kept:
    /// <c>AddJob</c>, <c>AddTrigger</c> and <c>ScheduleJob</c> inside <c>AddQuartz(…)</c>, the
    /// <c>Quartz:Schedule</c> section, a trigger switched off with <c>-</c>, a key
    /// <see cref="IgnoreDuplicates" /> passed over, every job and trigger a scheduling file loaded at
    /// start-up, and the job of every declared trigger. A pending manual firing (<c>TriggerJob</c>) and a
    /// pending one-off of <c>ScheduleJob&lt;TJob, TInput&gt;</c> are kept, and so are the triggers the
    /// scheduler keeps for itself: recovery, fail-over, start-up runs and backfills.
    /// </para>
    /// <para>
    /// It runs only on a store that persists, once, at the first <c>Start</c>: after the plugins have
    /// started, so a scheduling file's content counts, and before the scheduler fires anything. Each
    /// deletion is logged as a warning. A scheduling file that is listed and not found, does not load, or
    /// is not read because its plugin failed to start leaves what it declares unknown, so nothing is
    /// pruned at that start; to remove what a file declares, take the file out of the list.
    /// </para>
    /// <para>
    /// Pruning belongs to a deploy that runs one version: a node starting with older declarations stores
    /// what they name again, and the next start of a newer node removes it. Nodes that declare different
    /// content by design must own different groups.
    /// </para>
    /// <para>
    /// A blank name, <c>*</c>, and the groups that hold the scheduler's own firings
    /// (<see cref="SchedulerConstants.DefaultRecoveryGroup" />, <see cref="SchedulerConstants.DefaultFailOverGroup" />,
    /// <see cref="SchedulerConstants.ScheduledJobGroup" />, <see cref="SchedulerConstants.StartupGroup" /> and
    /// any group starting <see cref="SchedulerConstants.BackfillGroupPrefix" />) are refused at start-up.
    /// </para>
    /// <para>
    /// Get-only, like every collection on a Quartz options type: add to it.
    /// </para>
    /// </remarks>
    public List<string> PruneUndeclaredInGroups { get; } = [];
}