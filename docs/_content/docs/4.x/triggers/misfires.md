---
title: Misfires
description: What happens to a run that was missed because the scheduler was down or busy, and how to change it.
---

**By default, a missed run happens once, as soon as the scheduler can.** If five runs were missed, you get one, not five. Then the schedule goes on. The exception is a simple trigger that repeats forever: it waits for its next time.

A run is missed when it starts later than the misfire threshold:

- The scheduler was stopped, or no server was running.
- All workers were busy, or a [concurrency limit](../jobs/execution-groups.md) held the job back.
- The trigger was [paused](pause.md) and is resumed.
- `[DisallowConcurrentExecution]` made it wait for another run.
- A calendar-interval, daily or recurrence trigger has a [start time in the past](#a-start-time-in-the-past).

The in-memory store forgets its triggers when the app stops. Only a [database store](../stores/database.md) can catch up after a restart.

## Choose what happens

A job that brings everything up to date needs one late run, or none. Set the instruction on the schedule:

<!-- snippet: sample_triggers_misfires_instruction -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
    .WithIdentity("sync-orders")
    .WithCronSchedule("0 0 * * * ?", schedule => schedule
        .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))));
```
<!-- endSnippet -->

| The missed run | Choose |
|---|---|
| Is still useful late, such as a nightly report | `FireAndProceed`, the default |
| Is pointless late, such as an hourly sync | `DoNothing` |
| Counts each time, such as one invoice per hour | `IgnoreMisfires`, or a [backfill](backfill.md) |

`context.ScheduledFireTimeUtc` in the job is the time that was missed. `context.FireTimeUtc` is when it really started.

:::caution[`IgnoreMisfires` can start a flood]
It runs every missed time, one after the other, as fast as workers allow. A trigger that runs every minute has 1,440 runs to make up after a day.
:::

### Cron, calendar-interval, daily and recurrence triggers

| Instruction | What happens |
|---|---|
| `SmartPolicy` (default) | The same as `FireAndProceed` |
| `FireAndProceed` | One run now, then the schedule |
| `DoNothing` | Skips to the next time |
| `IgnoreMisfires` | Every missed run |

### Simple triggers

The default depends on how often the trigger repeats:

| Trigger | `SmartPolicy` does |
|---|---|
| Runs once | `FireNow`: runs now |
| Repeats a number of times | `NowWithExistingCount`: starts again now and makes up all runs |
| Repeats forever | `NextWithRemainingCount`: waits for the next time |

The names have two parts. "Now" runs at once, and "Next" waits. "Existing" does not count the missed runs, so all of them still happen, later. "Remaining" counts them as done.

:::note
A one-time trigger with a "Next" instruction never runs if it is missed.
:::

A trigger that [measures from completion](simple.md#wait-between-runs) has at most one missed run. The "Next" instructions wait one interval, and all others run it now.

### A start time in the past

A calendar-interval, daily or recurrence trigger counts from its start time, even when that is past. It then has a missed run as soon as you schedule it, and by default runs once at once. In memory, that happens at every start of the app. `DoNothing` prevents it.

A cron trigger goes to its next time, and a simple trigger that repeats starts now.

## Set a default for all triggers

`DefaultMisfireHandling` (4.6 and later) applies to each trigger that has no instruction of its own:

<!-- snippet: sample_triggers_misfires_default -->
```csharp
builder.AddQuartz(q => q.ConfigureScheduler(options =>
    options.DefaultMisfireHandling = DefaultMisfireHandling.DoNothing));
```
<!-- endSnippet -->

For simple triggers, `FireAndProceed` means `FireNow`, and `DoNothing` means `NextWithRemainingCount`. The default is written into a trigger when it is scheduled. Triggers that are already stored keep theirs, and so do triggers that arrive over the [HTTP API](../http-api/jobs-and-triggers.md). Set the same value on every node.

## Allow a run to be late

| Store | Threshold |
|---|---|
| Database | 1 minute |
| In memory | 5 seconds |

Change it for one trigger with `WithMisfireThreshold` (4.6 and later). This run may start up to 15 minutes late and is still on time:

<!-- snippet: sample_triggers_misfires_threshold -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<RunPayroll>(trigger => trigger
    .WithIdentity("run-payroll")
    .WithCronSchedule("0 0 2 * * ?")
    .WithMisfireThreshold(TimeSpan.FromMinutes(15))));
```
<!-- endSnippet -->

Do this for jobs that wait behind a concurrency limit. In a cluster, update every node to 4.6 first, because older ones ignore it. To change it for all triggers, set `MisfireThreshold` on [the store](../reference/configuration/database.md).

## Find misfires

- `ITriggerListener.TriggerMisfired` is called for each one. See [Listeners](../jobs/listeners.md).
- With `UseExecutionHistory()`, the database keeps them. See [Execution history](../operations/history.md).
- Many misfires at busy times mean too few workers. See [Size the pools](../operations/sizing.md).

## Next

- [Backfill past fire times](backfill.md)
- [Overlap policies](overlap.md)
- [Nothing is firing](../operations/diagnose.md)
