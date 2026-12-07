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
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.AdoJobStore;
using Quartz.Logging;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Core;

/// <summary>
/// The thread responsible for performing the work of firing <see cref="ITrigger" />
/// s that are registered with the <see cref="QuartzScheduler" />.
/// </summary>
/// <seealso cref="QuartzScheduler" />
/// <seealso cref="IJob" />
/// <seealso cref="ITrigger" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
public class QuartzSchedulerThread
{
    private readonly QuartzScheduler qs;
    private readonly QuartzSchedulerResources qsRsrcs;
    private readonly object sigLock = new();
    private readonly SemaphoreSlim schedulingChangeSignal = new SemaphoreSlim(0);
    private readonly SemaphoreSlim pauseSignal = new SemaphoreSlim(0);

    private bool signaled;
    private DateTimeOffset? signaledNextFireTimeUtc;
    private volatile bool paused;
    private volatile bool halted;

    private readonly QuartzRandom random = new QuartzRandom();
    private readonly ConcurrentDictionary<string, int> runningExecutionGroupCounts = new(StringComparer.Ordinal);

    private const int PausedWaitCheckIntervalMs = 1000;

    // When the scheduler finds there is no current trigger to fire, how long
    // it should wait until checking again...
    private static readonly TimeSpan DefaultIdleWaitTime = TimeSpan.FromSeconds(30);

    private TimeSpan idleWaitTime = DefaultIdleWaitTime;
    private int idleWaitVariableness = 7 * 1000;
    private CancellationTokenSource cancellationTokenSource = null!;
    private Task task = null!;

    /// <summary>
    /// Gets the log.
    /// </summary>
    /// <value>The log.</value>
    internal ILog Log { get; }

    /// <summary>
    /// Sets the idle wait time.
    /// </summary>
    /// <value>The idle wait time.</value>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    internal TimeSpan IdleWaitTime
    {
        set
        {
            idleWaitTime = value;
            idleWaitVariableness = (int) (value.TotalMilliseconds * 0.2);
        }
    }

    /// <summary>
    /// Gets the randomized idle wait time.
    /// </summary>
    /// <value>The randomized idle wait time.</value>
    private TimeSpan GetRandomizedIdleWaitTime()
    {
        return idleWaitTime - TimeSpan.FromMilliseconds(random.Next(idleWaitVariableness));
    }

    /// <summary>
    /// Gets a value indicating whether this <see cref="QuartzSchedulerThread"/> is paused.
    /// </summary>
    /// <value><c>true</c> if paused; otherwise, <c>false</c>.</value>
    internal bool Paused => paused;

    /// <summary>
    /// Construct a new <see cref="QuartzSchedulerThread" /> for the given
    /// <see cref="QuartzScheduler" /> as a non-daemon <see cref="Thread" />
    /// with normal priority.
    /// </summary>
    internal QuartzSchedulerThread(QuartzScheduler qs, QuartzSchedulerResources qsRsrcs)
    {
        Log = LogProvider.GetLogger(GetType());
        //ThreadGroup generatedAux = qs.SchedulerThreadGroup;
        this.qs = qs;
        this.qsRsrcs = qsRsrcs;

        // start the underlying thread, but put this object into the 'paused'
        // state
        // so processing doesn't start yet...
        paused = true;
        halted = false;
    }

    /// <summary>
    /// Signals the main processing loop to pause at the next possible point.
    /// </summary>
    internal void TogglePause(bool pause)
    {
        lock (sigLock)
        {
            paused = pause;
        }

        if (pause)
        {
            // Drain stale resume permits so the paused wait loop blocks properly
            while (pauseSignal.Wait(0)) { }
            SignalSchedulingChange(SchedulerConstants.SchedulingSignalDateTime);
        }
        else
        {
            pauseSignal.Release();
        }
    }

    /// <summary>
    /// Signals the main processing loop to pause at the next possible point.
    /// </summary>
    internal async Task Halt(bool wait)
    {
        bool wasPaused;
        lock (sigLock)
        {
            wasPaused = paused;
            halted = true;
        }

        // Release the pause signal only if the loop is actually paused,
        // otherwise we'd accumulate a stale permit on repeated Halt() calls.
        if (wasPaused)
        {
            pauseSignal.Release();
        }

        cancellationTokenSource.Cancel();

        if (wait)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// Signals the main processing loop that a change in scheduling has been
    /// made - in order to interrupt any sleeping that may be occurring while
    /// waiting for the fire time to arrive.
    /// </summary>
    /// <param name="candidateNewNextFireTimeUtc">
    /// the time when the newly scheduled trigger
    /// will fire.  If this method is being called do to some other even (rather
    /// than scheduling a trigger), the caller should pass null.
    /// </param>
    public void SignalSchedulingChange(DateTimeOffset? candidateNewNextFireTimeUtc)
    {
        lock (sigLock)
        {
            // The earlier of this candidate and one already waiting, with no time counting as earliest.
            // A later schedule used to replace an earlier one the loop had not read yet - the sentinel a
            // pause sends included, so a schedule made just after a pause could keep the loop holding,
            // and firing, a trigger it acquired as the pause landed.
            signaledNextFireTimeUtc = !signaled
                ? candidateNewNextFireTimeUtc
                : signaledNextFireTimeUtc is { } waiting && candidateNewNextFireTimeUtc is { } incoming
                    ? incoming < waiting ? incoming : waiting
                    : null;
            signaled = true;
        }

        schedulingChangeSignal.Release();
    }

    public void ClearSignaledSchedulingChange()
    {
        lock (sigLock)
        {
            signaled = false;
            signaledNextFireTimeUtc = SchedulerConstants.SchedulingSignalDateTime;
        }

        // Drain any buffered permits so WaitAsync blocks cleanly on next call.
        // Prevents stale permits from causing unbounded spurious wakeups.
        while (schedulingChangeSignal.Wait(0)) { }
    }

    public bool IsScheduleChanged()
    {
        lock (sigLock)
        {
            return signaled;
        }
    }

    public DateTimeOffset? GetSignaledNextFireTimeUtc()
    {
        lock (sigLock)
        {
            return signaledNextFireTimeUtc;
        }
    }

    /// <summary>
    /// The main processing loop of the <see cref="QuartzSchedulerThread" />.
    /// </summary>
    public async Task Run()
    {
        int acquiresFailed = 0;
        Context.CallerId.Value = Guid.NewGuid();

        while (!halted)
        {
            cancellationTokenSource.Token.ThrowIfCancellationRequested();

            // What this round acquired and has not yet had fired. Released by the catch at the bottom if
            // something unexpected ends the round first, or the store keeps it reserved for a firing that
            // never comes (#3974). Once the store has answered, its results say what is left to release.
            List<IOperableTrigger>? unfired = null;
            try
            {
                // check if we're supposed to pause...
                while (paused && !halted)
                {
                    try
                    {
                        // wait until togglePause(false) is called...
                        await pauseSignal.WaitAsync(PausedWaitCheckIntervalMs, cancellationTokenSource.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    // reset failure counter when paused, so that we don't
                    // wait again after unpausing
                    acquiresFailed = 0;
                }

                if (halted)
                {
                    break;
                }
                    
                // wait a bit, if reading from job store is consistently
                // failing (e.g. DB is down or restarting)..
                if (acquiresFailed > 1) 
                {
                    try 
                    {
                        var delay = ComputeDelayForRepeatedErrors(qsRsrcs.JobStore, acquiresFailed);
                        await Task.Delay(delay).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                cancellationTokenSource.Token.ThrowIfCancellationRequested();

                // On this thread's own token where the pool takes one, so that a shutdown which stops this
                // loop before it closes the pool does not wait here for a job to end (#3746).
                int availThreadCount = qsRsrcs.ThreadPool is INextVersionThreadPool wakeablePool
                    ? wakeablePool.BlockForAvailableThreads(cancellationTokenSource.Token)
                    : qsRsrcs.ThreadPool.BlockForAvailableThreads();
                if (halted)
                {
                    break;
                }
                if (availThreadCount > 0)
                {
                    List<IOperableTrigger> triggers;

                    DateTimeOffset now = SystemTime.UtcNow();

                    ClearSignaledSchedulingChange();

                    // A pause that landed since the check at the top signalled a change, and the line
                    // above has just drained it. Without the signal nothing below would know, so the
                    // round would acquire, and fire, whatever came due within the idle wait while the
                    // scheduler was in standby - the window is widest while the loop blocks above for
                    // a free worker.
                    if (paused)
                    {
                        continue;
                    }

                    try
                    {
                        var noLaterThan = now + idleWaitTime;
                        var maxCount = Math.Min(availThreadCount, qsRsrcs.MaxBatchSize);
                        Dictionary<string, int?>? availableLimits = ComputeAvailableExecutionGroupLimits();
                        if (availableLimits != null && qsRsrcs.JobStore is INextVersionJobStore nvjs)
                        {
                            triggers = new List<IOperableTrigger>(await nvjs.AcquireNextTriggers(noLaterThan, maxCount, qsRsrcs.BatchTimeWindow, availableLimits, CancellationToken.None).ConfigureAwait(false));
                        }
                        else
                        {
                            triggers = new List<IOperableTrigger>(await qsRsrcs.JobStore.AcquireNextTriggers(noLaterThan, maxCount, qsRsrcs.BatchTimeWindow, CancellationToken.None).ConfigureAwait(false));
                        }
                        acquiresFailed = 0;
                        if (Log.IsDebugEnabled())
                        {
                            Log.DebugFormat("Batch acquisition of {0} triggers", triggers?.Count ?? 0);
                        }
                    }
                    catch (JobPersistenceException jpe)
                    {
                        if (acquiresFailed == 0)
                        {
                            var msg = "An error occurred while scanning for the next trigger to fire.";
                            await qs.NotifySchedulerListenersError(msg, jpe, CancellationToken.None).ConfigureAwait(false);
                        }

                        if (acquiresFailed < int.MaxValue)
                        {
                            acquiresFailed++;
                        }

                        continue;
                    }
                    catch (Exception e)
                    {
                        if (acquiresFailed == 0)
                        {
                            Log.ErrorException("quartzSchedulerThreadLoop: RuntimeException " + e.Message, e);
                        }
                        if (acquiresFailed < int.MaxValue)
                        {
                            acquiresFailed++;
                        }
                        continue;
                    }

                    if (triggers != null && triggers.Count > 0)
                    {
                        unfired = triggers;
                        now = SystemTime.UtcNow();
                        DateTimeOffset triggerTime = triggers[0].GetNextFireTimeUtc()!.Value;
                        TimeSpan timeUntilTrigger = triggerTime - now;

                        while (timeUntilTrigger > TimeSpan.Zero)
                        {
                            if (await ReleaseIfScheduleChangedSignificantly(triggers, triggerTime).ConfigureAwait(false))
                            {
                                break;
                            }
                            if (halted)
                            {
                                break;
                            }
                            if (!IsCandidateNewTimeEarlierWithinReason(triggerTime, false))
                            {
                                // we could have blocked a long while
                                // on 'synchronize', so we must recompute
                                now = SystemTime.UtcNow();
                                timeUntilTrigger = triggerTime - now;
                                if (timeUntilTrigger > TimeSpan.Zero)
                                {
                                    try
                                    {
                                        // Cap the wait time to recover from system clock backward jumps.
                                        // The outer while loop recomputes timeUntilTrigger from the current clock after each wait.
                                        var waitTime = timeUntilTrigger < idleWaitTime ? timeUntilTrigger : idleWaitTime;
                                        await schedulingChangeSignal.WaitAsync(waitTime, cancellationTokenSource.Token).ConfigureAwait(false);
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        break;
                                    }
                                }
                            }
                            if (halted)
                            {
                                break;
                            }
                            if (await ReleaseIfScheduleChangedSignificantly(triggers, triggerTime).ConfigureAwait(false))
                            {
                                break;
                            }
                            now = SystemTime.UtcNow();
                            timeUntilTrigger = triggerTime - now;
                        }

                        // this happens if releaseIfScheduleChangedSignificantly decided to release triggers
                        if (triggers.Count == 0)
                        {
                            continue;
                        }

                        // set triggers to 'executing'
                        List<TriggerFiredResult> bndles = new List<TriggerFiredResult>();

                        bool goAhead = !halted;

                        if (goAhead)
                        {
                            try
                            {
                                var res = await qsRsrcs.JobStore.TriggersFired(triggers, CancellationToken.None).ConfigureAwait(false);
                                unfired = null;
                                if (res != null)
                                {
                                    bndles = res.ToList();
                                }
                            }
                            catch (SchedulerException se)
                            {
                                var msg = "An error occurred while firing triggers '" + triggers + "'";
                                await qs.NotifySchedulerListenersError(msg, se, CancellationToken.None).ConfigureAwait(false);
                                // QTZ-179 : a problem occurred interacting with the triggers from the db
                                // we release them and loop again
                                foreach (IOperableTrigger t in triggers)
                                {
                                    await SafeReleaseAcquiredTrigger(t, "after TriggersFired failure").ConfigureAwait(false);
                                }
                                continue;
                            }
                        }
                        else
                        {
                            // Scheduler is shutting down - release acquired triggers
                            // so they don't remain stuck in ACQUIRED state
                            foreach (IOperableTrigger t in triggers)
                            {
                                await SafeReleaseAcquiredTrigger(t, "during shutdown").ConfigureAwait(false);
                            }
                            continue;
                        }

                        for (int i = 0; i < bndles.Count; i++)
                        {
                            TriggerFiredResult result = bndles[i];
                            var bndle = result.TriggerFiredBundle;
                            var exception = result.Exception;

                            IOperableTrigger trigger = triggers[i];
                            // TODO SQL exception?
                            if (exception != null && (exception is DbException || exception.InnerException is DbException))
                            {
                                Log.ErrorException("DbException while firing trigger " + trigger, exception);
                                await SafeReleaseAcquiredTrigger(trigger, "after DbException").ConfigureAwait(false);
                                continue;
                            }

                            // it's possible to get 'null' if the triggers was paused,
                            // blocked, or other similar occurrences that prevent it being
                            // fired at this time...  or if the scheduler was shutdown (halted)
                            if (bndle == null)
                            {
                                await SafeReleaseAcquiredTrigger(trigger, "for null fired bundle").ConfigureAwait(false);
                                continue;
                            }

                            // TODO: improvements:
                            //
                            // 2- make sure we can get a job runshell before firing trigger, or
                            //   don't let that throw an exception (right now it never does,
                            //   but the signature says it can).
                            // 3- acquire more triggers at a time (based on num threads available?)

                            JobRunShell shell;
                            try
                            {
                                shell = qsRsrcs.JobRunShellFactory.CreateJobRunShell(bndle);
                                await shell.Initialize(qs, CancellationToken.None).ConfigureAwait(false);
                            }
                            catch (SchedulerException se)
                            {
                                if (se.InnerException is ObjectDisposedException or OperationCanceledException || cancellationTokenSource.Token.IsCancellationRequested)
                                {
                                    // the scheduler is being stopped, so we can't run the job
                                    // use TriggeredJobComplete to properly unblock other triggers
                                    // for DisallowConcurrentExecution jobs (TriggersFired already ran).
                                    // The bundle's trigger rather than the acquired one, here and in the
                                    // three completions below: it is the copy the firing advanced - which
                                    // the run shell also completes with - and its fire time is how the
                                    // store tells an abandoned firing of a spent trigger from one of a
                                    // trigger that will fire again (#3507). The in-memory store advances
                                    // the acquired instance itself, so only the ADO store can tell the
                                    // two copies apart, and only it was left with the leftover.
                                    await qsRsrcs.JobStore.TriggeredJobComplete(bndle.Trigger, bndle.JobDetail, SchedulerInstruction.NoInstruction, CancellationToken.None).ConfigureAwait(false);
                                }
                                else
                                {
                                    // we consider this a serious error and expect that job instantiation will never succeed in the future either
                                    await qsRsrcs.JobStore.TriggeredJobComplete(bndle.Trigger, bndle.JobDetail, SchedulerInstruction.SetAllJobTriggersError, CancellationToken.None).ConfigureAwait(false);
                                }

                                continue;
                            }

                            string? execGroup = (trigger as INextVersionTrigger)?.ExecutionGroup;
                            string normalizedGroup = ExecutionLimits.NormalizeGroupKey(execGroup);

                            // Always track counts so that limits enabled at runtime
                            // will see accurate in-flight counts immediately
                            runningExecutionGroupCounts.AddOrUpdate(normalizedGroup, 1, (_, c) => c + 1);

                            // Counted the same way, and for the shutdown's benefit: a firing is in flight
                            // from here until the run shell's last act, the job store update that
                            // completes it. A shutdown that is not waiting for its jobs still gives these
                            // a moment to land, because the store refuses a completion once it has closed.
                            qs.ExecutionDispatched();

                            Func<Task> jobRunner = async () =>
                            {
                                try
                                {
                                    await shell.Run(CancellationToken.None).ConfigureAwait(false);
                                }
                                finally
                                {
                                    DecrementExecutionGroupCount(normalizedGroup);
                                    qs.ExecutionSettled();
                                }
                            };

                            // Only the pool's own shutdown may refuse this dispatch: TriggersFired has
                            // already committed the firing and advanced the trigger, so a refusal loses the
                            // occurrence — and a shutdown stops this loop before it closes the pool, so that
                            // a firing this thread has already committed is never one nobody runs (#3746).
                            var threadPoolRunResult = qsRsrcs.ThreadPool.RunInThread(jobRunner);
                            if (threadPoolRunResult == false)
                            {
                                // The lambda never ran — decrement the counts we pre-incremented
                                DecrementExecutionGroupCount(normalizedGroup);
                                qs.ExecutionSettled();

                                // Check if the scheduler is being shutdown
                                if (halted || cancellationTokenSource.Token.IsCancellationRequested)
                                {
                                    // Scheduler is shutting down, complete the trigger gracefully
                                    // Use TriggeredJobComplete to properly unblock other triggers
                                    // for DisallowConcurrentExecution jobs (TriggersFired already ran)
                                    Log.Debug("ThreadPool.RunInThread() returned false due to scheduler shutdown, completing trigger");
                                    await qsRsrcs.JobStore.TriggeredJobComplete(bndle.Trigger, bndle.JobDetail, SchedulerInstruction.NoInstruction, CancellationToken.None).ConfigureAwait(false);
                                }
                                else
                                {
                                    // this case should never happen, as it is indicative of a bug in the thread pool or
                                    // a thread pool being used concurrently - which the docs say not to do...
                                    Log.Error("ThreadPool.RunInThread() returned false");
                                    await qsRsrcs.JobStore.TriggeredJobComplete(bndle.Trigger, bndle.JobDetail, SchedulerInstruction.SetAllJobTriggersError, CancellationToken.None).ConfigureAwait(false);
                                }
                            }
                        }

                        continue; // while (!halted)
                    }
                }
                else // if(availThreadCount > 0)
                {
                    continue;
                    // while (!halted)
                }

                TimeSpan timeUntilContinue = GetRandomizedIdleWaitTime();
                if (!halted && !IsScheduleChanged())
                {
                    try
                    {
                        // QTZ-336 A job might have been completed in the mean time and we might have
                        // missed the scheduled changed signal by not waiting for the notify() yet
                        // Check that before waiting for too long in case this very job needs to be
                        // scheduled very soon
                        await schedulingChangeSignal.WaitAsync(timeUntilContinue, cancellationTokenSource.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
            catch (Exception re)
            {
                Log.ErrorException("Runtime error occurred in main trigger firing loop.", re);

                // A store that fails the batch with something other than a SchedulerException lands
                // here, and so does anything else between acquiring and firing.
                if (unfired != null)
                {
                    foreach (IOperableTrigger t in unfired)
                    {
                        await SafeReleaseAcquiredTrigger(t, "after the firing loop failed").ConfigureAwait(false);
                    }
                }
            }
        } // while (!halted)
    }

    private static readonly TimeSpan minDelay = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan maxDelay = TimeSpan.FromMinutes(10);

    private static TimeSpan ComputeDelayForRepeatedErrors(IJobStore jobStore, int acquiresFailed) 
    {
        var delay = TimeSpan.FromMilliseconds(100);
        try
        {
            // TODO v4, use interface
            if (jobStore is JobStoreSupport jobStoreSupport)
            {
                delay = jobStoreSupport.GetAcquireRetryDelay(acquiresFailed);
            }
            else if (jobStore is RAMJobStore ramJobStore)
            {
                delay = ramJobStore.GetAcquireRetryDelay(acquiresFailed);
            }
        }
        catch
        {
            // we're trying to be useful in case of error states, not cause
            // additional errors..
        }

        // sanity check per getAcquireRetryDelay specification
        if (delay < minDelay)
        {
            delay = minDelay;
        }

        if (delay > maxDelay)
        {
            delay = maxDelay;
        }

        return delay;
    }

    private void DecrementExecutionGroupCount(string normalizedGroup)
    {
        int newCount = runningExecutionGroupCounts.AddOrUpdate(normalizedGroup, 0, (_, c) => Math.Max(c - 1, 0));
        // Remove zero entries to prevent unbounded growth with high-cardinality group names
        if (newCount <= 0)
        {
            ((ICollection<KeyValuePair<string, int>>) runningExecutionGroupCounts)
                .Remove(new KeyValuePair<string, int>(normalizedGroup, 0));
        }
    }

    /// <summary>
    /// Takes prescribed limits for execution groups (if any) and lowers them
    /// according to jobs currently executing on this node.
    /// </summary>
    private Dictionary<string, int?>? ComputeAvailableExecutionGroupLimits()
    {
        ExecutionLimits? limits = qs.GetExecutionLimits();
        if (limits == null || limits.Count == 0)
        {
            return null;
        }

        Dictionary<string, int?> available = limits.ToWorkingCopy();

        foreach (KeyValuePair<string, int> running in runningExecutionGroupCounts)
        {
            string runningGroup = running.Key;
            int runningCount = running.Value;
            if (runningCount <= 0)
            {
                continue;
            }

            if (available.TryGetValue(runningGroup, out int? limit))
            {
                if (limit is not null)
                {
                    available[runningGroup] = Math.Max(limit.Value - runningCount, 0);
                }
                // null means unlimited, nothing to update
            }
            else if (runningGroup != ExecutionLimits.DefaultGroupKey
                     && available.TryGetValue(ExecutionLimits.OtherGroups, out int? defaultLimit))
            {
                // OtherGroups ("*") applies to named groups only, not to the
                // default (ungrouped) key — consistent with CheckExecutionLimits
                if (defaultLimit is not null)
                {
                    available[runningGroup] = Math.Max(defaultLimit.Value - runningCount, 0);
                }
            }
        }

        return available;
    }

    private async Task SafeReleaseAcquiredTrigger(IOperableTrigger trigger, string context)
    {
        try
        {
            await qsRsrcs.JobStore.ReleaseAcquiredTrigger(trigger, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception releaseEx)
        {
            Log.ErrorException($"Error releasing acquired trigger '{trigger.Key}' {context}.", releaseEx);
        }
    }

    private async Task<bool> ReleaseIfScheduleChangedSignificantly(List<IOperableTrigger> triggers, DateTimeOffset triggerTime)
    {
        if (IsCandidateNewTimeEarlierWithinReason(triggerTime, true))
        {
            // above call does a clearSignaledSchedulingChange()
            foreach (IOperableTrigger trigger in triggers)
            {
                await SafeReleaseAcquiredTrigger(trigger, "after schedule change").ConfigureAwait(false);
            }
            triggers.Clear();
            return true;
        }

        return false;
    }

    private bool IsCandidateNewTimeEarlierWithinReason(DateTimeOffset oldTimeUtc, bool clearSignal)
    {
        // So here's the deal: We know due to being signaled that 'the schedule'
        // has changed.  We may know (if getSignaledNextFireTime() != DateTimeOffset.MinValue) the
        // new earliest fire time.  We may not (in which case we will assume
        // that the new time is earlier than the trigger we have acquired).
        // In either case, we only want to abandon our acquired trigger and
        // go looking for a new one if "it's worth it".  It's only worth it if
        // the time cost incurred to abandon the trigger and acquire a new one
        // is less than the time until the currently acquired trigger will fire,
        // otherwise we're just "thrashing" the job store (e.g. database).
        //
        // So the question becomes when is it "worth it"?  This will depend on
        // the job store implementation (and of course the particular database
        // or whatever behind it).  Ideally we would depend on the job store
        // implementation to tell us the amount of time in which it "thinks"
        // it can abandon the acquired trigger and acquire a new one.  However
        // we have no current facility for having it tell us that, so we make
        // a somewhat educated but arbitrary guess.

        lock (sigLock)
        {
            if (!IsScheduleChanged())
            {
                return false;
            }

            bool earlier = false;

            if (!GetSignaledNextFireTimeUtc().HasValue)
            {
                earlier = true;
            }
            else if (GetSignaledNextFireTimeUtc()!.Value < oldTimeUtc)
            {
                earlier = true;
            }

            if (earlier)
            {
                // so the new time is considered earlier, but is it enough earlier?
                TimeSpan diff = oldTimeUtc - SystemTime.UtcNow();
                if (diff < (qsRsrcs.JobStore.SupportsPersistence ? TimeSpan.FromMilliseconds(70) : TimeSpan.FromMilliseconds(7)))
                {
                    earlier = false;
                }
            }

            if (clearSignal)
            {
                ClearSignaledSchedulingChange();
            }

            return earlier;
        }
    }

    public void Start()
    {
        cancellationTokenSource = new CancellationTokenSource();
        task = Task.Factory.StartNew(
            static state => ((QuartzSchedulerThread) state!).Run(),
            this,
            cancellationTokenSource.Token,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default
        ).Unwrap();
    }

    /// <summary>
    /// Waits for the firing loop, which <see cref="Halt" /> has told to stop, before the thread pool is
    /// closed to new work (#3746).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The loop waits for a free thread in <see cref="IThreadPool.BlockForAvailableThreads" />, which
    /// with every thread taken returns when a job ends or the pool shuts down. A pool of Quartz's own is
    /// waited on with the loop's token, which <see cref="Halt" /> has cancelled, so the loop is waited for
    /// however long its round takes, as it always was before the job store was shut down.
    /// </para>
    /// <para>
    /// Any other pool is woken only by its own shutdown, which is still to come, and waiting for the loop
    /// there would be waiting for a job. A loop waiting for a thread has committed nothing, so the loop is
    /// given <paramref name="limit" /> and no more; the pool's shutdown then wakes it, as it always did.
    /// </para>
    /// </remarks>
    /// <param name="limit">How long to wait for a loop that runs on a pool it cannot wake.</param>
    internal async Task StopBeforeThreadPoolCloses(TimeSpan limit)
    {
        if (qsRsrcs.ThreadPool is INextVersionThreadPool)
        {
            await Shutdown().ConfigureAwait(false);
            return;
        }

        using CancellationTokenSource limitCancellation = new CancellationTokenSource();
        await Task.WhenAny(task, Task.Delay(limit, limitCancellation.Token)).ConfigureAwait(false);
        limitCancellation.Cancel();
    }

    public async Task Shutdown()
    {
        cancellationTokenSource.Cancel();
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}