---
title: Simple triggers
description: Run a job at a fixed interval, a number of times, or once.
moved_from: [/tutorial/simpletriggers/]
---

This job runs when the app starts and every five minutes after that:

::::tabs[Declare a job]

:::tab[Attributes]

<!-- snippet: sample_triggers_simple_attributes -->
```csharp title="SyncOrders.cs"
[QuartzJob(Name = "sync-orders")]
[SimpleTrigger("00:05:00")]
public sealed class SyncOrders(IOrderApi orders) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return orders.Sync(cancellationToken);
    }
}
```
<!-- endSnippet -->

Register it with `q.AddDeclaredJobs()`.

:::

:::tab[Fluent]

<!-- snippet: sample_triggers_simple_fluent -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
    .WithIdentity("sync-orders")
    .WithSimpleSchedule(TimeSpan.FromMinutes(5))));
```
<!-- endSnippet -->

:::

:::tab[Lambda]

<!-- snippet: sample_triggers_simple_lambda -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob(
    "sync-orders",
    static (IOrderApi orders, CancellationToken cancellationToken) =>
        orders.Sync(cancellationToken),
    trigger => trigger.WithSimpleSchedule(TimeSpan.FromMinutes(5))));
```
<!-- endSnippet -->

:::

::::

The interval counts from the start of the trigger, not from the clock. For runs at :00, :05 and :10, use the [cron trigger](cron.md) `0 0/5 * * * ?`.

## Stop after a number of runs

`repeatCount` counts the runs after the first one:

<!-- snippet: sample_triggers_simple_counted -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("sync-orders-at-opening")
    .ForJob("sync-orders")
    .StartAt(opening)
    .WithSimpleSchedule(TimeSpan.FromSeconds(10), repeatCount: 5) // six runs
    .Build();
```
<!-- endSnippet -->

## Stop at a time

<!-- snippet: sample_triggers_simple_until -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("sync-orders-until-closing")
    .ForJob("sync-orders")
    .WithSimpleSchedule(TimeSpan.FromMinutes(5))
    .EndAt(closing)
    .Build();
```
<!-- endSnippet -->

With both a count and an end time, the trigger stops at whichever comes first.

## Wait between runs

By default an interval is measured from one planned start to the next. A long run can therefore overlap the next one. `MeasureIntervalFromCompletion` (4.7 and later) waits until the run is complete, then counts the interval:

<!-- snippet: sample_triggers_simple_from_completion -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
    .WithIdentity("sync-orders")
    .WithSimpleSchedule(schedule => schedule
        .WithInterval(TimeSpan.FromSeconds(30))
        .RepeatForever()
        .MeasureIntervalFromCompletion())));
```
<!-- endSnippet -->

| | From the start (default) | From completion |
|---|---|---|
| A 10-second job, every 30 seconds, starts at | 0, 30, 60 s | 0, 40, 80 s |
| A run that takes longer than the interval | May overlap the next | Delays the next |
| [Overlap policy](overlap.md) | Applies | Not needed |

- Other triggers of the job can still run beside it. Put `[DisallowConcurrentExecution]` on the job to prevent that.
- With a retry policy, the interval counts from the end of the last attempt.
- With a database, run the [4.7 schema change](../upgrade/schema/4x-releases.md) and update every node first. An older node measures from the start.

## Run once

A trigger without a schedule is a simple trigger that fires once, at `StartAt` or now. For a single run with input, `scheduler.ScheduleJob<TJob, TInput>` is shorter: see [Run a job once](../jobs/run-once.md).

## Limits

- The interval must be longer than zero when the trigger repeats.
- A start time in the past means now.
- The interval is real time. When daylight saving starts or ends, the time of day of the runs [moves by an hour](time-zones.md).

## Next

- [Overlap policies](overlap.md)
- [Misfires](misfires.md)
- [Calendar-interval and daily triggers](intervals.md): every 10 days, or every 72 minutes between 8:00 and 17:00
