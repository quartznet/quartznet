---
title: Shutdown
description: Let running jobs finish when your app stops, or stop them in a controlled way.
---

Wait for running jobs, ask them to stop, and give them enough time:

<!-- snippet: sample_operations_shutdown_wait -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ConfigureScheduler(options =>
    options.ShutdownJobInterruption = ShutdownJobInterruption.Always));

builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

// How long the host waits in all. The default is 30 seconds.
builder.Services.Configure<HostOptions>(options =>
    options.ShutdownTimeout = TimeSpan.FromSeconds(60));
```
<!-- endSnippet -->

When the app stops:

1. The scheduler stops firing.
2. `ShutdownJobInterruption` cancels the token of each running job.
3. The scheduler waits until the jobs end or `ShutdownTimeout` runs out.
4. It logs a warning if jobs are still running, closes its store and lets the app exit.

A job has to use its `CancellationToken`, or pass it to what it awaits. A job that ignores the token runs on until the process ends.

## Options

| Option | Default | What it does |
|---|---|---|
| `WaitForJobsToComplete` | `false` | Waits for running jobs. Without it, the scheduler gives them about two seconds |
| `HostOptions.ShutdownTimeout` | 30 seconds | The time the host has to stop, for all schedulers together |
| `ShutdownJobInterruption` | `Never` | When running jobs are asked to stop |

| `ShutdownJobInterruption` | Asks running jobs to stop |
|---|---|
| `Never` | Never. Short jobs can finish |
| `WhenWaitingForJobs` | When `WaitForJobsToComplete` is `true` |
| `WhenNotWaitingForJobs` | When it is `false` |
| `Always` | On every shutdown |

:::caution[Your platform has a limit too]
Kubernetes kills a pod after `terminationGracePeriodSeconds`, 30 seconds by default. Keep it longer than `ShutdownTimeout`:

```yaml title="deployment.yaml" nocheck
spec:
  terminationGracePeriodSeconds: 75
```
:::

## Run an interrupted job again

With a database store, a job that the shutdown stopped can go back into the queue (4.4 and later). Another node soon runs it, or this one does after its restart:

<!-- snippet: sample_operations_shutdown_hand_back -->
```csharp
builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options =>
        options.ShutdownJobInterruption = ShutdownJobInterruption.Always);

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options =>
        {
            options.StoreJobDataAsStrings = true;
            options.RecoverFiringsCancelledByShutdown = true;
        });
    });

    q.AddJob<ImportOrders>(job => job
        .WithIdentity("import-orders")
        .RequestRecovery()
        .StoreDurably());
});
```
<!-- endSnippet -->

It works for a job that:

- has `RequestRecovery()`,
- is stopped by the shutdown, not by `Interrupt` or a timeout,
- ends with an `OperationCanceledException`.

The new run starts with the job data of the first one, and `context.Recovering` is `true`. Make such a job safe to [run twice](../jobs/idempotency.md).

## What a crash leaves behind

No timeout helps when a machine dies. A cluster notices the missing node and takes over its work, as [Check-in and failover](failover.md) explains. A single node cleans up when it starts again. Either way, only jobs with `RequestRecovery()` run again.

## Without a host

Call [](api:Quartz.IScheduler.Shutdown) with `waitForJobsToComplete: true` and a token that limits the wait. A scheduler that was shut down cannot start again. To pause one, use `Standby()` and `Start()`.

Do not call `Shutdown` when a host runs the scheduler. The host does it.

## Next

- [Stop a running job](../jobs/stop.md)
- [Recovery and duplicate runs](../jobs/idempotency.md)
- [Rolling updates](rolling-updates.md)
