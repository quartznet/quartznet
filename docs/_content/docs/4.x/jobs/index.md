---
title: Write a job
description: Write a job class, give it services, and decide what happens when it fails or overlaps.
moved_from: [/tutorial/more-about-jobs/, /how-tos/job-template/]
---

A job is a class with one method, `Execute`:

<!-- snippet: sample_jobs_index_job -->
```csharp title="ExpireCarts.cs"
public sealed class ExpireCarts(ICartStore carts, ILogger<ExpireCarts> logger) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        int expired = await carts.DeleteExpired(cancellationToken);
        logger.LogInformation("Deleted {Count} expired carts", expired);
    }
}
```
<!-- endSnippet -->

- Pass `cancellationToken` on. Without it, neither a shutdown nor a [timeout](timeouts.md) can stop the job.
- Keep no state in fields. Quartz creates a new object for each run.
- Let exceptions out. Quartz catches and logs them, and can [retry](retries.md) the run.

If a run needs input, implement `IJob<TInput>` instead. [Job data](data.md) shows how.

A class does nothing until something schedules it: [on a schedule](recurring.md) or [once](run-once.md).

## Use services

The constructor takes any service your app has registered. Each run has a dependency injection scope of its own, so a scoped service such as an EF Core `DbContext` belongs to one run. You do not register the job class yourself.

A job cannot take `IScheduler` or `ISchedulerFactory` in its constructor: the app fails at startup. Use `context.Scheduler`, which is the scheduler that runs the job.

If a required service is missing, the job never starts, and all its triggers go to the `Error` state. They stay there until you [reset them](../triggers/reschedule.md).

To prepare the scope before the job is created, for example with the current tenant, see [Job middleware](middleware.md#set-up-the-jobs-scope). To create jobs in another way, set your own `IJobFactory` with `q.UseJobFactory<T>()`.

## Read what is running

The context describes the run:

| Property | What it holds |
|---|---|
| `JobDetail.Key`, `Trigger.Key` | The names of the job and the trigger |
| `ScheduledFireTimeUtc` | The time the schedule asked for |
| `FireTimeUtc` | The time the run started |
| `PreviousFireTimeUtc`, `NextFireTimeUtc` | The neighboring runs of this trigger |
| `MergedJobDataMap` | The [data](data.md#use-named-values) of the job and the trigger |
| `RetryAttempt` | `0`, or the number of the [retry](retries.md) |
| `Recovering` | Whether this run [repeats an interrupted one](idempotency.md#recovery) |
| `Result` | Set it to [report what the run achieved](results.md) |

Use `ScheduledFireTimeUtc`, not the clock, to decide which day or hour a run is about. It stays the same when the run is late or retried.

## When a job throws {#exceptions}

The run is recorded as failed, and the trigger continues with its schedule. The job runs again only if a [retry policy](retries.md) says so.

You can throw any exception. Throw a [](api:Quartz.JobExecutionException) to tell the scheduler something more:

<!-- snippet: sample_jobs_index_unschedule -->
```csharp
throw new JobExecutionException(exception) { UnscheduleFiringTrigger = true };
```
<!-- endSnippet -->

| Property | What happens |
|---|---|
| `UnscheduleFiringTrigger` | This trigger never fires again |
| `UnscheduleAllTriggers` | No trigger of the job fires again |
| `RefireImmediately` | The same run starts over at once. [Prefer a retry policy](retries.md#retry-at-once) |

`RefireImmediately` wins when several are set.

An `OperationCanceledException` after the token was canceled is not a failure. The run is recorded as canceled.

## Prevent overlapping runs {#overlap}

When a run takes longer than its interval, the next one starts beside it. `[DisallowConcurrentExecution]` prevents that:

<!-- snippet: sample_jobs_index_no_overlap -->
```csharp
[DisallowConcurrentExecution]
public sealed class RebuildSearchIndex(ISearchIndex index) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return index.Rebuild(cancellationToken);
    }
}
```
<!-- endSnippet -->

- It applies to one job key, not to the class. Two jobs of the same class with different names still run side by side.
- With a clustered store it holds across all servers. Servers with in-memory stores know nothing of each other.
- A trigger that has to wait can [misfire](../triggers/misfires.md). Its misfire instruction then says whether the run is late or skipped.

To decide per trigger, use an [overlap policy](../triggers/overlap.md). To limit many different jobs together, use an [execution group](execution-groups.md).

## Keep a job without a trigger {#durable}

A job is deleted together with its last trigger. A durable job stays, so you can [run it on demand](run-once.md#run-a-stored-job-now) or schedule it later:

<!-- snippet: sample_jobs_index_durable -->
```csharp
builder.AddQuartz(q => q.AddJob<RebuildSearchIndex>(job => job
    .WithIdentity("rebuild-search-index")
    .StoreDurably()));
```
<!-- endSnippet -->

## Next

- [Run a job on a schedule: three ways](recurring.md)
- [Run a job once](run-once.md)
- [Job data](data.md)
- [Retry failed jobs](retries.md)
- [Recovery and duplicate runs](idempotency.md)
- [Test jobs and schedules](testing.md)
