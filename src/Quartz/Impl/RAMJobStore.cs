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

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Quartz.Diagnostics;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.Triggers;
using Quartz.Extensibility;

namespace Quartz.Impl;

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
public sealed class RAMJobStore : IJobStore
{
    /// <summary>
    /// The one lock every operation of this store is serialised on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A monitor rather than a <see cref="SemaphoreSlim" /> awaited on, which is what #3674 measured
    /// the cost of: every section it guards is synchronous in-memory work of a microsecond or two —
    /// every <c>await</c> in this file raises <see cref="PendingSignals" /> <em>after</em> the lock —
    /// so an asynchronous wait bought nothing and cost a great deal. Under ten workers on
    /// <c>FireThroughputBenchmark</c>, 64% of <see cref="TriggersFired" /> calls, 41% of
    /// <see cref="TriggeredJobComplete" /> calls and 31% of acquisitions did not complete on the thread
    /// that began them: each of those boxed a state machine, allocated a wait node and cost a
    /// thread-pool hop. 3.x, which has always taken a monitor here, suspends nowhere on that path, and
    /// taking one back is worth about a microsecond and 0.7 KB a firing.
    /// </para>
    /// <para>
    /// The consequence to know about is that <b>a caller waiting for this lock does not observe its
    /// cancellation token</b>. It could not usefully: the wait is bounded by the section in front of
    /// it, which does no I/O and cannot block. Cancellation is still observed everywhere it means
    /// something — the token reaches the store, and the signaler notifications raised after the lock
    /// take it. 3.x behaves the same way, for the same reason.
    /// </para>
    /// </remarks>
    private readonly Lock lockObject = new();

    private readonly ConcurrentDictionary<JobKey, JobWrapper> jobsByKey = [];
    private readonly ConcurrentDictionary<TriggerKey, TriggerWrapper> triggersByKey = new();
    private readonly Dictionary<string, Dictionary<JobKey, JobWrapper>> jobsByGroup = [];
    private readonly Dictionary<string, Dictionary<TriggerKey, TriggerWrapper>> triggersByGroup = [];
    private readonly SortedSet<TriggerWrapper> timeTriggers = new(new TriggerWrapperComparator());
    private readonly ConcurrentDictionary<string, ICalendar> calendarsByName = [];
    /// <summary>
    /// A job's triggers, keyed so that removing one is a hash lookup rather than a walk.
    /// </summary>
    /// <remarks>
    /// It used to be a <see cref="List{T}" />, which made a store holding one durable job behind many
    /// triggers quadratic: every completion of a one-shot trigger walked the whole list to remove it
    /// and then built an array of the remaining keys to ask whether the job had any left. That is
    /// exactly the shape <c>ScheduleJob&lt;TJob, TInput&gt;</c> produces - one durable job per job type
    /// and a trigger per call - so it is the one-off API's steady state rather than an odd arrangement
    /// (#3823). Keyed by <see cref="TriggerKey" /> like <c>triggersByGroup</c> beside it, so storing a
    /// trigger over one of the same key replaces it here exactly as it does in the other indexes.
    /// </remarks>
    private readonly Dictionary<JobKey, Dictionary<TriggerKey, TriggerWrapper>> triggersByJob = [];

    /// <summary>
    /// What <see cref="GetTriggerWrappersForJobNoLock" /> answers for a job with no triggers. Never
    /// written to; its callers only read.
    /// </summary>
    private static readonly Dictionary<TriggerKey, TriggerWrapper> noTriggersForJob = [];
    // Keyed by group, holding what each group's pause recorded: why, who asked, and when.
    private readonly Dictionary<string, PauseInfo?> pausedTriggerGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PauseInfo?> pausedJobGroups = new(StringComparer.Ordinal);
    private readonly HashSet<JobKey> blockedJobs = [];
    private readonly HashSet<JobKey> resumedJobsInPausedGroups = new HashSet<JobKey>();

    /// <summary>
    /// The triggers awaiting each parent trigger's firing, so that settling a completion is a lookup
    /// rather than a scan of every trigger in the store.
    /// </summary>
    /// <remarks>
    /// The ADO store answers the same question with a statement predicated on TRIGGER_STATE and the
    /// two CONTINUES_TRIGGER_ columns; this is the index that makes it cost the same here. A key with
    /// no entry is a trigger nothing waits on, which is nearly all of them, so the map is empty in an
    /// application that uses no continuations.
    /// </remarks>
    private readonly Dictionary<TriggerKey, List<TriggerWrapper>> continuationsByParent = [];

    /// <summary>
    /// The executions each trigger has started that are still running, by fire instance id.
    /// </summary>
    /// <remarks>
    /// Deliberately keyed by <see cref="TriggerKey" /> rather than held on the wrapper: rescheduling a
    /// trigger replaces its wrapper, and an execution already in flight has to survive that. Keying by
    /// fire instance makes a late or duplicated completion a no-op instead of a miscount, and keeps
    /// several concurrent executions of one trigger distinct rather than collapsing them into a count.
    /// This mirrors the ADO store, where the answer comes from FIRED_TRIGGERS rows that likewise outlive
    /// a trigger update.
    /// </remarks>
    private readonly Dictionary<TriggerKey, Dictionary<string, FireInstanceEntry>> executingFireInstances = [];

    /// <summary>
    /// The fire-instance maps no execution is using, kept for the next firing rather than left to the
    /// collector.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A trigger gets one of those maps when a firing starts and no other execution of it is in flight,
    /// and loses it when its last execution completes. An ordinary schedule runs one firing of a trigger
    /// at a time, so that is a dictionary allocated and thrown away on <em>every</em> firing — around
    /// four hundred bytes of the roughly three and a half kilobytes a <c>RAMJobStore</c> firing costs.
    /// Handing it back here instead costs a push and a pop.
    /// </para>
    /// <para>
    /// It cannot grow without bound: a map reaches this stack only after having been live, so the number
    /// in existence is the largest number of triggers that have ever been executing at once, which the
    /// thread pool caps. Only <see cref="ReleaseExecutionNoLock" /> returns one, and only after taking it
    /// out of <see cref="executingFireInstances" /> — the trigger-removal paths drop their maps rather
    /// than pooling them, since a removal is rare beside a firing and a map dropped there is one the next
    /// firing simply allocates. Guarded by the store lock, like everything else here.
    /// </para>
    /// </remarks>
    private readonly Stack<Dictionary<string, FireInstanceEntry>> spareFireInstanceMaps = new();

    /// <summary>
    /// The fires of each trigger that have failed in a row, so that one whose every fire fails is set to
    /// ERROR rather than released and acquired again ahead of everything else for good (#3974). A misfire
    /// whose policy throws counts as one of them (#3985).
    /// </summary>
    private readonly FireFailureLedger fireFailures = new();

    /// <summary>
    /// What one running execution is, beyond its id. The in-memory counterpart of an EXECUTING row of
    /// the ADO store's FIRED_TRIGGERS table, and the source of the <see cref="FireInstance" />s
    /// <see cref="QueryFireInstances" /> reports.
    /// </summary>
    /// <remarks>
    /// <see cref="Progress" /> and <see cref="ProgressMessage" /> are what the execution last reported,
    /// the counterpart of that row's two progress columns: written by
    /// <see cref="UpdateFireInstanceProgress" />, and gone with the entry when the execution completes.
    /// </remarks>
    private readonly record struct FireInstanceEntry(
        JobKey JobKey,
        DateTimeOffset FireTimeUtc,
        DateTimeOffset? ScheduledFireTimeUtc,
        string? ExecutionGroup)
    {
        public int? Progress { get; init; }

        public string? ProgressMessage { get; init; }
    }

    /// <summary>
    /// The instance id of the scheduler this store belongs to, from <see cref="Initialize" />. Reported
    /// on every <see cref="FireInstance" /> the store hands out, so that a listing reads the same way
    /// whichever store answered it — for this store the answer is always this one process.
    /// </summary>
    private string schedulerInstanceId = "";
    private TimeSpan misfireThreshold = TimeSpan.FromSeconds(5);
    private readonly ISchedulerSignaler signaler;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RAMJobStore"/> class.
    /// </summary>
    public RAMJobStore(ILoggerFactory loggerFactory, ISchedulerSignaler signaler, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);

        logger = loggerFactory.CreateLogger<RAMJobStore>();
        this.signaler = signaler;
        this.timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets or sets the time by which a trigger must have missed its next-fire-time, in order for it to
    /// be considered "misfired" and thus have its misfire instruction applied.
    /// </summary>
    /// <value>
    /// The time by which a trigger must have missed its next-fire-time, in order for it to be considered
    /// "misfired" and thus have its misfire instruction applied. The default is <c>5</c> seconds.
    /// </value>
    /// <exception cref="ArgumentException"><paramref name="value"/> represents less than one millisecond.</exception>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan MisfireThreshold
    {
        get => misfireThreshold;
        internal set
        {
            if (value.TotalMilliseconds < 1)
            {
                Throw.ArgumentException("MisfireThreshold must be larger than 0");
            }
            misfireThreshold = value;
        }
    }

    /// <summary>
    /// How many fires of one trigger in a row may fail before it is set to ERROR, or <c>0</c> never to. A
    /// misfire whose policy throws counts as a failed fire.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="InMemoryJobStoreOptions.MaxConsecutiveFireFailures" />, as the
    /// persistent store's is through <see cref="AdoJobStoreOptions.MaxConsecutiveFireFailures" />.
    /// </remarks>
    internal int MaxConsecutiveFireFailures { get; set; } = 5;

    /// <summary>
    /// Applies the in-memory store's options, which every registration that builds this store reads.
    /// </summary>
    internal void Apply(InMemoryJobStoreOptions options)
    {
        MisfireThreshold = options.MisfireThreshold;
        MaxConsecutiveFireFailures = options.MaxConsecutiveFireFailures;
    }

    private static long ftrCtr = TimeProvider.System.GetTimestamp();

    /// <summary>
    /// Gets the fired trigger record id.
    /// </summary>
    /// <returns>The fired trigger record id.</returns>
    private static string GetFiredTriggerRecordId()
    {
        long value = Interlocked.Increment(ref ftrCtr);
        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Called by the QuartzScheduler before the <see cref="IJobStore" /> is
    /// used, in order to give it a chance to Initialize.
    /// </summary>
    public ValueTask Initialize(SchedulerIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);

        schedulerInstanceId = identity.InstanceId;
        logger.StoreInitialized();
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// the scheduler has started.
    /// </summary>
    public ValueTask SchedulerStarted(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has been paused.
    /// </summary>
    public ValueTask SchedulerPaused(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has resumed after being paused.
    /// </summary>
    public ValueTask SchedulerResumed(CancellationToken cancellationToken = default)
    {
        // nothing to do
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// it should free up all of its resources because the scheduler is
    /// shutting down.
    /// </summary>
    public ValueTask Shutdown(CancellationToken cancellationToken = default)
    {
        return default;
    }

    /// <summary>
    /// Returns whether this instance supports persistence.
    /// </summary>
    public bool SupportsPersistence => false;

    /// <inheritdoc />
    /// <remarks>
    /// <see langword="true" />: <see cref="AddTrigger" /> and <see cref="ScheduleJobs" /> place a trigger
    /// asked to be stored paused straight into the paused state, under the lock that stores it.
    /// </remarks>
    public bool SupportsStoringPaused => true;

    /// <summary>
    /// Clears (deletes!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar"/>s.
    /// </summary>
    public async ValueTask Clear(CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;

        lock (lockObject)
        {
            // unschedule jobs (delete triggers)
            foreach (string group in new List<string>(triggersByGroup.Keys))
            {
                var keys = GetTriggerKeysNoLock(GroupMatcher<TriggerKey>.GroupEquals(group));
                foreach (TriggerKey key in keys)
                {
                    // keepDependants, although this is a removal: everything awaiting anything is
                    // about to be removed too, so settling each one would park triggers in error and
                    // announce it, moments before deleting them. And no orphaned job: the jobs go
                    // below, unannounced, as the persistent store clears them, since the scheduler
                    // announces the clearing once.
                    RemoveTriggerNoLock(key, removeOrphanedJob: false, keepExecutions: false, keepDependants: true, ref pending);
                }
            }

            // delete jobs
            foreach (string group in new List<string>(jobsByGroup.Keys))
            {
                var keys = GetJobKeysNoLock(GroupMatcher<JobKey>.GroupEquals(group));
                foreach (JobKey key in keys)
                {
                    RemoveJobNoLock(key, ref pending);
                }
            }

            // delete calendars
            foreach (string name in new List<string>(calendarsByName.Keys))
            {
                RemoveCalendarNoLock(name);
            }

            resumedJobsInPausedGroups.Clear();
            executingFireInstances.Clear();
            continuationsByParent.Clear();
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Store the given <see cref="IJobDetail" /> and <see cref="ITrigger" />.
    /// </summary>
    /// <param name="job">The <see cref="IJobDetail" /> to be stored.</param>
    /// <param name="trigger">The <see cref="ITrigger" /> to be stored.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask ScheduleJob(IJobDetail job, IOperableTrigger trigger, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;

        // One acquisition rather than the two that AddJob followed by AddTrigger took: storing a job
        // with its trigger is one operation, and between the two locks another caller could see the job
        // without the trigger that gives it a reason to exist. The ADO store has always done both
        // inside one ExecuteInLock.
        lock (lockObject)
        {
            // Before the job is stored, so a refused continuation leaves no job behind it either.
            EnsureContinuationParentExistsNoLock(trigger, alsoStored: null);

            AddJobNoLock(job, replace: false);
            AddTriggerNoLock(trigger, replace: false, checkContinuationParent: false, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Store the given <see cref="IJob" />.
    /// </summary>
    /// <param name="job">The <see cref="IJob" /> to be stored.</param>
    /// <param name="options">How to store it; see <see cref="IJobStore.AddJob" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask AddJob(IJobDetail job, AddJobOptions options = default, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            AddJobNoLock(job, options.Replace);
        }

        return default;
    }

    private void AddJobNoLock(IJobDetail job, bool replace)
    {
        var jobKey = job.Key;

        if (jobsByKey.TryGetValue(jobKey, out var originalJob))
        {
            if (!replace)
            {
                Throw.ObjectAlreadyExistsException(job);
            }

            // update job detail
            originalJob.JobDetail = job.Clone();
        }
        else
        {
            // get job group
            if (!jobsByGroup.TryGetValue(jobKey.Group, out var grpMap))
            {
                grpMap = new Dictionary<JobKey, JobWrapper>();
                jobsByGroup[jobKey.Group] = grpMap;
            }

            JobWrapper jw = new JobWrapper(job.Clone());

            // add to jobs by group
            grpMap[jobKey] = jw;
            // add to jobs by FQN map
            jobsByKey[jobKey] = jw;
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
    public async ValueTask<bool> DeleteJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        bool deleted;

        lock (lockObject)
        {
            deleted = RemoveJobNoLock(jobKey, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    private bool RemoveJobNoLock(JobKey jobKey, ref PendingSignals pending)
    {
        bool found = false;
        // The job goes below, with its triggers, so their removal must not first remove a non-durable job as their
        // orphan: that would announce JobDeleted from here, and the scheduler announces the deletion it asked for. The
        // persistent store deletes a job's triggers the same way.
        var triggersForJob = GetTriggerKeysForJobNoLock(jobKey);
        foreach (var key in triggersForJob)
        {
            RemoveTriggerNoLock(key, removeOrphanedJob: false, keepExecutions: false, keepDependants: false, ref pending);
            found = true;
        }

        found = jobsByKey.TryRemove(jobKey, out _) || found;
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

    /// <inheritdoc />
    public async ValueTask<List<JobKey>> DeleteJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        List<JobKey> deleted = new List<JobKey>(jobKeys.Count);

        lock (lockObject)
        {
            foreach (JobKey key in jobKeys)
            {
                if (RemoveJobNoLock(key, ref pending))
                {
                    deleted.Add(key);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <summary>
    /// Deletes the jobs in the matching groups, resolving the keys under the same lock that removes
    /// them so that a job stored meanwhile cannot slip through the gap.
    /// </summary>
    public async ValueTask<List<JobKey>> DeleteJobs(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);

        PendingSignals pending = default;
        List<JobKey> deleted;

        lock (lockObject)
        {
            List<JobKey> matching = GetJobKeysNoLock(matcher);
            deleted = new List<JobKey>(matching.Count);
            foreach (JobKey key in matching)
            {
                if (RemoveJobNoLock(key, ref pending))
                {
                    deleted.Add(key);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <inheritdoc />
    public async ValueTask<List<TriggerKey>> DeleteTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        List<TriggerKey> deleted = new List<TriggerKey>(triggerKeys.Count);

        lock (lockObject)
        {
            foreach (TriggerKey key in triggerKeys)
            {
                if (RemoveTriggerNoLock(key, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending))
                {
                    deleted.Add(key);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <inheritdoc cref="DeleteJobs(GroupMatcher{JobKey}, CancellationToken)" />
    public async ValueTask<List<TriggerKey>> DeleteTriggers(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);

        PendingSignals pending = default;
        List<TriggerKey> deleted;

        lock (lockObject)
        {
            List<TriggerKey> matching = GetTriggerKeysNoLock(matcher);
            deleted = new List<TriggerKey>(matching.Count);
            foreach (TriggerKey key in matching)
            {
                if (RemoveTriggerNoLock(key, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending))
                {
                    deleted.Add(key);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <inheritdoc />
    public async ValueTask ScheduleJobs(IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> triggersAndJobs, ScheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;

        lock (lockObject)
        {
            // make sure there are no collisions...
            if (!options.Replace)
            {
                foreach (var triggersByJob in triggersAndJobs)
                {
                    var job = triggersByJob.Key;

                    if (jobsByKey.ContainsKey(job.Key))
                    {
                        Throw.ObjectAlreadyExistsException(job);
                    }

                    foreach (IOperableTrigger trigger in triggersByJob.Value)
                    {
                        if (triggersByKey.ContainsKey(trigger.Key))
                        {
                            Throw.ObjectAlreadyExistsException(trigger);
                        }
                    }
                }
            }

            // A continuation may wait for a trigger stored beside it in this same call, whichever order
            // the two come in, so its parent is looked for in the batch as well as in the store — and
            // all of them before anything is added, so a refused one leaves the store as it was. The
            // walk up its chain reads a key the batch stores from the batch, which replaces what the
            // store holds under it.
            Dictionary<TriggerKey, IOperableTrigger> batch = new();
            foreach (var triggersByJob in triggersAndJobs)
            {
                foreach (IOperableTrigger trigger in triggersByJob.Value)
                {
                    batch[trigger.Key] = trigger;
                }
            }

            foreach (var triggersByJob in triggersAndJobs)
            {
                foreach (IOperableTrigger trigger in triggersByJob.Value)
                {
                    EnsureContinuationParentExistsNoLock(trigger, batch);
                }
            }

            // One instant for the batch, as the set pauses stamp one.
            PauseInfo? pause = options.Paused ? PauseDetails.Record(options.Pause, timeProvider.GetUtcNow()) : null;

            // do bulk add...
            foreach (var triggersByJob in triggersAndJobs)
            {
                AddJobNoLock(triggersByJob.Key, replace: true);
                foreach (IOperableTrigger trigger in triggersByJob.Value)
                {
                    AddTriggerNoLock(trigger, replace: true, checkContinuationParent: false, ref pending, options.Paused, pause);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Remove (delete) the <see cref="ITrigger" /> with the
    /// given name.
    /// </summary>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="ITrigger" /> with the given
    /// name and group was found and removed from the store.
    /// </returns>
    public ValueTask<bool> DeleteTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        return DeleteTrigger(triggerKey, removeOrphanedJob: true, cancellationToken);
    }

    /// <summary>
    /// Store the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="trigger">The <see cref="ITrigger" /> to be stored.</param>
    /// <param name="options">How to store it; see <see cref="IJobStore.AddTrigger" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask AddTrigger(IOperableTrigger trigger, AddTriggerOptions options = default, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;

        lock (lockObject)
        {
            PauseInfo? pause = options.Paused ? PauseDetails.Record(options.Pause, timeProvider.GetUtcNow()) : null;
            AddTriggerNoLock(trigger, options.Replace, checkContinuationParent: true, ref pending, options.Paused, pause);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<ScheduleTriggerResult> StoreTrigger(IOperableTrigger trigger, TriggerConflict onConflict, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        TriggerConflictResolution.RequireDefined(onConflict, nameof(onConflict));

        PendingSignals pending = default;
        ScheduleOutcome outcome;

        lock (lockObject)
        {
            // Read and decided under the lock the write takes, so two callers storing one key cannot
            // both see it absent.
            if (triggersByKey.TryGetValue(trigger.Key, out TriggerWrapper? existing))
            {
                if (onConflict == TriggerConflict.Throw)
                {
                    Throw.ObjectAlreadyExistsException(trigger);
                }

                if (TriggerConflictResolution.KeepsExisting(onConflict, existing.Trigger.NextFireTimeUtc, trigger.NextFireTimeUtc))
                {
                    return new ScheduleTriggerResult(existing.Trigger.NextFireTimeUtc!.Value, ScheduleOutcome.Kept);
                }

                outcome = ScheduleOutcome.Replaced;
            }
            else
            {
                outcome = ScheduleOutcome.Created;
            }

            AddTriggerNoLock(trigger, replace: true, checkContinuationParent: true, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return new ScheduleTriggerResult(TriggerConflictResolution.FireTimeOf(trigger), outcome);
    }

    // checkContinuationParent: whether a continuation's parent is looked for here. Every caller says
    // which: the batch add has looked already, across the batch as well as the store, and putting a
    // replaced trigger back after a refused replacement is a restore rather than a new wait.
    // storePaused: whether the trigger is placed paused, carrying pause, rather than waiting — the
    // Paused member of the options, honoured under the lock that stores it.
    private void AddTriggerNoLock(
        IOperableTrigger trigger,
        bool replace,
        bool checkContinuationParent,
        ref PendingSignals pending,
        bool storePaused = false,
        PauseInfo? pause = null)
    {
        // Before anything is removed or added, so a refused continuation leaves the store as it was —
        // the trigger it would have replaced included.
        if (checkContinuationParent)
        {
            EnsureContinuationParentExistsNoLock(trigger, alsoStored: null);
        }

        TriggerWrapper tw = new((IOperableTrigger) trigger.Clone());

        // An instruction to the call storing it, not part of what is stored: a trigger read back and handed
        // to another replace must not be held to a read it was never worked out from (#4324).
        if (tw.Trigger is TriggerBase stored)
        {
            stored.ReplacesRunStateAsRead = null;
        }

        // The record of the pause the replaced trigger had, which the replacement keeps if it stays
        // paused, as the ADO store's row does; a replacement stored unpaused has no pause to explain.
        PauseInfo? replacedPause = null;
        if (triggersByKey.TryGetValue(tw.TriggerKey, out TriggerWrapper? replaced))
        {
            replacedPause = replaced.pause;

            if (!replace)
            {
                Throw.ObjectAlreadyExistsException(trigger);
            }

            // Carry the previous fire time over from the trigger being replaced, so that
            // context.PreviousFireTimeUtc does not report "never fired" merely because the schedule was
            // rewritten (#1834). The ADO store has done this since that fix; this store cloned the
            // incoming trigger and dropped the old wrapper, so the two disagreed.
            if (tw.Trigger.PreviousFireTimeUtc is null && replaced.Trigger.PreviousFireTimeUtc is not null)
            {
                tw.Trigger.PreviousFireTimeUtc = replaced.Trigger.PreviousFireTimeUtc;
            }

            // don't delete orphaned job, this trigger has the job anyways
            RemoveTriggerNoLock(tw.TriggerKey, removeOrphanedJob: false, keepExecutions: true, keepDependants: true, ref pending);
        }

        if (!jobsByKey.ContainsKey(tw.JobKey))
        {
            Throw.JobPersistenceException($"The job ({tw.JobKey}) referenced by the trigger does not exist.");
        }

        // add to triggers by job
        if (!triggersByJob.TryGetValue(tw.JobKey, out var jobTriggers))
        {
            jobTriggers = new Dictionary<TriggerKey, TriggerWrapper>(1);
            triggersByJob.Add(tw.JobKey, jobTriggers);
        }

        jobTriggers[tw.TriggerKey] = tw;

        // add to triggers by group
        if (!triggersByGroup.TryGetValue(tw.TriggerKey.Group, out var grpMap))
        {
            grpMap = new Dictionary<TriggerKey, TriggerWrapper>();
            triggersByGroup[tw.TriggerKey.Group] = grpMap;
        }

        grpMap[tw.TriggerKey] = tw;
        // add to triggers by FQN map
        triggersByKey[tw.TriggerKey] = tw;

        // A continuation waits, whatever else is true of it: a paused group and a blocked job are
        // decided again when the parent releases it, and neither is a reason to make it schedulable
        // now. It is kept out of timeTriggers, which is what makes acquisition unable to see it.
        if (tw.Trigger.Continuation.Parent is { } parent)
        {
            tw.state = StoredTriggerState.Awaiting;
            AddContinuationNoLock(parent, tw);
            return;
        }

        PlaceScheduledTriggerNoLock(tw, storePaused);
        if (storePaused)
        {
            // The trigger's own record, which GetTriggerPause answers before any group's.
            tw.pause = pause;
        }
        else if (tw.state is StoredTriggerState.Paused or StoredTriggerState.PausedBlocked)
        {
            tw.pause = replacedPause;
        }
    }

    /// <summary>
    /// Refuses a trigger whose continuation waits for a trigger this store does not hold, or whose chain
    /// of parents leads back to it.
    /// </summary>
    /// <remarks>
    /// Either would wait for a firing that can never happen — a misspelled parent, a one-shot parent
    /// that has already fired and been deleted, or a parent that waits, however far up, for this
    /// trigger (#4416) — and a trigger held in <see cref="StoredTriggerState.Awaiting" /> with nothing to
    /// release it is one nobody notices. See <see cref="ContinuationChainWalk" />.
    /// </remarks>
    /// <param name="trigger">The trigger about to be stored.</param>
    /// <param name="alsoStored">
    /// Triggers being stored in the same operation, by key, which count as present and are read in
    /// place of what the store holds under their keys; <see langword="null" /> when there are none.
    /// </param>
    /// <param name="replaced">
    /// A stored trigger the operation removes, which counts as absent; <see langword="null" /> when there
    /// is none.
    /// </param>
    private void EnsureContinuationParentExistsNoLock(
        IOperableTrigger trigger,
        Dictionary<TriggerKey, IOperableTrigger>? alsoStored,
        TriggerKey? replaced = null)
    {
        if (trigger.Continuation.Parent is not { } parent)
        {
            return;
        }

        ContinuationChainWalk walk = new(trigger.Key, parent);
        ContinuationLink link = ContinuationLinkNoLock(parent, alsoStored, replaced);
        if (!link.Held)
        {
            Throw.ObjectDoesNotExistException(trigger, parent);
        }

        while (link.WaitsFor is { } next && walk.Advance(next))
        {
            link = ContinuationLinkNoLock(next, alsoStored, replaced);
        }
    }

    /// <summary>
    /// The trigger under <paramref name="key" /> as the store will hold it once the operation is done,
    /// and what it waits for.
    /// </summary>
    /// <remarks>
    /// Only a trigger in <see cref="StoredTriggerState.Awaiting" /> waits. A released one has forgotten
    /// its parent, and one parked in <see cref="StoredTriggerState.Error" /> because its parent was
    /// deleted still names it but is run, not put back to wait, when it is reset.
    /// </remarks>
    private ContinuationLink ContinuationLinkNoLock(
        TriggerKey key,
        Dictionary<TriggerKey, IOperableTrigger>? alsoStored,
        TriggerKey? replaced)
    {
        if (alsoStored is not null && alsoStored.TryGetValue(key, out IOperableTrigger? stored))
        {
            return new ContinuationLink(Held: true, stored.Continuation.Parent);
        }

        if (key.Equals(replaced) || !triggersByKey.TryGetValue(key, out TriggerWrapper? tw))
        {
            return ContinuationLink.NotHeld;
        }

        return new ContinuationLink(
            Held: true,
            tw.state == StoredTriggerState.Awaiting ? tw.Trigger.Continuation.Parent : null);
    }

    /// <summary>
    /// Gives a trigger that is joining the schedule the state any trigger stored at this moment would
    /// have: paused if its group is, blocked if its job disallows concurrent execution and is running,
    /// and otherwise waiting, in <see cref="timeTriggers" /> where acquisition can see it.
    /// </summary>
    /// <remarks>
    /// Shared by a trigger being stored and a continuation being released, because a release is the
    /// moment a continuation joins the schedule and nothing about that moment is different for it.
    /// </remarks>
    /// <param name="tw">The trigger joining the schedule.</param>
    /// <param name="paused">Whether it is stored paused whatever its groups say.</param>
    private void PlaceScheduledTriggerNoLock(TriggerWrapper tw, bool paused = false)
    {
        bool jobBlocked = blockedJobs.Contains(tw.JobKey);

        if (paused || IsTriggerGroupPausedNoLock(tw))
        {
            tw.state = jobBlocked ? StoredTriggerState.PausedBlocked : StoredTriggerState.Paused;
        }
        else if (jobBlocked)
        {
            tw.state = StoredTriggerState.Blocked;
        }
        else
        {
            tw.state = StoredTriggerState.Waiting;
            timeTriggers.Add(tw);
        }
    }

    /// <summary>
    /// Whether the trigger is in a group that is paused, either directly or through its job's group.
    /// </summary>
    /// <remarks>
    /// A job group resumed for this particular job does not count as paused, which is what
    /// <c>resumedJobsInPausedGroups</c> records.
    /// </remarks>
    private bool IsTriggerGroupPausedNoLock(TriggerWrapper tw)
    {
        return pausedTriggerGroups.ContainsKey(tw.TriggerKey.Group)
               || (pausedJobGroups.ContainsKey(tw.JobKey.Group) && !resumedJobsInPausedGroups.Contains(tw.JobKey));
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
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<bool> DeleteTrigger(TriggerKey key, bool removeOrphanedJob, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        bool deleted;

        lock (lockObject)
        {
            deleted = RemoveTriggerNoLock(key, removeOrphanedJob, keepExecutions: false, keepDependants: false, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    // keepExecutions: whether executions already started under this key survive. A trigger being replaced
    // keeps them, whether in place or through ReplaceTrigger, matching the ADO store, where a replacement
    // leaves the trigger's fired-trigger rows alone and only a removal deletes them (#3759).
    //
    // keepDependants: whether the triggers awaiting this one survive. A replacement under the same key
    // keeps them for the same reason — the trigger still exists and will still fire — while a removal, or
    // a replacement under another key, means the firing they are waiting for is never going to happen, so
    // they are settled here instead.
    //
    // There is no default for either: every caller says which.
    private bool RemoveTriggerNoLock(TriggerKey key, bool removeOrphanedJob, bool keepExecutions, bool keepDependants, ref PendingSignals pending)
    {
        if (!keepExecutions)
        {
            executingFireInstances.Remove(key);
        }

        if (!keepDependants)
        {
            SettleContinuationsOfDeletedParentNoLock(key, ref pending);
        }

        // remove from triggers by FQN map
        var found = triggersByKey.TryRemove(key, out var tw);
        if (tw is not null)
        {
            RemoveContinuationNoLock(tw);

            // remove from triggers by group
            if (triggersByGroup.TryGetValue(key.Group, out var grpMap))
            {
                if (grpMap.Remove(key) && grpMap.Count == 0)
                {
                    triggersByGroup.Remove(key.Group);
                }
            }

            //remove from triggers by job
            if (triggersByJob.TryGetValue(tw.JobKey, out var jobTriggers))
            {
                if (jobTriggers.Remove(tw.TriggerKey) && jobTriggers.Count == 0)
                {
                    triggersByJob.Remove(tw.JobKey);
                }
            }

            timeTriggers.Remove(tw);

            if (removeOrphanedJob)
            {
                JobWrapper jw = jobsByKey[tw.JobKey];

                // Whether the job has any triggers left, asked of the index rather than of an array of
                // their keys: the entry above is dropped when its last trigger goes, so an absent entry
                // is an orphaned job. Materialising the keys here cost an array of every other trigger
                // of the job on every completion that deletes one (#3823).
                if (!triggersByJob.ContainsKey(tw.JobKey) && !jw.JobDetail.Durable && RemoveJobNoLock(jw.Key, ref pending))
                {
                    pending.RecordJobDeleted(jw.Key);
                }
            }
        }

        return found;
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Continuations
    //
    // A trigger carrying a Continuation is held in Awaiting and kept out of timeTriggers, so nothing
    // acquires it and no misfire accrues. Its parent's completion settles it, under the same lock as
    // the rest of that completion: a matching outcome releases it into the ordinary schedule and any
    // other outcome deletes it. The ADO store does the same inside the completion's transaction.
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Records that <paramref name="tw" /> is waiting for <paramref name="parent" />'s firing.
    /// </summary>
    private void AddContinuationNoLock(TriggerKey parent, TriggerWrapper tw)
    {
        if (!continuationsByParent.TryGetValue(parent, out List<TriggerWrapper>? awaiting))
        {
            awaiting = new List<TriggerWrapper>(1);
            continuationsByParent[parent] = awaiting;
        }

        awaiting.Add(tw);
    }

    /// <summary>
    /// Records that <paramref name="tw" /> is no longer waiting for anything — because it was
    /// released, discarded, parked or removed.
    /// </summary>
    /// <remarks>
    /// This is what makes settlement one-shot: a trigger the parent has already settled is out of the
    /// index, so the parent's next firing finds nothing. The ADO store gets the same guarantee from
    /// its statements naming AWAITING, which a settled row no longer holds.
    /// </remarks>
    private void RemoveContinuationNoLock(TriggerWrapper tw)
    {
        if (tw.Trigger.Continuation.Parent is not { } parent
            || !continuationsByParent.TryGetValue(parent, out List<TriggerWrapper>? awaiting))
        {
            return;
        }

        if (awaiting.Remove(tw) && awaiting.Count == 0)
        {
            continuationsByParent.Remove(parent);
        }
    }

    /// <summary>
    /// Settles every trigger awaiting <paramref name="parent" /> against the outcome its firing
    /// reached.
    /// </summary>
    private void SettleContinuationsNoLock(TriggerKey parent, ExecutionOutcome outcome, ref PendingSignals pending)
    {
        // NotExecuted satisfies nothing: the occurrence did not happen, so the triggers waiting on it
        // are waiting for a firing that still has to come.
        if (Continuation.ConditionFor(outcome) is not { } satisfied
            || !continuationsByParent.TryGetValue(parent, out List<TriggerWrapper>? awaiting))
        {
            return;
        }

        // Over a copy: both branches below write to the very list being walked.
        foreach (TriggerWrapper tw in awaiting.ToArray())
        {
            if (tw.state != StoredTriggerState.Awaiting)
            {
                continue;
            }

            if (tw.Trigger.Continuation.When.HasFlag(satisfied))
            {
                ReleaseContinuationNoLock(tw, ref pending);
            }
            else
            {
                DiscardContinuationNoLock(tw, ref pending);
            }
        }
    }

    /// <summary>
    /// Settles every trigger awaiting a parent that has just been deleted.
    /// </summary>
    /// <remarks>
    /// The firing they are waiting for is never going to happen, and no outcome can be reported for
    /// it. A trigger that did not care how it ended — <see cref="ContinuationCondition.OnAnyOutcome" />
    /// — is released anyway; anything narrower asked a question that now has no answer, so it is
    /// parked in <see cref="StoredTriggerState.Error" /> for an operator to see and reset rather than
    /// deleted behind their back.
    /// </remarks>
    private void SettleContinuationsOfDeletedParentNoLock(TriggerKey parent, ref PendingSignals pending)
    {
        if (!continuationsByParent.TryGetValue(parent, out List<TriggerWrapper>? awaiting))
        {
            return;
        }

        foreach (TriggerWrapper tw in awaiting.ToArray())
        {
            if (tw.state != StoredTriggerState.Awaiting)
            {
                continue;
            }

            if (tw.Trigger.Continuation.When == ContinuationCondition.OnAnyOutcome)
            {
                ReleaseContinuationNoLock(tw, ref pending);
            }
            else
            {
                RemoveContinuationNoLock(tw);
                tw.state = StoredTriggerState.Error;
                logger.TriggerSetToError(tw.TriggerKey);
                pending.RecordTriggerInError(tw.TriggerKey);
            }
        }
    }

    /// <summary>
    /// Moves an awaiting trigger into the ordinary schedule, firing at the later of now and its start
    /// time — which is what keeps <see cref="ITrigger.StartTimeUtc" /> a floor rather than a schedule —
    /// or at its calendar's next included instant after that. A trigger whose end time has passed by
    /// then has no firing left, and is discarded instead.
    /// </summary>
    private void ReleaseContinuationNoLock(TriggerWrapper tw, ref PendingSignals pending)
    {
        RemoveContinuationNoLock(tw);

        ICalendar? calendar = null;
        if (tw.Trigger.CalendarName is { } calendarName)
        {
            calendarsByName.TryGetValue(calendarName, out calendar);
        }

        if (Continuation.ReleaseFireTime(tw.Trigger, calendar, timeProvider.GetUtcNow()) is not { } fireTime)
        {
            DiscardContinuationNoLock(tw, ref pending);
            return;
        }

        ForgetContinuation(tw);
        tw.Trigger.NextFireTimeUtc = fireTime;

        // The wait is over, and the trigger joins the schedule the way a trigger stored at this moment
        // would: a group paused while it waited keeps it paused — the release is not somebody resuming
        // the group — and a job that disallows concurrent execution and is running right now keeps it
        // blocked, for that execution's completion to let go like any other trigger of the job.
        PlaceScheduledTriggerNoLock(tw);

        pending.RecordSchedulingChange();
    }

    /// <summary>
    /// Makes a trigger whose wait is over an ordinary one: it no longer names the parent, so a listing
    /// reports it waiting for nothing, <see cref="ITrigger.GetTriggerBuilder" /> does not re-arm the
    /// wait, and resetting it from an error later keeps its schedule rather than treating it as parked.
    /// </summary>
    /// <remarks>
    /// Called once the trigger is out of <see cref="continuationsByParent" />, which is keyed by the
    /// parent this clears. A trigger that is not a <see cref="TriggerBase" /> carries no continuation it
    /// could be released from — <see cref="ITrigger.Continuation" /> answers none for it by default.
    /// </remarks>
    private static void ForgetContinuation(TriggerWrapper tw)
    {
        if (tw.Trigger is TriggerBase trigger)
        {
            trigger.Continuation = Continuation.None;
        }
    }

    /// <summary>
    /// Deletes an awaiting trigger that has no firing left: its parent ended in a way its condition did
    /// not name, or its end time is behind the instant a release would have fired it at.
    /// </summary>
    /// <remarks>
    /// The triggers waiting on this one are discarded with it, and theirs with them: this trigger never
    /// runs, so no outcome any of them waits for can happen. That is what separates a discard from a
    /// deletion, whose dependants <see cref="SettleContinuationsOfDeletedParentNoLock" /> parks or
    /// releases — a parent somebody removed is a question an operator has to answer, and this is not.
    /// The trigger leaves the store before its dependants are visited, so a chain that loops back on
    /// itself ends rather than coming round again.
    /// </remarks>
    private void DiscardContinuationNoLock(TriggerWrapper tw, ref PendingSignals pending)
    {
        RemoveContinuationNoLock(tw);

        // Announced before the removal, so the listeners are handed a trigger the store still has.
        pending.RecordFinalized(tw.Trigger);
        RemoveTriggerNoLock(tw.TriggerKey, removeOrphanedJob: true, keepExecutions: false, keepDependants: true, ref pending);

        if (continuationsByParent.TryGetValue(tw.TriggerKey, out List<TriggerWrapper>? dependants))
        {
            // Over a copy: each discard takes its trigger out of the very list being walked.
            foreach (TriggerWrapper dependant in dependants.ToArray())
            {
                if (dependant.state == StoredTriggerState.Awaiting)
                {
                    DiscardContinuationNoLock(dependant, ref pending);
                }
            }
        }
    }

    /// <summary>
    /// Replaces one trigger with another for the same job, keeping the job and every other trigger of
    /// it as they are.
    /// </summary>
    /// <remarks>
    /// The replacement must name the same job: a trigger that pointed somewhere else would move work
    /// from one job to another under a call that says it is replacing a schedule. The replacement's state
    /// is decided afresh, as in the ADO store: paused if its trigger group or job group is paused, blocked
    /// if its job disallows concurrent execution and is running, and waiting otherwise. So a replace resumes
    /// a trigger that was paused on its own, which is the store contract and Java's. One that stays paused
    /// because a group is keeps the record of its pause. <see cref="ReplaceTriggerWith" /> keeps the pause,
    /// or stores one, when asked. A declared trigger re-applied at a start replaces nothing when the trigger
    /// has fired since the read it was worked out from, and leaves a trigger it describes exactly as it is, an
    /// acquisition included (#4324). A replacement under another key settles the continuations that waited
    /// for the old key as a deletion of it would.
    /// </remarks>
    /// <param name="triggerKey">The <see cref="TriggerKey"/> of the <see cref="ITrigger" /> to be replaced.</param>
    /// <param name="trigger">The new trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask<bool> ReplaceTrigger(TriggerKey triggerKey, IOperableTrigger trigger, CancellationToken cancellationToken = default)
    {
        return ReplaceTriggerWith(triggerKey, trigger, default, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The pause is decided under the lock that replaces the trigger, from the trigger it replaces, so a pause
    /// or a resume is either before the replace or after it. See <see cref="ReplaceTrigger" /> for the rest.
    /// </remarks>
    public async ValueTask<bool> ReplaceTriggerWith(TriggerKey triggerKey, IOperableTrigger trigger, RescheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ArgumentNullException.ThrowIfNull(trigger);

        PendingSignals pending = default;
        bool found;

        lock (lockObject)
        {
            found = triggersByKey.TryGetValue(triggerKey, out var tw);

            if (found)
            {
                // Validated before anything is removed, so a rejected replacement leaves the store exactly
                // as it was rather than half-deleting the trigger it refused to replace.
                if (!tw!.JobKey.Equals(trigger.JobKey))
                {
                    Throw.JobPersistenceException("New trigger is not related to the same job as the old trigger.");
                }

                // Likewise a replacement under another key that is taken: refused here rather than by the add
                // below, because a change of key settles what waited for the old one as the old trigger is
                // removed, and putting the old trigger back would not undo that.
                bool keepsKey = trigger.Key.Equals(triggerKey);
                if (!keepsKey && triggersByKey.ContainsKey(trigger.Key))
                {
                    Throw.ObjectAlreadyExistsException(trigger);
                }

                // Likewise a replacement that would wait for a trigger the store does not hold — a
                // rescheduled continuation whose parent has gone, parked or not, or the trigger it
                // replaces — or for itself through its chain of parents. Put back after a refusal
                // below, the old trigger would come back awaiting rather than as it was.
                EnsureContinuationParentExistsNoLock(trigger, alsoStored: null, replaced: triggerKey);

                // A declared trigger re-applied at a start was worked out from a read of this trigger made
                // outside the lock. Fired since, it is left as the firing left it, and the processor reads it
                // again; the same trigger again is left as it is, acquisition and all (#4324).
                if (trigger is TriggerBase { ReplacesRunStateAsRead: { } asRead } reapplied)
                {
                    if (!asRead.StillDescribes(tw.Trigger))
                    {
                        return false;
                    }

                    if (TriggerBase.KeepsStateWhenReappliedUnchanged(tw.state) && tw.Trigger is TriggerBase stored && reapplied.DescribesSameTriggerAs(stored))
                    {
                        return true;
                    }
                }

                // Read before the old trigger goes, under the lock the replace holds: a pause of the
                // options' own, or the pause the trigger it replaces has, with the record it answers (#4581,
                // and the start's re-apply of #4128). Any other replace decides afresh.
                (bool storePaused, PauseInfo? replacementPause) = ReplacementPauseNoLock(tw, options);

                // The old trigger is deleted rather than updated, but its executions stay: a replaced
                // trigger keeps its identity and its job, so what was running under the key is still
                // running under it, as in the ADO store where a replacement leaves the fired-trigger rows
                // for the execution's completion, or for recovery, to settle (#3759). Removing through the
                // shared path means everything else kept per trigger is cleaned up here too.
                //
                // The triggers waiting for it keep waiting when the replacement keeps its key, which still
                // has a trigger to fire. Under a new key nothing holds the old one, so they are settled as a
                // deleted trigger's are: released when they wait on any outcome, parked in error otherwise.
                // The ADO store leaves them to its stranded sweep, which settles them the same way at its
                // next misfire pass; this store has no sweep, and left them waiting for ever.
                RemoveTriggerNoLock(triggerKey, removeOrphanedJob: false, keepExecutions: true, keepDependants: keepsKey, ref pending);

                try
                {
                    // The parent and the chain were checked above, with the old trigger counted as gone.
                    AddTriggerNoLock(trigger, replace: false, checkContinuationParent: false, ref pending, storePaused, replacementPause);
                }
                catch (JobPersistenceException)
                {
                    // put previous trigger back...
                    AddTriggerNoLock(tw.Trigger, replace: false, checkContinuationParent: false, ref pending);
                    throw;
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return found;
    }

    /// <summary>
    /// Whether the replacement of <paramref name="replaced" /> is stored paused, and with what record:
    /// <paramref name="options" />' own pause, else the replaced trigger's when it is to be kept and is paused.
    /// </summary>
    private (bool StorePaused, PauseInfo? Pause) ReplacementPauseNoLock(TriggerWrapper replaced, RescheduleJobOptions options)
    {
        if (options.Paused)
        {
            return (true, PauseDetails.Record(options.Pause, timeProvider.GetUtcNow()));
        }

        if (options.KeepPause && replaced.state is StoredTriggerState.Paused or StoredTriggerState.PausedBlocked)
        {
            return (true, TriggerPauseNoLock(replaced));
        }

        return (false, null);
    }

    /// <inheritdoc />
    public ValueTask<bool> UpdateTriggerDetails(TriggerKey triggerKey, TriggerDetailsUpdate update, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            if (!triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? tw))
            {
                return new ValueTask<bool>(false);
            }

            if (update.ChangesNothing)
            {
                return new ValueTask<bool>(true);
            }

            IOperableTrigger trigger = tw.Trigger;

            update.EnsureMisfireInstructionMatchesFamily(trigger, triggerKey);
            update.EnsureOverlapPolicyCanBeCarried(trigger, triggerKey);
            update.EnsureMisfireThresholdCanBeCarried(trigger, triggerKey);
            update.EnsureMeasureIntervalFromCompletionCanBeCarried(trigger, triggerKey);

            if (update.HasCalendarName && update.CalendarName is not null)
            {
                if (!calendarsByName.ContainsKey(update.CalendarName))
                {
                    Throw.JobPersistenceException($"Calendar '{update.CalendarName}' does not exist.");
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
                JobDataMap newMap = update.JobDataMap is { Count: > 0 }
                    ? new JobDataMap((IDictionary<string, object?>) update.JobDataMap)
                    : new JobDataMap();

                trigger.JobDataMap = newMap;
            }

            if (update.HasCalendarName)
            {
                trigger.CalendarName = update.CalendarName;
            }

            if (update.HasMisfireInstruction)
            {
                trigger.MisfireInstructionCode = update.MisfireInstructionCode;
            }

            if (update.HasPreferredNode)
            {
                // The stored instance is the one mutated here - reads hand out clones of it - so the
                // new pin is what every later reader sees, exactly as the ADO.NET store's update does.
                trigger.PreferredNode = update.PreferredNode;
            }

            if (update.HasExecutionGroup)
            {
                trigger.ExecutionGroup = update.ExecutionGroup;
            }

            if (update.HasRetryPolicy)
            {
                // Policy only. The attempt belongs to the occurrence in flight, and the stored
                // instance is the one the scheduler is counting on.
                trigger.RetryPolicy = update.RetryPolicy;
            }

            if (update.HasOverlapPolicy)
            {
                // From the next firing that comes due. A firing already running keeps the policy it
                // started under, which is also what releases a trigger it held back.
                ((TriggerBase) trigger).OverlapPolicy = update.OverlapPolicy;
            }

            if (update.HasMisfireThreshold)
            {
                // From the next acquisition pass, which is where this store decides a misfire.
                ((TriggerBase) trigger).MisfireThreshold = update.MisfireThreshold;
            }

            // From the next firing. One running when it is turned off is let go with the fire time it
            // left, as the completion finds the stored trigger no longer measuring from completion.
            update.ApplyMeasureIntervalFromCompletion(trigger);

            return new ValueTask<bool>(true);
        }
    }

    /// <summary>
    /// Retrieve the <see cref="IJobDetail" /> for the given
    /// <see cref="IJob" />.
    /// </summary>
    /// <returns>
    /// The desired <see cref="IJob" />, or null if there is no match.
    /// </returns>
    public ValueTask<IJobDetail?> GetJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            jobsByKey.TryGetValue(jobKey, out JobWrapper? jw);
            return new ValueTask<IJobDetail?>(jw?.JobDetail.Clone());
        }
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <returns>
    /// The desired <see cref="ITrigger" />, or null if there is no match.
    /// </returns>
    public ValueTask<IOperableTrigger?> GetTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            triggersByKey.TryGetValue(triggerKey, out var tw);
            return new ValueTask<IOperableTrigger?>((IOperableTrigger?) tw?.Trigger.Clone());
        }
    }

    /// <summary>
    /// Determine whether a <see cref="IJob"/> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="jobKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Job exists with the given identifier</returns>
    public ValueTask<bool> Exists(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(jobsByKey.ContainsKey(jobKey));
        }
    }

    /// <summary>
    /// Determine whether a <see cref="ITrigger" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="triggerKey">triggerKey the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Trigger exists with the given identifier</returns>
    public ValueTask<bool> Exists(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(triggersByKey.ContainsKey(triggerKey));
        }
    }

    /// <summary>
    /// Determine whether an <see cref="ICalendar" /> with the given name already exists within the
    /// store.
    /// </summary>
    /// <param name="calendarName">the name to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a calendar is stored under the given name</returns>
    public ValueTask<bool> Exists(string calendarName, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // Deliberately not GetCalendar: that clones the calendar, which for an AnnualCalendar with a
            // decade of excluded days copies every one of them to answer a yes-or-no question.
            return new ValueTask<bool>(calendarsByName.ContainsKey(calendarName));
        }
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
    /// <seealso cref="TriggerState.Executing" />
    public ValueTask<TriggerState> GetTriggerState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // Both facts have to be read under the same lock, or a fire landing between the two reads
            // would produce a state that was never actually true.
            return new ValueTask<TriggerState>(triggersByKey.TryGetValue(triggerKey, out var tw) ? ToTriggerStateNoLock(tw) : TriggerState.None);
        }
    }

    /// <summary>
    /// Maps a wrapper to the state callers see. The precedence lives in <see cref="TriggerStateResolver" />,
    /// shared with the ADO store.
    /// </summary>
    private TriggerState ToTriggerStateNoLock(TriggerWrapper tw)
    {
        return TriggerStateResolver.Resolve(tw.state, executingFireInstances.ContainsKey(tw.TriggerKey));
    }

    /// <summary>
    /// Records that an execution of the trigger has finished, forgetting the trigger entirely once its
    /// last one has. An unknown fire instance is a no-op, so a repeated completion cannot miscount.
    /// </summary>
    /// <remarks>
    /// The emptied map goes to <see cref="spareFireInstanceMaps" /> for the next firing to use. It has
    /// left <see cref="executingFireInstances" /> by then and held nothing when it did, so what comes
    /// back out of the stack is reachable from nowhere else and carries no execution of the trigger it
    /// used to belong to.
    /// </remarks>
    private void ReleaseExecutionNoLock(TriggerKey triggerKey, string fireInstanceId)
    {
        if (executingFireInstances.TryGetValue(triggerKey, out var fireInstances)
            && fireInstances.Remove(fireInstanceId)
            && fireInstances.Count == 0)
        {
            executingFireInstances.Remove(triggerKey);
            spareFireInstanceMaps.Push(fireInstances);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(ResetTriggerFromErrorStateNoLock(triggerKey));
        }
    }

    /// <summary>
    /// Resets the whole set inside one lock pass rather than taking the lock per key.
    /// </summary>
    public ValueTask<List<TriggerKey>> ResetTriggersFromErrorState(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            List<TriggerKey> reset = new List<TriggerKey>(triggerKeys.Count);
            foreach (TriggerKey triggerKey in triggerKeys)
            {
                if (ResetTriggerFromErrorStateNoLock(triggerKey))
                {
                    reset.Add(triggerKey);
                }
            }

            return new ValueTask<List<TriggerKey>>(reset);
        }
    }

    private bool ResetTriggerFromErrorStateNoLock(TriggerKey triggerKey)
    {
        // does the trigger exist?
        if (!triggersByKey.TryGetValue(triggerKey, out var tw) || tw.Trigger is null)
        {
            return false;
        }

        // is the trigger in error state?
        if (tw.state != StoredTriggerState.Error)
        {
            return false;
        }

        // A trigger in error that still names a parent is a continuation parked because its parent was
        // deleted — a released one names none — so it has no fire time worth keeping: the schedule it
        // would have been released into never started. Resetting it means running it now, at the later
        // of now and its start time, the same instant a release would have given it; and like a release
        // it forgets the parent, so that a later error and reset of the same trigger keeps its schedule.
        if (!tw.Trigger.Continuation.IsNone)
        {
            ForgetContinuation(tw);

            DateTimeOffset now = timeProvider.GetUtcNow();
            tw.Trigger.NextFireTimeUtc = tw.Trigger.StartTimeUtc > now ? tw.Trigger.StartTimeUtc : now;
        }

        if (pausedTriggerGroups.ContainsKey(triggerKey.Group))
        {
            tw.state = StoredTriggerState.Paused;
        }
        else
        {
            tw.state = StoredTriggerState.Waiting;
            timeTriggers.Add(tw);
        }

        return true;
    }

    /// <summary>
    /// Store the given <see cref="ICalendar" />.
    /// </summary>
    /// <param name="calendarName">The name.</param>
    /// <param name="calendar">The <see cref="ICalendar" /> to be stored.</param>
    /// <param name="options">Whether an existing calendar of the same name may be over-written,
    /// and whether the triggers referencing it have their next fire time re-computed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ObjectAlreadyExistsException">
    /// A calendar of that name exists and <see cref="AddCalendarOptions.Replace" /> is not set.
    /// </exception>
    /// <exception cref="JobPersistenceException">
    /// The calendar threw while a trigger's next fire time was re-computed. Nothing was changed: the
    /// calendar it was to replace and every trigger are as they were, as the database store's
    /// transaction leaves them.
    /// </exception>
    public ValueTask AddCalendar(
        string calendarName,
        ICalendar calendar,
        AddCalendarOptions options = default,
        CancellationToken cancellationToken = default)
    {
        calendar = calendar.Clone();

        lock (lockObject)
        {
            calendarsByName.TryGetValue(calendarName, out var obj);

            if (obj is not null && !options.Replace)
            {
                Throw.CalendarAlreadyExists(calendarName);
            }

            // Worked out in full before anything is changed, because a calendar may throw (#4026).
            List<(TriggerWrapper Wrapper, IOperableTrigger Updated)>? updates = obj is not null && options.UpdateTriggers
                ? RecomputeForCalendarNoLock(calendarName, calendar)
                : null;

            calendarsByName[calendarName] = calendar;

            if (updates is not null)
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

        return default;
    }

    /// <summary>
    /// Re-computes, on a copy of each, the next fire time of every trigger that names
    /// <paramref name="calendarName" /> against its replacement, and changes nothing.
    /// </summary>
    /// <remarks>
    /// A throw out of the calendar fails the whole replacement, as a database store's transaction would
    /// roll it back, and nothing has been changed for it to leave half-done. It is the caller's failure,
    /// not a fire's, so it does not count toward <see cref="MaxConsecutiveFireFailures" />.
    /// </remarks>
    private List<(TriggerWrapper Wrapper, IOperableTrigger Updated)> RecomputeForCalendarNoLock(string calendarName, ICalendar calendar)
    {
        List<(TriggerWrapper Wrapper, IOperableTrigger Updated)> updates = [];
        foreach (TriggerWrapper tw in GetTriggerWrappersForCalendarNoLock(calendarName))
        {
            IOperableTrigger updated = (IOperableTrigger) tw.Trigger.Clone();
            try
            {
                updated.UpdateWithNewCalendar(calendar, updated.MisfireThreshold ?? MisfireThreshold);
            }
            catch (Exception e) when (e is not JobPersistenceException and not OperationCanceledException)
            {
                // Worded and wrapped as the database store's guard words and wraps it.
                Throw.JobPersistenceException($"Couldn't store calendar: {e.Message}", e);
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
    /// <param name="calendarName">The name of the <see cref="ICalendar" /> to be removed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// 	<see langword="true" /> if a <see cref="ICalendar" /> with the given name
    /// was found and removed from the store.
    /// </returns>
    public ValueTask<bool> DeleteCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(RemoveCalendarNoLock(calendarName));
        }
    }

    private bool RemoveCalendarNoLock(string name)
    {
        int numRefs = 0;
        foreach (TriggerWrapper triggerWrapper in triggersByKey.Values)
        {
            IOperableTrigger trigg = triggerWrapper.Trigger;
            if (trigg.CalendarName is not null && trigg.CalendarName == name)
            {
                numRefs++;
            }
        }

        if (numRefs > 0)
        {
            Throw.JobPersistenceException("Calendar cannot be removed if it is referenced by a Trigger!");
        }

        return calendarsByName.TryRemove(name, out _);
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="calendarName">The name of the <see cref="ICalendar" /> to be retrieved.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// The desired <see cref="ICalendar" />, or null if there is no match.
    /// </returns>
    public ValueTask<ICalendar?> GetCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            calendarsByName.TryGetValue(calendarName, out var calendar);
            return new ValueTask<ICalendar?>(calendar?.Clone());
        }
    }

    private List<JobKey> GetJobKeysNoLock(GroupMatcher<JobKey> matcher)
    {
        HashSet<JobKey> outList = [];
        StringOperator op = matcher.CompareWithOperator;
        string compareToValue = matcher.CompareToValue;

        if (StringOperator.Equality.Equals(op))
        {
            if (jobsByGroup.TryGetValue(compareToValue, out var grpMap))
            {
                foreach (JobWrapper jw in grpMap.Values)
                {
                    outList.Add(jw.JobDetail.Key);
                }
            }
        }
        else
        {
            foreach (KeyValuePair<string, Dictionary<JobKey, JobWrapper>> entry in jobsByGroup)
            {
                if (op.Evaluate(entry.Key, compareToValue))
                {
                    foreach (JobWrapper jobWrapper in entry.Value.Values)
                    {
                        outList.Add(jobWrapper.JobDetail.Key);
                    }
                }
            }
        }

        return [.. outList];
    }

    private List<TriggerKey> GetTriggerKeysNoLock(GroupMatcher<TriggerKey> matcher)
    {
        List<TriggerKey> outList;
        StringOperator op = matcher.CompareWithOperator;
        string compareToValue = matcher.CompareToValue;

        if (StringOperator.Equality.Equals(op))
        {
            if (triggersByGroup.TryGetValue(compareToValue, out var grpMap))
            {
                outList = new List<TriggerKey>(grpMap.Count);
                foreach (KeyValuePair<TriggerKey, TriggerWrapper> entry in grpMap)
                {
                    outList.Add(entry.Value.TriggerKey);
                }
            }
            else
            {
                outList = [];
            }
        }
        else
        {
            outList = [];
            foreach (KeyValuePair<string, Dictionary<TriggerKey, TriggerWrapper>> candidatePair in triggersByGroup)
            {
                if (op.Evaluate(candidatePair.Key, compareToValue))
                {
                    foreach (KeyValuePair<TriggerKey, TriggerWrapper> entry in candidatePair.Value)
                    {
                        outList.Add(entry.Value.TriggerKey);
                    }
                }
            }
        }

        return outList;
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<JobHeader>> QueryJobs(JobQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<IJobDetail> matches = [];

        lock (lockObject)
        {
            GroupMatcher<JobKey>? matcher = query.Group;
            if (matcher is not null && !query.IgnoreCase && StringOperator.Equality.Equals(matcher.CompareWithOperator))
            {
                if (jobsByGroup.TryGetValue(matcher.CompareToValue, out Dictionary<JobKey, JobWrapper>? groupMap))
                {
                    foreach (JobWrapper jobWrapper in groupMap.Values)
                    {
                        if (Matches(query.Name, jobWrapper.JobDetail.Key.Name, query.IgnoreCase))
                        {
                            matches.Add(jobWrapper.JobDetail);
                        }
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, Dictionary<JobKey, JobWrapper>> entry in jobsByGroup)
                {
                    if (!Matches(matcher, entry.Key, query.IgnoreCase))
                    {
                        continue;
                    }

                    foreach (JobWrapper jobWrapper in entry.Value.Values)
                    {
                        if (Matches(query.Name, jobWrapper.JobDetail.Key.Name, query.IgnoreCase))
                        {
                            matches.Add(jobWrapper.JobDetail);
                        }
                    }
                }
            }
        }

        if (query.Take > 0)
        {
            // the count idiom (Take = 0) reads no page, so the ordering work is skipped
            matches.Sort(static (left, right) => CompareByGroupThenName(left.Key.Group, left.Key.Name, right.Key.Group, right.Key.Name));
        }

        return new ValueTask<PagedResult<JobHeader>>(Page(matches, query, static job => new JobHeader(
            job.Key,
            job.Description,
            // the ADO store persists JobType.FullName, so a listing has to report the same string
            job.JobType.FullName,
            job.Durable,
            job.ConcurrentExecutionDisallowed,
            job.PersistJobDataAfterExecution,
            job.RequestsRecovery)));
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<TriggerHeader>> QueryTriggers(TriggerQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<TriggerMatch> matches = [];

        lock (lockObject)
        {
            GroupMatcher<TriggerKey>? matcher = query.Group;
            if (query.Job is not null)
            {
                // The job's own triggers, not every trigger of every group: DeleteJob lists a job's triggers so (#4603).
                if (triggersByJob.TryGetValue(query.Job, out Dictionary<TriggerKey, TriggerWrapper>? jobTriggers))
                {
                    CollectMatchingTriggersNoLock(jobTriggers, query, matches, groupMatcher: matcher);
                }
            }
            else if (matcher is not null && !query.IgnoreCase && StringOperator.Equality.Equals(matcher.CompareWithOperator))
            {
                if (triggersByGroup.TryGetValue(matcher.CompareToValue, out Dictionary<TriggerKey, TriggerWrapper>? groupMap))
                {
                    CollectMatchingTriggersNoLock(groupMap, query, matches);
                }
            }
            else
            {
                foreach (KeyValuePair<string, Dictionary<TriggerKey, TriggerWrapper>> entry in triggersByGroup)
                {
                    if (!Matches(matcher, entry.Key, query.IgnoreCase))
                    {
                        continue;
                    }

                    CollectMatchingTriggersNoLock(entry.Value, query, matches);
                }
            }
        }

        if (query.Take > 0)
        {
            // the count idiom (Take = 0) reads no page, so the ordering work is skipped
            matches.Sort(static (left, right) => CompareByGroupThenName(
                left.Trigger.Key.Group,
                left.Trigger.Key.Name,
                right.Trigger.Key.Group,
                right.Trigger.Key.Name));
        }

        return new ValueTask<PagedResult<TriggerHeader>>(Page(matches, query, static match => new TriggerHeader(
            match.Trigger.Key,
            match.Trigger.JobKey,
            match.Trigger.Description,
            GetTriggerTypeDiscriminator(match.Trigger),
            match.State,
            match.Trigger.StartTimeUtc,
            match.Trigger.EndTimeUtc,
            match.Trigger.NextFireTimeUtc,
            match.Trigger.PreviousFireTimeUtc,
            match.Trigger.CalendarName,
            match.Trigger.Priority,
            match.Trigger.ExecutionGroup,
            match.Trigger.RetryPolicy?.ToStoredString(),
            match.Trigger.RetryAttempt)
        {
            ContinuesAfter = match.Trigger.Continuation.Parent,
            ContinuationCondition = match.Trigger.Continuation.IsNone ? null : match.Trigger.Continuation.When,
            OverlapPolicy = match.Trigger.OverlapPolicy,
            Pause = match.Pause
        }));
    }

    /// <inheritdoc cref="ISharedExecutionGroupSource.GetSharedExecutionGroup" />
    /// <remarks>
    /// <para>
    /// Read off the job's own stored triggers under the store's lock: <see cref="QueryTriggers" /> would
    /// visit every trigger of every group to find them, and build a header for each.
    /// </para>
    /// <para>
    /// An internal member rather than an implementation of <see cref="ISharedExecutionGroupSource" />,
    /// which this public type would carry in its public API baseline; the resolver asks for it by type.
    /// </para>
    /// </remarks>
    internal ValueTask<string?> GetSharedExecutionGroup(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);

        lock (lockObject)
        {
            string? shared = null;
            if (triggersByJob.TryGetValue(jobKey, out Dictionary<TriggerKey, TriggerWrapper>? jobTriggers))
            {
                foreach (TriggerWrapper wrapper in jobTriggers.Values)
                {
                    if (!Core.ManualFiringExecutionGroup.Shares(ref shared, wrapper.Trigger.ExecutionGroup))
                    {
                        return new ValueTask<string?>((string?) null);
                    }
                }
            }

            return new ValueTask<string?>(shared);
        }
    }

    /// <summary>Whether a group or a name is what a query's filter asks for; no filter asks for every one.</summary>
    private static bool Matches<TKey>(StringMatcher<TKey>? matcher, string value, bool ignoreCase) where TKey : Key<TKey>
    {
        if (matcher is null)
        {
            return true;
        }

        return ignoreCase
            ? matcher.CompareWithOperator.EvaluateIgnoringCase(value, matcher.CompareToValue)
            : matcher.CompareWithOperator.Evaluate(value, matcher.CompareToValue);
    }

    /// <param name="triggers">The triggers to match, by key: a group's, or a job's.</param>
    /// <param name="query">The filters.</param>
    /// <param name="matches">Where the matches go.</param>
    /// <param name="groupMatcher">The query's group filter, where <paramref name="triggers" /> are not one group's already.</param>
    private void CollectMatchingTriggersNoLock(
        Dictionary<TriggerKey, TriggerWrapper> triggers,
        TriggerQuery query,
        List<TriggerMatch> matches,
        GroupMatcher<TriggerKey>? groupMatcher = null)
    {
        foreach (TriggerWrapper triggerWrapper in triggers.Values)
        {
            if (!Matches(groupMatcher, triggerWrapper.TriggerKey.Group, query.IgnoreCase)
                || !Matches(query.Name, triggerWrapper.TriggerKey.Name, query.IgnoreCase))
            {
                continue;
            }

            if (query.Job is not null && !query.Job.Equals(triggerWrapper.JobKey))
            {
                continue;
            }

            if (query.CalendarName is not null
                && !string.Equals(triggerWrapper.Trigger.CalendarName, query.CalendarName, StringComparison.Ordinal))
            {
                continue;
            }

            if (query.NextFireTimeBefore is { } before)
            {
                // A trigger with no next fire time is not "due before" anything, so it never matches -
                // the same reading the ADO store's NEXT_FIRE_TIME < @before gives a null column.
                DateTimeOffset? next = triggerWrapper.Trigger.NextFireTimeUtc;
                if (next is null || next.Value >= before)
                {
                    continue;
                }
            }

            TriggerState state = ToTriggerStateNoLock(triggerWrapper);
            if (query.State is not null && state != query.State.Value)
            {
                continue;
            }

            // The record on the trigger itself, while it is paused: what the ADO store's listing reads
            // off the trigger's own row.
            PauseInfo? pause = triggerWrapper.state is StoredTriggerState.Paused or StoredTriggerState.PausedBlocked
                ? triggerWrapper.pause
                : null;

            matches.Add(new TriggerMatch(triggerWrapper.Trigger, state, pause));
        }
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<JobGroup>> QueryJobGroups(JobGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<JobGroup> groups = [];

        lock (lockObject)
        {
            if (query.Paused == true)
            {
                // a group can be paused while holding no jobs, and a listing of paused groups has to report it
                foreach (string group in pausedJobGroups.Keys)
                {
                    if (MatchesName(query.Name, group))
                    {
                        groups.Add(new JobGroup(group, Paused: true));
                    }
                }
            }
            else
            {
                foreach (string group in jobsByGroup.Keys)
                {
                    if (!MatchesName(query.Name, group))
                    {
                        continue;
                    }

                    bool paused = pausedJobGroups.ContainsKey(group);
                    if (query.Paused is null || !paused)
                    {
                        groups.Add(new JobGroup(group, paused));
                    }
                }
            }
        }

        groups.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));

        return new ValueTask<PagedResult<JobGroup>>(Page(groups, query, static group => group));
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<TriggerGroup>> QueryTriggerGroups(TriggerGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<TriggerGroup> groups = [];

        lock (lockObject)
        {
            if (query.Paused == true)
            {
                // a group can be paused while holding no triggers, and a listing of paused groups has to report it
                foreach (string group in pausedTriggerGroups.Keys)
                {
                    if (MatchesName(query.Name, group))
                    {
                        groups.Add(new TriggerGroup(group, Paused: true));
                    }
                }
            }
            else
            {
                foreach (string group in triggersByGroup.Keys)
                {
                    if (!MatchesName(query.Name, group))
                    {
                        continue;
                    }

                    bool paused = pausedTriggerGroups.ContainsKey(group);
                    if (query.Paused is null || !paused)
                    {
                        groups.Add(new TriggerGroup(group, paused));
                    }
                }
            }
        }

        groups.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));

        return new ValueTask<PagedResult<TriggerGroup>>(Page(groups, query, static group => group));
    }

    /// <summary>
    /// Whether a group name passes a group query's name filter; a null filter passes everything.
    /// </summary>
    private static bool MatchesName(NameMatcher? filter, string group)
    {
        return filter is null || filter.IsMatch(group);
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<string>> QueryCalendarNames(CalendarQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        NameMatcher? nameMatcher = query.Name;
        List<string> names = [];

        lock (lockObject)
        {
            foreach (string calendarName in calendarsByName.Keys)
            {
                if (nameMatcher is null || nameMatcher.IsMatch(calendarName))
                {
                    names.Add(calendarName);
                }
            }
        }

        names.Sort(StringComparer.Ordinal);

        return new ValueTask<PagedResult<string>>(Page(names, query, static name => name));
    }

    /// <inheritdoc />
    public ValueTask<PagedResult<FireInstance>> QueryFireInstances(FireInstanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<FireInstance> matches = [];

        // This store's world is one process, so a query naming another node matches nothing rather than
        // silently answering for this one.
        bool thisNode = query.SchedulerInstanceId is null
            || string.Equals(query.SchedulerInstanceId, schedulerInstanceId, StringComparison.Ordinal);

        if (thisNode)
        {
            lock (lockObject)
            {
                // Everything is projected into records under the lock and nothing that could still change
                // escapes it, so the page is a snapshot rather than a view.
                if (query.State is null or FireInstanceState.Executing)
                {
                    CollectExecutingFireInstancesNoLock(query, matches);
                }

                if (query.State is null or FireInstanceState.Acquired)
                {
                    CollectAcquiredFireInstancesNoLock(query, matches);
                }
            }
        }

        if (query.Take > 0)
        {
            // the count idiom (Take = 0) reads no page, so the ordering work is skipped
            matches.Sort(static (left, right) =>
            {
                int byKey = CompareByGroupThenName(
                    left.TriggerKey.Group,
                    left.TriggerKey.Name,
                    right.TriggerKey.Group,
                    right.TriggerKey.Name);

                // One trigger can have many firings in flight, so the key alone does not order them:
                // without the fire instance id two pages could show the same firing twice and miss another.
                return byKey != 0 ? byKey : StringComparer.Ordinal.Compare(left.FireInstanceId, right.FireInstanceId);
            });
        }

        return new ValueTask<PagedResult<FireInstance>>(Page(matches, query, static instance => instance));
    }

    private void CollectExecutingFireInstancesNoLock(FireInstanceQuery query, List<FireInstance> matches)
    {
        foreach (KeyValuePair<TriggerKey, Dictionary<string, FireInstanceEntry>> byTrigger in executingFireInstances)
        {
            TriggerKey triggerKey = byTrigger.Key;
            if (!MatchesTriggerKey(query, triggerKey))
            {
                continue;
            }

            foreach (KeyValuePair<string, FireInstanceEntry> execution in byTrigger.Value)
            {
                FireInstanceEntry entry = execution.Value;
                if (query.Job is not null && !query.Job.Equals(entry.JobKey))
                {
                    continue;
                }

                matches.Add(new FireInstance(
                    execution.Key,
                    triggerKey,
                    entry.JobKey,
                    schedulerInstanceId,
                    FireInstanceState.Executing,
                    entry.FireTimeUtc,
                    entry.ScheduledFireTimeUtc,
                    entry.ExecutionGroup)
                {
                    Progress = entry.Progress,
                    ProgressMessage = entry.ProgressMessage
                });
            }
        }
    }

    private void CollectAcquiredFireInstancesNoLock(FireInstanceQuery query, List<FireInstance> matches)
    {
        // A reservation is not in executingFireInstances — nothing has started yet — so it is read from
        // the wrapper the acquisition marked, which is this store's whole record of one.
        if (query.Job is not null)
        {
            // ...and it names no job, so a job filter excludes every reservation, exactly as the job
            // columns of an unstarted FIRED_TRIGGERS row do.
            return;
        }

        foreach (TriggerWrapper tw in triggersByKey.Values)
        {
            if (tw.state != StoredTriggerState.Acquired || !MatchesTriggerKey(query, tw.TriggerKey))
            {
                continue;
            }

            matches.Add(new FireInstance(
                tw.Trigger.FireInstanceId!,
                tw.TriggerKey,
                JobKey: null,
                schedulerInstanceId,
                FireInstanceState.Acquired,
                tw.acquiredAtUtc,
                tw.Trigger.NextFireTimeUtc,
                tw.Trigger.ExecutionGroup));
        }
    }

    private static bool MatchesTriggerKey(FireInstanceQuery query, TriggerKey triggerKey)
    {
        return (query.TriggerGroup is null || query.TriggerGroup.IsMatch(triggerKey))
               && (query.TriggerName is null || query.TriggerName.IsMatch(triggerKey));
    }

    /// <inheritdoc />
    public ValueTask<List<ClusterNode>> QueryClusterNodes(CancellationToken cancellationToken = default)
    {
        // This store's world is one process, so the cluster is this node and nothing else. It keeps no
        // check-in history because it has nobody to keep one for: the times are absent rather than
        // invented, and the state is Alive because the node answering is by definition running.
        return new ValueTask<List<ClusterNode>>(new List<ClusterNode>
        {
            new ClusterNode(schedulerInstanceId, LastCheckInUtc: null, CheckInInterval: null, ClusterNodeState.Alive, IsCurrentNode: true)
        });
    }

    /// <summary>
    /// What this store holds in flight per (execution group, trigger group) pair, which is what a
    /// <see cref="ExecutionLimitScope.Cluster" /> execution limit is counted against.
    /// </summary>
    /// <remarks>
    /// The in-memory counterpart of the ADO store's aggregate over FIRED_TRIGGERS, and deliberately over
    /// the same set: a wrapper in the acquired state is a reservation, an entry in
    /// <see cref="executingFireInstances" /> is a running execution. This store is never clustered, so
    /// its cluster is this one process and a cluster-scoped limit comes out as the same number a
    /// node-scoped one would — which is why the store honours the scope rather than declining it.
    /// </remarks>
    private List<ExecutionGroupInFlight> CollectInFlightExecutionGroupsNoLock()
    {
        Dictionary<(string? ExecutionGroup, string TriggerGroup), int> counts = new();

        // Each under the trigger group its limit derives from, which for a recovery trigger is the group
        // of the trigger it replays (#4142), as acquisition takes its slot.
        foreach (TriggerWrapper tw in triggersByKey.Values)
        {
            if (tw.state == StoredTriggerState.Acquired)
            {
                CountOne(counts, tw.Trigger.ExecutionGroup, ExecutionLimits.LimitTriggerGroup(tw.Trigger));
            }
        }

        foreach (KeyValuePair<TriggerKey, Dictionary<string, FireInstanceEntry>> byTrigger in executingFireInstances)
        {
            string triggerGroup = triggersByKey.TryGetValue(byTrigger.Key, out TriggerWrapper? running)
                ? ExecutionLimits.LimitTriggerGroup(running.Trigger)
                : byTrigger.Key.Group;

            foreach (FireInstanceEntry entry in byTrigger.Value.Values)
            {
                CountOne(counts, entry.ExecutionGroup, triggerGroup);
            }
        }

        List<ExecutionGroupInFlight> result = new(counts.Count);
        foreach (KeyValuePair<(string? ExecutionGroup, string TriggerGroup), int> pair in counts)
        {
            result.Add(new ExecutionGroupInFlight(pair.Key.ExecutionGroup, pair.Key.TriggerGroup, pair.Value));
        }

        return result;
    }

    /// <summary>
    /// Adds one firing to the tally for its (execution group, trigger group) pair.
    /// </summary>
    /// <remarks>
    /// One hash probe rather than the two a lookup-then-assign costs, and a method taking the
    /// dictionary rather than a local function closing over it — a captured collection that only grows
    /// inside a local function reads to symbolic analysis as one nothing ever writes to, which makes
    /// the caller's enumeration of it look dead.
    /// </remarks>
    private static void CountOne(
        Dictionary<(string? ExecutionGroup, string TriggerGroup), int> counts,
        string? executionGroup,
        string triggerGroup)
    {
        ref int tally = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, (executionGroup, triggerGroup), out _);
        tally++;
    }

    /// <inheritdoc />
    public ValueTask<List<IJobDetail>> GetJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);

        List<IJobDetail> jobs = new(jobKeys.Count);
        HashSet<JobKey> seen = new(jobKeys.Count);

        lock (lockObject)
        {
            foreach (JobKey jobKey in jobKeys)
            {
                if (seen.Add(jobKey) && jobsByKey.TryGetValue(jobKey, out JobWrapper? jobWrapper))
                {
                    jobs.Add(jobWrapper.JobDetail.Clone());
                }
            }
        }

        return new ValueTask<List<IJobDetail>>(jobs);
    }

    /// <inheritdoc />
    public ValueTask<List<IOperableTrigger>> GetTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);

        List<IOperableTrigger> triggers = new(triggerKeys.Count);
        HashSet<TriggerKey> seen = new(triggerKeys.Count);

        lock (lockObject)
        {
            foreach (TriggerKey triggerKey in triggerKeys)
            {
                if (seen.Add(triggerKey) && triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? triggerWrapper))
                {
                    triggers.Add((IOperableTrigger) triggerWrapper.Trigger.Clone());
                }
            }
        }

        return new ValueTask<List<IOperableTrigger>>(triggers);
    }

    /// <summary>
    /// Maps a trigger to the type discriminator the ADO job store would persist for it.
    /// </summary>
    /// <remarks>
    /// This has to agree with the persistence delegate <c>StdAdoDelegate.FindTriggerPersistenceDelegate</c>
    /// would pick, in the order the delegates are registered; a trigger no delegate handles is stored
    /// as a blob there.
    /// </remarks>
    private static string GetTriggerTypeDiscriminator(IOperableTrigger trigger)
    {
        return trigger switch
        {
            SimpleTriggerImpl { HasAdditionalProperties: false } => AdoConstants.TriggerTypeSimple,
            CronTriggerImpl { HasAdditionalProperties: false } => AdoConstants.TriggerTypeCron,
            CalendarIntervalTriggerImpl { HasAdditionalProperties: false } => AdoConstants.TriggerTypeCalendarInterval,
            DailyTimeIntervalTriggerImpl { HasAdditionalProperties: false } => AdoConstants.TriggerTypeDailyTimeInterval,
            RecurrenceTriggerImpl { HasAdditionalProperties: false } => AdoConstants.TriggerTypeRecurrence,
            _ => AdoConstants.TriggerTypeBlob
        };
    }

    private static int CompareByGroupThenName(string leftGroup, string leftName, string rightGroup, string rightName)
    {
        int byGroup = StringComparer.Ordinal.Compare(leftGroup, rightGroup);
        return byGroup != 0 ? byGroup : StringComparer.Ordinal.Compare(leftName, rightName);
    }

    /// <summary>
    /// Returns the requested page of an already ordered set of matches.
    /// </summary>
    /// <remarks>
    /// The whole match set is known here, so <see cref="PagedResult{T}.HasMore" /> is computed exactly
    /// rather than by reading one item past the page.
    /// </remarks>
    private static PagedResult<TResult> Page<TSource, TResult>(List<TSource> ordered, PagedQuery query, Func<TSource, TResult> selector)
    {
        int total = ordered.Count;
        List<TResult> items = [];

        if (query.Take > 0 && query.Skip < total)
        {
            int end = (int) Math.Min((long) query.Skip + query.Take, total);
            items.Capacity = end - query.Skip;
            for (int i = query.Skip; i < end; i++)
            {
                items.Add(selector(ordered[i]));
            }
        }

        bool hasMore = query.Skip + (long) items.Count < total;
        return new PagedResult<TResult>(items, hasMore, query.IncludeTotalCount ? total : null);
    }

    /// <summary>
    /// A trigger that matched a query, with the state it had when it matched.
    /// </summary>
    private readonly record struct TriggerMatch(IOperableTrigger Trigger, TriggerState State, PauseInfo? Pause);

    /// <summary>
    /// Get all the Triggers that are associated to the given Job.
    /// <para>
    /// If there are no matches, a zero-length array should be returned.
    /// </para>
    /// </summary>
    public ValueTask<List<IOperableTrigger>> GetTriggersForJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            if (triggersByJob.TryGetValue(jobKey, out Dictionary<TriggerKey, TriggerWrapper>? jobTriggers))
            {
                var trigList = new List<IOperableTrigger>(jobTriggers.Count);
                foreach (TriggerWrapper tw in jobTriggers.Values)
                {
                    trigList.Add((IOperableTrigger) tw.Trigger.Clone());
                }
                return new ValueTask<List<IOperableTrigger>>(trigList);
            }

            return new ValueTask<List<IOperableTrigger>>([]);
        }
    }

    /// <summary>
    /// A snapshot of the keys of a job's triggers, for the callers that walk them while removing,
    /// pausing or resuming each one - which would otherwise mutate what they are walking.
    /// </summary>
    /// <remarks>
    /// A snapshot is what those callers need and none of them is on the fire path. The fire path asks
    /// <see cref="triggersByJob" /> directly, because an array of keys built to be measured against
    /// zero is an array of every trigger of the job (#3823).
    /// </remarks>
    private TriggerKey[] GetTriggerKeysForJobNoLock(JobKey jobKey)
    {
        if (triggersByJob.TryGetValue(jobKey, out Dictionary<TriggerKey, TriggerWrapper>? jobTriggers))
        {
            var trigList = new TriggerKey[jobTriggers.Count];
            jobTriggers.Keys.CopyTo(trigList, 0);
            return trigList;
        }

        return [];
    }

    /// <summary>
    /// Gets the trigger wrappers for job.
    /// </summary>
    /// <remarks>
    /// This method should only be executed while holding the instance level lock.
    /// </remarks>
    private Dictionary<TriggerKey, TriggerWrapper> GetTriggerWrappersForJobNoLock(JobKey jobKey)
    {
        return triggersByJob.TryGetValue(jobKey, out var jobTriggers) ? jobTriggers : noTriggersForJob;
    }

    /// <summary>
    /// Gets the trigger wrappers for calendar.
    /// </summary>
    /// <param name="name">Name of the calendar.</param>
    private IEnumerable<TriggerWrapper> GetTriggerWrappersForCalendarNoLock(string name)
    {
        foreach (var tw in triggersByKey.Values)
        {
            var tcalName = tw.Trigger.CalendarName;
            if (tcalName is not null && tcalName == name)
            {
                yield return tw;
            }
        }
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" /> with the given name.
    /// </summary>
    public ValueTask<bool> PauseTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        return PauseTriggerWith(triggerKey, details: null, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> PauseTriggerWith(TriggerKey triggerKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(PauseTriggerNoLock(triggerKey, PauseDetails.Record(details, timeProvider.GetUtcNow())));
        }
    }

    /// <summary>
    /// Pauses the whole set inside one lock pass rather than taking the lock per key.
    /// </summary>
    public ValueTask<List<TriggerKey>> PauseTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        return PauseTriggersWith(triggerKeys, details: null, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The whole set in one lock pass, every trigger stamped with the same instant.
    /// </remarks>
    public ValueTask<List<TriggerKey>> PauseTriggersWith(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            PauseInfo? pause = PauseDetails.Record(details, timeProvider.GetUtcNow());
            List<TriggerKey> paused = new List<TriggerKey>(triggerKeys.Count);
            foreach (TriggerKey triggerKey in triggerKeys)
            {
                if (PauseTriggerNoLock(triggerKey, pause))
                {
                    paused.Add(triggerKey);
                }
            }

            return new ValueTask<List<TriggerKey>>(paused);
        }
    }

    /// <summary>
    /// Moves one trigger into the paused state, and reports whether it moved.
    /// </summary>
    /// <remarks>
    /// Only a trigger that is waiting, acquired or blocked is pausable, which is the set the ADO
    /// store writes PAUSED over. Anything else keeps the state it is in: a completed trigger has
    /// nothing left to pause, a paused one is already there, and a trigger in error is a failure
    /// somebody has to see — pausing its group must not quietly clear it, or
    /// <see cref="ResetTriggerFromErrorState" /> finds nothing left to reset.
    /// <para>
    /// A trigger this moves carries <paramref name="pause" /> until it is resumed — nothing, for a
    /// reasonless pause; one that was already paused keeps the pause it had.
    /// </para>
    /// </remarks>
    private bool PauseTriggerNoLock(TriggerKey triggerKey, PauseInfo? pause)
    {
        // does the trigger exist?
        if (!triggersByKey.TryGetValue(triggerKey, out var tw))
        {
            return false;
        }

        if (tw.state == StoredTriggerState.Blocked)
        {
            tw.state = StoredTriggerState.PausedBlocked;
        }
        else if (tw.state is StoredTriggerState.Waiting or StoredTriggerState.Acquired)
        {
            tw.state = StoredTriggerState.Paused;
        }
        else
        {
            return false;
        }

        tw.pause = pause;
        timeTriggers.Remove(tw);
        return true;
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the given group.
    /// <para>
    /// The JobStore should "remember" that the group is paused, and impose the
    /// pause on any new triggers that are added to the group while the group is
    /// paused.
    /// </para>
    /// </summary>
    public ValueTask<List<string>> PauseTriggerGroups(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        return PauseTriggerGroupsWith(matcher, details: null, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<List<string>> PauseTriggerGroupsWith(GroupMatcher<TriggerKey> matcher, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<List<string>>(PauseTriggersNoLock(matcher, PauseDetails.Record(details, timeProvider.GetUtcNow())));
        }
    }

    private List<string> PauseTriggersNoLock(GroupMatcher<TriggerKey> matcher, PauseInfo? pause)
    {
        List<string> matchedGroups = [];

        StringOperator op = matcher.CompareWithOperator;
        if (StringOperator.Equality.Equals(op))
        {
            matchedGroups.Add(matcher.CompareToValue);
        }
        else
        {
            // The group that matched is what gets remembered, not the matcher's own text: a pattern is
            // not a group, and keying the set on it would let the first matching group swallow the
            // pause for every later one.
            foreach (string group in triggersByGroup.Keys)
            {
                if (op.Evaluate(group, matcher.CompareToValue))
                {
                    matchedGroups.Add(group);
                }
            }
        }

        // Every trigger of every matched group is paused, a group that was paused already included, so a
        // trigger resumed on its own inside one is paused again (#4331). That group keeps the record it
        // had, and is in the answer, as on the ADO.NET store.
        foreach (string group in matchedGroups)
        {
            pausedTriggerGroups.TryAdd(group, pause);

            foreach (TriggerKey key in GetTriggerKeysNoLock(GroupMatcher<TriggerKey>.GroupEquals(group)))
            {
                PauseTriggerNoLock(key, pause);
            }
        }

        return matchedGroups;
    }

    /// <summary>
    /// Pause the <see cref="IJobDetail" /> with the given
    /// name - by pausing all of its current <see cref="ITrigger" />s.
    /// </summary>
    public ValueTask<bool> PauseJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        return PauseJobWith(jobKey, details: null, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> PauseJobWith(JobKey jobKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            return new ValueTask<bool>(PauseJobNoLock(jobKey, PauseDetails.Record(details, timeProvider.GetUtcNow())));
        }
    }

    /// <summary>
    /// Pauses the whole set inside one lock pass rather than taking the lock per key.
    /// </summary>
    public ValueTask<List<JobKey>> PauseJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        return PauseJobsWith(jobKeys, details: null, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The whole set in one lock pass, every trigger stamped with the same instant.
    /// </remarks>
    public ValueTask<List<JobKey>> PauseJobsWith(
        IReadOnlyCollection<JobKey> jobKeys,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            PauseInfo? pause = PauseDetails.Record(details, timeProvider.GetUtcNow());
            List<JobKey> paused = new List<JobKey>(jobKeys.Count);
            foreach (JobKey jobKey in jobKeys)
            {
                if (PauseJobNoLock(jobKey, pause))
                {
                    paused.Add(jobKey);
                }
            }

            return new ValueTask<List<JobKey>>(paused);
        }
    }

    private bool PauseJobNoLock(JobKey jobKey, PauseInfo? pause)
    {
        if (!jobsByKey.ContainsKey(jobKey))
        {
            return false;
        }

        resumedJobsInPausedGroups.Remove(jobKey);
        var triggerKeysForJob = GetTriggerKeysForJobNoLock(jobKey);
        foreach (TriggerKey key in triggerKeysForJob)
        {
            PauseTriggerNoLock(key, pause);
        }

        return true;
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
    public ValueTask<List<string>> PauseJobGroups(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        return PauseJobGroupsWith(matcher, details: null, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<List<string>> PauseJobGroupsWith(GroupMatcher<JobKey> matcher, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            PauseInfo? pause = PauseDetails.Record(details, timeProvider.GetUtcNow());
            List<string> matchedGroups = [];
            StringOperator op = matcher.CompareWithOperator;
            if (StringOperator.Equality.Equals(op))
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
            // That group keeps the record it had, and is in the answer, as on the ADO.NET store.
            foreach (string group in matchedGroups)
            {
                resumedJobsInPausedGroups.RemoveWhere(k => k.Group == group);
                pausedJobGroups.TryAdd(group, pause);

                foreach (JobKey jobKey in GetJobKeysNoLock(GroupMatcher<JobKey>.GroupEquals(group)))
                {
                    foreach (TriggerKey key in GetTriggerKeysForJobNoLock(jobKey))
                    {
                        PauseTriggerNoLock(key, pause);
                    }
                }
            }

            return new ValueTask<List<string>>(matchedGroups);
        }
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="ITrigger" /> with the given key.
    /// </summary>
    /// <remarks>
    /// If the <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </remarks>
    public async ValueTask<bool> ResumeTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        bool resumed;

        lock (lockObject)
        {
            resumed = ResumeTriggerNoLock(triggerKey, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    /// <summary>
    /// Resumes the whole set inside one lock pass rather than taking the lock per key.
    /// </summary>
    public async ValueTask<List<TriggerKey>> ResumeTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        List<TriggerKey> resumed = new List<TriggerKey>(triggerKeys.Count);

        lock (lockObject)
        {
            foreach (TriggerKey triggerKey in triggerKeys)
            {
                if (ResumeTriggerNoLock(triggerKey, ref pending))
                {
                    resumed.Add(triggerKey);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    private bool ResumeTriggerNoLock(TriggerKey triggerKey, ref PendingSignals pending)
    {
        // does the trigger exist?
        if (!triggersByKey.TryGetValue(triggerKey, out var tw))
        {
            return false;
        }

        // if the trigger is not paused resuming it does not make sense...
        if (tw.state != StoredTriggerState.Paused &&
            tw.state != StoredTriggerState.PausedBlocked)
        {
            return false;
        }

        if (blockedJobs.Contains(tw.JobKey)
            || (tw.state == StoredTriggerState.PausedBlocked && executingFireInstances.ContainsKey(tw.TriggerKey)))
        {
            // Blocked by its job, or by a BufferOne firing of its own that is still running — which is
            // the only other way a trigger comes to be blocked, and which releases it when it ends.
            tw.state = StoredTriggerState.Blocked;
        }
        else
        {
            tw.state = StoredTriggerState.Waiting;
        }

        tw.pause = null;

        // A misfire policy that throws leaves the trigger resumed as it was, for acquisition to handle the
        // misfire again, or ERROR if that failure reached the limit; the rest of a set is resumed all the
        // same, and the caller is not handed the calendar's exception (#3985).
        TryApplyMisfireNoLock(tw, ref pending, out _);

        if (tw.state == StoredTriggerState.Waiting)
        {
            timeTriggers.Add(tw);
        }

        return true;
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="ITrigger" />s in the
    /// given group.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    public async ValueTask<List<string>> ResumeTriggerGroups(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        List<string> resumedGroups;

        lock (lockObject)
        {
            resumedGroups = ResumeTriggersNoLock(matcher, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return resumedGroups;
    }

    private List<string> ResumeTriggersNoLock(GroupMatcher<TriggerKey> matcher, ref PendingSignals pending)
    {
        var groups = new HashSet<string>();
        var keys = GetTriggerKeysNoLock(matcher);

        foreach (TriggerKey triggerKey in keys)
        {
            groups.Add(triggerKey.Group);
            if (triggersByKey.TryGetValue(triggerKey, out var tw))
            {
                string jobGroup = tw.JobKey.Group;
                if (pausedJobGroups.ContainsKey(jobGroup))
                {
                    continue;
                }
            }

            ResumeTriggerNoLock(triggerKey, ref pending);
        }

        // Forget the pause of every group the matcher selects, whichever operator it carries — the
        // pause is recorded per matched group, so a resume that only understood equality would leave
        // the groups a prefix pause recorded paused forever. A group that holds no trigger is resumed by
        // this alone, so it is in the answer too.
        StringOperator op = matcher.CompareWithOperator;
        string matcherGroup = matcher.CompareToValue;
        if (StringOperator.Equality.Equals(op))
        {
            if (pausedTriggerGroups.Remove(matcherGroup))
            {
                groups.Add(matcherGroup);
            }
        }
        else
        {
            foreach (string group in pausedTriggerGroups.Keys.Where(group => op.Evaluate(group, matcherGroup)).ToList())
            {
                pausedTriggerGroups.Remove(group);
                groups.Add(group);
            }
        }

        return [..groups];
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
    public async ValueTask<bool> ResumeJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        bool resumed;

        lock (lockObject)
        {
            resumed = ResumeJobNoLock(jobKey, ref pending);
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    /// <summary>
    /// Resumes the whole set inside one lock pass rather than taking the lock per key.
    /// </summary>
    public async ValueTask<List<JobKey>> ResumeJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        List<JobKey> resumed = new List<JobKey>(jobKeys.Count);

        lock (lockObject)
        {
            foreach (JobKey jobKey in jobKeys)
            {
                if (ResumeJobNoLock(jobKey, ref pending))
                {
                    resumed.Add(jobKey);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    private bool ResumeJobNoLock(JobKey jobKey, ref PendingSignals pending)
    {
        if (!jobsByKey.ContainsKey(jobKey))
        {
            return false;
        }

        if (pausedJobGroups.ContainsKey(jobKey.Group))
        {
            resumedJobsInPausedGroups.Add(jobKey);
        }

        var triggerKeysForJob = GetTriggerKeysForJobNoLock(jobKey);
        foreach (TriggerKey key in triggerKeysForJob)
        {
            ResumeTriggerNoLock(key, ref pending);
        }

        return true;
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
    public async ValueTask<List<string>> ResumeJobGroups(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;
        HashSet<string> resumedGroups = [];

        lock (lockObject)
        {
            var keys = GetJobKeysNoLock(matcher);

            foreach (string pausedJobGroup in pausedJobGroups.Keys)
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
                var triggerKeys = GetTriggerKeysForJobNoLock(key);
                foreach (TriggerKey triggerKey in triggerKeys)
                {
                    ResumeTriggerNoLock(triggerKey, ref pending);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return [.. resumedGroups];
    }

    /// <summary>
    /// Pause all triggers - equivalent of calling <see cref="PauseTriggerGroups" />
    /// on every group.
    /// <para>
    /// When <see cref="ResumeAll" /> is called (to un-pause), trigger misfire
    /// instructions WILL be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="ResumeAll(CancellationToken)" />
    public ValueTask PauseAll(CancellationToken cancellationToken = default)
    {
        return PauseAllWith(details: null, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask PauseAllWith(PauseDetails? details, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            PauseInfo? pause = PauseDetails.Record(details, timeProvider.GetUtcNow());
            foreach (string groupName in triggersByGroup.Keys)
            {
                PauseTriggersNoLock(GroupMatcher<TriggerKey>.GroupEquals(groupName), pause);
            }
        }

        return default;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The record on the trigger, and for a trigger paused without one — stored into a group that was
    /// already paused — its trigger group's, then its job group's. A job resumed on its own inside a
    /// paused job group is not paused by that group, so that group's record is not its answer.
    /// </remarks>
    public ValueTask<PauseInfo?> GetTriggerPause(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);

        lock (lockObject)
        {
            if (!triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? tw)
                || tw.state is not (StoredTriggerState.Paused or StoredTriggerState.PausedBlocked))
            {
                return new ValueTask<PauseInfo?>((PauseInfo?) null);
            }

            return new ValueTask<PauseInfo?>(TriggerPauseNoLock(tw));
        }
    }

    /// <summary>
    /// The record a paused trigger answers: its own, else its trigger group's, else its job group's.
    /// </summary>
    private PauseInfo? TriggerPauseNoLock(TriggerWrapper tw)
    {
        if (tw.pause is not null)
        {
            return tw.pause;
        }

        // A group paused without a reason is in the map with no record, so it answers nothing and
        // the job group is asked next, as for a group that is not paused at all.
        if (pausedTriggerGroups.GetValueOrDefault(tw.TriggerKey.Group) is { } groupPause)
        {
            return groupPause;
        }

        bool pausedByJobGroup = pausedJobGroups.TryGetValue(tw.JobKey.Group, out PauseInfo? jobGroupPause)
                                && !resumedJobsInPausedGroups.Contains(tw.JobKey);
        return pausedByJobGroup ? jobGroupPause : null;
    }

    /// <inheritdoc />
    public ValueTask<PauseInfo?> GetTriggerGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);

        lock (lockObject)
        {
            return new ValueTask<PauseInfo?>(pausedTriggerGroups.GetValueOrDefault(groupName));
        }
    }

    /// <inheritdoc />
    public ValueTask<PauseInfo?> GetJobGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);

        lock (lockObject)
        {
            return new ValueTask<PauseInfo?>(pausedJobGroups.GetValueOrDefault(groupName));
        }
    }

    /// <summary>
    /// Resume (un-pause) all triggers - equivalent of calling <see cref="ResumeTriggerGroups" />
    /// on every trigger group and setting all job groups unpaused />.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="PauseAll(CancellationToken)" />
    public async ValueTask ResumeAll(CancellationToken cancellationToken = default)
    {
        PendingSignals pending = default;

        lock (lockObject)
        {
            // TODO need a match all here!
            pausedJobGroups.Clear();
            resumedJobsInPausedGroups.Clear();

            foreach (string groupName in triggersByGroup.Keys)
            {
                ResumeTriggersNoLock(GroupMatcher<TriggerKey>.GroupEquals(groupName), ref pending);
            }

            // make sure we don't have anything left in groups
            pausedTriggerGroups.Clear();
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the misfire.
    /// </summary>
    /// <param name="tw">The trigger wrapper.</param>
    /// <param name="pending">
    /// Collects the misfire notification, and the finalization that may follow it, for the caller to
    /// raise once the store's lock is released.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the next fire time of the trigger was updated from either
    /// one value to another, or from a given value to <see langword="null"/>; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    private bool ApplyMisfireNoLock(TriggerWrapper tw, ref PendingSignals pending)
    {
        if (tw.Trigger.MisfireInstructionCode == MisfireInstruction.IgnoreMisfirePolicy)
        {
            return false;
        }

        // The trigger's own threshold where it has one, shorter or longer than the store's (#4070).
        DateTimeOffset misfireTime = MisfireThresholds.MisfireTime(timeProvider.GetUtcNow(), tw.Trigger, MisfireThreshold);

        DateTimeOffset? tnft = tw.Trigger.NextFireTimeUtc;
        if (!tnft.HasValue || tnft.GetValueOrDefault() > misfireTime)
        {
            return false;
        }

        ICalendar? calendar = null;
        if (tw.Trigger.CalendarName is not null)
        {
            calendarsByName.TryGetValue(tw.Trigger.CalendarName, out calendar);
        }

        // Cloned here rather than at the point the notification is raised: the listener is told about
        // the trigger as it was when it misfired, which is what it saw before this method deferred the
        // notification, and UpdateAfterMisfire is about to move the trigger on.
        pending.RecordMisfire(tw.Trigger.Clone());

        // Save the original scheduled fire time before misfire handling changes it.
        var originalFireTime = tnft;
        DateTimeOffset policyStarted = timeProvider.GetUtcNow();

        // The stored trigger as it was, kept only while application code moves it on: a calendar, or a
        // trigger type Quartz did not write. A throw out of either leaves the trigger as it found it, as a
        // fire that fails does, and TryApplyMisfireNoLock answers it as that trigger's failure (#3985).
        IOperableTrigger? unapplied = calendar is not null || !IsQuartzTrigger(tw.Trigger)
            ? (IOperableTrigger) tw.Trigger.Clone()
            : null;

        try
        {
            tw.Trigger.UpdateAfterMisfire(calendar);
        }
        catch
        {
            if (unapplied is not null)
            {
                tw.Trigger = unapplied;
            }

            throw;
        }

        // A misfire handled ends the trigger's run of failures. One volatile read while nothing has failed.
        fireFailures.Clear(tw.TriggerKey);

        // The occurrence that was waiting to be retried has been missed, and misfire handling has just
        // recomputed the trigger from its schedule. Whatever it fires next is a fresh occurrence, so
        // it starts with no retries behind it; the trigger's own misfire instruction decides what that
        // fire is, and there is deliberately no retry-specific misfire policy.
        tw.Trigger.RetryAttempt = 0;

        // Only save for "fire now" misfire policies (FireOnceNow, FireNow, RescheduleNowWith*).
        // "Reschedule next" policies (DoNothing, RescheduleNextWith*) set it to a future
        // schedule time, which is the ScheduledFireTimeUtc of the firing it leads to.
        var updatedTnft = tw.Trigger.NextFireTimeUtc;
        if (tw.Trigger is TriggerBase abstractTrigger
            && originalFireTime.HasValue && updatedTnft.HasValue
            && originalFireTime.Value != updatedTnft.Value
            && TriggerBase.MisfirePolicyFiresNow(updatedTnft.Value, policyStarted, timeProvider.GetUtcNow()))
        {
            abstractTrigger.MisfiredFromFireTimeUtc = originalFireTime;
        }

        if (!updatedTnft.HasValue)
        {
            tw.state = StoredTriggerState.Complete;
            pending.RecordFinalized(tw.Trigger);

            // We do not remove the trigger that we applied the misfire for (since its next fire time has been
            // updated). Instead we remove a trigger with the same trigger key, but with no next fire time set.
            timeTriggers.Remove(tw);
        }
        else if (tnft.GetValueOrDefault() == updatedTnft.GetValueOrDefault())
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Applies the trigger's misfire policy with <see cref="ApplyMisfireNoLock" />, and answers a throw
    /// out of it as a failure of this trigger alone, so that the acquisition pass, completion or resume
    /// handling it goes on with the rest (#3985).
    /// </summary>
    /// <param name="tw">The trigger wrapper.</param>
    /// <param name="pending">What the caller raises once the store's lock is released.</param>
    /// <param name="misfired">
    /// What <see cref="ApplyMisfireNoLock" /> answered, or <see langword="false" /> when it threw.
    /// </param>
    /// <returns>
    /// <see langword="false" /> when the policy threw. The trigger is left as it was, for its misfire to
    /// be handled again once it is back in the schedule, and the failure counts toward
    /// <see cref="MaxConsecutiveFireFailures" />: the one that reaches it sets the trigger ERROR.
    /// </returns>
    private bool TryApplyMisfireNoLock(TriggerWrapper tw, ref PendingSignals pending, out bool misfired)
    {
        try
        {
            misfired = ApplyMisfireNoLock(tw, ref pending);
            return true;
        }
        catch (Exception e)
        {
            misfired = false;
            logger.TriggerMisfireHandlingFailed(tw.TriggerKey, e);
            CountFailureNoLock(tw, ref pending, misfire: true);
            return false;
        }
    }

    /// <summary>
    /// Get a handle to the next trigger to be fired, and mark it as 'reserved'
    /// by the calling scheduler.
    /// </summary>
    /// <seealso cref="ITrigger" />
    /// <inheritdoc />
    public async ValueTask<List<IOperableTrigger>> AcquireNextTriggers(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        PendingSignals pending = default;
        List<IOperableTrigger> result = [];

        lock (lockObject)
        {
            // return empty list if store has no triggers. Returning from inside the lock skips the
            // notification flush below, which is only safe because nothing has been recorded yet.
            if (timeTriggers.Count == 0)
            {
                return result;
            }

            AcquireNextTriggersNoLock(request, result, ref pending, out _);
        }

        // Before the batch is handed back, so that every misfire this pass applied has been announced
        // by the time the caller can fire anything it acquired.
        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// One hold of the store's lock for the round: the triggers are acquired as
    /// <see cref="AcquireNextTriggers" /> acquires them, and those already due are fired as
    /// <see cref="TriggersFired" /> fires them, with nothing able to take the lock between the two.
    /// </para>
    /// <para>
    /// The misfires the acquisition applied, and anything a fire recorded, are announced after the lock
    /// and before the round is handed back, as each of the two operations announces its own.
    /// </para>
    /// </remarks>
    public ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        PendingSignals pending = default;
        TriggerAcquisitionResult acquired = AcquireAndFireDue(request, ref pending);

        // The ordinary round records nothing to announce, so it returns without awaiting.
        ValueTask raised = pending.Raise(signaler, cancellationToken);
        if (raised.IsCompletedSuccessfully)
        {
            raised.GetAwaiter().GetResult();
            return new ValueTask<TriggerAcquisitionResult>(acquired);
        }

        return AfterRaised(raised, acquired);

        static async ValueTask<TriggerAcquisitionResult> AfterRaised(ValueTask raised, TriggerAcquisitionResult acquired)
        {
            await raised.ConfigureAwait(false);
            return acquired;
        }
    }

    private TriggerAcquisitionResult AcquireAndFireDue(TriggerAcquisitionRequest request, ref PendingSignals pending)
    {
        lock (lockObject)
        {
            List<IOperableTrigger> acquired = [];
            HashSet<string>? groupsAtLimit = null;
            if (timeTriggers.Count > 0)
            {
                AcquireNextTriggersNoLock(request, acquired, ref pending, out groupsAtLimit);
            }

            // Due by the store's clock now, with the round acquired: what has come due while it was being
            // acquired is fired with the rest rather than waited for.
            DateTimeOffset now = timeProvider.GetUtcNow();
            int dueCount = 0;
            foreach (IOperableTrigger trigger in acquired)
            {
                if (trigger.NextFireTimeUtc <= now)
                {
                    dueCount++;
                }
            }

            if (dueCount == 0)
            {
                return new TriggerAcquisitionResult { Pending = acquired, GroupsAtLimit = groupsAtLimit };
            }

            List<IOperableTrigger> due;
            List<IOperableTrigger>? notDue = null;
            if (dueCount == acquired.Count)
            {
                due = acquired;
            }
            else
            {
                due = new List<IOperableTrigger>(dueCount);
                notDue = new List<IOperableTrigger>(acquired.Count - dueCount);
                foreach (IOperableTrigger trigger in acquired)
                {
                    (trigger.NextFireTimeUtc <= now ? due : notDue).Add(trigger);
                }
            }

            List<TriggerFiredResult> fired = new(due.Count);
            foreach (IOperableTrigger trigger in due)
            {
                try
                {
                    fired.Add(FireAcquiredTriggerNoLock(trigger, ref pending));
                }
                catch (Exception e)
                {
                    // Something the fire does not expect, from code of a trigger type Quartz did not write.
                    // TriggersFired throws it, and the scheduler releases the batch it acquired (#3981); a
                    // round that threw would hand the scheduler nothing to release, so the fire fails alone,
                    // as one the fire does expect fails, for the scheduler to release.
                    fired.Add(FailFireNoLock(triggersByKey[trigger.Key], unfired: null, e, ref pending));
                }
            }

            return notDue is null
                ? new TriggerAcquisitionResult { Due = due, Fired = fired, GroupsAtLimit = groupsAtLimit }
                : new TriggerAcquisitionResult { Due = due, Fired = fired, Pending = notDue, GroupsAtLimit = groupsAtLimit };
        }
    }

    /// <summary>
    /// The filter the last acquisition carried, and what it was built from, so that the rounds that
    /// carry the same instances — all of them, from one scheduler thread — build nothing.
    /// </summary>
    private IReadOnlyCollection<ExecutionGroupScope>? routingServedSource;

    private IReadOnlyCollection<ExecutionGroupScope>? routingRefusedSource;

    private ExecutionGroupRouting? routingCache;

    /// <summary>
    /// The routing <paramref name="request" /> asks for, or <see langword="null" /> when it asks for
    /// none. Called under the store's lock.
    /// </summary>
    private ExecutionGroupRouting? RoutingOf(TriggerAcquisitionRequest request)
    {
        if (!ReferenceEquals(request.ServedExecutionGroups, routingServedSource)
            || !ReferenceEquals(request.RefusedExecutionGroups, routingRefusedSource))
        {
            routingServedSource = request.ServedExecutionGroups;
            routingRefusedSource = request.RefusedExecutionGroups;
            routingCache = ExecutionGroupRouting.FromScopes(request.ServedExecutionGroups, request.RefusedExecutionGroups);
        }

        return routingCache;
    }

    /// <summary>
    /// Acquires the next triggers to fire into <paramref name="result" />, with the store's lock held.
    /// </summary>
    /// <param name="request">What the scheduler asked for.</param>
    /// <param name="result">Where the acquired triggers go.</param>
    /// <param name="pending">The signals this pass records, to be raised after the lock.</param>
    /// <param name="groupsAtLimit">The execution groups whose limit turned a due trigger away, by the
    /// key the limit was evaluated under; <see langword="null" /> when none did (#4033).</param>
    private void AcquireNextTriggersNoLock(
        TriggerAcquisitionRequest request,
        List<IOperableTrigger> result,
        ref PendingSignals pending,
        out HashSet<string>? groupsAtLimit)
    {
        // Every set stays null until something needs it. Only a job that disallows concurrent
        // execution fills the first, only a trigger that is turned away fills the second, and only a
        // limit turning one away fills the third, so on the attempts that dominate a running scheduler
        // none is ever created.
        HashSet<JobKey>? acquiredJobKeysForNoConcurrentExec = null;
        HashSet<TriggerWrapper>? excludedTriggers = null;
        groupsAtLimit = null;
        DateTimeOffset batchEnd = request.NoLaterThan;

        // execution limits will be modified during processing
        ExecutionSlots? executionSlots = request.ExecutionLimits?.CreateSlots(
            request.ExecutionLimits.HasClusterScopedLimits ? CollectInFlightExecutionGroupsNoLock() : null);

        // The names are compared against JobType.FullName, which is the same string the ADO store
        // writes into JOB_CLASS_NAME and compares its NOT IN clause against, so one exclusion set
        // means the same thing to both stores. Ordinal, because a type name is not prose.
        HashSet<string>? excludedJobTypeNames = request.ExcludedJobTypeNames is { Count: > 0 } names
            ? new HashSet<string>(names, StringComparer.Ordinal)
            : null;

        // Which execution groups this node serves, rebuilt only when the request carries a filter it
        // has not seen: the scheduler thread hands the same two instances over every round.
        ExecutionGroupRouting? routing = RoutingOf(request);

        // One reading for the batch, stamped on every trigger it reserves. This is bookkeeping -
        // what the execution listing reports for a reservation until the firing overwrites it with
        // the execution's start - and the reservations really are one act of the store's, taken
        // under one lock without yielding. A reading per trigger cost a clock read per firing to
        // record instants a few hundred nanoseconds apart (#3802).
        DateTimeOffset acquiredAtUtc = timeProvider.GetUtcNow();

        while (true)
        {
            var tw = timeTriggers.Min;
            if (tw is null)
            {
                break;
            }

            // It would've been more efficient to only remove the trigger if we're really acquiring it, but
            // we need to remove it before we apply the misfire. It not, after having updated the trigger,
            // we'd attempt to remove the trigger with the new next fire time which would no longer match
            // the trigger in the 'timeTriggers' set.
            timeTriggers.Remove(tw);

            // Use a local for the next fire time to reduce number of interface calls.
            var tnft = tw.Trigger.NextFireTimeUtc;

            // When the trigger is not scheduled to fire, continue with the next trigger.
            if (!tnft.HasValue)
            {
                continue;
            }

            // A trigger in a group this node does not serve is declined for the pass, before the
            // misfire check: it gets no misfire policy applied and no notification raised, and goes
            // back with the triggers the pass turned away. It waits, as it is, for a request that serves
            // it (#4069). Every round walks the due unserved triggers again, which only a store nothing
            // else shares pays for — and there a refused group is a group nothing runs, which the
            // startup log says.
            if (routing is not null && !routing.Serves(tw.Trigger.ExecutionGroup))
            {
                excludedTriggers ??= [];
                excludedTriggers.Add(tw);
                continue;
            }

            if (!TryApplyMisfireNoLock(tw, ref pending, out bool misfired))
            {
                // Left as it was, and out of this pass, which goes on without it. It goes back with the
                // triggers the pass turned away, so the pass does not take it up again, unless the failure
                // set it ERROR (#3985).
                if (tw.state == StoredTriggerState.Waiting)
                {
                    excludedTriggers ??= [];
                    excludedTriggers.Add(tw);
                }

                continue;
            }

            if (misfired)
            {
                // If - after applying the misfire policy - the trigger is still scheduled to fire, we'll
                // add it back to the set of triggers. We cannot use the "cached" next fire time here as
                // it has been updated in ApplyMisfire(TriggerWrapper tw).
                if (tw.Trigger.NextFireTimeUtc is not null)
                {
                    timeTriggers.Add(tw);
                }

                continue;
            }

            // The first trigger that is scheduled to fire after the window for the current batch completes
            // the current batch.
            if (tnft.GetValueOrDefault() > batchEnd)
            {
                // Since we removed the trigger from 'timeTriggers' earlier, we now need to add it back.
                timeTriggers.Add(tw);
                break;
            }

            JobKey jobKey = tw.JobKey;

            // A trigger whose job is gone cannot be fired. Skipping it leaves it out of timeTriggers,
            // where it stays until something stores or resumes it again; throwing here would instead
            // take down the acquisition loop and stop every other trigger from firing.
            if (!jobsByKey.TryGetValue(jobKey, out var jobWrapper))
            {
                logger.TriggerSkippedJobMissing(tw.TriggerKey, jobKey);
                continue;
            }

            IJobDetail job = jobWrapper.JobDetail;

            // An excluded job type is declined for this attempt only, so the trigger goes back into
            // timeTriggers with the rest of the turned-away ones rather than being dropped: the next
            // request may carry a different exclusion set, and a trigger left out of timeTriggers
            // stays out until something stores or resumes it again.
            if (excludedJobTypeNames is not null && excludedJobTypeNames.Contains(job.JobType.FullName))
            {
                excludedTriggers ??= [];
                excludedTriggers.Add(tw);
                continue;
            }

            // If trigger's job disallows concurrent execution and the job was already added to the result,
            // then we'll add the trigger to the list of excluded triggers (which we'll add back to the set
            // of time triggers after we've completed the current batch) and skip the trigger.
            if (job.ConcurrentExecutionDisallowed)
            {
                acquiredJobKeysForNoConcurrentExec ??= [];
                if (!acquiredJobKeysForNoConcurrentExec.Add(jobKey))
                {
                    excludedTriggers ??= [];
                    excludedTriggers.Add(tw);
                    continue; // go to next trigger in store.
                }
            }

            // Check execution group limits
            if (executionSlots is not null)
            {
                // The trigger group goes along because the limits may be configured to stand in for
                // an execution group the trigger does not carry - a recovery trigger's being the group
                // of the trigger it replays (#4142).
                string limitTriggerGroup = ExecutionLimits.LimitTriggerGroup(tw.Trigger);
                if (!executionSlots.TryTake(tw.Trigger.ExecutionGroup, limitTriggerGroup))
                {
                    excludedTriggers ??= [];
                    excludedTriggers.Add(tw);

                    // Named by the key the ledger refused it under, which is the key the scheduler
                    // counts the group's firings against: a firing of the group ending is what frees
                    // the slot this trigger waited for (#4033).
                    groupsAtLimit ??= new HashSet<string>(StringComparer.Ordinal);
                    groupsAtLimit.Add(ExecutionLimits.ResolveGroupKey(
                        tw.Trigger.ExecutionGroup,
                        limitTriggerGroup,
                        request.ExecutionLimits!.UsesTriggerGroupWhenUnset));
                    continue;
                }
            }

            tw.state = StoredTriggerState.Acquired;
            tw.Trigger.FireInstanceId = GetFiredTriggerRecordId();

            // The reservation's own timestamp, which is what the ADO store writes into FIRED_TIME
            // when it inserts the ACQUIRED row; the execution listing reports it until the firing
            // starts and overwrites it with the execution's start. Taken once for the batch, above.
            tw.acquiredAtUtc = acquiredAtUtc;

            IOperableTrigger trig = (IOperableTrigger) tw.Trigger.Clone();

            result.Add(trig);

            if (result.Count == request.MaxCount)
            {
                break;
            }

            // Use the next fire time of the first acquired trigger to update the maximum next fire
            // time that we accept for this batch. We only perform this update if we want to acquire
            // more than one trigger.
            if (result.Count == 1)
            {
                var now = timeProvider.GetUtcNow();
                var nextFireTime = tnft.GetValueOrDefault();
                var max = now > nextFireTime ? now : nextFireTime;

                batchEnd = max + request.TimeWindow;
            }
        }

        // If we did excluded triggers to prevent ACQUIRE state due to DisallowConcurrentExecution, we need to add them back to store.
        if (excludedTriggers is not null)
        {
            foreach (var excludedTrigger in excludedTriggers)
            {
                timeTriggers.Add(excludedTrigger);
            }
        }
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler no longer plans to
    /// fire the given <see cref="ITrigger" />, that it had previously acquired
    /// (reserved).
    /// </summary>
    public ValueTask ReleaseAcquiredTrigger(IOperableTrigger trigger, CancellationToken cancellationToken = default)
    {
        lock (lockObject)
        {
            // Releasing means the scheduler is not going to run this fire after all, so anything recorded
            // for it has to go: the scheduler releases the whole batch when TriggersFired fails part-way,
            // and no completion will ever arrive for the fires it had already recorded. Note this does not
            // undo the blocking fan-out TriggersFired applies for a non-concurrent job — only
            // TriggeredJobComplete does that, which is why the scheduler uses it on every path where a job
            // actually started.
            ReleaseExecutionNoLock(trigger.Key, trigger.FireInstanceId!);

            if (triggersByKey.TryGetValue(trigger.Key, out var tw) && tw.state == StoredTriggerState.Acquired)
            {
                tw.state = StoredTriggerState.Waiting;
                timeTriggers.Add(tw);
            }
        }

        return default;
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler is now firing the
    /// given <see cref="ITrigger" /> (executing its associated <see cref="IJob" />),
    /// that it had previously acquired (reserved).
    /// </summary>
    public ValueTask<List<TriggerFiredResult>> TriggersFired(IReadOnlyCollection<IOperableTrigger> triggers, CancellationToken cancellationToken = default)
    {
        // Only a firing its overlap policy skipped leaves anything to announce, so the ordinary batch
        // allocates nothing for this and returns without awaiting.
        PendingSignals pending = default;
        List<TriggerFiredResult> fired = FireAcquiredTriggers(triggers, ref pending);

        ValueTask raised = pending.Raise(signaler, cancellationToken);
        if (raised.IsCompletedSuccessfully)
        {
            raised.GetAwaiter().GetResult();
            return new ValueTask<List<TriggerFiredResult>>(fired);
        }

        return AfterRaised(raised, fired);

        static async ValueTask<List<TriggerFiredResult>> AfterRaised(ValueTask raised, List<TriggerFiredResult> fired)
        {
            await raised.ConfigureAwait(false);
            return fired;
        }
    }

    private List<TriggerFiredResult> FireAcquiredTriggers(IReadOnlyCollection<IOperableTrigger> triggers, ref PendingSignals pending)
    {
        lock (lockObject)
        {
            List<TriggerFiredResult> results = new(triggers.Count);

            foreach (IOperableTrigger trigger in triggers)
            {
                results.Add(FireAcquiredTriggerNoLock(trigger, ref pending));
            }

            return results;
        }
    }

    /// <summary>
    /// Fires one trigger this store acquired, with the store's lock held, and says what became of it.
    /// </summary>
    /// <param name="trigger">The scheduler's copy of the acquired trigger, which the fire advances.</param>
    /// <param name="pending">What the fire has to announce once the lock is released.</param>
    private TriggerFiredResult FireAcquiredTriggerNoLock(IOperableTrigger trigger, ref PendingSignals pending)
    {
        // was the trigger deleted since being acquired?
        if (!triggersByKey.TryGetValue(trigger.Key, out var tw))
        {
            return TriggerFiredResult.NotFired;
        }

        // was the trigger completed, paused, blocked, etc. since being acquired?
        if (tw.state != StoredTriggerState.Acquired)
        {
            return TriggerFiredResult.NotFired;
        }

        ICalendar? calendar = null;
        if (tw.Trigger.CalendarName is not null)
        {
            calendarsByName.TryGetValue(tw.Trigger.CalendarName, out calendar);
            if (calendar is null)
            {
                logger.TriggerReferencesMissingCalendar(tw.Trigger.Key, tw.Trigger.CalendarName);
                return TriggerFiredResult.NotFired;
            }
        }

        // Was the job deleted since the trigger was acquired? Checked here, with the other
        // bail-outs, because everything below mutates the trigger: once it has left timeTriggers
        // and been moved off Acquired, ReleaseAcquiredTrigger can no longer re-arm it and the
        // trigger would stop firing altogether.
        if (!jobsByKey.TryGetValue(trigger.JobKey, out var jobWrapper))
        {
            return TriggerFiredResult.NotFired;
        }

        // The trigger's overlap policy, asked only when an earlier firing of this trigger is
        // still running and nothing else holds it back: a job that disallows concurrent
        // execution never gets here while one of its firings runs, and a retry continues an
        // occurrence rather than starting one. Default and AllowAll never look.
        OverlapPolicy overlapPolicy = tw.Trigger.OverlapPolicy;
        List<string>? superseded = null;
        bool skip = false;
        if (overlapPolicy is OverlapPolicy.Skip or OverlapPolicy.CancelPrevious
            && trigger.RetryAttempt == 0
            && !jobWrapper.JobDetail.ConcurrentExecutionDisallowed
            && executingFireInstances.TryGetValue(tw.TriggerKey, out var running))
        {
            if (overlapPolicy == OverlapPolicy.Skip)
            {
                skip = true;
            }
            else
            {
                // CancelPrevious. Every firing this store knows of runs in this process, so every
                // one of them can be interrupted and none is ever waited for.
                superseded = [.. running.Keys];
            }
        }

        // The stored trigger as it was acquired, kept only while application code is about to
        // advance it: a calendar, or a trigger type Quartz did not write. Either can throw
        // part-way, and a fire that failed must leave the trigger as it found it (#3974).
        IOperableTrigger? unfired = calendar is not null || !IsQuartzTrigger(tw.Trigger)
            ? (IOperableTrigger) tw.Trigger.Clone()
            : null;

        DateTimeOffset? prevFireTime = trigger.PreviousFireTimeUtc;
        DateTimeOffset? scheduledFireTime = null;
        DateTimeOffset? firingScheduledTime;
        try
        {
            if (skip)
            {
                SkipOverlappingFiringNoLock(tw, calendar, ref pending);
                fireFailures.Clear(tw.TriggerKey);
                return TriggerFiredResult.Declined;
            }

            // Read saved original fire time (set during ApplyMisfireNoLock if a misfire occurred)
            if (trigger is TriggerBase at)
            {
                scheduledFireTime = at.MisfiredFromFireTimeUtc;
                at.MisfiredFromFireTimeUtc = null;
            }
            if (tw.Trigger is TriggerBase twAt)
            {
                twAt.MisfiredFromFireTimeUtc = null;
            }

            // in case trigger was replaced between acquiring and firing
            timeTriggers.Remove(tw);

            // The fire time this firing is for, read while it is still the trigger's next one —
            // the execution listing reports it, the start-delay histogram measures from it, and
            // Triggered() is about to move it on.
            firingScheduledTime = trigger.NextFireTimeUtc;

            // call triggered on our copy, and the scheduler's copy. A trigger carrying a retry
            // attempt is being fired for a retry rather than for a scheduled occurrence, so it
            // advances past the retry instant without burning a count or moving its previous fire
            // time - the same dispatch on TriggerBase the misfire original fire time uses above.
            bool firingRetry = trigger.RetryAttempt > 0 && tw.Trigger is TriggerBase && trigger is TriggerBase;
            if (firingRetry)
            {
                ((TriggerBase) tw.Trigger).RetryFired(calendar);
                ((TriggerBase) trigger).RetryFired(calendar);
            }
            else
            {
                // The next fire time is computed once where the copy would provably compute the
                // same one, and on each instance otherwise; TriggerCopyFiring says which is which.
                TriggerCopyFiring.Triggered(tw.Trigger, trigger, calendar);
            }
        }
        catch (Exception e)
        {
            // Nothing above has been recorded yet, so the fire fails alone and the rest of the
            // batch goes on, as the persistent store rolls back only the fire that failed.
            return FailFireNoLock(tw, unfired, e, ref pending);
        }

        // Deliberately not an "executing" state: this field decides whether the trigger can be
        // acquired and fired again, and TriggersFired/ReleaseAcquiredTrigger/the blocking fan-out
        // below all depend on it being Waiting or Blocked here. Executions are tracked separately,
        // in executingFireInstances.
        tw.state = StoredTriggerState.Waiting;

        var jobDetail = jobWrapper.JobDetail.Clone();
        TriggerFiredBundle bndle = new TriggerFiredBundle
        {
            JobDetail = jobDetail,
            Trigger = trigger,
            Calendar = calendar,
            Recovering = false,
            FireTimeUtc = timeProvider.GetUtcNow(),
            ScheduledFireTimeUtc = scheduledFireTime ?? trigger.PreviousFireTimeUtc,
            DueTimeUtc = firingScheduledTime,
            PreviousFireTimeUtc = prevFireTime,
            NextFireTimeUtc = trigger.NextFireTimeUtc,
            SupersededFireInstanceIds = superseded,
        };

        IJobDetail job = bndle.JobDetail;

        if (job.ConcurrentExecutionDisallowed)
        {
            var triggerWrappersForJob = GetTriggerWrappersForJobNoLock(job.Key);

            foreach (TriggerWrapper ttw in triggerWrappersForJob.Values)
            {
                if (ttw.state == StoredTriggerState.Waiting)
                {
                    ttw.state = StoredTriggerState.Blocked;
                }

                if (ttw.state == StoredTriggerState.Paused)
                {
                    ttw.state = StoredTriggerState.PausedBlocked;
                }

                timeTriggers.Remove(ttw);
            }

            blockedJobs.Add(job.Key);
        }
        else if (tw.Trigger.NextFireTimeUtc is not null)
        {
            if (overlapPolicy == OverlapPolicy.BufferOne || FixedDelaySchedule.Applies(tw.Trigger))
            {
                // Held back while this firing runs, as a [DisallowConcurrentExecution] job's
                // triggers are, but for this trigger alone. The completion lets go of it — and a
                // trigger that measures from completion takes its next fire time from it (#4140).
                tw.state = StoredTriggerState.Blocked;
            }
            else
            {
                timeTriggers.Add(tw);
            }
        }

        // Recorded only once the bundle is guaranteed, so nothing above can leave an execution
        // behind that no completion will ever clear. Released in TriggeredJobComplete.
        if (!executingFireInstances.TryGetValue(tw.TriggerKey, out var fireInstances))
        {
            fireInstances = spareFireInstanceMaps.TryPop(out var spare) ? spare : [];
            executingFireInstances[tw.TriggerKey] = fireInstances;
        }

        // The scheduled time recorded here is the fire time the schedule called for, read before
        // Triggered() advanced the trigger — which is what the ADO store writes into SCHED_TIME
        // at the same point, misfires included, and so is deliberately not the misfire's original
        // fire time that the bundle carries.
        fireInstances[trigger.FireInstanceId!] = new FireInstanceEntry(
            job.Key,
            bndle.FireTimeUtc,
            firingScheduledTime,
            trigger.ExecutionGroup);

        // A fire ends the trigger's run of failures. One volatile read while nothing has failed.
        fireFailures.Clear(tw.TriggerKey);
        return TriggerFiredResult.Fired(bndle);
    }

    /// <summary>
    /// Answers a fire that application code threw out of as <see cref="TriggerFiredResult.Failed" />,
    /// with the stored trigger as it was acquired (#3974).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trigger stays reserved and out of <see cref="timeTriggers" />: the scheduler releases a failed
    /// result, and the release puts it back to fire in the next round. Its fire time has not moved, so a
    /// trigger whose every fire fails would lead every round — and keep a
    /// <see cref="DisallowConcurrentExecutionAttribute" /> job's other triggers out of every batch — for
    /// good. After <see cref="MaxConsecutiveFireFailures" /> failures in a row it is set to ERROR
    /// instead, which the release leaves alone, as the persistent store does since #3963.
    /// </para>
    /// <para>
    /// Without a copy to put back — a trigger type of Quartz's own with no calendar, which does not
    /// throw — whatever the trigger had advanced stays advanced; the fire still fails alone.
    /// </para>
    /// </remarks>
    private TriggerFiredResult FailFireNoLock(TriggerWrapper tw, IOperableTrigger? unfired, Exception exception, ref PendingSignals pending)
    {
        if (unfired is not null)
        {
            tw.Trigger = unfired;
        }

        logger.TriggerFireFailed(tw.TriggerKey, exception);
        CountFailureNoLock(tw, ref pending, misfire: false);

        return TriggerFiredResult.Failed(exception);
    }

    /// <summary>
    /// Counts one more failure in a row of application code to move the trigger on — as it fires, or as
    /// its misfire is handled — and sets the trigger ERROR on the one that reaches
    /// <see cref="MaxConsecutiveFireFailures" /> (#3974, #3985).
    /// </summary>
    /// <param name="tw">The trigger whose fire or misfire failed.</param>
    /// <param name="pending">What the caller raises once the store's lock is released.</param>
    /// <param name="misfire">
    /// Whether the misfire policy failed rather than the fire. Such a failure counts at most once per
    /// <see cref="MisfireThreshold" />: the trigger is first in every acquisition pass, and a busy scheduler
    /// passes every few milliseconds, so a calendar that is briefly unreachable would otherwise park its
    /// trigger before it could recover.
    /// </param>
    private void CountFailureNoLock(TriggerWrapper tw, ref PendingSignals pending, bool misfire)
    {
        if (MaxConsecutiveFireFailures <= 0)
        {
            return;
        }

        // Counted with the trigger's previous fire time as it was before the failure, which only a fire moves.
        DateTimeOffset? previousFireTimeUtc = tw.Trigger.PreviousFireTimeUtc;
        int failures;
        if (misfire)
        {
            DateTimeOffset nowUtc = timeProvider.GetUtcNow();
            if (fireFailures.MisfireFailuresWithOneMore(tw.TriggerKey, previousFireTimeUtc, nowUtc, MisfireThreshold) is null)
            {
                return;
            }

            failures = fireFailures.RecordMisfireFailure(tw.TriggerKey, previousFireTimeUtc, nowUtc);
        }
        else
        {
            failures = fireFailures.RecordFailure(tw.TriggerKey, previousFireTimeUtc);
        }

        if (failures >= MaxConsecutiveFireFailures)
        {
            fireFailures.Clear(tw.TriggerKey);
            tw.state = StoredTriggerState.Error;
            logger.FailingTriggerSetToError(tw.TriggerKey, failures);
            pending.RecordTriggerInError(tw.TriggerKey);
        }
    }

    /// <summary>
    /// Whether the trigger is exactly one of the types Quartz ships, whose firing runs nothing but
    /// Quartz's own code when it has no calendar. A derived type may override <c>Triggered</c> and do
    /// anything in it, as <see cref="TriggerCopyFiring" /> says.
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

    /// <inheritdoc />
    /// <remarks>
    /// Written onto the execution's own entry, which is what <see cref="QueryFireInstances" /> projects
    /// and what the completion takes away. The entries are keyed by trigger, so the one this names is
    /// found by walking what is executing — at most as many as the thread pool runs at once.
    /// </remarks>
    public ValueTask UpdateFireInstanceProgress(string fireInstanceId, FireInstanceProgress progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fireInstanceId);
        ArgumentNullException.ThrowIfNull(progress);

        lock (lockObject)
        {
            foreach (Dictionary<string, FireInstanceEntry> executions in executingFireInstances.Values)
            {
                if (executions.TryGetValue(fireInstanceId, out FireInstanceEntry entry))
                {
                    executions[fireInstanceId] = entry with
                    {
                        Progress = progress.Percent,
                        ProgressMessage = FireInstanceProgress.Truncate(progress.Message)
                    };
                    break;
                }
            }
        }

        return default;
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler has completed the
    /// firing of the given <see cref="ITrigger" /> (and the execution its
    /// associated <see cref="IJob" />), and that the <see cref="JobDataMap" />
    /// in the given <see cref="IJobDetail" /> should be updated if the <see cref="IJob" />
    /// is stateful.
    /// </summary>
    public ValueTask TriggeredJobComplete(IOperableTrigger trigger, IJobDetail jobDetail, SchedulerInstruction triggerInstructionCode, CancellationToken cancellationToken = default)
    {
        // The whole of the completion is below, on the context form. This one settles no continuation,
        // which is right for every caller it has left: the scheduler thread's "could not dispatch"
        // paths, and anything outside Quartz that completes a firing it has no outcome for.
        return FiringComplete(
            new TriggeredJobCompleteContext
            {
                Trigger = trigger,
                JobDetail = jobDetail,
                Instruction = triggerInstructionCode
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask FiringComplete(TriggeredJobCompleteContext context, CancellationToken cancellationToken = default)
    {
        IOperableTrigger trigger = context.Trigger;
        IJobDetail jobDetail = context.JobDetail;
        SchedulerInstruction triggerInstructionCode = context.Instruction;

        PendingSignals pending = default;

        lock (lockObject)
        {
            // A trigger that measures from completion (#4140) takes its next fire time from this moment,
            // before a serial job's other triggers are let go below: that applies the misfire policy to
            // whatever is waiting, and the fire time this firing left on its trigger is only provisional.
            // Only for a firing whose ending leaves the schedule to the store; every other instruction
            // settles the trigger itself.
            bool fixedDelaySettled = triggerInstructionCode == SchedulerInstruction.NoInstruction
                                     && FixedDelaySchedule.Applies(trigger)
                                     && CompleteFixedDelayFiringNoLock(trigger.Key, ref pending);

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
                    newData = newData.Clone();
                    newData.ClearDirtyFlag();

                    // Asking the detail for a copy of itself, rather than rebuilding one through the
                    // builder, is what lets an implementation of the interface other than our own
                    // survive its first completion of a job that persists its data.
                    jd = jd.WithJobData(newData);
                    jw.JobDetail = jd;
                }

                if (jd.ConcurrentExecutionDisallowed)
                {
                    blockedJobs.Remove(jd.Key);

                    var triggerWrappersForJob = GetTriggerWrappersForJobNoLock(jd.Key);

                    // Triggers this completion unblocked that have nothing left to fire. Removing one
                    // mutates the very list being walked, so they are collected and removed afterwards.
                    List<TriggerKey>? finalized = null;

                    foreach (TriggerWrapper ttw in triggerWrappersForJob.Values)
                    {
                        if (ttw.state == StoredTriggerState.Blocked)
                        {
                            ttw.state = StoredTriggerState.Waiting;

                            // A trigger that sat blocked while the job ran may well have passed a fire
                            // time meanwhile, and nothing else would notice it: acquisition is the only
                            // other place the policy runs, so the trigger would be handed to a caller
                            // with a past-due fire time still on it until then. The ADO store applies
                            // the policy as it unblocks (RecoverUnblockedMisfires, in the same
                            // transaction), and this is the same moment. One whose policy throws is left
                            // as it was: waiting, for acquisition to handle again, or ERROR if that
                            // failure reached the limit. The job's other triggers are let go all the
                            // same, and the instruction below still runs (#3985).
                            bool handled = TryApplyMisfireNoLock(ttw, ref pending, out _);

                            if (ttw.state == StoredTriggerState.Waiting)
                            {
                                timeTriggers.Add(ttw);
                            }
                            else if (handled)
                            {
                                // Nothing left to fire. The ADO store deletes such a trigger rather than
                                // leaving a COMPLETE row that GetTrigger would keep handing back, so a
                                // one-shot trigger that missed its firing while blocked goes away here too.
                                (finalized ??= []).Add(ttw.TriggerKey);
                            }
                        }
                        else if (ttw.state == StoredTriggerState.PausedBlocked)
                        {
                            // A paused trigger accrues no misfire — pausing is a decision not to fire, and
                            // resuming is what settles the debt — so this one is a state change and nothing more.
                            ttw.state = StoredTriggerState.Paused;
                        }
                    }

                    if (finalized is not null)
                    {
                        foreach (TriggerKey finalizedKey in finalized)
                        {
                            RemoveTriggerNoLock(finalizedKey, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending);
                        }
                    }

                    pending.RecordSchedulingChange();
                }
            }
            else
            {
                // even if it was deleted, there may be cleanup to do
                blockedJobs.Remove(jobDetail.Key);
            }

            // BufferOne: this firing held its own trigger back while it ran, and lets go of it now. The
            // firing's policy decides rather than the stored one, which may have changed since: it is
            // this firing that did the holding. So did a fixed-delay firing whose trigger the step above
            // did not settle — replaced, or no longer measuring from completion.
            if ((trigger.OverlapPolicy == OverlapPolicy.BufferOne || (FixedDelaySchedule.Applies(trigger) && !fixedDelaySettled))
                && !jobDetail.ConcurrentExecutionDisallowed)
            {
                ReleaseOverlapBlockNoLock(trigger.Key, ref pending);
            }

            // The continuations waiting on this trigger, settled under the same lock as the rest of
            // the completion so that no reader ever sees the completion without its settlement — the
            // ADO store does this inside the completion's transaction. A released continuation joins
            // the schedule as any trigger stored now would, blocked behind a job that disallows
            // concurrent execution and is running; this comes after the unblock above, so one whose
            // job is the job that has just finished finds it free again and waits, while one whose job
            // is still running under another trigger is blocked until that execution completes. And
            // before the instruction is applied below, so a completion that deletes the trigger
            // settles by outcome first and then finds nothing left awaiting.
            //
            // A retry settles nothing: the occurrence has attempts left, so how it ends is not known
            // yet. That is the instruction's claim, not the outcome's — a job that ran and threw
            // Failed whether or not the trigger asked for another attempt, and a store reading the
            // outcome alone would discard a continuation waiting on success at the first hiccup. So
            // the gate names the instruction, exactly as the ADO store's does.
            if (context.Instruction != SchedulerInstruction.RetryTrigger)
            {
                SettleContinuationsNoLock(trigger.Key, context.Outcome, ref pending);
            }

            // Releases what TriggersFired recorded. Done before the trigger-deleted check below, and
            // unconditionally, so that an execution outliving its trigger still clears its entry.
            ReleaseExecutionNoLock(trigger.Key, trigger.FireInstanceId!);

            // check for trigger deleted during execution...
            if (triggersByKey.TryGetValue(trigger.Key, out var tw))
            {
                // The occurrence is done with its retries — it succeeded, spent them, or was never
                // going to get one — so the stored trigger stops counting. Only when the count was
                // actually non-zero, which is what RetryAttemptCleared says.
                if (trigger is TriggerBase completed && completed.RetryAttemptCleared)
                {
                    tw.Trigger.RetryAttempt = 0;
                }

                if (triggerInstructionCode == SchedulerInstruction.DeleteTrigger)
                {
                    logger.TriggerDeleting();
                    DateTimeOffset? d = trigger.NextFireTimeUtc;
                    if (!d.HasValue)
                    {
                        // double check for possible reschedule within job
                        // execution, which would cancel the need to delete...
                        d = tw.Trigger.NextFireTimeUtc;
                        if (!d.HasValue)
                        {
                            RemoveTriggerNoLock(trigger.Key, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending);
                        }
                        else
                        {
                            logger.TriggerDeletionCancelled();
                        }
                    }
                    else
                    {
                        RemoveTriggerNoLock(trigger.Key, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending);
                        pending.RecordSchedulingChange();
                    }
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetTriggerComplete)
                {
                    tw.state = StoredTriggerState.Complete;
                    timeTriggers.Remove(tw);
                    pending.RecordSchedulingChange();
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetTriggerError)
                {
                    logger.TriggerSetToError(trigger.Key);
                    tw.state = StoredTriggerState.Error;
                    pending.RecordSchedulingChange();
                    pending.RecordTriggerInError(trigger.Key);
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetAllJobTriggersError)
                {
                    logger.JobTriggersSetToError(trigger.JobKey);
                    SetAllTriggersOfJobToState(trigger.JobKey, StoredTriggerState.Error);
                    pending.RecordSchedulingChange();
                    pending.RecordTriggersInError(trigger.JobKey);
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetAllJobTriggersComplete)
                {
                    SetAllTriggersOfJobToState(trigger.JobKey, StoredTriggerState.Complete);
                    pending.RecordSchedulingChange();
                }
                else if (triggerInstructionCode == SchedulerInstruction.RetryTrigger)
                {
                    // The stored trigger is written, not the clone the scheduler was handed: reads
                    // hand out clones of this instance, and the retry has to be what every later
                    // reader — and the next acquisition — sees.
                    //
                    // Removed from the sorted set before its fire time moves and re-added after,
                    // because the set is ordered by that time and mutating a member in place would
                    // leave it in the wrong place. It may already be in there: the unblock loop above
                    // puts a DisallowConcurrentExecution trigger back when its job finishes.
                    timeTriggers.Remove(tw);

                    tw.Trigger.NextFireTimeUtc = trigger.NextFireTimeUtc;
                    tw.Trigger.RetryAttempt = trigger.RetryAttempt;

                    // Whatever the trigger was, it is waiting for the retry now — unless its group is
                    // paused, in which case a retry waits with everything else in the group.
                    tw.state = IsTriggerGroupPausedNoLock(tw) ? StoredTriggerState.Paused : StoredTriggerState.Waiting;

                    if (tw.state == StoredTriggerState.Waiting)
                    {
                        timeTriggers.Add(tw);
                    }

                    pending.RecordSchedulingChange();
                }
                else if (tw.Trigger.NextFireTimeUtc is null)
                {
                    // Every instruction that settles the trigger is above, so what reaches here is a
                    // firing that never happened - one a job listener abandoned, or one the scheduler
                    // could not dispatch - completed with no instruction. That settles nothing about the
                    // schedule of a trigger that can fire again, and for those this branch is not taken.
                    // This one cannot fire again: TriggersFired advanced it and left it with no fire
                    // time, so left here it waits forever, never fired and never removed, and is listed
                    // to an operator as a trigger that will fire (#3507). Nothing left to fire is
                    // finished however the last firing ended, so it goes the way DeleteTrigger sends it.
                    // The scheduler listeners have already been told the trigger is finalized, by the run
                    // shell (#3506), which is why the store says nothing here beyond removing it.
                    RemoveTriggerNoLock(trigger.Key, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending);
                }
            }
        }

        await pending.Raise(signaler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops the firing a <see cref="OverlapPolicy.Skip" /> trigger was acquired for, because an earlier
    /// firing of it is still running, and moves the trigger on to the occurrence after it.
    /// </summary>
    /// <remarks>
    /// The occurrence is advanced past as a firing would advance past it, so it is not a misfire and
    /// nothing will ever treat it as one. A trigger left with nothing to fire is stored complete; the
    /// running firing's completion removes it, as it removes any trigger it finds with no fire time.
    /// Nothing is logged or recorded until the trigger has moved on, because advancing it consults its
    /// calendar, and a calendar that throws fails the fire rather than skipping it.
    /// </remarks>
    private void SkipOverlappingFiringNoLock(TriggerWrapper tw, ICalendar? calendar, ref PendingSignals pending)
    {
        // As it is now, with the firing that will not happen still its next one.
        ITrigger skippedAsItWas = tw.Trigger.Clone();
        DateTimeOffset? skippedFireTime = tw.Trigger.NextFireTimeUtc;

        timeTriggers.Remove(tw);
        if (tw.Trigger is TriggerBase skipped)
        {
            skipped.MisfiredFromFireTimeUtc = null;
        }

        tw.Trigger.Triggered(calendar);

        logger.OverlappingFiringSkipped(tw.TriggerKey, skippedFireTime);
        pending.RecordSkipped(skippedAsItWas);

        if (tw.Trigger.NextFireTimeUtc is null)
        {
            tw.state = StoredTriggerState.Complete;
            pending.RecordFinalized(tw.Trigger.Clone());
        }
        else
        {
            tw.state = StoredTriggerState.Waiting;
            timeTriggers.Add(tw);
        }

        pending.RecordSchedulingChange();
    }

    /// <summary>
    /// Lets go of a trigger its own <see cref="OverlapPolicy.BufferOne" /> firing held back while it ran.
    /// </summary>
    /// <remarks>
    /// What came due meanwhile is settled as it is for a trigger a job's completion unblocks: within the
    /// misfire threshold it fires, past it the misfire instruction decides. A paused trigger accrues no
    /// misfire, so it only goes back to paused.
    /// </remarks>
    private void ReleaseOverlapBlockNoLock(TriggerKey triggerKey, ref PendingSignals pending)
    {
        if (!triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? tw))
        {
            return;
        }

        if (tw.state == StoredTriggerState.Blocked)
        {
            tw.state = StoredTriggerState.Waiting;

            // A policy that throws leaves the trigger waiting as it was, or ERROR at the limit, which is
            // kept rather than removed as a trigger with nothing left to fire (#3985).
            bool handled = TryApplyMisfireNoLock(tw, ref pending, out _);

            if (tw.state == StoredTriggerState.Waiting)
            {
                timeTriggers.Add(tw);
            }
            else if (handled)
            {
                RemoveTriggerNoLock(triggerKey, removeOrphanedJob: true, keepExecutions: false, keepDependants: false, ref pending);
            }

            pending.RecordSchedulingChange();
        }
        else if (tw.state == StoredTriggerState.PausedBlocked)
        {
            tw.state = StoredTriggerState.Paused;
        }
    }

    /// <summary>
    /// Settles a trigger that measures from completion as its firing completes: one interval from now, and
    /// let go of (#4140).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a trigger still held — <see cref="StoredTriggerState.Blocked" /> or
    /// <see cref="StoredTriggerState.PausedBlocked" /> — and still measuring from completion, which is what
    /// the stored definition says rather than the firing: a trigger replaced while the firing ran is stored
    /// as the new one it is, and is nobody's to move. The stored trigger's repeat count, end time and
    /// calendar bound the fire time.
    /// </para>
    /// <para>
    /// One with no firing left is stored complete and announced as finalized: the run shell announced
    /// nothing, because the provisional fire time said there was one. The completion removes it with the
    /// rest of what it settles, after the continuations awaiting it. A calendar that throws leaves the
    /// trigger to the ordinary release, with its provisional fire time.
    /// </para>
    /// </remarks>
    /// <returns>Whether the trigger was settled here.</returns>
    private bool CompleteFixedDelayFiringNoLock(TriggerKey triggerKey, ref PendingSignals pending)
    {
        if (!triggersByKey.TryGetValue(triggerKey, out TriggerWrapper? tw)
            || tw.state is not (StoredTriggerState.Blocked or StoredTriggerState.PausedBlocked)
            || tw.Trigger is not ISimpleTrigger { MeasureIntervalFromCompletion: true } simple)
        {
            return false;
        }

        ICalendar? calendar = null;
        if (tw.Trigger.CalendarName is { } calendarName)
        {
            calendarsByName.TryGetValue(calendarName, out calendar);
        }

        DateTimeOffset? next;
        try
        {
            next = FixedDelaySchedule.FireTimeAfter(simple, timeProvider.GetUtcNow(), calendar);
        }
        catch (Exception e)
        {
            logger.FixedDelayFireTimeFailed(triggerKey, e);
            return false;
        }

        timeTriggers.Remove(tw);
        tw.Trigger.NextFireTimeUtc = next;

        if (next is null)
        {
            tw.state = StoredTriggerState.Complete;
            pending.RecordFinalized(tw.Trigger.Clone());
        }
        else if (tw.state == StoredTriggerState.Blocked)
        {
            tw.state = StoredTriggerState.Waiting;
            timeTriggers.Add(tw);
        }
        else
        {
            tw.state = StoredTriggerState.Paused;
        }

        pending.RecordSchedulingChange();
        return true;
    }

    /// <inheritdoc />
    public TimeSpan EstimatedTimeToReleaseAndAcquireTrigger => TimeSpan.FromMilliseconds(5);

    /// <inheritdoc />
    public bool Clustered => false;

    /// <inheritdoc />
    public TimeSpan GetAcquireRetryDelay(int failureCount) => TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// Sets the state of all triggers of job to specified state — except the ones awaiting a parent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An awaiting trigger belongs to its parent's settlement. A sibling's firing that errors or
    /// completes the job's triggers did not happen to it, and moving it off
    /// <see cref="StoredTriggerState.Awaiting" /> would leave it waiting for the parent in no state the
    /// parent's completion can release it from. The ADO store's statement excludes the same state.
    /// </para>
    /// <para>
    /// This method should only be executed while holding the instance level lock.
    /// </para>
    /// </remarks>
    internal void SetAllTriggersOfJobToState(JobKey jobKey, StoredTriggerState state)
    {
        var triggerWrappersForJob = GetTriggerWrappersForJobNoLock(jobKey);

        foreach (TriggerWrapper tw in triggerWrappersForJob.Values)
        {
            if (tw.state == StoredTriggerState.Awaiting)
            {
                continue;
            }

            tw.state = state;
            if (state != StoredTriggerState.Waiting)
            {
                timeTriggers.Remove(tw);
            }
        }
    }

    /// <summary>
    /// Peeks the triggers.
    /// </summary>
    internal ValueTask<string> PeekTriggers()
    {
        StringBuilder str = new StringBuilder();

        lock (lockObject)
        {
            foreach (TriggerWrapper tw in triggersByKey.Values)
            {
                str.Append(tw.Trigger.Key.Name);
                str.Append('/');
            }

            str.Append(" | ");

            foreach (TriggerWrapper tw in timeTriggers)
            {
                str.Append(tw.Trigger.Key.Name);
                str.Append("->");
            }
        }

        return new ValueTask<string>(str.ToString());
    }

    /// <summary>
    /// Whether the calling thread is currently inside the store's critical section. For tests that
    /// assert where a notification is raised from; nothing in the store's own logic asks.
    /// </summary>
    /// <remarks>
    /// A notification is raised on the thread that ran the section it belongs to, so what those tests
    /// want to know is whether <em>this</em> thread still holds the lock — which is also the only
    /// question a monitor can answer without racing.
    /// </remarks>
    internal bool LockHeld => lockObject.IsHeldByCurrentThread;

    /// <summary>
    /// The notifications a locked section owes the signaler, raised once the lock is released.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every notification this store raises runs listener code on the calling thread, and a listener is
    /// entitled to call back into the scheduler, which calls straight back into this store. It is also
    /// entitled to take as long as it likes, and to <see langword="await" /> — which C# will not let it
    /// do under <see cref="lockObject" /> at all (CS1996). Raising a notification inside the lock would
    /// therefore mean running arbitrary listener code with the whole store held, and, because a monitor
    /// is re-entrant where the semaphore this used to be was not, letting that listener re-enter and
    /// mutate the store half-way through an operation instead of deadlocking against it. The sites that
    /// would notify record instead, and each public entry point raises what it collected after leaving
    /// the lock, in the order it was recorded. That is also what keeps every locked section here
    /// synchronous, which is the property the monitor depends on.
    /// </para>
    /// <para>
    /// A <see langword="default" /> value is an empty collector that has allocated nothing, which is
    /// what the operations that dominate a running scheduler leave behind; it is passed by reference so
    /// that the first recorded signal reaches the entry point that will raise it.
    /// </para>
    /// </remarks>
    private struct PendingSignals
    {
        private List<PendingSignal>? signals;

        /// <summary>Records the misfire of <paramref name="trigger" />, as it was when it misfired.</summary>
        public void RecordMisfire(ITrigger trigger) => Record(PendingSignalKind.Misfired, trigger);

        /// <summary>Records that <paramref name="trigger" /> has no fire time left.</summary>
        public void RecordFinalized(ITrigger trigger) => Record(PendingSignalKind.Finalized, trigger);

        /// <summary>Records that a firing of <paramref name="trigger" /> was skipped, as it was when it was.</summary>
        public void RecordSkipped(ITrigger trigger) => Record(PendingSignalKind.Skipped, trigger);

        /// <summary>Records that the job <paramref name="jobKey" /> named was deleted.</summary>
        public void RecordJobDeleted(JobKey jobKey) => Record(PendingSignalKind.JobDeleted, jobKey);

        /// <summary>Records that the trigger <paramref name="triggerKey" /> named is now in error.</summary>
        public void RecordTriggerInError(TriggerKey triggerKey) => Record(PendingSignalKind.TriggerInError, triggerKey);

        /// <summary>Records that every trigger of the job <paramref name="jobKey" /> named is now in error.</summary>
        public void RecordTriggersInError(JobKey jobKey) => Record(PendingSignalKind.TriggersInError, jobKey);

        /// <summary>Records that there is something new for the scheduler thread to look at.</summary>
        public void RecordSchedulingChange() => Record(PendingSignalKind.SchedulingChange, payload: null);

        private void Record(PendingSignalKind kind, object? payload) => (signals ??= []).Add(new PendingSignal(kind, payload));

        /// <summary>
        /// Raises what was collected, in the order it was collected. Call only once the store's lock
        /// has been released.
        /// </summary>
        public readonly ValueTask Raise(ISchedulerSignaler signaler, CancellationToken cancellationToken)
        {
            return signals is null ? default : RaiseAll(signaler, signals, cancellationToken);
        }

        private static async ValueTask RaiseAll(
            ISchedulerSignaler signaler,
            List<PendingSignal> signals,
            CancellationToken cancellationToken)
        {
            foreach (PendingSignal signal in signals)
            {
                switch (signal.Kind)
                {
                    case PendingSignalKind.Misfired:
                        await signaler.NotifyTriggerListenersMisfired((ITrigger) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.Finalized:
                        await signaler.NotifySchedulerListenersFinalized((ITrigger) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.Skipped:
                        await signaler.NotifyTriggerListenersSkipped((ITrigger) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.JobDeleted:
                        await signaler.NotifySchedulerListenersJobDeleted((JobKey) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.TriggerInError:
                        await signaler.NotifySchedulerListenersTriggerInError((TriggerKey) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.TriggersInError:
                        await signaler.NotifySchedulerListenersTriggersInError((JobKey) signal.Payload!, cancellationToken).ConfigureAwait(false);
                        break;
                    case PendingSignalKind.SchedulingChange:
                        await signaler.SignalSchedulingChange(candidateNewNextFireTimeUtc: null, cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
        }

        private readonly record struct PendingSignal(PendingSignalKind Kind, object? Payload);

        private enum PendingSignalKind
        {
            Misfired,
            Finalized,
            Skipped,
            JobDeleted,
            TriggerInError,
            TriggersInError,
            SchedulingChange
        }
    }
}