---
title: Performance figures
description: What one firing costs, what limits the rate, and which settings change it.
---

A scheduler with a database fires a few hundred jobs per second. In memory it fires hundreds of thousands. Most applications need far less, and their jobs take longer than the scheduling. Read this page when you plan more than about 50 runs per second.

## Firings per second

An empty job, `MaxConcurrency` 10, default settings, version 4.4:

| Setup | Firings per second |
|---|--:|
| In memory, one node | about 370,000 |
| PostgreSQL, one node | 420–430 |
| PostgreSQL, one node, with execution history | 235–240 |
| PostgreSQL, two nodes | 455–490 |
| PostgreSQL, four nodes | 380–505 |

:::note[Compare the rows, not the numbers]
Everything ran on one desktop machine (AMD Ryzen 9 5950X), with PostgreSQL 15 in a local container that writes each commit to disk. Your disks and network decide your numbers. The cluster rows were measured before [lock-free firing](locking.md) arrived in 4.6, which lets nodes fire side by side.
:::

## What the figures say

- **The database sets the limit.** A firing on PostgreSQL costs about 14 statements and two commits. Faster commits help more than a faster CPU.
- **A larger pool does not fire faster.** With 50 workers instead of 10, PostgreSQL fired at the same rate. `MaxConcurrency` is about how many jobs *run* at once. See [Size the pools](sizing.md).
- **More nodes are for longer jobs and for failover**, not for a higher rate of empty ones.
- **Keep the automatic batch size.** With `MaxBatchSize = 1`, two nodes fired about 150 per second instead of 455–490.
- **Execution history has a price.** The figure is the worst case, where every run belongs to the same job and waits for the same status row. Runs of different jobs do not wait for each other. [Execution history](history.md) can be written behind, in batches.

## How punctual a run is

Jobs that ran every second on one PostgreSQL node, version 4.4, default settings:

| Jobs per second | Started within 50 ms | Started within 250 ms |
|--:|--:|--:|
| 20 | 95–99 % | 100 % |
| 100 | 18–20 % | 99.5–100 % |

In memory, all runs started within 50 ms.

## When you need more

1. **Measure first.** `quartz.trigger.acquisition.duration` shows the time spent on finding work, and `quartz.trigger.due.age` how late you are. See [Traces, metrics and logs](telemetry.md).
2. **Find out what takes the lock**, and remove it where you can. See [Lock-free firing](locking.md).
3. **Write history behind**, or keep less of it. See [Execution history](history.md).
4. **Fire less.** One job that handles all due rows of a table is cheaper than one trigger per row.
5. **Split the schedule** into several schedulers with their own names, or their own databases. See [Several schedulers in one process](../configuration/several-schedulers.md).
6. **Use the in-memory store** for work that can be forgotten at a restart, such as a cache refresh. See [Choose a job store](../stores/index.md).

## Cluster soak test

Two clustered nodes ran for 30 minutes on PostgreSQL with version 4.4. One node was killed on the way. No run was duplicated, the job that forbids overlap never overlapped, and each of 1,778 one-time jobs ran exactly once.

## Measure it yourself

The programs, all results and their conditions are in [`src/Quartz.Benchmark`](https://github.com/quartznet/quartznet/blob/main/src/Quartz.Benchmark/README.md). [Compare Quartz.NET with other schedulers](../comparison.md) has the comparison with other libraries.

## Next

- [Size the pools](sizing.md)
- [Lock-free firing](locking.md)
- [Tables and indexes](../stores/schema.md)
