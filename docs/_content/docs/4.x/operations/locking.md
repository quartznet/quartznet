---
title: Lock-free firing
description: How the nodes of a cluster fire side by side, and what makes them take turns.
---

Nodes claim and fire most triggers without waiting for each other (4.6 and later). This is on by default. On SQL Server, you must [set one database option](#sql-server).

A node picks up due triggers in rounds. Some rounds need the lock of the whole cluster, `TRIGGER_ACCESS`, and then nodes take turns. You need this page only when many triggers fire at once and nodes wait for that lock.

## What takes the lock

The metric `quartz.trigger.acquisition.duration` has the tag `quartz.jobstore.lock`: `none` or `TRIGGER_ACCESS`. For a locked round, `quartz.jobstore.lock.reason` says why.

These come from your jobs, and are the price of a guarantee you asked for:

| Reason | Cause |
|---|---|
| `serial_job` | A due job has `[DisallowConcurrentExecution]` |
| `overlap_policy` | A due trigger has the [overlap policy](../triggers/overlap.md) `Skip`, `BufferOne` or `CancelPrevious`, or measures its interval from completion |
| `cluster_limit` | This node has a [cluster-wide limit](cluster-limits.md). It locks every round |

These you can change:

| Reason | What to do |
|---|---|
| `read_committed_snapshot_off` | [Turn the option on](#sql-server) |
| `older_peer` | Finish the [rolling update](rolling-updates.md). All nodes must be 4.6 or later, on SQL Server 4.7. Also seen until the node has checked in |
| `isolation_level` | Leave `TransactionIsolationLevel` unset |
| `acquire_within_lock` | Leave `AcquireTriggersWithinLock` off |
| `option_off` | Leave `LockFreeFiringRounds` on |
| `delegate` | Your own driver delegate has to [turn it on](../extend/database.md#fire-on-acquire) |

These pass by themselves, or are normal:

| Reason | Cause |
|---|---|
| `contention` | Nodes reached for the same triggers. Rounds take the lock until the backlog is gone, or for two seconds at a time |
| `hysteresis` | The previous round needed the lock |
| `definition_changed` | A job or trigger changed during the round |
| `no_live_peer` | SQL Server with a single node, which is faster with the lock |
| `lock_all_operations` | SQLite |

Event 3056 says at startup whether your configuration allows lock-free rounds.

## SQL Server

A round without the lock needs three things. Otherwise it takes the lock and still works.

- The database has `READ_COMMITTED_SNAPSHOT` on.
- At least two nodes are alive.
- All nodes run 4.7 or later.

```sql
ALTER DATABASE CURRENT
  SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
```

:::caution
This ends open transactions, and it changes how every application reads this database. Run it in a quiet moment, and restart the schedulers after it. [Tables and indexes](../stores/schema.md) has more about it.
:::

## Reduce waiting

In this order:

1. **Look at the wait.** `quartz.jobstore.lock.wait.duration` measures it. A few milliseconds are fine.
2. **Remove what you do not need.** One serial job makes the whole round take the lock, also for the other triggers in it. Use `[DisallowConcurrentExecution]` only where an overlap does harm.
3. **Spread the fire times.** Many jobs at exactly midnight compete. `H` in a [cron expression](../reference/cron.md) spreads them.
4. **Split the schedule.** Schedulers with different names have locks of their own, also in one database. See [Several schedulers in one process](../configuration/several-schedulers.md).

If a node waits for many seconds, the lock is stuck rather than busy: see [A lock held by a dead connection](stale-locks.md).

## Turn it off

`LockFreeFiringRounds = false`, or the key `quartz.jobStore.lockFreeFiringRounds`, makes rounds of more than one trigger take the lock. There is normally no reason to. It also makes [cluster-wide limits](cluster-limits.md) inexact.

## Next

- [Performance figures](performance.md)
- [Size the pools](sizing.md)
- [Traces, metrics and logs](telemetry.md)
