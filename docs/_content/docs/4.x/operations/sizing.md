---
title: Size the pools
description: Choose how many jobs run at once, and how many database connections that takes.
---

Two numbers matter: `MaxConcurrency`, the jobs that run at once on a node, and the size of the connection pool. Start with this and adjust it from your metrics:

<!-- snippet: sample_operations_sizing_pools -->
```csharp
q.UseDefaultThreadPool(maxConcurrency: 20);

q.UsePersistentStore(store =>
{
    // 20 jobs, 3 for the scheduler, 1 for the history, and some to spare
    store.UseSqlServer($"{connectionString};Max Pool Size=30");
    store.UseClustering();
    store.UseExecutionHistory();
});
```
<!-- endSnippet -->

## Choose `MaxConcurrency`

The default is 10. It counts running jobs, not threads:

| A job that | Uses |
|---|---|
| Awaits a database or a web service | One slot, and no thread while it waits |
| Computes | One slot and one CPU core |
| Blocks with `.Result`, `.Wait()` or `Thread.Sleep` | One slot and one thread. Many of these slow down the whole application |
| Waits for hours with `Task.Delay` | One slot for hours. Schedule a later run instead |

- **Mostly waiting jobs:** go above the number of cores. The limit is what the database and the other services can take.
- **Mostly computing jobs:** stay near the number of cores.
- **A few heavy jobs among many light ones:** keep the pool large and [limit the heavy group](../jobs/execution-groups.md).

In configuration it is `Quartz:ThreadPool:MaxConcurrency`.

The pool is too small when `quartz.job.execution.active` stays at the limit and triggers [misfire](../triggers/misfires.md).

## Size the connection pool

Allow at least `MaxConcurrency` plus three connections per node:

| Used by | Connections |
|---|--:|
| Jobs that finish at the same moment | `MaxConcurrency` |
| The scheduler, looking for triggers | 1 |
| Misfire handling | 1 |
| Cluster check-in | 1 |
| Execution history: its cleanup, and write-behind if on | 1 or 2 |

A running job holds no connection of the scheduler. Add what else the process opens with the same connection string:

- each `DbContext` or connection of your jobs
- each call to `IScheduler` from a job
- each request to the dashboard or the HTTP API

SQL Server and PostgreSQL drivers allow 100 connections by default, which is enough for most nodes.

:::caution[A pool timeout is seldom cured by a larger pool]
First look for connections that are held too long: slow queries, or a job that keeps one open while it does something else.
:::

## Size a cluster

All nodes share one database, so start from what it can take:

1. Decide how many connections the database can give to the schedulers.
2. Divide by the largest number of nodes, including the extra ones during a [rolling update](rolling-updates.md).
3. Set `Max Pool Size` to the result, and `MaxConcurrency` low enough to fit.

Ten nodes with 25 connections each can open 250.

An idle node costs little: about 16 statements per minute for its check-in, and a few to look for work and for misfires. A shorter check-in interval costs more.

Add nodes to run more jobs at once and to survive the loss of one. A single job does not get faster.

## Batches

A node claims several due triggers at once. The automatic size, `MaxBatchSize = 0`, is right for almost everyone: up to `MaxConcurrency` with a database, and 1 in memory. Before 4.3 the default is 1. A value above `MaxConcurrency` fails at startup.

By default, a batch holds only triggers that are due already. If many triggers are due within moments of each other, a window puts them in one batch:

<!-- snippet: sample_operations_sizing_batch -->
```csharp
q.ConfigureScheduler(options =>
    options.BatchTriggerAcquisitionFireAheadTimeWindow = TimeSpan.FromSeconds(1));
```
<!-- endSnippet -->

Triggers can then fire early, here by up to a second.

## Schedule many jobs at once

One call to `ScheduleJobs` uses a single transaction. A loop over `ScheduleJob` uses one for each job.

<!-- snippet: sample_operations_sizing_many_jobs -->
```csharp
Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> schedule = [];

foreach (string customer in customers)
{
    IJobDetail job = JobBuilder.Create<SendStatement>()
        .WithIdentity(customer, "statements")
        .UsingJobData("customer", customer)
        .Build();

    ITrigger trigger = TriggerBuilder.Create()
        .WithIdentity(customer, "statements")
        .ForJob(job)
        .WithCronSchedule("0 0 6 1 * ?")
        .Build();

    schedule.Add(job, [trigger]);
}

await scheduler.ScheduleJobs(
    schedule,
    new ScheduleJobOptions { Replace = true },
    cancellationToken);
```
<!-- endSnippet -->

Thousands of triggers are fine. If they all have the same schedule, one job that goes through all customers is simpler: nothing needs to change when a customer comes or goes.

## Next

- [Limit concurrent jobs](../jobs/execution-groups.md)
- [Performance figures](performance.md)
- [Database drivers and connections](../stores/drivers.md)
- [Traces, metrics and logs](telemetry.md)
