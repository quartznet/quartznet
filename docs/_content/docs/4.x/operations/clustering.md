---
title: Clustering
description: Run one schedule on several servers that share a database.
moved_from: [/tutorial/advanced-enterprise-features/]
---

Each planned run happens on one node. When a node dies, the others take over its triggers. There is no leader to elect, and nodes talk only to the database.

<!-- snippet: sample_operations_clustering_smallest -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    // the same name on every node makes them one cluster
    q.ConfigureScheduler(options => options.InstanceName = "orders");

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseClustering();
        store.UseExecutionHistory();
    });

    q.AddDeclaredJobs();
});

builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

Deploy the same code to every server. A node gets a new unique id at each start. To choose the id yourself, see [Node ids in containers](node-ids.md).

```mermaid
flowchart LR
  accTitle: Three nodes share one database
  A[Node A] <--> D[(Database<br/>orders)]
  B[Node B] <--> D
  C[Node C] <--> D
```

## Requirements

| Requirement | Otherwise |
|---|---|
| A database other than SQLite | A clustered SQLite store refuses to start |
| The same database, `TablePrefix` and `InstanceName` on every node | Nodes are separate schedulers, and each runs its own copy of the schedule |
| A different `InstanceId` on every node | Two nodes treat each other's runs as their own, and jobs run twice |
| `UseClustering()` on every node | See the caution below |
| The same serializer and `StoreJobDataAsStrings` | A node may be unable to read job data, and the trigger goes to `ERROR` |
| Clocks within a second of each other | A healthy node can be [declared failed](failover.md) |
| Every node can load every job class | A run fails on the node that lacks it. [Route the work](routing.md) if nodes differ |

Pool sizes and other settings of the process may differ between nodes.

:::caution[Never mix clustered and non-clustered nodes]
A scheduler without clustering treats all runs in the database as its own leftovers when it starts. It resets the triggers of the other nodes and deletes their runs in progress. From 4.11, Quartz refuses such a start while a clustered node checks in under the same name (event 3527), and logs event 3529 when a clustered node appears later.
:::

A staging slot, a canary or a developer's machine with the same database and name is a node too, and takes work.

## What the cluster does for you

| Topic | Behavior |
|---|---|
| Distribution | The node that claims a due trigger first runs it. There is no round robin |
| Speed | More nodes run more jobs at once. One job does not get faster |
| Serial jobs | `[DisallowConcurrentExecution]` and [overlap policies](../triggers/overlap.md) hold across the cluster |
| Failure | Another node takes over after about 15 seconds. [Check-in and failover](failover.md) |
| A run in progress on a dead node | Lost, unless the job [requests recovery](../jobs/idempotency.md#recovery) |
| Limits | A limit counts per node, or [for the whole cluster](cluster-limits.md) |
| Interrupts | `Interrupt` reaches a job on any node (4.6 and later). [Stop a running job](../jobs/stop.md) |

When a node frees a serial job that another node waits for, the waiting node notices within about five seconds.

## Add an admin process

A web app that shows and edits the schedule, but runs no jobs, must not become a node. Give it `UseClusterObserver()` and no hosted service. [A process that only schedules](../configuration/schedule-only.md) has the setup.

## See what each node does

<!-- snippet: sample_operations_clustering_nodes -->
```csharp
List<ClusterNode> nodes = await scheduler.QueryClusterNodes();
PagedResult<FireInstance> running =
    await scheduler.QueryFireInstances(new FireInstanceQuery());

foreach (ClusterNode node in nodes)
{
    int jobs = running.Items.Count(x => x.SchedulerInstanceId == node.InstanceId);
    Console.WriteLine($"{node.InstanceId}: {node.State}, runs {jobs} job(s)");
}
```
<!-- endSnippet -->

| `State` | Meaning |
|---|---|
| `Alive` | The node checks in |
| `Overdue` | It missed a check-in. Nothing is taken from it yet |
| `Failed` | The next check-in of any node takes over its work and removes it from the list |

The state is judged by the clock of the node you ask. Without clustering, the list holds that node alone.

The same list is on the Cluster page of the [dashboard](../dashboard/index.md) and in the [HTTP API](../http-api/routes.md).

## Run something on one node only

| You want | Use |
|---|---|
| Work on a schedule, once per planned time | A job. The cluster already does this |
| No overlap between runs | `[DisallowConcurrentExecution]` |
| A job that prefers the node with its cache | [Preferred nodes](node-affinity.md) |
| Jobs that need special hardware | [Route work to nodes](routing.md) |
| One active process, chosen by an existing election | [Run under an external leader](leader-election.md) |

## When a job runs twice

Check these in order:

1. All nodes have the same `InstanceName`. This is the most common cause.
2. All nodes use the database. Two in-memory schedulers each run every job.
3. All nodes have clustering on.
4. No two nodes share an `InstanceId`.
5. The log has no event 3501, "still active but was recovered by another instance". It means a wrong [failover](failover.md#a-node-that-was-wrongly-declared-failed).

A cluster cannot rule out every duplicate. Write jobs that [can run twice](../jobs/idempotency.md#key).

:::caution[Do not edit the tables by hand]
The state of a trigger spans several tables. Use the scheduler, the dashboard or the HTTP API.
:::

## Next

- [Check-in and failover](failover.md): how a dead node is found, and how to tune it
- [Rolling updates](rolling-updates.md)
- [Size the pools](sizing.md)
- [Database store options](../reference/configuration/database.md)
