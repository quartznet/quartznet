---
title: Traces, metrics and logs
description: Send what Quartz does to OpenTelemetry, and know which numbers to watch.
moved_from: [/packages/opentelemetry-integration/]
---

Quartz publishes traces and metrics by itself. Subscribe to them with the two names it uses:

<!-- snippet: sample_operations_telemetry_subscribe -->
```csharp title="Program.cs"
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(QuartzInstrumentation.ActivitySourceName)
        .AddOtlpExporter())
    .WithMetrics(metrics => metrics
        .AddMeter(QuartzInstrumentation.MeterName)
        .AddOtlpExporter());
```
<!-- endSnippet -->

You need the packages of OpenTelemetry, `OpenTelemetry.Extensions.Hosting` and an exporter, but none of Quartz. Under [Aspire](../integrations/aspire/index.md) the subscription is one call.

:::danger[Remove OpenTelemetry.Instrumentation.Quartz]
That package was written for Quartz 3.x. With 4.x, `AddQuartzInstrumentation()` compiles and records nothing. Use the code above instead.
:::

## What to watch

| Alert on | It tells you |
|---|---|
| `quartz.job.execution.duration` with `quartz.job.result` = `failed` | Jobs fail |
| No new count in the same metric for a job you expect | A job does not run. [Job health](job-health.md) finds this without a query |
| `quartz.trigger.misfire` | Runs start too late: too few workers, or a scheduler that was down |
| `quartz.job.execution.start_delay` | How late jobs start |
| `quartz.trigger.due.age` | Work piles up and nothing picks it up |
| `quartz.trigger.retries_exhausted` | A job failed for good, after all its retries |
| `quartz.cluster.recovery.trigger` | A node disappeared and another took over its work |
| Log event `3716` | A node waits for a [lock](stale-locks.md) |

This finds a job that did not run for 25 hours, in PromQL:

```promql
sum(increase(
  quartz_job_execution_duration_count{quartz_job_name="close-ledger"}[25h]
)) == 0
```

Some exporters add the unit to the name: `quartz_job_execution_duration_seconds_count`.

## Metrics

Every measurement has `quartz.scheduler.name` and `quartz.scheduler.id`, which is the node. The names are constants on [](api:Quartz.Diagnostics.QuartzInstrumentation).

| Instrument | Type | Measures |
|---|---|---|
| `quartz.job.execution.duration` | Histogram, s | How long a job ran. Its count is the number of runs |
| `quartz.job.execution.start_delay` (4.8) | Histogram, s | From the time a run was due to its start |
| `quartz.job.execution.active` | Up-down counter | Jobs running now |
| `quartz.trigger.misfire` | Counter | Runs that missed their time |
| `quartz.trigger.retry` | Counter | Retries planned after a failure |
| `quartz.trigger.retries_exhausted` | Counter | Runs that failed after their last retry |
| `quartz.trigger.acquisition.duration` | Histogram, s | How long the scheduler waited for its store |
| `quartz.trigger.acquired` | Counter | Triggers the store handed out |
| `quartz.jobstore.operation.duration` | Histogram, s | Each call to the store, by `quartz.jobstore.operation` |

These come from a database store only:

| Instrument | Type | Measures |
|---|---|---|
| `quartz.trigger.due` (4.9) | Gauge | Triggers that are due and still wait |
| `quartz.trigger.due.age` (4.9) | Gauge, s | How long the oldest of them has waited |
| `quartz.jobstore.lock.wait.duration` | Histogram, s | The wait for a lock, by `quartz.jobstore.lock` |
| `quartz.cluster.checkin.duration` | Histogram, s | One check-in of a node |
| `quartz.cluster.recovery.trigger` | Counter | Runs taken over from a node, named in `quartz.cluster.recovered.instance.id` |

### Attributes

| Attribute | On |
|---|---|
| `quartz.job.name`, `quartz.job.group`, `quartz.trigger.name`, `quartz.trigger.group` | The three `quartz.job.execution` instruments. The trigger counters have the trigger group only |
| `quartz.job.result` | The duration: `succeeded`, `failed`, `cancelled` or `skipped` |
| `error.type` | Failures only: the type of the exception |
| `quartz.firing.origin` | The start delay: `schedule`, `manual` or `backfill` |
| `quartz.execution.group` | Job and trigger instruments, when the trigger has an [execution group](../jobs/execution-groups.md) |

A job that [reports a failure](../jobs/results.md) without throwing has the `error.type` `Quartz.JobReportedFailureException`.

:::caution[Many jobs make many series]
Names of jobs and triggers are attributes, and so is the node. With thousands of triggers, that is expensive. Drop the names in a view and keep the groups.
:::

A view does that, and sets the buckets as well. The default buckets put everything under five seconds together:

<!-- snippet: sample_operations_telemetry_view -->
```csharp
metrics.AddView(
    QuartzInstrumentation.Instruments.JobExecutionStartDelay,
    new ExplicitBucketHistogramConfiguration
    {
        // Keep the group, drop the job and trigger names
        TagKeys =
        [
            ActivityTags.SchedulerName,
            ActivityTags.TriggerGroup,
            ActivityTags.FiringOrigin
        ],
        Boundaries = [0.1, 0.5, 1, 2, 5, 10, 30, 60, 300]
    });
```
<!-- endSnippet -->

### How late jobs start

The start delay has one value for each run. A retry is measured from the time of the retry, and a manual run from the request. A recovered run includes the outage. This finds triggers that start more than 30 seconds late:

```promql
histogram_quantile(0.95, sum by (le, quartz_trigger_group) (
  rate(quartz_job_execution_start_delay_bucket{
    quartz_firing_origin="schedule", quartz_trigger_group!="RECOVERING_JOBS"
  }[10m])
)) > 30
```

Stay below the misfire threshold, which is one minute in a database store and five seconds in memory. A trigger that is later than that counts as a misfire.

### Work that piles up

- Combine the values of several nodes with `max`, not `sum`. Each node counts the whole backlog.
- The numbers are as old as the last misfire check, one minute by default.
- Paused triggers and triggers that wait for their own job are not counted.
- The age starts again when a trigger misfires. Beyond that, watch `quartz.trigger.misfire`.

## Traces

| Span | When |
|---|---|
| `Quartz.Job.Execute` | A job runs |
| `Quartz.Job.Veto` | A listener stopped the run |
| `Quartz.JobStore.<operation>` | The store changes something, such as `ScheduleJob` or `PauseTrigger`. Reads have no span |

- **Each run is a trace of its own.** The HTTP and database calls of your job are inside it.
- **It links to what scheduled it.** When a web request schedules a job, the run has a link back to that request, even days later and on another node.
- **A call to the scheduler belongs to your request.** Its store span is in the trace of the caller.

A run that fails ends with the status `Error` and the message of the exception. A cancelled run does not. The attributes are those of the metrics, and these:

| Attribute | On |
|---|---|
| `quartz.fire.instance.id` | Runs. Identifies one run, also in the logs and the [history](history.md) |
| `quartz.job.type` | Runs |
| `quartz.trigger.scheduled_fire_time` (4.8) | Runs. The planned time |

### Options

<!-- snippet: sample_operations_telemetry_options -->
```csharp
builder.AddQuartz(q => q.ConfigureScheduler(options =>
{
    // No traces from an idle scheduler asking its store for work
    options.TraceRootStoreOperations = false;

    // Exceptions in the log only, not also as span events
    options.RecordExceptionSpanEvents = false;
}));
```
<!-- endSnippet -->

| `QuartzSchedulerOptions` | Default | What it does |
|---|---|---|
| `TraceRootStoreOperations` (4.8) | `true` | `false` leaves out the store calls the scheduler makes for itself, and the database spans in them. An idle scheduler makes one at least every 30 seconds |
| `RecordExceptionSpanEvents` (4.4) | `null` | Adds the exception to the span as an event. `null` does so unless `OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN` is `logs` |
| `PropagateTraceContext` | `true` | Keeps the link to the caller, as two entries in the trigger's data, which your job sees too |

With a sampler that ignores the parent, such as `AlwaysOnSampler`, the database spans are still exported.

## Logs

Quartz logs through `ILogger`, with the settings of your app. This adds the job, the trigger and the run to everything your job logs (4.3 and later):

<!-- snippet: sample_operations_telemetry_logs -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddJobLogScope());

builder.Logging.AddOpenTelemetry(logging => logging.IncludeScopes = true);
```
<!-- endSnippet -->

Each run then has a scope with `quartz.job.name`, `quartz.job.group`, `quartz.trigger.name`, `quartz.trigger.group` and `quartz.fire.instance.id`. Lines of the scheduler itself always carry its name and node.

[Log events](../reference/log-events.md) lists every event with its number and level. To see why the scheduler does or does not pick up a trigger, set the level of `Quartz` to `Debug`:

```json title="appsettings.json"
{
  "Logging": {
    "LogLevel": { "Quartz": "Debug" }
  }
}
```

A listener or a trigger that you create yourself has no logger from the container. Call `LogProvider.SetLogProvider(loggerFactory)` once at the start for those.

## Next

- [Jobs that need attention](job-health.md)
- [Execution history](history.md)
- [Health checks and probes](health.md)
- [Log events](../reference/log-events.md)
