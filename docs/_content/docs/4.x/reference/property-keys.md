---
title: quartz.* property keys
description: Which typed option each flat quartz.* key sets, for configuration that comes from Quartz.NET 3.x.
---

Your `quartz.*` keys from 3.x still work, so you can upgrade first and change the configuration later. For anything new, use the [typed options](configuration/index.md): the compiler and the start check them.

Pass the keys as a `NameValueCollection`:

<!-- snippet: sample_reference_property_keys_bag -->
```csharp
services.AddQuartz(properties, q => q.AddDeclaredJobs());
```
<!-- endSnippet -->

In `appsettings.json`, they go into the section `Quartz`, such as `"quartz.scheduler.instanceName": "Digest"`. The nested form of a key works too: `quartz.plugin.NAME.type` is `Plugin:NAME:Type`.

- Durations are milliseconds (`30000`) or `00:00:30`.
- Upper and lower case do not matter, except in names you chose.
- If code and a key set the same thing, code wins.
- An unknown key in the collection is an error, as is an unknown `quartz.jobStore.*` key with a database store. `quartz.checkConfiguration` = `false` allows both.

In the tables, `NAME` and `GROUP` stand for a name you chose.

## Scheduler

| Key | Option |
|---|---|
| `quartz.scheduler.instanceName` | `Scheduler:InstanceName` |
| `quartz.scheduler.instanceId` | `Scheduler:InstanceId`. `AUTO` and `SYS_PROP` set `GenerateInstanceId` |
| `quartz.scheduler.instanceIdGenerator.type` | `UseInstanceIdGenerator<T>()` |
| `quartz.scheduler.idleWaitTime` | `Scheduler:IdleWaitTime` |
| `quartz.scheduler.batchTriggerAcquisitionMaxCount` | `Scheduler:MaxBatchSize` |
| `quartz.scheduler.batchTriggerAcquisitionFireAheadTimeWindow` | `Scheduler:BatchTriggerAcquisitionFireAheadTimeWindow` |
| `quartz.scheduler.interruptJobsOnShutdown` | `Scheduler:ShutdownJobInterruption` = `WhenNotWaitingForJobs` |
| `quartz.scheduler.interruptJobsOnShutdownWithWait` | The same = `WhenWaitingForJobs`. Both keys: `Always` |
| `quartz.scheduler.defaultMisfireHandling` | `Scheduler:DefaultMisfireHandling` |
| `quartz.scheduler.defaultTimeZone` | `Scheduler:DefaultTimeZone` |
| `quartz.scheduler.servedExecutionGroups` | `Scheduler:ServedExecutionGroups`, with commas |
| `quartz.scheduler.refusedExecutionGroups` | `Scheduler:RefusedExecutionGroups`, with commas |
| `quartz.scheduler.existingTriggers` | `Scheduling:ExistingTriggers` |
| `quartz.scheduler.pruneUndeclaredInGroups` | `Scheduling:PruneUndeclaredInGroups`, with commas |
| `quartz.scheduler.jobFactory.type` | `UseJobFactory<T>()` |
| `quartz.scheduler.typeLoadHelper.type` | `UseTypeLoader<T>()` |
| `quartz.context.key.NAME` | `Scheduler:Context:NAME` |
| `quartz.threadPool.maxConcurrency`, `quartz.threadPool.threadCount` | `ThreadPool:MaxConcurrency` |
| `quartz.threadPool.type` | `UseThreadPool<T>()` |
| `quartz.executionLimit.GROUP` | `ExecutionLimit:GROUP` |
| `quartz.clusterExecutionLimit.GROUP` | `ClusterExecutionLimit:GROUP` |
| `quartz.timeProvider.type` | `UseTimeProvider(…)` |
| `quartz.plugin.NAME.type` | `AddPlugin<T>()`, or the plugin's own method |
| `quartz.serializer.type` | `stj` or `json` (built in), or `newtonsoft`: `UseNewtonsoftJsonSerializer()` |

## Job store

| Key | Option under `JobStore:` |
|---|---|
| `quartz.jobStore.type` | `UsePersistentStore()` or `UseInMemoryStore()`. For `JobStoreCMT`, also `store.UseAmbientTransactions()`. For your own, `UseJobStore<T>()`, or `UsePersistentStore<T>(…)` if it uses a database |
| `quartz.jobStore.dataSource` | `DataSource` |
| `quartz.jobStore.tablePrefix` | `TablePrefix` |
| `quartz.jobStore.useProperties` | `StoreJobDataAsStrings` |
| `quartz.jobStore.driverDelegateType` | Set by `UseSqlServer()` and the like, or `UseDriverDelegate<T>()` |
| `quartz.jobStore.driverDelegateInitString` | `UseTriggerPersistenceDelegate<T>()`, for your own trigger types |
| `quartz.jobStore.schemaProvisioning` | `SchemaProvisioning` |
| `quartz.jobStore.performSchemaValidation` | `SchemaProvisioning`: `true` is `Validate`, `false` is `None` |
| `quartz.jobStore.executionHistory` | `ExecutionHistory` |
| `quartz.jobStore.misfireThreshold` | `MisfireThreshold` |
| `quartz.jobStore.misfireHandlerFrequency` | `MisfireHandlerFrequency` |
| `quartz.jobStore.maxMisfiresToHandleAtATime` | `MaxMisfiresToHandleAtATime` |
| `quartz.jobStore.maxConsecutiveFireFailures` | `MaxConsecutiveFireFailures` |
| `quartz.jobStore.recoverFiringsCancelledByShutdown` | `RecoverFiringsCancelledByShutdown` |
| `quartz.jobStore.commandTimeout` | `CommandTimeout`. `0` is the driver's default |
| `quartz.jobStore.maxTransientRetries` | `MaxTransientRetries` |
| `quartz.jobStore.transientRetryInterval` | `TransientRetryInterval` |
| `quartz.jobStore.dbRetryInterval` | `DbRetryInterval` |
| `quartz.jobStore.retryableActionErrorLogThreshold` | `RetryableActionErrorLogThreshold` |
| `quartz.jobStore.makeThreadsDaemons` | `UseBackgroundThreads` |

### Locks and transactions

| Key | Option under `JobStore:` |
|---|---|
| `quartz.jobStore.useDBLocks` | `UseDbLocks` |
| `quartz.jobStore.lockFreeFiringRounds` | `LockFreeFiringRounds` |
| `quartz.jobStore.lockOnInsert` | `LockOnInsert` |
| `quartz.jobStore.acquireTriggersWithinLock` | `AcquireTriggersWithinLock` |
| `quartz.jobStore.doubleCheckLockMisfireHandler` | `DoubleCheckLockMisfireHandler` |
| `quartz.jobStore.selectWithLockSQL` | `SelectWithLockSql` |
| `quartz.jobStore.lockHandler.type` | `UseLockHandler<T>()` |
| `quartz.jobStore.txIsolationLevelSerializable` | `TransactionIsolationLevel`: `true` is `Serializable` |
| `quartz.jobStore.acceptEnlistedTransactions` | `AcceptEnlistedTransactions` |
| `quartz.jobStore.openConnection` | `OpenConnection` |

### Cluster

| Key | Option under `JobStore:` |
|---|---|
| `quartz.jobStore.clustered`, `quartz.jobStore.clustering.enabled` | `Clustering:Enabled` |
| `quartz.jobStore.clusterCheckinInterval`, `quartz.jobStore.clustering.checkinInterval` | `Clustering:CheckinInterval` |
| `quartz.jobStore.clusterCheckinMisfireThreshold`, `quartz.jobStore.clustering.checkinMisfireThreshold` | `Clustering:CheckinMisfireThreshold` |
| `quartz.jobStore.clusterObserver` | `ClusterObserver` |

## Connection

| Key | Option |
|---|---|
| `quartz.dataSource.NAME.provider` | `DataSource:NAME:Provider` |
| `quartz.dataSource.NAME.connectionString` | `DataSource:NAME:ConnectionString` |
| `quartz.dataSource.NAME.connectionStringName` | `DataSource:NAME:ConnectionStringName` |
| `quartz.dataSource.NAME.connectionProvider.type` | [Your own connection provider](../stores/drivers.md#create-the-connections-yourself) |
| `quartz.dbprovider.NAME.productName` and others | [Another driver](../stores/drivers.md#use-another-driver) |

## Settings of a component

A key that has the prefix of a component and the name of one of its properties sets that property. Examples are `quartz.plugin.NAME.fileNames` and `quartz.serializer.registerTriggerConverters`.

In a [trimmed or native app](../configuration/native-aot.md), these keys are refused, and so are the keys that name a class. Built-in values such as `stj` still work.

## Keys that no longer work

The start fails with a message if one of these is present:

| Key | Instead |
|---|---|
| `quartz.scheduler.proxy`, `quartz.scheduler.exporter` | Remoting is gone. Use the [HTTP API](../http-api/index.md) |
| `quartz.scheduler.threadName`, `quartz.scheduler.makeSchedulerThreadDaemon` | Remove it |
| `quartz.jobListener.NAME.type` | `AddJobListener<T>()`, see [Listeners](../jobs/listeners.md) |
| `quartz.triggerListener.NAME.type` | `AddTriggerListener<T>()` |
| `quartz.jobStore.lockHandler.tablePrefix` | `quartz.jobStore.tablePrefix` |
| `quartz.jobStore.lockHandler.schedName`, `quartz.jobStore.lockHandler.schedulerName` | `quartz.scheduler.instanceName` |

`quartz.threadExecutor` is accepted and does nothing. The value `binary` for `quartz.serializer.type` is refused: see [Binary job data](../upgrade/binary-job-data.md).

## Next

- [Configuration options](configuration/index.md): defaults and allowed values
- [Upgrade](../upgrade/index.md)
- [Configure from appsettings.json](../configuration/json.md)
