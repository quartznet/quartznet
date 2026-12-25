---
title: Continuations
description: Run a job after another one has finished, depending on how it ended.
moved_from: [/how-tos/job-continuations/]
---

A continuation is a trigger that waits for another trigger instead of a time. This import runs in six hours, and the second job runs when it has succeeded:

<!-- snippet: sample_triggers_continuations_once -->
```csharp
ImportRequest input = new("eu-west");

ScheduledOneOffJob import = await scheduler.ScheduleJob<ImportOrders, ImportRequest>(
    input,
    TimeSpan.FromHours(6),
    cancellationToken: cancellationToken);

await scheduler.ScheduleJob<ReconcileOrders, ImportRequest>(
    input,
    Continuation.After(import.TriggerKey),
    cancellationToken: cancellationToken);
```
<!-- endSnippet -->

The wait is kept in the job store (4.2 and later). With a database, it survives a restart, and any node can run the second job.

## Continuation or chain

| | Continuation | Chain |
|---|---|---|
| Runs | Once, after one run | After every run of the first job |
| Kept in | The job store | Your code, on each node |
| You can list, pause or cancel it | Yes | No |
| Use it for | Work planned at run time | "Whenever the nightly import fails, send an alert" |

A chain is a listener. Register it on every node:

<!-- snippet: sample_triggers_continuations_chain -->
```csharp
JobChainingJobListener chain = new("nightly-chain");
chain.AddJobChainLink(
    new JobKey("import-orders", "nightly"),
    new JobKey("alert-operations", "nightly"),
    ContinuationCondition.OnFailure);

builder.AddQuartz(q => q.AddJobListener(chain));
```
<!-- endSnippet -->

`JobChainingJobListener` is in `Quartz.Listeners`. The second job must be stored, so make it durable.

:::caution[A continuation of a cron trigger runs once]
It waits for the next run of that trigger and is then used up. To follow every run, use a chain.
:::

## Choose the outcome

The default is `OnSuccess`. Combine conditions with `|`:

<!-- snippet: sample_triggers_continuations_trigger -->
```csharp
ITrigger alert = TriggerBuilder.Create()
    .WithIdentity("alert-operations", "nightly")
    .ForJob("alert-operations", "nightly")
    .StartAfter(
        new TriggerKey("import-orders", "nightly"),
        ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation)
    .Build();

await scheduler.ScheduleJob(alert, cancellationToken: cancellationToken);
```
<!-- endSnippet -->

| Condition | The first job |
|---|---|
| `OnSuccess` | Returned, and did not report a failure |
| `OnFailure` | Threw and has no retries left, or [reported a failure](../jobs/results.md) |
| `OnCancellation` | Was canceled and stopped |
| `OnVeto` | Did not run, because a [listener](../jobs/listeners.md) refused it |
| `OnAnyOutcome` | Any of these |

- When the outcome does not match, the continuation is deleted, together with everything that waits for it.
- [Retries](../jobs/retries.md) count as part of the run. A continuation waits until the last attempt.
- A run that could not start, for example because the job could not be created, has no outcome. The continuation keeps waiting.
- `StartAfter` works with the other methods of a trigger. With `StartAt`, it runs after the first job but not before that time. With a schedule, the schedule begins after the first job.

## Schedule it in time

The trigger it waits for must be in the store, or scheduling throws `ObjectDoesNotExistException`. A one-time trigger is gone as soon as it has run. So schedule both together, before the first one can finish. `ScheduleJobs` takes both in one call, in any order.

Triggers that wait for each other in a circle are refused with `JobPersistenceException`.

## When the first trigger is deleted

Without a first run, there is no outcome:

- A continuation with `OnAnyOutcome` runs.
- Any other goes to the state `Error` and stays there. Delete it with `UnscheduleJob`, or run it with `ResetTriggerFromErrorState`.

The same happens to a one-time first trigger when its node crashes during the run. If the first job requests recovery, that recovery run does not start the continuation.

## See what is waiting

<!-- snippet: sample_triggers_continuations_list -->
```csharp
PagedResult<TriggerHeader> waiting = await scheduler.QueryTriggers(
    new TriggerQuery { State = TriggerState.Awaiting },
    cancellationToken);

foreach (TriggerHeader trigger in waiting.Items)
{
    Console.WriteLine($"{trigger.Key} waits for {trigger.ContinuesAfter}");
}
```
<!-- endSnippet -->

A waiting trigger has no fire time and cannot be paused or misfire. Once released, it is an ordinary trigger.

## Declare one in a file

Schedule files take a continuation on any trigger:

```json nocheck
{
  "Name": "reconcile-orders",
  "JobName": "reconcile-orders",
  "ContinuesAfter": { "Name": "import-orders", "Group": "nightly" },
  "ContinuationCondition": "OnSuccess",
  "Simple": { "RepeatCount": 0 }
}
```

The first trigger can be anywhere in the file, or already in the store. Combine conditions with `|`. See [Schedule from JSON and XML files](../configuration/schedule-files.md).

## Before you use it in an older cluster

Run the [4.2 schema change](../upgrade/schema/4x-releases.md), then update every node, then schedule continuations. A 4.1 node does not release them, and can start one too early when it pauses and resumes it.

## Next

- [Run a job once](../jobs/run-once.md)
- [Report a job's result](../jobs/results.md)
- [Retry failed jobs](../jobs/retries.md)
