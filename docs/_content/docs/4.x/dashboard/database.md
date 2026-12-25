---
title: Attach to a database
description: Show every scheduler in a database, without any change to the apps that run them.
---

Give the dashboard the database your nodes share, and it finds all schedulers in it. The nodes need no port, no package and no change. This is the easiest way to watch a cluster behind a load balancer.

<!-- snippet: sample_dashboard_database_attach -->
```csharp
// The dashboard's Program.cs
builder.Services.AddQuartz();

builder.Services.AddQuartzDashboard(options =>
{
    options.AuthorizationPolicy = "SchedulerAdmins";

    options.AttachStore("prod", store =>
    {
        // The same store settings as the nodes have
        store.UseSqlServer(connectionString);
        store.UseExecutionHistory();
    });
});
```
<!-- endSnippet -->

`prod` is a name you choose. A scheduler called `reporting` appears as `prod/reporting`.

The dashboard never runs a job and is not a node of the cluster. It reads and writes the tables, and the nodes do the work.

## Use the same settings as the nodes

The dashboard reads what the nodes wrote, so these must be equal:

- the database and its [driver](../stores/drivers.md)
- the table prefix
- the [serializer](../stores/serialization.md)
- custom trigger types, registered with `UseTriggerPersistenceDelegate`
- the lock handler, with SQL Server's memory-optimized tables: `UseLockHandler<SqlServerMemoryOptimizedUpdateRowLockHandler>()`

With a different serializer, the first trigger it cannot read fails.

The tables must be those of the dashboard's Quartz version. Run the [upgrade scripts](../upgrade/schema/4x-releases.md) before you update the dashboard.

For the History page, both sides need [`UseExecutionHistory()`](../operations/history.md): the nodes to write it, and the dashboard to read it.
:::caution[The dashboard can change every schedule in the database]
It holds a password as powerful as that of a node. Set an [authorization policy](../operations/security.md), and use `ReadOnly` if people should only look. For apps outside your network, use [the agent](agent.md) instead.
:::

## What works

| Works | Does not work |
|---|---|
| See, add, edit and delete triggers and calendars. See and delete jobs | Start, standby, shutdown |
| Pause, resume, trigger now, backfill | Live Logs |
| See running jobs and interrupt them | The log of a running job |
| Agenda, Timeline, and the history in the database | Figures of one node, such as jobs run |
| See the nodes of the cluster | |

What does not work belongs to one process, and the dashboard talks to none. To have it, reach the nodes over [HTTP](remote.md) or through [the agent](agent.md).

**Interrupt** leaves a request in the database, and the node acts at its next check-in. The node must be clustered and run Quartz 4.6 or later. Otherwise the request is refused.

## How far back the history goes

The nodes decide how long runs are kept, and the dashboard deletes none. It shows all of them (4.11 and later; before, only 24 hours). An age set in the dashboard's app hides older ones:

| Setting | Hides |
|---|---|
| `HistoryRetention` of the dashboard, or `Retention` in [`AddQuartzExecutionHistory`](../operations/history.md#how-long-it-stays) | Runs and misfires. `HistoryRetention` of exactly 24 hours counts as not set |
| `RetentionByResult` | Runs past the longest age, if every result has one |
| `MisfireRetention` | Misfires |

## What the status means

The dashboard judges a scheduler by the check-ins of its nodes:

| Status | Meaning |
|---|---|
| `Running` | At least one node checked in on time |
| `Shutdown` | Nodes checked in before, but all of them are late. They probably crashed |
| `Unknown` | No check-ins. The scheduler is not clustered, or all its nodes were stopped cleanly |

So `Unknown` is normal for a scheduler without [clustering](../operations/clustering.md).

Do not add a [health check](../operations/health.md) for an attached scheduler. It is never started here, so the check always fails. Check the nodes instead.

## When schedulers come and go

The dashboard looks for new schedulers every minute. The third argument of `AttachStore` changes that: `attach => attach.RediscoveryInterval = TimeSpan.FromMinutes(5)`. `null` looks only once, at start.

- A scheduler whose rows were deleted stays in the list, empty, until the dashboard restarts.
- A scheduler with the same name as one in the dashboard's own app is left out. The log says so, as event `4027`.

You can attach several databases, each under its own name. A name cannot contain `/` or `+`, or be the name of another target.

## Next

- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
- [Clustering](../operations/clustering.md)
- [Dashboard as a container](host.md): the same with settings only, and no code
