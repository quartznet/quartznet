---
title: Listeners
description: Get told when a job runs, a trigger misfires or the scheduler has a problem.
moved_from: [/tutorial/trigger-and-job-listeners/, /tutorial/scheduler-listeners/]
---

Implement the interface and only the methods you need. This listener reports jobs that failed for good:

<!-- snippet: sample_jobs_listeners_job -->
```csharp
public sealed class FailureAlert(ILogger<FailureAlert> logger) : IJobListener
{
    public ValueTask JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken = default)
    {
        if (jobException is not null && !context.RetryScheduled)
        {
            logger.LogError(jobException, "{Job} failed", context.JobDetail.Key);
        }

        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

Register it with the scheduler. The container creates it, so its constructor can take singleton services:

<!-- snippet: sample_jobs_listeners_register -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    // every job
    q.AddJobListener<FailureAlert>();

    // the triggers of one group
    q.AddTriggerListener<SkipDuringFreeze>(
        GroupMatcher<TriggerKey>.GroupEquals("deployments"));

    q.AddSchedulerListener<SchedulerAlert>();
});
```
<!-- endSnippet -->

To change how a job runs instead of watching it, use [middleware](middleware.md#or-listener).

:::caution[Catch your own exceptions]
If a listener throws before the job starts, **the job does not run**. If it throws afterwards, the listeners after it are not called. Errors go to `ISchedulerListener.SchedulerError`.
:::

Keep listeners fast. They run as part of each run and hold its worker. They hear only the scheduler in their own process, not the other servers of a cluster.

## The order of a run {#order}

```mermaid
sequenceDiagram
  accTitle: The order of a run
  accDescr: Quartz creates the job and calls TriggerFired, VetoJobExecution and JobToBeExecuted on the listeners. Then it calls the middleware, which calls the job. After both have returned, Quartz decides about a retry and calls JobWasExecuted, TriggerRetriesExhausted and TriggerComplete.
  participant Q as Quartz
  participant L as Listeners
  participant M as Middleware
  participant J as Job
  Note over Q: creates the job
  Q->>L: TriggerFired
  Q->>L: VetoJobExecution
  Q->>L: JobToBeExecuted
  Q->>M: Invoke
  M->>J: Execute
  J-->>M: returns or throws
  M-->>Q: returns or throws
  Note over Q: decides about a retry
  Q->>L: JobWasExecuted
  Q->>L: TriggerRetriesExhausted
  Q->>L: TriggerComplete
```

- **`TriggerRetriesExhausted`** is called only when the job gave up.
- **After a veto**, `JobExecutionVetoed` is called, and nothing else of the run.
- **A retry is a new run** and goes through all steps again.
- **`RefireImmediately`** goes back to `TriggerFired` with the same job object. The calls after the job come once, after the last repeat.

## Job listeners {#job}

| `IJobListener` | Called when |
|---|---|
| `JobToBeExecuted` | A job is about to run |
| `JobWasExecuted` | It has finished, failed or been stopped |
| `JobExecutionVetoed` | A trigger listener prevented the run |
| `JobProgressChanged` | The job [reported progress](progress.md) (4.4 and later) |

In `JobWasExecuted`, `jobException` is `null` after a success and after a canceled run. `context.Outcome` tells them apart, and `context.RetryScheduled` says whether a [retry](retries.md) follows (both 4.2 and later).

## Trigger listeners {#trigger}

| `ITriggerListener` | Called when |
|---|---|
| `TriggerFired` | A trigger fired |
| `VetoJobExecution` | The same. Return `true` to prevent the run |
| `TriggerMisfired` | A run was [missed](../triggers/misfires.md) |
| `TriggerSkipped` | An [overlap policy](../triggers/overlap.md) dropped a run (4.3 and later) |
| `TriggerComplete` | The job has finished |
| `TriggerRetriesExhausted` | The job [gave up](retries.md#give-up) (4.2 and later) |

### Prevent a run {#veto}

<!-- snippet: sample_jobs_listeners_veto -->
```csharp
public sealed class SkipDuringFreeze(IChangeFreeze freeze) : ITriggerListener
{
    public ValueTask<bool> VetoJobExecution(
        ITrigger trigger,
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(freeze.IsActive); // true: the job does not run
    }
}
```
<!-- endSnippet -->

The trigger moves on to its next time. The history records the run as vetoed (4.4 and later).

## Scheduler listeners {#scheduler}

| `ISchedulerListener` | Called when |
|---|---|
| `SchedulerError` | Something went wrong: a job threw or could not be created, the store failed |
| `SchedulerStarting`, `SchedulerStarted`, `SchedulerInStandbyMode`, `SchedulerShuttingDown`, `SchedulerShutdown` | The scheduler changed its state |
| `JobAdded`, `JobDeleted`, `JobScheduled`, `JobUnscheduled`, `TriggerFinalized` | A job or trigger came or went |
| `JobPaused`, `JobsPaused`, `TriggerPaused`, `TriggersPaused` and the `Resumed` ones | Something was [paused or resumed](../triggers/pause.md). A `null` group means all |
| `TriggerInError`, `TriggersInError` | A trigger went to the `Error` state |
| `JobInterrupted` | A job was asked to [stop](stop.md) |

<!-- snippet: sample_jobs_listeners_scheduler -->
```csharp
public sealed class SchedulerAlert(ILogger<SchedulerAlert> logger) : ISchedulerListener
{
    public ValueTask SchedulerError(
        IScheduler scheduler,
        SchedulerErrorContext errorContext,
        CancellationToken cancellationToken = default)
    {
        logger.LogError(
            errorContext.Exception,
            "{Scheduler}, trigger {Trigger}: {Message}",
            scheduler.SchedulerName,
            errorContext.TriggerKey,
            errorContext.Message);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

- Every method gets the scheduler, so one listener can serve several.
- `TriggerKey`, `JobKey` and `FireInstanceId` of the error are `null` when it is not about a run.
- Rescheduling a trigger calls `JobUnscheduled` and then `JobScheduled`.
- `JobInterrupted` can arrive after `JobWasExecuted` of the same run.
- An exception from a scheduler listener is logged, and the scheduler continues.

## Choose jobs and triggers {#matchers}

Without a matcher, a listener hears everything. Combine matchers with `And`, `Or` and `Not`:

<!-- snippet: sample_jobs_listeners_runtime -->
```csharp
scheduler.ListenerManager.AddJobListener(
    listener,
    GroupMatcher<JobKey>.GroupEquals("imports")
        .Or(GroupMatcher<JobKey>.GroupEquals("exports")));
```
<!-- endSnippet -->

| Matcher | Matches |
|---|---|
| `Matchers.Key(key)` | One job or trigger |
| `GroupMatcher<JobKey>.GroupEquals("imports")` | A group. Also `GroupStartsWith`, `GroupEndsWith`, `GroupContains` |
| `NameMatcher<TriggerKey>.NameStartsWith("nightly")` | Names, in the same ways |

Use `ListenerManager` only for listeners that come and go while the app runs. They are not stored, so they must be added again after a restart.

## Several listeners {#several}

- Job and trigger listeners are called in the order you add them.
- A listener is known by its `Name`, which is the class name by default. Adding another with the same name replaces the first. Override `Name` to register one class twice.
- A method with a wrong signature does not implement the interface. Quartz refuses such a listener when you register it, and names the method.

## Next

- [Job middleware](middleware.md)
- [Traces, metrics and logs](../operations/telemetry.md)
- [Write a plugin](../extend/plugins.md)
- [Event stream](../http-api/events.md): follow a scheduler from another process
