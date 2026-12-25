---
title: Retry failed jobs
description: Run a job again after it fails, with growing waits and an alert when it gives up.
moved_from: [/how-tos/retrying-failed-jobs/]
---

Put a retry policy on the job class (4.4 and later). When the job throws, Quartz runs it again after each wait:

<!-- snippet: sample_jobs_retries_attribute -->
```csharp
// Waits 30s, 1m, 2m, 4m and 8m, each up to 20% shorter or longer
[RetryPolicy(5, "00:00:30", 2, MaxDelay = "00:10:00", Jitter = 0.2)]
public sealed class ImportFeed(IFeed feed) : IJob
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

A waiting retry takes no worker. With a database store it survives a restart, and any server of the cluster can run it.

Without a policy, a failed run is recorded and the job waits for its next scheduled time.

:::caution[Only retry what is safe to repeat]
A job can fail after it has done half of its work. See [make a job safe to repeat](idempotency.md#key).
:::

## Choose the waits {#backoff}

| Policy | Attribute | In code |
|---|---|---|
| Growing waits | `[RetryPolicy(5, "00:00:30", 2)]` | `RetryPolicy.Exponential(5, …)` |
| Equal waits | `[RetryPolicy(3, "00:05:00")]` | `RetryPolicy.Fixed(3, …)` |
| A list of waits | `[RetryPolicy("00:00:10", "00:01:00", "01:00:00")]` | `RetryPolicy.Explicit(…)` |
| No retries | `[RetryPolicy(0)]` | `RetryPolicy.None` |

- The number counts retries after the first failure. `3` means up to four runs.
- `RetryPolicy.None` on a trigger needs 4.4 on every server. An older one erases it.
- `MaxDelay` caps a growing wait.
- `Jitter` makes each wait randomly shorter or longer, `0.2` by up to 20 percent. Jobs that failed together then do not all come back together. It needs 4.2 or later on every server.

## Set a policy for a trigger or for all jobs {#where}

<!-- snippet: sample_jobs_retries_trigger -->
```csharp
builder.AddQuartz(q =>
{
    // for every trigger that has no policy from itself or its job
    q.UseDefaultRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(1)));

    // for this trigger only
    q.ScheduleJob<ImportFeed>(trigger => trigger
        .WithIdentity("import-feed-nightly")
        .WithCronSchedule("0 0 2 * * ?")
        .WithRetryPolicy(RetryPolicy.Explicit(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromHours(1))));
});
```
<!-- endSnippet -->

The first policy found applies:

1. the trigger's own
2. the job's `[RetryPolicy]`
3. the scheduler's default (4.4 and later)

Each server reads the attribute and the default from its own build, so deploy the same to all of them. They also apply to a job you start by hand with `TriggerJob` or in the dashboard.

Mark a job that must never run twice. The attribute wins over the default:

<!-- snippet: sample_jobs_retries_never -->
```csharp
[RetryPolicy(0)]
public sealed class ChargeCard : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // ...
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

## What counts as a failure {#failures}

Any exception that leaves `Execute` is a failure, a [timeout](timeouts.md) included. These are not retried:

- a run that was interrupted or stopped by a shutdown
- a `JobExecutionException` with [one of its directives](index.md#exceptions) set
- a run that [reports a failure](results.md) instead of throwing

Use the last one for an error that a retry cannot fix:

<!-- snippet: sample_jobs_retries_permanent -->
```csharp
public sealed class ImportPriceList(IFeed feed) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await feed.Import(cancellationToken);
        }
        catch (FormatException e)
        {
            // The file is broken, and trying again will not repair it
            context.Result = JobRunReport.Failed(e.Message);
        }
    }
}
```
<!-- endSnippet -->

## Limits

:::caution[A retry never delays the next scheduled run]
Quartz drops a retry that would start within a second of the trigger's next run, or after it. A job that runs every minute with a wait of five minutes is never retried.
:::

- No retry starts after the trigger's end time.
- A retry does not use up a repeat of a simple trigger or a `COUNT` of a recurrence rule.
- A retry that is missed because the scheduler was down is an ordinary [misfire](../triggers/misfires.md).

## Know which attempt is running {#attempt}

`context.RetryAttempt` is `0` for the first run and counts the retries. `context.ScheduledFireTimeUtc` stays the time of the original run. [Test jobs and schedules](testing.md#last-attempt) shows a job that does something else on its last attempt.

## React when a job gives up {#give-up}

After the last retry, the trigger returns to its schedule. To send an alert, use a [listener](listeners.md) (4.2 and later):

<!-- snippet: sample_jobs_retries_listener -->
```csharp
public sealed class GaveUpListener(ILogger<GaveUpListener> logger) : ITriggerListener
{
    public ValueTask TriggerRetriesExhausted(
        ITrigger trigger,
        IJobExecutionContext context,
        JobExecutionException exception,
        CancellationToken cancellationToken = default)
    {
        logger.LogError(
            exception,
            "{Job} gave up after {Retries} retries",
            context.JobDetail.Key,
            context.RetryAttempt);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_jobs_retries_listener_register -->
```csharp
builder.AddQuartz(q => q.AddTriggerListener<GaveUpListener>());
```
<!-- endSnippet -->

| Other ways | Read more |
|---|---|
| Pause the trigger until someone looks at it: `q.PauseTriggerWhenRetriesExhausted()` (4.3 and later) | [Pause and resume](../triggers/pause.md) |
| Find final failures in the history | [Execution history](../operations/history.md) |
| Count `quartz.trigger.retry` and `quartz.trigger.retries_exhausted` | [Traces, metrics and logs](../operations/telemetry.md) |
| Report the job as unhealthy | [Jobs that need attention](../operations/job-health.md) |

:::note
If the policy comes from the job or the default and its wait does not fit before the next run, Quartz gives up without calling the listener. Give such a trigger its own policy with shorter waits.
:::

## Change the policy of a stored trigger {#change}

<!-- snippet: sample_jobs_retries_change -->
```csharp
await scheduler.UpdateTriggerDetails(
    new TriggerKey("import-feed-nightly"),
    new TriggerDetailsUpdate()
        .WithRetryPolicy(RetryPolicy.Fixed(5, TimeSpan.FromMinutes(2))),
    cancellationToken);
```
<!-- endSnippet -->

The change applies from the next failure. `RetryPolicy.None` stops retries. `null` removes the trigger's own policy, so that the job's or the default applies.

## Retry at once

`RefireImmediately` starts the same run over without a wait, and holds its worker. Use it only for a short glitch, and always with a limit:

<!-- snippet: sample_jobs_retries_refire -->
```csharp
try
{
    await publisher.Publish(cancellationToken);
}
catch (HttpRequestException e) when (context.RefireCount < 3)
{
    throw new JobExecutionException(e) { RefireImmediately = true };
}
```
<!-- endSnippet -->

`RefireCount` counts these repeats. It is separate from `RetryAttempt`, and is lost when the app stops.

Do not wait inside the job with `Task.Delay`. That blocks a worker, and a restart loses the attempt.

## Next

- [Recovery and duplicate runs](idempotency.md)
- [Job timeouts](timeouts.md)
- [Report a job's result](results.md)
- [Misfires](../triggers/misfires.md)
