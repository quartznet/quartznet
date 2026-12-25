---
title: A process that only schedules
description: Let an admin site or an API change the schedule that other processes run.
---

An app can add, change, pause and trigger jobs without running any. Point it at the same database, under the same scheduler name, as a cluster observer (4.9.2 and later):

<!-- snippet: sample_configuration_schedule_only_observer -->
```csharp
// Program.cs of the process that only schedules
builder.AddQuartz(q =>
{
    // The name of the scheduler that runs the jobs
    q.ConfigureScheduler(options => options.InstanceName = "orders");

    q.UseThreadPool<ZeroSizeThreadPool>();

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseClusterObserver();
    });
});
```
<!-- endSnippet -->

Do not add `AddQuartzHostedService`. Inject `IScheduler` and use it as anywhere else.

| Call | Effect |
|---|---|
| `UseClusterObserver()` | Refuses `Start()`. This process is never listed as a node |
| `UseThreadPool<ZeroSizeThreadPool>()` | Creates no threads. The class is in `Quartz.Impl` |

:::caution[The empty pool alone is not enough]
Without `UseClusterObserver()`, a call to `Start()` recovers jobs that still run on another node, so they can run twice. The empty pool does not prevent that.
:::

## What must match the other processes

- **`InstanceName`.** With another name, this process sees no jobs. If the database holds only other names, Quartz logs event `3531` with them.
- **`StoreJobDataAsStrings`.** With different values, numbers and booleans arrive as strings, or the trigger ends in the `ERROR` state.
- **The table prefix**, if you changed it.

The job classes are not needed. Quartz finds jobs by the stored class name.

## When does a change take effect?

The other processes look for new triggers every 30 seconds at the latest. Lower `IdleWaitTime` **there** to make it sooner:

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduler": { "IdleWaitTime": "00:00:05" }
  }
}
```

## Limits

- Interrupting a running job works through the cluster's check-in. It needs clustered nodes on 4.6 or later. Otherwise the call throws a `SchedulerException`.
- `QueryClusterNodes()` lists only nodes that check in. The list is empty without clustering.
- To read the execution history, add `store.UseExecutionHistory()`. This process only reads it. See [Execution history](../operations/history.md).

## Other ways

- [The HTTP API](../http-api/index.md) lets a process change the schedule without access to the database.
- [The dashboard](../dashboard/database.md) can attach to a database in the same way, with a user interface.

## Next

- [Run a job once](../jobs/run-once.md)
- [Clustering](../operations/clustering.md)
- [Run under an external leader](../operations/leader-election.md)
