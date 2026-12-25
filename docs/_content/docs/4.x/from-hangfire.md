---
title: Coming from Hangfire
description: What each Hangfire call becomes in Quartz.NET 4, and the differences to check before you move a job.
moved_from: [/how-tos/coming-from-hangfire/]
---

In Hangfire a job is a method call that is stored and replayed. In Quartz it is a class, and a separate trigger says when it runs. This page maps Hangfire 1.8 to Quartz.NET 4. Not sure yet? [Compare the two](comparison.md) first.

## Turn a method call into a job

The arguments become the typed input of the job, and services come from the constructor:

<!-- snippet: sample_start_from_hangfire_job -->
```csharp title="SendWelcomeEmail.cs"
public sealed class SendWelcomeEmail(IMailer mailer) : IJob<string>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        string email,
        CancellationToken cancellationToken = default)
    {
        return mailer.SendWelcome(email, cancellationToken);
    }
}
```
<!-- endSnippet -->

Then schedule it:

<!-- snippet: sample_start_from_hangfire_once -->
```csharp
// BackgroundJob.Enqueue<IMailer>(mailer => mailer.SendWelcome("ada@example.com"))
await scheduler.ScheduleJob<SendWelcomeEmail, string>(
    "ada@example.com",
    TimeSpan.Zero,
    cancellationToken: cancellationToken);

// BackgroundJob.Schedule<IMailer>(mailer => …, TimeSpan.FromDays(1))
ScheduledOneOffJob tomorrow = await scheduler.ScheduleJob<SendWelcomeEmail, string>(
    "ada@example.com",
    TimeSpan.FromDays(1),
    cancellationToken: cancellationToken);

// BackgroundJob.Delete(jobId)
await scheduler.UnscheduleJob(tomorrow.TriggerKey, cancellationToken);
```
<!-- endSnippet -->

A recurring job is declared with its schedule at startup:

<!-- snippet: sample_start_from_hangfire_recurring -->
```csharp
// RecurringJob.AddOrUpdate<Importer>("nightly-import", importer => importer.Run(), "0 2 * * *")
builder.AddQuartz(q =>
{
    q.UseDefaultTimeZone(TimeZoneInfo.Utc);

    q.ScheduleJob<NightlyImport>(trigger => trigger
        .WithIdentity("nightly-import")
        .WithCronSchedule("0 0 2 * * ?"));
});
```
<!-- endSnippet -->

A small job can also be [a lambda](jobs/delegates.md) (4.3 and later).

## Find the matching call

| Hangfire | Quartz.NET |
|---|---|
| `BackgroundJob.Enqueue`, `Schedule` | `scheduler.ScheduleJob<TJob, TInput>(input, delay)` |
| `BackgroundJob.Delete(id)` | `scheduler.UnscheduleJob(triggerKey)` |
| `BackgroundJob.Reschedule` | `scheduler.RescheduleJob(triggerKey, trigger)` |
| `BackgroundJob.ContinueJobWith` | [`StartAfter(parentTriggerKey)`](triggers/continuations.md) on the next job's trigger (4.2 and later) |
| `RecurringJob.AddOrUpdate` | `q.ScheduleJob<T>(…)` at startup, `scheduler.ScheduleJob(…)` later |
| `RecurringJob.RemoveIfExists` | `scheduler.DeleteJob(jobKey)` |
| `RecurringJob.TriggerJob` | `scheduler.TriggerJob(jobKey)` |
| `IBackgroundJobClient`, `IRecurringJobManager` | `IScheduler`, injected |

| Hangfire | Quartz.NET |
|---|---|
| `[AutomaticRetry]` | [`[RetryPolicy]`](jobs/retries.md) on the class (4.4 and later), or a policy on the trigger |
| `[DisableConcurrentExecution]` | `[DisallowConcurrentExecution]` |
| `[Queue]` | [`[ExecutionGroup]`](jobs/execution-groups.md) on the class (4.3 and later), or `WithExecutionGroup` on the trigger |
| `[JobDisplayName]` | `WithDescription` |
| Job filters | [Middleware](jobs/middleware.md) or [listeners](jobs/listeners.md) |
| `PerformContext` | `IJobExecutionContext` |
| Hangfire.Console | [`ReportProgress` and log capture](jobs/progress.md) (4.3 and later) |

| Hangfire | Quartz.NET |
|---|---|
| `AddHangfire`, `UseSqlServerStorage` | `AddQuartz` with [`UsePersistentStore`](stores/database.md) |
| `AddHangfireServer` | `AddQuartzHostedService` |
| `WorkerCount` | `q.UseDefaultThreadPool(maxConcurrency: n)`, 10 by default |
| `Queues` of a server | `q.ServeExecutionGroups(…)` (4.6 and later) |
| `UseHangfireDashboard` | `AddQuartzDashboard` and [`MapQuartzDashboard`](dashboard/index.md) |
| `IDashboardAuthorizationFilter` | `RequireAuthorization(…)` on the mapping |
| Tables created at startup | `ProvisionSchema()`, or [your own migration](stores/schema.md) |

## Check these differences

### Cron expressions {#cron}

| | Hangfire | Quartz.NET |
|---|---|---|
| Fields | Five, or six with seconds | Six or seven, seconds first |
| Time zone | UTC | That of the server |
| Sunday | `0` | `1` |
| Day of month and day of week both set | Both must match | Either may match |

- Put `0` in front of a five-field expression: `0 2 * * *` becomes `0 0 2 * * ?`. With `*` in front, the job runs every second of that minute.
- Or keep the expression as it is with [`CronFormat.Unix`](reference/cron-dialects.md).
- Write weekdays as names. `MON` means the same in both, `1` does not.
- Set UTC once for all triggers with `q.UseDefaultTimeZone(TimeZoneInfo.Utc)` (4.7 and later), or per trigger with `InTimeZone`.
- `0 0 2 13 * FRI` runs on every 13th and on every Friday, not only on a Friday the 13th.

### Retries are off until you turn them on {#retries}

Hangfire retries every job ten times by default. Quartz retries nothing without a policy. This one, for all jobs of the scheduler, comes close to Hangfire's:

<!-- snippet: sample_start_from_hangfire_retry -->
```csharp
builder.AddQuartz(q => q.UseDefaultRetryPolicy(RetryPolicy.Exponential(
    maxAttempts: 10,
    initialDelay: TimeSpan.FromSeconds(15),
    factor: 2,
    maxDelay: TimeSpan.FromHours(1),
    jitter: 0.2)));
```
<!-- endSnippet -->

`UseDefaultRetryPolicy` needs 4.4. After the last attempt a recurring trigger goes on with its schedule. To stop it instead, as a failed job stops in Hangfire, use `PauseTriggerWhenRetriesExhausted()`. A retry that would come at or after the next planned run is dropped. See [Retries](jobs/retries.md).

### Jobs of a crashed server {#recovery}

Hangfire puts them back in the queue. Quartz runs a job again only if it asks for that with `RequestRecovery()`. In both, write jobs so that [a second run does no harm](jobs/idempotency.md).

### Overlapping runs {#overlap}

`[DisableConcurrentExecution]` keeps a worker waiting for a lock, and fails when the time is up. `[DisallowConcurrentExecution]` uses no worker: the next run starts when the current one ends. To skip that run, or to cancel the current one, choose an [overlap policy](triggers/overlap.md).

### Queues {#queues}

An execution group names the work, and each server can choose the groups it runs:

<!-- snippet: sample_start_from_hangfire_queues -->
```csharp
builder.AddQuartz(q =>
{
    // [Queue("reports")]
    q.ScheduleJob<MonthlyReport>(trigger => trigger
        .WithIdentity("monthly-report")
        .WithCronSchedule("0 0 3 1 * ?")
        .WithExecutionGroup("reports"));

    // BackgroundJobServerOptions.Queues: this server runs nothing else
    q.ServeExecutionGroups("reports");

    // At most two at a time, counted over all servers
    q.UseExecutionLimits(limits =>
        limits.ForGroup("reports", maxConcurrent: 2, ExecutionLimitScope.Cluster));
});
```
<!-- endSnippet -->

A server that serves only `reports` does not run triggers without a group. A group that no server serves waits.

### Missed runs {#misfires}

| `MisfireHandlingMode` | Cron trigger |
|---|---|
| `Relaxed`, the default | `FireAndProceed`, the default |
| `Strict` | `IgnoreMisfires` |
| `Ignorable` | `DoNothing` |

A run counts as missed after one minute with a database store, and after five seconds in memory. See [Misfires](triggers/misfires.md).

### Short intervals {#intervals}

Hangfire looks for recurring jobs every 15 seconds and [plans them by the minute](https://docs.hangfire.io/en/latest/background-methods/performing-recurrent-tasks.html). Quartz has no such step. An expression with seconds runs exactly as written, so check that you want it.

### Finished jobs {#history}

Hangfire stores a record per job: succeeded ones for a day, failed ones until you act. Quartz deletes a one-time job when it is done, and keeps [execution history](operations/history.md) instead: 24 hours and 2,000 runs per scheduler by default, failed runs included. Call `UseExecutionHistory()` to keep it in the database (4.2 and later).

### Dashboard access {#dashboard}

Hangfire's dashboard answers local requests until you add a filter. Quartz's stops the app at startup until you call `RequireAuthorization`, or `AllowAnonymous` if you mean it.

## Move step by step

Both can run in one app, with tables of their own.

1. Add Quartz with its database store beside Hangfire.
2. Move one recurring job: remove it with `RecurringJob.RemoveIfExists`, then deploy it as a Quartz job.
3. Send new one-time jobs to Quartz, and let Hangfire finish those it has.
4. Remove Hangfire when its queues and its scheduled jobs are empty.

:::caution[Not in both]
A recurring job that is registered in both runs twice, and nothing warns you.
:::

## Next

- [Quick start](quick-start.md)
- [Run a job once](jobs/run-once.md)
- [Retries](jobs/retries.md)
- [Clustering](operations/clustering.md)
