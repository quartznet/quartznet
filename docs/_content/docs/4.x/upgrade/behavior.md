---
title: Behavior that changes silently
description: Code and configuration that still compile on 4.x but do something else than on 3.x.
---

Read this before you start 4.x for the first time. No compile error and no log line points at these changes.

The first three hit the most applications:

- **You never named your scheduler, and you use a database.** 4.x looks for rows under another name and finds no jobs.
- **Your configuration says `json`.** It now selects another serializer.
- **Your jobs read flags or numbers from strings.** Some are read differently.

## Defaults that changed

| Setting | 3.x | 4.x |
|---|---|---|
| Scheduler name, if none is set and you used `new StdSchedulerFactory()` | `DefaultQuartzScheduler` | `QuartzScheduler` |
| Misfire threshold in memory, same case | 60 seconds | 5 seconds |
| `quartz.serializer.type = json` | Newtonsoft.Json | System.Text.Json |
| Triggers fetched at once, with a database | 1 | As many as there are threads |
| Firing rounds in a cluster | Always under the lock | Without the lock where that is safe |
| Trace context stored with a trigger | No | Yes |

The first two came from a `quartz.config` file inside the 3.x package. Applications that used `AddQuartz` or passed their own properties never had them.

:::caution[Keep the scheduler name]
The database stores the scheduler name on every row. If you never set it, set it to the old one, or 4.x starts with an empty schedule:

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduler": { "InstanceName": "DefaultQuartzScheduler" }
  }
}
```
:::

- **Serializer.** Write `newtonsoft` if your data was written by Newtonsoft.Json. See [Serialization](serialization.md).
- **Batches.** To fetch one trigger at a time again, set `MaxBatchSize` to `1`. See [Performance](../operations/performance.md).
- **Trace context.** A trigger that is scheduled inside an `Activity` gets two extra entries in its data. You see them in `MergedJobDataMap` and in the dashboard. To turn it off, set `PropagateTraceContext` to `false` in `ConfigureScheduler`.

## Reading job data

| Code | 3.x | 4.x |
|---|---|---|
| `map["absent"]` | `null` | Throws `KeyNotFoundException` |
| `GetString("absent")`, or a value that is no string | Throws | `null` |
| `GetInt("absent")` and the other named ones | `KeyNotFoundException` | `InvalidCastException`. Only `Get<T>` throws `KeyNotFoundException` |
| `GetBoolean` on `"1"` or `"yes"` | Throws | **`false`** |
| `GetDouble` on `"3.14"` | Parsed in the current culture | Always `3.14` |
| `GetDouble` on `"3,14"` | `3.14` in some cultures | Throws `InvalidCastException` |
| A `DateTime` stored as text ending in `Z` | Converted to local time | Stays UTC |

- A flag stored as `"1"` now reads as off, and `TryGetBoolean` returns `true` for it with the value `false`. Store `true`, or test the text yourself.
- `TryGetValue` and the `TryGet…` methods are the way to read an entry that may be absent.
- **Scheduler context entries are no longer set as job properties.** A property that was filled from `scheduler.Context` keeps its default. See [Jobs](jobs.md#job-factories).

## When a trigger ends

`EndTimeUtc` is now the last instant at which a trigger may fire, for every kind of trigger:

| Trigger | A run due exactly at the end time | Other change |
|---|---|---|
| Simple | Runs. 3.x dropped it | None |
| Calendar interval | Runs. 3.x dropped it | None |
| Daily time interval | Runs | Stops at the end time. 3.x went on until the daily window closed |
| Cron, recurrence | Runs, as before | None |

If you count runs, move the end time one second off the boundary.

These also changed:

- **`DailyTimeIntervalTriggerImpl`** drops the milliseconds of its start and end time.
- **`RescheduleJob`** computes the next run anew if it lies before the trigger's start time. On 3.x such a trigger fired twice.
- **A blank calendar name** means no calendar. On 3.x such a trigger never fired.
- **`RescheduleJob` with an unknown calendar** throws `SchedulerException`. On 3.x the trigger was stored and never fired.

Daylight saving time and cron expressions have [a page of their own](cron.md).

## Exceptions

- Every `IScheduler` method throws `ArgumentNullException` for a missing argument. 3.x threw `SchedulerException` from `ScheduleJob(null, trigger)`, or failed somewhere in the store.
- A database failure is wrapped in one `JobPersistenceException`, not in several. Code that searches the message text may find another text.
- A canceled store call throws `OperationCanceledException`, not `JobPersistenceException`.
- `SchedulingDataValidationException` now derives from `SchedulerException`, so a `catch` for that catches it too.
- `GetScheduler()` after a shutdown throws. 3.x built a new scheduler.
- `Standby()` after a shutdown throws. 3.x did nothing.

## Memory and database stores now agree

Tests often use the in-memory store and production a database. On 3.x they differed in these points:

| Situation | 4.x, both stores |
|---|---|
| Pause trigger groups by prefix | Pauses every group that matches. 3.x in memory paused only the first |
| A job is added to a paused job group | Its triggers start paused. 3.x did this only in memory |
| Pause a trigger in the state `Error` | It stays in `Error`. 3.x in memory lost the error |
| `ResumeAll` with an empty paused group | The group is resumed. 3.x with a database kept it paused |
| List the paused groups after `PauseAll` | No internal marker group in the list |
| Add a job or calendar that exists | `ObjectAlreadyExistsException`. 3.x with a database threw its base class |
| A trigger is late by exactly the misfire threshold | It is a misfire |
| A blocked trigger is released after its time | Its misfire policy applies at once. If nothing is left to fire, it is deleted |

Two differences stay:

- A database stores whole milliseconds, so it refuses a shorter repeat interval with an `ArgumentException`.
- A job that you resume inside a paused group stays resumed in memory. With a database, the next trigger stored for it is paused again.

A pause by prefix covers the groups that exist at that moment. To pause a group before it exists, use its exact name.

## Order of keys

`JobKey` and `TriggerKey` sort by character code, not by the rules of the current culture. Sorted lists can come out in another order.

## What did not change

You do not need to check these:

- The numbers of the misfire instructions in the database, and what each instruction does.
- The order in which trigger data and job data are merged.
- `[PersistJobDataAfterExecution]` saves only data that changed.
- `Shutdown()` does not wait for running jobs unless you ask it to.

## Next

- [Cron and daylight saving time](cron.md)
- [Configuration and hosting](configuration.md)
- [Serialization](serialization.md)
- [Scheduler calls and queries](scheduler.md): what the lifecycle and pause calls do now
