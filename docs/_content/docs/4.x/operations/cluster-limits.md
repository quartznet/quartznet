---
title: Cluster-wide concurrency limits
description: Limit how many jobs of a kind run at once, counted over all nodes.
---

Use a cluster-wide limit for a quota that does not depend on the number of servers: an API that accepts eight calls at once, or two jobs per tenant. The limit is exact (4.6 and later).

Put the triggers in an execution group and limit the group with `ExecutionLimitScope.Cluster`:

<!-- snippet: sample_operations_cluster_limits_group -->
```csharp
q.UseExecutionLimits(limits => limits
    .ForGroup("invoicing-api", 8, ExecutionLimitScope.Cluster));

q.ScheduleJob<SyncInvoices>(trigger => trigger
    .WithIdentity("sync-invoices")
    .WithExecutionGroup("invoicing-api")
    .WithCronSchedule("0 0/5 * * * ?"));
```
<!-- endSnippet -->

Set the same limits on every node: each node applies the limits it knows. [Limit concurrent jobs](../jobs/execution-groups.md) explains groups and the other ways to set a limit.

## Choose the scope

| Scope | Counts | Use it for |
|---|---|---|
| `Node`, the default | Jobs on this node. Three nodes with a limit of 2 run up to six | What a machine can take: CPU, memory, licenses per server |
| `Cluster` | Jobs on all nodes | A quota: an external API, a tenant, a shared resource |

One scheduler can use both:

<!-- snippet: sample_operations_cluster_limits_mixed -->
```csharp
q.UseExecutionLimits(limits =>
{
    // each group that starts with "tenant:" gets two of its own
    limits.ForGroupsWithPrefix("tenant:", 2, ExecutionLimitScope.Cluster);

    // what one machine can take: counted on each node
    limits.ForGroup("video", 1, ExecutionLimitScope.Node);
});
```
<!-- endSnippet -->

In `appsettings.json`, the two scopes are two sections:

```json title="appsettings.json"
{
  "Quartz": {
    "ExecutionLimit": { "video": 1 },
    "ClusterExecutionLimit": { "invoicing-api": 8, "tenant:*": 2 }
  }
}
```

## Work over the limit

A trigger over the limit waits in the database. When it has waited longer than the misfire threshold, one minute by default, its [misfire instruction](../triggers/misfires.md) applies, and that can skip the run. A full cluster has no other node to help, so this is more likely than with a node limit. If no run may be skipped, give the triggers a longer threshold with `WithMisfireThreshold`, or use `IgnoreMisfires`.

## What to know

- **A dead node keeps its slots** until its work is [taken over](failover.md), about 15 seconds. The group runs fewer jobs in that time, never more.
- **Without the database, nothing fires.** An outage does not lift the limit.
- **Every round of the node takes the cluster's lock**, for all its triggers and not only the limited ones. See [Lock-free firing](locking.md).
- **`LockFreeFiringRounds = false` makes the limit inexact.** The cluster can then exceed it by one run per other node.
- **An in-memory scheduler** is a cluster of one, so both scopes mean the same.

## Very busy clusters

A limit adds one query to each round. It counts the firings in progress, and is cheap below about a thousand of them. If you regularly have more, add an index. It is not in the standard schema because it slows down every firing a little.

```sql
CREATE INDEX IDX_QRTZ_FT_EG_TG
  ON QRTZ_FIRED_TRIGGERS (SCHED_NAME, EXECUTION_GROUP, TRIGGER_GROUP);
```

## Next

- [Limit concurrent jobs](../jobs/execution-groups.md)
- [Route work to nodes](routing.md): choose which nodes run a group
- [A group per tenant](../tenancy/groups.md)
