---
title: Reschedule and edit triggers
description: Change when a stored job runs, or change a trigger's settings without touching its schedule.
moved_from: [/how-tos/rescheduling-jobs/]
---

| You want to change | Call | Next fire time |
|---|---|---|
| The schedule | `RescheduleJobWith` | Computed again |
| Priority, data, policies and other settings | `UpdateTriggerDetails` | Kept |
| Nothing, only stop it for now | [`PauseTriggerWith`](pause.md) | Kept |

These calls change the job store while the app runs. When you change a schedule in code, the next start stores it. [What a restart changes](../configuration/restarts.md) explains that, and how to keep changes that were made at run time.

## Change the schedule

Take the stored trigger, change its schedule and put it back:

<!-- snippet: sample_triggers_reschedule_replace -->
```csharp
TriggerKey key = new("send-digest");
ITrigger? current = await scheduler.GetTrigger(key, cancellationToken);

if (current is not null)
{
    ITrigger changed = current.GetTriggerBuilder()
        .StartNow()
        .WithCronSchedule("0 30 8 ? * MON-FRI")
        .Build();

    await scheduler.RescheduleJobWith(
        key,
        changed,
        RescheduleJobOptions.KeepingPause,
        cancellationToken);
}
```
<!-- endSnippet -->

- `GetTriggerBuilder` copies everything else: name, job, data, priority and policies.
- `StartNow` begins the new schedule now. Without it, the copy keeps the old start time, and a calendar-interval, daily or recurrence trigger may [run once at once](misfires.md#a-start-time-in-the-past).
- `KeepingPause` leaves a paused trigger paused, with its reason (4.11 and later). Without it, or with plain [](api:Quartz.IScheduler.RescheduleJob), a paused trigger starts running again.
- The result is the first fire time. It is `null` when the old trigger no longer exists, and then nothing is stored.

What starts over: the previous fire time, the number of runs of a simple trigger, and a retry that was waiting. A run in progress is not affected.

The new trigger can have another name, which renames the trigger. It must belong to the same job.

:::caution[Do not edit the trigger you read]
`GetTrigger` returns a copy. A change to it has no effect until you store it.
:::

### Store the new trigger paused

To review a schedule before it goes live, pass a reason instead:

<!-- snippet: sample_triggers_reschedule_paused -->
```csharp
RescheduleJobOptions underReview = new()
{
    PauseReason = "Under review",
    PauseRequestedBy = "alice"
};

await scheduler.RescheduleJobWith(key, changed, underReview, cancellationToken);
```
<!-- endSnippet -->

### Create it or replace it

When you do not care whether the trigger exists:

<!-- snippet: sample_triggers_reschedule_upsert -->
```csharp
await scheduler.ScheduleJob(trigger, ScheduleJobOptions.Replacing, cancellationToken);
```
<!-- endSnippet -->

`ScheduleTrigger` lets you choose what happens to an existing one: keep it, replace it, or keep the earlier of the two. See [Run a job once](../jobs/run-once.md).

## Change settings

`UpdateTriggerDetails` changes only what you name. The schedule, the state and the next fire time stay:

<!-- snippet: sample_triggers_reschedule_update -->
```csharp
bool found = await scheduler.UpdateTriggerDetails(
    new TriggerKey("send-digest"),
    new TriggerDetailsUpdate()
        .WithPriority(10)
        .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing),
    cancellationToken);
```
<!-- endSnippet -->

It returns `false` when there is no such trigger.

| Method | Changes | `null` means |
|---|---|---|
| `WithDescription` | The description | None |
| `WithPriority` | The priority | |
| `WithJobDataMap` | All of the trigger's data, its own [time limit](../jobs/timeouts.md) included | |
| `WithCalendarName` | The [calendar](calendars.md) | No calendar |
| `WithMisfireInstruction` | The [misfire](misfires.md) instruction | |
| `WithMisfireThreshold` | How late a run may be (4.6) | The store's |
| `WithOverlapPolicy` | The [overlap policy](overlap.md) (4.3) | |
| `WithRetryPolicy` | The [retry policy](../jobs/retries.md) | The job's |
| `WithExecutionGroup` | The [execution group](../jobs/execution-groups.md) | No group |
| `WithPreferredNode` | The [preferred node](../operations/node-affinity.md) | |
| `WithMeasureIntervalFromCompletion` | [How a simple trigger counts](simple.md#wait-between-runs) (4.7) | |

Use the misfire enum of the trigger's own kind. A `SimpleTriggerMisfireInstruction` on a cron trigger is refused.

## Remove a trigger

<!-- snippet: sample_triggers_reschedule_remove -->
```csharp
bool removed = await scheduler.UnscheduleJob(
    new TriggerKey("send-digest"),
    cancellationToken);
```
<!-- endSnippet -->

A job that is not durable is deleted with its last trigger. A trigger that is declared in code comes back at the next start.

## Restart a trigger that is in error

A trigger goes to the state `Error` when Quartz cannot start its job, for example because the class was renamed. It does not run again until you reset it. An exception from `Execute` does not cause this.

Fix the cause first, then reset:

<!-- snippet: sample_triggers_reschedule_reset -->
```csharp
PagedResult<TriggerHeader> failed = await scheduler.QueryTriggersInError(cancellationToken);

List<TriggerKey> reset = await scheduler.ResetTriggersFromErrorState(
    failed.Items.Select(trigger => trigger.Key).ToList(),
    cancellationToken);
```
<!-- endSnippet -->

One call reads up to 250 triggers. When `failed.HasMore` is true, repeat it. A trigger in a paused group becomes `Paused`, not `Normal`. If the job's class has moved, see [Rename or move a job class](../jobs/rename.md).

## Next

- [Pause and resume](pause.md)
- [What a restart changes](../configuration/restarts.md)
- [List jobs, triggers and firings](query.md)
- [Change triggers and calendars](../dashboard/edit.md) in the dashboard
