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

using Quartz.Extensibility;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// Every event the ADO.NET job store logs outside clustering, misfire handling and lock handling, as
/// source-generated methods with a pinned event id.
/// </summary>
/// <remarks>
/// <para>
/// Event ids 3000-3499 belong to this area and are allocated in file order: the store itself
/// (3000-3099), <c>AdoUtil</c> (3100-3109), the connection holder (3110-3129), the two store flavours
/// (3130-3149) and the driver delegate (3150-3179). Clustering is 3500-3599 in <see cref="ClusterLog" />,
/// misfire handling 3600-3699 in <see cref="MisfireLog" />, and lock handling 3700-3799 in
/// <see cref="LockHandlerLog" />.
/// </para>
/// <para>
/// An id, once given out, is what an operator filters and alerts on, so it is never reused for a
/// different event and never renumbered; <c>LogEventCatalogTest</c> makes a change to one a reviewed
/// diff.
/// </para>
/// </remarks>
internal static partial class AdoJobStoreLog
{
    [LoggerMessage(EventId = 3000, Level = LogLevel.Information, Message = "Detected SQLite usage, changing to use SqliteLockHandler for in-memory locking")]
    public static partial void SqliteLockHandlerSubstituted(this ILogger logger);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "With SQLite we need to set AcquireTriggersWithinLock to true, changing")]
    public static partial void SqliteAcquireTriggersWithinLockForced(this ILogger logger);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Information, Message = "Detected usage of SQLiteDelegate - forcing transaction isolation level to 'Serializable'")]
    public static partial void SqliteSerializableIsolationForced(this ILogger logger);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Information, Message = "With SQLite all operations must be serialized, setting LockAllOperations to true")]
    public static partial void SqliteLockAllOperationsForced(this ILogger logger);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Warning, Message = "The configured transaction isolation level applies only to connections the job store opens itself: an operation running on a connection enlisted by the application uses that transaction's isolation level instead.")]
    public static partial void IsolationLevelIgnoredForEnlistedTransactions(this ILogger logger);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Information, Message = "Detected usage of SqlServerDelegate - defaulting 'selectWithLockSQL' to '{DefaultLockSql}'.")]
    public static partial void SqlServerLockSqlDefaulted(this ILogger logger, string defaultLockSql);

    [LoggerMessage(EventId = 3006, Level = LogLevel.Information, Message = "Using db table-based data access locking (synchronization) via {LockHandlerType}.")]
    public static partial void UsingDatabaseLocking(this ILogger logger, string lockHandlerType);

    [LoggerMessage(EventId = 3007, Level = LogLevel.Information, Message = "Using thread monitor-based data access locking (synchronization) via {LockHandlerType}.")]
    public static partial void UsingMonitorLocking(this ILogger logger, string lockHandlerType);

    [LoggerMessage(EventId = 3008, Level = LogLevel.Warning, Message = "A row-lock statement is configured, but SQLite serializes callers in process rather than by locking a row, so the statement is ignored.")]
    public static partial void RowLockStatementIgnoredBySqlite(this ILogger logger);

    [LoggerMessage(EventId = 3009, Level = LogLevel.Warning, Message = "A row-lock statement is configured, but lock handler {LockHandlerType} was supplied rather than built by the job store, so the statement is ignored. Pass it to the handler's constructor, or remove the lock handler and let the store choose one.")]
    public static partial void RowLockStatementIgnoredBySuppliedHandler(this ILogger logger, string lockHandlerType);

    [LoggerMessage(EventId = 3010, Level = LogLevel.Warning, Message = "Accepting enlisted transactions with SQLite, which has one write lock for the whole database: a transaction the application enlists holds it until the application completes that transaction. Every other scheduler operation waits for it, and an attempt that waits longer than the driver allows fails with 'database is locked'. Keep enlisted transactions short, or use a database that supports row locking.")]
    public static partial void EnlistedTransactionsWithSqlite(this ILogger logger);

    [LoggerMessage(EventId = 3011, Level = LogLevel.Warning, Message = "Accepting enlisted transactions with lock handler {LockHandlerType}, which does not lock in the database. Its locks are released before the application commits its transaction, so concurrent callers can act on scheduling data that is not visible to them yet.")]
    public static partial void EnlistedTransactionsWithInProcessLocking(this ILogger logger, string lockHandlerType);

    [LoggerMessage(EventId = 3012, Level = LogLevel.Warning, Message = "Detected usage of SqlServerDelegate and UpdateRowLockHandler, removing 'quartz.jobStore.lockHandler.type' would allow more efficient SQL Server specific (UPDLOCK,ROWLOCK) row access")]
    public static partial void SqlServerCouldUseRowLocking(this ILogger logger);

    [LoggerMessage(EventId = 3013, Level = LogLevel.Warning, Message = "Detected usage of SQL Server provider without SqlServerDelegate, SqlServerDelegate would provide better performance")]
    public static partial void SqlServerProviderWithoutSqlServerDelegate(this ILogger logger);

    [LoggerMessage(EventId = 3014, Level = LogLevel.Information, Message = "Successfully validated presence of {SchemaObjectCount} schema objects")]
    public static partial void SchemaValidated(this ILogger logger, int schemaObjectCount);

    [LoggerMessage(EventId = 3039, Level = LogLevel.Information, Message = "Created the schema objects missing under table prefix '{TablePrefix}'")]
    public static partial void SchemaCreated(this ILogger logger, string tablePrefix);

    // Debug, and a different line: the common case is a restart, or a node joining a cluster whose
    // schema is already there. Announcing a creation that did not happen is what made "Created the
    // schema objects missing" appear at every start of every node.
    [LoggerMessage(EventId = 3156, Level = LogLevel.Debug, Message = "Schema under table prefix '{TablePrefix}' is complete with {SchemaObjectCount} objects, so nothing was created")]
    public static partial void SchemaAlreadyComplete(this ILogger logger, string tablePrefix, int schemaObjectCount);

    // Debug: on a cluster starting together this is every node but one, every time, and it is not a
    // problem -- the schema is there and the store is about to validate it.
    [LoggerMessage(EventId = 3040, Level = LogLevel.Debug, Message = "Schema creation under table prefix '{TablePrefix}' failed, but the schema validates, so another node created it first")]
    public static partial void SchemaCreatedByAnotherNode(this ILogger logger, string tablePrefix, Exception exception);

    // Debug: on a cluster starting together this is the ordinary way round a race, and the attempt
    // after it usually succeeds. It is here so that a few seconds spent converging is visible rather
    // than being a stall nobody can account for.
    [LoggerMessage(EventId = 3041, Level = LogLevel.Debug, Message = "Schema creation under table prefix '{TablePrefix}' failed on attempt {Attempt} of {Attempts} and the schema does not validate yet, retrying")]
    public static partial void SchemaCreationRetrying(this ILogger logger, string tablePrefix, int attempt, int attempts, Exception exception);

    [LoggerMessage(EventId = 3015, Level = LogLevel.Error, Message = "Failure occurred during job recovery: {ExceptionMessage}")]
    public static partial void JobRecoveryFailed(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3016, Level = LogLevel.Warning, Message = "Database connection Shutdown unsuccessful.")]
    public static partial void DatabaseShutdownFailed(this ILogger logger, Exception exception);

    // Warning rather than Error: whatever the handler failed to release is leaked for the life of the
    // process, which an operator wants to know about, but the scheduler is down either way.
    [LoggerMessage(EventId = 3042, Level = LogLevel.Warning, Message = "Lock handler {LockHandlerType} failed to shut down, so whatever it opened is still open.")]
    public static partial void LockHandlerShutdownFailed(this ILogger logger, string lockHandlerType, Exception exception);

    [LoggerMessage(EventId = 3017, Level = LogLevel.Error, Message = "Error returning lock: {ExceptionMessage}")]
    public static partial void LockReleaseFailed(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3018, Level = LogLevel.Information, Message = "Freed {Count} triggers from 'acquired' / 'blocked' state.")]
    public static partial void TriggersFreedFromAcquiredOrBlocked(this ILogger logger, int count);

    [LoggerMessage(EventId = 3019, Level = LogLevel.Information, Message = "Recovering {Count} jobs that were in-progress at the time of the last shut-down.")]
    public static partial void RecoveringInProgressJobs(this ILogger logger, int count);

    [LoggerMessage(EventId = 3020, Level = LogLevel.Information, Message = "Recovery complete.")]
    public static partial void RecoveryComplete(this ILogger logger);

    [LoggerMessage(EventId = 3021, Level = LogLevel.Information, Message = "Removed {Count} 'complete' triggers.")]
    public static partial void CompleteTriggersRemoved(this ILogger logger, int count);

    [LoggerMessage(EventId = 3022, Level = LogLevel.Information, Message = "Removed {Count} stale fired job entries.")]
    public static partial void StaleFiredJobEntriesRemoved(this ILogger logger, int count);

    [LoggerMessage(EventId = 3023, Level = LogLevel.Error, Message = "Error recovering stale acquired trigger '{TriggerKey}'")]
    public static partial void StaleAcquiredTriggerRecoveryFailed(this ILogger logger, TriggerKey triggerKey, Exception exception);

    [LoggerMessage(EventId = 3024, Level = LogLevel.Information, Message = "Recovered {RecoveredCount} trigger(s) stuck in ACQUIRED state (stale threshold: {StaleThreshold})")]
    public static partial void StaleAcquiredTriggersRecovered(this ILogger logger, int recoveredCount, TimeSpan staleThreshold);

    [LoggerMessage(EventId = 3025, Level = LogLevel.Information, Message = "Trigger {TriggerKey} reset from ERROR state to: {NewState}")]
    public static partial void TriggerResetFromError(this ILogger logger, TriggerKey triggerKey, StoredTriggerState newState);

    [LoggerMessage(EventId = 3026, Level = LogLevel.Error, Message = "Error retrieving job, setting trigger state to ERROR.")]
    public static partial void JobRetrievalFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3027, Level = LogLevel.Error, Message = "Unable to set trigger state to ERROR.")]
    public static partial void TriggerErrorStateUpdateFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3028, Level = LogLevel.Warning, Message = "Trigger {TriggerKey} returned null on nextFireTime and yet still exists in DB!")]
    public static partial void TriggerHasNoNextFireTime(this ILogger logger, TriggerKey triggerKey);

    [LoggerMessage(EventId = 3029, Level = LogLevel.Error, Message = "Caught job persistence exception: {ExceptionMessage}")]
    public static partial void JobPersistenceExceptionCaught(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3030, Level = LogLevel.Error, Message = "Caught exception: {ExceptionMessage}")]
    public static partial void ExceptionCaught(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3031, Level = LogLevel.Information, Message = "Not firing trigger {TriggerKey} for [DisallowConcurrentExecution] job {JobKey} - already executing on another node.")]
    public static partial void ConcurrentExecutionDeclined(this ILogger logger, TriggerKey triggerKey, JobKey jobKey);

    [LoggerMessage(EventId = 3032, Level = LogLevel.Warning, Message = "Trigger {TriggerKey} references calendar '{CalendarName}', which does not exist - the fire was skipped and the trigger will not run until the calendar is added or the reference is cleared.")]
    public static partial void TriggerReferencesMissingCalendar(this ILogger logger, TriggerKey triggerKey, string calendarName);

    [LoggerMessage(EventId = 3033, Level = LogLevel.Information, Message = "Trigger {Trigger} set to ERROR state.")]
    public static partial void TriggerSetToError(this ILogger logger, TriggerKey trigger);

    [LoggerMessage(EventId = 3034, Level = LogLevel.Information, Message = "All triggers of Job {Job} set to ERROR state.")]
    public static partial void JobTriggersSetToError(this ILogger logger, JobKey job);

    [LoggerMessage(EventId = 3035, Level = LogLevel.Information, Message = "ConnectionAndTransactionHolder passed to RollbackConnection was null, ignoring")]
    public static partial void RollbackWithoutConnectionHolder(this ILogger logger);

    [LoggerMessage(EventId = 3036, Level = LogLevel.Debug, Message = "ConnectionAndTransactionHolder passed to CommitConnection was null, ignoring")]
    public static partial void CommitWithoutConnectionHolder(this ILogger logger);

    [LoggerMessage(EventId = 3037, Level = LogLevel.Error, Message = "RetryExecuteInLocalTransactionLock: RuntimeException {ExceptionMessage}")]
    public static partial void RetryInLocalTransactionLockFailed(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3038, Level = LogLevel.Warning, Message = "Transient exception on attempt {Attempt} of {TotalAttempts} in ExecuteInLocalTransactionLock, will retry after {RetryInterval}")]
    public static partial void TransientFailureInLocalTransactionLock(this ILogger logger, int attempt, int totalAttempts, TimeSpan retryInterval, Exception exception);

    [LoggerMessage(EventId = 3043, Level = LogLevel.Information, Message = "Firing of trigger {TriggerKey} due at {ScheduledFireTimeUtc} skipped: an earlier firing of it is still running, and its overlap policy is Skip")]
    public static partial void OverlappingFiringSkipped(this ILogger logger, TriggerKey triggerKey, DateTimeOffset? scheduledFireTimeUtc);

    [LoggerMessage(EventId = 3044, Level = LogLevel.Information, Message = "Firing of trigger {TriggerKey} held until its running firing on {SchedulerInstanceId} ends: CancelPrevious cannot interrupt a firing on a node that is not known to read interrupt requests, which a node does from Quartz 4.6")]
    public static partial void OverlappingFiringHeld(this ILogger logger, TriggerKey triggerKey, string schedulerInstanceId);

    [LoggerMessage(EventId = 3045, Level = LogLevel.Debug, Message = "Completion of trigger {TriggerKey} found continuations awaiting it; running it again under TRIGGER_ACCESS")]
    public static partial void CompletionEscalatedToLock(this ILogger logger, TriggerKey triggerKey);

    [LoggerMessage(EventId = 3046, Level = LogLevel.Warning, Message = "Completion of trigger {TriggerKey} failed without TRIGGER_ACCESS; running it again under the lock")]
    public static partial void CompletionWithoutLockFailed(this ILogger logger, TriggerKey triggerKey, Exception exception);

    [LoggerMessage(EventId = 3047, Level = LogLevel.Information, Message = "Settled {Count} continuation(s) awaiting a trigger that no longer exists: {Released} released, {Parked} parked in ERROR")]
    public static partial void StrandedContinuationsSettled(this ILogger logger, int count, int released, int parked);

    [LoggerMessage(EventId = 3048, Level = LogLevel.Information, Message = "Using configured lock handler {LockHandlerType} for data access locking (synchronization).")]
    public static partial void UsingConfiguredLockHandler(this ILogger logger, string lockHandlerType);

    [LoggerMessage(EventId = 3049, Level = LogLevel.Warning, Message = "Fire of trigger {TriggerKey} failed; the batch of {BatchSize} trigger(s) is rolled back and fired again without it, {Remaining} trigger(s) left")]
    public static partial void FireBatchRolledBack(this ILogger logger, TriggerKey triggerKey, int batchSize, int remaining);

    [LoggerMessage(EventId = 3050, Level = LogLevel.Error, Message = "Trigger {TriggerKey} failed to fire {Failures} times in a row and is stored ERROR; ResetTriggerFromErrorState returns it once the cause is fixed")]
    public static partial void FailingTriggerParkedInError(this ILogger logger, TriggerKey triggerKey, int failures);

    [LoggerMessage(EventId = 3051, Level = LogLevel.Warning, Message = "The fires of an acquisition round, written as one batch, failed; the round is rolled back and its triggers fired one at a time to find the one that failed")]
    public static partial void RoundBatchWriteFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3052, Level = LogLevel.Warning, Message = "A batch of trigger claims did not report which of them took; the round is rolled back and its triggers claimed one at a time")]
    public static partial void RoundBatchClaimUnknown(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3053, Level = LogLevel.Error, Message = "Work the store does after a committed operation failed; the operation stands, and the rest of that work is done")]
    public static partial void WorkAfterCommitFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3054, Level = LogLevel.Information, Message = "Firing {FireInstanceId} of job {JobKey} was cancelled by the scheduler's shutdown and is handed back for recovery as trigger {RecoveryTriggerKey}")]
    public static partial void FiringHandedBack(this ILogger logger, string? fireInstanceId, JobKey jobKey, TriggerKey recoveryTriggerKey);

    [LoggerMessage(EventId = 3055, Level = LogLevel.Information, Message = "Firing {FireInstanceId} of job {JobKey} was cancelled by the scheduler's shutdown and is not handed back: its fired-trigger row is gone, because a peer recovered it or its trigger was unscheduled while it ran")]
    public static partial void FiringRowGoneBeforeHandBack(this ILogger logger, string? fireInstanceId, JobKey jobKey);

    [LoggerMessage(EventId = 3056, Level = LogLevel.Information, Message = "Lock-free firing rounds are {State}: {Detail}")]
    public static partial void LockFreeFiringRounds(this ILogger logger, string state, string detail);

    // Debug: a schedule whose serial job is first in the candidate order escalates once per episode, and
    // the hysteresis keeps the rounds after it locked without a line each.
    [LoggerMessage(EventId = 3057, Level = LogLevel.Debug, Message = "Firing round takes TRIGGER_ACCESS before its first write: {Reason} ({TriggerKey})")]
    public static partial void RoundEscalatedToLock(this ILogger logger, string reason, TriggerKey? triggerKey);

    // Warning: a definition replaced in the few milliseconds between a round's read and its claim is rare,
    // and worth seeing — a job turned serial, or a trigger given a policy or moved to a group this node does
    // not serve, while it was firing.
    [LoggerMessage(EventId = 3058, Level = LogLevel.Warning, Message = "Firing round rolled back and run again under TRIGGER_ACCESS: the job, overlap policy or execution group of trigger {TriggerKey} changed between the candidate read and the claim")]
    public static partial void RoundRolledBackForLock(this ILogger logger, TriggerKey? triggerKey);

    // Debug, once per episode: nodes racing for the same backlog is ordinary, and the rounds that follow
    // carry the reason on the acquisition instruments without a line each (#4067).
    [LoggerMessage(EventId = 3060, Level = LogLevel.Debug, Message = "Firing rounds take TRIGGER_ACCESS until the backlog clears: a round without it lost {ClaimsLost} claims to another node")]
    public static partial void RoundsLockedForContention(this ILogger logger, int claimsLost);

    // Warning, as 3058 is: a job turned serial or a trigger given a lock-decided policy or schedule in the
    // moment between a SQL Server round's claim and its fire is rare, and worth seeing (#4117).
    [LoggerMessage(EventId = 3062, Level = LogLevel.Warning, Message = "Firing round claimed without TRIGGER_ACCESS hands its due triggers to the scheduler, which fires them under the lock: the job, overlap policy or schedule of trigger {TriggerKey} changed between the claim and the fire")]
    public static partial void RoundFireHandedToLock(this ILogger logger, TriggerKey? triggerKey);

    // Warning: the claims stand, and the scheduler fires the triggers under the lock, whose own failure
    // handling then says what it finds (#4117).
    [LoggerMessage(EventId = 3063, Level = LogLevel.Warning, Message = "The fire of a firing round claimed without TRIGGER_ACCESS failed; the scheduler fires its due triggers under the lock")]
    public static partial void RoundFireWithoutLockFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3064, Level = LogLevel.Error, Message = "Trigger {TriggerKey}'s stored row cannot be read back into a trigger and is stored ERROR, so the other triggers go on firing; ResetTriggerFromErrorState returns it once its row is fixed")]
    public static partial void UnreadableTriggerParkedInError(this ILogger logger, TriggerKey triggerKey, Exception exception);

    // Warning, once per store: the map loads and the job fires, but two processes disagree on the setting,
    // and the one that reads strings where the other wrote numbers is the only one that can tell (#4582).
    [LoggerMessage(EventId = 3065, Level = LogLevel.Warning, Message = "A job data map read as strings (StoreJobDataAsStrings, quartz.jobStore.useProperties) holds entry '{Key}' as a number or a boolean, which only a process with the setting off writes; it is read as its string. Every process over one store has to agree on the setting. Said once")]
    public static partial void JobDataReadAsStrings(this ILogger logger, string key);

    // Debug: the ordinary outcome of an edit racing a firing round that takes no lock (#4067). The edit is
    // applied to the row as the fire left it, which is the serialised order.
    [LoggerMessage(EventId = 3059, Level = LogLevel.Debug, Message = "Edit of trigger {TriggerKey} is applied again: a firing moved the row between the edit's read and its write")]
    public static partial void TriggerEditReapplied(this ILogger logger, TriggerKey triggerKey);

    [LoggerMessage(EventId = 3061, Level = LogLevel.Error, Message = "Next fire time of trigger {TriggerKey}, which measures from completion, could not be computed; it is let go with the fire time its firing left on it")]
    public static partial void FixedDelayFireTimeFailed(this ILogger logger, TriggerKey triggerKey, Exception exception);

    [LoggerMessage(EventId = 3100, Level = LogLevel.Debug, Message = "Prepared SQL: {Sql}")]
    public static partial void SqlPrepared(this ILogger logger, string sql);

    [LoggerMessage(EventId = 3110, Level = LogLevel.Error, Message = "Unexpected exception closing Connection.  This is often due to a Connection being returned after or during shutdown.")]
    public static partial void ConnectionCloseFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3111, Level = LogLevel.Debug, Message = "Exception disposing connection or transaction. This is often due to a connection being returned after or during shutdown.")]
    public static partial void ConnectionDisposeFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3112, Level = LogLevel.Debug, Message = "Rollback skipped - transaction is no longer connected, database will have aborted it")]
    public static partial void RollbackSkippedTransactionDisconnected(this ILogger logger);

    [LoggerMessage(EventId = 3113, Level = LogLevel.Debug, Message = "Rollback failed due to transient error")]
    public static partial void RollbackFailedTransiently(this ILogger logger);

    [LoggerMessage(EventId = 3114, Level = LogLevel.Error, Message = "Couldn't rollback ADO.NET connection. {ExceptionMessage}")]
    public static partial void RollbackFailed(this ILogger logger, string exceptionMessage, Exception exception);

    [LoggerMessage(EventId = 3130, Level = LogLevel.Information, Message = "ExternalTransactionJobStore initialized.")]
    public static partial void ExternalTransactionStoreInitialized(this ILogger logger);

    [LoggerMessage(EventId = 3131, Level = LogLevel.Warning, Message = "Database connection shutdown unsuccessful.")]
    public static partial void ExternalTransactionStoreShutdownFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3140, Level = LogLevel.Information, Message = "LocalTransactionJobStore initialized.")]
    public static partial void LocalTransactionStoreInitialized(this ILogger logger);

    [LoggerMessage(EventId = 3150, Level = LogLevel.Warning, Message = "Couldn't find calendar with name '{CalendarName}'")]
    public static partial void CalendarNotFound(this ILogger logger, string calendarName);

    [LoggerMessage(EventId = 3151, Level = LogLevel.Debug, Message = "Deleting job: {JobKey}")]
    public static partial void JobDeleting(this ILogger logger, JobKey jobKey);

    [LoggerMessage(EventId = 3152, Level = LogLevel.Debug, Message = "No job for trigger '{TriggerKey}'")]
    public static partial void NoJobForTrigger(this ILogger logger, TriggerKey triggerKey);

    [LoggerMessage(EventId = 3153, Level = LogLevel.Debug, Message = "Adding TriggerPersistenceDelegate of type: {Type}")]
    public static partial void TriggerPersistenceDelegateAdded(this ILogger logger, Type type);

    [LoggerMessage(EventId = 3154, Level = LogLevel.Warning, Message = "Misfired trigger '{TriggerKey}' has no {TriggerType} row and is skipped")]
    public static partial void MisfiredTriggerHasNoTypeRow(this ILogger logger, TriggerKey triggerKey, string triggerType);

    [LoggerMessage(EventId = 3155, Level = LogLevel.Warning, Message = "Batched statement execution failed, retrying {StatementCount} statement(s) individually")]
    public static partial void BatchedStatementExecutionFailed(this ILogger logger, int statementCount, Exception exception);

    [LoggerMessage(EventId = 3160, Level = LogLevel.Warning, Message = "Could not record execution history for scheduler '{SchedulerName}'. The firing itself is unaffected; only the history row is lost.")]
    public static partial void ExecutionHistoryWriteFailed(this ILogger logger, string schedulerName, Exception exception);

    [LoggerMessage(EventId = 3161, Level = LogLevel.Warning, Message = "The execution history retention sweep failed. Rows past their bounds stay until the next sweep.")]
    public static partial void ExecutionHistorySweepFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3162, Level = LogLevel.Debug, Message = "Execution history sweep removed {RowCount} row(s) for scheduler '{SchedulerName}'")]
    public static partial void ExecutionHistorySwept(this ILogger logger, string schedulerName, int rowCount);

    [LoggerMessage(EventId = 3163, Level = LogLevel.Debug, Message = "Execution history sweep for scheduler '{SchedulerName}' is left to node '{InstanceId}', the live node with the lowest instance id")]
    public static partial void ExecutionHistorySweepDeferred(this ILogger logger, string schedulerName, string instanceId);

    [LoggerMessage(EventId = 3164, Level = LogLevel.Warning, Message = "Could not write {RowCount} buffered execution history row(s) for scheduler '{SchedulerName}'. The firings are unaffected; those rows and their jobs' status changes are lost.")]
    public static partial void ExecutionHistoryWriteBehindFailed(this ILogger logger, string schedulerName, int rowCount, Exception exception);
}
