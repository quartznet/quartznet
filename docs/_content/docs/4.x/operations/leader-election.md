---
title: Run under an external leader
description: Let an existing leader election decide which process runs the scheduler.
moved_from: [/how-tos/external-leader/]
---

Your application may already elect a leader: with a Kubernetes `Lease`, a Wolverine agent, Consul, etcd or a database lock. The scheduler can follow that election. One process runs jobs, and the others stand by.

:::tip[Prefer clustering]
[Clustering](clustering.md) needs no election, uses all nodes, and takes over work by itself. Choose an external leader only when the election exists already and must also govern the scheduler.
:::

## Set it up

Use a database store without clustering, and do not let the host start the scheduler:

<!-- snippet: sample_operations_leader_election_register -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options => options.InstanceName = "orders");

    // no UseClustering(), and no InstanceId
    q.UsePersistentStore(store => store.UseSqlServer(connectionString));
    q.AddDeclaredJobs();
});

builder.AddQuartzHostedService(options =>
{
    options.AutoStart = false; // the leader starts it
    options.WaitForJobsToComplete = true;
});

builder.Services.AddSingleton<SchedulerLeadership>();
```
<!-- endSnippet -->

Start and pause the scheduler from the two callbacks that every election has:

<!-- snippet: sample_operations_leader_election_callbacks -->
```csharp title="SchedulerLeadership.cs"
public sealed class SchedulerLeadership(IScheduler scheduler)
{
    public ValueTask OnStartedLeading(CancellationToken cancellationToken)
    {
        return scheduler.Start(cancellationToken);
    }

    public ValueTask OnStoppedLeading(CancellationToken cancellationToken)
    {
        // Standby throws once the host has shut the scheduler down
        return scheduler.Status == SchedulerStatus.Running
            ? scheduler.Standby(cancellationToken)
            : ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

- `Start` works for the first election and for every later one. Calling it twice does no harm.
- Use `Standby`, not `Shutdown`. A scheduler that was shut down cannot start again.
- Do not call `UseClustering()`, also not with `Enabled = false`: that fails at startup.

Any election library fits: the `LeaderElector` of the [Kubernetes client](https://github.com/kubernetes-client/csharp), for example. For Wolverine, see [Wolverine](../integrations/wolverine.md).

:::caution[Do not set an `InstanceId` per process]
Without clustering, every process has the id `NON_CLUSTERED`, and a new leader finds the interrupted runs of the old one by that id. With an id per process, such as the pod name, it deletes those runs without recovering them.
:::

## What standby does

| | In standby |
|---|---|
| New triggers | Not picked up |
| Triggers already picked up | Can still fire, up to one batch |
| Running jobs | Continue. They do not see a cancellation |
| Misfire handling | Continues to write to the database |
| Health check | Degraded, which most probes treat as healthy. See [Health checks and probes](health.md) |

A process that was never the leader does not do any of this. It has the status `Created`.

If a job must stop when leadership is lost, cancel it yourself with `Interrupt`. See [Stop a running job](../jobs/stop.md).

## When the leader changes

The first `Start` in a process cleans up after the previous leader:

1. Triggers that were reserved or blocked become available again.
2. Missed runs are handled by their [misfire instruction](../triggers/misfires.md), all at once.
3. Interrupted runs start again if their job [requests recovery](../jobs/idempotency.md#recovery). Others are lost.

:::caution[Only the first start cleans up]
A process that led before and leads again resumes from standby, and skips these steps. If another leader crashed in between, its interrupted runs stay as they are, and a `[DisallowConcurrentExecution]` job that was running does not run again until some process starts anew. The simplest remedy is to end the process when it loses leadership and let the platform restart it.
:::

## Two leaders at once

No election excludes this completely. A leader can be paused, lose its lease, and wake up still believing that it leads. While two processes run the scheduler:

- a job can run twice at the same time
- `[DisallowConcurrentExecution]` and concurrency limits hold only within each process
- the start of the second leader resets the triggers and runs of the first

:::caution[This setup has no lock between processes]
Without clustering, Quartz locks inside the process only. Two leaders damage nothing permanently, but they do run jobs twice.
:::

What you can do:

- Write jobs that [can run twice](../jobs/idempotency.md#key).
- Let the old leader finish: set `WaitForJobsToComplete` and allow [enough time to shut down](shutdown.md).
- Use an election in the same database if you can. It fails together with the store.
- Do not add database locks one by one to make this safe. That is what `UseClustering()` is.

## Triggers from other processes

The leader notices at once what is scheduled in its own process. It finds a trigger that another process wrote when it next looks at the database: after 30 seconds at most, or as you set it.

<!-- snippet: sample_operations_leader_election_idle_wait -->
```csharp
q.ConfigureScheduler(options => options.IdleWaitTime = TimeSpan.FromSeconds(5));
```
<!-- endSnippet -->

The minimum is one second. A process that only writes the schedule, such as an admin API, should be a [cluster observer](../configuration/schedule-only.md). To interrupt a job from there, call the HTTP API of the leader: interrupts reach other processes only in a cluster.

A scheduler without clustering refuses to start while a clustered node uses the same name and database (event 3527, 4.11 and later). Earlier versions start and disturb the cluster's runs.

## Next

- [Clustering](clustering.md)
- [A process that only schedules](../configuration/schedule-only.md)
- [Use Quartz inside a library](../extend/libraries.md)
- [Shutdown](shutdown.md)
