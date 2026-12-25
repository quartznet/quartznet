---
title: FAQ
description: Short answers to common questions about Quartz.NET 4, with links to the pages that explain more.
---

If something does not work, start with [Diagnose a scheduler](operations/diagnose.md).

## About Quartz.NET

### Which .NET version do I need? {#net-version}

.NET 10 or later. [Quartz.NET 3](/docs/3.x/) is maintained and also runs on .NET Framework and older .NET.

### Which packages do I need?

`Quartz`. It has hosting, dependency injection, the database store and JSON serialization. For a database, add its driver. [Packages](reference/packages.md) lists the rest.

### Do I have to run a server?

No. The scheduler runs inside your app. Several copies of the app can share the work through a database: see [Clustering](operations/clustering.md).

### Why not a timer or a BackgroundService?

A `PeriodicTimer` in a `BackgroundService` is enough for one short task at a fixed interval. Use Quartz when you need any of these:

- Schedules by time of day, date or time zone
- Runs that survive a restart
- One run per schedule although several servers are up
- Retries, limits, history or a dashboard

### How many jobs can it handle?

Two limits are separate:

- **Stored jobs and triggers** are limited by memory or by your database.
- **Jobs that run at once** are limited to ten by default. Raise `MaxConcurrency`, or add servers.

[Size a scheduler](operations/sizing.md) helps you choose the numbers.

## Jobs

### How do I inject services into a job? {#job-instantiation}

Add them to the constructor. Quartz creates every job from your container, in a scope of its own. You rarely need your own [](api:Quartz.Extensibility.IJobFactory), which `UseJobFactory` sets.

### Can Execute return a Task?

No, it returns `ValueTask`. Mark the method `async`, or wrap a task you already have: `return new ValueTask(task);`.

### Why did my job disappear?

A job is deleted with its last trigger. To keep it, make it durable with `StoreDurably()`. See [Write a job](jobs/index.md).

### How do I stop a job from overlapping itself? {#overlap}

Put `[DisallowConcurrentExecution]` on the class, or give the trigger an [overlap policy](triggers/overlap.md). Both need a database store to work across servers.

### How do I stop a running job?

Call `scheduler.Interrupt(jobKey)`. It cancels the `CancellationToken` of `Execute`, so the job must pass that token on. See [Stop a running job](jobs/stop.md).

### How does a job know that it runs for the first time? {#first-run}

- For this trigger: `context.PreviousFireTimeUtc` is `null`.
- For this job: `IExecutionHistoryStore.GetJobRunStatus` returns `null` (4.4 and later). It needs [execution history](operations/history.md).

### Can a job run twice?

Yes. A retry, a recovery after a crash or a manual run repeats it. Write jobs so that a second run does no harm: see [Recovery and duplicate runs](jobs/idempotency.md).

## Triggers

### Why isn't my trigger firing?

The usual causes are a scheduler that was never started, because `AddQuartzHostedService` is missing, and a paused trigger or group. [Diagnose a scheduler](operations/diagnose.md) lists the others.

### How do I run one job after another? {#chain-jobs}

Use a [continuation](triggers/continuations.md) (4.2 and later). It can wait for success, failure or any outcome.

### What happens when the clocks change?

A cron trigger keeps its time of day, and an interval keeps its length. [Time zones and daylight saving](triggers/time-zones.md) covers the hour that is missing or repeated.

### What if the system clock jumps?

Quartz picks up the new time by itself, within 30 seconds by default. If the clock moves back an hour, a trigger waits until its planned time comes again.

## Hosting

### Why does the scheduler stop under IIS? {#iis}

IIS stops an application pool after 20 minutes without a request, and the scheduler with it. It also restarts the pool every 29 hours. Both are defaults. To keep the scheduler running:

- Install the IIS feature *Application Initialization*.
- Set the pool's start mode to `AlwaysRunning` and its idle time-out to `0`.
- Set *Preload Enabled* to `True` for the site, so that the app starts again after a recycle.
- Host the app in-process. The idle time-out setting does not cover an out-of-process app.

If the app only runs jobs, use a [Windows service](https://learn.microsoft.com/aspnet/core/host-and-deploy/windows-service) instead. [Microsoft's documentation](https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/advanced#application-initialization-module-and-idle-timeout) shows each setting.

### How do I control time in a test? {#time}

Pass a `TimeProvider` to `UseTimeProvider`, for example `FakeTimeProvider`. See [Test jobs and schedules](jobs/testing.md).

## Next

- [Quick start](quick-start.md)
- [Compare Quartz.NET with other schedulers](comparison.md)
- [Upgrade from 3.x](upgrade/index.md)
- [Ask a question](https://github.com/quartznet/quartznet/discussions)
