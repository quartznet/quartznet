---
title: Declare jobs with attributes
description: Put a job's name, schedule and behavior on its class, and register all of them with one call.
moved_from: [/tutorial/declaring-jobs-with-attributes/]
---

`[QuartzJob]` declares a job, and each trigger attribute gives it a schedule:

<!-- snippet: sample_jobs_attributes_job -->
```csharp title="ImportPrices.cs"
[QuartzJob(Name = "import-prices", Group = "imports")]
[CronTrigger("0 0 6 ? * MON-FRI", TimeZone = "Europe/Helsinki")]
[CronTrigger("0 0 12 ? * SAT", Name = "import-prices-saturday")]
public sealed class ImportPrices(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

`AddDeclaredJobs()` registers every declared job of the project:

<!-- snippet: sample_jobs_attributes_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

The compiler generates this method from your attributes, so nothing is searched for at run time, and it works with trimming and native AOT. The method exists once the project has a job with `[QuartzJob]`. A wrong cron expression or interval [fails the build](../reference/diagnostics.md).

Attributes need 4.2 or later. [Run a job on a schedule](recurring.md) compares them with the other ways.

## `[QuartzJob]`

| Property | Default | What it sets |
|---|---|---|
| `Name` | The class name | The name of the job |
| `Group` | `DEFAULT` | The group of the job |
| `Description` | None | A text for people |
| `Durable` | `false` | Keep the job when it has no trigger. Always on for a job without a schedule |
| `RequestRecovery` | `false` | Run again [after a crash](idempotency.md#recovery) |
| `Scheduler` | All | The [one scheduler](#several-schedulers) that gets the job |

:::tip[Set the name]
A database store recognizes the job by its name. With a `Name`, you can rename the class later and the job stays the same. See [Rename or move a job class](rename.md).
:::

## Run at fixed times: `[CronTrigger]` {#cron}

The argument is a [cron expression](../triggers/cron.md) with seconds. `TimeZone` takes an IANA or Windows id. Without it, the scheduler's default time zone applies, which is the server's unless you set one.

Repeat the attribute for more schedules.

## Run at an interval: `[SimpleTrigger]` {#interval}

The argument is a time span (4.3 and later). This job runs when the scheduler starts, and then every ten minutes:

<!-- snippet: sample_jobs_attributes_interval -->
```csharp
[QuartzJob(Name = "poll-orders")]
[SimpleTrigger("00:10:00")]
public sealed class PollOrders(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

A day is `"1.00:00:00"`.

| Property | Default | What it sets |
|---|---|---|
| `RepeatCount` | `-1`, forever | How often it repeats after the first run |
| `MeasureIntervalFromCompletion` | `false` | Count the interval from the end of the last run (4.7 and later) |

## Properties of both triggers {#trigger-properties}

| Property | Default | What it sets |
|---|---|---|
| `Name` | The job's name, then `-2`, `-3` | The name of the trigger |
| `Group` | The job's group | The group of the trigger |
| `ConfigurationKey` | None | [Where configuration can replace the schedule](#configuration) |
| `MisfireInstruction` | The scheduler's | What to do about a [missed run](../triggers/misfires.md) |
| `MisfireThreshold` | The store's | How late a run may start, such as `"00:05:00"` (4.6 and later) |
| `Priority` | `5` | Who goes first when all workers are busy |
| `ExecutionGroup` | The job's | The [group whose limit](execution-groups.md) applies |
| `Description` | None | A text for people |

The generated names follow the order of the attributes. If a job has several schedules, name each one, so that adding or moving an attribute does not rename the others.

## Change a schedule in configuration {#configuration}

`ConfigurationKey` names a setting that replaces the schedule (4.3 and later). The value in the attribute is the default:

<!-- snippet: sample_jobs_attributes_configuration -->
```csharp
[QuartzJob(Name = "import-stock")]
[CronTrigger("0 0 6 * * ?", ConfigurationKey = "Jobs:ImportStock:Cron")]
public sealed class ImportStock(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

```json title="appsettings.json"
{
  "Jobs": {
    "ImportStock": {
      "Cron": "0 30 5 * * ?"
    }
  }
}
```

| Setting | Effect |
|---|---|
| Not there | The attribute's schedule applies |
| A cron expression, or an interval for `[SimpleTrigger]` | Replaces it |
| `-` | Switches the trigger off, and removes it from the store (4.7 and later) |
| Anything else, or empty | The app fails at startup |

The setting is read when the app starts. A job whose only trigger is switched off is not stored, unless it is durable.

## Retries, limits and timeouts {#behavior}

These attributes work on every job class, declared or not:

<!-- snippet: sample_jobs_attributes_behavior -->
```csharp
[QuartzJob(Name = "import-customers", RequestRecovery = true)]
[CronTrigger("0 0 1 * * ?")]
[DisallowConcurrentExecution]
[RetryPolicy(3, "00:05:00")]
[JobTimeout("00:30:00")]
[ExecutionGroup("imports")]
public sealed class ImportCustomers(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

| Attribute | Read more |
|---|---|
| `[DisallowConcurrentExecution]` | [Prevent overlapping runs](index.md#overlap) |
| `[PersistJobDataAfterExecution]` | [Remember something between runs](data.md#persist) |
| `[RetryPolicy]` | [Retry failed jobs](retries.md) |
| `[JobTimeout]` | [Job timeouts](timeouts.md). It needs `q.AddJobTimeout()` |
| `[ExecutionGroup]` | [Limit concurrent jobs](execution-groups.md) |

## What attributes cannot say

Write these in code, beside `AddDeclaredJobs()`:

- a start or end time, a calendar or job data
- a [preferred node](../operations/node-affinity.md)
- a [calendar-interval, daily](../triggers/intervals.md) or [recurrence](../triggers/recurrence.md) schedule

Point the trigger at the job with the name and group from the attribute:

<!-- snippet: sample_jobs_attributes_beside -->
```csharp
builder.AddQuartz(q =>
{
    q.AddDeclaredJobs();

    q.AddTrigger<ImportPrices>(trigger => trigger
        .ForJob("import-prices", "imports")
        .WithIdentity("import-prices-campaign", "imports")
        .StartAt(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero))
        .EndAt(new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero))
        .WithCronSchedule("0 0 * * * ?"));
});
```
<!-- endSnippet -->

## Several schedulers

Call `AddDeclaredJobs()` for each [scheduler](../configuration/several-schedulers.md) that should get the jobs:

<!-- snippet: sample_jobs_attributes_scheduler -->
```csharp
builder.AddQuartz("reporting", q => q.AddDeclaredJobs());
```
<!-- endSnippet -->

If a project declares jobs for different schedulers, name the scheduler on the job. The others skip it:

<!-- snippet: sample_jobs_attributes_scheduler_job -->
```csharp
[QuartzJob(Name = "build-reports", Scheduler = "reporting")]
[CronTrigger("0 0 5 * * ?")]
public sealed class BuildReports(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

## Jobs in another project {#other-projects}

`AddDeclaredJobs()` is internal and covers its own project. In a library, write a public method that calls it, and call that from the app.

If the projects use `InternalsVisibleTo`, several such methods are visible at once. Call `AddDeclaredJobsFrom<Assembly>()` then, for example `AddDeclaredJobsFromAcme_Billing()` for `Acme.Billing` (4.3 and later).

## See the generated code

Set `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` in the project file, build, and open `QuartzDeclaredJobs.g.cs` below `obj/`.

## Remove a job {#remove}

Deleting the class or an attribute does not delete the trigger from a database store. [What a restart changes](../configuration/restarts.md) shows how to clean up.

## Next

- [Compiler diagnostics](../reference/diagnostics.md): QZ1001 to QZ1005 are about these attributes
- [Cron triggers](../triggers/cron.md)
- [Time zones and daylight saving](../triggers/time-zones.md)
- [Job data](data.md)
