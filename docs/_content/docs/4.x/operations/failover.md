---
title: Check-in and failover
description: How a cluster finds a dead node and takes over its work, and how to avoid false alarms.
---

Each node writes a timestamp to the database every 7.5 seconds. When a timestamp is about 15 seconds old, another node declares its owner failed and takes over its work. This needs no setup beyond [`UseClustering()`](clustering.md).

```mermaid
sequenceDiagram
  accTitle: Node B takes over from node A
  participant A as Node A
  participant D as Database
  participant B as Node B
  A->>D: check in
  Note over A: dies
  B->>D: check in, sees A is 7.5 s old
  B->>D: check in, sees A is over 15 s old
  B->>D: releases A's triggers, recovers its runs, deletes its row
```

## What a takeover does

| Work of the failed node | What happens |
|---|---|
| A trigger it had reserved but not fired | Released. Another node runs it |
| A run in progress, job [requests recovery](../jobs/idempotency.md#recovery) | Runs again from the beginning on another node |
| A run in progress, any other job | Lost. The trigger continues with its next time |
| A run of a `[DisallowConcurrentExecution]` job | As above, but only after a further grace period, because the node may still be running it |
| A trigger that pinned itself to the node | Free for [another node](node-affinity.md) |

`quartz.cluster.recovery.trigger` counts the firings that were taken over. Alert on it.

## Tune the check-in

| Option of `UseClustering` | Default | Meaning |
|---|---|---|
| `CheckinInterval` | 7.5 seconds | How often this node writes its timestamp |
| `CheckinMisfireThreshold` | 7.5 seconds | How late another node may be before this one declares it failed |

A node is failed when its last timestamp is older than its interval plus the threshold. Choose a threshold longer than the longest pause you expect. A garbage collection, a paused virtual machine or a CPU at 100% all count. Azure, for example, can pause a virtual machine for up to 30 seconds during maintenance.

This tolerates a minute:

<!-- snippet: sample_operations_failover_window -->
```csharp
store.UseClustering(cluster =>
{
    cluster.CheckinInterval = TimeSpan.FromSeconds(10);
    cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(50);
});
```
<!-- endSnippet -->

- A longer window means fewer false alarms, and a longer wait until a dead node's work is taken over.
- A shorter interval finds failures sooner, and adds queries from every node.
- Use the same values on every node.
- Restart each node with a clean shutdown when you change the interval. After a crash, a node with a fixed id keeps announcing the old one.

## Keep the clocks in sync

A node compares its own clock with a timestamp from another node. With the defaults, a clock that is more than about seven seconds ahead is enough to declare a healthy node failed. Run time synchronization on every machine and keep the clocks within a second.

## A node that was wrongly declared failed

A paused node can wake up after its work was taken over. It then registers again and logs:

```text
This scheduler instance (…) is still active but was recovered by another instance in the cluster.
```

This is event 3501. Event 3515 names the node that did it, when that is known.

:::caution[Jobs may have run twice]
The other node started work that this one was still doing. `[DisallowConcurrentExecution]` does not hold for that moment. Find the cause, nearly always a clock or a pause, and widen the window if you cannot remove it.
:::

## When the database is unreachable

| Situation | What happens |
|---|---|
| A check-in fails | The node retries within the time it has left, then every 15 seconds (`DbRetryInterval`) |
| The outage is shorter than the threshold | Nothing is taken over |
| All nodes lose the database | Nothing fires. A node that comes back does not blame the others for the time it was away itself |
| The first check-in fails at start | The node fires nothing until one succeeds: events 3534, then 3535 (4.10.1 and later) |

A check-in that keeps failing logs event 3514, the first time and then every fourth time.

## A clean shutdown

A node that stops with no job running leaves the cluster at once (4.8 and later). It releases its triggers and deletes its row, and nothing needs to be taken over.

A node that stops while a job runs keeps its row. The others treat it as failed after the usual wait, and recover the run if the job asks for it. Set `WaitForJobsToComplete` and allow [enough time](shutdown.md).

A crashed node with a fixed id recovers its own leftovers when it starts again. A node with a generated id returns as a new node, and the old id is taken over.

## Watch the cluster

[](api:Quartz.IScheduler.QueryClusterNodes) returns the nodes with their state, as [Clustering](clustering.md#see-what-each-node-does) shows. After a crash, a node is `Failed` for a short time and then gone. If one stays `Failed` for minutes, check that another node runs and can reach the database.

| Event | Meaning |
|---|---|
| 3501, 3515, 3516 | This node was declared failed while it was alive |
| 3503 | This node found failed nodes and takes over |
| 3514 | A check-in failed |
| 3522 | This node left cleanly |
| 3523 | This node stopped and left runs behind |

The [health check](health.md) reports a node that no longer checks in as degraded.

## Next

- [Recovery and duplicate runs](../jobs/idempotency.md)
- [Shutdown](shutdown.md)
- [A lock held by a dead connection](stale-locks.md): when a dead node still blocks the others
