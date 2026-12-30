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
using Quartz.Impl.Triggers;

namespace Quartz.Impl.AdoJobStore;

internal abstract partial class AdoJobStoreBase
{
    /// <summary>
    /// Will recover any failed or misfired jobs and clean up the data store as
    /// appropriate.
    /// </summary>
    protected ValueTask RecoverJobs(CancellationToken cancellationToken = default)
    {
        return ExecuteInLocalTransactionLock(
            SchedulerLock.TriggerAccess,
            conn => RecoverJobs(conn, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Will recover any failed or misfired jobs and clean up the data store as
    /// appropriate.
    /// </summary>
    protected ValueTask RecoverJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        return Guarded(
            async () =>
            {
                // update inconsistent job states
                int rows = await Delegate.UpdateTriggerStatesFromOtherStates(conn, StoredTriggerState.Waiting, [StoredTriggerState.Acquired, StoredTriggerState.Blocked], cancellationToken).ConfigureAwait(false);

                rows += await Delegate.UpdateTriggerStatesFromOtherStates(conn, StoredTriggerState.Paused, [StoredTriggerState.PausedBlocked], cancellationToken).ConfigureAwait(false);

                Logger.TriggersFreedFromAcquiredOrBlocked(rows);

                // clean up misfired jobs
                await RecoverMisfiredJobs(conn, true, cancellationToken).ConfigureAwait(false);

                // recover jobs marked for recovery that were not fully executed
                var recoveringJobTriggers = await Delegate.SelectTriggersForRecoveringJobs(conn, cancellationToken).ConfigureAwait(false);
                Logger.RecoveringInProgressJobs(recoveringJobTriggers.Count);

                foreach (IOperableTrigger trigger in recoveringJobTriggers)
                {
                    if (await JobExists(conn, trigger.JobKey, cancellationToken).ConfigureAwait(false))
                    {
                        trigger.ComputeFirstFireTimeUtc(null);
                        await AddTrigger(conn, trigger, null, false, StoredTriggerState.Waiting, false, true, cancellationToken).ConfigureAwait(false);
                    }
                }
                Logger.RecoveryComplete();

                // Clean up the fired-trigger entries before anything below can read them. They have been
                // read above for recovery, and no process is executing what they describe; deleting a
                // lingering complete trigger releases the continuations of it that care for any outcome,
                // and a release asks whether its job is executing — which a stale row here would answer
                // yes, leaving the continuation blocked behind nothing.
                int deleted = await Delegate.DeleteFiredTriggers(conn, new FiredTriggerQuery(), cancellationToken).ConfigureAwait(false);
                Logger.StaleFiredJobEntriesRemoved(deleted);

                // remove lingering 'complete' triggers...
                var triggersInState = await Delegate.SelectTriggersInState(conn, StoredTriggerState.Complete, cancellationToken).ConfigureAwait(false);
                foreach (var trigger in triggersInState)
                {
                    await DeleteTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
                }
                Logger.CompleteTriggersRemoved(triggersInState.Count);
            },
            "recover jobs");
    }

    /// <summary>
    /// Whether no check-in of this node has succeeded yet. Volatile: the check-in loop writes it and the
    /// scheduling loop reads it.
    /// </summary>
    private volatile bool firstCheckIn = true;

    /// <summary>
    /// Whether this node has started and not yet checked in, its first check-in having failed. It acquires
    /// no trigger until one succeeds.
    /// </summary>
    /// <remarks>
    /// The first check-in recovers every firing under this node's id, as what its last run left, and a peer's
    /// first check-in recovers the firings of a node with no row as orphaned. Either would release or replay
    /// what a node firing before it is registered is doing: a job that disallows concurrent execution ran twice
    /// at once. A store whose loop was never started, one driven call by call, waits for nothing.
    /// </remarks>
    internal bool AwaitsFirstCheckIn => clusterManager is not null && firstCheckIn;

    /// <summary>
    /// When this node last recorded that it is alive — or last failed to read the state table, which
    /// stamps it too, so that <see cref="CalcFailedIfAfter" /> does not count this node's own outage
    /// against its peers. That second writer is why <see cref="ClusterManager" /> keeps its own record
    /// of the last check-in that reached the database and times its retries from that (#3777).
    /// Internal: it is bookkeeping the check-in loop owns, and a subclass writing it would move the
    /// moment every other node decides this one died.
    /// </summary>
    internal DateTimeOffset LastCheckin { get; set; }

    /// <summary>
    /// Whether a check-in of this node has read the state table yet. Until one has, nothing is known
    /// about the peers, and a firing round takes <c>TRIGGER_ACCESS</c> (#4067).
    /// </summary>
    private volatile bool peersScanned;

    /// <summary>
    /// Whether the last scan found a live peer older than <see cref="LockFreeRoundsPeerVersion" />, or one
    /// whose row says nothing about its version, which is the same thing.
    /// </summary>
    private volatile bool olderPeerLive;

    /// <summary>
    /// Whether this node's peers let a firing round of work that allows concurrent execution take no
    /// <c>TRIGGER_ACCESS</c> lock (#4067): every live row of the state table carries a Quartz version of
    /// 4.6 or later — 4.7 on SQL Server (#4117) — as the last check-in read it. A store that is not
    /// clustered has no peers and answers <see langword="true" />; a clustered one answers
    /// <see langword="false" /> until its first check-in has read the table, and while any live row is
    /// <c>NULL</c>, below that release or unreadable.
    /// </summary>
    /// <remarks>
    /// A node older than 4.6 writes a trigger's row it read by key — its misfire handler, its editors —
    /// relying on the lock to keep a round off that row in between. This node cannot guard writes it does
    /// not make, so it keeps the lock for every round while such a node is live. A 4.6 node on SQL Server
    /// locks every round of its own, and its 4.7 peers keep 4.6's rounds beside it. A row past its failure
    /// threshold is a node about to be recovered, and is not counted; a 4.5 node's first check-in recovers
    /// and deletes its own earlier row before it inserts a fresh one without the column, so a stamp a 4.6
    /// run left under the same instance id does not survive a downgrade.
    /// </remarks>
    internal bool PeersAllowLockFreeRounds => !Clustered || (peersScanned && !olderPeerLive);

    /// <summary>
    /// How many live nodes beside this one the last scan found.
    /// </summary>
    private volatile int livePeers;

    /// <summary>
    /// Why this node's peers keep a firing round under <c>TRIGGER_ACCESS</c>, or <see langword="null" />
    /// when they do not: <see cref="RoundLockReason.OlderPeer" /> while <see cref="PeersAllowLockFreeRounds" />
    /// says no, and <see cref="RoundLockReason.NoLivePeer" /> while the last scan found no other live node,
    /// for a dialect whose rounds help only beside one (#4117). A store that is not clustered answers
    /// <see langword="null" />: its <see cref="RoundLockReason.NoLivePeer" /> is its configuration's, in
    /// <see cref="StaticRoundLockReason" />.
    /// </summary>
    internal RoundLockReason? PeerRoundLockReason
    {
        get
        {
            if (!PeersAllowLockFreeRounds)
            {
                return RoundLockReason.OlderPeer;
            }

            if (Clustered && livePeers == 0 && NeedsLivePeerForLockFreeRounds)
            {
                return RoundLockReason.NoLivePeer;
            }

            return null;
        }
    }

    /// <summary>
    /// What a scan of the state table found about the peers, as the line logged on each change says it.
    /// </summary>
    private enum PeerVerdict
    {
        Unknown,
        OlderPeer,
        NoLivePeer,
        Allows,
    }

    private PeerVerdict CurrentPeerVerdict(bool needsLivePeer)
    {
        if (!peersScanned)
        {
            return PeerVerdict.Unknown;
        }

        if (olderPeerLive)
        {
            return PeerVerdict.OlderPeer;
        }

        return livePeers == 0 && needsLivePeer ? PeerVerdict.NoLivePeer : PeerVerdict.Allows;
    }

    internal async ValueTask<bool> CheckIn(
        Guid requestorId,
        CancellationToken cancellationToken = default)
    {
        // Cluster check-in has to run in a transaction of its own to avoid deadlocking under recovery,
        // so it must never borrow a connection the application enlisted.
        using var suppression = AmbientConnection.Suppress();

        int maxRetries = MaxTransientRetries;
        int totalAttempts = maxRetries + 1;
        for (int attempt = 1; attempt <= totalAttempts; attempt++)
        {
            bool transOwner = false;
            bool transStateOwner = false;
            bool recovered = false;

            // Per attempt, not per call: an attempt is one round trip, and a failed one is worth seeing
            // as a failed check-in of its own rather than folded into the retry that succeeded after it.
            bool measureCheckin = Meters.ClusterCheckinEnabled;
            long checkinStarted = measureCheckin ? timeProvider.GetTimestamp() : 0;
            Exception? checkinFailure = null;

            // What recovering a failed node owes the listeners — continuations of a parent that went down
            // with it, parked when recovery deleted the parent — raised only once the recovery has
            // committed and the locks are released.
            List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? committedNotifications = null;

            ConnectionAndTransactionHolder conn = await GetLocalTransactionConnection(cancellationToken).ConfigureAwait(false);
            try
            {
                // Other than the first time, always checkin first to make sure there is
                // work to be done before we acquire the lock (since that is expensive,
                // and is almost never necessary).  This must be done in a separate
                // transaction to prevent a deadlock under recovery conditions.
                List<SchedulerStateRecord>? failedRecords = null;
                if (!firstCheckIn)
                {
                    failedRecords = await ClusterCheckIn(conn, cancellationToken).ConfigureAwait(false);
                    await CommitConnection(conn, true, cancellationToken).ConfigureAwait(false);
                }

                if (firstCheckIn || failedRecords is not null && failedRecords.Count > 0)
                {
                    transStateOwner = await AcquireLock(requestorId, conn, SchedulerLock.StateAccess, cancellationToken).ConfigureAwait(false);

                    // Now that we own the lock, make sure we still have work to do.
                    // The first time through, we also need to make sure we update/create our state record
                    if (firstCheckIn)
                    {
                        failedRecords = await ClusterCheckIn(conn, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        failedRecords = await FindFailedInstances(conn, cancellationToken).ConfigureAwait(false);
                    }

                    if (failedRecords.Count > 0)
                    {
                        transOwner = await AcquireLock(requestorId, conn, SchedulerLock.TriggerAccess, cancellationToken).ConfigureAwait(false);
                        //getLockHandler().obtainLock(conn, LockJobAccess);

                        await ClusterRecover(conn, failedRecords, cancellationToken).ConfigureAwait(false);
                        recovered = true;
                    }
                }

                await CommitConnection(conn, false, cancellationToken).ConfigureAwait(false);
                committedNotifications = conn.TakeNotificationsAfterCommit();

                firstCheckIn = false;
                return recovered;
            }
            catch (JobPersistenceException jpe)
            {
                checkinFailure = jpe;
                await RollbackConnection(conn, jpe, cancellationToken).ConfigureAwait(false);
                if (attempt < totalAttempts && IsTransient(jpe))
                {
                    Logger.TransientFailureInCheckIn(attempt, totalAttempts, TransientRetryInterval, jpe);
                }
                else
                {
                    throw;
                }
            }
            finally
            {
                try
                {
                    try
                    {
                        await ReleaseLock(requestorId, SchedulerLock.TriggerAccess, transOwner, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        try
                        {
                            await ReleaseLock(requestorId, SchedulerLock.StateAccess, transStateOwner, cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            await CleanupConnection(conn, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    // Outermost, so the measurement covers the locks and the connection as well as the
                    // work between them: a check-in that is slow because it waited on a lock is exactly
                    // the check-in an operator is looking for.
                    if (measureCheckin)
                    {
                        Meters.ClusterCheckinCompleted(
                            InstanceName,
                            InstanceId,
                            timeProvider.GetElapsedTime(checkinStarted),
                            checkinFailure);
                    }
                }

                await RaiseNotificationsAfterCommit(committedNotifications, cancellationToken).ConfigureAwait(false);
            }

            // Delay before the next attempt
            await Task.Delay(TransientRetryInterval, timeProvider, cancellationToken).ConfigureAwait(false);
        }

        Throw.InvalidOperationException("CheckIn retry loop exited unexpectedly");
        return default;
    }

    /// <summary>
    /// Get a list of all scheduler instances in the cluster that may have failed.
    /// This includes this scheduler if it is checking in for the first time.
    /// </summary>
    protected async ValueTask<List<SchedulerStateRecord>> FindFailedInstances(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        ClusterStateScan scan = await ScanClusterState(conn, cancellationToken).ConfigureAwait(false);
        return scan.FailedInstances;
    }

    /// <summary>
    /// What one read of the scheduler state table said: the rows themselves, which of them belong to
    /// instances that look failed, and whether this node's own row was there at all.
    /// </summary>
    /// <param name="States">Every row of the table, this node's own included when it has one.</param>
    /// <param name="FailedInstances">The instances this node is prepared to recover.</param>
    /// <param name="SelfFailedOut">
    /// Whether this node's own row was missing on a pass that is not its first — which means a peer
    /// judged this node failed and recovered it. See <see cref="HandleSelfFailedOut" />.
    /// </param>
    private readonly record struct ClusterStateScan(
        List<SchedulerStateRecord> States,
        List<SchedulerStateRecord> FailedInstances,
        bool SelfFailedOut);

    /// <summary>
    /// Reads the scheduler state table once and says everything the check-in path decides from it.
    /// </summary>
    /// <remarks>
    /// <see cref="FindFailedInstances" /> is the part of the answer a subclass asks for; check-in needs
    /// the rest of it, and asking for the rest would otherwise be a second read of the same table on
    /// every check-in of every node.
    /// </remarks>
    private async ValueTask<ClusterStateScan> ScanClusterState(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken)
    {
        try
        {
            List<SchedulerStateRecord> failedInstances = [];
            bool foundThisScheduler = false;

            var states = await Delegate.SelectSchedulerStateRecords(conn, instanceId: null, cancellationToken).ConfigureAwait(false);

            foreach (SchedulerStateRecord record in states)
            {
                // find own record...
                if (record.SchedulerInstanceId == InstanceId)
                {
                    foundThisScheduler = true;
                    if (firstCheckIn)
                    {
                        failedInstances.Add(record);
                    }
                }
                else
                {
                    // find failed instances...
                    if (CalcFailedIfAfter(record) < timeProvider.GetUtcNow())
                    {
                        failedInstances.Add(record);
                    }
                }
            }

            // The first time through, also check for orphaned fired triggers.
            if (firstCheckIn)
            {
                failedInstances.AddRange(await FindOrphanedFailedInstances(conn, states, cancellationToken).ConfigureAwait(false));
            }

            // No row of this node's own, and it has checked in before: a peer decided this node had
            // failed and recovered it. This node's own fired triggers are deliberately not added to the
            // list — the peer already released, rescheduled and deleted them under the trigger-access
            // lock, and recovering them again would schedule a second recovery trigger for work that is
            // already being replayed. HandleSelfFailedOut is what does happen about it.
            bool selfFailedOut = !foundThisScheduler && !firstCheckIn;

            RecordPeerVersions(states, failedInstances);
            RecordLivePeerVersions(states, failedInstances);

            return new ClusterStateScan(states, failedInstances, selfFailedOut);
        }
        catch (Exception e)
        {
            LastCheckin = timeProvider.GetUtcNow();
            Throw.JobPersistenceException("Failure identifying failed instances when checking-in: " + e.Message, e);
            return default;
        }
    }

    /// <summary>
    /// Decides from one read of the state table whether every live peer is a node whose writes a
    /// lock-free firing round can run beside (#4067), and how many there are, which a dialect whose rounds
    /// help only beside another live node goes by (#4117); and says so once each time the answer changes.
    /// </summary>
    /// <param name="states">Every row the scan read.</param>
    /// <param name="failedInstances">The rows the scan judged failed, which are not live.</param>
    private void RecordPeerVersions(List<SchedulerStateRecord> states, List<SchedulerStateRecord> failedInstances)
    {
        Version since = LockFreeRoundsPeerVersion;
        SchedulerStateRecord? older = null;
        int peers = 0;
        foreach (SchedulerStateRecord record in states)
        {
            if (record.SchedulerInstanceId == InstanceId || failedInstances.Contains(record))
            {
                continue;
            }

            peers++;
            if (older is null && !SchedulerNodeVersion.SupportsLockFreeRounds(record.QuartzVersion, since))
            {
                older = record;
            }
        }

        bool needsLivePeer = NeedsLivePeerForLockFreeRounds;
        PeerVerdict previous = CurrentPeerVerdict(needsLivePeer);
        olderPeerLive = older is not null;
        livePeers = peers;
        peersScanned = true;
        PeerVerdict current = CurrentPeerVerdict(needsLivePeer);

        // Once per change, not per check-in.
        if (current == previous)
        {
            return;
        }

        switch (current)
        {
            case PeerVerdict.OlderPeer:
                Logger.OlderPeerKeepsRoundsLocked(older!.SchedulerInstanceId, older.QuartzVersion ?? "none", since);
                break;
            case PeerVerdict.NoLivePeer:
                Logger.NoLivePeerKeepsRoundsLocked(since);
                break;
            default:
                Logger.EveryPeerAllowsLockFreeRounds(peers, since);
                break;
        }
    }

    /// <summary>
    /// The release every live peer has to be for this node's rounds to take no lock: 4.6, or what the
    /// dialect asks for instead — 4.7 on SQL Server, whose 4.6 nodes lock every round (#4117).
    /// </summary>
    private Version LockFreeRoundsPeerVersion => Delegate is StdAdoDelegate dialect ? dialect.LockFreeRoundsSince : SchedulerNodeVersion.LockFreeRoundsSince;

    /// <summary>
    /// Create dummy <see cref="SchedulerStateRecord" /> objects for fired triggers
    /// that have no scheduler state record.  Checkin timestamp and interval are
    /// left as zero on these dummy <see cref="SchedulerStateRecord" /> objects.
    /// </summary>
    /// <param name="conn">The connection and transaction this read runs in.</param>
    /// <param name="schedulerStateRecords">List of all current <see cref="SchedulerStateRecord" />s</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<List<SchedulerStateRecord>> FindOrphanedFailedInstances(
        ConnectionAndTransactionHolder conn,
        List<SchedulerStateRecord> schedulerStateRecords,
        CancellationToken cancellationToken)
    {
        List<SchedulerStateRecord> orphanedInstances = [];

        var names = await Delegate.SelectFiredTriggerInstanceNames(conn, cancellationToken).ConfigureAwait(false);
        if (names.Count > 0)
        {
            var allFiredTriggerInstanceNames = new HashSet<string>(names);
            foreach (SchedulerStateRecord record in schedulerStateRecords)
            {
                allFiredTriggerInstanceNames.Remove(record.SchedulerInstanceId);
            }

            foreach (string name in allFiredTriggerInstanceNames)
            {
                SchedulerStateRecord orphanedInstance = new(name, CheckinTimestamp: default, CheckinInterval: default);
                orphanedInstances.Add(orphanedInstance);

                Logger.OrphanedFiredTriggersFound(orphanedInstance.SchedulerInstanceId);
            }
        }

        return orphanedInstances;
    }

    protected DateTimeOffset CalcFailedIfAfter(SchedulerStateRecord record)
    {
        TimeSpan passed = timeProvider.GetUtcNow() - LastCheckin;
        TimeSpan ts = record.CheckinInterval > passed ? record.CheckinInterval : passed;
        return record.CheckinTimestamp.Add(ts).Add(ClusterCheckinMisfireThreshold);
    }

    protected async ValueTask<List<SchedulerStateRecord>> ClusterCheckIn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        ClusterStateScan scan = await ScanClusterState(conn, cancellationToken).ConfigureAwait(false);

        await RecordCheckIn(conn, cancellationToken).ConfigureAwait(false);

        if (scan.SelfFailedOut)
        {
            HandleSelfFailedOut(scan.States);
        }

        return scan.FailedInstances;
    }

    /// <summary>
    /// Records that this node is alive: the timestamp on its own row, or the row itself when there is
    /// none.
    /// </summary>
    /// <remarks>
    /// The insert is not only the first check-in's business. A node whose row a peer deleted — because
    /// the peer judged it failed — writes it back here, and that is what re-registers the node with the
    /// cluster: until the row is back, every peer reading the table sees a scheduler that does not exist
    /// and no node can be told anything about this one.
    /// </remarks>
    private async ValueTask RecordCheckIn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken)
    {
        try
        {
            DateTimeOffset checkinTime = timeProvider.GetUtcNow();
            if (await Delegate.UpdateSchedulerState(conn, InstanceId, checkinTime, cancellationToken).ConfigureAwait(false) == 0)
            {
                await Delegate.InsertSchedulerState(conn, InstanceId, checkinTime, ClusterCheckinInterval, cancellationToken).ConfigureAwait(false);
            }
            LastCheckin = checkinTime;
        }
        catch (Exception e)
        {
            Throw.JobPersistenceException("Failure updating scheduler state when checking-in: " + e.Message, e);
        }
    }

    /// <summary>
    /// What this node does about having been failed out by a peer: says so, and counts it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The row is already back by the time this runs — <see cref="RecordCheckIn" /> wrote it — so this
    /// node is registered again and its peers can see it. What it must not do is recover its own fired
    /// triggers: the peer that deleted the row did that, and a second pass over the same rows would
    /// replay work that is already being replayed. <see cref="ScanClusterState" /> is where that is
    /// decided, and nothing here recovers anything.
    /// </para>
    /// <para>
    /// Nothing in the schema records who recovered whom, so the peer can only be named when it is the
    /// only other node with a state row — then it is the only node that could have written this one off.
    /// With more than one, the log says it cannot tell, which is more use to an operator than naming a
    /// suspect.
    /// </para>
    /// <para>
    /// The recovery counter is bumped by one against this node's own id. How many fired triggers the
    /// peer took over is not knowable here — the rows are gone, and they were the peer's to count — so
    /// the measurement records that the event happened rather than its size, and the peer's own
    /// measurement carries the real number under the same tag.
    /// </para>
    /// </remarks>
    /// <param name="states">
    /// The rows the scan read. This node's own is not among them, so every one of them is a peer.
    /// </param>
    private void HandleSelfFailedOut(List<SchedulerStateRecord> states)
    {
        Logger.RecoveredByAnotherInstance(InstanceId);

        if (states.Count == 1)
        {
            Logger.SelfFailedOutRecoveredByPeer(InstanceId, states[0].SchedulerInstanceId);
        }
        else
        {
            Logger.SelfFailedOutRecoveringPeerUnknown(InstanceId, states.Count);
        }

        Meters.ClusterSelfRecoveryObserved(InstanceName, InstanceId);
    }

    /// <summary>
    /// Recovers everything the given failed instances left behind.
    /// </summary>
    protected async ValueTask ClusterRecover(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<SchedulerStateRecord> failedInstances,
        CancellationToken cancellationToken = default)
    {
        if (failedInstances.Count == 0)
        {
            return;
        }

        Logger.FailedInstancesDetected(failedInstances.Count);
        try
        {
            foreach (SchedulerStateRecord record in failedInstances)
            {
                await RecoverFailedInstance(conn, record, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            Throw.JobPersistenceException("Failure recovering jobs: " + JsonSerializationException.MessageForCaller(e), e);
        }
    }

    /// <summary>
    /// Everything one failed node's residue needs doing to it, in the order it needs doing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The steps are the sentence recovery is: work out what the rows mean, release what the node had
    /// acquired, unblock what its executions were holding, reschedule what asked to be recovered, delete
    /// its fired-trigger rows, delete the triggers those rows were the last of, and give up its
    /// registration.
    /// </para>
    /// <para>
    /// All of it runs in the caller's transaction under the trigger-access lock, so no other node sees
    /// the state between two steps. That is what lets the first three be grouped by what they do rather
    /// than issued row by row: they touch disjoint rows — a trigger's own state, its job's siblings, and
    /// a trigger that does not exist yet — and a recovery trigger is stored WAITING outright rather than
    /// through the blocked-state check, which is the only thing that would have made it depend on when
    /// the unblocking ran.
    /// </para>
    /// </remarks>
    private async ValueTask RecoverFailedInstance(
        ConnectionAndTransactionHolder conn,
        SchedulerStateRecord record,
        CancellationToken cancellationToken)
    {
        Logger.ScanningFailedInstance(record.SchedulerInstanceId);

        List<FiredTriggerRecord> firedTriggers = await Delegate.SelectFiredTriggerRecords(
            conn,
            new FiredTriggerQuery { InstanceId = record.SchedulerInstanceId },
            cancellationToken).ConfigureAwait(false);

        FailedInstanceResidue residue = PlanRecovery(record, firedTriggers);

        await ReleaseAcquiredTriggers(conn, residue, cancellationToken).ConfigureAwait(false);
        await UnblockInterruptedJobs(conn, residue, cancellationToken).ConfigureAwait(false);
        RecoveryScheduling scheduling = await ScheduleRecoveryTriggers(conn, record, residue, cancellationToken).ConfigureAwait(false);
        await DeleteFiredTriggerRows(conn, record, residue, cancellationToken).ConfigureAwait(false);
        int completeCount = await DeleteTriggersLeftComplete(conn, residue, cancellationToken).ConfigureAwait(false);

        ReportRecovery(record, residue, scheduling, completeCount);

        await ReleaseFailedInstanceRegistration(conn, record, residue, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one failed node's fired-trigger rows and decides what each of them means, without writing
    /// anything: which triggers were merely reserved, which jobs were left blocked behind an execution,
    /// which executions asked to be recovered, and which are held back this pass.
    /// </summary>
    /// <remarks>
    /// A deferral is reported as it is decided, because the row it names is the only place the decision
    /// is visible — nothing downstream knows the row was ever there.
    /// </remarks>
    private FailedInstanceResidue PlanRecovery(SchedulerStateRecord record, List<FiredTriggerRecord> firedTriggers)
    {
        FailedInstanceResidue residue = new(firedTriggers);
        bool canDeferRecovery = CanDeferRecovery(record);

        foreach (FiredTriggerRecord firedTrigger in firedTriggers)
        {
            residue.TriggerKeys.Add(firedTrigger.TriggerKey);

            // For timed-out (non-orphan) instances on first detection, preserve EXECUTING records for
            // DisallowConcurrentExecution jobs. The node may still be alive and running the job. If it
            // truly died, on the second detection (after the grace period) full cleanup is performed.
            if (canDeferRecovery
                && firedTrigger.FireInstanceState == StoredTriggerState.Executing
                && firedTrigger.JobDisallowsConcurrentExecution)
            {
                residue.PreservedFireInstanceIds.Add(firedTrigger.FireInstanceId);
                Logger.RecoveryDeferred(firedTrigger.JobKey, firedTrigger.FireInstanceId, record.SchedulerInstanceId);
                continue;
            }

            // A row in one of the blocked states is a trigger that was waiting behind an execution which
            // is not going to finish, so its job's triggers go back to where they came from.
            if (firedTrigger.FireInstanceState == StoredTriggerState.Blocked)
            {
                residue.JobsToUnblock.Add(firedTrigger.JobKey!);
            }
            else if (firedTrigger.FireInstanceState == StoredTriggerState.PausedBlocked)
            {
                residue.JobsToUnpause.Add(firedTrigger.JobKey!);
            }

            if (firedTrigger.FireInstanceState == StoredTriggerState.Acquired)
            {
                residue.AcquiredTriggerKeys.Add(firedTrigger.TriggerKey);
                residue.AcquiredRowCount++;
            }
            else if (firedTrigger.JobRequestsRecovery)
            {
                residue.Recoverable.Add(firedTrigger);
            }
            else
            {
                residue.OtherRowCount++;
            }

            // And the siblings this execution itself blocked have to be let go, or the job never runs
            // again — paused ones back to paused rather than to waiting.
            if (firedTrigger.JobDisallowsConcurrentExecution)
            {
                residue.JobsToUnblock.Add(firedTrigger.JobKey!);
                residue.JobsToUnpause.Add(firedTrigger.JobKey!);
            }
            else if (firedTrigger.FireInstanceState == StoredTriggerState.Executing)
            {
                // Its own trigger may be held back behind it by an overlap policy, and the completion
                // that would let go of it is not coming.
                residue.TriggersToRelease.Add(firedTrigger.TriggerKey);
            }
        }

        return residue;
    }

    /// <summary>
    /// Whether an <see cref="StoredTriggerState.Executing" /> row of a <see cref="DisallowConcurrentExecutionAttribute" />
    /// job is held back rather than recovered this pass.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On the first detection the node may still be alive, so the record is preserved and given a grace
    /// period. Once that expires — elapsed time past two failure detection cycles — full cleanup is
    /// performed. The decision is derived entirely from database state, so every node of the cluster
    /// makes the same one (#2817).
    /// </para>
    /// <para>
    /// Except for this node's own previous run, which its first check-in recovers: there is no doubt
    /// about whether that one is still alive, and there is no second detection to leave the rows for —
    /// the check-in that follows writes a fresh timestamp over the row every later scan would have judged
    /// by. A deferral here is a fired-trigger row nothing ever settles and, for a job that disallows
    /// concurrent execution, a trigger left <c>BLOCKED</c> behind an execution that ended with the
    /// process (#3759).
    /// </para>
    /// </remarks>
    private bool CanDeferRecovery(SchedulerStateRecord record)
    {
        if (record.SchedulerInstanceId == InstanceId)
        {
            return false;
        }

        bool isOrphanedInstance = record.CheckinInterval == default && record.CheckinTimestamp == default;
        if (isOrphanedInstance)
        {
            // An orphan has no check-in history to grant a grace period from.
            return false;
        }

        TimeSpan elapsed = timeProvider.GetUtcNow() - record.CheckinTimestamp;
        TimeSpan gracePeriod = record.CheckinInterval.Add(record.CheckinInterval).Add(ClusterCheckinMisfireThreshold);
        return elapsed < gracePeriod;
    }

    /// <summary>
    /// Puts back to WAITING every trigger the failed node had reserved and never fired.
    /// </summary>
    private async ValueTask ReleaseAcquiredTriggers(
        ConnectionAndTransactionHolder conn,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        if (residue.AcquiredTriggerKeys.Count == 0)
        {
            return;
        }

        // One UPDATE over the whole key set. The row count it reports is the database's own, and
        // recovery has no use for it: what it releases is what it read.
        await Delegate.UpdateTriggerStatesFromOtherStates(
            conn,
            residue.AcquiredTriggerKeys,
            StoredTriggerState.Waiting,
            [StoredTriggerState.Acquired],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets go of the triggers the failed node's executions were holding.
    /// </summary>
    /// <remarks>
    /// Two statements per job when they travel one row at a time, and the same job over and over when a
    /// node left several rows behind; the job keys are a set and each transition is one batch.
    /// </remarks>
    private async ValueTask UnblockInterruptedJobs(
        ConnectionAndTransactionHolder conn,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        if (residue.JobsToUnblock.Count > 0)
        {
            await Delegate.UpdateTriggerStatesForJobsFromOtherState(
                conn,
                residue.JobsToUnblock,
                StoredTriggerState.Waiting,
                StoredTriggerState.Blocked,
                cancellationToken).ConfigureAwait(false);
        }

        if (residue.JobsToUnpause.Count > 0)
        {
            await Delegate.UpdateTriggerStatesForJobsFromOtherState(
                conn,
                residue.JobsToUnpause,
                StoredTriggerState.Paused,
                StoredTriggerState.PausedBlocked,
                cancellationToken).ConfigureAwait(false);
        }

        // A trigger an overlap policy held back behind one of these executions: the BufferOne firing
        // itself, or the firing a CancelPrevious trigger on another node was waiting for. Nothing else
        // holds a trigger of such a job back, so the whole set goes back in one statement per state; one
        // that was waiting for a firing on a third node as well is decided again when it next comes due.
        if (residue.TriggersToRelease.Count > 0)
        {
            await Delegate.UpdateTriggerStatesFromOtherStates(
                conn,
                residue.TriggersToRelease,
                StoredTriggerState.Waiting,
                [StoredTriggerState.Blocked],
                cancellationToken).ConfigureAwait(false);

            await Delegate.UpdateTriggerStatesFromOtherStates(
                conn,
                residue.TriggersToRelease,
                StoredTriggerState.Paused,
                [StoredTriggerState.PausedBlocked],
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Schedules a replacement firing for each interrupted execution whose job asked for one.
    /// </summary>
    /// <remarks>
    /// Row by row, and it stays that way: each one reads whether its job still exists and what its
    /// trigger's data map holds, and both answers decide whether the next statement is issued at all.
    /// </remarks>
    private async ValueTask<RecoveryScheduling> ScheduleRecoveryTriggers(
        ConnectionAndTransactionHolder conn,
        SchedulerStateRecord record,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        int scheduled = 0;
        int jobsGone = 0;

        foreach (FiredTriggerRecord firedTrigger in residue.Recoverable)
        {
            if (await StoreRecoveryTrigger(conn, firedTrigger, record.SchedulerInstanceId, cancellationToken).ConfigureAwait(false) is not null)
            {
                scheduled++;
            }
            else
            {
                jobsGone++;
            }
        }

        return new RecoveryScheduling(scheduled, jobsGone);
    }

    /// <summary>
    /// Stores the trigger that runs again the execution one fired-trigger row records: once, at the time
    /// the execution was scheduled for, in <see cref="SchedulerConstants.DefaultRecoveryGroup" />, with the
    /// original trigger's data map and the markers that say which firing it stands in for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Shared by cluster recovery and by a firing a shutdown hands back (#4014), so a job reads a
    /// recovery the same way whichever produced it. Any version of Quartz fires the trigger: it is an
    /// ordinary simple trigger, and only its group makes the firing <see cref="IJobExecutionContext.Recovering" />.
    /// </para>
    /// <para>
    /// Built as the recovery a node runs over its own rows at startup builds its trigger: it starts at the
    /// row's occurrence and ignores the misfire policy. The replay's
    /// <see cref="IJobExecutionContext.ScheduledFireTimeUtc" /> is therefore the original's to the tick, as
    /// <see cref="IJobExecutionContext.RecoveringTriggerKey" /> says it is, and however long ago the original
    /// fired, the next acquisition takes the replay: no misfire pass waits for it and no
    /// <see cref="ITriggerListener.TriggerMisfired" /> announces a firing nobody missed. Before 4.8 it started
    /// at the time the execution fired and fired now on a misfire, so a long job's replay was a misfire. Every
    /// version acquires a trigger that ignores the misfire policy whatever its next fire time, as it acquires
    /// startup recovery's. It also keeps the attempt the firing was, read off the fired-trigger row,
    /// and its previous fire time is the occurrence, so a recovery of a retry or a misfire catch-up serves
    /// the occurrence rather than the time that attempt was due, for firings a 4.9 node recorded (#4272).
    /// And it keeps the retry policy of the trigger that fired, read off that trigger's row: a schedule's
    /// own, the one a backfill's slot copied, none for a manual run. Before 4.10 it had none, and answered to
    /// the job type's policy or the scheduler's default, so with neither a failing replay of a retry was
    /// not retried at all.
    /// </para>
    /// <para>
    /// A firing that was itself a recovery already stands in for an earlier one, and its data map says
    /// which: those markers are kept, so a replay of a replay still names the original firing.
    /// </para>
    /// <para>
    /// The trigger keeps the execution group the firing's row carries, so the replay counts against the
    /// same limit (#4081). A firing with no execution group of its own, limited under
    /// <see cref="ExecutionLimitsBuilder.UseTriggerGroupWhenUnset" />, is limited under the group its data
    /// map's <see cref="SchedulerConstants.FailedJobOriginalTriggerGroup" /> names rather than
    /// <see cref="SchedulerConstants.DefaultRecoveryGroup" />: see <c>ExecutionLimits.LimitTriggerGroup</c>
    /// (#4142).
    /// </para>
    /// </remarks>
    /// <param name="conn">The unit of work.</param>
    /// <param name="firedTrigger">The fired-trigger row of the execution to run again.</param>
    /// <param name="failedInstanceId">The node the execution was on, which the trigger's name carries.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// The recovery trigger's key, or <see langword="null" /> when the job has been deleted since, which
    /// leaves nothing to run.
    /// </returns>
    private async ValueTask<TriggerKey?> StoreRecoveryTrigger(
        ConnectionAndTransactionHolder conn,
        FiredTriggerRecord firedTrigger,
        string failedInstanceId,
        CancellationToken cancellationToken)
    {
        JobKey jobKey = firedTrigger.JobKey!;
        if (!await JobExists(conn, jobKey, cancellationToken).ConfigureAwait(false))
        {
            Logger.FailedJobNoLongerExists(jobKey);
            return null;
        }

        // A name no trigger has: the counter is the store's own, and a name taken anyway — by a trigger a
        // run with the same clock reading left behind — is passed over rather than refused, which inside
        // a completion's retry loop would be refused for good.
        TriggerKey recoveryKey = NextRecoveryTriggerKey(failedInstanceId);
        while (await TriggerExists(conn, recoveryKey, cancellationToken).ConfigureAwait(false))
        {
            recoveryKey = NextRecoveryTriggerKey(failedInstanceId);
        }

        TriggerKey triggerKey = firedTrigger.TriggerKey;
        SimpleTriggerImpl recoveryTrigger = new SimpleTriggerImpl(timeProvider)
        {
            Key = recoveryKey,
            StartTimeUtc = firedTrigger.OccurrenceTimestamp ?? firedTrigger.ScheduleTimestamp,
            JobKey = jobKey,
            MisfireInstructionCode = MisfireInstruction.IgnoreMisfirePolicy,
            Priority = firedTrigger.Priority,
            ExecutionGroup = firedTrigger.ExecutionGroup
        };

        JobDataMap jobDataMap = await Delegate.SelectTriggerJobDataMap(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        bool replaysARecovery = triggerKey.Group == SchedulerConstants.DefaultRecoveryGroup
                                && jobDataMap.ContainsKey(SchedulerConstants.FailedJobOriginalTriggerName);
        if (!replaysARecovery)
        {
            jobDataMap[SchedulerConstants.FailedJobOriginalTriggerName] = triggerKey.Name;
            jobDataMap[SchedulerConstants.FailedJobOriginalTriggerGroup] = triggerKey.Group;
            jobDataMap[SchedulerConstants.FailedJobOriginalTriggerFireTime] = Convert.ToString(firedTrigger.FireTimestamp, CultureInfo.InvariantCulture);

            // As the recovery a node runs over its own rows at startup writes it, which cluster recovery
            // used to leave out.
            jobDataMap[SchedulerConstants.FailedJobOriginalTriggerScheduledFireTime] = Convert.ToString(firedTrigger.OccurrenceTimestamp ?? firedTrigger.ScheduleTimestamp, CultureInfo.InvariantCulture);

            // The trigger starts at the occurrence, and the attempt was due at SCHED_TIME: a retry's after
            // its backoff, a catch-up's when its misfire policy moved it. A late start is measured from that.
            RecoveredDueTime.Record(jobDataMap, firedTrigger.ScheduleTimestamp);
        }

        recoveryTrigger.JobDataMap = jobDataMap;

        // The policy of the trigger that fired, so a failing replay is retried as that firing would have
        // been rather than under the job type's or the scheduler's. Only a StdAdoDelegate reads it.
        if (Delegate is StdAdoDelegate stdDelegate)
        {
            recoveryTrigger.RetryPolicy = await stdDelegate.SelectTriggerRetryPolicy(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }

        // A replay stands in for the firing the row records. A retry's fire leaves its previous fire
        // time unset on a fresh trigger, so a retry's replay takes that firing's occurrence for it —
        // without it the replay would report when it fired instead of the occurrence it stands in for
        // (#4272). A plain firing's replay leaves it unset: Triggered sets it when the replay fires,
        // and setting it here would make it the occurrence, the same as its scheduled fire time, which
        // leaves a job working over the two an empty window.
        if (firedTrigger.RetryAttempt > 0)
        {
            recoveryTrigger.PreviousFireTimeUtc = firedTrigger.OccurrenceTimestamp ?? firedTrigger.ScheduleTimestamp;
        }

        // And the firing may itself have been a retry: the row records the attempt it was, so the
        // replay counts it too, without a read of the trigger's row — misfire handling may have
        // zeroed that count since.
        recoveryTrigger.RetryAttempt = firedTrigger.RetryAttempt;

        recoveryTrigger.ComputeFirstFireTimeUtc(null);
        await AddTrigger(
            conn,
            recoveryTrigger,
            job: null,
            replace: false,
            StoredTriggerState.Waiting,
            forceState: false,
            recovering: true,
            continuationParentChecked: false,
            cancellationToken,
            knownToExist: false).ConfigureAwait(false);
        return recoveryKey;
    }

    /// <summary>
    /// The number the next recovery trigger's name ends in, seeded from the clock the first time one is
    /// named, so a restarted node's names stay clear of its last run's.
    /// </summary>
    /// <remarks>
    /// The store's own rather than one recovery pass's: a pass seeded from the clock alone named two
    /// triggers alike whenever the clock had not moved between them (#4014).
    /// </remarks>
    private long nextRecoveryTriggerId;

    /// <summary>
    /// The key of a new recovery trigger for an execution that was on <paramref name="failedInstanceId" />.
    /// </summary>
    private TriggerKey NextRecoveryTriggerKey(string failedInstanceId)
    {
        if (Volatile.Read(ref nextRecoveryTriggerId) == 0)
        {
            Interlocked.CompareExchange(ref nextRecoveryTriggerId, timeProvider.GetTimestamp(), 0);
        }

        long id = Interlocked.Increment(ref nextRecoveryTriggerId) - 1;
        return new TriggerKey($"recover_{failedInstanceId}_{id.ToString(CultureInfo.InvariantCulture)}", SchedulerConstants.DefaultRecoveryGroup);
    }

    /// <summary>
    /// Stores a recovery trigger for a firing the scheduler's shutdown cancelled, as cluster recovery
    /// stores one for a firing whose node died (#4014).
    /// </summary>
    /// <remarks>
    /// Built from this firing's fired-trigger row, which is what cluster recovery reads. A row that is
    /// gone was recovered already, by a peer that judged this node failed while the job ran, or went
    /// with its trigger, unscheduled while the job ran. A recovery trigger would run the job a second
    /// time in the first case and one time too many in the second, so none is stored.
    /// </remarks>
    private async ValueTask HandBackForRecovery(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken)
    {
        List<FiredTriggerRecord> rows = await Delegate.SelectFiredTriggerRecords(
            conn,
            new FiredTriggerQuery { Trigger = trigger.Key },
            cancellationToken).ConfigureAwait(false);

        FiredTriggerRecord? row = null;
        foreach (FiredTriggerRecord candidate in rows)
        {
            if (string.Equals(candidate.FireInstanceId, trigger.FireInstanceId, StringComparison.Ordinal))
            {
                row = candidate;
                break;
            }
        }

        if (row is null)
        {
            Logger.FiringRowGoneBeforeHandBack(trigger.FireInstanceId, trigger.JobKey);
            return;
        }

        if (await StoreRecoveryTrigger(conn, row, InstanceId, cancellationToken).ConfigureAwait(false) is not { } recoveryKey)
        {
            return;
        }

        // What awaits the trigger awaits this occurrence's outcome, and the replay is what will have one.
        // A continuation names its parent and nothing more, so a repeating trigger's next occurrence
        // would otherwise settle it, and deleting a spent one-shot below would park it, or release it on
        // an outcome nobody has had yet. Only a StdAdoDelegate carries the statement; under a delegate of
        // another lineage the continuations stay with the trigger, as before 4.4.
        if (Delegate is StdAdoDelegate stdDelegate)
        {
            await stdDelegate.ReparentAwaitingContinuations(conn, trigger.Key, recoveryKey, cancellationToken).ConfigureAwait(false);
        }

        Logger.FiringHandedBack(trigger.FireInstanceId, trigger.JobKey, recoveryKey);
    }

    /// <summary>
    /// Deletes the failed node's fired-trigger rows, keeping the ones recovery is holding back.
    /// </summary>
    private async ValueTask DeleteFiredTriggerRows(
        ConnectionAndTransactionHolder conn,
        SchedulerStateRecord record,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        if (residue.PreservedFireInstanceIds.Count == 0)
        {
            // With nothing preserved the whole instance goes in one statement.
            await Delegate.DeleteFiredTriggers(
                conn,
                new FiredTriggerQuery { InstanceId = record.SchedulerInstanceId },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        List<string> entryIds = new(residue.FiredTriggers.Count - residue.PreservedFireInstanceIds.Count);
        foreach (FiredTriggerRecord firedTrigger in residue.FiredTriggers)
        {
            if (!residue.PreservedFireInstanceIds.Contains(firedTrigger.FireInstanceId))
            {
                entryIds.Add(firedTrigger.FireInstanceId);
            }
        }

        if (entryIds.Count > 0)
        {
            await Delegate.DeleteFiredTriggers(conn, entryIds, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes the triggers whose last fired-trigger row this pass has just removed and which had
    /// already run to COMPLETE — nothing else is ever going to clean them up.
    /// </summary>
    /// <remarks>
    /// Which of the node's triggers are COMPLETE is one read for the whole set, where it used to be a
    /// state per key: the answer for a node that left nothing complete behind — which is the ordinary
    /// case — costs one round trip rather than one per trigger it was holding. What follows is per
    /// trigger, and stays that way: only the triggers that came back COMPLETE reach it, and each of
    /// them asks a question whose answer decides whether the delete beside it is issued at all.
    /// </remarks>
    private async ValueTask<int> DeleteTriggersLeftComplete(
        ConnectionAndTransactionHolder conn,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        if (residue.TriggerKeys.Count == 0)
        {
            return 0;
        }

        List<TriggerKey> complete = await Delegate.SelectTriggerKeysInState(
            conn,
            residue.TriggerKeys,
            StoredTriggerState.Complete,
            cancellationToken).ConfigureAwait(false);

        int completeCount = 0;

        foreach (TriggerKey triggerKey in complete)
        {
            List<FiredTriggerRecord> firedTriggers = await Delegate.SelectFiredTriggerRecords(
                conn,
                new FiredTriggerQuery { Trigger = triggerKey },
                cancellationToken).ConfigureAwait(false);

            if (firedTriggers.Count == 0
                && await DeleteTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false))
            {
                completeCount++;
            }
        }

        return completeCount;
    }

    /// <summary>
    /// Says what this pass did with one failed node's work, to the measurements and to the log.
    /// </summary>
    private void ReportRecovery(
        SchedulerStateRecord record,
        FailedInstanceResidue residue,
        RecoveryScheduling scheduling,
        int completeCount)
    {
        int otherCount = residue.OtherRowCount + scheduling.JobsGone;

        // Every fired-trigger row this pass acted on: the three counters are the three arms of one
        // branch, so exactly one of them was raised per row that was not deferred, and a deferred row is
        // one this node decided not to recover.
        Meters.ClusterTriggersRecovered(
            InstanceName,
            InstanceId,
            record.SchedulerInstanceId,
            residue.AcquiredRowCount + scheduling.Scheduled + otherCount);

        if (residue.AcquiredRowCount > 0)
        {
            Logger.AcquiredTriggersFreed(residue.AcquiredRowCount);
        }

        if (completeCount > 0)
        {
            Logger.CompleteTriggersDeleted(completeCount);
        }

        if (scheduling.Scheduled > 0)
        {
            Logger.RecoverableJobsScheduled(scheduling.Scheduled);
        }

        if (otherCount > 0)
        {
            Logger.OtherFailedJobsCleanedUp(otherCount);
        }

        if (residue.PreservedFireInstanceIds.Count > 0)
        {
            Logger.ExecutingJobRecoveriesDeferred(residue.PreservedFireInstanceIds.Count);
        }
    }

    /// <summary>
    /// Releases the pins the failed node claimed for itself and deletes its check-in row, which is what
    /// stops the cluster paying to rediscover the same corpse.
    /// </summary>
    private async ValueTask ReleaseFailedInstanceRegistration(
        ConnectionAndTransactionHolder conn,
        SchedulerStateRecord record,
        FailedInstanceResidue residue,
        CancellationToken cancellationToken)
    {
        if (record.SchedulerInstanceId == InstanceId)
        {
            // This node recovering its own previous run on its first check-in. That row is the live
            // registration it is about to check in against, and its pins are its own.
            return;
        }

        if (residue.PreservedFireInstanceIds.Count > 0)
        {
            // Don't delete scheduler state — keep it with the stale timestamp so the instance continues
            // to be detected as failed. As elapsed time grows past the grace period, the next recovery
            // will do full cleanup.
            return;
        }

        int repinned = await DeleteRegistration(conn, record.SchedulerInstanceId, cancellationToken).ConfigureAwait(false);
        if (repinned > 0)
        {
            Logger.AutoPinnedTriggersReleased(repinned, record.SchedulerInstanceId);
        }
    }

    /// <summary>
    /// Takes a node out of the cluster: releases the pins it claimed automatically, then deletes its
    /// scheduler state row. A peer does it for a node it judged failed, and a node does it for itself
    /// as it shuts down.
    /// </summary>
    /// <returns>How many pins were released.</returns>
    private async ValueTask<int> DeleteRegistration(
        ConnectionAndTransactionHolder conn,
        string instanceId,
        CancellationToken cancellationToken)
    {
        // Sticky failover: release only AUTO-CLAIMED pins (explicit pins are left untouched so the
        // original node reclaims them when it returns). Resetting to the "*" sentinel rather than to
        // another node lets any eligible node claim the trigger on its next fire, which correctly
        // respects execution group limits. This must happen before the state row is deleted, and only
        // for a node that is not coming back under that row: one FindFailedInstances convicted, or this
        // node leaving.
        int repinned = await Delegate.RepinTriggersFromDeadNode(
            conn, instanceId, StdAdoConstants.AutoPinSentinel, cancellationToken).ConfigureAwait(false);

        await Delegate.DeleteSchedulerState(conn, instanceId, cancellationToken).ConfigureAwait(false);
        return repinned;
    }

    /// <summary>
    /// Takes this node out of the cluster as it shuts down, as a peer's recovery of it would end, so
    /// that no peer recovers a node that left cleanly (#4374).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before 4.8 a clean shutdown left the row. Each peer then logged event 3503, the line a crash
    /// logs, and ran recovery for a node that had released everything it held.
    /// </para>
    /// <para>
    /// The row stays while the node leaves a fired-trigger row: an execution the shutdown abandoned, a
    /// completion the closed store refused, a reservation the scheduling loop could not give back. A
    /// peer finds those through the row, because the scan for fired triggers with no row runs only at
    /// a node's first check-in, and recovers the node as one that failed. Nothing writes a
    /// fired-trigger row of this node's once its scheduling loop has stopped, so a read that finds none
    /// stays true for the delete in the same transaction.
    /// </para>
    /// <para>
    /// The row stays too while a check-in may still be running, because it would write the row back,
    /// and when the delete fails. Neither stops the shutdown.
    /// </para>
    /// </remarks>
    /// <param name="checkInsEnded">
    /// Whether the check-in loop has ended, as <see cref="ClusterManager.CheckInsEnded" /> says.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal async ValueTask LeaveCluster(bool checkInsEnded, CancellationToken cancellationToken = default)
    {
        // No check-in, so no row of this run's: a window onto another process's cluster, or a store
        // whose start failed. Unless a first check-in is still running past the shutdown's wait, which may
        // yet write it: said as for the loop.
        if (!Clustered || firstCheckIn)
        {
            if (Clustered && !checkInsEnded)
            {
                Logger.SchedulerStateKeptForRunningCheckIn(InstanceId);
            }

            return;
        }

        if (!checkInsEnded)
        {
            Logger.SchedulerStateKeptForRunningCheckIn(InstanceId);
            return;
        }

        // As the check-in does: a transaction of the store's own, never a connection the application enlisted.
        using var suppression = AmbientConnection.Suppress();

        try
        {
            ClusterLeave leave = await ExecuteInLocalTransactionLock(
                SchedulerLock.TriggerAccess,
                conn => LeaveCluster(conn, cancellationToken),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (leave.FiredTriggersLeft > 0)
            {
                Logger.SchedulerStateKeptForFiredTriggers(InstanceId, leave.FiredTriggersLeft);
            }
            else
            {
                Logger.LeftCluster(InstanceId, leave.PinsReleased);
            }
        }
        catch (Exception e)
        {
            Logger.SchedulerStateNotDeleted(InstanceId, e.Message, e);
        }
    }

    /// <summary>
    /// The transaction of <see cref="LeaveCluster(bool, CancellationToken)" />, under the
    /// <c>TRIGGER_ACCESS</c> lock that a peer's recovery of this node holds.
    /// </summary>
    private ValueTask<ClusterLeave> LeaveCluster(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken)
    {
        return Guarded(
            async () =>
            {
                List<FiredTriggerRecord> left = await Delegate.SelectFiredTriggerRecords(
                    conn,
                    new FiredTriggerQuery { InstanceId = InstanceId },
                    cancellationToken).ConfigureAwait(false);

                if (left.Count > 0)
                {
                    return new ClusterLeave(left.Count, PinsReleased: 0);
                }

                int released = await DeleteRegistration(conn, InstanceId, cancellationToken).ConfigureAwait(false);
                return new ClusterLeave(FiredTriggersLeft: 0, released);
            },
            "delete this node's scheduler state");
    }

    /// <summary>
    /// What one failed node's fired-trigger rows turned out to mean, worked out before anything is
    /// written and then acted on a set at a time.
    /// </summary>
    private sealed class FailedInstanceResidue(List<FiredTriggerRecord> firedTriggers)
    {
        /// <summary>Every fired-trigger row the failed node left, in the order they were read.</summary>
        public List<FiredTriggerRecord> FiredTriggers { get; } = firedTriggers;

        /// <summary>Every trigger those rows name, which is the set the COMPLETE sweep looks at.</summary>
        public HashSet<TriggerKey> TriggerKeys { get; } = [];

        /// <summary>The triggers the node had reserved and never fired.</summary>
        public HashSet<TriggerKey> AcquiredTriggerKeys { get; } = [];

        /// <summary>
        /// How many rows those were. Counted separately from the key set, because the meter counts rows
        /// acted on and two rows naming one trigger are still two rows.
        /// </summary>
        public int AcquiredRowCount { get; set; }

        /// <summary>The interrupted executions whose job asks to be recovered.</summary>
        public List<FiredTriggerRecord> Recoverable { get; } = [];

        /// <summary>The jobs whose triggers go back from BLOCKED to WAITING.</summary>
        public HashSet<JobKey> JobsToUnblock { get; } = [];

        /// <summary>The jobs whose triggers go back from PAUSED_BLOCKED to PAUSED.</summary>
        public HashSet<JobKey> JobsToUnpause { get; } = [];

        /// <summary>
        /// The triggers of the interrupted executions of jobs that allow concurrent execution, which an
        /// overlap policy may have held back behind them.
        /// </summary>
        public HashSet<TriggerKey> TriggersToRelease { get; } = [];

        /// <summary>
        /// The rows held back this pass: an execution of a serial job that may still be running on a node
        /// that has only missed a check-in.
        /// </summary>
        public HashSet<string> PreservedFireInstanceIds { get; } = [];

        /// <summary>
        /// Rows that were neither reserved nor recoverable — an interrupted execution of a job that does
        /// not ask to be replayed. Nothing is done with them beyond deleting the row.
        /// </summary>
        public int OtherRowCount { get; set; }
    }

    /// <summary>
    /// What <see cref="ScheduleRecoveryTriggers" /> found: how many replacement firings it scheduled, and
    /// how many it could not because the job had been deleted since.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct RecoveryScheduling(int Scheduled, int JobsGone);

    /// <summary>
    /// What <see cref="LeaveCluster(ConnectionAndTransactionHolder, CancellationToken)" /> found: the
    /// fired-trigger rows that kept this node's row, or, when there were none, how many pins it released.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct ClusterLeave(int FiredTriggersLeft, int PinsReleased);
}
