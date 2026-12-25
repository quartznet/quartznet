---
title: Upgrade to Quartz.NET 4
description: The steps from a running 3.x application to 4.x, what stops you, and where each compile error is explained.
moved_from: [/migration-guide/]
---

Most of the work is renames that the compiler finds. Three things it cannot find: data stored in your database, cron expressions with a new meaning, and defaults that changed. The steps below handle those first.

| You have | Start here |
|---|---|
| A 3.x application, with or without a database | [What stops you](#what-stops-you), then the steps below |
| An F# application | [F# projects](fsharp.md), then this page |
| Your own job store, driver delegate or lock handler | [Custom job stores](job-stores.md), after the steps below |
| Clients of the HTTP API or the dashboard | [HTTP API and dashboard](http-api.md) |
| An application on 4.x already | [4.x releases](releases.md) |

## What stops you

Check these before you plan the upgrade:

| You have | What to do |
|---|---|
| An application below .NET 10 | Move it to .NET 10 first. 4.x has no build for older targets |
| `MassTransit.Quartz` | Stay on 3.x. It does not run on 4.x. See [Packages](packages.md#masstransit-quartz) |
| Job data stored in binary form | Convert it **while you are on 3.x**. 4.x cannot read it. See [Binary job data](binary-job-data.md) |
| Quartz settings in a `.config` file | Move them to `appsettings.json` or code. See [Configuration](configuration.md) |

:::caution[Convert binary data on 3.x]
.NET removed `BinaryFormatter`. The converter exists only in Quartz.NET 3.x, and the blobs in `BLOB_TRIGGERS` can never be converted from 4.x. Check this first, even if you think you use JSON.
:::

## While you are still on 3.x

1. **Update to the newest 3.x** and fix its warnings.
2. **Convert binary job data**, if there is any. See [Binary job data](binary-job-data.md).
3. **Check the stored cron expressions.** 4.x refuses some that 3.x stored, and such a trigger cannot be loaded. `MON/2` still parses but means something else. The query is in [Cron](cron.md#check-your-expressions).
4. **Write down your scheduler name.** An application that never set one is called `DefaultQuartzScheduler` in its database. 4.x uses `QuartzScheduler`. See [the defaults that changed](behavior.md#defaults-that-changed).
5. **Copy the production database** and rehearse the rest on the copy.

## The upgrade

1. **Choose the window.** The simple way is to stop every node, upgrade and start again. To keep running, read [Run 3.x and 4.x side by side](rolling-from-3x.md) first.
2. **Update the database** with the scripts in [Database](database.md). The schema goes first: 3.x runs on the new schema, but 4.x does not start on the old one.
3. **Replace the packages.** Remove the ones that were merged into `Quartz`. See [Packages](packages.md).
4. **Fix the compile errors** with [the table below](#common-compile-errors).
5. **Change the configuration.** Flat `quartz.*` keys still work, so this can wait. The code that builds the scheduler cannot. See [Configuration](configuration.md).
6. **Read [Behavior that changes silently](behavior.md).** It is short, and nothing else tells you about these changes.
7. **Start one node** and read the log. Quartz checks its options and its tables at startup, and names what is wrong.
8. **Run the index script** once no 3.x node is left. It is optional and makes 4.x faster. See [Database](database.md#indexes).

To go back, deploy the 3.x version again and leave the schema migrated. 3.x cannot read a calendar that 4.x has written, so store those again from 3.x.

## Common compile errors

Start with the packages. A 3.x package beside `Quartz` 4.x causes errors that look like something else.

| Error or name | In 4.x | Details |
|---|---|---|
| `CS0433`: `QuartzOptions` exists in both… | Remove the merged 3.x packages | [Packages](packages.md) |
| `CS0121`: `AddQuartz` is ambiguous | The same | [Packages](packages.md) |
| `CS0738`, `CS0535` on a job | `Execute` returns `ValueTask` and takes a `CancellationToken` | [Jobs](jobs.md#tasks-changed-to-valuetask) |
| `CS0246`: `Quartz.Spi`, `Quartz.Simpl` | `Quartz.Extensibility`, `Quartz.Impl` | [Renamed types](names.md) |
| `CS0234`: `Quartz.Impl.Matchers` | Delete the `using`. Matchers are in `Quartz` | [Scheduler](scheduler.md#matchers) |
| `CS0104`: `RetryPolicy` and others are ambiguous | A `using` alias | [Names that collide](names.md#collisions) |
| `CS0509`: cannot derive from a sealed type | Implement the interface, or wrap the class | [Sealed classes](names.md#sealed) |
| `CS1739`: no parameter named `cal`, `tz`, … | The full word | [Parameter names](names.md#parameters) |
| `StdSchedulerFactory`, `SchedulerBuilder` | `QuartzSchedulerBuilder`, or `AddQuartz` in a host | [Configuration](configuration.md#without-a-host) |
| `IServiceCollectionQuartzConfigurator` | `IQuartzBuilder` | [Configuration](configuration.md#the-addquartz-callback) |
| `scheduler.CheckExists(…)` | `scheduler.Exists(…)` | [Scheduler](scheduler.md#renamed-calls) |
| `AddJob(job, replace: true)` | `AddJob(job, AddJobOptions.Replacing)` | [Scheduler](scheduler.md#options-instead-of-booleans) |
| `GetCurrentlyExecutingJobs()` | `QueryFireInstances(…)` | [Scheduler](scheduler.md#what-is-running) |
| `IsStarted`, `InStandbyMode`, `IsShutdown` | `Status` | [Scheduler](scheduler.md#scheduler-status) |
| `trigger.GetNextFireTimeUtc()` | `trigger.NextFireTimeUtc` | [Schedules](schedules.md#read-a-trigger) |
| `WithIntervalInMinutes(5)` | `WithInterval(TimeSpan.FromMinutes(5))` | [Schedules](schedules.md#intervals) |
| `WithMisfireHandlingInstruction…()` | `WithMisfireInstruction(…)` | [Schedules](schedules.md#misfire-instructions) |
| `ModifiedByCalendar("holidays")` | `WithCalendarName("holidays")` | [Schedules](schedules.md#trigger-builders) |
| `TimeOfDay` | `TimeOnly` | [Schedules](schedules.md#times-of-day) |
| `SystemTime` | `TimeProvider` | [Schedules](schedules.md#the-clock) |
| `map.GetIntValue("retries")` | `map.GetInt("retries")` | [Jobs](jobs.md#read-job-data) |
| `scheduler.JobFactory = …` | `UseJobFactory(…)` | [Jobs](jobs.md#job-factories) |
| `JobListenerSupport` and the other base classes | Implement the interface | [Listeners](listeners.md#listener-classes) |

Two more habits help:

- Search your code for the old name on [Renamed types and members](names.md). It lists the ones that this table leaves out.
- Treat a listener that compiles with suspicion. An old signature still compiles, and Quartz refuses it when it is registered. See [Listeners](listeners.md#listeners-are-told-which-scheduler-is-calling).

## Before you go live

- Every trigger that ran before is listed, with the next run you expect. [Compare the lists](../triggers/query.md) from before and after.
- No trigger is in the state `ERROR`. A job class that moved needs an alias. See [Rename or move a job class](../jobs/rename.md).
- Paused job groups are paused again. The pause does not survive the upgrade. See [Database](database.md#paused-job-groups).
- Alerts and dashboards use the new metric names. See [Telemetry](telemetry.md).
- Your own checks accept the trigger state `Executing`. A guard such as `state == TriggerState.Normal` now fails for a busy trigger. See [Scheduler](scheduler.md#trigger-states).

## Next

- [Behavior that changes silently](behavior.md)
- [Packages and target framework](packages.md)
- [Upgrade a 3.x database](database.md)
- [Operations](../operations/index.md): the checklist for production
