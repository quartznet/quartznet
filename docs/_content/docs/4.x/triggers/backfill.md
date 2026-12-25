---
title: Backfill past fire times
description: Run a job again for each time its trigger had in a past period.
moved_from: [/how-tos/backfill/]
---

`Backfill` finds the fire times a trigger had in a period and runs its job once for each (4.3 and later):

<!-- snippet: sample_triggers_backfill_range -->
```csharp
// The export did not run on September 1, 2 and 3
BackfillResult result = await scheduler.Backfill(
    new TriggerKey("export-orders"),
    from: new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
    to: new DateTimeOffset(2026, 9, 4, 0, 0, 0, TimeSpan.Zero),
    new BackfillOptions { Spacing = TimeSpan.FromMinutes(5), RequestedBy = "alice" },
    cancellationToken);

Console.WriteLine($"{result.Scheduled} runs scheduled");
```
<!-- endSnippet -->

Use it after an outage, or when a job ran with wrong results. For runs that are missed from now on, set a [misfire instruction](misfires.md) instead.

## Make the job ready for it

A backfilled run starts now, but it is for a time in the past. The job must ask which time that is (4.8 and later):

<!-- snippet: sample_triggers_backfill_job -->
```csharp
public sealed class ExportOrders(IOrderExport export) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset night = context.GetOccurrence().OccurrenceUtc;
        return export.Run(night, cancellationToken);
    }
}
```
<!-- endSnippet -->

`OccurrenceUtc` is right for ordinary runs too, also when they are late, retried or recovered.

:::caution[A job that reads the clock]
A job that uses `DateTimeOffset.UtcNow` to choose its data exports tonight's orders three times.
:::

`GetOccurrence()` also says why the job runs:

| `Origin` | The run comes from | `OccurrenceUtc` |
|---|---|---|
| `Schedule` | The trigger's schedule | The planned time |
| `Manual` | `TriggerJob` | When it was asked for |
| `Backfill` | A backfill | The past fire time |

On 4.3 to 4.7, use `context.GetBackfillSlot()`. It is `null` in an ordinary run.

## Options

| Option | Default | What it does |
|---|---|---|
| `Spacing` | None | Time between the starts. Without it, all start as soon as workers are free |
| `MaxSlots` | 1000 | Refuses a period with more fire times than this |
| `ExecutionGroup` | The trigger's | Counts the runs against another [concurrency limit](../jobs/execution-groups.md) |
| `RequestedBy` | None | Who asked, for the [history](../operations/history.md) (4.10) |

The runs share the workers with everything else. For a long period, set `Spacing` or an execution group with a low limit.

## Which times are found

- `from` is included, and `to` is not. `to` must not be in the future.
- Times that the trigger's [calendar](calendars.md) excludes are left out.
- **There are none before the trigger's start time.** A trigger without `StartAt` starts when it is created.

If the result finds nothing, check `StartTimeUtc`. For a cron trigger, you can [reschedule it](reschedule.md) with an earlier `StartAt`. It does not run for the past because of that.

## Run it again

It is safe to repeat a call that failed halfway. Runs that are still waiting or in progress are not added twice, and `AlreadyScheduled` counts them. Times whose run is complete are run again.

## What is stored

Each run is a one-time trigger named after the original and the time, such as `export-orders@2026-09-01T02:00:00Z`, in a group that starts with `backfill:`. It takes over the trigger's data, priority, retry policy and preferred node. You can pause it or delete it like any other trigger.

The history of the job shows these runs. To see them in the history of the trigger, set `IncludeBackfills` on the query (4.9 and later).

## Errors

All are thrown before anything is scheduled.

| Cause | Exception |
|---|---|
| The trigger does not exist | `ObjectDoesNotExistException` |
| `to` is in the future, or not after `from` | `ArgumentException` |
| More fire times than `MaxSlots` | `ArgumentException` |

## Avoid sending the same thing twice

If the job publishes messages or payments, build a key from the occurrence. It is the same for each retry and recovery of a run:

<!-- snippet: sample_triggers_backfill_key -->
```csharp
FiringOccurrence occurrence = context.GetOccurrence();
TriggerKey trigger = context.RecoveringTriggerKey ?? context.Trigger.Key;

string key = occurrence.Origin switch
{
    FiringOrigin.Schedule => $"{trigger}:{occurrence.OccurrenceUtc:O}",
    FiringOrigin.Manual => $"{trigger}:manual:{occurrence.OccurrenceUtc:O}",
    FiringOrigin.Backfill => $"{trigger}:{context.ScheduledFireTimeUtc:O}",
    _ => throw new UnreachableException()
};
```
<!-- endSnippet -->

A second backfill of the same night gets a new key, because you asked for it to run again. [Recovery and duplicate runs](../jobs/idempotency.md) has more.

## Next

- [Change triggers and calendars](../dashboard/edit.md): backfill from the dashboard
- [Change jobs and triggers](../http-api/jobs-and-triggers.md) over HTTP
- [Execution history](../operations/history.md): find the runs that are missing
