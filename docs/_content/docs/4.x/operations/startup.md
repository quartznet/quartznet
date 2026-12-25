---
title: When a start fails or waits
description: Decide what your app does when a scheduler cannot start, and start one yourself when you need to.
---

Quartz starts in two steps, and only the first one can keep your app from starting:

| Step | What it does | When it fails |
|---|---|---|
| Build | Checks your options, connects to the database, checks the tables, stores the jobs you declared | Your app does not start |
| Start | Recovers unfinished runs, or joins the cluster, and starts the plugins | The app is already running, and stays running without the scheduler |

To stop the app when the second step fails, so that whatever supervises it can restart it:

<!-- snippet: sample_operations_startup_stop_host -->
```csharp title="Program.cs"
builder.AddQuartzHostedService(options =>
{
    options.WaitForJobsToComplete = true;
    options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost;
});
```
<!-- endSnippet -->

## When the start step fails

Quartz logs event `4038` with the reason. `StartFailureBehavior` (4.10.1 and later) decides what follows:

| Value | What your app does |
|---|---|
| `Ignore`, the default | Runs on. The scheduler stays in `Created`, nothing starts it again, and the [health check](health.md) reports it as unhealthy |
| `StopHost` | Logs event `4039` and stops. `RunAsync` throws, so the process exits with an error code |

With `AwaitApplicationStarted = false` and no `StartDelay`, the scheduler starts together with the app. A failure then keeps the app from starting, whatever `StartFailureBehavior` says.

:::caution[Windows services]
A Windows service that stops this way reports a clean stop, so its recovery actions do not run. Report the failure yourself if Windows should restart it.
:::

## Try again

Fix the cause and call [](api:Quartz.IScheduler.Start). It continues from the step that failed (4.10.1 and later). Steps that completed do not run twice.

## A node that waits for its first check-in

A node of a cluster fires nothing until it has checked in once (4.10.1 and later). When the database goes away before that, the start does not fail:

1. The node logs event `3534` and calls `SchedulerError` on your listeners. Event `3514` has the reason.
2. It keeps trying. `Status` is `Running`, and the health check turns *degraded*.
3. It logs event `3535` when the check-in succeeds, and starts to fire.

You have nothing to do except bring the database back.

## A scheduler without clustering that waits

When a cluster used the same name and database a moment ago, a scheduler without clustering finds its check-ins. It then waits, about 15 seconds by default, to see whether a node is still alive (4.11 and later):

- It logs event `3526` when the wait begins.
- When nobody checks in, it starts.
- When a node checks in, the start fails with event `3527`. [Turn on clustering](clustering.md) everywhere, or give this scheduler another name.

## Start it yourself

Set `AutoStart` to `false` when something else must happen first, such as a connection to a message bus:

<!-- snippet: sample_operations_startup_auto_start -->
```csharp
builder.AddQuartzHostedService(options =>
{
    options.WaitForJobsToComplete = true;
    options.AutoStart = false;
});
```
<!-- endSnippet -->

<!-- snippet: sample_operations_startup_start_later -->
```csharp
public sealed class MessageBusConnected(IScheduler scheduler)
{
    public async ValueTask Handle(CancellationToken cancellationToken)
    {
        await scheduler.Start(cancellationToken);
    }
}
```
<!-- endSnippet -->

- The scheduler is still built with the app, so the dashboard and the HTTP API show it as `Created`.
- The health check reports it as degraded until you start it.
- `AwaitApplicationStarted` and `StartDelay` do not apply.
- It still shuts down with the app.

To start on one node only, see [Run under an external leader](leader-election.md).

## Options

| `QuartzHostedServiceOptions` | Default | What it does |
|---|---|---|
| `AwaitApplicationStarted` | `true` | Starts the scheduler after the app has started |
| `StartDelay` | None | Waits this long before the start |
| `AutoStart` | `true` | `false` leaves the start to you |
| `StartFailureBehavior` | `Ignore` | What a failed start after the app has started does |

Set them with `AddQuartzHostedService(options => …)` for every scheduler, or `AddQuartzHostedService("name", options => …)` for one. They cannot be set in `appsettings.json` unless you bind them yourself.

## Next

- [Health checks and probes](health.md)
- [Shutdown](shutdown.md)
- [Run under a host](../configuration/hosting.md)
