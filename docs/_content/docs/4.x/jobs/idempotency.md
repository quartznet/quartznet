---
title: Recovery and duplicate runs
description: Decide what happens to a run when a server crashes, and make a job safe to repeat.
---

A run can be lost, and a run can happen twice. You choose which one matters more for each job:

| Your job | Do this |
|---|---|
| Must not lose a run, such as billing | Turn on [recovery](#recovery) and make it [safe to repeat](#key) |
| Runs again soon anyway, such as a cache refresh | Nothing. The next run does the work |
| Must never run twice, and cannot be made safe | Leave recovery off, and set [`[RetryPolicy(0)]`](retries.md#where) |

No setting gives you exactly one run. A server can always fail after the work is done and before that is recorded.

## Make a job safe to repeat {#key}

A job that computes a result and overwrites the old one is already safe. A job that sends, charges or adds something needs a key that names the work:

<!-- snippet: sample_jobs_idempotency_key -->
```csharp
public sealed class ChargeSubscriptions(IBilling billing) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        FiringOccurrence occurrence = context.GetOccurrence();
        string key = $"{context.JobDetail.Key}:{occurrence.OccurrenceUtc:O}";

        // Writes the key and the charge in one transaction.
        // A unique index on the key refuses the second attempt.
        await billing.ChargeOnce(key, cancellationToken);
    }
}
```
<!-- endSnippet -->

`GetOccurrence()` (4.8 and later) gives the time the schedule asked for. It is the same for a retry, a late run and a recovered run (recovered retries: 4.9 and later).

- **Save the key and the effect in one transaction**, with a unique index on the key. Checking first and writing later leaves a gap.
- **Do not use `FireInstanceId` or the trigger's key.** A recovered run has new ones.
- **Add what makes the run different.** If two triggers of the job can fire at the same time, one per customer, put the customer in the key.
- **Pass the key on.** Many payment and mail services accept an idempotency key.

## Repeat a run after a crash {#recovery}

<!-- snippet: sample_jobs_idempotency_recovery -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<ChargeSubscriptions>(
    trigger => trigger
        .WithIdentity("charge-subscriptions")
        .WithCronSchedule("0 0 4 1 * ?"),
    job => job
        .WithIdentity("charge-subscriptions")
        .RequestRecovery()));
```
<!-- endSnippet -->

With recovery on, a run that a crash cut short starts again: on another server of the cluster, or when the app starts. Without it, that run is lost, and the trigger continues with its next time.

- It needs a [database store](../stores/database.md). The in-memory store loses everything in a crash.
- The new run has the same job data. It starts from the beginning.
- It is not a retry. A job that threw has finished, and needs a [retry policy](retries.md).
- In a cluster, it waits until the other servers have [noticed the crash](../operations/failover.md).

The job can tell that it repeats a run:

<!-- snippet: sample_jobs_idempotency_recovering -->
```csharp
if (context.Recovering)
{
    logger.LogWarning("Repeating a run of {Trigger}", context.RecoveringTriggerKey);
}
```
<!-- endSnippet -->

## Repeat a run after a shutdown {#shutdown}

First, let running jobs finish: set [`WaitForJobsToComplete`](../operations/shutdown.md). For jobs that take longer than you can wait, Quartz can stop them and hand the run back for recovery (4.4 and later):

<!-- snippet: sample_jobs_idempotency_hand_back -->
```csharp
builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options =>
        options.ShutdownJobInterruption = ShutdownJobInterruption.WhenWaitingForJobs);

    q.UsePersistentStore(store =>
    {
        store.UsePostgres(connectionString);
        store.ConfigureStore(options =>
            options.RecoverFiringsCancelledByShutdown = true);
    });
});
```
<!-- endSnippet -->

This works for jobs with `RequestRecovery()` that stop with an `OperationCanceledException`. If the job returns normally instead, the run counts as finished.

A recovered run starts with the job data it had before. Changes that the stopped run made to [persisted data](data.md#persist) are not saved.

## Why a run can happen twice {#causes}

| Cause | What to do |
|---|---|
| Recovery after a crash | Make the job safe to repeat |
| A retry after half of the work was done | The same |
| A server loses the database, but keeps running. The others take over its runs | The same, and see [Check-in and failover](../operations/failover.md) |
| Two servers use the same database without `UseClustering()`, or run in-memory stores | Set up [clustering](../operations/clustering.md) |
| A trigger without a name is added again at each start | [Name your triggers](recurring.md#choose-one) |
| A person runs the job again | Make the job safe to repeat |

`[DisallowConcurrentExecution]` prevents two runs *at the same time* in normal operation. It does not prevent a second run later, and it cannot help when a server was declared dead but is still working.

## Next

- [Retry failed jobs](retries.md)
- [Check-in and failover](../operations/failover.md)
- [Shutdown](../operations/shutdown.md)
- [Misfires](../triggers/misfires.md)
