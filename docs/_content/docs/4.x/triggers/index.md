---
title: Triggers
description: Choose the kind of trigger for a schedule, and set what every trigger has in common.
moved_from: [/how-tos/multiple-triggers/, /tutorial/more-about-triggers/]
---

Use a cron trigger unless you have a reason not to. It covers most schedules:

<!-- snippet: sample_triggers_index_trigger -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
    .WithIdentity("send-digest")
    .WithCronSchedule("0 0 7 ? * MON-FRI")
    .EndAt(new DateTimeOffset(2027, 12, 31, 23, 59, 59, TimeSpan.Zero))));
```
<!-- endSnippet -->

## Choose a kind

| You want | Use | Example |
|---|---|---|
| A time of day, on some days | [Cron](cron.md) | Weekdays at 7:00 |
| A fixed interval, or one run | [Simple](simple.md) | Every 5 minutes |
| An interval of days, weeks or months | [Calendar interval](intervals.md) | Every 10 days |
| An interval inside a daily window | [Daily](intervals.md#an-interval-inside-a-daily-window) | Every 72 minutes, 8:00 to 17:00 |
| A pattern cron cannot say | [Recurrence rule](recurrence.md) | Every other Monday |
| To run after another trigger | [Continuation](continuations.md) | After the import succeeds |
| One run with input, from code | [Run a job once](../jobs/run-once.md) | An email in five minutes |

## Settings every trigger has

| Method | Default | What it does |
|---|---|---|
| `WithIdentity` | A random name | Names the trigger. Always set it |
| `ForJob` | | The job to run, when the trigger is built apart from it |
| `StartAt`, `StartNow` | Now | When the schedule begins |
| `EndAt` | None | The last moment the trigger may fire. A run due exactly then still happens |
| `WithPriority` | 5 | Who goes first when workers are short |
| `UsingJobData` | | [Data](../jobs/data.md) for the runs of this trigger |
| `WithCalendarName` | None | [Dates to leave out](calendars.md) |
| `WithMisfireThreshold` | The store's | How late a run may start. See [Misfires](misfires.md) |
| `WithOverlapPolicy` | Run side by side | What happens when the last run [is still going](overlap.md) |
| `WithRetryPolicy` | The job's | [Retries](../jobs/retries.md) after a failure |
| `WithJobTimeout` | The job's | [How long a run may take](../jobs/timeouts.md) (4.10 and later) |
| `WithExecutionGroup` | None | The group whose [concurrency limit](../jobs/execution-groups.md) applies |
| `WithPreferredNode` | None | The [cluster node](../operations/node-affinity.md) to run on |

Priority only decides between triggers that are due at the same time. A higher number goes first.

## Give one job several triggers

Add the job once and make it durable. Then add each trigger with `ForJob`:

<!-- snippet: sample_triggers_index_several -->
```csharp
builder.AddQuartz(q =>
{
    q.AddJob<SyncOrders>(job => job
        .WithIdentity("sync-orders")
        .StoreDurably()
        .UsingJobData("batch-size", 50));

    q.AddTrigger<SyncOrders>(trigger => trigger
        .ForJob("sync-orders")
        .WithIdentity("sync-orders-hourly")
        .WithCronSchedule("0 0 * * * ?"));

    q.AddTrigger<SyncOrders>(trigger => trigger
        .ForJob("sync-orders")
        .WithIdentity("sync-orders-nightly")
        .WithCronSchedule("0 30 2 * * ?")
        .UsingJobData("batch-size", 500)); // wins over the job's value
});
```
<!-- endSnippet -->

- The job reads `context.MergedJobDataMap`. Where both have a key, the trigger's value wins.
- Without `StoreDurably()`, a job is deleted together with its last trigger.
- To add a trigger to a stored job while the app runs, call [](api:Quartz.IScheduler.ScheduleJob) with the trigger alone.

To run a job each time the scheduler starts, use `RunAtStartup`. See [Run a job once](../jobs/run-once.md).

## See when a trigger fires next

`GetUpcomingFireTimes` (4.7 and later) lists up to 100 coming fire times. `DescribeSchedule` (4.8 and later) puts the schedule into words:

<!-- snippet: sample_triggers_index_preview -->
```csharp
TriggerKey key = new("send-digest");

List<DateTimeOffset>? next = await scheduler.GetUpcomingFireTimes(
    key,
    count: 10,
    cancellationToken);

ITrigger? trigger = await scheduler.GetTrigger(key, cancellationToken);
string? text = trigger?.DescribeSchedule(); // "Every weekday at 07:00 (Europe/Helsinki)"
```
<!-- endSnippet -->

- The list leaves out what the trigger's calendar excludes. It is `null` when the trigger does not exist.
- A paused trigger answers the times it would have if it were resumed.
- Show the description to people, and do not parse it. The wording can change in any release.

To check a schedule before you store it, see [Test jobs and schedules](../jobs/testing.md).

## Next

- [Cron triggers](cron.md)
- [Time zones and daylight saving](time-zones.md)
- [Misfires](misfires.md): what happens to a run that was missed
- [Reschedule and edit triggers](reschedule.md)
- [What a restart changes](../configuration/restarts.md)
