---
title: Preferred nodes
description: Keep a trigger on one node of the cluster, and let another take over when that node is down.
moved_from: [/tutorial/node-affinity/]
---

Use a preferred node when a job keeps something in memory between runs, such as a cache or an open connection. The job runs on the same node each time. When that node is down, another one runs it.

Let the cluster choose the node:

<!-- snippet: sample_operations_node_affinity_auto -->
```csharp
q.ScheduleJob<RefreshPrices>(trigger => trigger
    .WithIdentity("refresh-prices")
    .WithPreferredNode(PreferredNode.Auto)
    .WithCronSchedule("0 0/5 * * * ?"));
```
<!-- endSnippet -->

The first node that fires the trigger keeps it until it stops or dies. This works with generated node ids and needs no knowledge of your servers.

A preferred node belongs to the trigger. If a job has several triggers, set it on each.

## Choose the node yourself

<!-- snippet: sample_operations_node_affinity_named -->
```csharp
q.ScheduleJob<RefreshPrices>(trigger => trigger
    .WithIdentity("refresh-prices")
    .WithPreferredNode(PreferredNode.For("orders-0"))
    .WithCronSchedule("0 0/5 * * * ?"));
```
<!-- endSnippet -->

The name is the `InstanceId` of the node. It must match exactly, including upper and lower case, and it must stay the same after a restart. [Node ids in containers](node-ids.md) shows how to set it. A generated id never matches, and event 4031 warns about that at startup.

| Value | Meaning |
|---|---|
| `PreferredNode.None`, the default | Any node |
| `PreferredNode.Auto` | The first node that fires it |
| `PreferredNode.For("orders-0")` | This node |

## When the node is down

| | `Auto` | `For("orders-0")` |
|---|---|---|
| The node dies | After about 15 seconds, another node runs the trigger and keeps it | After about 15 seconds, any node runs it |
| The node stops cleanly (4.8 and later) | Another node takes it at once | Any node runs it at once |
| The node returns | The trigger stays where it is | The node takes it back |
| No node ever had that id | | Any node runs it |

:::note[A preference, not a guarantee]
During a failover, a trigger that fires often can run on more than one node for a moment. To forbid a node to run a job at all, use [routing](routing.md).
:::

## Change or read it

Move a stored trigger without rescheduling it:

<!-- snippet: sample_operations_node_affinity_move -->
```csharp
await scheduler.UpdateTriggerDetails(
    new TriggerKey("refresh-prices"),
    new TriggerDetailsUpdate().WithPreferredNode(PreferredNode.For("orders-1")),
    cancellationToken);
```
<!-- endSnippet -->

`PreferredNode.None` removes the preference. To see where a trigger is pinned:

<!-- snippet: sample_operations_node_affinity_read -->
```csharp
ITrigger? trigger = await scheduler.GetTrigger(
    new TriggerKey("refresh-prices"),
    cancellationToken);

string? node = trigger?.PreferredNode.Node; // null until a node has claimed it
```
<!-- endSnippet -->

A trigger you rebuild with `GetTriggerBuilder()` keeps its preference.

## In a schedule file

::::tabs[Schedule file]

:::tab[JSON]

```json nocheck
{
  "Name": "refresh-prices",
  "JobName": "refresh-prices",
  "PreferredNode": "*",
  "Cron": { "Expression": "0 0/5 * * * ?" }
}
```

:::

:::tab[XML]

```xml nocheck
<cron>
  <name>refresh-prices</name>
  <job-name>refresh-prices</job-name>
  <preferred-node>*</preferred-node>
  <cron-expression>0 0/5 * * * ?</cron-expression>
</cron>
```

:::

::::

`*` means `Auto`. Name a node only in a file that belongs to one environment. A file without the value removes the preference when it is loaded. [Schedule from JSON and XML files](../configuration/schedule-files.md) has the full format.

## Limits

- **It needs a [cluster](clustering.md).** An in-memory scheduler stores the value and ignores it.
- **A busy node keeps its triggers.** If the pinned node is alive but full, the trigger waits for it. It can then [misfire](../triggers/misfires.md).
- **A node that refuses the trigger's group blocks it.** While that node is alive, no node runs the trigger. See [Route work to nodes](routing.md).
- **Reserved names:** a node cannot be called `*`, `_` or `null`.

## Next

- [Route work to nodes](routing.md)
- [Check-in and failover](failover.md)
- [Node ids in containers](node-ids.md)
