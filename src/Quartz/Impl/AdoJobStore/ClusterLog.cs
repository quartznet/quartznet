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

using Microsoft.Extensions.Logging;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// Every event clustering logs — check-in, failed-instance detection and recovery — as source-generated
/// methods with a pinned event id.
/// </summary>
/// <remarks>
/// <para>
/// Event ids 3500-3599 belong to this area and are allocated in file order: the cluster region of
/// <see cref="AdoJobStoreBase" /> first, then <see cref="ClusterManager" />.
/// </para>
/// <para>
/// The six counting events (3503, 3507-3511) were <c>LogWarnIfNonZero</c>, which logged at Information
/// when the count was non-zero and Debug when it was not, whatever its name said. They are Warning
/// events now, raised only when the count is non-zero — the level the name always claimed, and the
/// only one of the two branches that ever carried news.
/// </para>
/// <para>
/// An id, once given out, is what an operator filters and alerts on, so it is never reused for a
/// different event and never renumbered; <c>LogEventCatalogTest</c> makes a change to one a reviewed
/// diff.
/// </para>
/// </remarks>
internal static partial class ClusterLog
{
    [LoggerMessage(EventId = 3500, Level = LogLevel.Warning, Message = "Transient exception on attempt {Attempt} of {TotalAttempts} of the cluster check-in, will retry after {RetryInterval}")]
    public static partial void TransientFailureInCheckIn(this ILogger logger, int attempt, int totalAttempts, TimeSpan retryInterval, Exception exception);

    [LoggerMessage(EventId = 3501, Level = LogLevel.Warning, Message = "This scheduler instance ({InstanceId}) is still active but was recovered by another instance in the cluster.  This may cause inconsistent behavior.")]
    public static partial void RecoveredByAnotherInstance(this ILogger logger, string instanceId);

    [LoggerMessage(EventId = 3502, Level = LogLevel.Warning, Message = "Found orphaned fired triggers for instance: {SchedulerInstanceId}")]
    public static partial void OrphanedFiredTriggersFound(this ILogger logger, string schedulerInstanceId);

    [LoggerMessage(EventId = 3503, Level = LogLevel.Warning, Message = "ClusterManager: detected {Count} failed or restarted instances.")]
    public static partial void FailedInstancesDetected(this ILogger logger, int count);

    [LoggerMessage(EventId = 3504, Level = LogLevel.Information, Message = "ClusterManager: Scanning for instance {SchedulerInstanceId}'s failed in-progress jobs.")]
    public static partial void ScanningFailedInstance(this ILogger logger, string schedulerInstanceId);

    [LoggerMessage(EventId = 3505, Level = LogLevel.Information, Message = "ClusterManager: Deferring recovery of [DisallowConcurrentExecution] job {JobKey} (fired trigger {FireInstanceId}) — may still be executing on instance {SchedulerInstanceId}.")]
    public static partial void RecoveryDeferred(this ILogger logger, JobKey? jobKey, string fireInstanceId, string schedulerInstanceId);

    [LoggerMessage(EventId = 3506, Level = LogLevel.Warning, Message = "ClusterManager: failed job {JobKey} no longer exists, cannot schedule recovery.")]
    public static partial void FailedJobNoLongerExists(this ILogger logger, JobKey? jobKey);

    [LoggerMessage(EventId = 3507, Level = LogLevel.Warning, Message = "ClusterManager: ......Freed {Count} acquired trigger(s).")]
    public static partial void AcquiredTriggersFreed(this ILogger logger, int count);

    [LoggerMessage(EventId = 3508, Level = LogLevel.Warning, Message = "ClusterManager: ......Deleted {Count} complete trigger(s).")]
    public static partial void CompleteTriggersDeleted(this ILogger logger, int count);

    [LoggerMessage(EventId = 3509, Level = LogLevel.Warning, Message = "ClusterManager: ......Scheduled {Count} recoverable job(s) for recovery.")]
    public static partial void RecoverableJobsScheduled(this ILogger logger, int count);

    [LoggerMessage(EventId = 3510, Level = LogLevel.Warning, Message = "ClusterManager: ......Cleaned-up {Count} other failed job(s).")]
    public static partial void OtherFailedJobsCleanedUp(this ILogger logger, int count);

    [LoggerMessage(EventId = 3511, Level = LogLevel.Warning, Message = "ClusterManager: ......Deferred recovery of {Count} executing [DisallowConcurrentExecution] job(s).")]
    public static partial void ExecutingJobRecoveriesDeferred(this ILogger logger, int count);

    [LoggerMessage(EventId = 3512, Level = LogLevel.Information, Message = "ClusterManager: Released {Count} auto-pinned trigger(s) from dead node '{InstanceId}' for re-acquisition.")]
    public static partial void AutoPinnedTriggersReleased(this ILogger logger, int count, string instanceId);

    [LoggerMessage(EventId = 3513, Level = LogLevel.Debug, Message = "Check-in complete.")]
    public static partial void CheckInComplete(this ILogger logger);

    [LoggerMessage(EventId = 3514, Level = LogLevel.Error, Message = "Error managing cluster: {ExceptionMessage}")]
    public static partial void ClusterManagementFailed(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3515, Level = LogLevel.Warning, Message = "Scheduler instance ({InstanceId}) was failed out by instance {RecoveringInstanceId}, the only other instance with a scheduler state row and so the only one that could have. Its own row has been written back; the work that instance recovered is not recovered again here.")]
    public static partial void SelfFailedOutRecoveredByPeer(this ILogger logger, string instanceId, string recoveringInstanceId);

    [LoggerMessage(EventId = 3516, Level = LogLevel.Warning, Message = "Scheduler instance ({InstanceId}) was failed out by another instance, which cannot be identified: {OtherInstanceCount} other instances have scheduler state rows and no row records which of them recovered this one. Its own row has been written back; the work that instance recovered is not recovered again here.")]
    public static partial void SelfFailedOutRecoveringPeerUnknown(this ILogger logger, string instanceId, int otherInstanceCount);

    // Information, once per transition: a rolling upgrade reads the two of these as "the old nodes are
    // still here" and "the last one has gone" (#4067).
    [LoggerMessage(EventId = 3517, Level = LogLevel.Information, Message = "Firing rounds take TRIGGER_ACCESS while node {InstanceId} (Quartz {QuartzVersion}) is live: a round of work that allows concurrent execution takes no lock only once every live node is {LockFreeRoundsSince} or later")]
    public static partial void OlderPeerKeepsRoundsLocked(this ILogger logger, string instanceId, string quartzVersion, Version lockFreeRoundsSince);

    [LoggerMessage(EventId = 3518, Level = LogLevel.Information, Message = "Every live node ({PeerCount} beside this one) is Quartz {LockFreeRoundsSince} or later: a firing round of work that allows concurrent execution takes no TRIGGER_ACCESS lock")]
    public static partial void EveryPeerAllowsLockFreeRounds(this ILogger logger, int peerCount, Version lockFreeRoundsSince);

    // Information, once per transition, beside 3517 and 3518: a SQL Server node alone in its cluster keeps
    // 4.5's rounds, which are the faster ones with no other node to contend with (#4117).
    [LoggerMessage(EventId = 3521, Level = LogLevel.Information, Message = "Firing rounds take TRIGGER_ACCESS while no other live node is in the cluster: on SQL Server a round takes no lock only beside another live node of Quartz {LockFreeRoundsSince} or later")]
    public static partial void NoLivePeerKeepsRoundsLocked(this ILogger logger, Version lockFreeRoundsSince);

    // An interrupt asked of a firing another node runs (#4071): recorded on its row, and acted on by that
    // node after its next check-in.
    [LoggerMessage(EventId = 3519, Level = LogLevel.Information, Message = "Interrupt of fire instance {FireInstanceId} requested of node {SchedulerInstanceId}, which cancels the job's token after its next check-in")]
    public static partial void InterruptRequestRecorded(this ILogger logger, string fireInstanceId, string schedulerInstanceId);

    // Once per node: a 4.5 node never reads the column, so every request for its firings goes unanswered.
    [LoggerMessage(EventId = 3520, Level = LogLevel.Warning, Message = "Interrupt requests for firings on node {SchedulerInstanceId} (Quartz {QuartzVersion}) are recorded but never answered: a node reads them from Quartz {InterruptRequestsSince}. Interrupt its firings through that node, or upgrade it")]
    public static partial void InterruptRequestsUndeliverable(this ILogger logger, string schedulerInstanceId, string quartzVersion, Version interruptRequestsSince);

    // What a clustered node's shutdown did with its scheduler state row (#4374): one of these four per
    // shutdown of a node that checked in. A peer logs 3503 later for a node that kept its row.
    [LoggerMessage(EventId = 3522, Level = LogLevel.Information, Message = "This scheduler instance ({InstanceId}) left the cluster: its scheduler state row is deleted, so no peer recovers it, and {ReleasedPinCount} auto-pinned trigger(s) are released")]
    public static partial void LeftCluster(this ILogger logger, string instanceId, int releasedPinCount);

    [LoggerMessage(EventId = 3523, Level = LogLevel.Information, Message = "This scheduler instance ({InstanceId}) keeps its scheduler state row at shutdown: it leaves {FiredTriggerCount} fired trigger(s), which a peer recovers once the row lapses")]
    public static partial void SchedulerStateKeptForFiredTriggers(this ILogger logger, string instanceId, int firedTriggerCount);

    [LoggerMessage(EventId = 3524, Level = LogLevel.Information, Message = "This scheduler instance ({InstanceId}) keeps its scheduler state row at shutdown: its check-in loop had not ended when the shutdown stopped waiting for it, and a check-in could write the row back. A peer recovers the instance once the row lapses")]
    public static partial void SchedulerStateKeptForRunningCheckIn(this ILogger logger, string instanceId);

    [LoggerMessage(EventId = 3525, Level = LogLevel.Warning, Message = "This scheduler instance ({InstanceId}) could not delete its scheduler state row at shutdown, so a peer recovers the instance once the row lapses: {ExceptionMessage}")]
    public static partial void SchedulerStateNotDeleted(this ILogger logger, string instanceId, string exceptionMessage, Exception exception);

    // A store that is not clustered over a scheduler name a clustered node checks in under (#4582). The start
    // waits for proof (3526), then refuses (3527) or goes on (3528); a running store says so once per node
    // (3529). Only an advancing check-in is proof: a recent row is a node that may have just stopped.
    [LoggerMessage(EventId = 3526, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' is not clustered, and found recent check-in rows under its name from {InstanceIds}. It waits until {Deadline} for one of them to check in again before it recovers this name's firings: a check-in refuses the start, none lets it go on")]
    public static partial void WaitingForRecentCheckIns(this ILogger logger, string schedulerName, string instanceIds, DateTimeOffset deadline);

    [LoggerMessage(EventId = 3527, Level = LogLevel.Error, Message = "Scheduler '{SchedulerName}' is not clustered, and node {InstanceId} checked in under that name at {CheckinTime} while this scheduler was starting. The start is refused: its recovery would reset that node's acquired triggers and delete its in-flight firings. Give every process over this store the same clustering settings, give this scheduler a name of its own, or make an admin process a cluster observer with UseClusterObserver()")]
    public static partial void UnclusteredStartRefused(this ILogger logger, string schedulerName, string instanceId, DateTimeOffset checkinTime);

    [LoggerMessage(EventId = 3528, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' is not clustered, and none of the recent check-in rows under its name from {InstanceIds} advanced within its node's check-in interval and the misfire threshold, the time a cluster gives a node before it judges it failed. It takes them for nodes that stopped, and starts. Event 3529 follows if one of them checks in again")]
    public static partial void StartingAfterCheckInsLapsed(this ILogger logger, string schedulerName, string instanceIds);

    [LoggerMessage(EventId = 3529, Level = LogLevel.Error, Message = "Node {InstanceId} checks in under '{SchedulerName}' (last at {CheckinTime}) while this scheduler runs that name unclustered. The two fire one schedule without a shared lock, a clustered node's first check-in recovers this scheduler's firings as orphaned, and this scheduler's next start resets that node's. Give every process over this store the same clustering settings, or give each scheduler a name of its own")]
    public static partial void ClusteredNodeBesideUnclusteredScheduler(this ILogger logger, string instanceId, string schedulerName, DateTimeOffset checkinTime);

    [LoggerMessage(EventId = 3530, Level = LogLevel.Debug, Message = "Scheduler '{SchedulerName}' could not read the check-in rows under its name to look for a clustered node, and goes on without: {ExceptionMessage}")]
    public static partial void CheckInsUnreadable(this ILogger logger, string schedulerName, string exceptionMessage, Exception exception);

    // A cluster observer whose scheduler name has nothing in the database (#4582): a misspelt name reads an
    // empty schedule and schedules what no node runs, and nothing else says so.
    [LoggerMessage(EventId = 3531, Level = LogLevel.Warning, Message = "Cluster observer '{SchedulerName}' finds no check-in row, trigger or job under its scheduler name, and the database holds {SchedulerNames}. An observer reads and writes only the rows under its own name, so it shows an empty schedule and what it schedules runs nowhere. Give it the scheduler name of the nodes it watches")]
    public static partial void ObservedSchedulerNameAbsent(this ILogger logger, string schedulerName, string schedulerNames);

    [LoggerMessage(EventId = 3532, Level = LogLevel.Debug, Message = "Cluster observer '{SchedulerName}' could not list the scheduler names in its database to check its own, and goes on without: {ExceptionMessage}")]
    public static partial void SchedulerNamesUnreadable(this ILogger logger, string schedulerName, string exceptionMessage, Exception exception);

    // Beside 3528, for a wait that never got to look: a start must not say it saw no check-in when it read none.
    [LoggerMessage(EventId = 3533, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' is not clustered, found recent check-in rows under its name from {InstanceIds}, and could not read them again while it waited until {Deadline}. It starts without knowing whether one of them is a live clustered node: event 3530 says why the reads failed, and event 3529 follows if one of them checks in")]
    public static partial void StartingWithoutReadingCheckIns(this ILogger logger, string schedulerName, string instanceIds, DateTimeOffset deadline);

    // A started node that could not check in fires nothing until it has: once when the wait begins, after the
    // 3514 that says why, and once when it ends.
    [LoggerMessage(EventId = 3534, Level = LogLevel.Warning, Message = "The first check-in of this scheduler instance ({InstanceId}) failed, so it fires nothing until one succeeds: its first check-in recovers every firing under its id, and a peer's recovers the firings of an instance that has not checked in. Event 3514 says why it failed, and event 3535 follows once one succeeds")]
    public static partial void FiringAwaitsFirstCheckIn(this ILogger logger, string instanceId);

    [LoggerMessage(EventId = 3535, Level = LogLevel.Information, Message = "This scheduler instance ({InstanceId}) has checked in for the first time since it started, and fires from now on")]
    public static partial void FirstCheckInSucceeded(this ILogger logger, string instanceId);
}
