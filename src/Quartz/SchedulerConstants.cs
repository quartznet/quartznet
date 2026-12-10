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

using System.Diagnostics;

namespace Quartz;

/// <summary>
/// Scheduler constants.
/// </summary>
/// <remarks>
/// The default group a job or trigger belongs to is <see cref="Key{T}.DefaultGroup" /> — spelled
/// <c>JobKey.DefaultGroup</c> or <c>TriggerKey.DefaultGroup</c> at a call site — which is where the
/// name of the thing it names lives.
/// </remarks>
/// <author>Marko Lahma (.NET)</author>
public static class SchedulerConstants
{
    /// <summary>
    /// A constant <see cref="ITrigger" /> group name used internally by the
    /// scheduler - clients should not use the value of this constant
    /// ("RECOVERING_JOBS") for the name of a <see cref="ITrigger" />'s group.
    /// </summary>
    public const string DefaultRecoveryGroup = "RECOVERING_JOBS";

    /// <summary>
    /// A constant <see cref="ITrigger" /> group name used internally by the
    /// scheduler - clients should not use the value of this constant
    /// ("FAILED_OVER_JOBS") for the name of a <see cref="ITrigger" />'s group.
    /// </summary>
    public const string DefaultFailOverGroup = "FAILED_OVER_JOBS";

    /// <summary>
    ///  A constant <see cref="JobDataMap" /> key that can be used to retrieve the
    /// name of the original <see cref="ITrigger" /> from a recovery trigger's
    /// data map in the case of a job recovering after a failed scheduler
    /// instance.
    /// </summary>
    /// <seealso cref="IJobDetail.RequestsRecovery" />
    public const string FailedJobOriginalTriggerName = "QRTZ_FAILED_JOB_ORIG_TRIGGER_NAME";

    /// <summary>
    /// A constant <see cref="JobDataMap" /> key that can be used to retrieve the
    /// group of the original <see cref="ITrigger" /> from a recovery trigger's
    /// data map in the case of a job recovering after a failed scheduler
    /// instance.
    /// </summary>
    /// <seealso cref="IJobDetail.RequestsRecovery" />
    public const string FailedJobOriginalTriggerGroup = "QRTZ_FAILED_JOB_ORIG_TRIGGER_GROUP";

    /// <summary>
    /// A constant <see cref="JobDataMap" /> key that can be used to retrieve the
    /// fire time of the original <see cref="ITrigger" /> from a recovery
    /// trigger's data map in the case of a job recovering after a failed scheduler
    /// instance.
    /// </summary>
    /// <remarks>
    /// Note that this is the time the original firing actually occurred,
    /// which may be different from the scheduled fire time - as a trigger doesn't
    /// always fire exactly on time.
    /// </remarks>
    /// <seealso cref="IJobDetail.RequestsRecovery" />
    public const string FailedJobOriginalTriggerFireTime = "QRTZ_FAILED_JOB_ORIG_TRIGGER_FIRETIME_AS_STRING";

    /// <summary>
    /// A constant <code>JobDataMap</code> key that can be used to retrieve the scheduled
    /// fire time of the original <code>Trigger</code> from a recovery  trigger's data
    /// map in the case of a job recovering after a failed scheduler instance.
    /// </summary>
    /// <remarks>
    /// Note that this is the time the original firing was scheduled for, which may
    /// be different from the actual firing time - as a trigger doesn't always fire exactly on time.
    /// </remarks>
    public const string FailedJobOriginalTriggerScheduledFireTime = "QRTZ_FAILED_JOB_ORIG_TRIGGER_SCHEDULED_FIRETIME_AS_STRING";

    /// <summary>
    /// The <see cref="JobDataMap" /> key under which a recovery trigger carries when the attempt it runs again
    /// was due, as round-trip text.
    /// </summary>
    /// <remarks>
    /// The store's own: it reports this as the recovery's due time, so a recovered retry or misfire catch-up is
    /// late from when that attempt was due rather than from its occurrence. See
    /// <see cref="Impl.AdoJobStore.RecoveredDueTime" />.
    /// </remarks>
    internal const string FailedJobOriginalTriggerDueTime = "QRTZ_FAILED_JOB_ORIG_TRIGGER_DUE_TIME";

    /// <summary>
    /// What the group of a trigger a backfill schedules starts with; the original trigger's group follows
    /// it, so backfilling <c>reports.nightly</c> schedules into <c>backfill:reports</c>.
    /// </summary>
    /// <remarks>
    /// Clients should not put triggers of their own in a group that starts with this. A backfill names its
    /// triggers after the slot they fire for, and a trigger already stored under one of those names is
    /// taken to be that slot, already scheduled.
    /// </remarks>
    /// <seealso cref="SchedulerBackfillExtensions" />
    public const string BackfillGroupPrefix = "backfill:";

    /// <summary>
    /// The <see cref="JobDataMap" /> key under which a trigger a backfill scheduled carries the fire time of
    /// the original trigger it stands in for, as a round-trip (<c>"O"</c>) string.
    /// </summary>
    /// <remarks>
    /// A string, as the recovery keys above are, so it survives every store and wire format unchanged.
    /// Read it with <see cref="JobExecutionContextBackfillExtensions.GetBackfillSlot" /> rather than by
    /// spelling this key.
    /// </remarks>
    /// <seealso cref="SchedulerBackfillExtensions" />
    public const string BackfillOriginalFireTime = "QRTZ_BACKFILL_ORIG_FIRETIME_AS_STRING";

    /// <summary>
    /// The <see cref="JobDataMap" /> key, set to <c>"true"</c>, marking the trigger
    /// <see cref="IScheduler.TriggerJob" /> or <see cref="SchedulerJobExtensions.TriggerJob{TInput}(IScheduler, JobKey, TInput, CancellationToken)" />
    /// creates, so the run is recorded as manual.
    /// </summary>
    /// <remarks>
    /// Written onto the trigger's map, so it persists in every store and reads through
    /// <see cref="IJobExecutionContext.MergedJobDataMap" />. The execution history reads it into
    /// <see cref="ExecutionHistoryEntry.Manual" />, and
    /// <see cref="JobExecutionContextOccurrenceExtensions.GetOccurrence" /> into <see cref="FiringOrigin.Manual" />.
    /// </remarks>
    public const string ManualTrigger = "QRTZ_MANUAL_TRIGGER";

    /// <summary>
    /// The <see cref="JobDataMap" /> key under which a manual or backfill firing's trigger carries who asked
    /// for it (#4504).
    /// </summary>
    /// <remarks>
    /// On the trigger's own map, beside <see cref="ManualTrigger" />, so it persists in every store and every
    /// retry and recovery path copies it. Internal: callers set it through
    /// <see cref="TriggerJobOptions.RequestedBy" /> and <see cref="BackfillOptions.RequestedBy" />, and read it
    /// through <see cref="FiringOccurrence.RequestedBy" />. <c>ManualFiring</c> holds its one writer and its
    /// one reader.
    /// </remarks>
    internal const string RequestedBy = "QRTZ_REQUESTED_BY";

    /// <summary>
    /// A special date time to check against when signaling scheduling change when the signaled fire date suggestion is actually irrelevant.
    /// We only want to signal the change.
    /// </summary>
    internal static DateTimeOffset? SchedulingSignalDateTime = new DateTimeOffset(1982, 6, 28, 0, 0, 0, TimeSpan.FromSeconds(0));

    /// <summary>
    /// Signals Quartz not to consider job data map as clean when deserialized - used in scenarios where data format needs to be converted.
    /// </summary>
    public const string ForceJobDataMapDirty = "QRTZ_FORCE_JOB_DATAMAP_DIRTY";

    /// <summary>
    /// The prefix of every key Quartz writes into a job's or a trigger's data for itself: the job input, the manual
    /// and backfill marks, the success window, the trace context. No job property is named for one.
    /// </summary>
    internal const string ReservedKeyPrefix = "QRTZ_";

    /// <summary>
    /// The <see cref="JobDataMap" /> key an <see cref="IJob{TInput}" />'s input is carried under, on the
    /// job's own map or — overriding it — on the trigger's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stored value is always a <see cref="string" />: the scheduler serializes anything else with
    /// the scheduler's <see cref="Quartz.Extensibility.IJobInputSerializer" /> as the job or trigger is
    /// stored. A string is what survives every path the value can take afterwards — AdoJobStore's
    /// <c>StoreJobDataAsStrings</c> mode, the JSON write gate that refuses a job data value no reader
    /// can produce, the Newtonsoft serializer, the binary blob column and the HTTP wire — so the round
    /// trip does not depend on which of them the value went through.
    /// </para>
    /// <para>
    /// Set it with <c>UsingInput</c> on a job or trigger builder rather than by spelling this key.
    /// </para>
    /// </remarks>
    /// <seealso cref="IJob{TInput}" />
    /// <seealso cref="JobInputBuilderExtensions" />
    public const string JobInput = "QRTZ_JOB_INPUT";

    /// <summary>
    /// The <see cref="JobDataMap" /> key a job timeout is carried under, on the job's own map or — overriding it
    /// — on the trigger's, as a <see cref="TimeSpan" /> in constant (<c>"c"</c>) form: how long a firing may run
    /// before the timeout middleware interrupts it, <c>00:00:00</c> for no timeout (#4560).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A string, for the reason <see cref="JobInput" /> is one: it survives every path a job's or a trigger's data
    /// takes — every store, serializer and wire format, a backfill's slots, a recovered firing — so every node and
    /// reader of a cluster sees the same budget, and no column has to be migrated to hold it. A 4.9 node keeps the
    /// key as data and ignores it.
    /// </para>
    /// <para>
    /// Set it with <c>WithJobTimeout</c> on a job or trigger builder rather than by spelling this key, and read it
    /// with <see cref="JobTimeoutExtensions.GetJobTimeout(IJobDetail)" />. A value that does not parse is no budget,
    /// and the timeout middleware says so in its log each time it reads one.
    /// </para>
    /// </remarks>
    /// <seealso cref="JobTimeoutExtensions" />
    /// <seealso cref="JobTimeoutAttribute" />
    public const string JobTimeout = "QRTZ_JOB_TIMEOUT";

    /// <summary>
    /// The <see cref="JobDataMap" /> key on a job's own map that holds the window it must have succeeded within,
    /// as a <see cref="TimeSpan" /> in constant (<c>"c"</c>) form (#4502).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A string, for the reason <see cref="JobInput" /> is one: it survives every path a job's data takes, so
    /// every node and reader of a cluster sees the same window. A value that does not parse reads as no
    /// requirement, and a 4.9 node keeps the key as data and ignores it.
    /// </para>
    /// <para>
    /// Set it with <c>RequireSuccessWithin</c> on a job builder rather than by spelling this key, and read it with
    /// <see cref="JobSuccessRequirementExtensions.GetSuccessRequirement" />.
    /// </para>
    /// </remarks>
    /// <seealso cref="JobSuccessRequirementExtensions" />
    /// <seealso cref="SuccessWithinStatus" />
    public const string SuccessWithin = "QRTZ_SUCCESS_WITHIN";

    /// <summary>
    /// The <see cref="JobDataMap" /> key beside <see cref="SuccessWithin" /> that holds what the job is while its
    /// window has passed: <c>Degraded</c> or <c>Unhealthy</c>, by name (#4502).
    /// </summary>
    /// <remarks>
    /// Absent, or anything other than <c>Unhealthy</c>, reads as <c>Degraded</c>. Set it with
    /// <c>RequireSuccessWithin</c> rather than by spelling this key.
    /// </remarks>
    /// <seealso cref="JobSuccessRequirementExtensions" />
    public const string SuccessWithinStatus = "QRTZ_SUCCESS_WITHIN_STATUS";

    /// <summary>
    /// The <see cref="IJobDetail" /> group the one-call
    /// <see cref="SchedulerJobExtensions.ScheduleJob{TJob, TInput}(IScheduler, TInput, DateTimeOffset, OneOffJobOptions, CancellationToken)" />
    /// overloads keep their durable jobs in — one per job type, named after the type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Clients should not build jobs of their own in this group: it is the scheduler's, and what is in
    /// it is one job per job type that the one-call overloads maintain. It is named here so that a
    /// dashboard, a query or a clean-up can say which jobs it means without spelling the string.
    /// </para>
    /// <para>
    /// Addressing the job that <em>is</em> in it — to point a trigger of one's own at it, or to look it
    /// up — is <see cref="ScheduledJobKey{TJob}" />, which spells the whole key so nothing has to
    /// re-derive it.
    /// </para>
    /// </remarks>
    public const string ScheduledJobGroup = "QRTZ_SCHEDULED";

    /// <summary>
    /// The key of the single durable job every firing of <typeparamref name="TJob" /> scheduled by the
    /// one-call <c>ScheduleJob&lt;TJob, TInput&gt;</c> overloads hangs off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One durable job per job type, named after the type and kept in
    /// <see cref="ScheduledJobGroup" />. Named here, beside the group it is in, because that group is
    /// reserved: an integration with a second scheduling path of its own — a recurring trigger built
    /// by hand, say, for the same job — needs to point that trigger at the job the one-liner ensures,
    /// and asking is better than re-deriving the key against the advice not to build jobs in the
    /// group.
    /// </para>
    /// <para>
    /// The key is derived from the type, not looked up, so it answers whether or not anything has been
    /// scheduled yet. The job itself appears in the store the first time one of the one-call overloads
    /// is used on a scheduler.
    /// </para>
    /// </remarks>
    /// <typeparam name="TJob">The job whose durable detail to name.</typeparam>
    /// <returns>The key of the durable job the one-call overloads ensure.</returns>
    /// <seealso cref="SchedulerJobExtensions" />
    public static JobKey ScheduledJobKey<TJob>() where TJob : IJob
    {
        return new JobKey(typeof(TJob).Name, ScheduledJobGroup);
    }

    /// <summary>
    /// The <see cref="ITrigger" /> group the one-shot triggers of
    /// <see cref="QuartzBuilderExtensions.RunAtStartup" /> are scheduled in, one per job per start.
    /// </summary>
    /// <remarks>
    /// Named here so that a listing, a listener or a job can tell a startup run from a scheduled one
    /// without spelling the string: <c>context.Trigger.Key.Group == SchedulerConstants.StartupGroup</c>.
    /// Each trigger's name is generated, and it is deleted once it has fired.
    /// </remarks>
    public const string StartupGroup = "QRTZ_STARTUP";

    /// <summary>
    /// The <see cref="JobDataMap" /> key carrying the W3C <c>traceparent</c> of the activity that
    /// scheduled a trigger, so that the firing can be linked back to it however much later it happens.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written onto the <em>trigger's</em> map by the scheduler, on every entry point that stores a
    /// trigger, whenever <see cref="Activity.Current" /> is a W3C activity and
    /// <see cref="QuartzSchedulerOptions.PropagateTraceContext" /> is on. Read back when the firing's
    /// span is opened, where it becomes an <see cref="ActivityLink" /> rather than a parent — a job
    /// scheduled for next Tuesday is its own trace, and a trace that stays open for a week is not a
    /// trace.
    /// </para>
    /// <para>
    /// A trigger scheduled outside an activity has the key <em>removed</em> rather than left alone,
    /// because the scheduler stores the trigger object it was handed rather than a copy of it: a trigger
    /// re-scheduled outside an activity would otherwise keep pointing at the trace that scheduled it the
    /// first time.
    /// </para>
    /// <para>
    /// This is the trigger's map, never the job's, so
    /// <see cref="PersistJobDataAfterExecutionAttribute" /> — which writes back only the job's map —
    /// never sees it and the two cannot interact.
    /// </para>
    /// </remarks>
    /// <seealso cref="TraceState" />
    public const string TraceParent = "QRTZ_TRACEPARENT";

    /// <summary>
    /// The <see cref="JobDataMap" /> key carrying the W3C <c>tracestate</c> that accompanies
    /// <see cref="TraceParent" />, present only when the scheduling activity had one.
    /// </summary>
    /// <seealso cref="TraceParent" />
    public const string TraceState = "QRTZ_TRACESTATE";
}