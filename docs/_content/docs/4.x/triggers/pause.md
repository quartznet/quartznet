---
title: Pause and resume
description: Stop a trigger, a job or a whole group for a while, and record why.
moved_from: [/how-tos/pausing-with-a-reason/]
---

Say why you pause something and who asked, so the next person knows (4.3 and later):

<!-- snippet: sample_triggers_pause_trigger -->
```csharp
TriggerKey key = new("export-orders");

await scheduler.PauseTriggerWith(
    key,
    new PauseDetails { Reason = "Vendor API is down", RequestedBy = "alice" },
    cancellationToken);

// later
await scheduler.ResumeTrigger(key, cancellationToken);
```
<!-- endSnippet -->

The scheduler adds the time. The reason shows in the [dashboard](../dashboard/index.md), the [HTTP API](../http-api/jobs-and-triggers.md) and every trigger listing. A pause lasts until someone resumes it. With a database, it survives a restart.

## Choose what to pause

| Pause | Resume | Covers |
|---|---|---|
| `PauseTriggerWith` | `ResumeTrigger` | One trigger |
| `PauseTriggersWith` | `ResumeTriggers` | A list of triggers (4.4) |
| `PauseJobWith` | `ResumeJob` | All current triggers of a job |
| `PauseJobsWith` | `ResumeJobs` | The same for a list of jobs (4.4) |
| `PauseTriggerGroupsWith` | `ResumeTriggerGroups` | Trigger groups |
| `PauseJobGroupsWith` | `ResumeJobGroups` | Job groups |
| `PauseAllWith` | `ResumeAll` | Every trigger |

Each has a form without details, such as [](api:Quartz.IScheduler.PauseTrigger).

- **A paused group stays paused for what you add later.** A paused job does not: a new trigger for it runs.
- After `PauseAll`, a trigger in a new group is paused in a database store. In memory, it runs.
- A run in progress goes on. To stop it, see [Stop a running job](../jobs/stop.md).
- `TriggerJob` still runs a job whose triggers are paused.
- What is already paused keeps its first reason.
- A reason is cut after 250 characters, and a name after 200.

To stop one server and not the schedule, use `scheduler.Standby()`. It does not pause triggers, and other nodes go on.

## What happens when you resume

Runs that were due during the pause are [misfires](misfires.md). By default, a cron trigger then runs once at once. If it must not, give it the misfire instruction `DoNothing`.

## Read the reason

<!-- snippet: sample_triggers_pause_read -->
```csharp
PauseInfo? pause = await scheduler.GetTriggerPause(
    new TriggerKey("export-orders"),
    cancellationToken);

if (pause is not null)
{
    Console.WriteLine($"{pause.PausedAtUtc:u} {pause.RequestedBy}: {pause.Reason}");
}
```
<!-- endSnippet -->

The answer is `null` when the trigger is not paused, or was paused without a reason. For a trigger that was added to a paused group, it is the group's reason. `GetTriggerGroupPause` and `GetJobGroupPause` ask about a group, and `TriggerHeader.Pause` has it in a [listing](query.md).

Resuming deletes the record. A restart and a [reschedule with `KeepingPause`](reschedule.md#change-the-schedule) keep it.

## Schedule a trigger paused

If you schedule first and pause after, the trigger can fire in between. Do both in one call (4.4 and later):

<!-- snippet: sample_triggers_pause_schedule -->
```csharp
await scheduler.ScheduleJob(
    trigger,
    new ScheduleJobOptions
    {
        PauseReason = "Waiting for sign-off",
        PauseRequestedBy = "alice"
    },
    cancellationToken);
```
<!-- endSnippet -->

`Paused = true` does it without a reason. A [continuation](continuations.md) cannot be stored paused.

## Pause a job that keeps failing

This pauses a trigger when its [retries](../jobs/retries.md) are used up, so that it does not fail again every night:

<!-- snippet: sample_triggers_pause_retries -->
```csharp
builder.AddQuartz(q =>
{
    q.PauseTriggerWhenRetriesExhausted();

    q.ScheduleJob<SyncOrders>(trigger => trigger
        .WithIdentity("sync-orders")
        .WithCronSchedule("0 0 2 * * ?")
        .WithRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(5))));
});
```
<!-- endSnippet -->

The reason is the message of the exception, and the requester is `quartz:retries-exhausted`. Triggers without a retry policy are not affected. A policy from the job or the default does not pause when a [retry has no room](../jobs/retries.md#give-up) before the next run. Fix the cause, then resume the trigger.

## In an older cluster

The reason needs the [4.3 schema change](../upgrade/schema/4x-releases.md). While 4.2 nodes are running, a reason can be missing or out of date.

## Next

- [Reschedule and edit triggers](reschedule.md)
- [Misfires](misfires.md)
- [Find out what is wrong](../dashboard/triage.md)
