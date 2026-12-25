---
title: Write a lock handler
description: Let the servers of a cluster take turns with a lock outside the Quartz tables.
moved_from: [/how-tos/lock-handler/]
---

A cluster normally locks a row in the table `QRTZ_LOCKS`, and needs nothing else. Write a handler only if you want the lock somewhere else. For Redis, there is [one already](../stores/redis-locks.md).

This handler uses a lease service:

<!-- snippet: sample_extend_lock_handler_handler -->
```csharp
public sealed class LeaseLockHandler(ILeaseService leases) : ILockHandler
{
    private readonly ConcurrentDictionary<(Guid, SchedulerLock), ILease> held = new();
    private string schedulerName = "";

    public bool RequiresConnection => false;

    public void Initialize(LockHandlerContext context)
    {
        schedulerName = context.SchedulerName;
    }

    public async ValueTask<bool> AcquireLock(
        Guid requestorId,
        ConnectionAndTransactionHolder? conn,
        SchedulerLock lockKind,
        CancellationToken cancellationToken = default)
    {
        if (held.ContainsKey((requestorId, lockKind)))
        {
            return false; // this requestor has it already
        }

        // waits until the lease is free, and throws when it cannot get it
        held[(requestorId, lockKind)] = await leases.Acquire(
            $"{schedulerName}/{lockKind}", cancellationToken);
        return true;
    }

    public async ValueTask ReleaseLock(
        Guid requestorId,
        SchedulerLock lockKind,
        CancellationToken cancellationToken = default)
    {
        if (held.TryRemove((requestorId, lockKind), out ILease? lease))
        {
            await lease.Release(cancellationToken);
        }
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_extend_lock_handler_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UsePostgres(connectionString);
    store.UseClustering();
    store.UseLockHandler<LeaseLockHandler>();
}));
```
<!-- endSnippet -->

:::danger[Every server needs the same handler]
Servers with different handlers do not lock each other out, and the same trigger can then run twice. Stop all servers to change the handler.
:::

## The rules {#rules}

**`AcquireLock` returns `true` when this call took the lock.** The store then releases it, once.

**It returns `false` only when the same requestor already holds it.** An operation inside another one asks again with the same `requestorId`. If you returned `true` there, the inner operation would release the lock of the outer one. Only a handler that counts may do that.

**In every other case it throws:**

| What happened | Throw |
|---|---|
| The lock was refused, or the wait took too long | `LockException` |
| The token was canceled | `OperationCanceledException` |

:::danger[Never return false after a cancellation]
The store reads `false` as "I have the lock", and works without one.
:::

**A failed attempt leaves nothing behind.** Release what you had already taken before you throw.

**`ReleaseLock` does not throw** when the requestor does not hold the lock. Log a warning.

**A lease must outlast the work.** If it can expire, renew it while it is held. Otherwise a second server gets in while the first is still writing.

## The two locks {#locks}

| `SchedulerLock` | Protects | Name in the table |
|---|---|---|
| `TriggerAccess` | Changes to jobs, triggers and calendars, and some of the runs | `TRIGGER_ACCESS` |
| `StateAccess` | The check-in of servers and the takeover of a failed one | `STATE_ACCESS` |

They must be independent: one requestor can hold one while another holds the other. Always include the name of the scheduler in the key, since other schedulers have locks of their own.

Most runs take no lock at all (4.6 and later). [Lock-free firing](../operations/locking.md) lists what does.

## The other members {#members}

| Member | Meaning |
|---|---|
| `RequiresConnection` | `false`: the store opens its connection after it has the lock, and `conn` can be `null`. `true`: you get the connection, to lock in the database |
| `Initialize` | Called once, before the first lock |
| `Shutdown` | Called once at the end. Close what you opened. An exception is only logged |

`Initialize` and `Shutdown` are optional. `Initialize` gives you a `LockHandlerContext`:

| Property | Meaning |
|---|---|
| `SchedulerName`, `InstanceId` | The scheduler, and this server |
| `TablePrefix` | For a lock in the database |
| `TimeProvider` | Wait with this, so that tests can control the time |
| `CommandTimeout` | [Time limit](../operations/timeouts.md) for a statement |
| `LockWaitWarningThreshold` | Warn about a wait longer than this. `null` when it is off |
| `LoggerFactory` | For your log |

The store measures each wait in the metric `quartz.jobstore.lock.wait.duration`. You do not have to.

## Lock a row in another way {#row-lock}

For a different SQL statement, derive from a handler that Quartz has:

| Class | Locks with |
|---|---|
| `SelectForUpdateLockHandler` | `SELECT … FOR UPDATE` |
| `PostgreSqlSelectForUpdateLockHandler` | The same, for PostgreSQL |
| `UpdateRowLockHandler` | An `UPDATE` that changes nothing. Tries again after an error |
| `DbLockHandler` | Your own code, in `ExecuteSql` |

`DbLockHandler` handles nested requests, the table prefix and slow-wait warnings. In `ExecuteSql`, take the lock and return, or throw. Insert the row if it is missing. If the error has ended the transaction, do not try again: throw, and the store repeats the whole operation.

For memory-optimized tables in SQL Server, do not write one. Register `SqlServerMemoryOptimizedUpdateRowLockHandler` on every server, and in every process that only [observes](../dashboard/database.md) the cluster.

## Which handler is used {#choice}

| Your setup | Handler |
|---|---|
| SQLite | Always its own. Yours is replaced |
| You registered one | Yours. `SelectWithLockSql` is ignored |
| A cluster, `AcceptEnlistedTransactions` or `UseDbLocks` | A row in `QRTZ_LOCKS` |
| Anything else | A lock in memory. One server needs no more |

The log says at startup which one it is: event 3048 for yours, 3006 or 3007 for one of Quartz.

:::caution[Not with your own transactions]
With `AcceptEnlistedTransactions`, a lock outside the database is released before you commit. Another server can then act on data that it cannot see yet. The store logs a warning at startup.
:::

## Test it {#test}

You do not need a scheduler:

- Acquire twice with the same `requestorId`. The second call returns `false`.
- Acquire with a canceled token. It throws, and another requestor can take the lock afterwards.
- Hold the lock, and let a second requestor wait. It gets the lock after the release, not before.

## Next

- [Clustering](../operations/clustering.md)
- [Redis locks](../stores/redis-locks.md)
- [A lock held by a dead connection](../operations/stale-locks.md)
