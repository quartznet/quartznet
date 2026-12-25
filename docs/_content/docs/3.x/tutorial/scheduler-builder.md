---
title: Tuning the Scheduler
description: Set the scheduler up in code, with or without a host.
---

# Tuning the Scheduler

`AddQuartz` and `SchedulerBuilder` have the same settings:

| Setting | Default | What it does |
|---|---|---|
| `SchedulerName` | `QuartzScheduler` | Names the scheduler. All nodes of a cluster have the same name |
| `SchedulerId` | `NON_CLUSTERED` | Names the node. `AUTO` creates a name for each |
| `MaxBatchSize` | 1 | The most triggers a node takes at once |
| `BatchTriggerAcquisitionFireAheadTimeWindow` | 0 | How far ahead of its time a trigger may be fired in a batch |
| `InterruptJobsOnShutdown` | `false` | Interrupts running jobs when the scheduler shuts down without waiting for them |
| `InterruptJobsOnShutdownWithWait` | `false` | Interrupts running jobs when the scheduler shuts down and waits for them |
| `MisfireThreshold` | 5 seconds in memory, 1 minute in a database | How late a trigger may be before it counts as misfired |

An interrupted job stops only if it observes `IJobExecutionContext.CancellationToken`. The [configuration reference](../configuration/reference.md) lists all settings as `quartz.*` keys.

## With a host

```csharp
IHost host = Host.CreateDefaultBuilder()
    .ConfigureServices(services =>
    {
        services.AddQuartz(options =>
        {
            options.SchedulerName = "Orders";
            options.SchedulerId = "AUTO";
            options.MaxBatchSize = 10;
            options.InterruptJobsOnShutdownWithWait = true;
        });
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
    })
    .Build();
```

## Without a host

```csharp
IScheduler scheduler = await SchedulerBuilder.Create()
    .WithName("Orders")
    .WithId("AUTO")
    .WithMaxBatchSize(10)
    .WithMisfireThreshold(TimeSpan.FromMinutes(1))
    .WithInterruptJobsOnShutdownWithWait(true)
    .BuildScheduler();
```
