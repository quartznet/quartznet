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
using Quartz.Impl.Triggers;

namespace Quartz.Impl.AdoJobStore;

internal abstract partial class AdoJobStoreBase
{
    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler no longer plans to
    /// fire the given <see cref="ITrigger" />, that it had previously acquired
    /// (reserved).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trigger goes back to <c>WAITING</c> — unless its job disallows concurrent execution and is
    /// executing somewhere in the cluster, in which case it goes to, or stays, <c>BLOCKED</c>, and the
    /// completion of that execution is what lets go of it. A reservation another node's fire found
    /// <c>ACQUIRED</c> is one that fire has already moved to <c>BLOCKED</c>; releasing it to
    /// <c>WAITING</c> undid that, and the row then sat first in the acquisition order while every node
    /// skipped it as executing — a node acquiring one trigger at a time read nothing else and idled
    /// for its whole idle wait behind it (#3926).
    /// </para>
    /// <para>
    /// The scheduler can also release a fire whose commit landed although it was told the commit failed.
    /// The store's check after a failed commit first writes a trigger row of the commit, which waits for
    /// a commit still in flight to settle, so such a fire is normally found and dispatched. This release
    /// is the fallback for one the check still missed: a delegate that does not derive from
    /// <see cref="StdAdoDelegate" /> checks by reading alone. That fire moved the other triggers of a job
    /// that disallows concurrent execution to <c>BLOCKED</c> and <c>PAUSED_BLOCKED</c>, and no completion
    /// will come for a firing the scheduler never dispatched. So when no other firing of the job is
    /// executing, the release lets go of the job's other triggers too, as a completion would. Without
    /// that they stayed held until the job next completed, or for good when the released trigger had no
    /// fire time left (#4259).
    /// </para>
    /// </remarks>
    public async ValueTask ReleaseAcquiredTrigger(IOperableTrigger trigger, CancellationToken cancellationToken = default)
    {
        await RetryExecuteInLocalTransactionLock(
            SchedulerLock.TriggerAccess,
            conn => ReleaseAcquiredTrigger(conn, trigger, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    protected ValueTask ReleaseAcquiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        return ReleaseAcquiredTrigger(conn, trigger.Key, trigger.JobKey, trigger.FireInstanceId!, trigger.NextFireTimeUtc, cancellationToken);
    }

    /// <summary>
    /// Lets go of one reservation: deletes its fired-trigger row and puts the trigger back where the
    /// job's state says it belongs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The job's fired rows are read before this one is deleted, and the question asked of them — is
    /// this job executing? — leaves this row out, so it is about other firings and never about the
    /// reservation being released. The row stays <c>BLOCKED</c>, or becomes it, only while a fired row
    /// of a job that disallows concurrent execution says the job is running: that execution's
    /// completion releases the job's triggers, and <c>ClusterRecover</c> does when the node running it
    /// dies. A <c>BLOCKED</c> row with no such execution behind it is one nothing else would ever let go
    /// of, so it goes back to <c>WAITING</c> as it always has.
    /// </para>
    /// <para>
    /// The same read says whether a fire wrote this row. A reservation's row names no job, so the read
    /// by job finds it only once a fire has written it <c>EXECUTING</c>: the fire committed, and the
    /// scheduler is releasing it because the commit check missed it (#4259). That is the fallback: the
    /// check waits for a commit in flight first. For a job that disallows concurrent execution that
    /// fire moved the job's other triggers to <c>BLOCKED</c> and <c>PAUSED_BLOCKED</c>, and the
    /// scheduler never dispatched the firing, so no completion will let go of them. With no
    /// other firing of the job executing, the release does what that completion would have done with
    /// them: <c>BLOCKED</c> to <c>WAITING</c>, <c>PAUSED_BLOCKED</c> to <c>PAUSED</c>, and the misfire
    /// policy of any that went late while held. The job's data is left alone, since the job never ran.
    /// The occurrence is lost, because the fire moved the trigger past it.
    /// </para>
    /// <para>
    /// The read is the one the blocked-state check used to make after the delete, moved in front of
    /// it. A reservation given back unfired — a sooner trigger, standby, shutdown — makes as many
    /// statements as it did before.
    /// </para>
    /// <para>
    /// A release whose row is gone moves nothing. The trigger it reserved was replaced, which cancels its
    /// reservations, or a peer recovered this node's rows; the trigger row is then the replacement, perhaps
    /// another node's acquisition of it, or the recovery's. Moved to <c>WAITING</c>, it let a third node
    /// acquire a fire time another node held (#4323). When the reservation row is still there, the trigger
    /// row is moved only while its stored next fire time is still the one this node acquired: after a pause
    /// and resume (or a <c>BLOCKED</c> round-trip) another node may have fired that fire time and acquired
    /// the next one while this node's reservation row remained (#4349). That holds for a <c>BLOCKED</c> row
    /// too, which may be a peer's overlap hold at a later fire time, unless this node's own committed fire
    /// stored it: that fire moved the trigger past the fire time itself, and no completion will let go of a
    /// hold the scheduler never dispatched a firing for.
    /// </para>
    /// </remarks>
    private ValueTask ReleaseAcquiredTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        JobKey jobKey,
        string fireInstanceId,
        DateTimeOffset? nextFireTimeUtc,
        CancellationToken cancellationToken)
    {
        return Guarded(
            async () =>
            {
                List<FiredTriggerRecord> firings = await Delegate.SelectFiredTriggerRecords(conn, new FiredTriggerQuery { Job = jobKey }, cancellationToken).ConfigureAwait(false);
                if (await Delegate.DeleteFiredTrigger(conn, fireInstanceId, cancellationToken).ConfigureAwait(false) == 0)
                {
                    // Nothing of this fire is left to release: the acquisition is no longer this node's. A
                    // replace of the trigger cancelled it, and the row may be another node's acquisition of
                    // the replacement (#4323), or a peer's recovery took it back. Either way the row is
                    // somebody else's to move.
                    return;
                }

                StoredTriggerState released = BlockedState(firings, StoredTriggerState.Waiting, excludedFireInstanceId: fireInstanceId);
                await UpdateTriggerStateForRelease(conn, triggerKey, released, StoredTriggerState.Acquired, nextFireTimeUtc, cancellationToken).ConfigureAwait(false);

                if (released != StoredTriggerState.Waiting)
                {
                    return;
                }

                if (FiredForSerialJob(firings, fireInstanceId))
                {
                    // The released trigger is one of the job's own, so these transitions let go of it as well.
                    await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobKey, unblockJobTriggersTransitions, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;

                    await RecoverUnblockedMisfires(conn, jobKey, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // A row a fire wrote (EXECUTING) is this node's own committed fire: it moved the trigger past the
                    // held fire time and put on the hold that only this release lets go of (#4259). An unfired
                    // reservation keeps the guard, since a peer's fire may hold the trigger at a later fire time.
                    bool firedHere = firings.Exists(x => x.FireInstanceId == fireInstanceId && x.FireInstanceState == StoredTriggerState.Executing);
                    await UpdateTriggerStateForRelease(conn, triggerKey, StoredTriggerState.Waiting, StoredTriggerState.Blocked, firedHere ? null : nextFireTimeUtc, cancellationToken).ConfigureAwait(false);
                }
            },
            "release acquired trigger");
    }

    private ValueTask<int> UpdateTriggerStateForRelease(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        DateTimeOffset? nextFireTimeUtc,
        CancellationToken cancellationToken)
    {
        return nextFireTimeUtc.HasValue
            ? Delegate.UpdateTriggerStateFromOtherStateWithNextFireTime(conn, triggerKey, newState, oldState, nextFireTimeUtc.Value, cancellationToken)
            : Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, newState, oldState, cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="fireInstanceId" />'s row among a job's fired rows is one a fire wrote, for
    /// a job that disallows concurrent execution: <c>EXECUTING</c>, and saying so.
    /// </summary>
    private static bool FiredForSerialJob(List<FiredTriggerRecord> firings, string fireInstanceId)
    {
        foreach (FiredTriggerRecord firing in firings)
        {
            if (firing.FireInstanceId == fireInstanceId)
            {
                return firing is { FireInstanceState: StoredTriggerState.Executing, JobDisallowsConcurrentExecution: true };
            }
        }

        return false;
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
        // The whole of the completion is on the context form below. This one settles no continuation,
        // which is right for the callers it has left: the scheduler thread's "could not dispatch"
        // paths, and anything outside Quartz completing a firing it has no outcome for.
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
        SchedulerInstruction triggerInstructionCode = context.Instruction;

        // Completion bookkeeping belongs to the scheduler, not to the job, and it retries a failing
        // JobPersistenceException until it succeeds. If a job body left an enlistment behind, this
        // would borrow a connection whose transaction is long gone and retry against it forever,
        // leaving the fired trigger uncleaned and its DisallowConcurrentExecution siblings blocked.
        using var suppression = AmbientConnection.Suppress();

        // A firing that may run beside itself writes only its own rows when it ends, so it takes no
        // lock: its completion commits in parallel with every other worker's and with the loop's fire,
        // where TRIGGER_ACCESS used to queue them one behind the other for a whole fsync'd commit each
        // (#3863). CompletionTakesLock says which completions still need the lock, and the transaction
        // itself asks for it when it finds continuations to settle. Anything that stops the lock-free
        // attempt falls through to the locked path below, which is the retry-forever path it always was.
        //
        // Not once the store has shut down (#4260). A firing that outlived the scheduler's wait at
        // shutdown completes after that, and the locked path refuses such a completion before a
        // statement: its fired-trigger row stays, and recovery runs the job again, as event 1006 warns.
        // The lock-free attempt does not read the flag, and without this check it committed such a
        // completion, deleting the row that recovery reads.
        bool completed = !shutdown
                         && !CompletionTakesLock(context)
                         && await TryCompleteWithoutLock(context, cancellationToken).ConfigureAwait(false);

        if (!completed)
        {
            await RetryExecuteInLocalTransactionLock(
                SchedulerLock.TriggerAccess,
                conn => TriggeredJobComplete(conn, context, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        // Deliberately after the transaction, and only if it committed: these run listener code, which
        // has no business executing inside the store's transaction or seeing a state that may roll back.
        if (triggerInstructionCode == SchedulerInstruction.SetTriggerError)
        {
            await signaler.NotifySchedulerListenersTriggerInError(trigger.Key, cancellationToken).ConfigureAwait(false);
        }
        else if (triggerInstructionCode == SchedulerInstruction.SetAllJobTriggersError)
        {
            await signaler.NotifySchedulerListenersTriggersInError(trigger.JobKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether completing this firing has to hold <see cref="SchedulerLock.TriggerAccess" />, because
    /// something it writes is decided from a read that only the lock keeps still, or is a row that is
    /// not this firing's own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What a completion that takes no lock is left with is a firing that may run beside itself, ending
    /// with <see cref="SchedulerInstruction.NoInstruction" /> or
    /// <see cref="SchedulerInstruction.DeleteTrigger" />: it deletes its fired row by entry id, deletes
    /// its trigger's rows when the trigger is spent, clears a retry count and writes its job's data. Each
    /// writes only rows that no other path decides from. A concurrent editor of the same trigger key is
    /// answered by the trigger's row, which the deletion takes first, as every other write of a trigger's
    /// rows does, and, for a <see cref="StdAdoDelegate" />, deletes only while it holds the discriminator
    /// and the fire time the completion read (#4399): an editor that comes after it waits for it and finds
    /// the row gone — a replace whose <c>UPDATE</c> finds it gone inserts, a reschedule whose
    /// <c>DELETE</c> finds it gone says so — and one that came before it has moved the fire time, so the
    /// deletion leaves its row alone.
    /// </para>
    /// <para>
    /// Everything else stays under the lock, each for a read it would otherwise race:
    /// </para>
    /// <list type="bullet">
    /// <item>SQLite serializes every operation (<see cref="LockAllOperations" />).</item>
    /// <item>A <see cref="DisallowConcurrentExecutionAttribute" /> job's completion unblocks its other
    /// triggers and applies their misfire policy, which reads their states.</item>
    /// <item>A retry, <c>SetTrigger*</c> and <c>SetAllJobTriggers*</c> consult paused-group state or
    /// write rows of other triggers.</item>
    /// <item>A <see cref="OverlapPolicy.BufferOne" /> or <see cref="OverlapPolicy.CancelPrevious" />
    /// firing may let go of its trigger, <c>BLOCKED</c> to <c>WAITING</c>, and then apply the misfire
    /// policy to it with an unconditional write. <c>PauseTrigger</c> reads <c>BLOCKED</c> and writes
    /// <c>PAUSED_BLOCKED</c> unconditionally too, so without the lock one of the two writes is lost. A
    /// firing of a trigger that measures from completion holds its trigger the same way, and its
    /// completion decides the next fire time from a read of the row (#4140).</item>
    /// <item>A <see cref="OverlapPolicy.Skip" /> firing whose next occurrence is the trigger's last owes
    /// the trigger a deletion if that occurrence was skipped while it ran, decided from a read of the
    /// row that a skip under the lock could overtake.</item>
    /// <item>A trigger of a job that is not durable, when this completion deletes it: the job goes with
    /// its last trigger, and "last" is a count of the job's triggers. Two lock-free completions of the
    /// job's last two triggers would each count the other's row and neither would delete the job.</item>
    /// <item>A spent trigger, when this completion deletes it, through a delegate that is not a
    /// <see cref="StdAdoDelegate" />: it deletes the trigger by key, without the read the deletion holds
    /// to (#4399), so a trigger replaced since the completion read it could be deleted. The deletion
    /// stays under the lock.</item>
    /// </list>
    /// <para>
    /// A firing with continuations awaiting it is not on this list because the completion cannot know
    /// from what it holds: the lock-free transaction's first statement asks, and escalates when the
    /// answer is not empty.
    /// </para>
    /// <para>
    /// None of this is asked once the store has shut down: <see cref="FiringComplete" /> sends every
    /// completion to the locked path then, which refuses it and leaves the fired-trigger row for
    /// recovery (#4260).
    /// </para>
    /// </remarks>
    private bool CompletionTakesLock(TriggeredJobCompleteContext context)
    {
        // A hand-back stores a recovery trigger, and decides to from a read of this firing's row that a
        // peer's cluster recovery, which runs under the lock, could otherwise delete in between (#4014).
        if (LockAllOperations || context.JobDetail.ConcurrentExecutionDisallowed || HandsBack(context))
        {
            return true;
        }

        if (context.Instruction is not (SchedulerInstruction.NoInstruction or SchedulerInstruction.DeleteTrigger))
        {
            return true;
        }

        IOperableTrigger trigger = context.Trigger;
        if (trigger.OverlapPolicy is OverlapPolicy.BufferOne or OverlapPolicy.CancelPrevious || FixedDelaySchedule.Applies(trigger))
        {
            return true;
        }

        if (MayDeleteTrigger(context))
        {
            // Only a StdAdoDelegate deletes the row as read (#4399); any other deletes by key.
            if (Delegate is not StdAdoDelegate)
            {
                return true;
            }

            return !context.JobDetail.Durable;
        }

        return trigger.OverlapPolicy == OverlapPolicy.Skip
               && trigger.NextFireTimeUtc is { } next
               && trigger.GetFireTimeAfter(next) is null;
    }

    /// <summary>
    /// Whether this completion hands its firing back for recovery rather than settling it: the scheduler
    /// marked it as one a shutdown cancelled, of a job that requests recovery, and this store is set to
    /// recover such firings.
    /// </summary>
    /// <remarks>
    /// The store's own setting is asked again, so a context marked by hand for a store that is not set to
    /// recover completes as the cancellation it is.
    /// </remarks>
    private bool HandsBack(TriggeredJobCompleteContext context)
    {
        return context.HandBackForRecovery
               && RecoverFiringsCancelledByShutdown
               && context.Outcome == ExecutionOutcome.Cancelled;
    }

    /// <summary>
    /// Whether the completion may delete the trigger's row: the instruction says so, or the trigger has
    /// no firing left and the row is the leftover the completion sweeps up.
    /// </summary>
    private static bool MayDeleteTrigger(TriggeredJobCompleteContext context)
    {
        return context.Instruction == SchedulerInstruction.DeleteTrigger || !context.Trigger.NextFireTimeUtc.HasValue;
    }

    /// <summary>
    /// Runs the completion in a transaction of its own with no lock, once.
    /// </summary>
    /// <returns>
    /// <see langword="true" /> when it committed. <see langword="false" /> when the completion has to run
    /// under the lock instead: it found continuations to settle, or it failed — a lost race with an
    /// editor of the same rows, or a database that is gone — and the locked path is where the retries
    /// live.
    /// </returns>
    private async ValueTask<bool> TryCompleteWithoutLock(TriggeredJobCompleteContext context, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteInLocalTransactionLock(
                lockKind: null,
                conn => TriggeredJobComplete(conn, context, holdsLock: false, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (CompletionNeedsLockException)
        {
            Logger.CompletionEscalatedToLock(context.Trigger.Key);
            return false;
        }
        catch (JobPersistenceException e)
        {
            Logger.CompletionWithoutLockFailed(context.Trigger.Key, e);
            return false;
        }
    }

    protected ValueTask TriggeredJobComplete(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        IJobDetail jobDetail,
        SchedulerInstruction triggerInstructionCode,
        CancellationToken cancellationToken = default)
    {
        return TriggeredJobComplete(
            conn,
            new TriggeredJobCompleteContext
            {
                Trigger = trigger,
                JobDetail = jobDetail,
                Instruction = triggerInstructionCode
            },
            cancellationToken);
    }

    /// <summary>
    /// The completion's statements, on a unit of work whose caller holds
    /// <see cref="SchedulerLock.TriggerAccess" />.
    /// </summary>
    protected ValueTask TriggeredJobComplete(
        ConnectionAndTransactionHolder conn,
        TriggeredJobCompleteContext context,
        CancellationToken cancellationToken = default)
    {
        return TriggeredJobComplete(conn, context, holdsLock: true, cancellationToken);
    }

    /// <summary>
    /// The completion's statements.
    /// </summary>
    /// <param name="conn">The unit of work.</param>
    /// <param name="context">What the scheduler is telling the store about the firing.</param>
    /// <param name="holdsLock">
    /// Whether the caller holds <see cref="SchedulerLock.TriggerAccess" />. Without it the triggers
    /// awaiting this one are looked for and not settled: any found is a
    /// <see cref="CompletionNeedsLockException" />, thrown before the first write.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask TriggeredJobComplete(
        ConnectionAndTransactionHolder conn,
        TriggeredJobCompleteContext context,
        bool holdsLock,
        CancellationToken cancellationToken)
    {
        IOperableTrigger trigger = context.Trigger;
        IJobDetail jobDetail = context.JobDetail;
        SchedulerInstruction triggerInstructionCode = context.Instruction;
        bool handBack = HandsBack(context);

        // Whether the trigger's row went, which also says that its fired rows went with it:
        // DeleteTriggerAndChildren sweeps QRTZ_FIRED_TRIGGERS by trigger key, and this firing's row
        // is one of them. Read after the transaction body below, where the delete branches set it.
        bool triggerDeleted = false;

        // Whether the completion of a firing of a trigger that measures from completion settled it: gave
        // it its next fire time and let go of it (#4140). One it did not settle is let go of below.
        bool fixedDelaySettled = false;

        await Guarded(
            async () =>
            {
                // The continuations waiting on this trigger, settled inside the completion's own
                // transaction: a crash cannot leave one half-settled, and whichever node completed
                // the parent is the node that promotes them. Before the instruction is applied
                // below, so a completion that deletes the trigger settles by outcome first and the
                // deletion then finds nothing awaiting.
                //
                // A retry settles nothing: the occurrence has attempts left, so how it ends is not
                // known yet. That is the instruction's claim, not the outcome's — a job that ran and
                // threw Failed whether or not the trigger asked for another attempt, so the gate
                // names the instruction.
                //
                // Whether the scan happened is kept, because it is what makes the second one — the
                // one the deletion below would otherwise make — a round trip whose answer is already
                // known to be empty. Settling leaves no row AWAITING for this parent: the ones its
                // outcome named have joined the schedule, the rest are gone.
                //
                // Without the lock the scan is the transaction's first statement, and settles nothing:
                // a row found escalates the whole completion to the locked path before anything here
                // has been written. It is skipped when there is nothing it could find that matters —
                // an occurrence that did not happen settles no continuation, and a trigger that stays
                // has no deletion to settle them for — so the count of statements is the locked path's.
                //
                // A firing handed back settles nothing either: it has not ended, it has been put back for
                // recovery to run again, and what awaits the trigger is moved onto the recovery trigger,
                // whose firing's outcome it then waits for. Both happen before an instruction below can
                // delete the trigger, so a job which is not durable still has a trigger when the deletion
                // counts them, and the deletion finds nothing awaiting to park.
                bool continuationsSettled = false;

                // The header the lock-free completion of a spent trigger read beside its awaiting probe,
                // in the one statement a shipped delegate answers both with (#4066); the branches below
                // that would read it again take it from here instead. Only for a trigger with nothing
                // left to fire, since only those branches read a header; and only a shipped delegate,
                // whose per-trigger members have no override to bypass.
                bool probed = false;
                StoredTriggerHeader? probedHeader = null;

                if (handBack)
                {
                    await HandBackForRecovery(conn, trigger, cancellationToken).ConfigureAwait(false);
                }
                else if (triggerInstructionCode != SchedulerInstruction.RetryTrigger)
                {
                    if (holdsLock)
                    {
                        continuationsSettled = await SettleContinuations(conn, trigger.Key, context.Outcome, cancellationToken).ConfigureAwait(false);
                    }
                    else if (!trigger.NextFireTimeUtc.HasValue && ShippedDelegate is { } shipped)
                    {
                        TriggerCompletionProbe probe = await shipped.SelectTriggerHeaderAndAwaiting(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                        if (probe.AnythingAwaiting)
                        {
                            // As RequireNothingAwaiting says: nothing has been written, so the locked run
                            // starts from the same rows.
                            throw new CompletionNeedsLockException();
                        }

                        continuationsSettled = true;
                        probed = true;
                        probedHeader = probe.Header;
                    }
                    else if (Continuation.ConditionFor(context.Outcome) is not null || MayDeleteTrigger(context))
                    {
                        continuationsSettled = await RequireNothingAwaiting(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (triggerInstructionCode == SchedulerInstruction.DeleteTrigger)
                {
                    if (!trigger.NextFireTimeUtc.HasValue)
                    {
                        // double check for possible reschedule within job
                        // execution, which would cancel the need to delete...
                        StoredTriggerHeader? header = probed
                            ? probedHeader
                            : await Delegate.SelectTriggerHeader(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                        if (header is not null && !header.NextFireTimeUtc.HasValue)
                        {
                            triggerDeleted = await DeleteTrigger(conn, trigger.Key, jobDetail, !continuationsSettled, header, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        triggerDeleted = await DeleteTrigger(conn, trigger.Key, jobDetail, !continuationsSettled, cancellationToken).ConfigureAwait(false);
                        conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                    }
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetTriggerComplete)
                {
                    await Delegate.UpdateTriggerState(conn, trigger.Key, StoredTriggerState.Complete, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetTriggerError)
                {
                    Logger.TriggerSetToError(trigger.Key);
                    await Delegate.UpdateTriggerState(conn, trigger.Key, StoredTriggerState.Error, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetAllJobTriggersComplete)
                {
                    await Delegate.UpdateTriggerStatesForJob(conn, trigger.JobKey, StoredTriggerState.Complete, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
                else if (triggerInstructionCode == SchedulerInstruction.SetAllJobTriggersError)
                {
                    Logger.JobTriggersSetToError(trigger.JobKey);
                    await Delegate.UpdateTriggerStatesForJob(conn, trigger.JobKey, StoredTriggerState.Error, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
                else if (triggerInstructionCode == SchedulerInstruction.RetryTrigger)
                {
                    // The occurrence failed and the trigger has attempts left, so its next fire time is
                    // the retry instant ExecutionComplete put on it. The row goes back to waiting - or
                    // to paused, if the group is, because a retry waits with everything else in it.
                    //
                    // Written before the DisallowConcurrentExecution unblock below, which transitions
                    // from BLOCKED and PAUSED_BLOCKED and so leaves this row alone now that it holds
                    // the state it is going to wait in.
                    StoredTriggerState retryState = await ApplyPausedGroupState(
                        conn,
                        trigger.Key.Group,
                        trigger.JobKey.Group,
                        StoredTriggerState.Waiting,
                        cancellationToken).ConfigureAwait(false);

                    await Delegate.UpdateTriggerForRetry(conn, trigger, retryState, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
                else if (triggerInstructionCode == SchedulerInstruction.NoInstruction
                         && trigger.NextFireTimeUtc.HasValue
                         && FixedDelaySchedule.Applies(trigger))
                {
                    // The firing of a trigger that measures from completion held it while it ran, and the
                    // fire time it left on it is provisional: the next one is measured from now. Before the
                    // unblock of a serial job's triggers below, which applies the misfire policy to whatever
                    // it lets go of (#4140).
                    (fixedDelaySettled, triggerDeleted) = await CompleteFixedDelayFiring(conn, trigger.Key, jobDetail, !continuationsSettled, cancellationToken).ConfigureAwait(false);
                }
                else if (!trigger.NextFireTimeUtc.HasValue)
                {
                    // Every instruction that settles the trigger is above, so what reaches here is a
                    // firing that never happened - one a job listener abandoned, or one the scheduler
                    // could not dispatch - completed with no instruction. That settles nothing about the
                    // schedule of a trigger that can fire again, and for those this branch is not taken.
                    // This one cannot fire again: TriggerFired stored it COMPLETE because firing left it
                    // with no fire time, and outside a cluster nothing ever sweeps a COMPLETE row up, so
                    // the trigger is one GetTrigger keeps handing back for good (#3507). The row is
                    // deleted the way the misfire path deletes a trigger it has just stored COMPLETE; the
                    // scheduler listeners have already been told the trigger is finalized, by the run
                    // shell (#3506), so nothing is announced here.
                    StoredTriggerHeader? header = probed
                        ? probedHeader
                        : await Delegate.SelectTriggerHeader(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                    if (header is not null && !header.NextFireTimeUtc.HasValue)
                    {
                        // Read back rather than trusted, exactly as the DeleteTrigger branch above does:
                        // the trigger may have been rescheduled while the firing was in flight, and a
                        // trigger with a fire time ahead of it is nobody's leftover.
                        triggerDeleted = await DeleteTrigger(conn, trigger.Key, jobDetail, !continuationsSettled, header, cancellationToken).ConfigureAwait(false);
                    }
                }

                // The occurrence is done with its retries — it succeeded, spent them, or was never going
                // to get one — so the row stops counting. Only when the count was actually non-zero,
                // which is what RetryAttemptCleared says, so an ordinary completion costs no statement.
                if (trigger is TriggerBase completed && completed.RetryAttemptCleared)
                {
                    await Delegate.ClearTriggerRetryAttempt(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                }

                if (jobDetail.ConcurrentExecutionDisallowed)
                {
                    await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobDetail.Key, unblockJobTriggersTransitions, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;

                    await RecoverUnblockedMisfires(conn, jobDetail.Key, cancellationToken).ConfigureAwait(false);
                }
                else if (!triggerDeleted
                         && !fixedDelaySettled
                         && (trigger.OverlapPolicy is OverlapPolicy.BufferOne or OverlapPolicy.CancelPrevious || FixedDelaySchedule.Applies(trigger)))
                {
                    // This firing may have held its own trigger back: BufferOne from the moment it
                    // started, CancelPrevious when a firing of it came due on a node that could not
                    // interrupt this one. The firing's policy decides rather than the stored one, which
                    // may have changed since: it is this firing that did the holding. So did a firing of a
                    // trigger that measures from completion, whose trigger the branch above did not settle.
                    await ReleaseOverlapHold(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                }
                else if (!triggerDeleted
                         && trigger.OverlapPolicy == OverlapPolicy.Skip
                         && triggerInstructionCode == SchedulerInstruction.NoInstruction
                         && trigger.NextFireTimeUtc is { } next
                         && trigger.GetFireTimeAfter(next) is null)
                {
                    // A Skip trigger whose next firing is its last may have had that firing skipped
                    // while this one ran, which stores it COMPLETE with nothing left. This firing is the
                    // one that owes it the deletion a spent trigger gets; the header says whether it did.
                    StoredTriggerHeader? header = await Delegate.SelectTriggerHeader(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                    if (header is { State: StoredTriggerState.Complete, NextFireTimeUtc: null })
                    {
                        triggerDeleted = await DeleteTrigger(conn, trigger.Key, jobDetail, !continuationsSettled, header, cancellationToken).ConfigureAwait(false);
                    }
                }
                // Not for a firing handed back: its replay starts from the data this run started with, as
                // a replay after a crash does, rather than from whatever the run wrote before it was
                // cancelled part-way.
                if (!handBack && jobDetail.PersistJobDataAfterExecution && jobDetail.JobDataMap.Dirty)
                {
                    // Its own catch rather than a Guarded call: the two failures name different
                    // operations - one of them the serialization inside the write - where Guarded
                    // reports one operation with an optional reason.
                    try
                    {
                        await Delegate.UpdateJobData(conn, jobDetail, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException e)
                    {
                        Throw.JobPersistenceException("Couldn't serialize job data: " + e.Message, e);
                    }
                    catch (Exception e)
                    {
                        Throw.JobPersistenceException("Couldn't update job data: " + e.Message, e);
                    }
                }
            },
            "update trigger state(s)").ConfigureAwait(false);

        // A completion that deleted the trigger has already deleted this row: the deletion sweeps
        // QRTZ_FIRED_TRIGGERS by trigger key, which is a superset of the one entry id, and it did it
        // in this very transaction. Asking again by entry id is a statement that matches nothing.
        if (triggerDeleted)
        {
            return;
        }

        await Guarded(
            () => Delegate.DeleteFiredTrigger(conn, trigger.FireInstanceId!, cancellationToken),
            "delete fired trigger").ConfigureAwait(false);
    }

    /// <summary>
    /// Settles a trigger that measures from completion as its firing completes: one interval from now, and
    /// let go of (#4140).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a row still held — <c>BLOCKED</c> or <c>PAUSED_BLOCKED</c> — whose stored trigger still measures
    /// from completion. The stored definition decides rather than the firing's: a trigger replaced while
    /// the firing ran is stored as the new one it is, and is nobody's to move. Its repeat count, end time and
    /// calendar bound the fire time, which goes out with the state the hold gives way to in the one narrow
    /// statement a retry writes its instant with.
    /// </para>
    /// <para>
    /// One with no firing left is deleted, and the scheduler listeners hear it is finalized once the
    /// completion commits: the run shell announced nothing, because the provisional fire time said there
    /// was one. A calendar that throws leaves the trigger to the ordinary release, with its provisional fire
    /// time, rather than failing a completion that would be retried against it for good.
    /// </para>
    /// </remarks>
    /// <returns>
    /// Whether the trigger was settled here, and whether that deleted it — and its fired rows with it.
    /// </returns>
    private async ValueTask<(bool Settled, bool Deleted)> CompleteFixedDelayFiring(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        IJobDetail jobDetail,
        bool settleContinuations,
        CancellationToken cancellationToken)
    {
        StoredTriggerHeader? header = await Delegate.SelectTriggerHeader(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        if (header is not { State: StoredTriggerState.Blocked or StoredTriggerState.PausedBlocked })
        {
            return (false, false);
        }

        IOperableTrigger? stored = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        if (stored is not ISimpleTrigger { MeasureIntervalFromCompletion: true } simple)
        {
            return (false, false);
        }

        ICalendar? calendar = stored.CalendarName is { } calendarName
            ? await GetCalendar(conn, calendarName, cancellationToken).ConfigureAwait(false)
            : null;

        DateTimeOffset? next;
        try
        {
            next = FixedDelaySchedule.FireTimeAfter(simple, timeProvider.GetUtcNow(), calendar);
        }
        catch (Exception e)
        {
            Logger.FixedDelayFireTimeFailed(triggerKey, e);
            return (false, false);
        }

        if (next is null)
        {
            bool deleted = await DeleteTrigger(conn, triggerKey, jobDetail, settleContinuations, header, cancellationToken).ConfigureAwait(false);
            ITrigger finalized = stored;
            conn.NotifyAfterCommit((notifier, token) => notifier.NotifySchedulerListenersFinalized(finalized, token));
            return (true, deleted);
        }

        stored.NextFireTimeUtc = next;
        StoredTriggerState released = header.State == StoredTriggerState.Blocked ? StoredTriggerState.Waiting : StoredTriggerState.Paused;
        await Delegate.UpdateTriggerForRetry(conn, stored, released, cancellationToken).ConfigureAwait(false);
        conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
        return (true, false);
    }

    //---------------------------------------------------------------------------
    // Continuations
    //---------------------------------------------------------------------------

    /// <summary>
    /// Settles every trigger awaiting <paramref name="parent" /> against the outcome its firing
    /// reached: released when the outcome is one its condition names, deleted when it is not.
    /// </summary>
    /// <remarks>
    /// Runs on the completion's connection, inside its lock and its transaction. Both statements name
    /// AWAITING, so a row some other path has already moved on is left alone and settlement happens
    /// exactly once.
    /// </remarks>
    /// <returns>
    /// <see langword="true" /> when the awaiting triggers were read and settled, which is also the
    /// answer to "does anything of this parent's still say AWAITING": nothing does. A completion that
    /// goes on to delete the trigger uses that to skip the scan
    /// <see cref="SettleContinuationsOfDeletedParent" /> would make.
    /// </returns>
    private async ValueTask<bool> SettleContinuations(
        ConnectionAndTransactionHolder conn,
        TriggerKey parent,
        ExecutionOutcome outcome,
        CancellationToken cancellationToken)
    {
        // NotExecuted satisfies nothing: the occurrence did not happen, so the triggers waiting on it
        // are waiting for a firing that still has to come. No statement is issued at all, which is
        // what keeps the ordinary "could not dispatch" completion as cheap as it was.
        if (Continuation.ConditionFor(outcome) is not { } satisfied)
        {
            return false;
        }

        List<AwaitingContinuation> awaiting = await Delegate.SelectAwaitingContinuations(conn, parent, cancellationToken).ConfigureAwait(false);
        if (awaiting.Count == 0)
        {
            return true;
        }

        foreach (AwaitingContinuation continuation in awaiting)
        {
            if (continuation.Condition.HasFlag(satisfied))
            {
                await ReleaseContinuation(conn, continuation.Key, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await DiscardContinuation(conn, continuation.Key, cancellationToken).ConfigureAwait(false);
            }
        }

        return true;
    }

    /// <summary>
    /// The lock-free completion's first statement: asks whether anything awaits
    /// <paramref name="parent" />, and escalates to the locked path when something does.
    /// </summary>
    /// <remarks>
    /// Settlement moves a trigger into the schedule in a state read from paused groups and running
    /// firings, which is what the lock keeps still; a completion that has not taken it does not settle.
    /// Nothing has been written when this throws, so the rollback that follows undoes nothing and the
    /// locked run starts from the same rows.
    /// </remarks>
    /// <returns>
    /// <see langword="true" />: nothing awaits the parent, so a deletion below need not ask again.
    /// </returns>
    /// <exception cref="CompletionNeedsLockException">A trigger awaits the parent.</exception>
    private async ValueTask<bool> RequireNothingAwaiting(
        ConnectionAndTransactionHolder conn,
        TriggerKey parent,
        CancellationToken cancellationToken)
    {
        List<AwaitingContinuation> awaiting = await Delegate.SelectAwaitingContinuations(conn, parent, cancellationToken).ConfigureAwait(false);
        if (awaiting.Count > 0)
        {
            throw new CompletionNeedsLockException();
        }

        return true;
    }

    /// <summary>
    /// Settles every trigger awaiting a parent that is being deleted.
    /// </summary>
    /// <remarks>
    /// The firing they are waiting for is never going to happen, and no outcome can be reported for
    /// it. A trigger that did not care how it ended is released anyway; anything narrower asked a
    /// question that now has no answer, so it is parked in <see cref="StoredTriggerState.Error" /> for
    /// an operator to see and reset rather than deleted behind their back.
    /// </remarks>
    private async ValueTask SettleContinuationsOfDeletedParent(
        ConnectionAndTransactionHolder conn,
        TriggerKey parent,
        CancellationToken cancellationToken)
    {
        List<AwaitingContinuation> awaiting = await Delegate.SelectAwaitingContinuations(conn, parent, cancellationToken).ConfigureAwait(false);

        foreach (AwaitingContinuation continuation in awaiting)
        {
            await SettleContinuationOfMissingParent(conn, continuation.Key, continuation.Condition, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Settles one trigger whose parent has no firing left to report: released when it waited on any
    /// outcome, parked in <see cref="StoredTriggerState.Error" /> otherwise.
    /// </summary>
    /// <returns><see langword="true" /> when the trigger was released, <see langword="false" /> when parked.</returns>
    private async ValueTask<bool> SettleContinuationOfMissingParent(
        ConnectionAndTransactionHolder conn,
        TriggerKey key,
        ContinuationCondition condition,
        CancellationToken cancellationToken)
    {
        if (condition == ContinuationCondition.OnAnyOutcome)
        {
            await ReleaseContinuation(conn, key, cancellationToken).ConfigureAwait(false);
            return true;
        }

        Logger.TriggerSetToError(key);
        await Delegate.UpdateTriggerState(conn, key, StoredTriggerState.Error, cancellationToken).ConfigureAwait(false);

        // Once the transaction has committed, as FiringComplete's own error notifications are: listener
        // code has no business running inside this transaction, or hearing of a parked trigger the
        // rollback of a failed deletion would put back.
        conn.NotifyAfterCommit((notifier, token) => notifier.NotifySchedulerListenersTriggerInError(key, token));
        return false;
    }

    /// <summary>
    /// Settles every <c>AWAITING</c> trigger whose parent no longer exists and is not running anywhere,
    /// as a deletion of that parent would have: released when it waited on any outcome, parked in
    /// <see cref="StoredTriggerState.Error" /> otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two things leave such a row. A continuation added to a running one-off parent by another
    /// thread, committing between the parent's lock-free completion's first statement and its commit
    /// (#3863): the completion did not see it and the parent's row went with the completion. And a
    /// parent that completed on a 4.1 node, which knows nothing of continuations. Under the lock a
    /// completion would have settled the first; nothing settled the second. This runs with the misfire
    /// pass, under <see cref="SchedulerLock.TriggerAccess" />, and asks the one question the settlement
    /// under the lock would have asked of a parent that is gone.
    /// </para>
    /// <para>
    /// The in-memory store needs no sweep: its completion holds the store's monitor from the scan to
    /// the end, so nothing is added to a parent between the two.
    /// </para>
    /// <para>
    /// Only a <see cref="StdAdoDelegate" /> carries the statement. A delegate written outside Quartz that
    /// does not derive from it has no sweep, and its completions settle under the lock as 4.2's did.
    /// </para>
    /// </remarks>
    /// <returns>How many triggers were settled.</returns>
    internal ValueTask<int> SweepStrandedContinuations(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        return Guarded(
            async () =>
            {
                if (Delegate is not StdAdoDelegate stdDelegate)
                {
                    return 0;
                }

                List<StrandedContinuation> stranded = await stdDelegate.SelectStrandedContinuations(conn, cancellationToken).ConfigureAwait(false);
                if (stranded.Count == 0)
                {
                    return 0;
                }

                int released = 0;
                foreach (StrandedContinuation continuation in stranded)
                {
                    if (await SettleContinuationOfMissingParent(conn, continuation.Key, continuation.Condition, cancellationToken).ConfigureAwait(false))
                    {
                        released++;
                    }
                }

                Logger.StrandedContinuationsSettled(stranded.Count, released, stranded.Count - released);
                return stranded.Count;
            },
            "settle continuations whose parent no longer exists");
    }

    /// <summary>
    /// Whether <see cref="SweepStrandedContinuations" /> would find anything: the same statement,
    /// asked without the lock so that a pass with nothing to settle takes none.
    /// </summary>
    private async ValueTask<bool> HasStrandedContinuations(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken)
    {
        if (Delegate is not StdAdoDelegate stdDelegate)
        {
            return false;
        }

        List<StrandedContinuation> stranded = await Guarded(
            () => stdDelegate.SelectStrandedContinuations(conn, cancellationToken),
            "look for continuations whose parent no longer exists").ConfigureAwait(false);

        return stranded.Count > 0;
    }

    /// <summary>
    /// Moves one awaiting trigger into the ordinary schedule, in the state a trigger stored at this
    /// moment would get: paused if its group or its job's group is, because the wait ending is not
    /// somebody resuming the group, and blocked if its job disallows concurrent execution and is
    /// running, for that execution's completion to let go like any other trigger of the job.
    /// </summary>
    /// <remarks>
    /// It fires at the later of now and its start time, moved on to its calendar's next included
    /// instant when the calendar excludes that one — <see cref="Continuation.ReleaseFireTime" />, the
    /// rule the in-memory store applies too. A trigger whose end time is behind that instant has no
    /// firing left, and is discarded instead.
    /// </remarks>
    private async ValueTask ReleaseContinuation(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        // The whole trigger rather than its header: a release needs the start time, the end time and
        // the calendar as well as the job, and the heavier read is paid only by a completion that has
        // something waiting on it.
        IOperableTrigger? trigger = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        if (trigger is null)
        {
            return;
        }

        ICalendar? calendar = trigger.CalendarName is { } calendarName
            ? await GetCalendar(conn, calendarName, cancellationToken).ConfigureAwait(false)
            : null;

        if (Continuation.ReleaseFireTime(trigger, calendar, timeProvider.GetUtcNow()) is not { } fireTime)
        {
            await DiscardContinuation(conn, trigger, cancellationToken).ConfigureAwait(false);
            return;
        }

        StoredTriggerState released = await ApplyPausedGroupState(
            conn,
            triggerKey.Group,
            trigger.JobKey.Group,
            StoredTriggerState.Waiting,
            cancellationToken).ConfigureAwait(false);

        // What AddTrigger asks of a job that disallows concurrent execution, asked without loading the
        // job: the fired-trigger row of a running execution says whether its job is one of those, so a
        // job that allows concurrency answers "not blocked" from the same read. When the continuation's
        // job is the parent's own, the parent's row is still here and this answers BLOCKED — which the
        // unblock later in this same completion turns into WAITING, as it does for every trigger of the
        // job that has just finished.
        released = await CheckBlockedState(conn, trigger.JobKey, released, cancellationToken).ConfigureAwait(false);

        await Delegate.ReleaseContinuation(conn, triggerKey, released, fireTime, cancellationToken).ConfigureAwait(false);
        conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
    }

    /// <summary>
    /// Deletes an awaiting trigger whose parent ended in a way its condition did not name, and tells
    /// the scheduler listeners it is finalized — which it is: there is no firing left for it.
    /// </summary>
    private async ValueTask DiscardContinuation(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        // No row is nothing to discard: the key came from the statement that found it awaiting, in
        // this transaction, so there is no path by which it went missing that left anything behind.
        IOperableTrigger? discarded = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        if (discarded is not null)
        {
            await DiscardContinuation(conn, discarded, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes an awaiting trigger that has no firing left — its parent ended in a way its condition
    /// did not name, or its end time is behind the instant a release would have fired it at — and
    /// tells the scheduler listeners it is finalized.
    /// </summary>
    /// <remarks>
    /// The triggers waiting on this one are discarded with it, and theirs with them: this trigger never
    /// runs, so no outcome any of them waits for can happen. That is what separates a discard from a
    /// deletion, whose dependants <see cref="SettleContinuationsOfDeletedParent" /> parks or releases —
    /// a parent somebody removed is a question an operator has to answer, and this is not. The row goes
    /// before its dependants are looked for, so a chain that loops back on itself ends rather than
    /// coming round again.
    /// </remarks>
    private async ValueTask DiscardContinuation(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger discarded,
        CancellationToken cancellationToken)
    {
        await DeleteTrigger(conn, discarded.Key, job: null, settleContinuations: false, cancellationToken).ConfigureAwait(false);

        // Once the completion has committed, not from inside its transaction and lock — the rule
        // FiringComplete's own notifications follow.
        conn.NotifyAfterCommit((notifier, token) => notifier.NotifySchedulerListenersFinalized(discarded, token));

        List<AwaitingContinuation> dependants = await Delegate.SelectAwaitingContinuations(conn, discarded.Key, cancellationToken).ConfigureAwait(false);
        foreach (AwaitingContinuation dependant in dependants)
        {
            await DiscardContinuation(conn, dependant.Key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The transitions that free a job's triggers once it has finished executing — the mirror image of
    /// the blocking its fire applied.
    /// </summary>
    private static readonly TriggerStateTransition[] unblockJobTriggersTransitions =
    [
        new(StoredTriggerState.Blocked, StoredTriggerState.Waiting),
        new(StoredTriggerState.PausedBlocked, StoredTriggerState.Paused)
    ];

    /// <summary>
    /// Applies the misfire policy of every trigger the completion above has just unblocked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A trigger that sat BLOCKED while its job ran may well have passed a fire time meanwhile, and
    /// nothing else would notice: misfire recovery does not look at BLOCKED triggers, and by the time
    /// this runs they are WAITING with a fire time in the past. The job's triggers that are WAITING
    /// <em>now</em> are the ones just let go of, and the late ones among them are what is settled.
    /// </para>
    /// <para>
    /// A delegate Quartz ships is asked for the late ones only, with the misfire sweep's own predicate, so
    /// a backlog that is on time costs one statement that returns no row. The job's waiting triggers used
    /// to be read in full on every completion, under the lock, which made draining a backlog of N
    /// triggers read N rows N times (#4167). Any other delegate keeps that read, so an override of it
    /// still runs. The check in <see cref="ApplyReleasedMisfires" /> decides for both.
    /// </para>
    /// </remarks>
    /// <param name="conn">The DB connection.</param>
    /// <param name="jobKey">The job whose triggers were just unblocked.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask RecoverUnblockedMisfires(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        if (ShippedDelegate is { } shipped)
        {
            List<IOperableTrigger> misfired;
            try
            {
                misfired = await shipped.SelectMisfiredTriggersOfJob(conn, jobKey, StoredTriggerState.Waiting, MisfireTime, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (IsUnreadableRow(e))
            {
                // A late trigger of the job whose row cannot be turned back into a trigger failed the read, and
                // with it the completion, every time it was retried: read the job's waiting triggers one at a
                // time and store that one ERROR. ApplyReleasedMisfires picks the late ones among them.
                List<TriggerKey> waitingKeys = await Delegate.SelectTriggerKeysForJob(conn, jobKey, StoredTriggerState.Waiting, cancellationToken).ConfigureAwait(false);
                misfired = await ReadWaitingInOrderParkingUnreadable(conn, waitingKeys, e, cancellationToken).ConfigureAwait(false);
            }

            await ApplyReleasedMisfires(conn, misfired, cancellationToken).ConfigureAwait(false);
            return;
        }

        List<TriggerKey> waiting = await Delegate.SelectTriggerKeysForJob(conn, jobKey, StoredTriggerState.Waiting, cancellationToken).ConfigureAwait(false);
        if (waiting.Count == 0)
        {
            return;
        }

        await RecoverReleasedMisfires(conn, waiting, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the triggers in <paramref name="waiting" /> and applies the misfire policy of the late ones,
    /// as <see cref="ApplyReleasedMisfires" /> does.
    /// </summary>
    /// <param name="conn">The DB connection.</param>
    /// <param name="waiting">Triggers just put back to <c>WAITING</c>.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask RecoverReleasedMisfires(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> waiting,
        CancellationToken cancellationToken)
    {
        List<IOperableTrigger> triggers;
        try
        {
            triggers = await Delegate.SelectTriggers(conn, waiting, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnreadableRow(e))
        {
            // As for a delegate Quartz ships, in RecoverUnblockedMisfires.
            triggers = await ReadWaitingInOrderParkingUnreadable(conn, waiting, e, cancellationToken).ConfigureAwait(false);
        }

        await ApplyReleasedMisfires(conn, triggers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the misfire policy of every trigger in <paramref name="released" /> whose fire time went
    /// past the misfire threshold while it was held back, and deletes the ones left with nothing to fire.
    /// A policy that throws fails its own trigger and none of the rest.
    /// </summary>
    /// <remarks>
    /// A trigger that ignores misfires is left as it is, late: acquisition fires it so, and the misfire
    /// sweep and the in-memory store leave it alone too. It used to be reported misfired here and written
    /// back unchanged.
    /// </remarks>
    /// <param name="conn">The DB connection.</param>
    /// <param name="released">Triggers just put back to <c>WAITING</c>, as read.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask ApplyReleasedMisfires(
        ConnectionAndTransactionHolder conn,
        List<IOperableTrigger> released,
        CancellationToken cancellationToken)
    {
        if (released.Count == 0)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        List<PreparedMisfire>? prepared = null;

        foreach (IOperableTrigger trigger in released)
        {
            // Left alone: a trigger that ignores misfires, and one not late by its own threshold where it has
            // one (#4070). A shipped delegate's read asked both in SQL already; this check decides for every read.
            if (trigger.MisfireInstructionCode == MisfireInstruction.IgnoreMisfirePolicy
                || trigger.NextFireTimeUtc.GetValueOrDefault() > MisfireThresholds.MisfireTime(now, trigger, MisfireThreshold))
            {
                continue;
            }

            // A policy that throws fails this trigger alone: it stays WAITING with its fire time, for the
            // misfire handler, or is stored ERROR at the limit, and the completion commits (#4006). Before,
            // the throw rolled the completion back, and the retry met it again for good.
            PreparedMisfire misfire = await PrepareMisfiredTriggerUpdate(conn, trigger, StoredTriggerState.Waiting, StoredTriggerState.Waiting, calendarCache: null, cancellationToken).ConfigureAwait(false);
            if (misfire.Update is not null)
            {
                (prepared ??= []).Add(misfire);
            }
        }

        if (prepared is null)
        {
            return;
        }

        // Each row held to the fire time it was read with (#4067). These rows were released from BLOCKED in
        // this transaction, so nothing can have moved them, but the guard is the same statement every
        // misfire write makes, and a row that did move is left as the round left it. The listeners hear
        // after the completion commits, with the continuation notifications above and for the same reason:
        // this runs inside the completion's transaction and lock.
        foreach (MisfiredTriggerUpdate update in await WriteMisfires(conn, prepared, cancellationToken).ConfigureAwait(false))
        {
            if (update.NewState == StoredTriggerState.Complete)
            {
                // A trigger with nothing left to fire was just stored COMPLETE, and a COMPLETE row lingers
                // where callers expect the trigger to be gone — GetTrigger would keep handing it back.
                await DeleteTrigger(conn, update.Trigger.Key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    //---------------------------------------------------------------------------
    // Management methods
    //---------------------------------------------------------------------------
}
