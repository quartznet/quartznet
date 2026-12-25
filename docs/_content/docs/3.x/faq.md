---
title: Frequently Asked Questions
description: Answers to common questions about jobs, triggers, daylight saving time and the ADO.NET job store in Quartz.NET 3.x.
---

# FAQ

:::tip
Having problems? Check the [Troubleshooting Guide](troubleshooting.md) for common issues and solutions.
:::

## General Questions

### What is Quartz

Quartz is a job scheduler: a system that runs (or notifies) other software components when a
scheduled time arrives. It can be used alongside almost any other software.

* It is lightweight, and needs little setup for basic needs.
* It supports several usage styles, alone or combined, so your code can take the shape that suits
  your project.
* It is fault-tolerant, and can persist scheduled jobs across restarts.
* Beyond running system processes on a schedule, it can drive your application's business processes.

### What is Quartz - From a Software Component View? {#what-is-quartz-from-a-software-component-view}

Quartz is a small library (`.dll`) containing all the core functionality.

* The main API is the scheduler interface: schedule and unschedule jobs; start, stop and pause the
  scheduler.
* Components you want run must implement the job interface and its execute method.
* Components you want notified when a fire time arrives implement the trigger listener or job
  listener interface.

The scheduler can run inside your own application, or as a stand-alone application with a remote
interface.

## Why not just use System.Timers.Timer? {#why-not-just-use-system-timers-timer}

`System.Timers.Timer` is .NET's built-in timer. Compared with Quartz:

* Timers have no persistence.
* Timers schedule inflexibly: a start time and a repeat interval, nothing based on dates or time of
  day.
* Timers have no concurrency limit: each `Elapsed` callback runs on the .NET thread pool, and a run
  that outlasts the interval overlaps the next one.
* Timers have no management: remembering, organizing and finding tasks by name is up to you.

For a simple application these may not matter, and then Quartz.NET may not be the right choice.

## Miscellaneous Questions

### How many jobs is Quartz capable of running?

It depends on these factors.

**How many can be stored** is limited by the job store's space: RAM for `RAMJobStore`, disk for the
ADO.NET store.

* The RAM-based store is much faster, about 1000x, than the ADO.NET store, but you have less RAM
  than disk.
* The ADO.NET store's speed depends almost entirely on the database connection, the database system
  and the database hardware. Quartz itself does very little processing; nearly all the time is spent
  in the database. See [How do I improve the performance of AdoJobStore?](#how-do-i-improve-the-performance-of-adojobstore)

**How many can run at once** is limited by the thread pool's maximum concurrency (default 10): with
a maximum of five, at most five jobs run at a time.

* The default pool is a permit count over the .NET thread pool, not a set of dedicated threads.
  Blocking jobs still starve it; see
  [Max concurrency is a permit count](best-practices.md#max-concurrency-is-a-permit-count-not-a-thread-count).
* Listeners slow the scheduler. Time spent in `TriggerListener`s, `JobListener`s and
  `SchedulerListener`s is added to each execution. Prefer specific listeners to global ones, avoid
  expensive work in them, and remember that many plugins (such as the history plugin) are listeners.
* Long-running or CPU-intensive jobs limit how many run at once and in a given time.

If one instance is not enough, load-balance several Quartz instances on separate machines. Each runs
jobs out of the shared database first-come first-served, as quickly as the triggers need firing.

For scale: some Quartz (Java) installations manage hundreds of thousands of jobs and triggers and
run dozens of jobs at any moment, without load-balancing.

## Questions About Jobs

### How can I control the instantiation of Jobs?

Implement `Quartz.Spi.IJobFactory` and tell the scheduler to use it: assign it to the
`IScheduler.JobFactory` property, or name the type in the `quartz.scheduler.jobFactory.type` key.

The Microsoft dependency injection integration installs its own job factory. For constructor
injection into jobs, you do not need to write one.

### How do I keep a Job from being removed after it completes?

Build it with `JobBuilder.Create<MyJob>().StoreDurably()`. Quartz then does not delete the job when it
becomes an "orphan", with no trigger referencing it. `IJobDetail.Durable` reports the flag; it is set
when the detail is built.

### How do I keep a Job from firing concurrently?

Implement `IJob` and decorate the job class with `[DisallowConcurrentExecution]`. See the API
documentation for `DisallowConcurrentExecutionAttribute`.

With a clustered persistent store the attribute holds
[across every node](best-practices.md#disallowconcurrentexecution-bounds-one-job-key). Nodes with
in-memory stores share nothing, so each can run the job at the same time.

### How do I stop a Job that is currently executing?

Ask the scheduler to interrupt it.

* `IScheduler.Interrupt(jobKey)` interrupts every execution of the job on this scheduler instance.
* `IScheduler.Interrupt(fireInstanceId)` interrupts one firing, by its fire instance id.

Neither reaches the other nodes of a cluster: call it on the node that runs the job.

Both cancel the token the execution was given, so the job must co-operate: check
`IJobExecutionContext.CancellationToken.IsCancellationRequested`, or forward the token to what you
await, and return early when cancellation is requested.

### How does a Job know it is running for the first time?

`context.PreviousFireTimeUtc is null` means that this trigger has not fired before.

* `PreviousFireTimeUtc` belongs to the trigger. Another trigger of the job and a `TriggerJob` firing start
  at `null`.
* With a persistent store, replacing a trigger under the same key with `ScheduleJob` or `ScheduleJobs`
  keeps it, and so does a start that re-applies an `AddTrigger` or `ScheduleJob` registration.
  `RescheduleJob` with a new trigger does not.

## Questions About Triggers

### How do I chain Job execution? Or, how do I create a workflow?

For "when this job finishes, run that one", Quartz ships `JobChainingJobListener`. Register it with
the pairs to chain, and it triggers the second job when the first completes:

```csharp
JobChainingJobListener chain = new("chain");
chain.AddJobChainLink(new JobKey("extract"), new JobKey("transform"));
chain.AddJobChainLink(new JobKey("transform"), new JobKey("load"));

scheduler.ListenerManager.AddJobListener(chain);
```

* The links live in memory with the listener, so register them on every start.
* The second job is fired, not scheduled: there is no trigger to see in the store.
* A job has one follow-up: a second link from the same first job throws.

For anything more:

* **A listener** (`TriggerListener`, `JobListener` or `SchedulerListener`) notices a job completing
  and schedules a new trigger at once. You have to tell the listener which job follows which, and
  may need to persist that.
* **A job that schedules the next one.** Put the next job's name in the `JobDataMap`, and have the
  job schedule it as the last step of `Execute()`. A common shape is an abstract base job that reads
  the next job's name and group from the map under known keys and schedules it; each real job
  derives from it and adds its own work.

Quartz.NET 4.x can store the dependency instead, as a trigger that waits for another trigger's firing
to end: see [Continuations](../4.x/triggers/continuations.md).

### Why isn't my trigger firing? {#why-isn-t-my-trigger-firing}

1. Most often, `Scheduler.Start()` was not called. Nothing fires until it is.
2. Next most often, the trigger or its trigger group is paused.

With a persistent store a pause is stored, so it survives a restart. A trigger added later to a paused
group is stored paused. For the other causes, see
[Scheduler Stops Executing Jobs](troubleshooting.md#scheduler-stops-executing-jobs).

### Daylight Saving Time and Triggers

`SimpleTrigger` and `CronTrigger` each handle daylight saving time in the way natural to the trigger
type. Transition rules differ by country ([overview](http://webexhibits.org/daylightsaving/g.html)):
both the date and the time of the shift vary, and many places shift at 2:00 am but others at
1:00 am, 3:00 am or midnight.

**`SimpleTrigger` fires every N milliseconds**, with no relation to the time of day, so a transition
changes nothing. A trigger firing every 12 hours at 3:00 am and 3:00 pm before a transition fires at
4:00 am and 4:00 pm after it. That is not a bug: the interval is unchanged, only the wall-clock name
of the instant moved.

**`CronTrigger` fires at times of day.** A trigger for 10:00 am every day keeps firing at 10:00 am,
so the interval across a spring or autumn transition is 23 or 25 hours.

A `CronTrigger` is **never skipped** by a transition, and never fires twice for one scheduled
occurrence. The transition decides *which instant* a missing or repeated wall-clock time maps to,
and that depends on the kind of expression:

* **Fixed-time:** the second, minute and hour fields are plain values or comma lists of plain values,
  such as `0 15 2 * * ?` or `0 0,30 2 * * ?`.
* **Interval:** a wildcard, step or range in the second, minute or hour field, such as a trigger
  every 15 minutes of every hour.

For a fixed-time trigger at 2:15 am daily in the United States, where transitions happen at 2:00 am:

| Day | What happens |
|---|---|
| Daylight saving **begins**: 2:15 am does not exist | Fires once, shifted forward by the delta, at 3:15 am |
| Daylight saving **ends**: 2:15 am occurs twice | Fires once, at the first occurrence |

* A zone whose delta is not a whole hour, such as Australia/Lord_Howe, splits the same two ways on
  its own numbers.
* An expression matching several of the swallowed times, such as `0 0,15,30,45 2 * * ?`, still fires
  once, for the first of them: at 3:00 am.

An interval expression behaves differently:

* It fires the repeated hour once. On the day daylight saving ends, an hour of real time passes
  with no firing: at 2:00 am the clock returns to 1:00 am, the one o'clock firings have already
  happened, and the next fire time is already 2:00 am.
* Over a spring-forward gap, an hourly `0 30 * * * ?` resumes from the shifted 3:30 and fires once.

Whatever the schedule, **name the time zone**. A trigger with no zone uses `TimeZoneInfo.Local`, so
the same expression means different things on a developer's machine and in a container.
[Daylight saving, clock changes and cluster skew](best-practices.md#daylight-saving-clock-changes-and-cluster-skew)
covers choosing the trigger family that means what you meant.

### System clock changes (NTP corrections, manual adjustments)

An NTP correction, a manual change or a suspended and resumed virtual machine can move the system
clock by any amount, in either direction.

Quartz schedules against the wall clock. If the clock moves *backward* an hour, a trigger whose next
fire time was already computed waits until the clock catches up, living through the hour twice. That
is expected: a next fire time is a point on the calendar, not an offset from "now".

Quartz never waits on one unbounded sleep derived from the wall clock. It re-reads the time at
bounded intervals, so it resumes on its own after any clock change, within:

| Part | Recovers within |
|---|---|
| Firing loop | One `quartz.scheduler.idleWaitTime` (30 seconds by default) |
| Misfire handling (AdoJobStore) | One `quartz.jobStore.misfireHandlerFrequency` |
| Cluster check-in (AdoJobStore) | One `quartz.jobStore.clusterCheckinInterval` |

Allow up to one of those intervals after the clock is corrected. To test clock changes, fake the
clock (assign `SystemTime.UtcNow`) rather than changing the machine clock, so only the wall
clock moves and monotonic timers are unaffected.

## Questions About AdoJobStore

### How do I improve the performance of AdoJobStore?

* Use the driver delegate specific to your database, such as `SqlServerDelegate`. This is the
  practical one.
* A faster network between the Quartz machine and the database machine.
* A more powerful database machine.
* A better RDBMS.
* Use the latest version of the library.

## Quartz in web environment

### Scheduler keeps stopping when application pool gets recycled

By default IIS recycles and stops app pools from time to time. Even if `Application_Start` starts
Quartz on the first request, the scheduler can be disposed later because the site is idle.

On IIS 8, configure the site to be preloaded and kept running; see
[this blog post](https://blogs.msdn.microsoft.com/vijaysk/2012/10/11/iis-8-whats-new-website-settings/).
For web environments, IIS and hosted services in more detail, see the
[Troubleshooting Guide](troubleshooting.md#scheduler-in-web-environments).
