---
title: Write a history store
description: Keep the record of past runs in a system of your own, such as a log or audit service.
---

Quartz can keep its [execution history](../operations/history.md) in memory or in the database of the job store. Write a store only if the runs belong somewhere else. To act on a run without storing it, a [listener](../jobs/listeners.md) is enough.

Implement `IExecutionHistoryStore`. Five members are required:

<!-- snippet: sample_extend_history_store_store -->
```csharp
public sealed class AuditHistoryStore(IAuditLog log) : IExecutionHistoryStore
{
    public ValueTask AddExecution(
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return log.Write(entry, cancellationToken);
    }

    public async ValueTask<PagedResult<ExecutionHistoryEntry>> QueryExecutions(
        ExecutionHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        // one row more than asked for tells whether there is another page
        List<ExecutionHistoryEntry> rows = await log.FindRuns(
            query, limit: query.Take + 1L, cancellationToken);
        int? total = query.IncludeTotalCount
            ? await log.CountRuns(query, cancellationToken)
            : null;

        return new PagedResult<ExecutionHistoryEntry>(
            rows.Take(query.Take).ToList(), rows.Count > query.Take, total);
    }

    public ValueTask AddMisfire(
        MisfireHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return log.Write(entry, cancellationToken);
    }

    public async ValueTask<PagedResult<MisfireHistoryEntry>> QueryMisfires(
        MisfireHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        List<MisfireHistoryEntry> rows = await log.FindMisfires(
            query, limit: query.Take + 1L, cancellationToken);
        int? total = query.IncludeTotalCount
            ? await log.CountMisfires(query, cancellationToken)
            : null;

        return new PagedResult<MisfireHistoryEntry>(
            rows.Take(query.Take).ToList(), rows.Count > query.Take, total);
    }

    public ValueTask<int> CountMisfires(
        string schedulerName,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        return log.CountMissed(schedulerName, since, cancellationToken);
    }
}
```
<!-- endSnippet -->

Register it *before* anything that turns the history on. That is `AddQuartzExecutionHistory`, the dashboard and the HTTP API:

<!-- snippet: sample_extend_history_store_register -->
```csharp title="Program.cs"
builder.Services.AddSingleton<IExecutionHistoryStore, AuditHistoryStore>();
builder.Services.AddQuartzExecutionHistory();
```
<!-- endSnippet -->

Do not call `UseExecutionHistory()` as well. A scheduler with a name would then use the database tables instead of your store.

## Write rows {#write}

- **Keep every property of the entry**, also those you do not know. `Result`, `Input` and others came after 4.0, and [new ones](index.md#stay-compatible) can follow.
- **One store serves all schedulers and all servers of the app.** Keep `SchedulerName` and `SchedulerInstanceId` with each row.
- **Be quick.** The scheduler waits for your method at the end of each run. If it throws, the error is logged and the row is lost, but the job does not fail.
- **Delete old rows yourself.** `Retention` and the limits in `ExecutionHistoryOptions` are for the built-in stores. Two settings still apply: `RecordInput`, and `MaxEntriesPerScheduler = 0`, which turns the history off.

## Answer queries {#read}

- **Newest first**, and only the scheduler in the query.
- **`HasMore` must be exact.** Read one row more than `Take`, as the sample does. `Take` can be `int.MaxValue`.
- **Fill `TotalCount` only when asked.**
- **`CountMisfires` counts only `MisfireReason.Missed`.** `AddMisfire` also gets runs that an overlap policy skipped or a listener prevented.
- **If you cannot apply a filter, throw `NotSupportedException`.** The HTTP API then answers `501` instead of wrong rows.

## Members worth replacing {#optional}

| Member | The default | Since |
|---|---|---|
| `GetExecution` | Reads the whole history to find one row | 4.3 |
| `QueryJobRunStatuses` | Throws `NotSupportedException`. [Job health](../operations/job-health.md) needs it | 4.4 |
| `QueryTriggerRunStatuses` | Throws `NotSupportedException` | 4.9 |
| `QueryExecutionStatistics` | Reads at most 10,000 rows, then sets `Truncated` | 4.4 |
| `QueryJobExecutionStatistics` | The same, for the ranking of jobs | 4.11 |

## Next

- [Execution history](../operations/history.md)
- [Write a job store](job-store.md)
- [Extension points](index.md)
