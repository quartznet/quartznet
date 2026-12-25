---
title: Progress and execution logs
description: Show how far a running job is, and keep what it logged with its history.
moved_from: [/how-tos/progress-and-execution-logs/]
---

Call `ReportProgress` as often as you like (4.3 and later). The [dashboard](../dashboard/triage.md) shows a bar with your message:

<!-- snippet: sample_jobs_progress_report -->
```csharp
public sealed class ExportCatalog(ICatalog catalog) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        const int pages = 40;
        for (int page = 1; page <= pages; page++)
        {
            await catalog.ExportPage(page, cancellationToken);
            context.ReportProgress(page * 100 / pages, $"page {page} of {pages}");
        }
    }
}
```
<!-- endSnippet -->

- The call returns at once. Quartz saves the progress at most once a second, and only when it changed.
- The percentage is from 0 to 100. Anything else throws.
- The message is optional and is cut to 250 characters.
- Progress belongs to one run. It is gone when the run ends, and a retry starts without any.

## Read progress in code {#read}

<!-- snippet: sample_jobs_progress_read -->
```csharp
PagedResult<FireInstance> running = await scheduler.QueryFireInstances(
    new FireInstanceQuery(),
    cancellationToken);

foreach (FireInstance run in running.Items)
{
    Console.WriteLine($"{run.JobKey}: {run.Progress}% {run.ProgressMessage}");
}
```
<!-- endSnippet -->

`Progress` is `null` until the job reports something. With a clustered store, this lists the runs of all servers.

To react to each change, implement `JobProgressChanged` in a [job listener](listeners.md) (4.4 and later):

<!-- snippet: sample_jobs_progress_listener -->
```csharp
public sealed class ProgressFeed(ILogger<ProgressFeed> logger) : IJobListener
{
    public ValueTask JobProgressChanged(
        IJobExecutionContext context,
        FireInstanceProgress progress,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("{Job}: {Percent}%", context.JobDetail.Key, progress.Percent);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

It hears only the jobs of its own process, at most once a second for each run.

## Keep the log of each run {#logs}

<!-- snippet: sample_jobs_progress_capture -->
```csharp
builder.AddQuartz(q => q.UseExecutionLogCapture());
```
<!-- endSnippet -->

Quartz then stores what the job logs through `ILogger` with the run in the [execution history](../operations/history.md) (4.3 and later). The job itself does not change, and your other log providers get the same lines.

| Option | Default | What it limits |
|---|---|---|
| `MaxLines` | 200 | Lines kept for each run. At least 1 |
| `MaxBytes` | 16 KB | Size kept for each run. At least 256 bytes |

When a log is too long, the oldest lines go first, and the log starts with a note about it.

- Call `UseExecutionLogCapture` before you add [middleware](middleware.md), so that its lines are kept too.
- Log levels apply as for any provider. To set one only for these logs, use the provider name `QuartzExecutionLog`.
- Do not log secrets. Everyone who can read the history sees these lines.

## Read a log {#read-log}

The dashboard shows the log on the page of a run, and of a run that is still going (4.9 and later). In code, load the run by the `EntryId` of its history row (`GetExecutionHistoryStore` needs 4.11):

<!-- snippet: sample_jobs_progress_read_log -->
```csharp
IExecutionHistoryStore? history =
    await scheduler.GetExecutionHistoryStore(cancellationToken);

if (history is not null)
{
    ExecutionHistoryEntry? run = await history.GetExecution(
        scheduler.SchedulerName,
        entryId,
        cancellationToken);
    Console.WriteLine(run?.Log);
}
```
<!-- endSnippet -->

A list of runs from the database leaves the logs out. Only `GetExecution` returns one.

## Update the database {#database}

A database created before 4.3 needs [two scripts](../upgrade/schema/4x-releases.md): one for progress, one for logs. With the history in the database, the scheduler does not start without the second.

## Next

- [Report a job's result](results.md)
- [Execution history](../operations/history.md)
- [Traces, metrics and logs](../operations/telemetry.md)
