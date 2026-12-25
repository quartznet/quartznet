---
title: Log Events
---

# Log Events

Every message Quartz.NET writes carries a **stable event id**. An id is what an operator filters, alerts
and dashboards on: a message can be reworded and a template can gain a placeholder, but the id that came
before goes on meaning the same event. This page is every id that ships, so a line in your log can be
looked up rather than guessed at.

Ids are allocated in ranges, one set per package, so two Quartz packages loaded into the same process
never disagree about what an id means:

| Range | Package | Area |
|---|---|---|
| 1000–1999 | `Quartz` | scheduler core |
| 2000–2999 | `Quartz` | in-memory store |
| 3000–3499 | `Quartz` | ADO.NET store |
| 3500–3599 | `Quartz` | clustering |
| 3600–3699 | `Quartz` | misfire handling |
| 3700–3799 | `Quartz` | lock handlers |
| 4000–4999 | `Quartz` | configuration, dependency injection and hosting |
| 5000–5999 | `Quartz` | serialization, type loading, triggers, calendars and utilities |
| 6000–6999 | `Quartz.Plugins` | plugins |
| 7000–7999 | `Quartz.Jobs` | jobs |
| 8000–8999 | `Quartz.Extensions.Redis` | Redis |
| 9000–9099 | `Quartz.AspNetCore` | the HTTP API |
| 9100–9199 | `Quartz.Dashboard` | the dashboard |
| 9200–9299 | `Quartz.HttpClient` | the HTTP client |
| 10000–10099 | `Quartz.Weasel` | Weasel schema management, for every dialect package |

Quartz logs through `Microsoft.Extensions.Logging` and writes nothing above `Error`, so a
`LogLevel.Critical` in your log is never Quartz's. Under a host it uses whatever the application already
configured; a standalone scheduler is told where to log with `LogProvider.SetLogProvider(loggerFactory)` —
see [Observability](packages/opentelemetry-integration.md#logging).

::: tip Filtering by id
`ILoggerFactory`'s own filters select by category and level, not by id, so filtering on an id is the
logging provider's job — Serilog's `EventId.Id` property, an OpenTelemetry log processor, or a query in
whatever collects the logs. The categories are the declaring types, which is why the table below names
each event's source as well.
:::

## Every event

Generated from the snapshots the log catalogue tests keep, so this table cannot drift from what the
packages emit. Adding an event, renumbering one or rewording a message is a reviewed diff in
`src/*/Verify/LogEventCatalogTest_*.verified.txt`, and `dotnet fallout DocsLogEvents` brings this page
along.

A `{Placeholder}` in a template is a structured-logging property, and its name is the property name a
structured sink records — which is what makes matching on the *shape* of a message reliable where
matching on its text is not.

<!-- logEvents -->

| Id | Level | Package | Message template |
|---|---|---|---|
| 1000 | Information | `Quartz` | `"JobFactory set to: {Value}"` |
| 1001 | Information | `Quartz` | `"Quartz Scheduler created"` |
| 1002 | Information | `Quartz` | `"Scheduler {SchedulerIdentifier} started."` |
| 1003 | Error | `Quartz` | `"Unable to start scheduler after startup delay."` |
| 1004 | Information | `Quartz` | `"Scheduler {SchedulerIdentifier} paused."` |
| 1005 | Information | `Quartz` | `"Scheduler {SchedulerIdentifier} shutting down."` |
| 1006 | Warning | `Quartz` | `"Scheduler {SchedulerIdentifier} gave up waiting for its running jobs, which are still executing. Their job store updates may not complete, and the store is about to be shut down under them."` |
| 1007 | Information | `Quartz` | `"Scheduler {SchedulerIdentifier} Shutdown complete."` |
| 1008 | Error | `Quartz` | `"Error while notifying SchedulerListener of error"` |
| 1009 | Error | `Quartz` | `"  Original error (for notification) was: {Message}"` |
| 1010 | Error | `Quartz` | `"Error while notifying SchedulerListener of unscheduled job. Trigger={TriggerKey}"` |
| 1011 | Error | `Quartz` | `"Error while notifying SchedulerListener of paused group: {Group}"` |
| 1012 | Error | `Quartz` | `"Error while notifying SchedulerListener of trigger in error state. Trigger={TriggerKey}"` |
| 1013 | Error | `Quartz` | `"Error while notifying SchedulerListener of job triggers in error state. Job={JobKey}"` |
| 1014 | Error | `Quartz` | `"Error while notifying SchedulerListener of paused trigger. Trigger={TriggerKey}"` |
| 1015 | Error | `Quartz` | `"Error while notifying SchedulerListener of resumed trigger. Trigger={TriggerKey}"` |
| 1016 | Error | `Quartz` | `"Error while notifying SchedulerListener of paused job. Job={JobKey}"` |
| 1017 | Error | `Quartz` | `"Error while notifying SchedulerListener of resumed job: {JobKey}"` |
| 1018 | Error | `Quartz` | `"Error while notifying SchedulerListener of resumed group: {Group}"` |
| 1019 | Error | `Quartz` | `"Error while notifying SchedulerListener of {Action}"` |
| 1020 | Warning | `Quartz` | `"Scheduler {SchedulerIdentifier} is shutting down with {ExecutingJobCount} job(s) still executing, and is not waiting for them. Pass waitForJobsToComplete: true (or set QuartzHostedServiceOptions.WaitForJobsToComplete) to let them finish; ShutdownJobInterruption is {ShutdownJobInterruption}, which decides whether they are asked to stop rather than simply abandoned."` |
| 1021 | Warning | `Quartz` | `"Something is subscribed to the DiagnosticListener named '{DiagnosticListenerName}', which Quartz 3.x published on and 4.x does not. Nothing will arrive there. 4.x emits spans on ActivitySource("{ActivitySourceName}") and metrics on Meter("{MeterName}") -- subscribe with AddSource(QuartzInstrumentation.ActivitySourceName) and AddMeter(QuartzInstrumentation.MeterName), and drop OpenTelemetry.Instrumentation.Quartz, which emits nothing here."` |
| 1030 | Debug | `Quartz` | `"Batch acquisition of {TriggerCount} triggers"` |
| 1031 | Error | `Quartz` | `"quartzSchedulerThreadLoop: RuntimeException {Message}"` |
| 1032 | Error | `Quartz` | `"DbException while firing trigger {Trigger}"` |
| 1033 | Debug | `Quartz` | `"ThreadPool.TryRun() returned false due to scheduler shutdown, completing trigger"` |
| 1034 | Error | `Quartz` | `"ThreadPool.TryRun() returned false"` |
| 1035 | Error | `Quartz` | `"Runtime error occurred in main trigger firing loop."` |
| 1036 | Error | `Quartz` | `"Error releasing acquired trigger '{TriggerKey}' {Context}"` |
| 1037 | Information | `Quartz` | `"Interrupting fire instance {FireInstanceId} of trigger {TriggerKey}: a new firing of it is starting, and its overlap policy is CancelPrevious"` |
| 1038 | Warning | `Quartz` | `"Could not interrupt fire instance {FireInstanceId} of trigger {TriggerKey} for its CancelPrevious overlap policy; it runs on beside the new firing"` |
| 1039 | Information | `Quartz` | `"Interrupting fire instance {FireInstanceId} of job {JobKey}: another node asked for it through the job store"` |
| 1040 | Warning | `Quartz` | `"Could not read the interrupt requests of this node's firings; they are read again after the next check-in"` |
| 1050 | Debug | `Quartz` | `"Calling Execute on job {JobKey}"` |
| 1051 | Information | `Quartz` | `"Job {JobDetailKey} was cancelled"` |
| 1052 | Error | `Quartz` | `"Job {JobDetailKey} threw a JobExecutionException: "` |
| 1053 | Error | `Quartz` | `"Job {JobDetailKey} threw an unhandled Exception: "` |
| 1054 | Debug | `Quartz` | `"Trigger instruction : {InstructionCode}"` |
| 1055 | Debug | `Quartz` | `"Rescheduling trigger to reexecute"` |
| 1056 | Information | `Quartz` | `"Job of trigger {TriggerKey} failed; retry {Attempt} of {MaxAttempts} scheduled for {RetryTimeUtc}"` |
| 1057 | Information | `Quartz` | `"Job of trigger {TriggerKey} failed after {Attempt} of {MaxAttempts} retries; the occurrence is over and the trigger keeps its ordinary schedule"` |
| 1058 | Warning | `Quartz` | `"Could not record the progress of fire instance {FireInstanceId} of job {JobKey}; the job carries on"` |
| 1059 | Warning | `Quartz` | `"The metrics job {JobKey} reported were not recorded: as JSON they come to more than {MaxLength} characters"` |
| 1060 | Warning | `Quartz` | `"The metrics job {JobKey} reported were not recorded: writing metric {MetricName} threw"` |
| 1061 | Warning | `Quartz` | `"Job listener {ListenerName} threw while hearing the progress of fire instance {FireInstanceId} of job {JobKey}; the job carries on"` |
| 1062 | Debug | `Quartz` | `"Job of trigger {TriggerKey} failed after {Attempt} of {MaxAttempts} retries under an inherited retry policy, and the next retry had no room before the trigger's next occurrence or end; the trigger keeps its ordinary schedule"` |
| 1063 | Warning | `Quartz` | `"The items job {JobKey} reported were not recorded: reading them threw"` |
| 1070 | Information | `Quartz` | `"Initialized Scheduler Signaller of type: {Type}"` |
| 1071 | Error | `Quartz` | `"Error notifying listeners of trigger misfire."` |
| 1072 | Error | `Quartz` | `"Error notifying listeners of a skipped trigger firing."` |
| 1080 | Error | `Quartz` | `"{Message} (scheduler: {SchedulerName})"` |
| 1081 | Error | `Quartz` | `"{Message} (scheduler: {SchedulerName}, trigger: {TriggerKey}, job: {JobKey}, fire instance: {FireInstanceId})"` |
| 1090 | Warning | `Quartz` | `"Job {JobKey} exceeded the {Budget} it was allowed; interrupting fire instance {FireInstanceId}"` |
| 1091 | Debug | `Quartz` | `"Job {JobKey} finished before the interrupt its timeout asked for reached fire instance {FireInstanceId}"` |
| 1092 | Error | `Quartz` | `"Interrupting timed out job {JobKey}, fire instance {FireInstanceId}, failed"` |
| 1093 | Information | `Quartz` | `"Scheduler {SchedulerIdentifier} {Verb} execution groups {Groups}{ClusterNote}"` |
| 1094 | Warning | `Quartz` | `"Job {JobKey}, fired by trigger {TriggerKey}, carries a job timeout of {Budget}, but this scheduler has no timeout middleware to enforce it: call AddJobTimeout() when configuring the scheduler. Said once; every firing that carries a job timeout runs unbounded until then"` |
| 1095 | Warning | `Quartz` | `"Job {JobKey}, fired by trigger {TriggerKey}, carries '{Value}' as its job timeout, which is not a TimeSpan of zero or more in "c" form; the firing is bounded as if it carried none. Set it with WithJobTimeout"` |
| 2000 | Information | `Quartz` | `"RAMJobStore initialized."` |
| 2001 | Warning | `Quartz` | `"Skipping trigger {TriggerKey}: its job {JobKey} no longer exists"` |
| 2002 | Warning | `Quartz` | `"Trigger {TriggerKey} references calendar '{CalendarName}', which does not exist - the fire was skipped and the trigger will not run until the calendar is added or the reference is cleared."` |
| 2003 | Debug | `Quartz` | `"Deleting trigger"` |
| 2004 | Debug | `Quartz` | `"Deleting cancelled - trigger still active"` |
| 2005 | Information | `Quartz` | `"Trigger {TriggerKey} set to ERROR state."` |
| 2006 | Information | `Quartz` | `"All triggers of Job {JobKey} set to ERROR state."` |
| 2007 | Information | `Quartz` | `"Firing of trigger {TriggerKey} due at {ScheduledFireTimeUtc} skipped: an earlier firing of it is still running, and its overlap policy is Skip"` |
| 2008 | Error | `Quartz` | `"Fire of trigger {TriggerKey} failed; the rest of the batch fires without it"` |
| 2009 | Error | `Quartz` | `"Trigger {TriggerKey} failed to fire {Failures} times in a row and is set to ERROR state; ResetTriggerFromErrorState returns it once the cause is fixed"` |
| 2010 | Error | `Quartz` | `"Misfire handling of trigger {TriggerKey} failed; the trigger is left as it was, to be handled again, and the rest goes on without it"` |
| 2011 | Error | `Quartz` | `"Next fire time of trigger {TriggerKey}, which measures from completion, could not be computed; it is let go with the fire time its firing left on it"` |
| 3000 | Information | `Quartz` | `"Detected SQLite usage, changing to use SqliteLockHandler for in-memory locking"` |
| 3001 | Information | `Quartz` | `"With SQLite we need to set AcquireTriggersWithinLock to true, changing"` |
| 3002 | Information | `Quartz` | `"Detected usage of SQLiteDelegate - forcing transaction isolation level to 'Serializable'"` |
| 3003 | Information | `Quartz` | `"With SQLite all operations must be serialized, setting LockAllOperations to true"` |
| 3004 | Warning | `Quartz` | `"The configured transaction isolation level applies only to connections the job store opens itself: an operation running on a connection enlisted by the application uses that transaction's isolation level instead."` |
| 3005 | Information | `Quartz` | `"Detected usage of SqlServerDelegate - defaulting 'selectWithLockSQL' to '{DefaultLockSql}'."` |
| 3006 | Information | `Quartz` | `"Using db table-based data access locking (synchronization) via {LockHandlerType}."` |
| 3007 | Information | `Quartz` | `"Using thread monitor-based data access locking (synchronization) via {LockHandlerType}."` |
| 3008 | Warning | `Quartz` | `"A row-lock statement is configured, but SQLite serializes callers in process rather than by locking a row, so the statement is ignored."` |
| 3009 | Warning | `Quartz` | `"A row-lock statement is configured, but lock handler {LockHandlerType} was supplied rather than built by the job store, so the statement is ignored. Pass it to the handler's constructor, or remove the lock handler and let the store choose one."` |
| 3010 | Warning | `Quartz` | `"Accepting enlisted transactions with SQLite, which has one write lock for the whole database: a transaction the application enlists holds it until the application completes that transaction. Every other scheduler operation waits for it, and an attempt that waits longer than the driver allows fails with 'database is locked'. Keep enlisted transactions short, or use a database that supports row locking."` |
| 3011 | Warning | `Quartz` | `"Accepting enlisted transactions with lock handler {LockHandlerType}, which does not lock in the database. Its locks are released before the application commits its transaction, so concurrent callers can act on scheduling data that is not visible to them yet."` |
| 3012 | Warning | `Quartz` | `"Detected usage of SqlServerDelegate and UpdateRowLockHandler, removing 'quartz.jobStore.lockHandler.type' would allow more efficient SQL Server specific (UPDLOCK,ROWLOCK) row access"` |
| 3013 | Warning | `Quartz` | `"Detected usage of SQL Server provider without SqlServerDelegate, SqlServerDelegate would provide better performance"` |
| 3014 | Information | `Quartz` | `"Successfully validated presence of {SchemaObjectCount} schema objects"` |
| 3015 | Error | `Quartz` | `"Failure occurred during job recovery: {ExceptionMessage}"` |
| 3016 | Warning | `Quartz` | `"Database connection Shutdown unsuccessful."` |
| 3017 | Error | `Quartz` | `"Error returning lock: {ExceptionMessage}"` |
| 3018 | Information | `Quartz` | `"Freed {Count} triggers from 'acquired' / 'blocked' state."` |
| 3019 | Information | `Quartz` | `"Recovering {Count} jobs that were in-progress at the time of the last shut-down."` |
| 3020 | Information | `Quartz` | `"Recovery complete."` |
| 3021 | Information | `Quartz` | `"Removed {Count} 'complete' triggers."` |
| 3022 | Information | `Quartz` | `"Removed {Count} stale fired job entries."` |
| 3023 | Error | `Quartz` | `"Error recovering stale acquired trigger '{TriggerKey}'"` |
| 3024 | Information | `Quartz` | `"Recovered {RecoveredCount} trigger(s) stuck in ACQUIRED state (stale threshold: {StaleThreshold})"` |
| 3025 | Information | `Quartz` | `"Trigger {TriggerKey} reset from ERROR state to: {NewState}"` |
| 3026 | Error | `Quartz` | `"Error retrieving job, setting trigger state to ERROR."` |
| 3027 | Error | `Quartz` | `"Unable to set trigger state to ERROR."` |
| 3028 | Warning | `Quartz` | `"Trigger {TriggerKey} returned null on nextFireTime and yet still exists in DB!"` |
| 3029 | Error | `Quartz` | `"Caught job persistence exception: {ExceptionMessage}"` |
| 3030 | Error | `Quartz` | `"Caught exception: {ExceptionMessage}"` |
| 3031 | Information | `Quartz` | `"Not firing trigger {TriggerKey} for [DisallowConcurrentExecution] job {JobKey} - already executing on another node."` |
| 3032 | Warning | `Quartz` | `"Trigger {TriggerKey} references calendar '{CalendarName}', which does not exist - the fire was skipped and the trigger will not run until the calendar is added or the reference is cleared."` |
| 3033 | Information | `Quartz` | `"Trigger {Trigger} set to ERROR state."` |
| 3034 | Information | `Quartz` | `"All triggers of Job {Job} set to ERROR state."` |
| 3035 | Information | `Quartz` | `"ConnectionAndTransactionHolder passed to RollbackConnection was null, ignoring"` |
| 3036 | Debug | `Quartz` | `"ConnectionAndTransactionHolder passed to CommitConnection was null, ignoring"` |
| 3037 | Error | `Quartz` | `"RetryExecuteInLocalTransactionLock: RuntimeException {ExceptionMessage}"` |
| 3038 | Warning | `Quartz` | `"Transient exception on attempt {Attempt} of {TotalAttempts} in ExecuteInLocalTransactionLock, will retry after {RetryInterval}"` |
| 3039 | Information | `Quartz` | `"Created the schema objects missing under table prefix '{TablePrefix}'"` |
| 3040 | Debug | `Quartz` | `"Schema creation under table prefix '{TablePrefix}' failed, but the schema validates, so another node created it first"` |
| 3041 | Debug | `Quartz` | `"Schema creation under table prefix '{TablePrefix}' failed on attempt {Attempt} of {Attempts} and the schema does not validate yet, retrying"` |
| 3042 | Warning | `Quartz` | `"Lock handler {LockHandlerType} failed to shut down, so whatever it opened is still open."` |
| 3043 | Information | `Quartz` | `"Firing of trigger {TriggerKey} due at {ScheduledFireTimeUtc} skipped: an earlier firing of it is still running, and its overlap policy is Skip"` |
| 3044 | Information | `Quartz` | `"Firing of trigger {TriggerKey} held until its running firing on {SchedulerInstanceId} ends: CancelPrevious cannot interrupt a firing on a node that is not known to read interrupt requests, which a node does from Quartz 4.6"` |
| 3045 | Debug | `Quartz` | `"Completion of trigger {TriggerKey} found continuations awaiting it; running it again under TRIGGER_ACCESS"` |
| 3046 | Warning | `Quartz` | `"Completion of trigger {TriggerKey} failed without TRIGGER_ACCESS; running it again under the lock"` |
| 3047 | Information | `Quartz` | `"Settled {Count} continuation(s) awaiting a trigger that no longer exists: {Released} released, {Parked} parked in ERROR"` |
| 3048 | Information | `Quartz` | `"Using configured lock handler {LockHandlerType} for data access locking (synchronization)."` |
| 3049 | Warning | `Quartz` | `"Fire of trigger {TriggerKey} failed; the batch of {BatchSize} trigger(s) is rolled back and fired again without it, {Remaining} trigger(s) left"` |
| 3050 | Error | `Quartz` | `"Trigger {TriggerKey} failed to fire {Failures} times in a row and is stored ERROR; ResetTriggerFromErrorState returns it once the cause is fixed"` |
| 3051 | Warning | `Quartz` | `"The fires of an acquisition round, written as one batch, failed; the round is rolled back and its triggers fired one at a time to find the one that failed"` |
| 3052 | Warning | `Quartz` | `"A batch of trigger claims did not report which of them took; the round is rolled back and its triggers claimed one at a time"` |
| 3053 | Error | `Quartz` | `"Work the store does after a committed operation failed; the operation stands, and the rest of that work is done"` |
| 3054 | Information | `Quartz` | `"Firing {FireInstanceId} of job {JobKey} was cancelled by the scheduler's shutdown and is handed back for recovery as trigger {RecoveryTriggerKey}"` |
| 3055 | Information | `Quartz` | `"Firing {FireInstanceId} of job {JobKey} was cancelled by the scheduler's shutdown and is not handed back: its fired-trigger row is gone, because a peer recovered it or its trigger was unscheduled while it ran"` |
| 3056 | Information | `Quartz` | `"Lock-free firing rounds are {State}: {Detail}"` |
| 3057 | Debug | `Quartz` | `"Firing round takes TRIGGER_ACCESS before its first write: {Reason} ({TriggerKey})"` |
| 3058 | Warning | `Quartz` | `"Firing round rolled back and run again under TRIGGER_ACCESS: the job, overlap policy or execution group of trigger {TriggerKey} changed between the candidate read and the claim"` |
| 3059 | Debug | `Quartz` | `"Edit of trigger {TriggerKey} is applied again: a firing moved the row between the edit's read and its write"` |
| 3060 | Debug | `Quartz` | `"Firing rounds take TRIGGER_ACCESS until the backlog clears: a round without it lost {ClaimsLost} claims to another node"` |
| 3061 | Error | `Quartz` | `"Next fire time of trigger {TriggerKey}, which measures from completion, could not be computed; it is let go with the fire time its firing left on it"` |
| 3062 | Warning | `Quartz` | `"Firing round claimed without TRIGGER_ACCESS hands its due triggers to the scheduler, which fires them under the lock: the job, overlap policy or schedule of trigger {TriggerKey} changed between the claim and the fire"` |
| 3063 | Warning | `Quartz` | `"The fire of a firing round claimed without TRIGGER_ACCESS failed; the scheduler fires its due triggers under the lock"` |
| 3064 | Error | `Quartz` | `"Trigger {TriggerKey}'s stored row cannot be read back into a trigger and is stored ERROR, so the other triggers go on firing; ResetTriggerFromErrorState returns it once its row is fixed"` |
| 3065 | Warning | `Quartz` | `"A job data map read as strings (StoreJobDataAsStrings, quartz.jobStore.useProperties) holds entry '{Key}' as a number or a boolean, which only a process with the setting off writes; it is read as its string. Every process over one store has to agree on the setting. Said once"` |
| 3100 | Debug | `Quartz` | `"Prepared SQL: {Sql}"` |
| 3110 | Error | `Quartz` | `"Unexpected exception closing Connection.  This is often due to a Connection being returned after or during shutdown."` |
| 3111 | Debug | `Quartz` | `"Exception disposing connection or transaction. This is often due to a connection being returned after or during shutdown."` |
| 3112 | Debug | `Quartz` | `"Rollback skipped - transaction is no longer connected, database will have aborted it"` |
| 3113 | Debug | `Quartz` | `"Rollback failed due to transient error"` |
| 3114 | Error | `Quartz` | `"Couldn't rollback ADO.NET connection. {ExceptionMessage}"` |
| 3130 | Information | `Quartz` | `"ExternalTransactionJobStore initialized."` |
| 3131 | Warning | `Quartz` | `"Database connection shutdown unsuccessful."` |
| 3140 | Information | `Quartz` | `"LocalTransactionJobStore initialized."` |
| 3150 | Warning | `Quartz` | `"Couldn't find calendar with name '{CalendarName}'"` |
| 3151 | Debug | `Quartz` | `"Deleting job: {JobKey}"` |
| 3152 | Debug | `Quartz` | `"No job for trigger '{TriggerKey}'"` |
| 3153 | Debug | `Quartz` | `"Adding TriggerPersistenceDelegate of type: {Type}"` |
| 3154 | Warning | `Quartz` | `"Misfired trigger '{TriggerKey}' has no {TriggerType} row and is skipped"` |
| 3155 | Warning | `Quartz` | `"Batched statement execution failed, retrying {StatementCount} statement(s) individually"` |
| 3156 | Debug | `Quartz` | `"Schema under table prefix '{TablePrefix}' is complete with {SchemaObjectCount} objects, so nothing was created"` |
| 3160 | Warning | `Quartz` | `"Could not record execution history for scheduler '{SchedulerName}'. The firing itself is unaffected; only the history row is lost."` |
| 3161 | Warning | `Quartz` | `"The execution history retention sweep failed. Rows past their bounds stay until the next sweep."` |
| 3162 | Debug | `Quartz` | `"Execution history sweep removed {RowCount} row(s) for scheduler '{SchedulerName}'"` |
| 3163 | Debug | `Quartz` | `"Execution history sweep for scheduler '{SchedulerName}' is left to node '{InstanceId}', the live node with the lowest instance id"` |
| 3164 | Warning | `Quartz` | `"Could not write {RowCount} buffered execution history row(s) for scheduler '{SchedulerName}'. The firings are unaffected; those rows and their jobs' status changes are lost."` |
| 3500 | Warning | `Quartz` | `"Transient exception on attempt {Attempt} of {TotalAttempts} of the cluster check-in, will retry after {RetryInterval}"` |
| 3501 | Warning | `Quartz` | `"This scheduler instance ({InstanceId}) is still active but was recovered by another instance in the cluster.  This may cause inconsistent behavior."` |
| 3502 | Warning | `Quartz` | `"Found orphaned fired triggers for instance: {SchedulerInstanceId}"` |
| 3503 | Warning | `Quartz` | `"ClusterManager: detected {Count} failed or restarted instances."` |
| 3504 | Information | `Quartz` | `"ClusterManager: Scanning for instance {SchedulerInstanceId}'s failed in-progress jobs."` |
| 3505 | Information | `Quartz` | `"ClusterManager: Deferring recovery of [DisallowConcurrentExecution] job {JobKey} (fired trigger {FireInstanceId}) — may still be executing on instance {SchedulerInstanceId}."` |
| 3506 | Warning | `Quartz` | `"ClusterManager: failed job {JobKey} no longer exists, cannot schedule recovery."` |
| 3507 | Warning | `Quartz` | `"ClusterManager: ......Freed {Count} acquired trigger(s)."` |
| 3508 | Warning | `Quartz` | `"ClusterManager: ......Deleted {Count} complete trigger(s)."` |
| 3509 | Warning | `Quartz` | `"ClusterManager: ......Scheduled {Count} recoverable job(s) for recovery."` |
| 3510 | Warning | `Quartz` | `"ClusterManager: ......Cleaned-up {Count} other failed job(s)."` |
| 3511 | Warning | `Quartz` | `"ClusterManager: ......Deferred recovery of {Count} executing [DisallowConcurrentExecution] job(s)."` |
| 3512 | Information | `Quartz` | `"ClusterManager: Released {Count} auto-pinned trigger(s) from dead node '{InstanceId}' for re-acquisition."` |
| 3513 | Debug | `Quartz` | `"Check-in complete."` |
| 3514 | Error | `Quartz` | `"Error managing cluster: {ExceptionMessage}"` |
| 3515 | Warning | `Quartz` | `"Scheduler instance ({InstanceId}) was failed out by instance {RecoveringInstanceId}, the only other instance with a scheduler state row and so the only one that could have. Its own row has been written back; the work that instance recovered is not recovered again here."` |
| 3516 | Warning | `Quartz` | `"Scheduler instance ({InstanceId}) was failed out by another instance, which cannot be identified: {OtherInstanceCount} other instances have scheduler state rows and no row records which of them recovered this one. Its own row has been written back; the work that instance recovered is not recovered again here."` |
| 3517 | Information | `Quartz` | `"Firing rounds take TRIGGER_ACCESS while node {InstanceId} (Quartz {QuartzVersion}) is live: a round of work that allows concurrent execution takes no lock only once every live node is {LockFreeRoundsSince} or later"` |
| 3518 | Information | `Quartz` | `"Every live node ({PeerCount} beside this one) is Quartz {LockFreeRoundsSince} or later: a firing round of work that allows concurrent execution takes no TRIGGER_ACCESS lock"` |
| 3519 | Information | `Quartz` | `"Interrupt of fire instance {FireInstanceId} requested of node {SchedulerInstanceId}, which cancels the job's token after its next check-in"` |
| 3520 | Warning | `Quartz` | `"Interrupt requests for firings on node {SchedulerInstanceId} (Quartz {QuartzVersion}) are recorded but never answered: a node reads them from Quartz {InterruptRequestsSince}. Interrupt its firings through that node, or upgrade it"` |
| 3521 | Information | `Quartz` | `"Firing rounds take TRIGGER_ACCESS while no other live node is in the cluster: on SQL Server a round takes no lock only beside another live node of Quartz {LockFreeRoundsSince} or later"` |
| 3522 | Information | `Quartz` | `"This scheduler instance ({InstanceId}) left the cluster: its scheduler state row is deleted, so no peer recovers it, and {ReleasedPinCount} auto-pinned trigger(s) are released"` |
| 3523 | Information | `Quartz` | `"This scheduler instance ({InstanceId}) keeps its scheduler state row at shutdown: it leaves {FiredTriggerCount} fired trigger(s), which a peer recovers once the row lapses"` |
| 3524 | Information | `Quartz` | `"This scheduler instance ({InstanceId}) keeps its scheduler state row at shutdown: its check-in loop had not ended when the shutdown stopped waiting for it, and a check-in could write the row back. A peer recovers the instance once the row lapses"` |
| 3525 | Warning | `Quartz` | `"This scheduler instance ({InstanceId}) could not delete its scheduler state row at shutdown, so a peer recovers the instance once the row lapses: {ExceptionMessage}"` |
| 3526 | Information | `Quartz` | `"Scheduler '{SchedulerName}' is not clustered, and found recent check-in rows under its name from {InstanceIds}. It waits until {Deadline} for one of them to check in again before it recovers this name's firings: a check-in refuses the start, none lets it go on"` |
| 3527 | Error | `Quartz` | `"Scheduler '{SchedulerName}' is not clustered, and node {InstanceId} checked in under that name at {CheckinTime} while this scheduler was starting. The start is refused: its recovery would reset that node's acquired triggers and delete its in-flight firings. Give every process over this store the same clustering settings, give this scheduler a name of its own, or make an admin process a cluster observer with UseClusterObserver()"` |
| 3528 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' is not clustered, and none of the recent check-in rows under its name from {InstanceIds} advanced within its node's check-in interval and the misfire threshold, the time a cluster gives a node before it judges it failed. It takes them for nodes that stopped, and starts. Event 3529 follows if one of them checks in again"` |
| 3529 | Error | `Quartz` | `"Node {InstanceId} checks in under '{SchedulerName}' (last at {CheckinTime}) while this scheduler runs that name unclustered. The two fire one schedule without a shared lock, a clustered node's first check-in recovers this scheduler's firings as orphaned, and this scheduler's next start resets that node's. Give every process over this store the same clustering settings, or give each scheduler a name of its own"` |
| 3530 | Debug | `Quartz` | `"Scheduler '{SchedulerName}' could not read the check-in rows under its name to look for a clustered node, and goes on without: {ExceptionMessage}"` |
| 3531 | Warning | `Quartz` | `"Cluster observer '{SchedulerName}' finds no check-in row, trigger or job under its scheduler name, and the database holds {SchedulerNames}. An observer reads and writes only the rows under its own name, so it shows an empty schedule and what it schedules runs nowhere. Give it the scheduler name of the nodes it watches"` |
| 3532 | Debug | `Quartz` | `"Cluster observer '{SchedulerName}' could not list the scheduler names in its database to check its own, and goes on without: {ExceptionMessage}"` |
| 3533 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' is not clustered, found recent check-in rows under its name from {InstanceIds}, and could not read them again while it waited until {Deadline}. It starts without knowing whether one of them is a live clustered node: event 3530 says why the reads failed, and event 3529 follows if one of them checks in"` |
| 3534 | Warning | `Quartz` | `"The first check-in of this scheduler instance ({InstanceId}) failed, so it fires nothing until one succeeds: its first check-in recovers every firing under its id, and a peer's recovers the firings of an instance that has not checked in. Event 3514 says why it failed, and event 3535 follows once one succeeds"` |
| 3535 | Information | `Quartz` | `"This scheduler instance ({InstanceId}) has checked in for the first time since it started, and fires from now on"` |
| 3600 | Information | `Quartz` | `"Handling the first {Count} triggers that missed their scheduled fire-time. More misfired triggers remain to be processed."` |
| 3601 | Information | `Quartz` | `"Handling {Count} trigger(s) that missed their scheduled fire-time."` |
| 3602 | Debug | `Quartz` | `"Found 0 triggers that missed their scheduled fire-time."` |
| 3603 | Error | `Quartz` | `"Error preparing misfire update for trigger: '{TriggerKey}'"` |
| 3604 | Error | `Quartz` | `"Error updating {Count} misfired trigger(s)"` |
| 3605 | Debug | `Quartz` | `"Found {MisfireCount} triggers that missed their scheduled fire-time."` |
| 3606 | Debug | `Quartz` | `"Scanning for misfires..."` |
| 3607 | Error | `Quartz` | `"Error handling misfires: {ExceptionMessage}"` |
| 3608 | Debug | `Quartz` | `"Misfire of trigger {TriggerKey} not written: the trigger was fired meanwhile (fire time moved from {ReadFireTime})"` |
| 3609 | Warning | `Quartz` | `"{Count} misfired trigger(s) belong to execution groups this node does not serve; no live node may be serving them. Oldest due at {OldestDueUtc}"` |
| 3610 | Information | `Quartz` | `"Misfired triggers in execution groups this node does not serve have been handled by another node"` |
| 3700 | Debug | `Quartz` | `"Lock '{LockName}' is desired by: {RequestorId}"` |
| 3701 | Debug | `Quartz` | `"Lock '{LockName}' given to: {RequestorId}"` |
| 3702 | Debug | `Quartz` | `"Lock '{LockName}' Is already owned by: {RequestorId}"` |
| 3703 | Debug | `Quartz` | `"Lock '{LockName}' returned by: {RequestorId}"` |
| 3704 | Warning | `Quartz` | `"Lock '{LockName}' attempt to return by: {RequestorId} -- but not owner!"` |
| 3705 | Warning | `Quartz` | `"stack-trace of wrongful returner: {Stacktrace}"` |
| 3706 | Debug | `Quartz` | `"Lock '{LockName}' is being obtained: {RequestorId}"` |
| 3707 | Debug | `Quartz` | `"Inserting new lock row for lock: '{LockName}' being obtained by thread: {RequestorId}"` |
| 3708 | Debug | `Quartz` | `"Lock '{LockName}' was not obtained by: {RequestorId}{RetryMessage}"` |
| 3709 | Debug | `Quartz` | `"Lock '{LockName}' already owned by: {RequestorId} -- but not owner!"` |
| 3710 | Debug | `Quartz` | `"stack-trace of wrongful returner: {StackTrace}"` |
| 3711 | Debug | `Quartz` | `"Lock '{LockName}' was not obtained by: {RequestorId}"` |
| 3712 | Debug | `Quartz` | `"Lock '{LockName}' reentrant acquisition by: {RequestorId} (count: {LockCount})"` |
| 3713 | Debug | `Quartz` | `"Lock '{LockName}' reentrant release by: {RequestorId} (remaining: {LockCount})"` |
| 3714 | Debug | `Quartz` | `"Lock '{LockName}' was not obtained by: {RequestorId} - will try again."` |
| 3715 | Debug | `Quartz` | `"Inserting new lock row for lock: '{LockName}' being obtained: {RequestorId}"` |
| 3716 | Warning | `Quartz` | `"Lock '{LockName}' has not been obtained after {Elapsed}, past the {Threshold} warning threshold (requestor {RequestorId}). Another node may be holding it in a long transaction, or a session whose client is gone - a dead connection the database has not yet cleaned up - may still hold the row; only AdoJobStoreOptions.CommandTimeout or a lock wait timeout in the lock statement bounds that wait. See https://www.quartz-scheduler.net/documentation/troubleshooting.html#a-lock-held-by-a-connection-that-is-gone"` |
| 4000 | Debug | `Quartz` | `"The shared-database check could not read what database scheduler '{SchedulerName}' talks to."` |
| 4001 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' (data source '{DataSource}', table prefix '{TablePrefix}') and scheduler '{OtherSchedulerName}' (data source '{OtherDataSource}', table prefix '{OtherTablePrefix}') use the same database with different table prefixes, so neither can see the other's rows. Schedulers sharing a database are normally told apart by SCHED_NAME and share one table prefix; separate table sets are legal, and if that is what you meant this warning is expected. If it is not, the scheduler with the wrong prefix starts cleanly, passes schema validation against the tables it was pointed at, and never sees its own data."` |
| 4002 | Information | `Quartz` | `"Quartz Scheduler {Version} - '{SchedulerName}' with instanceId '{SchedulerInstanceId}' initialized"` |
| 4003 | Information | `Quartz` | `"Using thread pool '{ThreadPoolType}', size: {ThreadPoolSize}"` |
| 4004 | Information | `Quartz` | `"Using job store '{JobStoreType}', supports persistence: {SupportsPersistence}, clustered: {Clustered}"` |
| 4005 | Error | `Quartz` | `"Couldn't generate instance id"` |
| 4006 | Error | `Quartz` | `"Got another exception while shutting down after instantiation exception"` |
| 4007 | Information | `Quartz` | `"Host name '{HostName}' was too long, shortened to '{Newname}'"` |
| 4008 | Warning | `Quartz` | `"Failed to return a job after its creation failed; the original error follows"` |
| 4009 | Warning | `Quartz` | `"{Problem}"` |
| 4010 | Debug | `Quartz` | `"Producing instance of Job '{JobKey}', class={JobFullName}"` |
| 4011 | Debug | `Quartz` | `"TaskSchedulingThreadPool configured with max concurrency of {MaxConcurrency} and TaskScheduler {SchedulerName}."` |
| 4012 | Error | `Quartz` | `"A task handed to the thread pool faulted."` |
| 4013 | Debug | `Quartz` | `"Shutting down threadpool..."` |
| 4014 | Debug | `Quartz` | `"No executing jobs remaining, all threads stopped."` |
| 4015 | Debug | `Quartz` | `"Draining threadpool..."` |
| 4016 | Debug | `Quartz` | `"Gave up waiting for the thread pool to drain; work is still running."` |
| 4017 | Debug | `Quartz` | `"Thread pool closed to new work with {RunningTaskCount} running tasks remaining."` |
| 4018 | Debug | `Quartz` | `"Shutdown of threadpool complete."` |
| 4019 | Debug | `Quartz` | `"Shutdown complete"` |
| 4020 | Information | `Quartz` | `"Scheduler '{SchedulerName}' with instanceId '{SchedulerInstanceId}' was added at runtime"` |
| 4021 | Information | `Quartz` | `"Scheduler '{SchedulerName}' was removed at runtime"` |
| 4022 | Information | `Quartz` | `"Scheduler '{SchedulerName}' was added at runtime and is being shut down with the host"` |
| 4023 | Information | `Quartz` | `"Scheduler '{SchedulerName}' with instanceId '{SchedulerInstanceId}' is being restarted; waiting for {JobsExecuting} executing job(s)"` |
| 4024 | Information | `Quartz` | `"Scheduler '{SchedulerName}' was restarted; instanceId '{PreviousSchedulerInstanceId}' replaced by '{SchedulerInstanceId}'"` |
| 4025 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' was shut down for a restart but {JobsStillExecuting} job(s) outlived the {DrainTimeout} drain, so no new scheduler was built; restart again once the work has finished"` |
| 4026 | Information | `Quartz` | `"A window onto scheduler '{SchedulerName}' was opened over the store attached as '{Target}'"` |
| 4027 | Warning | `Quartz` | `"The store attached as '{Target}' holds a scheduler named '{SchedulerName}', but no window could be opened onto it: {Problem}"` |
| 4028 | Warning | `Quartz` | `"The store attached as '{Target}' could not be read, so the schedulers in it are not shown; the next round will try again"` |
| 4029 | Warning | `Quartz` | `"The store attached as '{Target}' holds a scheduler named '{SchedulerName}', but its window could not be built this round; the next round will try again"` |
| 4030 | Warning | `Quartz` | `"{Registration} gave its {Kind} no identity, so it was stored under the generated key '{Key}'. A persistent store keeps it, so each start adds another copy, and every copy of a trigger fires. Give it a stable key with WithIdentity(...)"` |
| 4031 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' runs under the generated instance id '{SchedulerInstanceId}', which changes at every start, yet {PinnedTriggerCount} declared trigger(s) are pinned to a named node: {TriggerKeys}. A pin matches only a node whose instance id is the name it carries, which a generated id never is. Set InstanceId (quartz.scheduler.instanceId) on each node a pin names, or pin with PreferredNode.Auto"` |
| 4032 | Information | `Quartz` | `"Trigger '{TriggerKey}' is switched off: '{Source}' is '-', so it is not scheduled. A copy already stored was unscheduled: {Unscheduled}"` |
| 4033 | Error | `Quartz` | `"Scheduler '{SchedulerName}' failed to shut down while it was being disposed; the failure is logged rather than thrown, so a container disposing it goes on to its other services"` |
| 4034 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' deleted job '{JobKey}' and its triggers: no declaration names it, and PruneUndeclaredInGroups lists its group '{OwnedGroup}'"` |
| 4035 | Warning | `Quartz` | `"Scheduler '{SchedulerName}' unscheduled trigger '{TriggerKey}' of job '{JobKey}': no declaration names it, and PruneUndeclaredInGroups lists the group '{OwnedGroup}'"` |
| 4036 | Error | `Quartz` | `"Scheduler '{SchedulerName}' did not finish pruning the jobs and triggers no declaration names in the groups {OwnedGroups}; nothing else is deleted at this start, and the start goes on"` |
| 4037 | Warning | `Quartz` | `"The health check of scheduler '{SchedulerName}' leaves out the success windows its jobs declare with RequireSuccessWithin, because it cannot judge them: {Reason}"` |
| 4038 | Error | `Quartz` | `"Scheduler '{SchedulerName}' failed to start after the host had started, and nothing will start it again"` |
| 4039 | Critical | `Quartz` | `"Stopping the application: scheduler '{SchedulerName}' failed to start, and its StartFailureBehavior is StopHost"` |
| 5000 | Information | `Quartz` | `"Parsing XML file: {FileName} with systemId: {SystemId}"` |
| 5001 | Information | `Quartz` | `"Parsing XML from stream with systemId: {SystemId}"` |
| 5002 | Debug | `Quartz` | `"Found {JobGroupCount} delete job group commands."` |
| 5003 | Debug | `Quartz` | `"Found {TriggerGroupDeleteCount} delete trigger group commands."` |
| 5004 | Debug | `Quartz` | `"Found {JobsToDeleteCount} delete job commands."` |
| 5005 | Debug | `Quartz` | `"Found {TriggersToDelete} delete trigger commands."` |
| 5006 | Debug | `Quartz` | `"Directive 'overwrite-existing-data' specified as: {Overwrite}"` |
| 5007 | Debug | `Quartz` | `"Directive 'ignore-duplicates' specified as: {IgnoreDuplicates}"` |
| 5008 | Debug | `Quartz` | `"Directive 'schedule-trigger-relative-to-replaced-trigger' specified as: {ScheduleRelative}"` |
| 5009 | Debug | `Quartz` | `"Directive 'overwrite-existing-data' not specified, defaulting to {Overwrite}"` |
| 5010 | Debug | `Quartz` | `"Directive 'ignore-duplicates' not specified, defaulting to {IgnoreDuplicates}"` |
| 5011 | Debug | `Quartz` | `"Directive 'schedule-trigger-relative-to-replaced-trigger' not specified, defaulting to {ScheduleTriggerRelativeToReplacedTrigger}"` |
| 5012 | Debug | `Quartz` | `"Found {Count} job definitions."` |
| 5013 | Debug | `Quartz` | `"Parsed job definition: {JobDetail}"` |
| 5014 | Debug | `Quartz` | `"Found {TriggerCount} trigger definitions."` |
| 5015 | Debug | `Quartz` | `"Parsed trigger definition: {Trigger}"` |
| 5016 | Warning | `Quartz` | `"Unable to validate XML with schema: {Message}"` |
| 5017 | Warning | `Quartz` | `"{ValidationMessage}"` |
| 5018 | Information | `Quartz` | `"Adding {JobCount} jobs, {TriggerCount} triggers"` |
| 5019 | Information | `Quartz` | `"Removing job: {JobKey}"` |
| 5020 | Information | `Quartz` | `"Not overwriting existing job: {JobKey}"` |
| 5021 | Information | `Quartz` | `"Replacing job: {JobKey}"` |
| 5022 | Information | `Quartz` | `"Adding job: {JobKey}"` |
| 5023 | Debug | `Quartz` | `"Rescheduling job: {JobKey} with updated trigger: {TriggerKey}"` |
| 5024 | Information | `Quartz` | `"Not overwriting existing trigger: {Key}"` |
| 5025 | Debug | `Quartz` | `"Scheduling job: {JobKey} with trigger: {TriggerKey}"` |
| 5026 | Debug | `Quartz` | `"Adding trigger: {TriggerKey} for job: {JobKey} failed because the trigger already existed. This is likely due to a race condition between multiple instances in the cluster. Will try to reschedule instead."` |
| 5028 | Information | `Quartz` | `"Not overwriting existing trigger: {JobKey}"` |
| 5029 | Warning | `Quartz` | `"Possibly duplicately named ({TriggerKey}) trigger in configuration, this can be caused by not having a fixed job key for targeted jobs"` |
| 5030 | Debug | `Quartz` | `"Using relative scheduling for trigger with key {TriggerKey}"` |
| 5031 | Information | `Quartz` | `"Deleting all jobs in ALL groups."` |
| 5032 | Information | `Quartz` | `"Deleting all jobs in group: {Group}"` |
| 5033 | Information | `Quartz` | `"Deleting all triggers in ALL groups."` |
| 5034 | Information | `Quartz` | `"Deleting all triggers in group: {Group}"` |
| 5035 | Information | `Quartz` | `"Deleting job: {Key}"` |
| 5036 | Information | `Quartz` | `"Deleting trigger: {Key}"` |
| 5037 | Debug | `Quartz` | `"Trigger {TriggerKey} fired while its declaration was being re-applied; re-applying it over the trigger as it is now"` |
| 5038 | Warning | `Quartz` | `"Trigger {TriggerKey} fired while its declaration was being re-applied, {Attempts} times in a row; it is left as stored, and the declaration applies at the next start"` |
| 5039 | Warning | `Quartz` | `"Declared trigger {TriggerKey} fires job {DeclaredJobKey}, but the stored trigger of that key fires job {StoredJobKey}; it is kept as stored, and goes on firing {StoredJobKey}"` |
| 5100 | Warning | `Quartz` | `"Misfire instruction '{MisfireInstruction}' is not one of the {Family} trigger names. It resolves to code {Code}, which for this trigger means {Policy}; spell it '{Canonical}'"` |
| 5102 | Warning | `Quartz` | `"Type '{OldName}' was found as '{NewName}'; the type moved in Quartz 4.0. Update the configuration, as this fallback will not last forever."` |
| 5103 | Warning | `Quartz` | `"Unrecognized misfire policy {MisfireInstruction}. Derived builder will use the default cron trigger behavior (FireOnceNow)"` |
| 5104 | Error | `Quartz` | `"Listener {ListenerName} - method {MethodName} raised an exception: {ExceptionMessage}"` |
| 5105 | Error | `Quartz` | `"Listener method {MethodName} raised an exception: {ExceptionMessage}"` |
| 5106 | Information | `Quartz` | `"Job '{JobKey}' will now chain to Job '{Job}'"` |
| 5107 | Error | `Quartz` | `"Error encountered during chaining to Job '{Job}'"` |
| 5108 | Warning | `Quartz` | `"Unable to resolve file path '{FileName}' due to security exception, probably running under medium trust"` |
| 5111 | Debug | `Quartz` | `"Type '{OldName}' was resolved as '{NewName}' through a declared type loader alias."` |
| 5112 | Warning | `Quartz` | `"Cron trigger '{TriggerKey}' with '{CronExpression}' fires 60 times in each minute it matches, because its seconds field is '*'; write '{Suggested}' to fire once in each of those minutes, or '0-59' for the seconds if every second is intended"` |
| 6000 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6001 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6002 | Warning | `Quartz.Plugins` | `"{Message}"` |
| 6003 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6010 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6011 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6012 | Information | `Quartz.Plugins` | `"{Message}"` |
| 6200 | Information | `Quartz.Plugins` | `"Registering Quartz Job Initialization Plug-in."` |
| 6201 | Debug | `Quartz.Plugins` | `"Scheduled file scan job for data file: {FileName}, at interval: {ScanInterval}"` |
| 6202 | Error | `Quartz.Plugins` | `"Error starting background-task for watching jobs file."` |
| 6203 | Error | `Quartz.Plugins` | `"Error while notifying SchedulerListener of error"` |
| 6204 | Error | `Quartz.Plugins` | `"Original error while notifying scheduler listeners: {Message}"` |
| 6205 | Error | `Quartz.Plugins` | `"Could not schedule jobs and triggers from file {FileName}: {Message}"` |
| 6206 | Warning | `Quartz.Plugins` | `"File named '{FileName}' does not exist."` |
| 6207 | Warning | `Quartz.Plugins` | `"Error closing jobs file {FileName}"` |
| 6300 | Information | `Quartz.Plugins` | `"Parsing JSON file: {FileName}"` |
| 6301 | Information | `Quartz.Plugins` | `"Deleting all jobs in ALL groups"` |
| 6302 | Information | `Quartz.Plugins` | `"Deleting all jobs in group: {Group}"` |
| 6303 | Information | `Quartz.Plugins` | `"Deleting all triggers in ALL groups"` |
| 6304 | Information | `Quartz.Plugins` | `"Deleting all triggers in group: {Group}"` |
| 6305 | Information | `Quartz.Plugins` | `"Deleting job: {JobKey}"` |
| 6306 | Information | `Quartz.Plugins` | `"Deleting trigger: {TriggerKey}"` |
| 6320 | Information | `Quartz.Plugins` | `"Registering Quartz JSON Job Initialization Plug-in"` |
| 6321 | Debug | `Quartz.Plugins` | `"Scheduled file scan job for data file: {FileName}, at interval: {ScanInterval}"` |
| 6322 | Error | `Quartz.Plugins` | `"Error starting background-task for watching JSON jobs file"` |
| 6323 | Error | `Quartz.Plugins` | `"Could not schedule jobs and triggers from JSON file {FileName}"` |
| 6324 | Error | `Quartz.Plugins` | `"Error while notifying SchedulerListener of error"` |
| 6325 | Warning | `Quartz.Plugins` | `"File named '{FileName}' does not exist"` |
| 6326 | Warning | `Quartz.Plugins` | `"Error closing jobs file {FileName}"` |
| 7000 | Information | `Quartz.Jobs` | `"Directory {DirectoryName} contents updated, notifying listener."` |
| 7001 | Debug | `Quartz.Jobs` | `"Directory '{Directory}' contents unchanged."` |
| 7002 | Warning | `Quartz.Jobs` | `"Directory '{DirectoryName}' does not exist."` |
| 7100 | Warning | `Quartz.Jobs` | `"File '{FileName}' does not exist."` |
| 7101 | Information | `Quartz.Jobs` | `"File '{FileName}' updated, notifying listener."` |
| 7102 | Debug | `Quartz.Jobs` | `"File '{FileName}' unchanged."` |
| 7103 | Debug | `Quartz.Jobs` | `"File '{FileName}' updated too recently, leaving it for a later scan."` |
| 7200 | Information | `Quartz.Jobs` | `"About to run {Command} {Temp}..."` |
| 7201 | Information | `Quartz.Jobs` | `"stdout>{Line}"` |
| 7202 | Warning | `Quartz.Jobs` | `"stderr>{Line}"` |
| 7203 | Error | `Quartz.Jobs` | `"Error consuming {Type} stream of spawned process."` |
| 7204 | Information | `Quartz.Jobs` | `"The process exited with code {ExitCode}, but {DrainTimeout} later a process it started still holds its output open. The job completes, and that process's lines keep being logged."` |
| 7300 | Warning | `Quartz.Jobs` | `"SMTP credentials are being read from job data ('{UserNameKey}' / '{PasswordKey}'), which a persistent job store writes to the database and replicates to every node in the cluster. Register an ICredentialsByHost with the container instead."` |
| 7301 | Information | `Quartz.Jobs` | `"Sending message {MailMessage}"` |
| 8000 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' is desired by: {RequestorId}"` |
| 8001 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' already owned by: {RequestorId}"` |
| 8002 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' is being obtained: {RequestorId}"` |
| 8003 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' was not obtained by: {RequestorId} - cancelled"` |
| 8004 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' given to: {RequestorId}"` |
| 8005 | Warning | `Quartz.Extensions.Redis` | `"Lock '{LockName}' attempt to return by: {RequestorId} -- but not owner!"` |
| 8006 | Warning | `Quartz.Extensions.Redis` | `"stack-trace of wrongful returner: {StackTrace}"` |
| 8007 | Debug | `Quartz.Extensions.Redis` | `"Lock '{LockName}' returned by: {RequestorId}"` |
| 8008 | Warning | `Quartz.Extensions.Redis` | `"Failed to release Redis lock '{LockName}'"` |
| 8009 | Information | `Quartz.Extensions.Redis` | `"Connecting to Redis"` |
| 8010 | Information | `Quartz.Extensions.Redis` | `"Closing the Redis connection"` |
| 9000 | Debug | `Quartz.AspNetCore` | `"BadHttpRequestException thrown"` |
| 9001 | Debug | `Quartz.AspNetCore` | `"Failed to deserialize request"` |
| 9002 | Debug | `Quartz.AspNetCore` | `"NotFoundException thrown"` |
| 9003 | Warning | `Quartz.AspNetCore` | `"SchedulerException thrown when handling api request to url {Url}"` |
| 9004 | Error | `Quartz.AspNetCore` | `"Exception thrown when handling api request to url {Url}"` |
| 9005 | Warning | `Quartz.AspNetCore` | `"Api request refused: {Reason}"` |
| 9006 | Debug | `Quartz.AspNetCore` | `"Api request abandoned by the caller: {Url}"` |
| 9007 | Information | `Quartz.AspNetCore` | `"Api user {User} performed {Operation} on scheduler {SchedulerName}: {Route}"` |
| 9008 | Debug | `Quartz.AspNetCore` | `"NotSupportedException thrown"` |
| 9009 | Warning | `Quartz.AspNetCore` | `"Api user {User} was refused {Operation} on scheduler {SchedulerName}: it needs {Access}"` |
| 9010 | Warning | `Quartz.AspNetCore` | `"Target {Target} is not reachable for {Operation} on scheduler {SchedulerName}: {Reason}"` |
| 9011 | Warning | `Quartz.AspNetCore` | `"Target {Target} did not answer {Operation} on scheduler {SchedulerName} in time: {Reason}"` |
| 9012 | Warning | `Quartz.AspNetCore` | `"Target {Target} refused {Operation} on scheduler {SchedulerName}: {Reason}"` |
| 9013 | Error | `Quartz.AspNetCore` | `"Recording an operator action with {Recorder} failed"` |
| 9014 | Error | `Quartz.AspNetCore` | `"Target {Target} did not serve {Operation} on scheduler {SchedulerName}: {Fault}, {Reason}"` |
| 9015 | Warning | `Quartz.AspNetCore` | `"Api user {User} was refused {Operation} on scheduler {SchedulerName} by the application's audit: {Reason}"` |
| 9016 | Error | `Quartz.AspNetCore` | `"Auditor {Auditor} failed to authorize {Operation} on scheduler {SchedulerName}; the request was refused"` |
| 9017 | Error | `Quartz.AspNetCore` | `"Auditor {Auditor} failed to record {Operation} on scheduler {SchedulerName}, which ended {Result}"` |
| 9100 | Information | `Quartz.Dashboard` | `"Dashboard user {User} performed {Action} on {Target} of scheduler {SchedulerName}: {Outcome} (origin {Origin}, node {Node})"` |
| 9101 | Information | `Quartz.Dashboard` | `"Dashboard user {User} attempted {Action} on {Target} of scheduler {SchedulerName} and it failed: {Reason} (origin {Origin}, node {Node})"` |
| 9102 | Debug | `Quartz.Dashboard` | `"Dashboard connection {ConnectionId} opened for user {User}"` |
| 9103 | Debug | `Quartz.Dashboard` | `"Dashboard connection {ConnectionId} closed for user {User}"` |
| 9104 | Warning | `Quartz.Dashboard` | `"Forwarding scheduler {SchedulerName} events to the dashboard hub failed; it subscribes again while the dashboard lists the scheduler"` |
| 9105 | Information | `Quartz.Dashboard` | `"Cluster {Target} formed for scheduler {SchedulerName} from targets {Members}"` |
| 9106 | Information | `Quartz.Dashboard` | `"Cluster {PreviousTarget} for scheduler {SchedulerName} is now {Target}: members {Members}"` |
| 9107 | Information | `Quartz.Dashboard` | `"Cluster {Target} for scheduler {SchedulerName} dissolved; its targets are listed on their own again"` |
| 9108 | Warning | `Quartz.Dashboard` | `"Fleet detection round failed; the clusters stay as the last round left them"` |
| 9109 | Debug | `Quartz.Dashboard` | `"Member {Member} of cluster {Target} did not answer this round and stays in the cluster as an unreachable node"` |
| 9110 | Debug | `Quartz.Dashboard` | `"Target {Target} did not answer the fleet detection round"` |
| 9111 | Warning | `Quartz.Dashboard` | `"Agent connection {ConnectionId} refused: {Reason}"` |
| 9112 | Information | `Quartz.Dashboard` | `"Agent {Target} registered scheduler {SchedulerName} ({InstanceId}, Quartz {Version})"` |
| 9113 | Warning | `Quartz.Dashboard` | `"Agent {Target} registration for {SchedulerName} refused: {Reason}"` |
| 9114 | Information | `Quartz.Dashboard` | `"Agent {Target} disconnected; scheduler {SchedulerName} is reported Unknown until it reconnects"` |
| 9115 | Information | `Quartz.Dashboard` | `"Agent {Target} forgotten after {ForgetAfter} without reconnecting"` |
| 9116 | Warning | `Quartz.Dashboard` | `"Agent {Target} missed {Missed} heartbeats; scheduler {SchedulerName} is reported Unknown"` |
| 9117 | Error | `Quartz.Dashboard` | `"The agent liveness sweep failed; the next one runs in {Interval}"` |
| 9118 | Warning | `Quartz.Dashboard` | `"Dashboard user {User} was refused {Action} on {Target} of scheduler {SchedulerName}: it needs {Access} (origin {Origin}, node {Node})"` |
| 9119 | Warning | `Quartz.Dashboard` | `"Dashboard user {User} was refused {Action} on {Target} of scheduler {SchedulerName} by the application's audit: {Reason} (origin {Origin}, node {Node})"` |
| 9120 | Error | `Quartz.Dashboard` | `"Auditor {Auditor} failed to authorize {Operation} on scheduler {SchedulerName}; the action was refused"` |
| 9121 | Error | `Quartz.Dashboard` | `"Auditor {Auditor} failed to record {Operation} on scheduler {SchedulerName}, which ended {Result}"` |
| 9200 | Warning | `Quartz.HttpClient` | `"Skipped live events of kind {Kind} from scheduler {SchedulerName}: this version of Quartz.HttpClient does not know the kind. Upgrade the client to receive them."` |
| 9201 | Warning | `Quartz.HttpClient` | `"Skipped a live event of kind {Kind} from scheduler {SchedulerName} that could not be read."` |
| 9202 | Warning | `Quartz.HttpClient` | `"Left a {Item} out of a listing from scheduler {SchedulerName}: its {EnumType} is {Name}, which this version of Quartz.HttpClient does not know. Upgrade the client to list it."` |
| 9203 | Information | `Quartz.HttpClient` | `"Read the {EnumType} {Name} from scheduler {SchedulerName} as {ReadAs}: this version of Quartz.HttpClient does not know the name."` |
| 9300 | Information | `Quartz.Dashboard.Agent` | `"Registered with dashboard {Endpoint} as {Target}/{SchedulerName}"` |
| 9301 | Warning | `Quartz.Dashboard.Agent` | `"Dashboard {Endpoint} unreachable since {Since}; retrying"` |
| 9302 | Warning | `Quartz.Dashboard.Agent` | `"Dashboard {Endpoint} refused registration: {Reason}"` |
| 9303 | Information | `Quartz.Dashboard.Agent` | `"Connection to {Endpoint} closed: {Reason}; reconnecting"` |
| 9304 | Warning | `Quartz.Dashboard.Agent` | `"Operation {Operation} refused: {Reason}"` |
| 9305 | Error | `Quartz.Dashboard.Agent` | `"Operation {Operation} failed"` |
| 9400 | Information | `Quartz.Dashboard.Host` | `"Dashboard host started at {DashboardPath}: authentication {Mode}, {HttpTargets} HTTP target(s), {StoreTargets} attached store(s), accepting agents: {AcceptsAgents}"` |
| 9401 | Warning | `Quartz.Dashboard.Host` | `"Authentication is Unsecured: every visitor is signed in, without a credential, at {Access}. Use Token or OpenIdConnect anywhere a visitor is not already trusted"` |
| 9402 | Critical | `Quartz.Dashboard.Host` | `"The dashboard host refuses to start: {Problem}"` |
| 9403 | Information | `Quartz.Dashboard.Host` | `"A visitor signed in as {Role} through {Via}"` |
| 9404 | Warning | `Quartz.Dashboard.Host` | `"A sign-in through {Via} was refused: the token matched no role"` |
| 9405 | Warning | `Quartz.Dashboard.Host` | `"A token in the address was refused: Quartz:Dashboard:Authentication:AllowTokenInUrl is not set"` |
| 9406 | Information | `Quartz.Dashboard.Host` | `"A visitor signed out"` |
| 9407 | Information | `Quartz.Dashboard.Host` | `"HTTP target {Target} reaches scheduler {SchedulerName} at {Address}"` |
| 9408 | Information | `Quartz.Dashboard.Host` | `"Store-attached target {Target} reads a {Provider} database with the {Serializer} serializer"` |
| 9409 | Information | `Quartz.Dashboard.Host` | `"Accepting agents at {HubPath}. Run one instance of the host while it accepts agents"` |
| 9410 | Warning | `Quartz.Dashboard.Host` | `"A bearer token presented to the HTTP API was refused: it matched no role"` |
| 9500 | Information | `Quartz.Mcp` | `"MCP user {User} ({Client}) performed {Tool} on scheduler {SchedulerKey}: {Subject}"` |
| 9501 | Warning | `Quartz.Mcp` | `"MCP user {User} was refused {Tool} on scheduler {SchedulerKey}: {Reason}"` |
| 9502 | Warning | `Quartz.Mcp` | `"MCP user {User} was refused the confirmation of {Tool} on scheduler {SchedulerKey}: {Reason}"` |
| 9503 | Warning | `Quartz.Mcp` | `"MCP user {User} was rate limited calling {Tool} on scheduler {SchedulerKey}: retry after {RetryAfterSeconds} s"` |
| 9504 | Warning | `Quartz.Mcp` | `"MCP request refused: {Reason}"` |
| 9505 | Error | `Quartz.Mcp` | `"Auditor {Auditor} failed to authorize {Operation} on scheduler {SchedulerKey}; the call was refused"` |
| 9506 | Error | `Quartz.Mcp` | `"Auditor {Auditor} failed to record {Operation} on scheduler {SchedulerKey}, which ended {Result}"` |
| 10000 | Information | `Quartz.Weasel` | `"Applied the schema changes scheduler '{SchedulerName}' needs to {Database} ({Difference})"` |
| 10001 | Debug | `Quartz.Weasel` | `"The schema of scheduler '{SchedulerName}' in {Database} already matches the model"` |
| 10002 | Information | `Quartz.Weasel` | `"Not applying the schema of scheduler '{SchedulerName}' at startup, because AutoCreate is {AutoCreate}; the store still validates it"` |
| 10003 | Error | `Quartz.Weasel` | `"Could not apply the schema of scheduler '{SchedulerName}' at startup; continuing because the active JasperFx profile's ResourceMigrationFailureMode is ContinueOnFailures"` |
| 10004 | Information | `Quartz.Weasel` | `"Executing schema change for scheduler '{SchedulerName}': {Sql}"` |
| 10005 | Warning | `Quartz.Weasel` | `"Destructive schema change for scheduler '{SchedulerName}': {Description}"` |
| 10006 | Debug | `Quartz.Weasel` | `"Keeping objects the model of scheduler '{SchedulerName}' does not declare: {Description}"` |
| 10007 | Error | `Quartz.Weasel` | `"Schema change for scheduler '{SchedulerName}' failed: {Sql}"` |
| 10008 | Warning | `Quartz.Weasel` | `"Applying the schema of scheduler '{SchedulerName}' to {Database} failed on attempt {Attempt} of {Attempts}; reading the schema again in case another process was applying it at the same time"` |
| 10009 | Information | `Quartz.Weasel` | `"Another process finished applying the schema of scheduler '{SchedulerName}' to {Database} first"` |

<!-- endLogEvents -->

## See also

- [Operating a Cluster](operations.md) — what to do about the events that mean something is wrong
- [Observability](packages/opentelemetry-integration.md) — traces and metrics, which answer the questions
  a log cannot
- [Troubleshooting](../troubleshooting.md) — the symptoms these events show up in
