---
title: Node ids in containers
description: Give each node a unique id, and one that survives a restart when you need it.
---

You often need to do nothing. `UseClustering()` generates an id from the host name and the time of the start (4.6 and later). It is unique, also when two containers report the same host name, and it is new after every restart. Before 4.6, set `GenerateInstanceId = true` yourself, or all nodes share the id `NON_CLUSTERED`.

Set an id that stays the same when you:

- pin triggers to a [named node](node-affinity.md)
- want to follow one node across restarts in the dashboard, logs and metrics

## Use the pod name in Kubernetes

Run the nodes as a StatefulSet. Its pods are named `orders-0`, `orders-1` and so on, and keep their names. Pass the name to the container:

```yaml title="statefulset.yaml" nocheck
env:
  - name: POD_NAME
    valueFrom:
      fieldRef:
        fieldPath: metadata.name
```

<!-- snippet: sample_operations_node_ids_pod_name -->
```csharp title="Program.cs"
string? podName = builder.Configuration["POD_NAME"];

builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options =>
    {
        options.InstanceName = "orders";

        if (!string.IsNullOrEmpty(podName))
        {
            options.InstanceId = podName; // without it, the id is generated
        }
    });

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.UseClustering();
    });
});
```
<!-- endSnippet -->

In a Deployment, a pod gets a new name each time. The name is unique, but no more stable than a generated id. The same holds for `metadata.uid`.

:::caution[Never share an id]
Quartz cannot detect two nodes with one id. Each takes the other's runs for its own, so jobs run twice and `[DisallowConcurrentExecution]` no longer holds. This happens when the id is a constant in the configuration, or the bare host name with `hostNetwork: true` or a fixed `spec.hostname`.
:::

## Without clustering

The id is always `NON_CLUSTERED`, unless you set `InstanceId`. A generated id is not used.

The old key `quartz.scheduler.instanceId = AUTO` means `GenerateInstanceId = true`. For your own format, register an `IInstanceIdGenerator` with `UseInstanceIdGenerator`.

## Next

- [Preferred nodes](node-affinity.md)
- [Check-in and failover](failover.md): what happens to the row of the old id
- [Clustering](clustering.md)
