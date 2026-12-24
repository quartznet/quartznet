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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;

using Quartz.Spi;

namespace Quartz.Impl.Triggers;

/// <summary>
/// The base abstract class to be extended by all triggers.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ITrigger" />s have a name and group associated with them, which
/// should uniquely identify them within a single <see cref="IScheduler" />.
/// </para>
///
/// <para>
/// <see cref="ITrigger" />s are the 'mechanism' by which <see cref="IJob" /> s
/// are scheduled. Many <see cref="ITrigger" /> s can point to the same <see cref="IJob" />,
/// but a single <see cref="ITrigger" /> can only point to one <see cref="IJob" />.
/// </para>
///
/// <para>
/// Triggers can 'send' parameters/data to <see cref="IJob" />s by placing contents
/// into the <see cref="JobDataMap" /> on the <see cref="ITrigger" />.
/// </para>
/// </remarks>
/// <seealso cref="ISimpleTrigger" />
/// <seealso cref="ICronTrigger" />
/// <seealso cref="IDailyTimeIntervalTrigger" />
/// <seealso cref="JobDataMap" />
/// <seealso cref="IJobExecutionContext" />
/// <author>James House</author>
/// <author>Sharada Jambula</author>
/// <author>Marko Lahma (.NET)</author>
[Serializable]
public abstract class AbstractTrigger : IOperableTrigger, INextVersionTrigger, IEquatable<AbstractTrigger>
{
    private string name = null!;
    private string group = SchedulerConstants.DefaultGroup;
    private string jobName = null!;
    private string jobGroup = SchedulerConstants.DefaultGroup;
    private JobDataMap jobDataMap = null!;

    private int misfireInstruction = Quartz.MisfireInstruction.InstructionNotSet;

    private DateTimeOffset? endTimeUtc;
    private DateTimeOffset startTimeUtc;
    private string? executionGroup;

    // Optional so binary payloads serialized by older versions still deserialize
    [OptionalField]
    private string? preferredNode;

    // True when preferredNode holds a pin this trigger claimed automatically (auto-pin) rather
    // than one the user set explicitly. Kept out-of-band from preferredNode so the node name is
    // stored verbatim; see PREFERRED_NODE_AUTO in the triggers table.
    [OptionalField]
    private bool preferredNodeAuto;

    // Tracks whether preferredNode was changed on this instance (vs. loaded from the DB);
    // the ADO.NET job store only persists PREFERRED_NODE on update when set. Serialized
    // (optionally, for old-payload compatibility) so an explicit pin change survives
    // by-value marshaling such as the net472 remoting boundary.
    [OptionalField]
    private bool preferredNodeDirty;

    [NonSerialized] // we have the key in string fields
    private TriggerKey? key;

    // An instruction to one ReplaceTrigger, set by the scheduling-data processor on a declared trigger it
    // re-applies; see KeepsPauseOnReplace. Not serialized: it is not part of the trigger.
    [NonSerialized]
    private bool keepsPauseOnReplace;

    // The second half of the same instruction; see ReplacesRunStateAsRead. Not serialized either.
    [NonSerialized]
    private TriggerRunStateAsRead? replacesRunStateAsRead;

    /// <summary>
    /// Stores the original NextFireTimeUtc before misfire handling changes it.
    /// Used to provide the correct ScheduledFireTimeUtc in JobExecutionContext.
    /// Copied by MemberwiseClone in <see cref="Clone"/> (works for RAMJobStore).
    /// </summary>
    [NonSerialized]
    internal DateTimeOffset? MisfiredFromFireTimeUtc;

    /// <summary>
    /// How long before a misfire policy ran the fire time it set may lie and still be "now". A trigger type
    /// Quartz did not write may round the time down.
    /// </summary>
    private static readonly TimeSpan FireNowRounding = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Whether the fire time a misfire policy set is "now" (FireOnceNow, FireNow, RescheduleNowWith*) rather
    /// than the next time of the trigger's schedule (DoNothing, RescheduleNextWith*).
    /// </summary>
    /// <remarks>
    /// A "fire now" policy reads the clock as it runs, so its fire time has come by the time it returns. The
    /// next time of a schedule is after the policy's reading of the clock, however soon: a trigger that fires
    /// every second is always within a second of it. It is taken for "now" only if it comes while the policy
    /// is still running.
    /// </remarks>
    /// <param name="fireTimeUtc">The fire time the policy set.</param>
    /// <param name="policyStartedUtc">The time just before the policy ran.</param>
    /// <param name="policyEndedUtc">The time once it returned.</param>
    internal static bool MisfirePolicyFiresNow(DateTimeOffset fireTimeUtc, DateTimeOffset policyStartedUtc, DateTimeOffset policyEndedUtc)
    {
        return fireTimeUtc <= policyEndedUtc && policyStartedUtc - fireTimeUtc < FireNowRounding;
    }

    /// <summary>
    /// Get or sets the name of this <see cref="ITrigger" />.
    /// </summary>
    /// <exception cref="ArgumentException">If name is null or empty.</exception>
    public string Name
    {
        get => name;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Trigger name cannot be null or empty.");
            }

            name = value;
            key = null;
        }
    }

    /// <summary>
    /// Get the group of this <see cref="ITrigger" />. If <see langword="null" />, Scheduler.DefaultGroup will be used.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if group is an empty string.
    /// </exception>
    public string Group
    {
        get => group;
        set
        {
            if (value != null && value.Trim().Length == 0)
            {
                throw new ArgumentException("Group name cannot be an empty string.");
            }

            if (value == null)
            {
                value = SchedulerConstants.DefaultGroup;
            }

            group = value;
            key = null;
        }
    }

    /// <summary>
    /// Get or set the name of the associated <see cref="IJobDetail" />.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if jobName is null or empty.
    /// </exception>
    public string JobName
    {
        get => jobName;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Job name cannot be null or empty.");
            }

            jobName = value;
        }
    }

    /// <summary>
    /// Gets or sets the name of the associated <see cref="IJobDetail" />'s
    /// group. If set with <see langword="null" />, Scheduler.DefaultGroup will be used.
    /// </summary>
    /// <exception cref="ArgumentException"> ArgumentException
    /// if group is an empty string.
    /// </exception>
    public string JobGroup
    {
        get => jobGroup;
        set
        {
            if (value != null && value.Trim().Length == 0)
            {
                throw new ArgumentException("Group name cannot be null or empty.");
            }

            if (value == null)
            {
                value = SchedulerConstants.DefaultGroup;
            }

            jobGroup = value;
        }
    }

    /// <summary>
    /// Returns the 'full name' of the <see cref="ITrigger" /> in the format
    /// "group.name".
    /// </summary>
    public virtual string FullName => group + "." + name;

    /// <summary>
    /// Gets the key.
    /// </summary>
    /// <value>The key.</value>
    public virtual TriggerKey Key
    {
        get
        {
            if(key == null)
            {
                key = new TriggerKey(Name, Group);
            }

            return key;
        }

        set
        {
            Name = value.Name;
            Group = value.Group;
            key = value;
        }
    }

    public JobKey JobKey
    {
        set
        {
            JobName = value.Name;
            JobGroup = value.Group;
        }
        get
        {
            if (JobName == null)
            {
                // rare condition when trigger is not fully initialized
                return null!;
            }
            return new JobKey(JobName, JobGroup);
        }
    }

    /// <summary>
    /// Returns the 'full name' of the <see cref="IJob" /> that the <see cref="ITrigger" />
    /// points to, in the format "group.name".
    /// </summary>
    public virtual string FullJobName => jobGroup + "." + jobName;

    public TriggerBuilder GetTriggerBuilder()
    {
        // The pin round-trips losslessly, auto-claim flag included: rebuilding an auto-pinned
        // trigger keeps it auto-pinned (so it still resets to "*" if that node dies) instead of
        // silently hardening into an explicit pin.
        return TriggerBuilder.Create()
            .ForJob(JobKey)
            .ModifiedByCalendar(CalendarName)
            .UsingJobData(JobDataMap)
            .WithDescription(Description)
            .WithExecutionGroup(ExecutionGroup)
            .WithPreferredNodeRaw(preferredNode, preferredNodeAuto)
            .EndAt(EndTimeUtc)
            .WithIdentity(Key)
            .WithPriority(Priority)
            .StartAt(StartTimeUtc)
            .WithSchedule(GetScheduleBuilder());
    }

    public abstract IScheduleBuilder GetScheduleBuilder();

    /// <summary>
    /// Get or set the description given to the <see cref="ITrigger" /> instance by
    /// its creator (if any).
    /// </summary>
    public virtual string? Description { get; set; }

    /// <summary>
    /// Get or set  the <see cref="ICalendar" /> with the given name with
    /// this Trigger. Use <see langword="null" /> when setting to dis-associate a Calendar.
    /// </summary>
    /// <remarks>
    /// An empty or whitespace-only name is stored as <see langword="null" />. Every job store reads
    /// a non-null calendar name as "this trigger observes a calendar" and silently drops the fire
    /// when no such calendar exists, so a blank name has to mean no calendar rather than a calendar
    /// nothing can find. The value is not trimmed: a calendar is looked up by its exact stored name.
    /// </remarks>
    public virtual string? CalendarName
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Gets or sets the execution group for this trigger. Execution groups allow
    /// per-node thread limits to be configured so that resource-intensive jobs
    /// do not saturate all available threads.
    /// </summary>
    /// <remarks>
    /// <para>A <see langword="null"/> value means the trigger has no execution group
    /// (the default, backward-compatible behavior).</para>
    /// </remarks>
    public string? ExecutionGroup
    {
        get => executionGroup;
        set => executionGroup = NormalizeExecutionGroup(value);
    }

    /// <summary>
    /// What <see cref="ExecutionGroup" /> holds once it is set to <paramref name="value" />: no group for an
    /// empty or whitespace-only name, the name trimmed otherwise.
    /// </summary>
    /// <remarks>
    /// Also how a group read straight from a trigger's stored row is taken, so that it is the group the
    /// trigger would carry once loaded.
    /// </remarks>
    /// <exception cref="ArgumentException">The name is reserved for limits configuration.</exception>
    internal static string? NormalizeExecutionGroup(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value!.Trim();
        if (trimmed == ExecutionLimits.OtherGroups
            || trimmed == "_"
            || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Execution group name '{trimmed}' is reserved for limits configuration.",
                nameof(value));
        }

        return trimmed;
    }

    /// <summary>
    /// Gets or sets the preferred node for this trigger. When set to a specific
    /// scheduler instance id (matching <c>quartz.scheduler.instanceId</c>),
    /// only that node will acquire the trigger in a cluster (with automatic
    /// failover if the node is down). When set to <c>"*"</c>, the first node
    /// to fire the trigger pins it automatically.
    /// </summary>
    /// <remarks>
    /// <para>A <see langword="null"/> value means the trigger has no node preference
    /// (the default, backward-compatible behavior).</para>
    /// </remarks>
    public string? PreferredNode
    {
        get => preferredNode;
        set
        {
            preferredNode = string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

            // An explicit assignment is never an auto-claim: setting "*" requests auto-pin
            // (still unclaimed), and setting a node name is an explicit pin.
            preferredNodeAuto = false;
            preferredNodeDirty = true;
        }
    }

    /// <summary>
    /// Whether <see cref="PreferredNode"/> holds a pin this trigger claimed automatically
    /// (auto-pin), as opposed to one that was set explicitly. Only meaningful when
    /// <see cref="PreferredNode"/> is a node name.
    /// </summary>
    public bool IsPreferredNodeAuto => preferredNodeAuto;

    string? Spi.INextVersionTrigger.PreferredNode
    {
        get => preferredNode;
        set => PreferredNode = value;
    }

    /// <inheritdoc cref="Spi.INextVersionTrigger.IsPreferredNodeAuto"/>
    bool Spi.INextVersionTrigger.IsPreferredNodeAuto => preferredNodeAuto;

    /// <inheritdoc cref="Spi.INextVersionTrigger.SetPreferredNodeRaw"/>
    void Spi.INextVersionTrigger.SetPreferredNodeRaw(string? value, bool auto, bool markDirty)
    {
        preferredNode = string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        preferredNodeAuto = preferredNode != null && auto;

        // markDirty: false means "synchronize from the trigger's own database row" — the
        // in-memory value now mirrors persistent state, so any earlier dirtiness (e.g. a
        // blob deserializer marking the value changed) is cleared as well.
        preferredNodeDirty = markDirty;
    }

    /// <inheritdoc cref="Spi.INextVersionTrigger.PreferredNodeDirty"/>
    bool Spi.INextVersionTrigger.PreferredNodeDirty => preferredNodeDirty;

    /// <summary>
    /// Get or set the <see cref="JobDataMap" /> that is associated with the
    /// <see cref="ITrigger" />.
    /// <para>
    /// Changes made to this map during job execution are not re-persisted, and
    /// in fact typically result in an illegal state.
    /// </para>
    /// </summary>
    public virtual JobDataMap JobDataMap
    {
        get
        {
            if (jobDataMap == null)
            {
                jobDataMap = new JobDataMap();
            }
            return jobDataMap;
        }

        set => jobDataMap = value;
    }

    /// <summary>
    /// Returns the last UTC time at which the <see cref="ITrigger" /> will fire, if
    /// the Trigger will repeat indefinitely, null will be returned.
    /// <para>
    /// Note that the return time *may* be in the past.
    /// </para>
    /// </summary>
    public abstract DateTimeOffset? FinalFireTimeUtc { get; }

    /// <summary>
    /// Get or set the instruction the <see cref="IScheduler" /> should be given for
    /// handling misfire situations for this <see cref="ITrigger" />- the
    /// concrete <see cref="ITrigger" /> type that you are using will have
    /// defined a set of additional MISFIRE_INSTRUCTION_XXX
    /// constants that may be passed to this method.
    /// <para>
    /// If not explicitly set, the default value is <see cref="Quartz.MisfireInstruction.InstructionNotSet" />.
    /// </para>
    /// </summary>
    /// <seealso cref="Quartz.MisfireInstruction.InstructionNotSet" />
    /// <seealso cref="UpdateAfterMisfire(ICalendar?)" />
    /// <seealso cref="ISimpleTrigger" />
    /// <seealso cref="ICronTrigger" />
    public virtual int MisfireInstruction
    {
        get => misfireInstruction;

        set
        {
            if (!ValidateMisfireInstruction(value))
            {
                throw new ArgumentException("The misfire instruction code is invalid for this type of trigger.");
            }
            misfireInstruction = value;
        }
    }

    /// <summary>
    /// This method should not be used by the Quartz client.
    /// </summary>
    /// <remarks>
    /// Usable by <see cref="IJobStore" />
    /// implementations, in order to facilitate 'recognizing' instances of fired
    /// <see cref="ITrigger" /> s as their jobs complete execution.
    /// </remarks>
    public virtual string FireInstanceId { get; set; } = null!;

    public abstract void SetNextFireTimeUtc(DateTimeOffset? nextFireTime);

    public abstract void SetPreviousFireTimeUtc(DateTimeOffset? previousFireTime);

    /// <summary>
    /// Returns the previous time at which the <see cref="ITrigger" /> fired.
    /// If the trigger has not yet fired, <see langword="null" /> will be returned.
    /// </summary>
    public abstract DateTimeOffset? GetPreviousFireTimeUtc();

    /// <summary>
    /// Gets and sets the date/time on which the trigger must stop firing. This
    /// defines the final boundary for trigger firings &#x8212; the trigger will
    /// not fire after to this date and time. If this value is null, no end time
    /// boundary is assumed, and the trigger can continue indefinitely.
    /// </summary>
    public virtual DateTimeOffset? EndTimeUtc
    {
        get => endTimeUtc;

        set
        {
            DateTimeOffset sTime = StartTimeUtc;

            if (value.HasValue && sTime > value.Value)
            {
                throw new ArgumentException("End time cannot be before start time");
            }

            endTimeUtc = value;
        }
    }

    /// <summary>
    /// The time at which the trigger's scheduling should start.  May or may not
    /// be the first actual fire time of the trigger, depending upon the type of
    /// trigger and the settings of the other properties of the trigger.  However
    /// the first actual first time will not be before this date.
    /// </summary>
    /// <remarks>
    /// Setting a value in the past may cause a new trigger to compute a first
    /// fire time that is in the past, which may cause an immediate misfire
    /// of the trigger.
    /// </remarks>
    public virtual DateTimeOffset StartTimeUtc
    {
        get => startTimeUtc;

        set
        {
            if (EndTimeUtc.HasValue && EndTimeUtc.Value < value)
            {
                throw new ArgumentException("End time cannot be before start time");
            }

            if (!HasMillisecondPrecision)
            {
                // round off millisecond...
                startTimeUtc = value.AddMilliseconds(-value.Millisecond);
            }
            else
            {
                startTimeUtc = value;
            }
        }
    }

    /// <summary>
    /// Tells whether this Trigger instance can handle events
    /// in millisecond precision.
    /// </summary>
    public abstract bool HasMillisecondPrecision
    {
        get;
    }

    /// <summary>
    /// Create a <see cref="ITrigger" /> with no specified name, group, or <see cref="IJobDetail" />.
    /// </summary>
    /// <remarks>
    /// Note that the <see cref="Name" />, <see cref="Group" /> and
    /// the <see cref="JobName" /> and <see cref="JobGroup" /> properties
    /// must be set before the <see cref="ITrigger" /> can be placed into a
    /// <see cref="IScheduler" />.
    /// </remarks>
    protected AbstractTrigger()
    {
        // do nothing...
    }

    /// <summary>
    /// Create a <see cref="ITrigger" /> with the given name, and default group.
    /// </summary>
    /// <remarks>
    /// Note that the <see cref="JobName" /> and <see cref="JobGroup" />
    /// properties must be set before the <see cref="ITrigger" />
    /// can be placed into a <see cref="IScheduler" />.
    /// </remarks>
    /// <param name="name">The name.</param>
    protected AbstractTrigger(string name) : this(name, SchedulerConstants.DefaultGroup)
    {
    }

    /// <summary>
    /// Create a <see cref="ITrigger" /> with the given name, and group.
    /// </summary>
    /// <remarks>
    /// Note that the <see cref="JobName" /> and <see cref="JobGroup" />
    /// properties must be set before the <see cref="ITrigger" />
    /// can be placed into a <see cref="IScheduler" />.
    /// </remarks>
    /// <param name="name">The name.</param>
    /// <param name="group">if <see langword="null" />, Scheduler.DefaultGroup will be used.</param>
    protected AbstractTrigger(string name, string? group)
    {
        Name = name;
        Group = group!;
    }

    /// <summary>
    /// Create a <see cref="ITrigger" /> with the given name, and group.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="group">if <see langword="null" />, Scheduler.DefaultGroup will be used.</param>
    /// <param name="jobName">Name of the job.</param>
    /// <param name="jobGroup">The job group.</param>
    /// <exception cref="ArgumentException"> ArgumentException
    /// if name is null or empty, or the group is an empty string.
    /// </exception>
    protected AbstractTrigger(string name, string group, string jobName, string jobGroup)
    {
        Name = name;
        Group = group;
        JobName = jobName;
        JobGroup = jobGroup;
    }

    /// <summary>
    /// The priority of a <see cref="ITrigger" /> acts as a tie breaker such that if
    /// two <see cref="ITrigger" />s have the same scheduled fire time, then Quartz
    /// will do its best to give the one with the higher priority first access
    /// to a worker thread.
    /// </summary>
    /// <remarks>
    /// If not explicitly set, the default value is <i>5</i>.
    /// </remarks>
    /// <returns></returns>
    /// <see cref="TriggerConstants.DefaultPriority" />
    public virtual int Priority { get; set; } = TriggerConstants.DefaultPriority;

    /// <summary>
    /// This method should not be used by the Quartz client.
    /// </summary>
    /// <remarks>
    /// Called when the <see cref="IScheduler" /> has decided to 'fire'
    /// the trigger (Execute the associated <see cref="IJob" />), in order to
    /// give the <see cref="ITrigger" /> a chance to update itself for its next
    /// triggering (if any).
    /// </remarks>
    /// <seealso cref="JobExecutionException" />
    public abstract void Triggered(ICalendar? cal);


    /// <summary>
    /// This method should not be used by the Quartz client.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called by the scheduler at the time a <see cref="ITrigger" /> is first
    /// added to the scheduler, in order to have the <see cref="ITrigger" />
    /// compute its first fire time, based on any associated calendar.
    /// </para>
    ///
    /// <para>
    /// After this method has been called, <see cref="GetNextFireTimeUtc" />
    /// should return a valid answer.
    /// </para>
    /// </remarks>
    /// <returns>
    /// The first time at which the <see cref="ITrigger" /> will be fired
    /// by the scheduler, which is also the same value <see cref="GetNextFireTimeUtc" />
    /// will return (until after the first firing of the <see cref="ITrigger" />).
    /// </returns>
    public abstract DateTimeOffset? ComputeFirstFireTimeUtc(ICalendar? cal);

    /// <summary>
    /// This method should not be used by the Quartz client.
    /// </summary>
    /// <remarks>
    /// Called after the <see cref="IScheduler" /> has executed the
    /// <see cref="IJobDetail" /> associated with the <see cref="ITrigger" />
    /// in order to get the final instruction code from the trigger.
    /// </remarks>
    /// <param name="context">
    /// is the <see cref="IJobExecutionContext" /> that was used by the
    /// <see cref="IJob" />'s<see cref="IJob.Execute" /> method.</param>
    /// <param name="result">is the <see cref="JobExecutionException" /> thrown by the
    /// <see cref="IJob" />, if any (may be null).
    /// </param>
    /// <returns>
    /// One of the <see cref="SchedulerInstruction"/> members.
    /// </returns>
    /// <seealso cref="SchedulerInstruction" />
    /// <seealso cref="Triggered" />
    public virtual SchedulerInstruction ExecutionComplete(IJobExecutionContext context, JobExecutionException? result)
    {
        if (result != null && result.RefireImmediately)
        {
            return SchedulerInstruction.ReExecuteJob;
        }

        if (result != null && result.UnscheduleFiringTrigger)
        {
            return SchedulerInstruction.SetTriggerComplete;
        }

        if (result != null && result.UnscheduleAllTriggers)
        {
            return SchedulerInstruction.SetAllJobTriggersComplete;
        }

        if (!GetMayFireAgain())
        {
            return SchedulerInstruction.DeleteTrigger;
        }

        return SchedulerInstruction.NoInstruction;
    }

    /// <summary>
    /// Used by the <see cref="IScheduler" /> to determine whether or not
    /// it is possible for this <see cref="ITrigger" /> to fire again.
    /// <para>
    /// If the returned value is <see langword="false" /> then the <see cref="IScheduler" />
    /// may remove the <see cref="ITrigger" /> from the <see cref="IJobStore" />.
    /// </para>
    /// </summary>
    public abstract bool GetMayFireAgain();

    /// <summary>
    /// Returns the next time at which the <see cref="ITrigger" /> is scheduled to fire. If
    /// the trigger will not fire again, <see langword="null" /> will be returned.  Note that
    /// the time returned can possibly be in the past, if the time that was computed
    /// for the trigger to next fire has already arrived, but the scheduler has not yet
    /// been able to fire the trigger (which would likely be due to lack of resources
    /// e.g. threads).
    /// </summary>
    ///<remarks>
    /// The value returned is not guaranteed to be valid until after the <see cref="ITrigger" />
    /// has been added to the scheduler.
    /// </remarks>
    /// <returns></returns>
    public abstract DateTimeOffset? GetNextFireTimeUtc();

    /// <summary>
    /// Returns the next time at which the <see cref="ITrigger" /> will fire,
    /// after the given time. If the trigger will not fire after the given time,
    /// <see langword="null" /> will be returned.
    /// </summary>
    public abstract DateTimeOffset? GetFireTimeAfter(DateTimeOffset? afterTime);

    /// <summary>
    /// Validates the misfire instruction.
    /// </summary>
    /// <param name="misfireInstruction">The misfire instruction.</param>
    /// <returns></returns>
    protected abstract bool ValidateMisfireInstruction(int misfireInstruction);

    /// <summary>
    /// This method should not be used by the Quartz client.
    /// <para>
    /// To be implemented by the concrete classes that extend this class.
    /// </para>
    /// <para>
    /// The implementation should update the <see cref="ITrigger" />'s state
    /// based on the MISFIRE_INSTRUCTION_XXX that was selected when the <see cref="ITrigger" />
    /// was created.
    /// </para>
    /// </summary>
    public abstract void UpdateAfterMisfire(ICalendar? cal);

    /// <summary>
    /// This method should not be used by the Quartz client.
    /// <para>
    /// The implementation should update the <see cref="ITrigger" />'s state
    /// based on the given new version of the associated <see cref="ICalendar" />
    /// (the state should be updated so that it's next fire time is appropriate
    /// given the Calendar's new settings).
    /// </para>
    /// </summary>
    /// <param name="cal"> </param>
    /// <param name="misfireThreshold"></param>
    public abstract void UpdateWithNewCalendar(ICalendar cal, TimeSpan misfireThreshold);

    /// <summary>
    /// Validates whether the properties of the <see cref="IJobDetail" /> are
    /// valid for submission into a <see cref="IScheduler" />.
    /// </summary>
    public virtual void Validate()
    {
        if (name == null)
        {
            throw new SchedulerException("Trigger's name cannot be null");
        }

        if (group == null)
        {
            throw new SchedulerException("Trigger's group cannot be null");
        }

        if (jobName == null)
        {
            throw new SchedulerException("Trigger's related Job's name cannot be null");
        }

        if (jobGroup == null)
        {
            throw new SchedulerException("Trigger's related Job's group cannot be null");
        }
    }

    /// <summary>
    /// Gets a value indicating whether this instance has additional properties
    /// that should be considered when for example saving to database.
    /// </summary>
    /// <remarks>
    /// If trigger implementation has additional properties that need to be saved
    /// with base properties you need to make your class override this property with value true.
    /// Returning true will effectively mean that ADOJobStore needs to serialize
    /// this trigger instance to make sure additional properties are also saved.
    /// </remarks>
    /// <value>
    /// 	<c>true</c> if this instance has additional properties; otherwise, <c>false</c>.
    /// </value>
    public virtual bool HasAdditionalProperties => false;

    /// <summary>
    /// Return a simple string representation of this object.
    /// </summary>
    public override string ToString()
    {
        return
            string.Format(
                CultureInfo.InvariantCulture,
                "Trigger '{0}':  triggerClass: '{1} calendar: '{2}' misfireInstruction: {3} nextFireTime: {4}",
                FullName, GetType().FullName, CalendarName, MisfireInstruction, GetNextFireTimeUtc());
    }

    /// <summary>
    /// Compare the next fire time of this <see cref="ITrigger" /> to that of
    /// another by comparing their keys, or in other words, sorts them
    /// according to the natural (i.e. alphabetical) order of their keys.
    /// </summary>
    /// <param name="other"></param>
    /// <returns></returns>
    public virtual int CompareTo(ITrigger? other)
    {
        if ((other == null || other.Key == null) && Key == null)
        {
            return 0;
        }
        if (other == null || other.Key == null)
        {
            return -1;
        }
        if (Key == null)
        {
            return 1;
        }

        return Key.CompareTo(other.Key);
    }

    /// <summary>
    /// Determines whether the specified <see cref="T:System.Object"></see> is equal to the current <see cref="T:System.Object"></see>.
    /// </summary>
    /// <param name="obj">The <see cref="T:System.Object"></see> to compare with the current <see cref="T:System.Object"></see>.</param>
    /// <returns>
    /// true if the specified <see cref="T:System.Object"></see> is equal to the current <see cref="T:System.Object"></see>; otherwise, false.
    /// </returns>
    public override bool Equals(object? obj)
    {
        return Equals(obj as AbstractTrigger);
    }

    /// <summary>
    /// Trigger equality is based upon the equality of the TriggerKey.
    /// </summary>
    /// <param name="trigger"></param>
    /// <returns>true if the key of this Trigger equals that of the given Trigger</returns>
    public virtual bool Equals(AbstractTrigger? trigger)
    {
        if (trigger?.Key == null || Key == null)
        {
            return false;
        }

        return Key.Equals(trigger.Key);
    }

    /// <summary>
    /// Serves as a hash function for a particular type. <see cref="M:System.Object.GetHashCode"></see> is suitable for use in hashing algorithms and data structures like a hash table.
    /// </summary>
    /// <returns>
    /// A hash code for the current <see cref="T:System.Object"></see>.
    /// </returns>
    public override int GetHashCode()
    {
        if (Key == null)
        {
            return base.GetHashCode();
        }

        return Key.GetHashCode();
    }

    /// <summary>
    /// Whether a store's <see cref="IJobStore.ReplaceTrigger" /> keeps the pause of the trigger this one
    /// replaces: stored paused when that trigger is paused, rather than in the state its groups give it.
    /// </summary>
    /// <remarks>
    /// Only the scheduling-data processor sets it, on a declared trigger it re-applies at a start, so a
    /// redeploy does not resume a trigger an operator paused (#4128). An explicit <c>RescheduleJob</c> never
    /// carries it, and its replacement takes the state its groups and job give it, as it always has. The
    /// in-memory store clears it on the copy it keeps, so a trigger read back does not carry it.
    /// </remarks>
    internal bool KeepsPauseOnReplace
    {
        get => keepsPauseOnReplace;
        set => keepsPauseOnReplace = value;
    }

    /// <summary>
    /// The run state of the stored trigger this one was worked out from, which a store's
    /// <see cref="IJobStore.ReplaceTrigger" /> holds the replace to: a stored trigger that has fired since
    /// is left as it is, and the replace answers that it replaced nothing (#4324).
    /// </summary>
    /// <remarks>
    /// Set by the scheduling-data processor alone, beside <see cref="KeepsPauseOnReplace" />, on a declared
    /// trigger it re-applies at a start: it reads the stored trigger outside the store's lock and works the
    /// replacement's fire times and count out from that read, and another node may fire the trigger in
    /// between. On the answer that nothing was replaced it reads the trigger again and works the replacement
    /// out once more. <see langword="null" /> for any other replace, which overwrites whatever is stored.
    /// The in-memory store clears it on the copy it keeps, as it clears <see cref="KeepsPauseOnReplace" />.
    /// </remarks>
    internal TriggerRunStateAsRead? ReplacesRunStateAsRead
    {
        get => replacesRunStateAsRead;
        set => replacesRunStateAsRead = value;
    }

    /// <summary>
    /// Gives this trigger, a declared one being re-applied over <paramref name="stored" />, the number of
    /// times the stored trigger has fired, when the two are the same kind of trigger on the same schedule
    /// (#4128).
    /// </summary>
    /// <remarks>
    /// A changed schedule, or another kind of trigger, carries nothing: the declaration has said something
    /// new, and its trigger starts fresh.
    /// </remarks>
    /// <param name="stored">The trigger the store holds under the same key.</param>
    /// <returns>Whether the schedules matched, so that the run state was carried.</returns>
    internal bool CarryRunStateFrom(ITrigger stored)
    {
        if (stored is not AbstractTrigger storedTrigger || storedTrigger.GetType() != GetType() || !HasSameScheduleAs(storedTrigger))
        {
            return false;
        }

        CarryTimesTriggeredFrom(storedTrigger);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="other" />, a trigger of the same type, fires on the same schedule as this one:
    /// the fields this kind's schedule builder sets, other than the misfire instruction.
    /// </summary>
    /// <remarks>
    /// The start and end times are not compared. A declared trigger starts when it was built unless it says
    /// otherwise, so its start time is new at every start. A kind that does not override this answers
    /// <see langword="false" />, and its run state is never carried.
    /// </remarks>
    /// <param name="other">A trigger of exactly this one's type.</param>
    internal virtual bool HasSameScheduleAs(AbstractTrigger other)
    {
        return false;
    }

    /// <summary>
    /// Takes the number of times <paramref name="stored" /> has fired, for a kind that counts them and when
    /// this trigger has not counted any of its own.
    /// </summary>
    /// <param name="stored">A trigger of exactly this one's type, on the same schedule.</param>
    internal virtual void CarryTimesTriggeredFrom(AbstractTrigger stored)
    {
    }

    /// <summary>
    /// Whether this trigger, a declared one re-applied over <paramref name="stored" />, would be stored as the
    /// very row <paramref name="stored" /> was read from: the same kind of trigger on the same schedule, with
    /// the same definition and the same fire times and count (#4324).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A store that finds so leaves the row as it is, its state included, so that an acquisition of the
    /// stored trigger is still the acquisition of this one. Re-applying an unchanged declaration is the
    /// common start, and with relative scheduling it works out the stored fire times again.
    /// </para>
    /// <para>
    /// Conservative: what it cannot compare exactly — a job data value of a type that does not compare by
    /// value, a value stored under another type than it was declared with — counts as different, and the
    /// trigger is replaced as it always was. What it leaves out is what a row keeps that no declaration
    /// says: its state, its pause, and a misfire's original fire time. A new field of a trigger belongs here
    /// or in the list <c>TriggerDefinitionComparisonTest</c> keeps of the ones that are not compared.
    /// </para>
    /// </remarks>
    /// <param name="stored">The trigger the store holds under the same key.</param>
    internal bool DescribesSameTriggerAs(AbstractTrigger stored)
    {
        return stored.GetType() == GetType()
               && HasSameScheduleAs(stored)
               && HasSameFireCountAs(stored)
               && Equals(Key, stored.Key)
               && Equals(JobKey, stored.JobKey)
               && string.Equals(Description, stored.Description, StringComparison.Ordinal)
               && string.Equals(CalendarName, stored.CalendarName, StringComparison.Ordinal)
               && Priority == stored.Priority
               && MisfireInstruction == stored.MisfireInstruction
               && StartTimeUtc == stored.StartTimeUtc
               && EndTimeUtc == stored.EndTimeUtc
               && GetNextFireTimeUtc() == stored.GetNextFireTimeUtc()
               && GetPreviousFireTimeUtc() == stored.GetPreviousFireTimeUtc()
               && string.Equals(executionGroup, stored.executionGroup, StringComparison.Ordinal)
               && string.Equals(preferredNode, stored.preferredNode, StringComparison.Ordinal)
               && preferredNodeAuto == stored.preferredNodeAuto
               && HasSameJobData(jobDataMap, stored.jobDataMap);
    }

    /// <summary>
    /// Whether a stored trigger in <paramref name="state" />, as the ADO.NET store names it, is left as it is
    /// when a declaration that describes it exactly is re-applied over it: in every state but the ones a
    /// start stores afresh. Those are <c>ERROR</c>, from which a redeploy that fixes the job brings the
    /// trigger back, and <c>COMPLETE</c>.
    /// </summary>
    internal static bool KeepsStateWhenReappliedUnchanged(string state)
    {
        return state is not (AdoJobStore.AdoConstants.StateError or AdoJobStore.AdoConstants.StateComplete or AdoJobStore.AdoConstants.StateDeleted);
    }

    /// <summary>
    /// <see cref="KeepsStateWhenReappliedUnchanged(string)" /> for a trigger in the in-memory store.
    /// </summary>
    internal static bool KeepsStateWhenReappliedUnchanged(Simpl.InternalTriggerState state)
    {
        return state is not (Simpl.InternalTriggerState.Error or Simpl.InternalTriggerState.Complete);
    }

    /// <summary>
    /// Whether two trigger job data maps hold the same keys with values that compare equal; an empty map
    /// and none at all are the same.
    /// </summary>
    private static bool HasSameJobData(JobDataMap? declared, JobDataMap? stored)
    {
        int count = declared?.Count ?? 0;
        if (count != (stored?.Count ?? 0))
        {
            return false;
        }

        if (count == 0)
        {
            return true;
        }

        foreach (KeyValuePair<string, object?> entry in declared!)
        {
            if (!stored!.TryGetValue(entry.Key, out object? value) || !Equals(entry.Value, value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="stored" />, a trigger of exactly this one's type on the same schedule, has
    /// fired as many times as this one has, for a kind that counts its firings. A kind that does not count
    /// them answers <see langword="true" />.
    /// </summary>
    /// <param name="stored">A trigger of exactly this one's type.</param>
    internal virtual bool HasSameFireCountAs(AbstractTrigger stored)
    {
        return true;
    }

    /// <summary>
    /// Whether two time zones are the same zone, by id: what a store writes and reads a zone back by.
    /// </summary>
    internal static bool SameTimeZone(TimeZoneInfo first, TimeZoneInfo second)
    {
        return string.Equals(first.Id, second.Id, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a new object that is a copy of the current instance.
    /// </summary>
    /// <returns>
    /// A new object that is a copy of this instance.
    /// </returns>
    public virtual ITrigger Clone()
    {
        AbstractTrigger copy = (AbstractTrigger) MemberwiseClone();

        // Shallow copy the jobDataMap.  Note that this means that if a user
        // modifies a value object in this map from the cloned Trigger
        // they will also be modifying this Trigger.
        if (jobDataMap != null)
        {
            copy.jobDataMap = (JobDataMap)jobDataMap.Clone();
        }

        return copy;
    }
}