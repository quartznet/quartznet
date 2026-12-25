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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.Matchers;
using Quartz.Impl.Triggers;
using Quartz.Logging;
using Quartz.Spi;

namespace Quartz.Simpl;

/// <summary>
/// This class implements a <see cref="IJobStore" /> that
/// utilizes RAM as its storage device.
/// <para>
/// As you should know, the ramification of this is that access is extremely
/// fast, but the data is completely volatile - therefore this <see cref="IJobStore" />
/// should not be used if true persistence between program shutdowns is
/// required.
/// </para>
/// </summary>
/// <author>James House</author>
/// <author>Sharada Jambula</author>
/// <author>Marko Lahma (.NET)</author>
public class RAMJobStore : IJobStore, INextVersionJobStore
{
    private readonly Lock lockObject = new();

    private readonly Dictionary<JobKey, JobWrapper> jobsByKey = new Dictionary<JobKey, JobWrapper>();
    private readonly ConcurrentDictionary<TriggerKey, TriggerWrapper> triggersByKey = new ConcurrentDictionary<TriggerKey, TriggerWrapper>();
    private readonly Dictionary<string, Dictionary<JobKey, JobWrapper>> jobsByGroup = new Dictionary<string, Dictionary<JobKey, JobWrapper>>();
    private readonly Dictionary<string, Dictionary<TriggerKey, TriggerWrapper>> triggersByGroup = new Dictionary<string, Dictionary<TriggerKey, TriggerWrapper>>();
    private readonly SortedSet<TriggerWrapper> timeTriggers = new SortedSet<TriggerWrapper>(new TriggerWrapperComparator());
    private readonly Dictionary<string, ICalendar> calendarsByName = new Dictionary<string, ICalendar>();
    private readonly Dictionary<JobKey, List<TriggerWrapper>> triggersByJob = new Dictionary<JobKey, List<TriggerWrapper>>(1000);
    private readonly HashSet<string> pausedTriggerGroups = new HashSet<string>();
    private readonly HashSet<string> pausedJobGroups = new HashSet<string>();
    private readonly HashSet<JobKey> blockedJobs = new HashSet<JobKey>();
    private readonly HashSet<JobKey> resumedJobsInPausedGroups = new HashSet<JobKey>();
    private TimeSpan misfireThreshold = TimeSpan.FromSeconds(5);
    private ISchedulerSignaler signaler = null!;

    /// <summary>
    /// Initializes a new instance of the <see cref="RAMJobStore"/> class.
    /// </summary>
    public RAMJobStore()
    {
        Log = LogProvider.GetLogger(GetType());
    }

    /// <summary>
    /// The time span by which a trigger must have missed its
    /// next-fire-time, in order for it to be considered "misfired" and thus
    /// have its misfire instruction applied.
    /// </summary>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public virtual TimeSpan MisfireThreshold
    {
        get => misfireThreshold;
        set
        {
            if (value.TotalMilliseconds < 1)
            {
                throw new ArgumentException("MisfireThreshold must be larger than 0");
            }
            misfireThreshold = value;
        }
    }

    /// <summary>
    /// How many fires of one trigger in a row may fail before the trigger is set to <c>ERROR</c>, or
    /// <c>0</c> to never set it <c>ERROR</c> for this. Defaults to 5.
    /// </summary>
    /// <remarks>
    /// A fire fails when the trigger's <see cref="ICalendar" />, or a trigger type of your own, throws
    /// while the store moves the trigger on - as it fires, or as its misfire is handled. That trigger is
    /// left as it was and released, and the rest of its batch fires. One that fails every time is
    /// acquired again at once, ahead of its
    /// <see cref="DisallowConcurrentExecutionAttribute" /> job's other triggers, so after this many
    /// failures in a row it is set to <c>ERROR</c> and an error is logged.
    /// <see cref="IScheduler.ResetTriggerFromErrorState" /> brings it back once the cause is fixed. Set
    /// through <c>quartz.jobStore.maxConsecutiveFireFailures</c>, as for the database job store.
    /// </remarks>
    public virtual int MaxConsecutiveFireFailures { get; set; } = 5;

    /// <summary>
    /// The fires of each trigger that have failed in a row, misfire handling included (#3974, #3985).
    /// </summary>
    private readonly Quartz.Impl.AdoJobStore.FireFailureLedger fireFailures = new();

    private static long ftrCtr = SystemTime.UtcNow().Ticks;

    /// <summary>
    /// Gets the fired trigger record id.
    /// </summary>
    /// <returns>The fired trigger record id.</returns>
    protected virtual string GetFiredTriggerRecordId()
    {
        long value = Interlocked.Increment(ref ftrCtr);
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Called by the QuartzScheduler before the <see cref="IJobStore" /> is
    /// used, in order to give the it a chance to Initialize.
    /// </summary>
    public virtual Task Initialize(
        ITypeLoadHelper loadHelper,
        ISchedulerSignaler signaler,
        CancellationToken cancellationToken = default)
    {
        this.signaler = signaler;
        Log.Info("RAMJobStore initialized.");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// the scheduler has started.
    /// </summary>
    public virtual Task SchedulerStarted(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has been paused.
    /// </summary>
    public Task SchedulerPaused(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has resumed after being paused.
    /// </summary>
    public Task SchedulerResumed(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// it should free up all of it's resources because the scheduler is
    /// shutting down.
    /// </summary>
    public virtual Task Shutdown(CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns whether this instance supports persistence.
    /// </summary>
    /// <value></value>
    /// <returns></returns>
    public virtual bool SupportsPersistence => false;

    /// <summary>
    /// Clears (deletes!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar"/>s.
    /// </summary>
    public Task ClearAllSchedulingData(CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // unschedule jobs (delete triggers)
            foreach (string group in new List<string>(triggersByGroup.Keys))
            {
                var keys = GetTriggerKeysInternal(GroupMatcher<TriggerKey>.GroupEquals(group));
                foreach (TriggerKey key in keys)
                {
                    // No orphaned job: the jobs go below, unannounced, as the persistent store clears them, since the
                    // scheduler announces the clearing once.
                    RemoveTriggerInternal(key, removeOrphanedJob: false);
                }
            }
            // delete jobs
            foreach (string group in new List<string>(jobsByGroup.Keys))
            {
                var keys = GetJobKeysInternal(GroupMatcher<JobKey>.GroupEquals(group));
                foreach (JobKey key in keys)
                {
                    RemoveJobInternal(key);
                }
            }
            // delete calendars
            foreach (string name in new List<string>(calendarsByName.Keys))
            {
                RemoveCalendarInternal(name);
            }

            resumedJobsInPausedGroups.Clear();
        }

        return Task.CompletedTask;
    }

    private ILog Log { get; }

    /// <summary>
    /// Store the given <see cref="IJobDetail" /> and <see cref="ITrigger" />.
    /// </summary>
    /// <param name="newJob">The <see cref="IJobDetail" /> to be stored.</param>
    /// <param name="newTrigger">The <see cref="ITrigger" /> to be stored.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual Task StoreJobAndTrigger(
        IJobDetail newJob,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
        StoreJobInternal(newJob, false);
        StoreTriggerInternal(newTrigger, false);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns true if the given job group is paused.
    /// </summary>
    /// <param name="groupName">Job group name</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    public virtual Task<bool> IsJobGroupPaused(
        string groupName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(pausedJobGroups.Contains(groupName));
    }

    /// <summary>
    /// Returns true if the given TriggerGroup is paused.
    /// </summary>
    /// <returns></returns>
    public virtual Task<bool> IsTriggerGroupPaused(
        string groupName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(pausedTriggerGroups.Contains(groupName));
    }

    /// <summary>
    /// Store the given <see cref="IJob" />.
    /// </summary>
    /// <param name="newJob">The <see cref="IJob" /> to be stored.</param>
    /// <param name="replaceExisting">If <see langword="true" />, any <see cref="IJob" /> existing in the
    /// <see cref="IJobStore" /> with the same name and group should be
    /// over-written.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual Task StoreJob(
        IJobDetail newJob,
        bool replaceExisting,
        CancellationToken cancellationToken = default)
    {
        StoreJobInternal(newJob, replaceExisting);
        return Task.CompletedTask;
    }

    private void StoreJobInternal(IJobDetail newJob, bool replaceExisting)
    {
        lock (lockObject)
        {
            if (jobsByKey.TryGetValue(newJob.Key, out var originalJob))
            {
                if (!replaceExisting)
                {
                    throw new ObjectAlreadyExistsException(newJob);
                }

                // update job detail
                originalJob.JobDetail = newJob.Clone();
            }
            else
            {
                // get job group
                if (!jobsByGroup.TryGetValue(newJob.Key.Group, out var grpMap))
                {
                    grpMap = new Dictionary<JobKey, JobWrapper>();
                    jobsByGroup[newJob.Key.Group] = grpMap;
                }

                JobWrapper jw = new JobWrapper(newJob.Clone());

                // add to jobs by group
                grpMap[newJob.Key] = jw;
                // add to jobs by FQN map
                jobsByKey[newJob.Key] = jw;
            }
        }
    }

    /// <summary>
    /// Remove (delete) the <see cref="IJob" /> with the given
    /// name, and any <see cref="ITrigger" /> s that reference
    /// it.
    /// </summary>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="IJob" /> with the given name and
    /// group was found and removed from the store.
    /// </returns>
    public virtual Task<bool> RemoveJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(RemoveJobInternal(jobKey));
    }

    private bool RemoveJobInternal(JobKey jobKey)
    {
        lock (lockObject)
        {
            bool found = false;
            // The job goes below, with its triggers, so their removal must not first remove a non-durable job as their
            // orphan: that would announce JobDeleted from here, and the scheduler announces the deletion it asked for. The
            // persistent store deletes a job's triggers the same way.
            var triggersForJob = GetTriggersForJobInternal(jobKey);
            foreach (IOperableTrigger trigger in triggersForJob)
            {
                RemoveTriggerInternal(trigger.Key, removeOrphanedJob: false);
                found = true;
            }

            found = jobsByKey.Remove(jobKey) || found;
            resumedJobsInPausedGroups.Remove(jobKey);

            if (found)
            {
                if (jobsByGroup.TryGetValue(jobKey.Group, out var grpMap))
                {
                    if (grpMap.Remove(jobKey) && grpMap.Count == 0)
                    {
                        jobsByGroup.Remove(jobKey.Group);
                    }
                }
            }
            return found;
        }
    }

    public Task<bool> RemoveJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            bool allFound = true;
            foreach (JobKey key in jobKeys)
            {
                allFound = RemoveJobInternal(key) && allFound;
            }
            return Task.FromResult(allFound);
        }
    }

    public Task<bool> RemoveTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            bool allFound = true;
            foreach (TriggerKey key in triggerKeys)
            {
                allFound = RemoveTriggerInternal(key) && allFound;
            }
            return Task.FromResult(allFound);
        }
    }

    public Task StoreJobsAndTriggers(
        IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>> triggersAndJobs,
        bool replace,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // make sure there are no collisions...
            if (!replace)
            {
                foreach (var triggersByJob in triggersAndJobs)
                {
                    var job = triggersByJob.Key;

                    if (jobsByKey.ContainsKey(job.Key))
                    {
                        throw new ObjectAlreadyExistsException(job);
                    }
                    foreach (ITrigger trigger in triggersByJob.Value)
                    {
                        if (triggersByKey.ContainsKey(trigger.Key))
                        {
                            throw new ObjectAlreadyExistsException(trigger);
                        }
                    }
                }
            }
            // do bulk add...
            foreach (var triggersByJob in triggersAndJobs)
            {
                StoreJobInternal(triggersByJob.Key, true);
                foreach (ITrigger trigger in triggersByJob.Value)
                {
                    StoreTriggerInternal((IOperableTrigger) trigger, true);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Remove (delete) the <see cref="ITrigger" /> with the
    /// given name.
    /// </summary>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="ITrigger" /> with the given
    /// name and group was found and removed from the store.
    /// </returns>
    public virtual Task<bool> RemoveTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        return RemoveTrigger(triggerKey, true);
    }

    /// <summary>
    /// Store the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="newTrigger">The <see cref="ITrigger" /> to be stored.</param>
    /// <param name="replaceExisting">If <see langword="true" />, any <see cref="ITrigger" /> existing in
    /// the <see cref="IJobStore" /> with the same name and group should
    /// be over-written.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual Task StoreTrigger(
        IOperableTrigger newTrigger,
        bool replaceExisting,
        CancellationToken cancellationToken = default)
    {
        StoreTriggerInternal(newTrigger, replaceExisting);
        return Task.CompletedTask;
    }

    // storePaused: whether the trigger is placed paused whatever its groups say, which a declared trigger
    // re-applied over a paused one asks for (#4128).
    private void StoreTriggerInternal(
        IOperableTrigger newTrigger,
        bool replaceExisting,
        bool storePaused = false)
    {
        lock (lockObject)
        {
            TriggerWrapper tw = new TriggerWrapper((IOperableTrigger) newTrigger.Clone());

            // An instruction to the call storing it, not part of what is stored: a trigger read back and
            // handed to an explicit replace must not keep a pause through it (#4128).
            if (tw.Trigger is AbstractTrigger stored)
            {
                stored.KeepsPauseOnReplace = false;
                stored.ReplacesRunStateAsRead = null;
            }

            if (triggersByKey.ContainsKey(tw.TriggerKey))
            {
                if (!replaceExisting)
                {
                    throw new ObjectAlreadyExistsException(newTrigger);
                }

                // don't delete orphaned job, this trigger has the job anyways
                RemoveTriggerInternal(newTrigger.Key, removeOrphanedJob: false);
            }

            if (!CheckExistsInternal(newTrigger.JobKey))
            {
                throw new JobPersistenceException("The job (" + newTrigger.JobKey +
                                                  ") referenced by the trigger does not exist.");
            }

            // add to triggers by job
            if (!triggersByJob.TryGetValue(tw.JobKey, out var jobList))
            {
                jobList = new List<TriggerWrapper>(1);
                triggersByJob.Add(tw.JobKey, jobList);
            }
            jobList.Add(tw);

            // add to triggers by group
            if (!triggersByGroup.TryGetValue(newTrigger.Key.Group, out var grpMap))
            {
                grpMap = new Dictionary<TriggerKey, TriggerWrapper>();
                triggersByGroup[newTrigger.Key.Group] = grpMap;
            }
            grpMap[newTrigger.Key] = tw;
            // add to triggers by FQN map
            triggersByKey[tw.TriggerKey] = tw;

            if (storePaused ||
                pausedTriggerGroups.Contains(newTrigger.Key.Group) ||
                (pausedJobGroups.Contains(newTrigger.JobKey.Group) && !resumedJobsInPausedGroups.Contains(newTrigger.JobKey)))
            {
                tw.state = InternalTriggerState.Paused;
                if (blockedJobs.Contains(tw.JobKey))
                {
                    tw.state = InternalTriggerState.PausedAndBlocked;
                }
            }
            else if (blockedJobs.Contains(tw.JobKey))
            {
                tw.state = InternalTriggerState.Blocked;
            }
            else
            {
                timeTriggers.Add(tw);
            }
        }
    }

    /// <summary>
    /// Remove (delete) the <see cref="ITrigger" /> with the
    /// given name.
    ///
    /// </summary>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="ITrigger" /> with the given
    /// name and group was found and removed from the store.
    /// </returns>
    /// <param name="key">The <see cref="ITrigger" /> to be removed.</param>
    /// <param name="removeOrphanedJob">Whether to delete orphaned job details from scheduler if job becomes orphaned from removing the trigger.</param>
    protected virtual Task<bool> RemoveTrigger(
        TriggerKey key,
        bool removeOrphanedJob)
    {
        return Task.FromResult(RemoveTriggerInternal(key, removeOrphanedJob));
    }

    private bool RemoveTriggerInternal(TriggerKey key, bool removeOrphanedJob = true)
    {
        lock (lockObject)
        {
            // remove from triggers by FQN map
            var found = triggersByKey.TryRemove(key, out var tw);
            if (tw != null)
            {
                // remove from triggers by group
                if (triggersByGroup.TryGetValue(key.Group, out var grpMap))
                {
                    if (grpMap.Remove(key) && grpMap.Count == 0)
                    {
                        triggersByGroup.Remove(key.Group);
                    }
                }
                //remove from triggers by job
                if (triggersByJob.TryGetValue(tw.JobKey, out var jobList))
                {
                    if (jobList.Remove(tw) && jobList.Count == 0)
                    {
                        triggersByJob.Remove(tw.JobKey);
                    }
                }

                timeTriggers.Remove(tw);

                if (removeOrphanedJob)
                {
                    JobWrapper jw = jobsByKey[tw.JobKey];
                    var trigs = GetTriggersForJobInternal(tw.JobKey);
                    if (trigs.Length == 0 && !jw.JobDetail.Durable)
                    {
                        if (RemoveJobInternal(jw.Key))
                        {
                            signaler.NotifySchedulerListenersJobDeleted(jw.Key).ConfigureAwait(false).GetAwaiter().GetResult();
                        }
                    }
                }
            }
            return found;
        }
    }

    /// <summary>
    /// Replaces the trigger.
    /// </summary>
    /// <remarks>
    /// The replacement's state is decided afresh: paused if its trigger group or job group is paused, blocked
    /// if its job disallows concurrent execution and is running, and waiting otherwise. So a replace resumes a
    /// trigger that was paused on its own. A declared trigger re-applied at a start is the exception: it
    /// keeps an individual pause (#4128), it replaces nothing when the trigger has fired since the read it
    /// was worked out from, and it leaves a trigger it describes exactly as it is, an acquisition included
    /// (#4324).
    /// </remarks>
    /// <param name="triggerKey">The <see cref="TriggerKey"/> of the <see cref="ITrigger" /> to be replaced.</param>
    /// <param name="newTrigger">The new trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public virtual Task<bool> ReplaceTrigger(
        TriggerKey triggerKey,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
        bool found;

        lock (lockObject)
        {
            found = triggersByKey.TryGetValue(triggerKey, out var tw);

            if (found)
            {
                // Validated before anything is removed, so a rejected replacement leaves the store exactly
                // as it was rather than half-deleting the trigger it refused to replace.
                if (!tw!.Trigger.JobKey.Equals(newTrigger.JobKey))
                {
                    throw new JobPersistenceException("New trigger is not related to the same job as the old trigger.");
                }

                // A declared trigger re-applied at a start was worked out from a read of this trigger made
                // outside the lock. Fired since, it is left as the firing left it, and the processor reads it
                // again; the same trigger again is left as it is, acquisition and all (#4324).
                if (newTrigger is AbstractTrigger { KeepsPauseOnReplace: true } reapplied)
                {
                    if (reapplied.ReplacesRunStateAsRead is { } asRead && !asRead.StillDescribes(tw.Trigger))
                    {
                        return Task.FromResult(false);
                    }

                    if (AbstractTrigger.KeepsStateWhenReappliedUnchanged(tw.state) && tw.Trigger is AbstractTrigger stored && reapplied.DescribesSameTriggerAs(stored))
                    {
                        return Task.FromResult(true);
                    }
                }

                // Read before the old trigger goes: a declared trigger re-applied at a start keeps the pause
                // the trigger it replaces has (#4128). Any other replace decides afresh.
                bool keepPause = newTrigger is AbstractTrigger { KeepsPauseOnReplace: true }
                                 && tw.state is InternalTriggerState.Paused or InternalTriggerState.PausedAndBlocked;

                // remove from triggers by FQN map
                triggersByKey.TryRemove(triggerKey, out _);

                // remove from triggers by group
                if (triggersByGroup.TryGetValue(triggerKey.Group, out var grpMap))
                {
                    if (grpMap.Remove(triggerKey) && grpMap.Count == 0)
                    {
                        triggersByGroup.Remove(triggerKey.Group);
                    }
                }

                // remove from triggers by job
                if (triggersByJob.TryGetValue(tw.JobKey, out var jobList))
                {
                    if (jobList.Remove(tw) && jobList.Count == 0)
                    {
                        triggersByJob.Remove(tw.JobKey);
                    }
                }

                timeTriggers.Remove(tw);

                try
                {
                    StoreTriggerInternal(newTrigger, replaceExisting: false, storePaused: keepPause);
                }
                catch (JobPersistenceException)
                {
                    StoreTriggerInternal(tw.Trigger, replaceExisting: false); // put previous trigger back...
                    throw;
                }
            }
        }
        return Task.FromResult(found);
    }

    /// <inheritdoc />
    public virtual Task<bool> UpdateTriggerDetails(
        TriggerKey triggerKey,
        TriggerDetailsUpdate update,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            if (!triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? tw))
            {
                return Task.FromResult(false);
            }

            if (!update.HasDescription && !update.HasPriority && !update.HasJobDataMap
                && !update.HasCalendarName && !update.HasMisfireInstruction && !update.HasPreferredNode)
            {
                return Task.FromResult(true);
            }

            IOperableTrigger trigger = tw.Trigger;

            if (update.HasCalendarName && update.CalendarName is not null)
            {
                if (!calendarsByName.ContainsKey(update.CalendarName))
                {
                    throw new JobPersistenceException($"Calendar '{update.CalendarName}' does not exist.");
                }
            }

            if (update.HasDescription)
            {
                trigger.Description = update.Description;
            }

            if (update.HasPriority)
            {
                // Priority affects SortedSet ordering, must remove/re-add
                bool wasInTimeTriggers = timeTriggers.Remove(tw);
                trigger.Priority = update.Priority;
                if (wasInTimeTriggers)
                {
                    timeTriggers.Add(tw);
                }
            }

            if (update.HasJobDataMap)
            {
                JobDataMap newMap = new JobDataMap();
                if (update.JobDataMap is { Count: > 0 })
                {
                    newMap.PutAll(update.JobDataMap);
                }

                trigger.JobDataMap = newMap;
            }

            if (update.HasCalendarName)
            {
                trigger.CalendarName = update.CalendarName;
            }

            if (update.HasMisfireInstruction)
            {
                trigger.MisfireInstruction = update.MisfireInstruction;
            }

            if (update.HasPreferredNode && trigger is INextVersionTrigger nvtUpdate)
            {
                nvtUpdate.PreferredNode = update.PreferredNode;
            }
        }

        return Task.FromResult(true);
    }

    /// <summary>
    /// Retrieve the <see cref="IJobDetail" /> for the given
    /// <see cref="IJob" />.
    /// </summary>
    /// <returns>
    /// The desired <see cref="IJob" />, or null if there is no match.
    /// </returns>
    public virtual Task<IJobDetail?> RetrieveJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(RetrieveJobInternal(jobKey));
    }

    private IJobDetail? RetrieveJobInternal(JobKey jobKey)
    {
        jobsByKey.TryGetValue(jobKey, out var jw);
        var job = jw?.JobDetail.Clone();
        return job;
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <returns>
    /// The desired <see cref="ITrigger" />, or null if there is no match.
    /// </returns>
    public virtual Task<IOperableTrigger?> RetrieveTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        triggersByKey.TryGetValue(triggerKey, out var tw);
        var trigger = (IOperableTrigger?) tw?.Trigger.Clone();
        return Task.FromResult(trigger);
    }

    /// <summary>
    /// Determine whether a <see cref="ICalendar" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <remarks>
    /// </remarks>
    /// <param name="calName">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a calendar exists with the given identifier</returns>
    public Task<bool> CalendarExists(
        string calName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(calendarsByName.ContainsKey(calName));
    }

    /// <summary>
    /// Determine whether a <see cref="IJob"/> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="jobKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Job exists with the given identifier</returns>
    public Task<bool> CheckExists(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(jobsByKey.ContainsKey(jobKey));
    }

    /// <summary>
    /// Determine whether a <see cref="IJob"/> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="jobKey">the identifier to check for</param>
    /// <returns>
    /// <see langword="true"/> if a job exists with the given identifier; otherwise <see langword="false"/>.
    /// </returns>
    private bool CheckExistsInternal(JobKey jobKey)
    {
        return jobsByKey.ContainsKey(jobKey);
    }

    /// <summary>
    /// Determine whether a <see cref="ITrigger" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="triggerKey">triggerKey the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Trigger exists with the given identifier</returns>
    public Task<bool> CheckExists(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(triggersByKey.ContainsKey(triggerKey));
    }

    /// <summary>
    /// Get the current state of the identified <see cref="ITrigger" />.
    /// </summary>
    /// <seealso cref="TriggerState.Normal" />
    /// <seealso cref="TriggerState.Paused" />
    /// <seealso cref="TriggerState.Complete" />
    /// <seealso cref="TriggerState.Error" />
    /// <seealso cref="TriggerState.Blocked" />
    /// <seealso cref="TriggerState.None"/>
    public virtual Task<TriggerState> GetTriggerState(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        triggersByKey.TryGetValue(triggerKey, out var tw);

        if (tw == null)
        {
            return Task.FromResult(TriggerState.None);
        }
        if (tw.state == InternalTriggerState.Complete)
        {
            return Task.FromResult(TriggerState.Complete);
        }
        if (tw.state == InternalTriggerState.Paused)
        {
            return Task.FromResult(TriggerState.Paused);
        }
        if (tw.state == InternalTriggerState.PausedAndBlocked)
        {
            return Task.FromResult(TriggerState.Paused);
        }
        if (tw.state == InternalTriggerState.Blocked)
        {
            return Task.FromResult(TriggerState.Blocked);
        }
        if (tw.state == InternalTriggerState.Error)
        {
            return Task.FromResult(TriggerState.Error);
        }
        return Task.FromResult(TriggerState.Normal);
    }

    public Task ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // does the trigger exist?
            if (!triggersByKey.TryGetValue(triggerKey, out var tw) || tw.Trigger == null)
            {
                return Task.CompletedTask;
            }

            // is the trigger in error state?
            if (tw.state != InternalTriggerState.Error)
            {
                return Task.CompletedTask;
            }

            if (pausedTriggerGroups.Contains(triggerKey.Group))
            {
                tw.state = InternalTriggerState.Paused;
            }
            else
            {
                tw.state = InternalTriggerState.Waiting;
                timeTriggers.Add(tw);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Store the given <see cref="ICalendar" />.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="calendar">The <see cref="ICalendar" /> to be stored.</param>
    /// <param name="replaceExisting">If <see langword="true" />, any <see cref="ICalendar" /> existing
    /// in the <see cref="IJobStore" /> with the same name and group
    /// should be over-written.</param>
    /// <param name="updateTriggers">If <see langword="true" />, any <see cref="ITrigger" />s existing
    /// in the <see cref="IJobStore" /> that reference an existing
    /// Calendar with the same name with have their next fire time
    /// re-computed with the new <see cref="ICalendar" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ObjectAlreadyExistsException">
    /// A calendar of that name exists and <paramref name="replaceExisting" /> is <see langword="false" />.
    /// </exception>
    /// <exception cref="JobPersistenceException">
    /// The calendar threw while a trigger's next fire time was re-computed. Nothing was changed: the
    /// calendar it was to replace and every trigger are as they were, as the database job store's
    /// transaction leaves them.
    /// </exception>
    public virtual Task StoreCalendar(
        string name,
        ICalendar calendar,
        bool replaceExisting,
        bool updateTriggers,
        CancellationToken cancellationToken = default)
    {
        calendar = calendar.Clone();

        lock (lockObject)
        {
            calendarsByName.TryGetValue(name, out var obj);

            if (obj != null && replaceExisting == false)
            {
                throw new ObjectAlreadyExistsException($"Calendar with name '{name}' already exists.");
            }

            // Worked out in full before anything is changed, because a calendar may throw (#4026).
            List<(TriggerWrapper Wrapper, IOperableTrigger Updated)>? updates = obj != null && updateTriggers
                ? RecomputeForCalendar(name, calendar)
                : null;

            calendarsByName[name] = calendar;

            if (updates != null)
            {
                foreach ((TriggerWrapper tw, IOperableTrigger updated) in updates)
                {
                    // Out of the schedule while its fire time changes, since that is what orders it.
                    bool removed = timeTriggers.Remove(tw);

                    tw.Trigger = updated;

                    if (removed)
                    {
                        timeTriggers.Add(tw);
                    }
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Re-computes, on a copy of each, the next fire time of every trigger that names
    /// <paramref name="calendarName" /> against its replacement, and changes nothing.
    /// </summary>
    /// <remarks>
    /// A throw out of the calendar fails the whole replacement, as a database job store's transaction
    /// would roll it back, and nothing has been changed for it to leave half-done. It is the caller's
    /// failure, not a fire's, so it does not count toward <see cref="MaxConsecutiveFireFailures" />.
    /// </remarks>
    private List<(TriggerWrapper Wrapper, IOperableTrigger Updated)> RecomputeForCalendar(string calendarName, ICalendar calendar)
    {
        List<(TriggerWrapper Wrapper, IOperableTrigger Updated)> updates = new List<(TriggerWrapper Wrapper, IOperableTrigger Updated)>();
        foreach (TriggerWrapper tw in GetTriggerWrappersForCalendar(calendarName))
        {
            IOperableTrigger updated = (IOperableTrigger) tw.Trigger.Clone();
            try
            {
                updated.UpdateWithNewCalendar(calendar, MisfireThreshold);
            }
            catch (Exception e) when (e is not JobPersistenceException and not OperationCanceledException)
            {
                // Worded and wrapped as the database job store's guard words and wraps it.
                throw new JobPersistenceException("Couldn't store calendar: " + e.Message, e);
            }

            updates.Add((tw, updated));
        }

        return updates;
    }

    /// <summary>
    /// Remove (delete) the <see cref="ICalendar" /> with the
    /// given name.
    /// <para>
    /// If removal of the <see cref="ICalendar" /> would result in
    /// <see cref="ITrigger" />s pointing to non-existent calendars, then a
    /// <see cref="JobPersistenceException" /> will be thrown.</para>
    /// </summary>
    /// <param name="calName">The name of the <see cref="ICalendar" /> to be removed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="ICalendar" /> with the given name
    /// was found and removed from the store.
    /// </returns>
    public virtual Task<bool> RemoveCalendar(
        string calName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(RemoveCalendarInternal(calName));
    }

    private bool RemoveCalendarInternal(string calName)
    {
        lock (lockObject)
        {
            int numRefs = 0;
            foreach (TriggerWrapper triggerWrapper in triggersByKey.Values)
            {
                IOperableTrigger trigg = triggerWrapper.Trigger;
                if (trigg.CalendarName != null && trigg.CalendarName.Equals(calName))
                {
                    numRefs++;
                }
            }
            if (numRefs > 0)
            {
                throw new JobPersistenceException("Calender cannot be removed if it referenced by a Trigger!");
            }

            return calendarsByName.Remove(calName);
        }
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="calName">The name of the <see cref="ICalendar" /> to be retrieved.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// The desired <see cref="ICalendar" />, or null if there is no match.
    /// </returns>
    public virtual Task<ICalendar?> RetrieveCalendar(
        string calName,
        CancellationToken cancellationToken = default)
    {
        calendarsByName.TryGetValue(calName, out var calendar);
        calendar = calendar?.Clone();
        return Task.FromResult(calendar);
    }

    /// <summary>
    /// Get the number of <see cref="IJobDetail" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public virtual Task<int> GetNumberOfJobs(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(jobsByKey.Count);
    }

    /// <summary>
    /// Get the number of <see cref="ITrigger" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public virtual Task<int> GetNumberOfTriggers(CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return Task.FromResult(triggersByKey.Count);
        }
    }

    /// <summary>
    /// Get the number of <see cref="ICalendar" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public virtual Task<int> GetNumberOfCalendars(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(calendarsByName.Count);
    }

    /// <summary>
    /// Get the names of all of the <see cref="IJob" /> s that
    /// match the given group matcher.
    /// </summary>
    public virtual Task<IReadOnlyCollection<JobKey>> GetJobKeys(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyCollection<JobKey>>(GetJobKeysInternal(matcher));
    }

    private HashSet<JobKey> GetJobKeysInternal(GroupMatcher<JobKey> matcher)
    {
        lock (lockObject)
        {
            HashSet<JobKey> outList = new HashSet<JobKey>();
            StringOperator op = matcher.CompareWithOperator;
            string compareToValue = matcher.CompareToValue;

            if (Equals(op, StringOperator.Equality))
            {
                jobsByGroup.TryGetValue(compareToValue, out var grpMap);
                if (grpMap != null)
                {
                    foreach (JobWrapper jw in grpMap.Values)
                    {
                        if (jw != null)
                        {
                            outList.Add(jw.JobDetail.Key);
                        }
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, Dictionary<JobKey, JobWrapper>> entry in jobsByGroup)
                {
                    if (op.Evaluate(entry.Key, compareToValue) && entry.Value != null)
                    {
                        foreach (JobWrapper jobWrapper in entry.Value.Values)
                        {
                            if (jobWrapper != null)
                            {
                                outList.Add(jobWrapper.JobDetail.Key);
                            }
                        }
                    }
                }
            }
            return outList;
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="ICalendar" /> s
    /// in the <see cref="IJobStore" />.
    /// <para>
    /// If there are no ICalendars in the given group name, the result should be
    /// a zero-length array (not <see langword="null" />).
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> GetCalendarNames(
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyCollection<string>>(new List<string>(calendarsByName.Keys));
    }

    /// <summary>
    /// Get the names of all of the <see cref="ITrigger" /> s
    /// that have the given group name.
    /// </summary>
    public virtual Task<IReadOnlyCollection<TriggerKey>> GetTriggerKeys(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(GetTriggerKeysInternal(matcher));
    }

    private IReadOnlyCollection<TriggerKey> GetTriggerKeysInternal(GroupMatcher<TriggerKey> matcher)
    {
        lock (lockObject)
        {
            HashSet<TriggerKey>? outList = null;
            StringOperator op = matcher.CompareWithOperator;
            string compareToValue = matcher.CompareToValue;

            if (Equals(op, StringOperator.Equality))
            {
                triggersByGroup.TryGetValue(compareToValue, out var grpMap);
                if (grpMap != null)
                {
                    outList = new HashSet<TriggerKey>();

                    foreach (TriggerWrapper tw in grpMap.Values)
                    {
                        if (tw != null)
                        {
                            outList.Add(tw.Trigger.Key);
                        }
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, Dictionary<TriggerKey, TriggerWrapper>> entry in triggersByGroup)
                {
                    if (op.Evaluate(entry.Key, compareToValue) && entry.Value != null)
                    {
                        if (outList == null)
                        {
                            outList = new HashSet<TriggerKey>();
                        }
                        foreach (TriggerWrapper triggerWrapper in entry.Value.Values)
                        {
                            if (triggerWrapper != null)
                            {
                                outList.Add(triggerWrapper.Trigger.Key);
                            }
                        }
                    }
                }
            }
            return outList ?? new HashSet<TriggerKey>();
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="IJob" />
    /// groups.
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> GetJobGroupNames(
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyCollection<string>>(new List<string>(jobsByGroup.Keys));
    }

    /// <summary>
    /// Get the names of all of the <see cref="ITrigger" /> groups.
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> GetTriggerGroupNames(
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyCollection<string>>(new List<string>(triggersByGroup.Keys));
    }

    /// <summary>
    /// Get all of the Triggers that are associated to the given Job.
    /// <para>
    /// If there are no matches, a zero-length array should be returned.
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<IOperableTrigger>> GetTriggersForJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(GetTriggersForJobInternal(jobKey));
    }

    private IOperableTrigger[] GetTriggersForJobInternal(JobKey jobKey)
    {
        lock (lockObject)
        {
            if (triggersByJob.TryGetValue(jobKey, out var jobList))
            {
                var trigList = new IOperableTrigger[jobList.Count];
                for (var i = 0; i < jobList.Count; i++)
                {
                    trigList[i] = (IOperableTrigger) jobList[i].Trigger.Clone();
                }
                return trigList;
            }
        }

        return Array.Empty<IOperableTrigger>();
    }

    /// <inheritdoc />
    Task<string?> INextVersionJobStore.GetSharedExecutionGroup(
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        lock (lockObject)
        {
            // Read off the stored triggers themselves: nothing is handed out, so nothing is cloned.
            string? shared = null;
            if (triggersByJob.TryGetValue(jobKey, out List<TriggerWrapper>? jobList))
            {
                foreach (TriggerWrapper wrapper in jobList)
                {
                    if (!Core.ManualFiringExecutionGroup.Shares(ref shared, (wrapper.Trigger as INextVersionTrigger)?.ExecutionGroup))
                    {
                        return Task.FromResult<string?>(null);
                    }
                }
            }

            return Task.FromResult(shared);
        }
    }

    /// <inheritdoc />
    Task<IReadOnlyCollection<TriggerKey>> INextVersionJobStore.GetTriggerKeysForJob(
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        return GetTriggerKeysForJob(jobKey, cancellationToken);
    }

    /// <summary>
    /// The keys of the job's own triggers, read off the per-job index: nothing is handed out, so nothing is cloned.
    /// </summary>
    internal virtual Task<IReadOnlyCollection<TriggerKey>> GetTriggerKeysForJob(
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        lock (lockObject)
        {
            if (triggersByJob.TryGetValue(jobKey, out List<TriggerWrapper>? jobList))
            {
                TriggerKey[] keys = new TriggerKey[jobList.Count];
                for (int i = 0; i < jobList.Count; i++)
                {
                    keys[i] = jobList[i].TriggerKey;
                }

                return Task.FromResult<IReadOnlyCollection<TriggerKey>>(keys);
            }
        }

        return Task.FromResult<IReadOnlyCollection<TriggerKey>>(Array.Empty<TriggerKey>());
    }

    /// <summary>
    /// Gets the trigger wrappers for job.
    /// </summary>
    /// <returns></returns>
    protected virtual IEnumerable<TriggerWrapper> GetTriggerWrappersForJob(
        JobKey jobKey)
    {
        lock (lockObject)
        {
            if (triggersByJob.TryGetValue(jobKey, out var jobList))
            {
                return new List<TriggerWrapper>(jobList);
            }
        }

        return new List<TriggerWrapper>();
    }

    /// <summary>
    /// Gets the trigger wrappers for job.
    /// </summary>
    /// <returns></returns>
    /// <remarks>
    /// This method should only be executed while holding the instance level lock.
    /// </remarks>
    private List<TriggerWrapper> GetTriggerWrappersForJobInternal(JobKey jobKey)
    {
        if (triggersByJob.TryGetValue(jobKey, out var jobList))
        {
            return jobList;
        }

        return new List<TriggerWrapper>();
    }

    /// <summary>
    /// Gets the trigger wrappers for calendar.
    /// </summary>
    /// <param name="calName">Name of the cal.</param>
    /// <returns></returns>
    protected virtual IEnumerable<TriggerWrapper> GetTriggerWrappersForCalendar(string calName)
    {
        List<TriggerWrapper> triggerWrappers = [];
        lock (lockObject)
        {
            foreach (var tw in triggersByKey.Values)
            {
                var tcalName = tw.Trigger.CalendarName;
                if (tcalName != null && tcalName.Equals(calName))
                {
                    triggerWrappers.Add(tw);
                }
            }
        }
        return triggerWrappers;
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" /> with the given name.
    /// </summary>
    public virtual Task PauseTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        PauseTriggerInternal(triggerKey);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Moves one trigger into the paused state.
    /// </summary>
    /// <remarks>
    /// Only a trigger that is waiting, acquired or blocked is pausable, which is the set the ADO
    /// store writes PAUSED over. Anything else keeps the state it is in: a completed trigger has
    /// nothing left to pause, a paused one is already there, and a trigger in error is a failure
    /// somebody has to see - pausing its group must not quietly clear it, or
    /// <see cref="ResetTriggerFromErrorState" /> finds nothing left to reset.
    /// </remarks>
    private void PauseTriggerInternal(TriggerKey triggerKey)
    {
        lock (lockObject)
        {
            // does the trigger exist?
            if (!triggersByKey.TryGetValue(triggerKey, out var tw) || tw.Trigger == null)
            {
                return;
            }

            if (tw.state == InternalTriggerState.Blocked)
            {
                tw.state = InternalTriggerState.PausedAndBlocked;
            }
            else if (tw.state == InternalTriggerState.Waiting || tw.state == InternalTriggerState.Acquired)
            {
                tw.state = InternalTriggerState.Paused;
            }
            else
            {
                return;
            }

            timeTriggers.Remove(tw);
        }
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the given group.
    /// <para>
    /// The JobStore should "remember" that the group is paused, and impose the
    /// pause on any new triggers that are added to the group while the group is
    /// paused.
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> PauseTriggers(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(PauseTriggersInternal(matcher));
    }

    private IReadOnlyCollection<string> PauseTriggersInternal(GroupMatcher<TriggerKey> matcher)
    {
        lock (lockObject)
        {
            List<string> matchedGroups = [];

            StringOperator op = matcher.CompareWithOperator;
            if (Equals(op, StringOperator.Equality))
            {
                matchedGroups.Add(matcher.CompareToValue);
            }
            else
            {
                // The group that matched is what gets remembered, not the matcher's own text: a
                // pattern is not a group, and keying the set on it would let the first matching
                // group swallow the pause for every later one.
                foreach (string group in triggersByGroup.Keys)
                {
                    if (op.Evaluate(group, matcher.CompareToValue))
                    {
                        matchedGroups.Add(group);
                    }
                }
            }

            // Every trigger of every matched group is paused, a group that was paused already included, so a
            // trigger resumed on its own inside one is paused again (#4331). That group is in the answer, as on
            // the ADO.NET store.
            foreach (string group in matchedGroups)
            {
                pausedTriggerGroups.Add(group);

                foreach (TriggerKey key in GetTriggerKeysInternal(GroupMatcher<TriggerKey>.GroupEquals(group)))
                {
                    PauseTriggerInternal(key);
                }
            }

            return matchedGroups;
        }
    }

    /// <summary>
    /// Pause the <see cref="IJobDetail" /> with the given
    /// name - by pausing all of its current <see cref="ITrigger" />s.
    /// </summary>
    public virtual Task PauseJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            resumedJobsInPausedGroups.Remove(jobKey);
            var triggersForJob = GetTriggersForJobInternal(jobKey);
            foreach (IOperableTrigger trigger in triggersForJob)
            {
                PauseTriggerInternal(trigger.Key);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Pause all of the <see cref="IJobDetail" />s in the
    /// given group - by pausing all of their <see cref="ITrigger" />s.
    /// <para>
    /// The JobStore should "remember" that the group is paused, and impose the
    /// pause on any new jobs that are added to the group while the group is
    /// paused.
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> PauseJobs(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            List<string> matchedGroups = [];
            StringOperator op = matcher.CompareWithOperator;
            if (Equals(op, StringOperator.Equality))
            {
                matchedGroups.Add(matcher.CompareToValue);
            }
            else
            {
                foreach (string group in jobsByGroup.Keys)
                {
                    if (op.Evaluate(group, matcher.CompareToValue))
                    {
                        matchedGroups.Add(group);
                    }
                }
            }

            // Every job of every matched group is paused, a group that was paused already included, so a
            // job resumed on its own inside one is paused again and no longer counts as resumed (#4331).
            // That group is in the answer, as on the ADO.NET store.
            foreach (string group in matchedGroups)
            {
                resumedJobsInPausedGroups.RemoveWhere(k => k.Group == group);
                pausedJobGroups.Add(group);

                foreach (JobKey jobKey in GetJobKeysInternal(GroupMatcher<JobKey>.GroupEquals(group)))
                {
                    foreach (IOperableTrigger trigger in GetTriggersForJobInternal(jobKey))
                    {
                        PauseTriggerInternal(trigger.Key);
                    }
                }
            }

            return Task.FromResult<IReadOnlyCollection<string>>(matchedGroups);
        }
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="ITrigger" /> with the given key.
    /// </summary>
    /// <remarks>
    /// If the <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </remarks>
    public virtual Task ResumeTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ResumeTriggerInternal(triggerKey);
        return Task.CompletedTask;
    }

    private void ResumeTriggerInternal(TriggerKey triggerKey)
    {
        lock (lockObject)
        {
            // does the trigger exist?
            if (!triggersByKey.TryGetValue(triggerKey, out var tw) || tw.Trigger == null)
            {
                return;
            }

            IOperableTrigger trig = tw.Trigger;

            // if the trigger is not paused resuming it does not make sense...
            if (tw.state != InternalTriggerState.Paused &&
                tw.state != InternalTriggerState.PausedAndBlocked)
            {
                return;
            }

            if (blockedJobs.Contains(trig.JobKey))
            {
                tw.state = InternalTriggerState.Blocked;
            }
            else
            {
                tw.state = InternalTriggerState.Waiting;
            }

            // A calendar that throws leaves the trigger resumed as it was, for acquisition to handle the
            // misfire again, or ERROR if that failure reached the limit; the rest of a group is resumed
            // all the same (#3985).
            TryApplyMisfire(tw, out _);

            if (tw.state == InternalTriggerState.Waiting)
            {
                timeTriggers.Add(tw);
            }
        }
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="ITrigger" />s in the
    /// given group.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> ResumeTriggers(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ResumeTriggersInternal(matcher));
    }

    private IReadOnlyCollection<string> ResumeTriggersInternal(GroupMatcher<TriggerKey> matcher)
    {
        lock (lockObject)
        {
            var groups = new HashSet<string>();
            var keys = GetTriggerKeysInternal(matcher);

            foreach (TriggerKey triggerKey in keys)
            {
                groups.Add(triggerKey.Group);
                if (triggersByKey.TryGetValue(triggerKey, out var tw))
                {
                    string jobGroup = tw.JobKey.Group;
                    if (pausedJobGroups.Contains(jobGroup))
                    {
                        continue;
                    }
                }
                ResumeTriggerInternal(triggerKey);
            }
            // Forget the pause of every group the matcher selects, whichever operator it carries -
            // the pause is recorded per matched group, so a resume that only understood equality
            // would leave the groups a prefix pause recorded paused forever. A group that holds no
            // trigger is resumed by this alone, so it is in the answer too.
            StringOperator op = matcher.CompareWithOperator;
            var matcherGroup = matcher.CompareToValue;
            if (op.Equals(StringOperator.Equality))
            {
                if (pausedTriggerGroups.Remove(matcherGroup))
                {
                    groups.Add(matcherGroup);
                }
            }
            else
            {
                foreach (string group in pausedTriggerGroups.Where(group => op.Evaluate(group, matcherGroup)).ToList())
                {
                    pausedTriggerGroups.Remove(group);
                    groups.Add(group);
                }
            }
            return groups;
        }
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="IJobDetail" /> with
    /// the given name.
    /// <para>
    /// If any of the <see cref="IJob" />'s<see cref="ITrigger" /> s missed one
    /// or more fire-times, then the <see cref="ITrigger" />'s misfire
    /// instruction will be applied.
    /// </para>
    /// </summary>
    public virtual Task ResumeJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            if (pausedJobGroups.Contains(jobKey.Group) && jobsByKey.ContainsKey(jobKey))
            {
                resumedJobsInPausedGroups.Add(jobKey);
            }

            var triggersForJob = GetTriggersForJobInternal(jobKey);
            foreach (IOperableTrigger trigger in triggersForJob)
            {
                ResumeTriggerInternal(trigger.Key);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="IJobDetail" />s
    /// in the given group.
    /// <para>
    /// If any of the <see cref="IJob" /> s had <see cref="ITrigger" /> s that
    /// missed one or more fire-times, then the <see cref="ITrigger" />'s
    /// misfire instruction will be applied.
    /// </para>
    /// </summary>
    public virtual Task<IReadOnlyCollection<string>> ResumeJobs(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            var resumedGroups = new HashSet<string>();
            var keys = GetJobKeysInternal(matcher);

            foreach (string pausedJobGroup in pausedJobGroups)
            {
                if (matcher.CompareWithOperator.Evaluate(pausedJobGroup, matcher.CompareToValue))
                {
                    resumedGroups.Add(pausedJobGroup);
                }
            }

            foreach (string resumedGroup in resumedGroups)
            {
                pausedJobGroups.Remove(resumedGroup);
                resumedJobsInPausedGroups.RemoveWhere(k => k.Group == resumedGroup);
            }

            // A group that was not paused itself can hold jobs that were paused one by one, which are
            // resumed here, so it is in the answer too, as on the ADO.NET store.
            foreach (JobKey key in keys)
            {
                resumedGroups.Add(key.Group);
                var triggers = GetTriggersForJobInternal(key);
                foreach (IOperableTrigger trigger in triggers)
                {
                    ResumeTriggerInternal(trigger.Key);
                }
            }
            return Task.FromResult<IReadOnlyCollection<string>>(resumedGroups);
        }
    }

    /// <summary>
    /// Pause all triggers - equivalent of calling <see cref="PauseTriggers" />
    /// on every group.
    /// <para>
    /// When <see cref="ResumeAll" /> is called (to un-pause), trigger misfire
    /// instructions WILL be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="ResumeAll(CancellationToken)" />
    public virtual Task PauseAll(CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            foreach (string groupName in triggersByGroup.Keys)
            {
                PauseTriggersInternal(GroupMatcher<TriggerKey>.GroupEquals(groupName));
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Resume (un-pause) all triggers - equivalent of calling <see cref="ResumeTriggers" />
    /// on every trigger group and setting all job groups unpaused />.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="PauseAll(CancellationToken)" />
    public virtual Task ResumeAll(CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // TODO need a match all here!
            pausedJobGroups.Clear();
            resumedJobsInPausedGroups.Clear();

            foreach (string groupName in triggersByGroup.Keys)
            {
                ResumeTriggersInternal(GroupMatcher<TriggerKey>.GroupEquals(groupName));
            }

            // make sure we don't have anything left in groups
            pausedTriggerGroups.Clear();
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies the misfire.
    /// </summary>
    /// <param name="tw">The trigger wrapper.</param>
    /// <returns></returns>
    protected virtual bool ApplyMisfire(TriggerWrapper tw)
    {
        DateTimeOffset misfireTime = SystemTime.UtcNow();
        if (MisfireThreshold > TimeSpan.Zero)
        {
            misfireTime = misfireTime.AddMilliseconds(-1 * MisfireThreshold.TotalMilliseconds);
        }

        DateTimeOffset? tnft = tw.Trigger.GetNextFireTimeUtc();
        if (!tnft.HasValue || tnft.Value > misfireTime
                           || tw.Trigger.MisfireInstruction == MisfireInstruction.IgnoreMisfirePolicy)
        {
            return false;
        }

        ICalendar? cal = null;
        if (tw.Trigger.CalendarName != null)
        {
            calendarsByName.TryGetValue(tw.Trigger.CalendarName, out cal);
        }

        signaler.NotifyTriggerListenersMisfired((IOperableTrigger) tw.Trigger.Clone()).ConfigureAwait(false).GetAwaiter().GetResult();

        // Save the original scheduled fire time before misfire handling changes it.
        var originalFireTime = tnft;
        DateTimeOffset policyStarted = SystemTime.UtcNow();

        // The stored trigger as it was, kept only while application code moves it on: a calendar, or a
        // trigger type Quartz did not write. A throw out of either leaves the trigger as it found it, as a
        // fire that fails does, and TryApplyMisfire answers it as a failure of this trigger alone (#3985).
        IOperableTrigger? unapplied = cal != null || !IsQuartzTrigger(tw.Trigger)
            ? (IOperableTrigger) tw.Trigger.Clone()
            : null;

        try
        {
            tw.Trigger.UpdateAfterMisfire(cal);
        }
        catch
        {
            if (unapplied != null)
            {
                tw.Trigger = unapplied;
            }

            throw;
        }

        // A misfire handled ends the trigger's run of failures. One volatile read while nothing has failed.
        fireFailures.Clear(tw.TriggerKey);

        // Only save for "fire now" misfire policies (FireOnceNow, FireNow, RescheduleNowWith*).
        // "Reschedule next" policies (DoNothing, RescheduleNextWith*) set it to a future
        // schedule time, which is the ScheduledFireTimeUtc of the firing it leads to.
        var newFireTime = tw.Trigger.GetNextFireTimeUtc();
        if (tw.Trigger is AbstractTrigger abstractTrigger
            && originalFireTime.HasValue && newFireTime.HasValue
            && originalFireTime.Value != newFireTime.Value
            && AbstractTrigger.MisfirePolicyFiresNow(newFireTime.Value, policyStarted, SystemTime.UtcNow()))
        {
            abstractTrigger.MisfiredFromFireTimeUtc = originalFireTime;
        }

        if (!newFireTime.HasValue)
        {
            tw.state = InternalTriggerState.Complete;
            signaler.NotifySchedulerListenersFinalized(tw.Trigger).ConfigureAwait(false).GetAwaiter().GetResult();
            lock (lockObject)
            {
                timeTriggers.Remove(tw);
            }
        }
        else if (tnft.Equals(newFireTime))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Applies the trigger's misfire policy with <see cref="ApplyMisfire" />, and answers a throw out of it
    /// as a failure of this trigger alone, so that the acquisition pass, completion or resume that
    /// handles it goes on with the rest (#3985).
    /// </summary>
    /// <param name="tw">The trigger wrapper.</param>
    /// <param name="misfired">What <see cref="ApplyMisfire" /> answered, or <see langword="false" /> when it threw.</param>
    /// <returns>
    /// <see langword="false" /> when the policy threw. The trigger is left as it was, to have its misfire
    /// handled again once it is back in the schedule, and the failure counts toward
    /// <see cref="MaxConsecutiveFireFailures" />: the one that reaches it sets the trigger ERROR.
    /// </returns>
    private bool TryApplyMisfire(TriggerWrapper tw, out bool misfired)
    {
        try
        {
            misfired = ApplyMisfire(tw);
            return true;
        }
        catch (Exception e)
        {
            misfired = false;
            Log.ErrorException($"Misfire handling of trigger {tw.TriggerKey} failed; the trigger is left as it was, to be handled again, and the rest goes on without it", e);
            CountFailure(tw, misfire: true);
            return false;
        }
    }

    /// <summary>
    /// Get a handle to the next trigger to be fired, and mark it as 'reserved'
    /// by the calling scheduler.
    /// </summary>
    /// <seealso cref="ITrigger" />
    public virtual Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTriggers(
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        CancellationToken cancellationToken = default)
    {
        return AcquireNextTriggers(noLaterThan, maxCount, timeWindow, executionLimits: null, cancellationToken);
    }

    /// <inheritdoc cref="INextVersionJobStore.AcquireNextTriggers"/>
    public virtual Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTriggers(
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        Dictionary<string, int?>? executionLimits,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            var result = new List<IOperableTrigger>();

            // return empty list if store has no triggers.
            if (timeTriggers.Count == 0)
            {
                return Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(result);
            }

            var acquiredJobKeysForNoConcurrentExec = new HashSet<JobKey>();
            var excludedTriggers = new HashSet<TriggerWrapper>();
            DateTimeOffset batchEnd = noLaterThan;

            // execution limits will be modified during processing
            Dictionary<string, int?>? limitsWorkingCopy = executionLimits != null
                ? new Dictionary<string, int?>(executionLimits, StringComparer.Ordinal)
                : null;

            while (true)
            {
                var tw = timeTriggers.Min;
                if (tw == null)
                {
                    break;
                }
                if (!timeTriggers.Remove(tw))
                {
                    break;
                }

                if (tw.Trigger.GetNextFireTimeUtc() == null)
                {
                    continue;
                }

                if (!TryApplyMisfire(tw, out bool misfired))
                {
                    // Left as it was, and out of this pass, which goes on without it. It goes back with
                    // the triggers the pass passed over, for the next pass to handle, unless the failure
                    // set it ERROR (#3985).
                    if (tw.state == InternalTriggerState.Waiting)
                    {
                        excludedTriggers.Add(tw);
                    }
                    continue;
                }

                if (misfired)
                {
                    if (tw.Trigger.GetNextFireTimeUtc() != null)
                    {
                        timeTriggers.Add(tw);
                    }
                    continue;
                }

                if (tw.Trigger.GetNextFireTimeUtc() > batchEnd)
                {
                    timeTriggers.Add(tw);
                    break;
                }

                // If trigger's job is set as @DisallowConcurrentExecution, and it has already been added to result, then
                // put it back into the timeTriggers set and continue to search for next trigger.
                JobKey jobKey = tw.Trigger.JobKey;
                IJobDetail job = jobsByKey[jobKey].JobDetail;
                if (job.ConcurrentExecutionDisallowed)
                {
                    if (!acquiredJobKeysForNoConcurrentExec.Add(jobKey))
                    {
                        excludedTriggers.Add(tw);
                        continue; // go to next trigger in store.
                    }
                }

                // Check execution group limits
                if (limitsWorkingCopy != null)
                {
                    string? execGroup = (tw.Trigger as INextVersionTrigger)?.ExecutionGroup;
                    if (!ExecutionLimits.CheckExecutionLimits(execGroup, limitsWorkingCopy))
                    {
                        excludedTriggers.Add(tw);
                        continue;
                    }
                }

                tw.state = InternalTriggerState.Acquired;
                tw.Trigger.FireInstanceId = GetFiredTriggerRecordId();
                IOperableTrigger trig = (IOperableTrigger) tw.Trigger.Clone();

                if (result.Count == 0)
                {
                    var now = SystemTime.UtcNow();
                    var nextFireTime = tw.Trigger.GetNextFireTimeUtc().GetValueOrDefault(DateTimeOffset.MinValue);
                    var max = now > nextFireTime ? now : nextFireTime;

                    batchEnd = max + timeWindow;
                }

                result.Add(trig);

                if (result.Count == maxCount)
                {
                    break;
                }
            }

            // If we did excluded triggers to prevent ACQUIRE state due to DisallowConcurrentExecution, we need to add them back to store.
            if (excludedTriggers.Count > 0)
            {
                foreach (var excludedTrigger in excludedTriggers)
                {
                    timeTriggers.Add(excludedTrigger);
                }
            }
            return Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(result);
        }
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler no longer plans to
    /// fire the given <see cref="ITrigger" />, that it had previously acquired
    /// (reserved).
    /// </summary>
    public virtual Task ReleaseAcquiredTrigger(
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            if (triggersByKey.TryGetValue(trigger.Key, out var tw) && tw.state == InternalTriggerState.Acquired)
            {
                tw.state = InternalTriggerState.Waiting;
                timeTriggers.Add(tw);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler is now firing the
    /// given <see cref="ITrigger" /> (executing its associated <see cref="IJob" />),
    /// that it had previously acquired (reserved).
    /// </summary>
    public virtual Task<IReadOnlyCollection<TriggerFiredResult>> TriggersFired(
        IReadOnlyCollection<IOperableTrigger> triggers,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            List<TriggerFiredResult> results = new List<TriggerFiredResult>(triggers.Count);

            foreach (IOperableTrigger trigger in triggers)
            {
                // was the trigger deleted since being acquired?
                if (!triggersByKey.TryGetValue(trigger.Key, out var tw) || tw.Trigger == null)
                {
                    results.Add(new TriggerFiredResult((TriggerFiredBundle?) null));
                    continue;
                }
                // was the trigger completed, paused, blocked, etc. since being acquired?
                if (tw.state != InternalTriggerState.Acquired)
                {
                    results.Add(new TriggerFiredResult((TriggerFiredBundle?) null));
                    continue;
                }

                ICalendar? cal = null;
                if (tw.Trigger.CalendarName != null)
                {
                    calendarsByName.TryGetValue(tw.Trigger.CalendarName, out cal);
                    if (cal == null)
                    {
                        Log.Warn($"Trigger {tw.Trigger.Key} references calendar '{tw.Trigger.CalendarName}', which does not exist - the fire was skipped and the trigger will not run until the calendar is added or the reference is cleared.");
                        results.Add(new TriggerFiredResult((TriggerFiredBundle?) null));
                        continue;
                    }
                }
                DateTimeOffset? prevFireTime = trigger.GetPreviousFireTimeUtc();

                // The stored trigger as it was acquired, kept only while application code is about to
                // advance it: a calendar, or a trigger type Quartz did not write. Either can throw
                // part-way, and a fire that failed must leave the trigger as it found it (#3974).
                IOperableTrigger? unfired = cal != null || !IsQuartzTrigger(tw.Trigger)
                    ? (IOperableTrigger) tw.Trigger.Clone()
                    : null;

                DateTimeOffset? scheduledFireTime = null;
                try
                {
                    // Read saved original fire time (set during ApplyMisfire if a misfire occurred)
                    if (trigger is AbstractTrigger at)
                    {
                        scheduledFireTime = at.MisfiredFromFireTimeUtc;
                        at.MisfiredFromFireTimeUtc = null;
                    }
                    if (tw.Trigger is AbstractTrigger twAt)
                    {
                        twAt.MisfiredFromFireTimeUtc = null;
                    }

                    // in case trigger was replaced between acquiring and firing
                    timeTriggers.Remove(tw);
                    // call triggered on our copy, and the scheduler's copy
                    tw.Trigger.Triggered(cal);
                    trigger.Triggered(cal);
                }
                catch (Exception e)
                {
                    // Nothing above has been recorded yet, so the fire fails alone and the rest of the
                    // batch goes on, as the database job store rolls back only the fire that failed.
                    results.Add(FailFire(tw, unfired, e));
                    continue;
                }

                fireFailures.Clear(tw.TriggerKey);
                //tw.state = TriggerWrapper.STATE_EXECUTING;
                tw.state = InternalTriggerState.Waiting;

                var jobDetail = RetrieveJobInternal(trigger.JobKey);
                TriggerFiredBundle bndle = new TriggerFiredBundle(
                    jobDetail!,
                    trigger,
                    cal,
                    false,
                    SystemTime.UtcNow(),
                    scheduledFireTime ?? trigger.GetPreviousFireTimeUtc(),
                    prevFireTime,
                    trigger.GetNextFireTimeUtc());

                IJobDetail job = bndle.JobDetail;

                if (job.ConcurrentExecutionDisallowed)
                {
                    foreach (TriggerWrapper ttw in GetTriggerWrappersForJobInternal(job.Key))
                    {
                        if (ttw.state == InternalTriggerState.Waiting)
                        {
                            ttw.state = InternalTriggerState.Blocked;
                        }
                        if (ttw.state == InternalTriggerState.Paused)
                        {
                            ttw.state = InternalTriggerState.PausedAndBlocked;
                        }
                        timeTriggers.Remove(ttw);
                    }
                    blockedJobs.Add(job.Key);
                }
                else if (tw.Trigger.GetNextFireTimeUtc() != null)
                {
                    lock (lockObject)
                    {
                        timeTriggers.Add(tw);
                    }
                }

                results.Add(new TriggerFiredResult(bndle));
            }
            return Task.FromResult<IReadOnlyCollection<TriggerFiredResult>>(results);
        }
    }

    /// <summary>
    /// Answers a fire that application code threw out of as a failed result, with the stored trigger as
    /// it was acquired (#3974).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trigger stays reserved and out of the schedule: the scheduler releases a failed result, and
    /// the release puts it back to fire in the next round. Its fire time has not moved, so a trigger whose
    /// every fire fails would lead every round — and keep a
    /// <see cref="DisallowConcurrentExecutionAttribute" /> job's other triggers out of every batch — for
    /// good. After <see cref="MaxConsecutiveFireFailures" /> failures in a row it is set to ERROR instead,
    /// which the release leaves alone, as the database job store does (#3963).
    /// </para>
    /// <para>
    /// Without a copy to put back — a trigger type of Quartz's own with no calendar, which does not
    /// throw — whatever the trigger had advanced stays advanced; the fire still fails alone.
    /// </para>
    /// </remarks>
    private TriggerFiredResult FailFire(TriggerWrapper tw, IOperableTrigger? unfired, Exception exception)
    {
        if (unfired != null)
        {
            tw.Trigger = unfired;
        }

        Log.ErrorException($"Fire of trigger {tw.TriggerKey} failed; the rest of the batch fires without it", exception);

        CountFailure(tw, misfire: false);

        return new TriggerFiredResult(exception);
    }

    /// <summary>
    /// Counts one more failure in a row of application code to move the trigger on - as it fires, or as
    /// its misfire is handled - and sets the trigger ERROR on the one that reaches
    /// <see cref="MaxConsecutiveFireFailures" /> (#3974, #3985).
    /// </summary>
    /// <param name="tw">The trigger whose fire or misfire failed.</param>
    /// <param name="misfire">
    /// Whether the misfire policy failed rather than the fire. Such a failure counts at most once per
    /// <see cref="MisfireThreshold" />: the trigger is first in every acquisition pass, and a busy scheduler
    /// passes every few milliseconds, so a calendar that is briefly unreachable would otherwise park its
    /// trigger before it could recover.
    /// </param>
    private void CountFailure(TriggerWrapper tw, bool misfire)
    {
        if (MaxConsecutiveFireFailures <= 0)
        {
            return;
        }

        // Counted with the trigger's previous fire time as it was before the failure, which only a fire moves.
        DateTimeOffset? previousFireTime = tw.Trigger.GetPreviousFireTimeUtc();
        int failures;
        if (misfire)
        {
            DateTimeOffset now = SystemTime.UtcNow();
            if (fireFailures.MisfireFailuresWithOneMore(tw.TriggerKey, previousFireTime, now, MisfireThreshold) == null)
            {
                return;
            }

            failures = fireFailures.RecordMisfireFailure(tw.TriggerKey, previousFireTime, now);
        }
        else
        {
            failures = fireFailures.RecordFailure(tw.TriggerKey, previousFireTime);
        }

        if (failures >= MaxConsecutiveFireFailures)
        {
            fireFailures.Clear(tw.TriggerKey);
            tw.state = InternalTriggerState.Error;
            Log.Error($"Trigger {tw.TriggerKey} failed to fire {failures} times in a row and is set to ERROR state; ResetTriggerFromErrorState returns it once the cause is fixed");
        }
    }

    /// <summary>
    /// Whether the trigger is exactly one of the types Quartz ships, whose firing runs nothing but
    /// Quartz's own code when it has no calendar. A derived type may override <c>Triggered</c> and do
    /// anything in it.
    /// </summary>
    private static bool IsQuartzTrigger(IOperableTrigger trigger)
    {
        Type type = trigger.GetType();
        return type == typeof(CronTriggerImpl)
            || type == typeof(SimpleTriggerImpl)
            || type == typeof(CalendarIntervalTriggerImpl)
            || type == typeof(DailyTimeIntervalTriggerImpl)
            || type == typeof(RecurrenceTriggerImpl);
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler has completed the
    /// firing of the given <see cref="ITrigger" /> (and the execution its
    /// associated <see cref="IJob" />), and that the <see cref="JobDataMap" />
    /// in the given <see cref="IJobDetail" /> should be updated if the <see cref="IJob" />
    /// is stateful.
    /// </summary>
    public virtual Task TriggeredJobComplete(
        IOperableTrigger trigger,
        IJobDetail jobDetail,
        SchedulerInstruction triggerInstCode,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            triggersByKey.TryGetValue(trigger.Key, out var tw);

            // It's possible that the job is null if:
            //   1- it was deleted during execution
            //   2- RAMJobStore is being used only for volatile jobs / triggers
            //      from the JDBC job store

            if (jobsByKey.TryGetValue(jobDetail.Key, out var jw))
            {
                IJobDetail jd = jw.JobDetail;

                if (jobDetail.PersistJobDataAfterExecution)
                {
                    JobDataMap newData = jobDetail.JobDataMap;
                    if (newData != null)
                    {
                        newData = (JobDataMap) newData.Clone();
                        newData.ClearDirtyFlag();
                    }
                    jd = jd.GetJobBuilder().SetJobData(newData).Build();
                    jw.JobDetail = jd;
                }
                if (jd.ConcurrentExecutionDisallowed)
                {
                    blockedJobs.Remove(jd.Key);

                    List<TriggerWrapper> triggerWrappersForJob = GetTriggerWrappersForJobInternal(jd.Key);

                    // Triggers this completion unblocked that have nothing left to fire. Removing one
                    // mutates the very list being walked, so they are collected and removed afterwards.
                    List<TriggerKey>? finalized = null;

                    for (int i = 0; i < triggerWrappersForJob.Count; i++)
                    {
                        TriggerWrapper ttw = triggerWrappersForJob[i];

                        if (ttw.state == InternalTriggerState.Blocked)
                        {
                            ttw.state = InternalTriggerState.Waiting;

                            // A trigger that sat blocked while the job ran may well have passed a fire
                            // time meanwhile, and nothing else would notice it: acquisition is the only
                            // other place the policy runs, and a blocked trigger is never acquired. So
                            // the trigger would be handed to a caller with a past-due fire time still on
                            // it until then. The ADO store applies the policy as it unblocks
                            // (RecoverUnblockedMisfires, in the same transaction), and this is the same
                            // moment (#3463). One whose calendar throws is left as it was: waiting, for
                            // acquisition to handle again, or ERROR if that failure reached the limit -
                            // and the job's other triggers are let go all the same (#3985).
                            bool handled = TryApplyMisfire(ttw, out _);

                            if (ttw.state == InternalTriggerState.Waiting)
                            {
                                timeTriggers.Add(ttw);
                            }
                            else if (handled)
                            {
                                // Nothing left to fire. The ADO store deletes such a trigger rather than
                                // leaving a COMPLETE row that GetTrigger would keep handing back, so a
                                // one-shot trigger that missed its firing while blocked goes away here too.
                                (finalized ??= new List<TriggerKey>()).Add(ttw.TriggerKey);
                            }
                        }
                        else if (ttw.state == InternalTriggerState.PausedAndBlocked)
                        {
                            // A paused trigger accrues no misfire - pausing is a decision not to fire, and
                            // resuming is what settles the debt - so this one is a state change and nothing more.
                            ttw.state = InternalTriggerState.Paused;
                        }
                    }

                    if (finalized != null)
                    {
                        foreach (TriggerKey finalizedKey in finalized)
                        {
                            RemoveTriggerInternal(finalizedKey);
                        }
                    }

                    signaler.SignalSchedulingChange(null, cancellationToken);
                }
            }
            else
            {
                // even if it was deleted, there may be cleanup to do
                blockedJobs.Remove(jobDetail.Key);
            }

            // check for trigger deleted during execution...
            if (tw != null)
            {
                if (triggerInstCode == SchedulerInstruction.DeleteTrigger)
                {
                    Log.Debug("Deleting trigger");
                    DateTimeOffset? d = trigger.GetNextFireTimeUtc();
                    if (!d.HasValue)
                    {
                        // double check for possible reschedule within job
                        // execution, which would cancel the need to delete...
                        d = tw.Trigger.GetNextFireTimeUtc();
                        if (!d.HasValue)
                        {
                            RemoveTriggerInternal(trigger.Key);
                        }
                        else
                        {
                            Log.Debug("Deleting cancelled - trigger still active");
                        }
                    }
                    else
                    {
                        RemoveTriggerInternal(trigger.Key);
                        signaler.SignalSchedulingChange(null, cancellationToken);
                    }
                }
                else if (triggerInstCode == SchedulerInstruction.SetTriggerComplete)
                {
                    tw.state = InternalTriggerState.Complete;
                    timeTriggers.Remove(tw);
                    signaler.SignalSchedulingChange(null, cancellationToken);
                }
                else if (triggerInstCode == SchedulerInstruction.SetTriggerError)
                {
                    Log.Info($"Trigger {trigger.Key} set to ERROR state.");
                    tw.state = InternalTriggerState.Error;
                    signaler.SignalSchedulingChange(null, cancellationToken);
                }
                else if (triggerInstCode == SchedulerInstruction.SetAllJobTriggersError)
                {
                    Log.Info($"All triggers of Job {trigger.JobKey} set to ERROR state.");
                    SetAllTriggersOfJobToState(trigger.JobKey, InternalTriggerState.Error);
                    signaler.SignalSchedulingChange(null, cancellationToken);
                }
                else if (triggerInstCode == SchedulerInstruction.SetAllJobTriggersComplete)
                {
                    SetAllTriggersOfJobToState(trigger.JobKey, InternalTriggerState.Complete);
                    signaler.SignalSchedulingChange(null, cancellationToken);
                }
                else if (!tw.Trigger.GetNextFireTimeUtc().HasValue)
                {
                    // Every instruction that settles the trigger is above, so what reaches here is a
                    // firing that never happened - one a job listener abandoned, or one the scheduler
                    // could not dispatch - completed with no instruction. That settles nothing about the
                    // schedule of a trigger that can fire again, and for those this branch is not taken.
                    // This one cannot fire again: TriggersFired advanced it and left it with no fire
                    // time, so left here it waits forever, never fired and never removed, and is listed
                    // to an operator as a trigger that will fire (#3507). Nothing left to fire is
                    // finished however the last firing ended, so it goes the way DeleteTrigger sends it.
                    RemoveTriggerInternal(trigger.Key);
                }
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> of the Scheduler instance's Id,
    /// prior to initialize being invoked.
    /// </summary>
    public virtual string InstanceId
    {
        set { }
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> of the Scheduler instance's name,
    /// prior to initialize being invoked.
    /// </summary>
    public virtual string InstanceName
    {
        set { }
    }

    public int ThreadPoolSize
    {
        set { }
    }

    public long EstimatedTimeToReleaseAndAcquireTrigger => 5;

    public bool Clustered => false;

    public virtual TimeSpan GetAcquireRetryDelay(int failureCount) => TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// Sets the state of all triggers of job to specified state.
    /// </summary>
    /// <remarks>
    /// This method should only be executed while holding the instance level lock.
    /// </remarks>
    protected virtual void SetAllTriggersOfJobToState(JobKey jobKey, InternalTriggerState state)
    {
        foreach (TriggerWrapper tw in GetTriggerWrappersForJobInternal(jobKey))
        {
            tw.state = state;
            if (state != InternalTriggerState.Waiting)
            {
                timeTriggers.Remove(tw);
            }
        }
    }

    /// <summary>
    /// Peeks the triggers.
    /// </summary>
    /// <returns></returns>
    protected internal virtual Task<string> PeekTriggers()
    {
        StringBuilder str = new StringBuilder();

        lock (lockObject)
        {
            foreach (TriggerWrapper tw in triggersByKey.Values)
            {
                str.Append(tw.Trigger.Key.Name);
                str.Append("/");
            }

            str.Append(" | ");

            foreach (TriggerWrapper tw in timeTriggers)
            {
                str.Append(tw.Trigger.Key.Name);
                str.Append("->");
            }
        }

        return Task.FromResult(str.ToString());
    }

    /// <seealso cref="IJobStore.GetPausedTriggerGroups" />
    public virtual Task<IReadOnlyCollection<string>> GetPausedTriggerGroups(
        CancellationToken cancellationToken = default)
    {
        var data = new HashSet<string>(pausedTriggerGroups);
        return Task.FromResult<IReadOnlyCollection<string>>(data);
    }
}