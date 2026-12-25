---
title: Scheduler calls and queries
description: How the methods of IScheduler, its states, listings and matchers change from 3.x to 4.x.
---

Most calls on `IScheduler` compile as they are, or need a new name. Look for these first, because they change what your code sees:

- **A running trigger reports `Executing`**, not `Normal`. See [Trigger states](#trigger-states).
- **`GetCurrentlyExecutingJobs()` is gone.** Its replacement covers the whole cluster, but gives you no job instance. See [What is running](#what-is-running).
- **`Shutdown` no longer reports standby first.** See [Scheduler status](#scheduler-status).

## Renamed calls

| 3.x | 4.x |
|---|---|
| `CheckExists(key)` | `Exists(key)`. It also takes a calendar name |
| `GetMetaData()` | `GetMetadata()`, see [Metadata](#metadata) |
| `Interrupt(fireInstanceId)` | `InterruptFireInstance(fireInstanceId)` |
| `PauseJobs(matcher)`, `ResumeJobs(matcher)` | `PauseJobGroups(matcher)`, `ResumeJobGroups(matcher)` |
| `PauseTriggers(matcher)`, `ResumeTriggers(matcher)` | `PauseTriggerGroups(matcher)`, `ResumeTriggerGroups(matcher)` |
| `IsStarted`, `InStandbyMode`, `IsShutdown` | `Status`, see [Scheduler status](#scheduler-status) |
| `JobFactory = …` | `UseJobFactory(…)`, see [Job factories](jobs.md#job-factories) |

`PauseJobs`, `PauseTriggers`, `ResumeJobs` and `ResumeTriggers` still exist. They take a set of keys now.

**Name the token in short calls.** `Shutdown`, `TriggerJob` and `ScheduleJob` have optional arguments before the token:

```diff lang=csharp
- await scheduler.Shutdown(cancellationToken);
+ await scheduler.Shutdown(cancellationToken: cancellationToken);
```

## Options instead of booleans

| 3.x | 4.x |
|---|---|
| `AddJob(job, false)` | `AddJob(job)` |
| `AddJob(job, true)` | `AddJob(job, AddJobOptions.Replacing)` |
| `AddJob(job, true, true)` | `AddJob(job, AddJobOptions.ReplacingAndStoringNonDurable)` |
| `ScheduleJob(job, triggers, true)` | `ScheduleJob(job, triggers, ScheduleJobOptions.Replacing)` |
| `ScheduleJobs(triggersAndJobs, true)` | `ScheduleJobs(triggersAndJobs, ScheduleJobOptions.Replacing)` |
| `AddCalendar(name, calendar, true, false)` | `AddCalendar(name, calendar, AddCalendarOptions.Replacing)` |
| `AddCalendar(name, calendar, true, true)` | `AddCalendar(name, calendar, AddCalendarOptions.ReplacingAndUpdatingTriggers)` |

Without options, nothing is replaced.

`ScheduleJob(trigger, …)` takes the same options. That replaces the usual three calls, and leaves no gap in which another node can act:

```diff lang=csharp
- if (await scheduler.CheckExists(trigger.Key))
- {
-     await scheduler.UnscheduleJob(trigger.Key);
- }
- await scheduler.ScheduleJob(trigger);
+ await scheduler.ScheduleJob(trigger, ScheduleJobOptions.Replacing);
```

The replaced trigger keeps its previous fire time.

## Results of calls

| Call | 3.x returned | 4.x returns |
|---|---|---|
| `PauseJob(key)`, `ResumeJob(key)` | Nothing | `true` if the job exists |
| `PauseTrigger(key)`, `ResumeTrigger(key)` | Nothing | `true` if the call changed the trigger |
| `ResetTriggerFromErrorState(key)` | Nothing | `true` if the trigger was in `Error` |
| `PauseJobGroups(matcher)` and the other group calls | Nothing | The names of the groups |
| `DeleteJobs(keys)`, `UnscheduleJobs(keys)` | `true` if every key was found | The keys that were removed |

To get the old answer of `DeleteJobs`, compare the counts:

```diff lang=csharp
- bool allFound = await scheduler.DeleteJobs(jobKeys);
+ List<JobKey> deleted = await scheduler.DeleteJobs(jobKeys);
+ bool allFound = deleted.Count == jobKeys.Count;
```

- **A call that changes nothing raises no event.** On 3.x a listener also heard of keys that did not exist.
- **A `null` matcher throws.** 3.x took it as the group `DEFAULT`.
- **To delete a whole group**, call `DeleteJobs(matcher)` or `UnscheduleJobs(matcher)`. You no longer need to list the keys first.

## Listings

`GetJobKeys`, `GetTriggerKeys`, `GetTriggersOfJob`, `GetJobGroupNames`, `GetTriggerGroupNames`, `GetPausedTriggerGroups`, `GetCalendarNames`, `IsJobGroupPaused` and `IsTriggerGroupPaused` compile as before. They are extension methods now, and still return everything. If you mock `IScheduler`, set up the query method instead.

For a list on a page, use the queries. They return one page with the state and the times of each entry, in one call:

<!-- snippet: sample_upgrade_scheduler_query -->
```csharp
PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(new TriggerQuery
{
    Group = GroupMatcher<TriggerKey>.GroupEquals("reports"),
    Take = 50,
});

foreach (TriggerHeader trigger in page.Items)
{
    Console.WriteLine($"{trigger.Key}: {trigger.State}, {trigger.NextFireTimeUtc}");
}
```
<!-- endSnippet -->

- A page has **250 entries** unless you set `Take`. `PagedQuery.All` returns everything.
- `HasMore` says whether there is another page. For a count alone, set `Take = 0` and `IncludeTotalCount = true`.
- The order is group, then name. A database sorts by its own collation.
- `GetJobDetails(keys)` and `GetTriggers(keys)` load many at once.

[Query jobs and triggers](../triggers/query.md) has the filters.

## What is running

`QueryFireInstances` replaces `GetCurrentlyExecutingJobs`:

<!-- snippet: sample_upgrade_scheduler_running -->
```csharp
PagedResult<FireInstance> running =
    await scheduler.QueryFireInstances(new FireInstanceQuery());

foreach (FireInstance run in running.Items)
{
    Console.WriteLine($"{run.JobKey} on {run.SchedulerInstanceId}");
}
```
<!-- endSnippet -->

| You read, on 3.x | In 4.x |
|---|---|
| `context.JobDetail.Key`, `context.Trigger.Key` | `JobKey`, `TriggerKey` |
| `context.FireInstanceId` | `FireInstanceId` |
| `context.FireTimeUtc`, `context.ScheduledFireTimeUtc` | `FireTimeUtc`, `ScheduledFireTimeUtc` |
| The number of running jobs on this node | `(await scheduler.GetMetadata()).LocalExecutingJobs` |
| `context.JobInstance`, `context.MergedJobDataMap`, `context.Result` | Not there. Keep the contexts yourself, see below |

- **With a database, you see the runs of every node.** Set `SchedulerInstanceId` to see one node.
- **`FireTimeUtc` comes from the clock of the node that runs the job.** An elapsed time can be slightly negative.
- **After a misfire**, `ScheduledFireTimeUtc` is the new time, not the missed one.

If you need the contexts of this process, collect them in a listener:

<!-- snippet: sample_upgrade_scheduler_running_jobs_listener -->
```csharp
public sealed class RunningJobs : IJobListener
{
    private readonly ConcurrentDictionary<string, IJobExecutionContext> running = new();

    public ICollection<IJobExecutionContext> Current => running.Values;

    public ValueTask JobToBeExecuted(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        running[context.FireInstanceId] = context;
        return default;
    }

    public ValueTask JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken = default)
    {
        running.TryRemove(context.FireInstanceId, out _);
        return default;
    }
}
```
<!-- endSnippet -->

**To cancel a run**, call `InterruptFireInstance`. `ICancellableJobExecutionContext` is gone, and so is `UnableToInterruptJobException`. Delete the `catch` block.

## Trigger states

`TriggerState.Executing` is new. The first state in this order that applies is the one you get:

`None`, `Error`, `Paused`, `Executing`, `Blocked`, `Complete`, `Normal`

| A trigger whose job runs now | 3.x | 4.x |
|---|---|---|
| It will fire again | `Normal`, or `Blocked` if runs may not overlap | `Executing` |
| It was the last run | `Complete` or `Blocked` | `Executing` |
| Another trigger of a job whose runs may not overlap | `Blocked` | `Blocked` |

Search your code for `TriggerState`:

- **`state == TriggerState.Normal`** as a test for "healthy" fails while the job runs. Accept `Executing` too.
- **`Blocked`** as a test for "the job runs" needs `Executing`.
- **A loop that calls `ResumeTrigger` for each trigger that is not `Normal`** now also hits running ones. That can move their next run, because resuming applies the misfire policy. Test for `Paused` or `Error`.

After a node dies, its triggers report `Executing` until another node has [recovered them](../operations/failover.md).

## Scheduler status

`Status` replaces three booleans:

| 3.x | 4.x |
|---|---|
| `IsStarted` | `Status is not SchedulerStatus.Created` |
| `InStandbyMode` | `Status is SchedulerStatus.Created or SchedulerStatus.Standby or SchedulerStatus.ShuttingDown` |
| `IsShutdown` | `Status is SchedulerStatus.Shutdown` |

These are exact. `IsStarted` stayed `true` after a shutdown, so for "is it running" write `Status is SchedulerStatus.Running`.

The calls that change the state also changed:

| Call | 3.x | 4.x |
|---|---|---|
| `Start()` when it is running | Raised the start events again | Does nothing |
| `Standby()` when it is not running | Raised an event | Does nothing |
| `Standby()` after a shutdown | Did nothing visible | Throws `SchedulerException` |
| `Shutdown()` | Raised `SchedulerInStandbyMode` first | Raises only `SchedulerShuttingDown` and `SchedulerShutdown` |
| `Shutdown(true, token)` | Ignored the token | Stops waiting when the token is canceled. The jobs go on |

- While jobs finish, the status is `ShuttingDown`. It becomes `Shutdown` at the very end.
- `IScheduler` is `IAsyncDisposable`. `await using` shuts it down **without waiting for jobs**. To wait, call `Shutdown(waitForJobsToComplete: true)` first.
- A container that you build yourself needs `await using` too.
- The health check now reports a scheduler in standby as `Degraded`, and one that never started as `Unhealthy`. See [Health checks](../operations/health.md).

## Metadata

`GetMetadata()` returns `SchedulerMetadata`, with a small `d`:

| 3.x | 4.x |
|---|---|
| `NumberOfJobsExecuted` | `JobsExecuted` |
| `Started`, `InStandbyMode`, `Shutdown` | `Status` |
| `SchedulerType`, `JobStoreType`, `ThreadPoolType` | `SchedulerTypeName`, `JobStoreTypeName`, `ThreadPoolTypeName`, as text |
| `SchedulerRemote` | `IsProxy` |
| `JobStoreSupportsPersistence` | `JobStorePersistent` |
| `GetSummary()` | `ToString()` |

For the nodes of a cluster, call `QueryClusterNodes()`.

## Matchers

Matchers moved to the namespace `Quartz`. Delete `using Quartz.Impl.Matchers;`. `GroupMatcher` and `NameMatcher` keep their methods, such as `GroupEquals`. The others changed:

| 3.x | 4.x |
|---|---|
| `EverythingMatcher<JobKey>.AllJobs()` | `Matchers.AllJobs()` |
| `EverythingMatcher<TriggerKey>.AllTriggers()` | `Matchers.AllTriggers()` |
| `KeyMatcher<JobKey>.KeyEquals(key)` | `Matchers.Key(key)` |
| `AndMatcher<JobKey>.And(a, b)`, `OrMatcher<JobKey>.Or(a, b)` | `a.And(b)`, `a.Or(b)` |
| `NotMatcher<JobKey>.Not(a)` | `a.Not()` |

A `StringOperator` of your own must also implement `Name`.

## Execution limits

You build the limits first, and then they are fixed:

```diff lang=csharp
- await scheduler.SetExecutionLimits(new ExecutionLimits()
+ await scheduler.SetExecutionLimits(ExecutionLimitsBuilder.Create()
      .ForGroup("reports", 2)
-     .ForOtherGroups(5));
+     .ForOtherGroups(5)
+     .Build());
```

| 3.x, reading limits | 4.x |
|---|---|
| `limits["reports"]` | `limits.TryGetLimit(ExecutionGroupScope.Named("reports"), out int? max)` |
| `limits["*"]` | The same, with `ExecutionGroupScope.OtherGroups` |
| `limits[ExecutionLimits.DefaultGroupKey]` | The same, with `ExecutionGroupScope.Default` |
| `limits.Count`, `foreach` over `limits` | `limits.Groups.Count`, `foreach` over `limits.Groups` |

If `TryGetLimit` returns `false`, the group is not unlimited. The limit for other groups applies.

The keys `quartz.executionLimit.…` and `UseExecutionLimits(…)` are unchanged. A limit still counts on each node, unless you make it [one for the whole cluster](../operations/cluster-limits.md).

## Exceptions and small changes

- `JobExecutionProcessException` is in the namespace `Quartz`. Delete `using Quartz.Core;`.
- `ObjectAlreadyExistsException` has the key that exists, in `JobKey` or `TriggerKey`.
- `SchedulerConstants` is a static class.
- `IScheduler.TimeProvider` is the clock of the scheduler. See [The clock](schedules.md#the-clock).
- `QuartzScheduler` and `QuartzSchedulerResources` are internal. Their settings are in `ConfigureScheduler`.
- Exceptions that changed without a compile error are on [Behavior](behavior.md#exceptions).

If you implement `IScheduler` yourself, derive from `DelegatingScheduler` where you can. It forwards every member, so you override only what you need. For `IJobStore` and `IDriverDelegate`, see [Custom stores](job-stores.md).

## Next

- [Listeners, plugins and middleware](listeners.md)
- [Triggers, schedules and time](schedules.md)
- [Custom stores, delegates and lock handlers](job-stores.md)
- [Query jobs and triggers](../triggers/query.md)
