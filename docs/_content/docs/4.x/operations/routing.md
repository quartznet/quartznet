---
title: Route work to nodes
description: Choose which nodes run which jobs, for example the ones that need a GPU.
---

A node can serve only some [execution groups](../jobs/execution-groups.md), or refuse some (4.6 and later). It never picks up a trigger of any other group.

Put the trigger in a group:

<!-- snippet: sample_operations_routing_tag -->
```csharp
q.ScheduleJob<RenderVideos>(trigger => trigger
    .WithIdentity("render-videos")
    .WithExecutionGroup("gpu")
    .WithCronSchedule("0 0 2 * * ?"));
```
<!-- endSnippet -->

Then tell each node what to run. On the node with the GPU:

<!-- snippet: sample_operations_routing_serve -->
```csharp
// runs "gpu" triggers and nothing else
q.ServeExecutionGroups("gpu");
```
<!-- endSnippet -->

On all other nodes:

<!-- snippet: sample_operations_routing_refuse -->
```csharp
// runs everything except "gpu" triggers
q.RefuseExecutionGroups("gpu");
```
<!-- endSnippet -->

If all servers run the same code, set the groups per server in the configuration:

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduler": { "RefusedExecutionGroups": ["gpu"] }
  }
}
```

## Rules

- Set one list, `ServedExecutionGroups` or `RefusedExecutionGroups`. Both at once fail at startup.
- `_` stands for triggers without a group. A node that serves only `gpu` does not run them, unless the list has `_` too.
- Names must match exactly. `*` and prefixes are refused.
- A change needs a restart of the node.
- A limit still applies: routing chooses the node, a [limit](cluster-limits.md) says how many run at once.

A job started by hand takes the group of its triggers or its `[ExecutionGroup]` attribute, so it is routed as well.

## A group that no node serves

Its triggers wait, unchanged, until a node that serves them starts. That node then applies the [misfire instruction](../triggers/misfires.md) once.

| Where you see it | What it says |
|---|---|
| [Health check](health.md) | Degraded, with the groups, when a trigger is more than three misfire thresholds late (`UnservedExecutionGroupTolerance`) |
| [Dashboard](../dashboard/index.md) | The groups each node serves, and the overdue ones |
| Event 1093 | What this node serves or refuses, at startup |
| Event 3609 | Late triggers belong to a group this node does not serve |

:::caution
- An in-memory scheduler is the only node. A group it refuses never runs.
- A trigger [pinned](node-affinity.md) to a node that refuses its group waits as long as that node is alive.
:::

## Next

- [Preferred nodes](node-affinity.md): a preference for one node, with failover
- [Limit concurrent jobs](../jobs/execution-groups.md)
- [Cluster-wide concurrency limits](cluster-limits.md)
