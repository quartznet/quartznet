---
title: Logging, metrics and traces
description: How to move your logging setup, OpenTelemetry setup and alerts from 3.x to 4.x.
---

In an application with a host, logging needs no setup. For traces, replace the instrumentation package with one line. Metrics are new in 4.x.

## Logging

| 3.x | 4.x |
|---|---|
| With a host | Nothing to do. Quartz uses the logging of the application |
| `LogContext.SetCurrentLogProvider(loggerFactory)` | `LogProvider.SetLogProvider(loggerFactory)`, without a host |
| `LogProvider.SetCurrentLogProvider(ILogProvider)` | The same. An `ILogProvider` of your own becomes an `ILoggerFactory` |
| Namespace `Quartz.Logging` | `Quartz.Diagnostics` |

`SetLogProvider` holds for the whole process, and Quartz does not dispose the factory. With a host you need it only for objects you create yourself, such as a `JobChainingJobListener`.

### Filters and alerts on log messages

Every message has a fixed event ID now. Filter on that rather than on text: see [Log events](../reference/log-events.md). These messages changed:

| Message | Change |
|---|---|
| Counts after a server failed | A warning, and only when the count is not zero. They were information or debug messages |
| `Removed  {Count} 'complete' triggers.` | One space after `Removed` |
| `complete triggers(s)` | `complete trigger(s)` |
| `Found {Count}delete trigger group commands.` | A space before `delete` |
| Output of `NativeJob` | Event 7201 for `stdout`, 7202 for `stderr`. There is no `Type` value |

Two categories are new. Jobs from code log to `Quartz.Configuration.ContainerConfigurationProcessor`, and jobs from a JSON file to `Quartz.Plugins.Json.JsonSchedulingDataProcessor`. In 3.x both used `Quartz.Xml.XmlSchedulingDataProcessor`.

## Traces

Quartz writes its spans with an `ActivitySource`. Remove the package `OpenTelemetry.Instrumentation.Quartz`, or `Quartz.OpenTelemetry.Instrumentation`. It listens to events that 4.x does not send.

```diff lang=csharp
  builder.Services.AddOpenTelemetry()
      .WithTracing(tracing => tracing
-         .AddQuartzInstrumentation()
+         .AddSource("Quartz"));
```

The package `Quartz.OpenTracing` is gone too. Use OpenTelemetry.

### Names of attributes

Each attribute got the prefix `quartz.`. Change queries and dashboards that use the old names:

| 3.x | 4.x |
|---|---|
| `scheduler.name`, `scheduler.id` | `quartz.scheduler.name`, `quartz.scheduler.id` |
| `job.name`, `job.group`, `job.type` | `quartz.job.name`, `quartz.job.group`, `quartz.job.type` |
| `trigger.name`, `trigger.group` | `quartz.trigger.name`, `quartz.trigger.group` |
| `fire.instance.id` | `quartz.fire.instance.id` |
| `jobstore.trigger.count` | `quartz.jobstore.trigger.count` |
| `jobstore.batch.size` | `quartz.jobstore.batch.size` |

In code, `DiagnosticHeaders` is `ActivityTags`, with the same constants.

### Names of spans

`Quartz.Job.Execute` did not change. These did:

| 3.x | 4.x |
|---|---|
| `Quartz.Job.Vetoed` | `Quartz.Job.Veto` |
| `Quartz.JobStore.StoreJob`, `….StoreCalendar` | `….AddJob`, `….AddCalendar` |
| `….StoreJobAndTrigger`, `….StoreJobsAndTriggers` | `….ScheduleJob`, `….ScheduleJobs` |
| `….StoreTrigger` | `….AddTrigger` |
| `….RemoveJob`, `….RemoveTrigger`, `….RemoveCalendar`, and the plural forms | `….DeleteJob`, `….DeleteTrigger`, `….DeleteCalendar`, and the plural forms |
| `….PauseJobs`, `….ResumeJobs`, for groups | `….PauseJobGroups`, `….ResumeJobGroups` |
| `….PauseTriggers`, `….ResumeTriggers`, for groups | `….PauseTriggerGroups`, `….ResumeTriggerGroups` |
| `….ClearAllSchedulingData` | `….Clear` |

Every store writes these spans now, also the one in memory. Expect more spans if you run without a database.

### Links to the code that scheduled a job

A run links to the trace in which you scheduled it. If your code stored a `traceparent` in the job data for this, remove it. Quartz keeps two values for the link in the data of the trigger, `QRTZ_TRACEPARENT` and `QRTZ_TRACESTATE`. To turn it off:

<!-- snippet: sample_upgrade_telemetry_no_trace_context -->
```csharp
q.ConfigureScheduler(options => options.PropagateTraceContext = false);
```
<!-- endSnippet -->

## Metrics

3.x published none. If you counted runs with a listener, you can replace it:

<!-- snippet: sample_upgrade_telemetry_metrics -->
```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter("Quartz"));
```
<!-- endSnippet -->

| You counted | Use |
|---|---|
| Runs | The count of `quartz.job.execution.duration` |
| Failures | The same, where `error.type` is set |
| Run time | `quartz.job.execution.duration`, in seconds |
| Jobs that run now | `quartz.job.execution.active` |
| Misfires | `quartz.trigger.misfire` |

[Traces, metrics and logs](../operations/telemetry.md) lists all of them.

## Next

- [Traces, metrics and logs](../operations/telemetry.md)
- [Log events](../reference/log-events.md)
- [Listeners, plugins and middleware](listeners.md)
