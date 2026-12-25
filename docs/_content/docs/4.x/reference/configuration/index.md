---
title: Configuration options
description: Every scheduler option with its name, default and allowed values.
moved_from: [/configuration/reference/]
---

An option has the same name in code and in `appsettings.json`. Set it in either:

<!-- snippet: sample_reference_configuration_one_option -->
```csharp
builder.AddQuartz(q => q.ConfigureScheduler(options => options.MaxBatchSize = 5));
```
<!-- endSnippet -->

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduler": { "MaxBatchSize": 5 }
  }
}
```

If both set it, code wins. A value out of range stops the start, and the message names the option. Durations are written `"00:00:30"`.

| Section under `Quartz` | In code, inside `AddQuartz` |
|---|---|
| [`Scheduler`](#scheduler) | `ConfigureScheduler(…)` |
| [`ThreadPool`](#thread-pool) | `UseDefaultThreadPool(…)` |
| [`JobStore`](#in-memory-store), in memory | `UseInMemoryStore(…)` |
| [`JobStore`, `DataSource`](database.md), database | `UsePersistentStore(…)` |
| [`Scheduling`](#scheduling) | `Configure<QuartzOptions>` on the services |
| [`TypeLoader`](#type-names) | `UseTypeLoader(…)` |
| `ExecutionLimit`, `ClusterExecutionLimit` | `UseExecutionLimits(…)`, see [Limit concurrent jobs](../../jobs/execution-groups.md) |
| `Schedule` | `AddJob`, `AddTrigger`, see [Schedule files](../../configuration/schedule-files.md) |
| `Schedulers` | `AddQuartz("name", …)`, see [Several schedulers](../../configuration/several-schedulers.md) |

## Scheduler

[](api:Quartz.QuartzSchedulerOptions), section `Quartz:Scheduler`.

| Option | Default | Meaning |
|---|---|---|
| `InstanceName` | `QuartzScheduler` | Name of the scheduler. All nodes of a cluster share it |
| `InstanceId` | `NON_CLUSTERED` | Name of this node, unique in the cluster |
| `GenerateInstanceId` | `false` | Create the id at the start. On by itself with clustering, unless you set an id. See [Node ids](../../operations/node-ids.md) |
| `IdleWaitTime` | 30 s | Longest wait before looking for new triggers. At least 1 s |
| `MaxBatchSize` | `0` | Triggers taken in one round. `0` is automatic: `MaxConcurrency` with a database, 1 in memory. At most `MaxConcurrency` |
| `BatchTriggerAcquisitionFireAheadTimeWindow` | 0 | How far ahead of its time a trigger may run, to share a round with others |
| `DefaultTimeZone` (4.7 and later) | Local zone | IANA or Windows id, for triggers that name no [zone](../../triggers/time-zones.md) |
| `DefaultMisfireHandling` (4.6 and later) | `SmartPolicy` | Or `IgnoreMisfires`, `FireAndProceed`, `DoNothing`. For triggers without a [misfire instruction](../../triggers/misfires.md) |
| `ShutdownJobInterruption` | `Never` | Whether a [shutdown](../../operations/shutdown.md) cancels running jobs. Or `WhenNotWaitingForJobs`, `WhenWaitingForJobs`, `Always` |
| `ServedExecutionGroups` (4.6 and later) | Empty: all | The only [groups](../../operations/routing.md) this node runs. `_` stands for "no group" |
| `RefusedExecutionGroups` (4.6 and later) | Empty | Groups this node does not run. Not together with the one above |
| `Context` | Empty | Names and values for `IScheduler.Context` |
| `PropagateTraceContext` | `true` | Link a run to the trace that scheduled it. See [Telemetry](../../operations/telemetry.md) |
| `TraceRootStoreOperations` (4.8 and later) | `true` | Trace database calls that belong to no run |
| `RecordExceptionSpanEvents` (4.4 and later) | Not set | Record exceptions as span events. Not set: follows `OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN` |

## Thread pool

[](api:Quartz.ThreadPoolOptions), section `Quartz:ThreadPool`.

| Option | Default | Meaning |
|---|---|---|
| `MaxConcurrency` | `10` | How many jobs run at the same time on this node. At least 1. See [Sizing](../../operations/sizing.md) |

## In-memory store

[](api:Quartz.InMemoryJobStoreOptions), section `Quartz:JobStore`. The options of the database store are on [their own page](database.md).

| Option | Default | Meaning |
|---|---|---|
| `MisfireThreshold` | 5 s | How late a run may start before it counts as [misfired](../../triggers/misfires.md). At least 1 ms |
| `MaxConsecutiveFireFailures` (4.4 and later) | `5` | After so many failures in a row to fire a trigger, for example because its calendar throws, it goes to `ERROR`. `0` never gives up |

## Scheduling

[](api:Quartz.SchedulingOptions), section `Quartz:Scheduling`. What the start does with [jobs and triggers that are already stored](../../configuration/restarts.md).

| Option | Default | Meaning |
|---|---|---|
| `OverwriteExistingData` | `true` | Replace the stored job or trigger |
| `IgnoreDuplicates` | `false` | `true`: leave it as it is. This turns the option above off. Setting both to `true` is an error |
| `ExistingTriggers` (4.11 and later) | `Default` | For triggers only. `Keep` or `Replace`. `Default` follows the two above |
| `ScheduleTriggerRelativeToReplacedTrigger` | `false` | Count the next run from the last one, not from now |
| `PruneUndeclaredInGroups` (4.9 and later) | Empty | Delete stored jobs and triggers in these groups that the code does not declare |

## Type names

[](api:Quartz.TypeLoaderOptions), section `Quartz:TypeLoader`. It applies to all schedulers in the app.

| Option | Default | Meaning |
|---|---|---|
| `Aliases` | Empty | From the old name of a class to its new one. See [Rename or move a job class](../../jobs/rename.md) |

An alias whose target does not exist stops the start.

## Set only in code

These options have no section in `appsettings.json`.

### Host

[](api:Quartz.QuartzHostedServiceOptions), set with `AddQuartzHostedService(…)`. See [Run under a host](../../configuration/hosting.md).

| Option | Default | Meaning |
|---|---|---|
| `WaitForJobsToComplete` | `false` | A shutdown waits for running jobs |
| `AutoStart` | `true` | `false`: your code calls `Start()` |
| `AwaitApplicationStarted` | `true` | Start after the app has started |
| `StartDelay` | None | Extra wait before the start |
| `StartFailureBehavior` (4.10.1 and later) | `Ignore` | What a failed start does to the app. See [Startup](../../operations/startup.md) |

### Health check

[](api:Quartz.QuartzHealthCheckOptions). See [Health checks](../../operations/health.md).

| Option | Default | Meaning |
|---|---|---|
| `Name` | `quartz-scheduler` | Name of the check. For a named scheduler, `quartz-scheduler-<name>` |
| `Tags` | Empty | Tags of the check |
| `FailureStatus` | `Unhealthy` | Reported on failure |
| `StandbyStatus` | `Degraded` | Reported in standby |
| `ClusterCheckinTolerance` | `3` | Missed check-ins before the node is reported as degraded. `0` turns it off |
| `StaleFiringTolerance` (4.2 and later) | Off | How overdue a trigger may be, in misfire thresholds. Use at least 3 |
| `UnservedExecutionGroupTolerance` (4.6 and later) | `3` | How overdue a trigger of a group this node does not run may be, in misfire thresholds. `0` turns it off |
| `RequiredJobs` (4.4 and later) | Empty | Jobs that must have succeeded within a time |
| `ReadDeclaredWindows` (4.10 and later) | `true` | Also check the times that jobs declare themselves |

### Execution history

[](api:Quartz.ExecutionHistoryOptions), set with `AddQuartzExecutionHistory(…)` (4.1 and later). See [Execution history](../../operations/history.md).

| Option | Default | Meaning |
|---|---|---|
| `Retention` | 24 h | How long an entry is kept. Zero is an error, here and in the next two |
| `RetentionByResult` (4.4 and later) | Empty | Another time for a result, such as failures |
| `MisfireRetention` (4.4 and later) | As `Retention` | How long misfires are kept |
| `MaxEntriesPerJob` (4.4 and later) | `0` | Entries kept for each job, not counting failures, which it never removes. `0` is no limit |
| `MaxEntriesPerScheduler` | `2000` | Entries kept in all. `0` records nothing |
| `RecordInput` (4.4 and later) | `false` | Also store the input of each run. It may hold personal data or secrets |
| `MaxInputBytes` | 16 KB | A larger input is not stored |
| `WriteBehindInterval` (4.6 and later) | Off | Collect entries and write them together |

## Replace a part

Each of these methods replaces a component of the scheduler with your own.

| Method | Replaces |
|---|---|
| `UseJobFactory<T>()` | How a [job is created](../../configuration/index.md) |
| `UseTimeProvider(…)` | [The clock](../../configuration/time-provider.md) |
| `UseInstanceIdGenerator<T>()` | How a [node id](../../operations/node-ids.md) is made |
| `UseTypeLoader<T>()` | How a class is found by name |
| `UseThreadPool<T>()` | The thread pool |
| `UseJobStore<T>()` | The [job store](../../extend/job-store.md) |

## Next

- [Database store options](database.md)
- [Configure from appsettings.json](../../configuration/json.md)
- [quartz.* property keys](../property-keys.md), for configuration from 3.x
