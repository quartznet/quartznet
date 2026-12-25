---
title: Custom stores, delegates and lock handlers
description: What to change in your own job store, database delegate, lock handler, connection provider or thread pool.
---

You need this page only if you wrote one of these parts yourself. If you only configure the shipped ones, see [Configuration and hosting](configuration.md) and [Upgrade a 3.x database](database.md).

| You have a | Go to |
|---|---|
| Class that derives from `JobStoreSupport`, `JobStoreTX`, `JobStoreCMT` or `RAMJobStore` | [Subclasses of a shipped store](#subclasses-of-a-shipped-store) |
| `IJobStore` | [Your own job store](#your-own-job-store) |
| `IDriverDelegate`, or a class that derives from `StdAdoDelegate` | [Database delegates](#database-delegates) |
| `ITriggerPersistenceDelegate` | [Trigger persistence delegates](#trigger-persistence-delegates) |
| `ISemaphore` | [Lock handlers](#lock-handlers) |
| `IDbProvider`, or code that uses `DBConnectionManager` | [Connections](#connections) |
| `IThreadPool`, `IObjectSerializer`, `ITypeLoadHelper` | [Other parts](#other-parts) |

Two rules hold for all of them:

- The interfaces moved from `Quartz.Spi` to `Quartz.Extensibility`, and the shipped classes from `Quartz.Simpl` to `Quartz.Impl`.
- Every method returns `ValueTask`, and ends with a `CancellationToken`.

## Subclasses of a shipped store

The database stores are internal, and `RAMJobStore` is sealed. You choose a store with a method now:

| 3.x | 4.x |
|---|---|
| `JobStoreTX` | `UsePersistentStore(…)` |
| `JobStoreCMT` | `UsePersistentStore(store => store.UseAmbientTransactions())` |
| `JobStoreCMT.OpenConnection` | `store.ConfigureStore(options => options.OpenConnection = true)` |
| Properties you set on the store | `store.ConfigureStore(options => …)` |
| `RAMJobStore.MisfireThreshold` | `UseInMemoryStore(options => …)` |

`quartz.jobStore.type` still accepts `JobStoreTX` and `JobStoreCMT`, and logs a warning.

What to do with an override:

| It did this | Do this |
|---|---|
| Logging, metrics, tenant routing | Derive from [](api:Quartz.Impl.DelegatingJobStore) |
| Limited which triggers are picked up | The same, and change the request |
| Retried one more database error | Set `AdoJobStoreOptions.IsTransient` |
| Supported another database | Write a [database delegate](../extend/database.md) |
| Changed how transactions work | Write your own `IJobStore` |

`DelegatingJobStore` wraps a store and forwards every call, so you override only what you change:

```diff lang=csharp
- public class TenantJobStore : RAMJobStore
+ public sealed class TenantJobStore : DelegatingJobStore
  {
      public TenantJobStore(
          ILoggerFactory loggerFactory,
          ISchedulerSignaler signaler,
          TimeProvider timeProvider)
-         : base(loggerFactory, signaler, timeProvider)
+         : base(new RAMJobStore(loggerFactory, signaler, timeProvider))
      {
      }

      public override ValueTask<List<IOperableTrigger>> AcquireNextTriggers(
          TriggerAcquisitionRequest request,
          CancellationToken cancellationToken = default)
      {
          return base.AcquireNextTriggers(
              request with { MaxCount = 1 },
              cancellationToken);
      }
  }
```

In a wrapper of your own, declare the interface members that have a default implementation too. If you leave one out, the default runs on the wrapper and not on the store inside.

## Your own job store

`IJobStore` uses the same verbs as `IScheduler`, and takes options where 3.x took booleans.

| 3.x | 4.x |
|---|---|
| `Initialize(loadHelper, signaler)` | `Initialize(SchedulerIdentity)`. Get the rest in the constructor |
| `InstanceId`, `InstanceName`, `ThreadPoolSize` setters | Gone. Use `SchedulerIdentity` |
| `StoreJobAndTrigger` | `ScheduleJob` |
| `StoreJobsAndTriggers(…, replace)` | `ScheduleJobs(…, ScheduleJobOptions?)` |
| `StoreJob(job, replaceExisting)` | `AddJob(job, AddJobOptions?)` |
| `StoreTrigger(trigger, replaceExisting)` | `AddTrigger(trigger, AddTriggerOptions?)` |
| `StoreCalendar(name, calendar, replace, update)` | `AddCalendar(name, calendar, AddCalendarOptions?)` |
| `RetrieveJob`, `RetrieveTrigger`, `RetrieveCalendar` | `GetJob`, `GetTrigger`, `GetCalendar` |
| `RemoveJob`, `RemoveTrigger`, `RemoveCalendar` | `DeleteJob`, `DeleteTrigger`, `DeleteCalendar` |
| `RemoveJobs`, `RemoveTriggers` | `DeleteJobs`, `DeleteTriggers`. They return the keys they deleted |
| `CheckExists`, `CalendarExists` | `Exists` |
| `ClearAllSchedulingData` | `Clear` |
| `GetJobKeys`, `GetJobGroupNames`, `IsJobGroupPaused` | `QueryJobs`, `QueryJobGroups` |
| `GetTriggerKeys`, `GetTriggerGroupNames`, `GetPausedTriggerGroups`, `IsTriggerGroupPaused` | `QueryTriggers`, `QueryTriggerGroups` |
| `GetCalendarNames` | `QueryCalendarNames` |
| `GetNumberOfJobs`, `GetNumberOfTriggers`, `GetNumberOfCalendars` | The same queries, with `Take = 0` and `IncludeTotalCount = true` |
| `PauseJobs`, `ResumeJobs` | `PauseJobGroups`, `ResumeJobGroups` |
| `PauseTriggers`, `ResumeTriggers` | `PauseTriggerGroups`, `ResumeTriggerGroups` |
| `AcquireNextTriggers(noLaterThan, maxCount, timeWindow)` | `AcquireNextTriggers(TriggerAcquisitionRequest)` |
| `EstimatedTimeToReleaseAndAcquireTrigger`, a `long` in milliseconds | A `TimeSpan` |
| `new TriggerFiredResult(…)` | `TriggerFiredResult.Fired(bundle)`, `.NotFired` or `.Failed(exception)` |

- **New and required:** `GetJobs`, `GetTriggers`, `QueryFireInstances`, `QueryClusterNodes`, `UpdateTriggerDetails` and `GetAcquireRetryDelay`.
- **New with a default:** the other new members. They do what the name says, but slower, or say that the store does not support it. Override what your store can do better.
- **Return values:** `PauseTrigger`, `PauseJob`, `ResumeTrigger`, `ResumeJob` and `ResetTriggerFromErrorState` return `true` when they found something to change.
- **Listeners:** a store that implements `IJobListener` gets no events by itself. Register it with `AddJobListener`.
- **After a run has started,** end it with `TriggeredJobComplete`, never with `ReleaseAcquiredTrigger`.

To keep triggers and report their state like the shipped stores, use `StoredTriggerState` and `TriggerStateResolver.Resolve`. For the whole contract, see [Write a job store](../extend/job-store.md).

## Database delegates

If you derive from `StdAdoDelegate`, you inherit most new members. The compiler shows what is left.

### Limit the number of rows

3.x had four statements to pick up triggers, and each had a method to override. Now you say once where the database wants its limit:

```diff lang=csharp
- protected override string GetSelectNextTriggerToAcquireSql(int maxCount)
- {
-     return SqlSelectNextTriggerToAcquire + " LIMIT " + maxCount;
- }
+ protected override SqlRowLimit GetRowLimit(int count)
+ {
+     return SqlRowLimit.AtStatementEnd("LIMIT", count);
+ }
```

| `SqlRowLimit` | For |
|---|---|
| `AtStatementEnd("LIMIT", count)` | PostgreSQL, MySQL, SQLite |
| `AtStatementEnd("ROWS", count)` | Firebird |
| `InProjection("TOP", count)` | SQL Server |
| `InEnclosingSelect("rownum", count)` | Oracle |
| `Unlimited` | The default: no limit |

### Methods of StdAdoDelegate

| 3.x | 4.x |
|---|---|
| `GetSelectNextTriggerToAcquireSql(int)` | Takes a `TriggerAcquisitionSqlShape`. Override it only for more than a limit |
| `GetSelectNextTriggerToAcquireWithExecutionGroupSql`, `…WithPreferredNodeSql`, `…WithPreferredNodeOnlySql` | Gone. Delete the overrides |
| `GetSelectNextMisfiredTriggersInStateToAcquireSql` | `GetSelectMisfiredTriggersToRecoverSql` |
| `Supports…Column`, `Has…Column`, `VerifyTriggersTableReachable` | Gone. The columns are [required](schema/from-3x.md) |
| `ReadBytesFromBlob(IDataReader, …)` | Takes a `DbDataReader` |
| `ToSqlLikeClause<T>(GroupMatcher<T>)` | Override `ToSqlLikeClause(StringOperator, string)` |
| Date and time conversions | No longer virtual. The boolean ones are |
| Constants of the base class | `AdoConstants.…`, a static class. `StdAdoConstants` is internal |

If your statement to pick up triggers does not leave out `ExcludedJobTypeNames`, return `false` from `FiltersAcquisitionJobTypeExclusions`. The store then does it for you.

### Members of IDriverDelegate

| 3.x | 4.x |
|---|---|
| `DelegateInitializationArgs` | `DriverDelegateContext`. `InstanceName` is `SchedulerName` |
| Trigger states as strings | `StoredTriggerState` |
| `oldState1`, `oldState2`, `oldState3` | One collection. It must not be empty |
| `instanceName` parameters | `instanceId` |
| `SelectTriggerStatus`, `TriggerStatus` | `SelectTriggerHeader`, `StoredTriggerHeader` |
| `SelectTriggerToAcquire` | `SelectTriggersToAcquire(TriggerAcquisitionCriteria)` |
| `SelectTriggersInGroup` | `SelectTriggerKeysInGroup` |
| `SelectJobsInGroup` | `SelectJobKeysInGroup` |
| `SelectTriggerNamesForJob` | `SelectTriggerKeysForJob` |
| `SelectNumTriggersForJob` | `CountTriggersForJob` |
| `SelectCalendars` | `SelectCalendarNames` |
| `SelectTriggerGroups(conn, matcher)` | `SelectTriggerGroupNames(conn, matcher)` |
| `DeleteFiredTriggers(conn, instanceId)` | `DeleteFiredTriggers(conn, FiredTriggerQuery)` |
| `DeletePausedTriggerGroup(conn, groupName)` | Takes a `GroupMatcher<TriggerKey>` |
| `UpdateFiredTrigger` | `ApplyTriggerFired(TriggerFiredUpdate)` |
| `UpdateTriggerPreferredNode` | `UpdateTriggerPreferredNodeConditional`, with a `PreferredNodeTransition` |
| `IsJobCurrentlyExecuting(jobName, jobGroup)` | Takes a `JobKey` |
| `IsTriggerCurrentlyExecuting(name, group)` | Takes a `TriggerKey`. The state is read with `SelectTriggerStateWithExecuting` |
| `SelectJobForTrigger(…, loadJobType = true)` | You must pass `loadJobType` |
| `TriggerAcquireResult.TriggerName`, `.TriggerGroup` | `.TriggerKey` |
| `new SchedulerStateRecord { … }` | `new SchedulerStateRecord(id, timestamp, interval)` |

`AdoConstants.StatePausedBlocked` is `StoredTriggerState.PausedBlocked`, and so on for the others. The database holds the same text as before. Convert with `StoredTriggerStates.ToStoredValue` and `FromStoredValue`.

- **`ApplyTriggerFired` replaces several statements.** The store writes with it when a job starts. If you overrode `UpdateTrigger` or `TriggerExists` for that moment, move the change here.
- **`ValidateSchema` and `CreateSchema`** are part of the interface. Without `StdAdoDelegate`, write both. A `ValidateSchema` that returns `0` checks nothing.

For the steps to write one from the start, see [Support another database](../extend/database.md).

## Trigger persistence delegates

| 3.x | 4.x |
|---|---|
| `Initialize(tablePrefix, schedulerName, dbAccessor)` | `Initialize(TriggerPersistenceDelegateContext)` |
| `SimplePropertiesTriggerPersistenceDelegateSupport` | `SimplePropertiesTriggerPersistenceDelegateBase` |
| Properties set on `SimplePropertiesTriggerProperties` | An object initializer: the type is a record |
| `quartz.jobStore.driverDelegateInitString` | Still read. In code: `store.UseTriggerPersistenceDelegate<T>()` |

See [Store a custom trigger type](../extend/trigger-type.md).

## Lock handlers

| 3.x | 4.x |
|---|---|
| `ISemaphore` | `ILockHandler` |
| `ObtainLock(…, string lockName, …)` | `AcquireLock(…, SchedulerLock lockKind, …)` |
| `ReleaseLock(…, string lockName, …)` | `ReleaseLock(…, SchedulerLock lockKind, …)` |
| `ITablePrefixAware` | `Initialize(LockHandlerContext)` |
| `DBSemaphore` | `DbLockHandler` |
| `StdRowLockSemaphore` | `SelectForUpdateLockHandler` |
| `PostgreSQLRowLockSemaphore` | `PostgreSqlSelectForUpdateLockHandler` |
| `UpdateLockRowSemaphore` | `UpdateRowLockHandler` |
| `UpdateLockRowSemaphoreMOT` | `SqlServerMemoryOptimizedUpdateRowLockHandler` |
| `SimpleSemaphore` | Internal. It is the default for a single server |
| `RedisSemaphore` | `RedisLockHandler`: call [`UseRedisLockHandler`](../stores/redis-locks.md) |
| `DBSemaphore.Sql` | `LockSql`. Pass it and `InsertSql` to the constructor |
| `MaxRetry`, `RetryPeriod` setters | Only in an object initializer |

`quartz.jobStore.lockHandler.type` still accepts the old names, and logs a warning. The names of the locks in the database did not change.

```diff lang=csharp
- public sealed class ConsulSemaphore : ISemaphore, ITablePrefixAware
+ public sealed class ConsulLockHandler : ILockHandler
  {
-     public string TablePrefix { get; set; } = "";
-     public string? SchedName { get; set; }
+     private string schedulerName = "";
+
+     public void Initialize(LockHandlerContext context)
+     {
+         schedulerName = context.SchedulerName;
+     }
```

:::caution[Throw when the wait is canceled]
`AcquireLock` returns `false` only when the caller has the lock already. If your handler returns `false` after a cancellation, the store works without a lock. Let the `OperationCanceledException` through, and throw a `LockException` when you cannot get the lock.
:::

- `Shutdown` is new, and has a default. Close there what the handler opened.
- These keys are refused, because the handler gets the values from the store: `quartz.jobStore.lockHandler.tablePrefix`, `.schedName` and `.schedulerName`.

See [Write a lock handler](../extend/lock-handler.md).

## Connections

There is no connection manager. The container holds one `IDbProvider` for each scheduler.

| 3.x | 4.x |
|---|---|
| `DBConnectionManager.Instance.AddConnectionProvider(name, provider)` | `store.UseConnectionProvider<T>()` or `store.UseConnectionProvider(_ => provider)` |
| `GetDbProvider(name)` | Resolve `IDbProvider`. For a named scheduler, the key is its name |
| `GetConnection(name)` | `provider.CreateConnection()` |
| `GetDbMetadata(name)` | `provider.Metadata` |
| `Shutdown(name)` | `provider.Shutdown()` |
| `IDbProvider.Initialize()`, `ConnectionString` setter | Gone. Use the constructor |
| `DbProvider.RegisterDbMetadata` | [`UseGenericDatabase`](../stores/drivers.md) |

`ConnectionAndTransactionHolder` has a public constructor with an `ownsResources` parameter. Pass `false` for a connection you borrowed, and the holder leaves it open. `Commit` and `Rollback` are internal.

## Other parts

| 3.x | 4.x |
|---|---|
| `IThreadPool.RunInThread(Func<Task>)` | `TryRun(Func<ValueTask>, CancellationToken)` |
| `IThreadPool.BlockForAvailableThreads()` | `WaitForAvailableThreads(CancellationToken)` |
| `IThreadPool.InstanceId`, `InstanceName` setters | Gone |
| `TaskSchedulingThreadPool.ThreadCount` | `MaxConcurrency` |
| `IObjectSerializer.DeSerialize` | `Deserialize` |
| `IObjectSerializer.Initialize()` | Gone. Use the constructor |
| `ITypeLoadHelper` | `ITypeLoader` |
| `ISchedulerSignaler.NotifySchedulerListenersError(message, exception)` | Takes a `SchedulerErrorContext` |
| `new TriggerFiredBundle(…)` | An object initializer: the type is a record |
| `IInstanceIdGenerator.GenerateInstanceId`, a `Task<string?>` | A `ValueTask<string>`, never null |

## Next

- [Extension points](../extend/index.md)
- [Find a 3.x name](names.md)
- [Upgrade a 3.x database](database.md)
