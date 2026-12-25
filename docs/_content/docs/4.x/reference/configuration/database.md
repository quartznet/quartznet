---
title: Database store options
description: Options of the database store, its connection and its cluster, with defaults and allowed values.
---

Most apps set a connection string and leave the rest. [Set up a database store](../../stores/database.md) shows that. This page is for looking up a single option.

<!-- snippet: sample_reference_configuration_database_store -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);

    store.ConfigureStore(options =>
    {
        options.StoreJobDataAsStrings = true;
        options.CommandTimeout = TimeSpan.FromSeconds(20);
    });

    store.UseClustering(cluster =>
        cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(20));
}));
```
<!-- endSnippet -->

In `appsettings.json`, the same options are:

```json title="appsettings.json"
{
  "Quartz": {
    "JobStore": {
      "StoreJobDataAsStrings": true,
      "CommandTimeout": "00:00:20",
      "Clustering": {
        "Enabled": true,
        "CheckinMisfireThreshold": "00:00:20"
      }
    }
  }
}
```

The file cannot choose the store: call `UsePersistentStore` in code as well.

## Store

[](api:Quartz.AdoJobStoreOptions), section `Quartz:JobStore`.

| Option | Default | Meaning |
|---|---|---|
| `TablePrefix` | `QRTZ_` | Start of each table name. May include a schema, such as `jobs.QRTZ_` |
| `SchemaProvisioning` | `Validate` | Check the [tables](../../stores/schema.md) at the start. `CreateIfMissing` creates them, `None` does nothing |
| `StoreJobDataAsStrings` | `false` | Job data holds only strings, stored as names and values |
| `ExecutionHistory` (4.2 and later) | `false` | Keep the [history](../../operations/history.md) in this database. Set by `UseExecutionHistory()` |
| `DataSource` | Set for you | Name of the connection to use |

### Misfires and failures

| Option | Default | Meaning |
|---|---|---|
| `MisfireThreshold` | 1 min | How late a run may start before it counts as [misfired](../../triggers/misfires.md). At least 1 ms |
| `MisfireHandlerFrequency` | As above | How often to look for misfired triggers |
| `MaxMisfiresToHandleAtATime` | `20` | Triggers handled in one transaction. At least 1 |
| `MaxConsecutiveFireFailures` (4.4 and later) | `5` | After so many failures in a row to fire a trigger, for example because its calendar throws, it goes to `ERROR`. Database outages and short errors do not count. `0` never gives up |
| `RecoverFiringsCancelledByShutdown` (4.4 and later) | `false` | Run a job again that a shutdown canceled, if it asks for recovery |

### Database errors

| Option | Default | Meaning |
|---|---|---|
| `CommandTimeout` | The driver's | Limit for one command, rounded up to whole seconds |
| `MaxTransientRetries` | `3` | Retries after a deadlock or a similar short error |
| `TransientRetryInterval` | 1 s | Wait between those retries |
| `DbRetryInterval` | 15 s | Wait before trying again when the database is away |
| `RetryableActionErrorLogThreshold` | `4` | Log an error at every so many failed tries. At least 1 |
| `IsTransient` | Built in | Your own test for a short error. Only in code |

### Locks and transactions

The defaults are right for nearly every app. Read [Locking](../../operations/locking.md) before you change one.

| Option | Default | Meaning |
|---|---|---|
| `LockFreeFiringRounds` (4.6 and later) | `true` | Take triggers without the cluster lock |
| `UseDbLocks` | `false` | Lock in the database rather than in the process. Clustering turns it on, and so does `UseClusterObserver()` (4.11 and later) |
| `LockOnInsert` | `true` | Take the lock to add a job or trigger |
| `AcquireTriggersWithinLock` | `false` | Take the lock to pick triggers |
| `DoubleCheckLockMisfireHandler` | `true` | Look for misfires before taking the lock |
| `LockWaitWarningThreshold` (4.1 and later) | 30 s | Log warning `3716` after waiting this long for a lock. `null` turns it off |
| `SelectWithLockSql` | The dialect's | Your own SQL for the lock |
| `TransactionIsolationLevel` | `ReadCommitted` | `Serializable` on SQLite. Any other level brings the lock back to every round |
| `AcceptEnlistedTransactions` | `false` | [Schedule in your own transaction](../../stores/transactions.md) |
| `EnlistmentSource` (4.8 and later) | None | Where that transaction comes from. Only in code |
| `OpenConnection` | `false` | Open the connection for you. Only for the store with ambient transactions |
| `UseBackgroundThreads` | `false` | The store's own threads do not keep the process alive |

On SQL Server, rounds go without the lock only in a cluster of two or more live nodes, all on 4.7 or later, and with the database setting `READ_COMMITTED_SNAPSHOT` on.

## Cluster

[](api:Quartz.ClusteringOptions), section `Quartz:JobStore:Clustering`. See [Clustering](../../operations/clustering.md).

| Option | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Set by `UseClustering()` |
| `CheckinInterval` | 7.5 s | How often a node reports that it is alive |
| `CheckinMisfireThreshold` | 7.5 s | How much later than that a node may report before others take over its jobs |

- Use the same values on every node.
- `"Enabled": false` in the file together with `UseClustering()` in code stops the start. Remove the call to turn clustering off.

`ClusterObserver` (4.9.2 and later, default `false`) belongs to the section `JobStore`: this process [only schedules](../../configuration/schedule-only.md) and never runs jobs. Call `UseClusterObserver()` to set it.

## Connection

[](api:Quartz.DataSourceOptions), section `Quartz:DataSource:<name>`. The name is that of the scheduler, or `quartz` for a scheduler without a name. To choose another, call `store.UseDataSource("name")` before `UseSqlServer` and the like.

| Option | Default | Meaning |
|---|---|---|
| `Provider` | Set by `UseSqlServer` and the like | Name of the driver |
| `ConnectionString` | None | Wins over the next one |
| `ConnectionStringName` | None | An entry of `ConnectionStrings` |
| `UseRegisteredDataSource` | `false` | Take the [`DbDataSource`](../../stores/drivers.md#use-a-registered-dbdatasource) from the service container. Wins over both connection strings |
| `DataSourceServiceKey` | None | The key of that `DbDataSource`. Only in code |
| `DataSourceFactory` | None | A function that returns it. Only in code |

Names for `Provider`:

| Database | Name |
|---|---|
| SQL Server | `SqlServer` |
| PostgreSQL | `Npgsql` |
| MySQL, MariaDB | `MySqlConnector`, `MySql` |
| Oracle | `OracleODPManaged` |
| SQLite | `SQLite-Microsoft`, `SQLite` |
| Firebird | `Firebird` |

[Database drivers and connections](../../stores/drivers.md) says which package each needs, and how to use another one.

## Next

- [Set up a database store](../../stores/database.md)
- [Clustering](../../operations/clustering.md)
- [Database timeouts](../../operations/timeouts.md)
- [All other options](index.md)
