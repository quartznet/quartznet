---

title: Job Outcomes
---

# Job Outcomes

A job can say what its run achieved: a result, a one-line summary, named metrics, and for a run that works
through tenants, files or accounts, what it achieved for each. The execution history records them, and keeps a
status per job that outlives its rows.

## Report a result

Set `IJobExecutionContext.Result` to a `JobRunReport`:

<!-- snippet: sample_job_outcome_report -->
```csharp
public sealed class ReleaseStaleReservationsJob : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        int scanned = await CountReservations(cancellationToken);
        int released = await ReleaseStale(cancellationToken);

        // A run that found nothing to do is a success, recorded as Skipped.
        context.Result = released == 0
            ? JobRunReport.Skipped("no stale reservations").With("scanned", scanned)
            : JobRunReport.Succeeded($"released {released}").With("scanned", scanned).With("released", released);
    }

    private static ValueTask<int> CountReservations(CancellationToken cancellationToken) => new(1200);

    private static ValueTask<int> ReleaseStale(CancellationToken cancellationToken) => new(0);
}
```
<!-- endSnippet -->

| `JobRunResult` | Means | A success |
|---|---|---|
| `Succeeded` (0) | The job did its work | Yes |
| `Failed` (1) | The job threw, or reported a failure | No |
| `Cancelled` (2) | The firing was interrupted and the job stopped | No |
| `Skipped` (3) | The job found nothing to do | Yes |

The history stores the integer. New members are appended; none is renumbered.

## Report items

A run that works through tenants, files or accounts reports each one as a `JobRunItem` (4.10):

<!-- snippet: sample_job_outcome_items -->
```csharp
[DisallowConcurrentExecution]
public sealed class SendInvoicesJob(ITenantDirectory tenants, IInvoiceSender invoices) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        ConcurrentBag<JobRunItem> items = [];

        try
        {
            await Parallel.ForEachAsync(
                await tenants.List(cancellationToken),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
                async (tenant, token) =>
                {
                    try
                    {
                        int sent = await invoices.Send(tenant, token);
                        items.Add(sent == 0 ? JobRunItem.Skipped(tenant, "no invoices due") : JobRunItem.Succeeded(tenant, $"{sent} sent"));
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // One tenant's failure is that tenant's item, not the run's exception.
                        items.Add(JobRunItem.Failed(tenant, e.Message));
                    }
                });
        }
        finally
        {
            // Failed when any tenant failed, otherwise Succeeded, otherwise Skipped. Set even when the run is
            // cancelled, which the history records as Cancelled with the tenants it finished.
            context.Result = JobRunReport.FromItems(items, "nightly invoices");
        }
    }
}

public interface ITenantDirectory
{
    ValueTask<IReadOnlyList<string>> List(CancellationToken cancellationToken);
}

public interface IInvoiceSender
{
    ValueTask<int> Send(string tenant, CancellationToken cancellationToken);
}
```
<!-- endSnippet -->

`FromItems` decides the run's result: `Failed` when any item failed, otherwise `Succeeded` when any succeeded,
otherwise `Skipped`. To keep a run with failed items a success, report the items on a success:

<!-- snippet: sample_job_outcome_items_success -->
```csharp
// Recorded and shown all the same, and the job's status and health stay green.
context.Result = JobRunReport.Succeeded("nightly invoices") with { Items = items };
```
<!-- endSnippet -->

The two choices, for a run of 20 tenants with 1 failed:

| | `FromItems`: `Failed` | `Succeeded() with { Items = … }` |
|---|---|---|
| History row `Result` | `Failed` | `Succeeded` |
| `ItemCount`, `FailedItemCount`, `Items` | 20, 1, failed first | The same |
| Summary | `1 of 20 items failed: acme.`, then the job's own | The same |
| `context.Outcome`, [continuations](job-continuations.md) | `Failed`, `OnFailure` | `Succeeded`, `OnSuccess` |
| `jobException` in `JobWasExecuted` | A `JobReportedFailureException` whose message is the summary; its `Report` has the items | `null` |
| Span status | `Error`, the summary as its description | As for a success |
| [Job status](#read-a-job-s-status), [health](#jobs-that-need-attention) | `ConsecutiveFailures` +1; *Failing*, with the summary | Healthy; `LastSummary` is the summary |
| `RequireSuccessWithin` | Not met while a tenant keeps failing | Met |
| History result filter and chart | *Failed* | *Succeeded* |
| History *With failed items* filter | Listed | Listed |

* `FromItems` makes the job need attention while any item fails. A success with items keeps status and health
  green, and leaves the failure in the history only.
* `WithItem(key, result, message)` adds one item to a copy, and replaces one already under that key. Each call
  copies the list: for many items, or a parallel loop, collect a list and use `FromItems` or
  `with { Items = … }`. The report keeps a copy of the list it is given.
* The tally names at most three keys: `5 of 9 items failed: a, b, c and 2 more.` It comes first, so a long summary
  of the job's own is what the cut to 1,000 characters shortens.
* A reported failure is not retried. Catch per item, and never catch an `OperationCanceledException`.
* A report class of your own carries items by implementing `IJobRunReport.Items` (4.11); without it, it records
  none. Its list is read once the job has returned, with the same cuts: a `null` item is left out, and a list that
  throws while it is read, as one the job is still filling can, costs the run its items and nothing else.
* For the fan-out model this serves, see [One job over every tenant](../multi-tenancy.md#one-job-over-every-tenant).

## Which result is recorded

The first rule that holds wins:

1. The firing was cancelled: `Cancelled`.
2. The job threw: `Failed`.
3. `context.Result` is an `IJobRunReport`: its `Result`.
4. Otherwise: `Succeeded`.

* The summary, metrics and items are recorded whichever rule wins. When an item failed, the recorded summary
  starts with the tally, `1 of 20 items failed: acme.`, whatever the result. A run
  [handed back](retrying-failed-jobs.md#a-job-a-shutdown-stops) at a shutdown is the one exception: its summary starts
  with `Handed back for recovery: …`, then the tally. That sentence is 63 characters, so the tally still survives the
  cut to 1,000.
* Any other `context.Result` is ignored. `NativeJob` keeps an exit code there.
* `ExecutionHistoryEntry.Succeeded` is `true` for `Succeeded` and `Skipped`.
* The `quartz.job.execution.duration` histogram and the `Quartz.Job.Execute` span carry the same result,
  lower-cased, as `quartz.job.result`, with or without the history. See
  [Metrics](../packages/opentelemetry-integration.md#metrics) and
  [Failed spans](../packages/opentelemetry-integration.md#failed-spans).

## Report or throw

Both are a failure to everything that hears of the run. Only a throw makes the scheduler retry.

| | Throw | `JobRunReport.Failed(…)` |
|---|---|---|
| Recorded as `Failed` | Yes | Yes |
| `context.Outcome`, a wait's `FiringResult.Outcome` | `Failed` | `Failed` |
| Runs `OnFailure` [continuations](job-continuations.md) and `JobChainingJobListener` links | Yes | Yes |
| `jobException` in `IJobListener.JobWasExecuted` | What was thrown | A `JobExecutionException` with the summary as its message, around a `JobReportedFailureException` |
| Span status, `error.type` on the span and on `quartz.job.execution.duration` | `Error`, the exception type | `Error`, `Quartz.JobReportedFailureException` |
| `exception` span event | [By default](../packages/opentelemetry-integration.md#exceptions-as-span-events) | Never: nothing was thrown |
| Retried under its [retry policy](retrying-failed-jobs.md) (the trigger's, the job type's or the default) | Yes | No |
| `RefireImmediately`, `UnscheduleFiringTrigger`, `UnscheduleAllTriggers` | Yes | No |
| Raises `TriggerRetriesExhausted` | Yes | No |
| `ExceptionMessage`, `ExceptionType` on the history row | Set | `null`: the summary says it |

* A listener tells the two apart with `jobException.InnerException is JobReportedFailureException` and a
  `null` `jobException.StackTrace`; its `Report` is what the job set. A job that throws what `FromReport` builds
  passes the first test, but it threw: its exception has a stack trace, and it is retried.
* `JobExecutionException.FromReport(report, jobDetail)` (4.11) builds what the listener is handed, for a test of a
  listener or a retry policy. The scheduler builds it with the same method. A job that throws it threw: it is retried,
  and its history row and span name the exception.
* A report with no summary gets the message "The job reported a failure and gave no summary."
* A run whose report says `Cancelled` is `ExecutionOutcome.Cancelled` and runs `OnCancellation`
  continuations, as the history records it. It hands listeners no exception.
* Before 4.10 a reported `Failed` was history only. See the
  [migration guide](../migration-guide.md#upgrading-from-4-9-to-4-10).

## Limits

| What | Limit | Over it |
|---|---|---|
| `Summary` | 1,000 characters, `JobRunReport.MaxSummaryLength` | Cut, never inside a surrogate pair |
| `Metrics` as JSON | 4,000 characters, `JobRunReport.MaxMetricsLength` | Dropped whole, with log event [`1059`](../log-events.md) |
| A metric value | Its text must not throw | Metrics dropped whole, with log event [`1060`](../log-events.md), naming the metric. The run is still recorded |
| `Items` as JSON | 16 KB, `JobRunReport.MaxItemsLength` | Failed items kept first, then cancelled, skipped and succeeded, each in the job's order; the rest left off. `ItemCount` and `FailedItemCount` still count every item |
| An item's `Key` | 200 characters, `JobRunReport.MaxItemKeyLength` | Cut, never inside a surrogate pair |
| An item's `Message` | 500 characters, `JobRunReport.MaxItemMessageLength` | Cut, never inside a surrogate pair |

Metrics are written by value type, without reflection:

| Value | JSON |
|---|---|
| `string`, `bool`, `null` | As is |
| Integers, `decimal`, finite `double` and `float` | Number |
| `NaN`, `±Infinity` | String: `"NaN"`, `"Infinity"`, `"-Infinity"` |
| `DateTimeOffset`, `DateTime` | Round-trip string, `"O"` |
| `TimeSpan` | Constant string, `"c"` |
| `Guid` | String |
| Enum | Its name |
| Anything else | Its invariant-culture text |

* Every character outside ASCII is escaped, so 4,000 characters is also 4,000 bytes, and 16 KB of items is 16 KB.
* The in-memory history keeps each row's items, up to 16 KB a row: size `MaxEntriesPerScheduler` for jobs that
  report many.
* `With(name, value)` returns a copy. A name already present takes the new value.

## What else the history records

| Where | What |
|---|---|
| `ExecutionHistoryEntry.Result` | The result. `null` on a row written before 4.4 |
| `ExecutionHistoryEntry.EffectiveResult` | `Result`, or `Succeeded`/`Failed` from `Succeeded` on an older row. Filters, tiers and statuses use it |
| `Summary`, `MetricsJson` | What the job reported |
| `ExceptionMessage` | The message of what the job threw, not the scheduler's wrapper. `null` if it did not throw |
| `Manual` | `true` for a run `IScheduler.TriggerJob` asked for |
| `FireInstanceId` | The firing's id, as on its span and log scope. Not unique across restarts |
| `Input`, `InputTooLarge` | The run's input, when the history [records inputs](#record-a-run-s-input) |
| `Items`, `ItemCount`, `FailedItemCount` | From 4.10, the run's [items](#report-items), failed first, and how many there were and how many failed. `null` on a run with no items. A listing may leave `Items` out; `GetExecution` carries them |
| The misfire feed | A vetoed firing, with `MisfireReason.Vetoed`. `CountMisfires` does not count it |

`TriggerJob` marks its trigger with `SchedulerConstants.ManualTrigger` (`QRTZ_MANUAL_TRIGGER = "true"`) in
the trigger's `JobDataMap`. The key persists in every store and shows in `MergedJobDataMap`.

## Keep history by result

<!-- snippet: sample_job_outcome_retention -->
```csharp
builder.Services.AddQuartzExecutionHistory(options =>
{
    options.Retention = TimeSpan.FromDays(1);
    options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(30);
    options.RetentionByResult[JobRunResult.Skipped] = TimeSpan.FromHours(1);
    options.MisfireRetention = TimeSpan.FromDays(7);

    // A job that runs every second keeps its latest 100 runs, and every failure.
    options.MaxEntriesPerJob = 100;
    options.MaxEntriesPerScheduler = 20_000;
});
```
<!-- endSnippet -->

| `ExecutionHistoryOptions` | Default | What |
|---|---|---|
| `Retention` | 24 hours | Age of every result without a tier |
| `RetentionByResult` | Empty | Age per `JobRunResult`, matched on `EffectiveResult` |
| `MisfireRetention` | `null`: `Retention` | Age of the misfire feed |
| `MaxEntriesPerJob` | `0`: no cap | Rows kept per job, earliest-fired out first. `Failed` rows are exempt |
| `MaxEntriesPerScheduler` | 2000 | The backstop, per feed, oldest out first whatever the result. `0` records nothing |

* Every age must be positive and `MaxEntriesPerJob` must not be negative, or the host fails at startup.
* `TimeSpan.MaxValue` keeps a result for good, within `MaxEntriesPerScheduler`.
* Both histories apply all five. The [database history](../tutorial/job-stores.md#execution-history-in-the-database)
  applies them by a sweep; its reads apply only the longest age.

## Record a run's input

From 4.4, the history can keep each run's input, so a failure can be run again with it:

<!-- snippet: sample_job_outcome_record_input -->
```csharp
builder.Services.AddQuartzExecutionHistory(options =>
{
    // Off by default: an input can hold secrets, and the history keeps it as plain text.
    options.RecordInput = true;
    options.MaxInputBytes = 64 * 1024;
});
```
<!-- endSnippet -->

| `ExecutionHistoryOptions` | Default | What |
|---|---|---|
| `RecordInput` | `false` | Keep the run's input: the string under `SchedulerConstants.JobInput` |
| `MaxInputBytes` | 16 KB | The most UTF-8 bytes kept. Over it, nothing is kept and `InputTooLarge` is `true` |

* The input is what `ScheduleJob<TJob, TInput>` and `UsingInput` store. The rest of the job data map is not kept.
* The trigger's input wins over the job's, as it did for the run.
* The history keeps it as plain text. It is never logged.
* `GetExecution` carries `Input`. A listing may leave it out; the database history and the HTTP API do.
* The database history needs the 4.4 migration's `JOB_INPUT` and `JOB_INPUT_TOO_LARGE`. See
  [The input columns](../../database/schema-changes.md#the-input-columns).

Run a failure again with its input, as the dashboard's *Run again* does:

<!-- snippet: sample_job_outcome_run_again -->
```csharp
ExecutionHistoryEntry? failed = await history.GetExecution(scheduler.SchedulerName, entryId);
if (failed is null)
{
    return;
}

// The input is the string the scheduler stored, so it goes back as it is. No input: the job's own data.
JobDataMap? data = failed.Input is { } input ? new JobDataMap { [SchedulerConstants.JobInput] = input } : null;
await scheduler.TriggerJob(new JobKey(failed.JobName, failed.JobGroup), data);
```
<!-- endSnippet -->

The job must still be stored. A job without `StoreDurably()` is deleted with its last trigger, so running a
spent one-off again throws `JobPersistenceException`: *The job (…) referenced by the trigger does not exist.*
Store a job you expect to run again with `StoreDurably()`; `ScheduleJob<TJob, TInput>` already stores its job
durably.

## Reach the history

`scheduler.GetExecutionHistoryStore()` hands out the store the scheduler's recorder writes (4.11). The reads on this
page go through it:

<!-- snippet: sample_job_outcome_history_store -->
```csharp
// The store the scheduler's recorder writes, or null when the scheduler keeps no history.
IExecutionHistoryStore? history = await scheduler.GetExecutionHistoryStore(cancellationToken);
if (history is null)
{
    return;
}

// The store can hold other schedulers' rows, so every read names this one.
PagedResult<ExecutionHistoryEntry> latest = await history.QueryExecutions(
    new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Take = 20 },
    cancellationToken);
```
<!-- endSnippet -->

| The scheduler | Answers |
|---|---|
| With `AddQuartzExecutionHistory()`; under `QuartzSchedulerBuilder`, `q.Services.AddQuartzExecutionHistory()` | The in-memory history, the store the scheduler's container resolves |
| With `UsePersistentStore(store => store.UseExecutionHistory())` | The [database history](../tutorial/job-stores.md#execution-history-in-the-database): every node's rows. With `UseClusterObserver()` as well, one that [only reads](../tutorial/job-stores.md#a-process-that-only-reads) |
| Reached over HTTP or through a dashboard agent | A reader of the host's history. Its writers throw `NotSupportedException` |
| A cluster target in the dashboard | The member it prefers. A target held across a re-election keeps its old member's |
| A window onto a store the dashboard attached | The history the dashboard reads for it, which [only reads](../tutorial/job-stores.md#a-process-that-only-reads), when attached with `UseExecutionHistory()`; otherwise `null` |
| No recorder, `MaxEntriesPerScheduler = 0`, or an `IScheduler` of your own | `null` |

* It is the history `GetJobHealth`, `TriggerJobAndWait`, the dashboard and the HTTP API read: one history, whoever asks.
* Name `scheduler.SchedulerName` in every query. The in-memory history keeps every scheduler of the container in one
  store, and the database history every scheduler of the database.
* Do not write to it. A row added there is read as a run the scheduler made, by the job's status, `GetJobHealth` and
  the health check.
  * A cluster observer's or a dashboard window's database history refuses the write with `NotSupportedException`:
    it [only reads](../tutorial/job-stores.md#a-process-that-only-reads).
  * On any other process, started or not, a write to the database history starts this process's
    [sweep](../operations.md#who-sweeps-the-execution-history) of the shared tables, by its own
    `ExecutionHistoryOptions`, 24 hours by default, which may delete rows the nodes still keep.
* Do not dispose it: the recorder writes to it until the container is disposed.
* The injected `IScheduler` builds its scheduler first if nothing has.

## Read a job's status

<!-- snippet: sample_job_outcome_status -->
```csharp
JobRunStatus? status = await history.GetJobRunStatus(schedulerName, new JobKey("release-stale", "billing"));
if (status is { ConsecutiveFailures: > 0 })
{
    Console.WriteLine($"failing {status.ConsecutiveFailures}x since {status.LastSucceededAtUtc}: {status.LastFailureMessage}");
}

PagedResult<JobRunStatus> failing = await history.QueryJobRunStatuses(
    new JobRunStatusQuery { SchedulerName = schedulerName, Failing = true });
```
<!-- endSnippet -->

| `JobRunStatus` | What |
|---|---|
| `LastFiredAtUtc`, `LastResult`, `LastDuration`, `LastSummary`, `LastEntryId`, `LastSchedulerInstanceId` | The run that fired latest |
| `LastSucceededAtUtc` | The latest `Succeeded` or `Skipped` run |
| `LastFailedAtUtc`, `LastFailureMessage` | The latest `Failed` run, retried or not: its `ExceptionMessage`, else its summary |
| `ConsecutiveFailures` | Occurrences in a row that failed for good. A success resets it; `Cancelled` and a retried failure leave it |
| `RunCount`, `FailureCount` | Every run; occurrences that failed for good |
| `FirstFiredAtUtc` | The earliest run recorded |

* A status is folded from each row as it is recorded, so it outlives trimming.
* A run that completes after a later-fired run is counted. It does not change the `Last*` run fields or
  `ConsecutiveFailures`.
* `JobRunStatusQuery` pages by job group, then name. `Failing = true` lists `ConsecutiveFailures > 0`;
  `Jobs` names the jobs.

| Store | Statuses |
|---|---|
| In-memory history | At most `MaxEntriesPerScheduler` per scheduler. The job that ran longest ago goes first |
| [Database history](../tutorial/job-stores.md#execution-history-in-the-database) | One per job, in `QRTZ_JOB_STATUS`, committed with each row. Deleted once its job is gone and its last run is older than the longest age |
| The one [`AddQuartzHttpClient`](../packages/http-client.md) registers | The host's, when it is 4.4 or later and its store keeps them; otherwise `NotSupportedException` |
| An `IDashboardHistoryStore` of your own | `NotSupportedException` |

::: warning One job run many times at once
The database history writes each run's row and its job's status in one transaction. Runs of one job
that complete at the same moment take turns on that job's status row, each holding it through its
commit, before its trigger completes. Measured on PostgreSQL with one job, 500 one-off firings and 10
workers: 113–248 firings a second with the row alone, 77–189 with the row and the status. With the
history off, or with runs spread over many jobs, nothing waits. See
[The execution history's status row](../operations.md#the-execution-history-s-status-row).
:::

## Read a trigger's status

From 4.9, the history keeps a `TriggerRunStatus` per trigger beside the job's: `JobRunStatus`'s members, keyed by
`Trigger`, folded by the same rule. One job with two schedules can then show one failing and one working.

<!-- snippet: sample_trigger_run_status -->
```csharp
// One read for every trigger a page lists, as the dashboard's Triggers listing makes it.
PagedResult<TriggerRunStatus> statuses = await history.QueryTriggerRunStatuses(new TriggerRunStatusQuery
{
    SchedulerName = schedulerName,
    Triggers = [new TriggerKey("hourly", "billing"), new TriggerKey("nightly", "billing")]
});

foreach (TriggerRunStatus status in statuses.Items)
{
    if (status.ConsecutiveFailures > 0)
    {
        Console.WriteLine($"{status.Trigger} failing {status.ConsecutiveFailures}x: {status.LastFailureMessage}");
    }
}
```
<!-- endSnippet -->

| What it counts | |
|---|---|
| The firings of the trigger's own key | A replace or reschedule under the same key keeps the status |
| Not a firing after which the trigger is finalized | A one-off's only firing and the last of a series leave none |
| Not a manual run, a backfill or a recovery | Each runs under a trigger of its own. A successful *Run again* clears the job's `ConsecutiveFailures`, not the trigger's |
| Not a 4.8 node's firings | During a rolling upgrade a status counts the 4.9 nodes' firings only |

* `TriggerRunStatusQuery` pages by trigger group, then name. `Triggers` names the triggers; `Failing = true` lists
  `ConsecutiveFailures > 0`.

| Store | Statuses |
|---|---|
| In-memory history | At most `MaxEntriesPerScheduler` per scheduler, counted apart from the job statuses. The trigger that ran longest ago goes first |
| [Database history](../tutorial/job-stores.md#execution-history-in-the-database) | One per trigger, in `QRTZ_TRIGGER_STATUS`, committed with each row after the job's. Deleted once its trigger is gone and its last run is older than the longest age |
| The one [`AddQuartzHttpClient`](../packages/http-client.md) registers | The host's, when it is 4.9 or later and its store keeps them; otherwise `NotSupportedException` |
| An `IDashboardHistoryStore` of your own | `NotSupportedException` |

## Filter the history

<!-- snippet: sample_job_outcome_query -->
```csharp
PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery
{
    SchedulerName = schedulerName,
    Job = new JobKey("release-stale", "billing"),
    FiredFrom = since,
    Results = [JobRunResult.Failed, JobRunResult.Cancelled]
});

foreach (ExecutionHistoryEntry row in page.Items)
{
    // EffectiveResult answers for rows written before 4.4, which carry no Result.
    Console.WriteLine($"{row.FiredAtUtc:O} {row.EffectiveResult} {row.Summary} {row.MetricsJson}");
}
```
<!-- endSnippet -->

| `ExecutionHistoryQuery` | Matches |
|---|---|
| `Job` | One job key, exactly |
| `Trigger` | One trigger key, exactly. From 4.6 |
| `FireInstanceId` | One firing, exactly. From 4.6 |
| `FiredFrom` | Fired at or after, inclusive |
| `FiredBefore` | Fired before, exclusive |
| `Results` | `EffectiveResult` in the set. An empty set matches nothing |
| `HasFailedItems` | At least one failed item (`true`), or none (`false`), whatever the result. A row with no items is one of the others. From 4.10 |

* `MisfireHistoryQuery.Job` and, from 4.6, `MisfireHistoryQuery.Trigger` narrow the misfire feed the same way,
  and `MisfireHistoryQuery.Reasons` to some `MisfireReason`s. An empty set matches nothing. A row a 4.2 node
  wrote has no reason and matches `Missed`.
* A cancelled run matches `FailedFinally = true`.

### Read one firing's outcome

<!-- snippet: sample_job_outcome_by_firing -->
```csharp
// fireInstanceId came from IJobExecutionContext.FireInstanceId, JobProgressChanged or QueryFireInstances.
PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery
{
    SchedulerName = schedulerName,
    FireInstanceId = fireInstanceId
});

if (page.Items.FirstOrDefault() is { } outcome)
{
    Console.WriteLine($"{outcome.EffectiveResult} after {outcome.Duration}: {outcome.Summary ?? outcome.ExceptionMessage}");
}
```
<!-- endSnippet -->

* The row is written when the run ends. Before that, or once retention has trimmed it, the page is empty.
* To wait for the row rather than poll for it, use `WaitForFiring` with the trigger's key; see
  [Trigger it and wait for the outcome](one-off-job.md#trigger-it-and-wait-for-the-outcome). Its `Outcome`
  says what the scheduler saw, and `Execution.EffectiveResult` what the run achieved.
* The [database history](../tutorial/job-stores.md#execution-history-in-the-database) seeks either lookup on
  an index of its own from 4.6. A database created earlier gets them from the optional
  [4.6 migration](../../database/schema-changes.md#version-4-6); without it, a lookup scans the scheduler's rows.

## Count runs over time

From 4.4. One call counts every run a window holds, per bucket of fire time:

<!-- snippet: sample_job_outcome_statistics -->
```csharp
ExecutionStatistics statistics = await history.QueryExecutionStatistics(new ExecutionStatisticsQuery
{
    SchedulerName = schedulerName,
    Job = new JobKey("release-stale", "billing"),
    FiredFrom = since,
    BucketSize = TimeSpan.FromHours(1)
});

foreach (ExecutionStatisticsBucket bucket in statistics.Buckets)
{
    // One bucket per hour that holds a run, oldest first.
    Console.WriteLine($"{bucket.StartUtc:O} {bucket.RunCount} runs, {bucket.FailedCount} failed, p95 {bucket.P95Duration}");
}
```
<!-- endSnippet -->

| `ExecutionStatisticsQuery` | What |
|---|---|
| `SchedulerName` | Required |
| `SchedulerInstanceId`, `JobContains`, `TriggerContains`, `FailedFinally`, `Job`, `Trigger`, `FireInstanceId`, `FiredFrom`, `FiredBefore`, `Results` | As on `ExecutionHistoryQuery`. `Trigger` and `FireInstanceId` from 4.6 |
| `JobGroup` | One job group, exactly |
| `BucketSize` | Default one hour; at least `MinimumBucketSize`, one minute |

| `ExecutionStatisticsBucket` | What |
|---|---|
| `StartUtc` | A whole multiple of the bucket size: an hour starts on the hour, a day at midnight UTC |
| `SucceededCount`, `FailedCount`, `CancelledCount`, `SkippedCount`, `RunCount` | Runs by `EffectiveResult`. A retried failure counts as failed |
| `P50Duration`, `P95Duration`, `MaxDuration` | Over every run in the bucket, whatever its result |

* A bucket with no run is left out. `Buckets` is oldest first.
* A percentile interpolates between the two runs either side of rank `(n - 1) * p`, as SQL's
  `PERCENTILE_CONT` does. Every store gives the same answer.
* The age bound applies, as it does to a listing.

| Store | How it counts |
|---|---|
| In-memory history | Every row it holds |
| [Database history](../tutorial/job-stores.md#execution-history-in-the-database), PostgreSQL and Oracle | One `GROUP BY`; the percentiles are `PERCENTILE_CONT` |
| Database history, SQL Server, MySQL, SQLite and Firebird | One statement; `ROW_NUMBER` returns at most five runs a bucket, and the store interpolates. Needs SQL Server 2012+, MySQL 8.0+, SQLite 3.25+ or Firebird 3+; an older server fails the read |
| The one [`AddQuartzHttpClient`](../packages/http-client.md) registers | The host's store, through [`…/history/statistics`](../packages/http-api.md#run-statistics). `NotSupportedException` from a host before 4.4 |
| A store of your own | The default: reads `QueryExecutions` 1,000 rows at a time, newest first, and stops at `ExecutionStatistics.DefaultRowLimit` (10,000) with `Truncated` set |

Measured on 1,000,000 rows over 30 days:

| Read | PostgreSQL 15 | SQL Server 2022 | MySQL 8.0 |
|---|---|---|---|
| Whole scheduler, last 24 hours, by the hour | 30 ms | 140 ms | 430 ms |
| Whole scheduler, 30 days, by the day | 550 ms | 155 ms | 2.5 s |
| One job, 7 days, by 6 hours | 2 ms | 20 ms | 10 ms |

## See it in the dashboard and over HTTP

| Where | What |
|---|---|
| History page | The result, the summary, a chip per metric and a *Manual* badge on each row, and from 4.10 a run's failed-item count. Filters for results, for one job or trigger, for a window and for the runs with failed items. A chart of runs over time. See [Execution history and misfires](../packages/dashboard.md#execution-history-and-misfires) |
| Jobs page | *Last run*, *Last success* and *failing ×N* per job, and from 4.10 *Succeeds within*. See [Job run status](../packages/dashboard.md#job-run-status) |
| Overview, Job Detail | From 4.10, the jobs that [need attention](#jobs-that-need-attention), and a *Health* panel. See [Job health](../packages/dashboard.md#job-health) |
| Job Detail page | A *Runs* panel and the job's chart. *View execution history* opens that job's rows only |
| Execution page | The result, the summary, a table of the run's items, a table of metrics, *Manual*, the fire instance id and the input. *Run again* on a final failure, for a job [still stored](#record-a-run-s-input) |
| HTTP API | The members on each row, `input` on one execution, the filters, the `…/history/job-status` routes and `…/history/statistics`. See [Execution history](../packages/http-api.md#execution-history) |

```http
GET /quartz-api/schedulers/QuartzScheduler/history/executions?jobGroup=billing&jobName=release-stale&results=Failed,Cancelled
GET /quartz-api/schedulers/QuartzScheduler/history/job-status?failing=true
```

* A vetoed firing is listed only when `reasons` names `Vetoed`, so a 4.3 client can read the default listing.
  The dashboard and `AddQuartzHttpClient` ask for it.
* A scheduler in another process whose host is older than 4.4 has no statuses and cannot filter. The dashboard
  leaves the columns out and says so on the History page.

## Jobs that need attention

`scheduler.GetJobHealth()` answers which jobs need attention, and why (4.10). The Quartz health check, the
dashboard, the HTTP API and MCP give the same answer.

| Reason | When | Status |
|---|---|---|
| `Failing` | The job's latest occurrences failed for the last time: `ConsecutiveFailures > 0`. A run that reported `JobRunReport.Failed` counts | `Degraded` |
| `TriggerInError` | A trigger of the job is in `ERROR`: the scheduler or its store could not start a firing. One reason per trigger | `Degraded` |
| `NoSuccessWithin` | The job is held to a window, and its last success fired longer ago than the window | The window's status |

### Declare a window on the job

<!-- snippet: sample_job_outcome_declared_window -->
```csharp
builder.Services.AddQuartz(q =>
{
    // Degraded once the reservations have not been released for two hours.
    q.AddJob<ReleaseStaleReservationsJob>(job => job
        .WithIdentity("release-stale", "billing")
        .StoreDurably()
        .RequireSuccessWithin(TimeSpan.FromHours(2)));
});
```
<!-- endSnippet -->

* `RequireSuccessWithin(within, status)` writes `QRTZ_SUCCESS_WITHIN` and `QRTZ_SUCCESS_WITHIN_STATUS` to the
  job's data map, as strings. They travel with the stored job, so every node and reader sees the window. A 4.9 node
  keeps them as data. No migration.
* `within` must be positive. `status` is `Degraded`, the default, or `Unhealthy`.
* `job.GetSuccessRequirement()` reads it back. A value that does not parse reads as no window.
* A job that clears its own data map loses its window.

### Ask which jobs need attention

<!-- snippet: sample_job_outcome_job_health -->
```csharp
List<JobHealth> needAttention = await scheduler.GetJobHealth(cancellationToken: cancellationToken);
foreach (JobHealth job in needAttention)
{
    // Failing, TriggerInError for each trigger in ERROR, NoSuccessWithin once its window has passed.
    string why = string.Join(", ", job.Reasons.Select(reason => reason.Kind));
    Console.WriteLine($"{job.Job} is {job.Status}: {why}");
}
```
<!-- endSnippet -->

| `JobHealthQuery` | Default | What |
|---|---|---|
| `Jobs` | `null`: every job | The jobs to answer for. A selection reads their windows fresh |
| `IncludeHealthy` | `false` | Answer the jobs with nothing wrong too |

* Gravest first, then by group and name. Each job's `Reasons` are gravest first.
* The window runs from `JobRunStatus.LastSucceededAtUtc`, on the scheduler's clock. A `Skipped` run is a success.
* A job with no recorded success is judged from the first time this process evaluated it: per job, shared by every
  reader of the scheduler in this process, the health check and the dashboard included. A job deleted and stored
  again starts afresh once the index no longer holds it.
* For every job, the windows come from an index each process reads again at most once a minute: 500 jobs a page,
  each page's data maps in one read. A window declared on another node reaches that list within a minute. Nothing is
  read until somebody asks.
* The index is read on no caller's token. The first reader waits for it, and a reader cancelled stops waiting while
  the reading goes on; after that, readers are answered from the last reading while the next is made.
* The answer reads the statuses, the triggers in `ERROR` and the windows. It needs a history that keeps a status
  per job; otherwise `NotSupportedException`.
* A scheduler reached over HTTP or through a dashboard agent asks its host, which answers with its own requirements.
  A host older than 4.10 is `NotSupportedException`.

| What | Whose |
|---|---|
| Run statuses | The cluster's with `UseExecutionHistory()` on every node; each node's own with an in-memory history |
| Trigger states, declared windows | The store's |
| `RequiredJobs`, first-evaluation instants | Each process's |

### The health check

The Quartz [health check](../packages/hosted-services-integration.md#health-checks) reports the jobs it requires:

<!-- snippet: sample_job_outcome_health_check -->
```csharp
builder.Services.AddQuartzExecutionHistory();
builder.Services.AddHealthChecks().AddQuartz(options =>
{
    // Degraded once the nightly report has not succeeded for 26 hours.
    options.RequireSuccessWithin(new JobKey("nightly-report", "reports"), TimeSpan.FromHours(26));

    // Unhealthy, so the node leaves the rotation, once the ledger has not closed for 90 minutes.
    options.RequireSuccessWithin(new JobKey("ledger-close", "billing"), TimeSpan.FromMinutes(90), HealthStatus.Unhealthy);
});
```
<!-- endSnippet -->

| `RequiredJobOptions` | Default | What |
|---|---|---|
| `Name`, `Group` | `Group`: `DEFAULT` | The job |
| `SucceededWithin` | None; must be positive | How long ago its last success may have fired |
| `Status` | `Degraded` | What the check reports while the job is late. `Unhealthy` for a job that must never be late. `Healthy` is refused |

* A job is required when `RequiredJobs` names it, or when it [declares a window](#declare-a-window-on-the-job). A
  `RequiredJobs` entry wins over the job's own window.
* A required job is judged as `GetJobHealth` judges it: failing or a trigger in `ERROR` is *Degraded* inside its
  window too, and a passed window is its `Status`. A job with no requirement never moves the check.
* The check reports the worst of the scheduler's own verdict and each required job's status. It does not read
  the jobs of a scheduler that is already *unhealthy*. It does read them in standby.
* The message names the gravest job, says what is wrong with it, and counts the others. The data has one entry per
  required job that needs attention, keyed `<group>.<name>`: `lastSucceededAtUtc` (or `never`),
  `consecutiveFailures`, `succeededWithin` and `reasons`, the kinds by name.
* Every check reads the required jobs' statuses in one call, and the triggers in `ERROR` in one more.
* The check never waits for the index: until its first reading has finished, it judges `RequiredJobs` alone, so a
  liveness probe is not held by a first scan of a large store. `GetJobHealth` and the dashboard wait for it.
* `ReadDeclaredWindows = false` limits the check to `RequiredJobs`: it reads nothing of the stored jobs, so no index
  scan runs for the check. Turn it off on a store of tens of thousands of jobs when the windows are configured.
* A job given twice keeps the later entry. `RequireSuccessWithin` replaces the earlier one.
* A check on an `AddQuartzHttpClient` scheduler judges in its own process over the proxy's reads. Its answer can
  differ from the host's when the two are configured differently.

The statuses come from the execution history, which must keep them: see the table under
[Read a job's status](#read-a-job-s-status).

| The scheduler's history | Result |
|---|---|
| None | The host fails at startup, naming `AddQuartzExecutionHistory()` and `UsePersistentStore(store => store.UseExecutionHistory())` |
| Its status read throws `NotSupportedException` | The host fails at startup, with the store's reason |
| A remote host older than 4.4, through `AddQuartzHttpClient` | The check reports *unhealthy*, with the host's reason. Startup cannot tell |
| None, or no status, with no `RequiredJobs` | Windows the jobs declare are left out, and [event `4037`](../log-events.md) is logged once. The jobs are read for this once per process, not once a minute. A check cannot know of a declared window before the scheduler stores it |

`RequiredJobs` binds from configuration. A `TimeSpan` is `d.hh:mm:ss`, so 26 hours is `1.02:00:00`:

```json
{
  "HealthChecks": {
    "Quartz": {
      "RequiredJobs": [
        { "Name": "nightly-report", "Group": "reports", "SucceededWithin": "1.02:00:00" },
        { "Name": "ledger-close", "Group": "billing", "SucceededWithin": "01:30:00", "Status": "Unhealthy" }
      ]
    }
  }
}
```

Bind it with `services.Configure<QuartzHealthCheckOptions>(configuration.GetSection("HealthChecks:Quartz"))`,
or under the scheduler's name for a named scheduler.

## A history store of your own

* Keep `Result`, `Summary`, `MetricsJson`, `Manual`, `FireInstanceId`, `Input` and `InputTooLarge` on the rows
  you store, and from 4.10 `Items`, `ItemCount` and `FailedItemCount`. The recorder sets them, the items already
  fitted to their 16 KB. Return `Input` and `Items` from `GetExecution`; a listing may leave them out.
* Apply `HasFailedItems` (4.10). A store that ignores it answers the History page's *With failed items* filter with
  every row.
* Apply the filters above, `MisfireHistoryQuery.Job`, `Trigger` and `Reasons`. A store that ignores `Trigger`
  or `FireInstanceId` answers a lookup with every row.
* Count only `MisfireReason.Missed` rows in `CountMisfires`.
* `QueryJobRunStatuses` and `GetJobRunStatus` are default interface members. The first throws
  `NotSupportedException`; the second asks the first for one job. Implement `QueryJobRunStatuses` to keep
  a status beside the rows, updated as each row is recorded.
* `QueryTriggerRunStatuses`, from 4.9, is a default interface member that throws `NotSupportedException`, and the
  dashboard's Triggers listing then leaves its *Last run* column out. Your store decides which firings it folds;
  the recorder does not tell it whether a firing finalized its trigger.
* `QueryExecutionStatistics` is a default interface member that counts through `QueryExecutions`, up to
  10,000 rows. Implement it to count where the rows are kept. See [Count runs over time](#count-runs-over-time).
