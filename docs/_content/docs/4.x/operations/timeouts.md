---
title: Database timeouts and retries
description: Limit how long Quartz waits for its database, and know what it retries by itself.
---

Set `CommandTimeout`. It limits every statement of the job store, including the wait for the cluster's lock:

<!-- snippet: sample_operations_timeouts_command -->
```csharp
q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.UseClustering();
    store.ConfigureStore(options =>
    {
        options.StoreJobDataAsStrings = true;
        options.CommandTimeout = TimeSpan.FromSeconds(15);
    });
});
```
<!-- endSnippet -->

Without it, each statement gets the default of your database driver, usually 30 seconds. A short value turns a stall into a quick retry. A value that is too short fails statements that are only slow. 15 to 30 seconds suits most databases.

Set it here and not in the connection string: not every driver has a keyword for it.

## Options

All are on `AdoJobStoreOptions`:

| Option | Default | What it does |
|---|---|---|
| `CommandTimeout` | The driver's | Limit for one statement, rounded up to whole seconds |
| `MaxTransientRetries` | `3` | How often a passing failure is retried |
| `TransientRetryInterval` | 1 second | The pause between those retries |
| `DbRetryInterval` | 15 seconds | The pause after any other failure, such as a database that is down |
| `LockWaitWarningThreshold` (4.1) | 30 seconds | Logs warning `3716` when a lock takes longer. `null` turns it off |
| `MaxConsecutiveFireFailures` | `5` | Failures in a row after which a trigger is put in `ERROR`. `0` turns it off |

## What is retried

Quartz retries failures that pass by themselves:

- deadlocks and serialization failures
- everything the driver marks as transient
- the transient error numbers of SQL Server
- busy, locked and I/O errors of SQLite

A statement that ran into `CommandTimeout` is retried at once where the driver reports it as a `TimeoutException` or as transient. SQL Server does not, because the statement may have been committed. Quartz logs that failure and goes on with its next round.

Add your own when a driver does not recognize one:

<!-- snippet: sample_operations_timeouts_transient -->
```csharp
store.ConfigureStore(options => options.IsTransient = exception =>
    exception.GetBaseException() is IOException);
```
<!-- endSnippet -->

The function gets the exception of the store, so use `GetBaseException()` to reach the one of the driver. It can add retries but not remove one.

When the database is down for longer, the scheduler keeps trying and continues when it is back. Runs it missed are [misfires](../triggers/misfires.md).

:::caution[A long outage in a cluster]
A node that cannot check in looks dead to the others, which take over its work while it may still be running. See [Check-in and failover](failover.md).
:::

## A trigger that cannot fire

A trigger can fail to fire when the database rejects its update, or when a calendar or trigger type of your own throws. The other triggers fire normally. This one is tried again, and after five failures in a row it is put in `ERROR` (4.4 and later).

1. Find the cause in the log: warning `3049` for each failure and error `3050` for the last. The in-memory store logs `2008` and `2009`. A failure in misfire handling counts too, and logs `3603`, or `2010` in memory.
2. Fix it.
3. Call [](api:Quartz.IScheduler.ResetTriggerFromErrorState), or reset the trigger on the dashboard.

In a cluster, each node counts for itself.

## Timeouts in misfire handling

The log shows timeouts from the misfire handler every minute, or `More misfired triggers remain to be processed` again and again. Try these in order:

1. Check that the database has the current [indexes](../stores/schema.md). A missing one is the most common cause.
2. Lower `MaxMisfiresToHandleAtATime` from its default of 20. Quartz then does the same work in shorter transactions.
3. Raise `CommandTimeout` if the statements are slow and not blocked.
4. Raise `MisfireThreshold` from one minute if your jobs may start later than that.

A scheduler without clustering handles *all* misfires in one transaction when it starts. Only the indexes and `CommandTimeout` help there.

## Out of connections

Errors that say the connection pool is exhausted mean it is too small. [Size the pools](sizing.md) has the numbers.

## Next

- [A lock held by a dead connection](stale-locks.md): when every node waits
- [Database store options](../reference/configuration/database.md)
- [Nothing is firing](diagnose.md)
