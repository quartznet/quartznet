---
title: Job timeouts
description: Stop jobs that run too long, and treat them as failed.
---

Turn timeouts on, with a limit for every job:

<!-- snippet: sample_jobs_timeouts_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddJobTimeout(TimeSpan.FromMinutes(5)));
```
<!-- endSnippet -->

A job that needs another limit says so:

<!-- snippet: sample_jobs_timeouts_attribute -->
```csharp
[JobTimeout("00:30:00")]
public sealed class ImportFeed(IFeed feed) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // Without the token, nothing can stop the import
        return feed.Import(cancellationToken);
    }
}
```
<!-- endSnippet -->

:::caution[Nothing is limited without `AddJobTimeout`]
It enforces every limit, the attribute's too. Call it without an argument if only jobs with their own limit should have one.
:::

When the time is up, Quartz cancels the job's token and the run fails. A [retry policy](retries.md) applies as after any failure, and each retry gets the full time.

:::caution[A job must listen to its token]
Quartz cannot stop code that ignores the token. Such a job keeps its worker until it returns, and only then fails with a timeout. The analyzer rule `CA2016` finds calls that do not pass the token on.
:::

## Set a limit for one trigger {#trigger}

`WithJobTimeout` works on a trigger and on a job (4.10 and later):

<!-- snippet: sample_jobs_timeouts_trigger -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<ImportFeed>(trigger => trigger
    .WithIdentity("import-feed-weekend")
    .WithCronSchedule("0 0 2 ? * SAT")
    .WithJobTimeout(TimeSpan.FromHours(2))));
```
<!-- endSnippet -->

The first limit found applies:

1. the trigger's `WithJobTimeout`
2. the job's `WithJobTimeout`
3. the class's `[JobTimeout]`
4. the argument of `AddJobTimeout`

`TimeSpan.Zero`, or `"00:00:00"` in the attribute, means no limit. `null` means "use the next one in the list". Mind the difference when limits come from a table where an empty value reads as zero.

The limit is stored with the job's or trigger's data. In a cluster, update every server to 4.10 before you use it: older ones ignore it.

## Find out why a job was stopped {#cause}

`context.GetCancellationCause()` answers inside the job and in listeners (4.11 and later):

| Cause | The token was canceled by |
|---|---|
| `None` | Nothing yet |
| `Timeout` | The time limit |
| `Interrupt` | [Someone who stopped the job](stop.md), or an [overlap policy](../triggers/overlap.md) |
| `Shutdown` | The [shutdown](../operations/shutdown.md) |
| `External` | A token of your own, in a test |

A [listener](listeners.md) recognizes a timeout by its exception (4.11 and later):

<!-- snippet: sample_jobs_timeouts_listener -->
```csharp
public sealed class OverrunListener(ILogger<OverrunListener> logger) : IJobListener
{
    public ValueTask JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken = default)
    {
        if (jobException?.InnerException is JobTimeoutException e)
        {
            logger.LogError("{Job} took over {Limit}", context.JobDetail.Key, e.Timeout);
        }

        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

`JobTimeoutException` is also what the history, traces and metrics show as the type of the error.

## Next

- [Retry failed jobs](retries.md)
- [Stop a running job](stop.md)
- [Limit concurrent jobs](execution-groups.md)
