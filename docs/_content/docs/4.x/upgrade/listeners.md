---
title: Listeners, plugins and middleware
description: How listeners and plugins change from 3.x to 4.x, and what replaces two of the plugins.
---

Listeners need care: **an old listener can compile and still be wrong.** Quartz finds this when you register the listener, and refuses it. So start the application once after you have changed the listeners.

## Listener classes

The base classes `JobListenerSupport`, `TriggerListenerSupport` and `SchedulerListenerSupport` are gone. Implement the interface, and only the members you need:

```diff lang=csharp
- public sealed class AuditListener : JobListenerSupport
+ public sealed class AuditListener : IJobListener
  {
-     public override string Name => "audit";
+     public string Name => "audit";

-     public override Task JobWasExecuted(
+     public ValueTask JobWasExecuted(
          IJobExecutionContext context,
          JobExecutionException? jobException,
          CancellationToken cancellationToken = default)
```

- **`Name`** is the class name if you leave it out. Give each instance a name if you register two of one class. The second replaces the first otherwise.
- **`listener.Name`** compiles on the class only if the class declares it. Otherwise read it through the interface.
- **A mocked `ISchedulerListener`** needs a `Name` before you register it.

## Listeners are told which scheduler is calling {#listeners-are-told-which-scheduler-is-calling}

Every method of `ISchedulerListener` takes the scheduler as its first argument:

```diff lang=csharp
- public Task SchedulerStarted(CancellationToken cancellationToken = default)
+ public ValueTask SchedulerStarted(
+     IScheduler scheduler,
+     CancellationToken cancellationToken = default)
```

Three of them changed further:

| 3.x | 4.x |
|---|---|
| `SchedulerShuttingdown(token)` | `SchedulerShuttingDown(scheduler, token)`, with a capital `D` |
| `SchedulerError(message, exception, token)` | `SchedulerError(scheduler, errorContext, token)`. The context has `Message`, `Exception` and, if known, `TriggerKey`, `JobKey` and `FireInstanceId` |
| `JobsPaused(string jobGroup, …)`, `JobsResumed(string jobGroup, …)` | The group is `string?`. `null` means every group |

`IJobListener` keeps its arguments, because the context has the scheduler. So does `ITriggerListener`, except for [one method](#triggermisfired-takes-the-trigger-first).

**The error.** A method with the name of a notification and other arguments is refused with a `SchedulerConfigException`. It names both signatures. You get it from `AddQuartz`, from `ListenerManager`, or when the host starts. If the method is not meant as a notification, rename it.

To compare schedulers, use `SchedulerName`. An injected `IScheduler` is not the same object as the argument.

## TriggerMisfired takes the trigger first {#triggermisfired-takes-the-trigger-first}

Here the scheduler is the **second** argument:

```diff lang=csharp
- public Task TriggerMisfired(ITrigger trigger, CancellationToken cancellationToken = default)
+ public ValueTask TriggerMisfired(
+     ITrigger trigger,
+     IScheduler scheduler,
+     CancellationToken cancellationToken = default)
```

## Events that differ

- **Shutdown.** `SchedulerInStandbyMode` is no longer raised on the way down. Use `SchedulerShuttingDown`.
- **`JobInterrupted`** is raised once for each run that is canceled. A second form of it has the fire instance id. Implement one of the two.
- **`TriggerInError` and `TriggersInError`** are new. They tell you that a trigger stopped for good.
- **A job that cannot be created** reaches `SchedulerError` as a `JobInstantiationException`.
- **A call that changes nothing** raises no event. See [Results of calls](scheduler.md#results-of-calls).

## Register and remove

| 3.x | 4.x |
|---|---|
| `AddJobListenerMatcher`, `SetJobListenerMatchers`, `RemoveJobListenerMatcher` and the trigger ones | Register the listener again with **all** its matchers. It replaces the old one |
| `GetJobListenerMatchers`, `GetTriggerListenerMatchers` | Gone. Keep the matchers yourself |
| `GetJobListener(name)` throws if there is none | Returns `null` |
| `RemoveSchedulerListener(listener)` | `RemoveSchedulerListener(listener.Name)` |
| `BroadcastJobListener` and the other two | Register each listener. An exception in one is no longer swallowed |
| `quartz.jobListener.audit.type`, `quartz.triggerListener.audit.type` | `q.AddJobListener<AuditListener>(…)`, `q.AddTriggerListener<…>()` |

A listener from a property key got its name from the key. Now declare the `Name` in the class. A job store that is also a listener has to be registered like any other.

## Plugins

`UsePlugin` is `AddPlugin`, and the name comes last: `q.AddPlugin(provider => new AuditPlugin(…), "audit")`. Keep the names you have, because some plugins build stored keys from them.

- **`Start` and `Shutdown`** are optional in your plugin.
- **`scheduler.Context["Quartz.ServiceProvider"]`** is gone. Take services in the constructor.
- **The XML and JSON plugins** keep their settings in `FileSchedulingOptions`. `ProcessFile` is private: call `FileUpdated(fileName)`.
- **`Name`** of the two history plugins cannot be set.

Two plugins are gone. A `quartz.plugin.….type` key that names one stops the start:

| 3.x | 4.x |
|---|---|
| `UseJobAutoInterrupt(o => o.DefaultMaxRunTime = time)` | `AddJobTimeout(time)` |
| The job data `MaxRunTime` | `[JobTimeout("00:05:00")]` on the job, or `.WithJobTimeout(time)` on the job or trigger (4.10 and later) |
| The job data `AutoInterruptable` | Not needed. The default applies to every job. `[JobTimeout("00:00:00")]` exempts one |
| `UseShutdownHook(o => o.CleanShutdown = true)` | `AddQuartzHostedService(o => o.WaitForJobsToComplete = true)`. Without a host, call `Shutdown` yourself |

:::caution[A timeout is a failure now]
On 3.x a job that was interrupted counted as completed. Now listeners get an exception, and a [retry policy](../jobs/retries.md) runs the job again.
:::

## Middleware

If you wrapped jobs in another job to add a log scope or a tenant, use [middleware](../jobs/middleware.md). You register it once, and it surrounds every run.

## Next

- [Scheduler calls and queries](scheduler.md)
- [Listeners](../jobs/listeners.md)
- [Timeouts](../jobs/timeouts.md)
- [A plugin of your own](../extend/plugins.md)
