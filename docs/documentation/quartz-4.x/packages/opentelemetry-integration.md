---

title: Observability
---

# Observability

Quartz publishes traces and metrics through `System.Diagnostics`: an `ActivitySource` and a `Meter`, both named
`Quartz`. No Quartz package is needed; install only the collector. Subscribe with the public constants:

<!-- snippet: sample_opentelemetry_subscribe -->
```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(QuartzInstrumentation.ActivitySourceName)
        .AddOtlpExporter())
    .WithMetrics(metrics => metrics
        .AddMeter(QuartzInstrumentation.MeterName)
        .AddOtlpExporter());
```
<!-- endSnippet -->

`QuartzInstrumentation` is in the `Quartz.Diagnostics` namespace. Both constants are `"Quartz"`, so an existing
`AddSource("Quartz")` keeps working.

::: warning Upgrading from 3.x
4.0 renamed every instrument and attribute, removed two of 3.x's four instruments, and added five for misfires,
acquisition, cluster check-in and recovery, and store round trips. Dashboards and alerts on the old names break;
see the [complete old → new table](../migration-guide.md#old-and-new-telemetry-names).
:::

## Traces

| Span | Kind | When |
|---|---|---|
| `Quartz.Job.Execute` | `Internal` | A job runs; covers the whole fire and carries its result |
| `Quartz.Job.Veto` | `Internal` | A trigger listener vetoed the fire; the job did not run |
| `Quartz.JobStore.<operation>` | `Client` | One per store operation; names are the members of `Quartz.Diagnostics.OperationName.JobStore` |

The thirty-five store operations are those that change something or hand work to the scheduler:

`AcquireNextTriggers`, `TriggersFired`, `TriggeredJobComplete`, `ReleaseAcquiredTrigger`, `ScheduleJob`,
`ScheduleJobs`, `AddJob`, `AddTrigger`, `StoreTrigger`, `AddCalendar`, `DeleteJob`, `DeleteJobs`,
`DeleteTrigger`, `DeleteTriggers`, `DeleteCalendar`, `ReplaceTrigger`, `UpdateTriggerDetails`, `PauseTrigger`,
`PauseTriggers`, `PauseTriggerGroups`, `PauseJob`, `PauseJobs`, `PauseJobGroups`, `ResumeTrigger`,
`ResumeTriggers`, `ResumeTriggerGroups`, `ResumeJob`, `ResumeJobs`, `ResumeJobGroups`,
`PauseAll`, `ResumeAll`, `ResetTriggerFromErrorState`, `ResetTriggersFromErrorState`, `RequestInterrupt`,
`Clear`.

- Pausing by key and pausing by group matcher are separate spans. The first moves the given triggers; the second
  records that a group is paused and also catches triggers added to it later.
- Reads (`GetJob`, `Exists`, the `Query*` members) are not spans, so a dashboard listing triggers does not
  produce a span per page.

### How the spans are shaped into traces

- **A firing is its own trace.** `Quartz.Job.Execute` and `Quartz.Job.Veto` are always trace roots and never
  take the ambient `Activity` as parent. What the job traces (an `HttpClient` call, an EF Core query, your own
  spans) are children of the firing.
- **A store span belongs to the caller.** `scheduler.ScheduleJob(…)` inside an HTTP request puts
  `Quartz.JobStore.ScheduleJob` in that request's trace.
- **The scheduler loop's store calls are roots.** `AcquireNextTriggers`, `TriggersFired` and
  `TriggeredJobComplete` belong to no request, and the loop runs for the life of the process.

To stop emitting a store span for a call made with no ambient `Activity`, from 4.8:

<!-- snippet: sample_opentelemetry_root_store_operations -->
```csharp
services.AddQuartz(q => q.ConfigureScheduler(options => options.TraceRootStoreOperations = false));
```
<!-- endSnippet -->

- **Why:** the loop asks the store for triggers at least once per `IdleWaitTime`, due or not, so an idle scheduler
  still exports a trace each round.
- **Their children go with them.** The call is made current as an activity that is not sampled, so under a
  parent-based sampler, OpenTelemetry's default, the SqlClient or Npgsql spans beneath it are dropped too. With
  nothing current they would each be a root, one trace per query. A sampler that is not parent-based, such as
  `AlwaysOnSampler`, still exports them, under a parent that is never exported.
- **From 4.9, the ADO.NET store's own loops follow it too.** Its misfire check and, on a cluster, its check-in
  and the read of its firings' interrupt requests after each one query the database outside any store call. Each
  pass of the first two, and each read, runs under the same unsampled activity, so their driver spans are dropped
  too, rather than each check-in being a trace of its own.
- **The rule is the ambient activity, not the loop.** A store call made inside a request keeps its span in that
  request's trace. A call made outside any activity, at startup for example, loses its span as the loop's do. The
  first check-in runs from `Start()`, so started inside a request it stays in that request's trace.
- **Metrics are unchanged.** `quartz.jobstore.operation.duration`, `quartz.cluster.checkin.duration` and the
  acquisition instruments are recorded either way.

::: warning Fixed in 4.2.0
Before 4.2.0, each span the scheduler's loop opened became the parent of the next, and each firing hung off
whichever span was current at dispatch. A scheduler produced one trace that grew for the life of the process: a
day of a quiet staging pod was one tree of several thousand spans, with the jobs' `HttpClient` and EF Core spans
buried in it ([#3797](https://github.com/quartznet/quartznet/issues/3797)). Upgrading fixes it; no configuration
change is needed.
:::

::: tip Every store, not just the database one
Store tracing is a decorator over `IJobStore`, applied to any store: in-memory, a community package's, or your
own. Before 4.0.0 only the ADO.NET store emitted store spans.
:::

Span names are constants on `Quartz.Diagnostics.OperationName`. Attributes are namespaced `quartz.*` and are
constants on `Quartz.Diagnostics.ActivityTags`:

| Attribute | On |
|---|---|
| `quartz.scheduler.name`, `quartz.scheduler.id` | every span |
| `quartz.job.name`, `quartz.job.group`, `quartz.job.type` | job spans |
| `quartz.trigger.name`, `quartz.trigger.group` | job spans; store spans about one trigger |
| `quartz.execution.group` | job spans, when the trigger names an execution group |
| `quartz.fire.instance.id` | job spans |
| `quartz.job.result` | `Quartz.Job.Execute`: `succeeded`, `failed`, `cancelled` or `skipped`, from 4.4 |
| `quartz.trigger.scheduled_fire_time` | `Quartz.Job.Execute`, from 4.8: `ScheduledFireTimeUtc` in ISO 8601 round-trip form, UTC. Absent when the firing has none |
| `quartz.firing.origin` | `Quartz.Job.Execute`, from 4.8: `schedule`, `manual` or `backfill`, from [`GetOccurrence()`](../how-tos/backfill.md#which-occurrence-a-firing-serves) |
| `quartz.job.name`, `quartz.job.group` | store spans about one job |
| `quartz.jobstore.batch.size` | `Quartz.JobStore.AcquireNextTriggers`: triggers requested |
| `quartz.jobstore.trigger.count` | `Quartz.JobStore.AcquireNextTriggers` (returned) and `.TriggersFired` (fired) |
| `quartz.jobstore.trigger.fired_on_acquire` | `Quartz.JobStore.AcquireNextTriggers`: of those returned, how many the store fired as it acquired them. They get no `.TriggersFired` span |
| `quartz.jobstore.lock`, `quartz.jobstore.lock.reason` | `Quartz.JobStore.AcquireNextTriggers` on the ADO.NET store, from 4.6: the lock the round ran under, `TRIGGER_ACCESS` or `none`, and why it took it. See [Lock-free firing rounds](../operations.md#lock-free-firing-rounds) |
| `error.type` | any span that ended in a failure; store spans from 4.4 |

`quartz.fire.instance.id` identifies one firing; it is the id `IScheduler.InterruptFireInstance` takes.
`quartz.job.result` is the value the duration histogram and the execution history record; see
[Reading the numbers](#reading-the-numbers).

### Failed spans

A span ends in `Error` when the run failed, thrown or reported, and when a store operation threw:

| | Status | Description | `error.type` | `exception` event |
|---|---|---|---|---|
| The job or a middleware threw | `Error` | the exception's message | the exception type | [by default](#exceptions-as-span-events) |
| The job's `JobRunReport` says `Failed`, from 4.10 | `Error` | the report's summary | `Quartz.JobReportedFailureException` | never: nothing was thrown |
| The run was cancelled | `Unset` | — | absent | never |
| A store operation threw | `Error` | the exception's message | the exception type | [by default](#exceptions-as-span-events) |

`quartz.job.result` is `failed` for both kinds of failed run.

### Exceptions as span events

OpenTelemetry [deprecated span events](https://opentelemetry.io/blog/2026/deprecating-span-events/), exception
events included, in favour of exceptions as logs. Quartz records them by default. To stop:

<!-- snippet: sample_opentelemetry_exception_span_events -->
```csharp
services.AddQuartz(q => q.ConfigureScheduler(options => options.RecordExceptionSpanEvents = false));
```
<!-- endSnippet -->

| `RecordExceptionSpanEvents` | `OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN` | `exception` event |
|---|---|---|
| `null` (default) | unset, `logs/dup` or another value | recorded |
| `null` (default) | `logs` | not recorded |
| `true` | anything | recorded |
| `false` | anything | not recorded |

- The span keeps its status, description and `error.type` either way.
- The option wins over the variable. The variable is read when the scheduler is built; its value is
  case-insensitive. The variable is OpenTelemetry's
  [semantic-convention opt-in](https://opentelemetry.io/docs/specs/semconv/exceptions/exceptions-spans/).
- A job's exception is logged through `ILogger` while its span is current, so an OpenTelemetry log exporter
  ties it to the trace. A store operation's exception goes to its caller.

### Linking a firing to what scheduled it

When the scheduling call runs inside an `Activity`, the scheduler stores its W3C trace context on the trigger,
under the reserved keys `SchedulerConstants.TraceParent` and `SchedulerConstants.TraceState`. The firing's
`Quartz.Job.Execute` span, and a `Quartz.Job.Veto` span, carry an `ActivityLink` back to it.

- The firing may run much later and on another node. It is linked, not parented, so no trace stays open across
  the wait. This is OpenTelemetry's shape for an asynchronous producer and consumer.
- Nothing needs configuring. An HTTP API request gets it automatically, because the endpoint runs inside ASP.NET
  Core's server span.
- Cost: two string entries on each trigger's data map, visible in `MergedJobDataMap`, the dashboard and
  `GET /triggers`.

Turn it off with:

```csharp
q.ConfigureScheduler(options => options.PropagateTraceContext = false);
```

::: tip The trigger's map, never the job's
`[PersistJobDataAfterExecution]` writes back only the job's map, so a persisted job cannot carry a `traceparent`
into its next firing.
:::

## Metrics

Fourteen instruments, all on the `Quartz` meter. **Every measurement carries `quartz.scheduler.name` and
`quartz.scheduler.id`**: the name identifies the scheduler, the id its node in a cluster.

Each instrument name is a `const string` on `QuartzInstrumentation.Instruments`; for example
`QuartzInstrumentation.Instruments.JobExecutionDuration` is `quartz.job.execution.duration`. Tests hold the
constants equal to what the meter emits and snapshot the name, kind, unit and description of every instrument.

| Instrument | Type | Unit | Extra attributes | Measures |
|---|---|---|---|---|
| `quartz.job.execution.duration` | `Histogram<double>` | `s` | `quartz.trigger.group`, `quartz.trigger.name`, `quartz.job.group`, `quartz.job.name`, `quartz.execution.group`¹, `quartz.job.result`³, `error.type`² | Job duration; **count** = executions |
| `quartz.job.execution.start_delay` | `Histogram<double>` | `s` | the same identity attributes, `quartz.execution.group`¹, `quartz.firing.origin`⁶ | How late the job started against when its attempt was due, from 4.8; never negative |
| `quartz.job.execution.active` | `UpDownCounter<long>` | `{job}` | the same identity attributes, `quartz.execution.group`¹ | Jobs running now |
| `quartz.trigger.misfire` | `Counter<long>` | `{trigger}` | `quartz.trigger.group`, `quartz.execution.group`¹ | Firings not made on time |
| `quartz.trigger.retry` | `Counter<long>` | `{trigger}` | `quartz.trigger.group`, `quartz.execution.group`¹ | Retries scheduled after a job failed |
| `quartz.trigger.retries_exhausted` | `Counter<long>` | `{trigger}` | `quartz.trigger.group`, `quartz.execution.group`¹ | Failed occurrences whose retry policy ran out |
| `quartz.trigger.acquisition.duration` | `Histogram<double>` | `s` | `quartz.jobstore.lock`⁴, `quartz.jobstore.lock.reason`⁵ | Loop's wait on the store for the next batch, the fire of the triggers already due included |
| `quartz.trigger.acquired` | `Counter<long>` | `{trigger}` | `quartz.jobstore.lock`⁴, `quartz.jobstore.lock.reason`⁵ | Triggers returned by those rounds, fired or pending |
| `quartz.trigger.due` | `ObservableGauge<long>` | `{trigger}` | `quartz.execution.group`¹ | Waiting triggers whose fire time has passed, from 4.9. See [The due backlog](#the-due-backlog) |
| `quartz.trigger.due.age` | `ObservableGauge<double>` | `s` | `quartz.execution.group`¹ | Time since the earliest of those fire times, from 4.9 |
| `quartz.cluster.checkin.duration` | `Histogram<double>` | `s` | `error.type`² | Cluster check-in duration, per attempt |
| `quartz.cluster.recovery.trigger` | `Counter<long>` | `{trigger}` | `quartz.cluster.recovered.instance.id` | Fired-trigger rows recovered from a failed node |
| `quartz.jobstore.operation.duration` | `Histogram<double>` | `s` | `quartz.jobstore.operation`, `error.type`² | Every store round trip, by operation |
| `quartz.jobstore.lock.wait.duration` | `Histogram<double>` | `s` | `quartz.jobstore.lock`, `error.type`² | One attempt to take a job store lock |

¹ Only when the trigger names an execution group. A trigger in no group has no such attribute (not an empty
one), so the two are separate series.
² Only when the operation failed. The value is the exception type's fully-qualified name.
³ Always. `succeeded`, `failed`, `cancelled` or `skipped`: the run's [`JobRunResult`](../how-tos/job-outcomes.md),
lower-cased, as the execution history records it. Constant: `ActivityTags.JobResult`.
⁴ On the ADO.NET store, from 4.6: `TRIGGER_ACCESS` or `none`, the lock the round ran under. The in-memory
store has no such attribute, so its series keep their shape.
⁵ Only on a round that took the lock: why. The values are the table in
[Lock-free firing rounds](../operations.md#lock-free-firing-rounds). Constant: `ActivityTags.JobStoreLockReason`.
⁶ Always. `schedule`, `manual` or `backfill`: why the firing ran, as
[`GetOccurrence()`](../how-tos/backfill.md#which-occurrence-a-firing-serves) answers. Constant:
`ActivityTags.FiringOrigin`.

- `quartz.trigger.retry` counts retries scheduled, not attempts configured: an unused policy adds nothing.
- `quartz.trigger.retries_exhausted` counts once per occurrence that gave up, never per attempt. It has the same
  attributes as `quartz.trigger.retry`, so the two divide.
- `quartz.cluster.checkin.duration` records each attempt: a retried check-in is two measurements.
- `quartz.jobstore.lock.wait.duration` does not record a re-entrant acquisition, which waited for nothing.
- `quartz.jobstore.operation` is one of the thirty-five `Quartz.JobStore.*` names above, so one string finds
  a slow operation in traces and metrics. The histogram count is the number of each operation; the
  `error.type`-tagged part is the failures.
- `quartz.jobstore.lock` is the `LOCK_NAME` value: `TRIGGER_ACCESS` (taken by scheduling operations) or
  `STATE_ACCESS` (taken by cluster check-in). On the two acquisition instruments it is also `none`, for a
  firing round that took no lock.

The lock-wait histogram is the one instrument that reports *during* a stall. A lock statement blocked behind
another session returns and throws nothing, so no operation or failure is recorded. The matching warning is
event 3716 in [Log Events](../log-events.md); the case is
[A Lock Held by a Connection That Is Gone](../../troubleshooting.md#a-lock-held-by-a-connection-that-is-gone).

The two cluster instruments, the lock-wait histogram and the two due-trigger gauges come from the ADO.NET store.
The other nine work with any store.

### Reading the numbers

- There is no execution counter and no error counter. Executions are the count of
  `quartz.job.execution.duration`; group it by `quartz.job.result` for each result.
- `error.type` names what ended a failed run, so it is on every failure and on nothing else:

  | `quartz.job.result` | `error.type` |
  |---|---|
  | `succeeded`, `skipped`, `cancelled` | absent |
  | `failed`, the job threw | the exception type |
  | `failed`, from `JobRunReport.Failed` | `Quartz.JobReportedFailureException`, from 4.10 |

- `error.type` is the OpenTelemetry convention. Neither it nor `quartz.job.result` is on
  `quartz.job.execution.active`: an up-down counter's increment and decrement need identical attributes, and
  the result is not known at start.
- `quartz.job.execution.start_delay` ends just before the scheduler calls the job's middleware, or the job when
  there is none. The trigger and job listeners and the job's construction are in it; the middleware is not. It
  shows the idle wait and acquisition rounds, a full thread pool or execution group, lock waits on a clustered
  store, and slow job construction. One sample per firing:

  | Firing | Measured from |
  |---|---|
  | On schedule | its fire time |
  | A retry | the retry's own due time. `ScheduledFireTimeUtc` stays on the occurrence and would count the backoff |
  | A misfire catch-up | the time its misfire policy gave it, a backfill's included (`FireNow`). `quartz.trigger.misfire` counts the misfire |
  | A backfill | the time the backfill scheduled it for, not its slot |
  | A manual run | when it was asked for, so near zero |
  | A recovery | when the attempt it runs again was due, so the outage is in it, and a recovered retry's backoff or catch-up's missed time is not. Its trigger group is `RECOVERING_JOBS` |
  | A refire (`RefireImmediately`) | not measured again |
  | Started before it was due, under `BatchTriggerAcquisitionFireAheadTimeWindow` | recorded as `0` |

- The due time is the trigger's next fire time as the store fired it. Both shipped stores report it. A store of
  your own does not, and its firings are measured from `ScheduledFireTimeUtc`.

::: warning Cardinality
`quartz.job.name` and `quartz.trigger.name` are per job and per trigger, and `quartz.scheduler.id` is per node,
so a backend can get a series per node per trigger. Unless you need them, drop the name attributes in a view;
the group attributes are usually the ones to keep. `quartz.job.result` has four values, `quartz.firing.origin`
three.
:::

The meter is created from the container's `IMeterFactory` when there is one. `AddMetrics()`, and so every
generic-host application, registers it. This keeps measurements of two schedulers, or two hosts in one test
process, apart.

### Alerting on late starts

A trigger whose p95 start delay stays above 30 seconds:

```promql
# scheduled firings only: a manual run starts at once, and a large backfill queues by design
histogram_quantile(0.95,
  sum by (le, quartz_trigger_group, quartz_trigger_name) (
    rate(quartz_job_execution_start_delay_bucket{quartz_firing_origin="schedule", quartz_trigger_group!="RECOVERING_JOBS"}[10m])
  )
) > 30
```

- Recoveries run in the `RECOVERING_JOBS` trigger group and include the outage, so the query leaves them out.
- Keep the threshold below the store's misfire threshold: 1 minute on the ADO.NET store, 5 seconds in memory. A
  trigger acquired later than that misfires, and `quartz.trigger.misfire` counts it instead.
- OpenTelemetry's default buckets are `0, 5, 10, 25, …` and put every start under five seconds in one bucket. For
  finer percentiles, set explicit boundaries for the instrument in a view.
- Some exporters add the unit to the series name: `quartz_job_execution_start_delay_seconds_bucket`.

### The due backlog

`quartz.trigger.due` counts the `WAITING` triggers whose fire time has passed, per execution group.
`quartz.trigger.due.age` is how long the earliest of them has been due. Together they show work piling up
before any job starts: a stalled cluster, or an execution group at its limit.

- **Aggregate with `max`, never `sum`.** Every node counts the whole scheduler's backlog, not only the groups it
  serves, and reports it under its own `quartz.scheduler.id`. A sum multiplies the backlog by the number of nodes.
- **Counted in the misfire pass.** The store counts once per pass, every `MisfireHandlerFrequency`, which defaults
  to the misfire threshold. The quick reruns of a pass that left misfires behind do not count again. The gauges report that count, measured when it was taken. For fresher numbers, lower
  `MisfireHandlerFrequency`: the misfire pass then runs as often.
- **No data means no current count.** A count older than two intervals is not reported, so a store that has
  stopped passing shows as missing data, not as its last value.
- **The series without `quartz.execution.group` is always there**, `0` when nothing is due, which is a healthy
  scheduler's usual state. A group's series appears with its first due trigger and reports `0` once its backlog
  clears.
- **Paused, blocked and acquired triggers are not counted.** A paused or blocked trigger waits on purpose, and
  an acquired one is about to fire.
- **The query runs only while something collects either gauge.** To collect the `Quartz` meter without it,
  drop both instruments in a view (`MetricStreamConfiguration.Drop`).
- The query reads every due row, so its cost grows with the backlog.

::: warning The age resets at the misfire threshold
Misfire handling rewrites a trigger's next fire time. A one-off trigger with the default `FireNow` instruction is
re-timed to now each time it passes the threshold, so its age drops back to zero while it still waits. The count
stays right. Past the misfire threshold, alert on the rate of `quartz.trigger.misfire` instead.
:::

## OpenTelemetry.Instrumentation.Quartz

[OpenTelemetry.Instrumentation.Quartz](https://www.nuget.org/packages/OpenTelemetry.Instrumentation.Quartz) is
the OpenTelemetry community's instrumentation library, written for 3.x.

::: danger It produces nothing against 4.0, and does not say so
`AddQuartzInstrumentation()` yields **zero spans** on Quartz 4.x. Nothing throws or warns and the call still
compiles; an upgraded application silently loses its job spans.
:::

| | 3.x | 4.x |
|---|---|---|
| Publishes through | a `DiagnosticListener` named `Quartz`, `new Activity(...)` with no `ActivitySource` | an `ActivitySource` named `Quartz` |
| The package subscribes with | `DiagnosticSourceSubscriber` for that listener, plus `AddLegacySource("Quartz.Job.Execute")` and `AddLegacySource("Quartz.Job.Veto")` | matches nothing |

In the OpenTelemetry SDK a "legacy source" is an activity with *no* `ActivitySource`. 4.x activities have one,
and 4.x writes nothing to a `DiagnosticListener`, so neither half of the subscription matches.

Replace it with the two calls at the top of this page, `AddSource(QuartzInstrumentation.ActivitySourceName)` and
`AddMeter(QuartzInstrumentation.MeterName)`, and remove the package:

<!-- Not a compiled sample: the first block references a package this repository does not take, and
     taking a NuGet dependency purely to compile a documentation sample is not worth it. -->

```diff
- builder.Services.AddOpenTelemetry()
-     .WithTracing(tracing => tracing.AddQuartzInstrumentation());
+ builder.Services.AddOpenTelemetry()
+     .WithTracing(tracing => tracing.AddSource(QuartzInstrumentation.ActivitySourceName))
+     .WithMetrics(metrics => metrics.AddMeter(QuartzInstrumentation.MeterName));
```

```diff
- <PackageReference Include="OpenTelemetry.Instrumentation.Quartz" Version="1.*" />
```

- Lost: the package's `QuartzInstrumentationOptions.TracedOperations` filter. Subscribing directly records both
  `Quartz.Job.Execute` and `Quartz.Job.Veto`; drop one with an OpenTelemetry
  [processor or sampler](https://opentelemetry.io/docs/languages/dotnet/).
- Gained: everything 4.x added, including the store spans and all fourteen instruments.

## Older packages

`Quartz.OpenTelemetry.Instrumentation` is obsolete and not part of 4.x. Subscribe to the activity source
directly, as at the top of this page.

### Coming from Quartz.OpenTracing

`Quartz.OpenTracing` is not part of 4.x and has no 4.x release; the OpenTracing project is archived. It used the
`DiagnosticSource` events that 4.x replaced with `System.Diagnostics.Activity`. Replace an
`AddQuartzOpenTracing` call with the OpenTelemetry setup at the top of this page.

## Logging

Quartz logs through `Microsoft.Extensions.Logging`, using the application's configuration; nothing to wire up.
Types no container builds (a listener or trigger you constructed, the static helpers, the jobs in `Quartz.Jobs`)
use the factory set with `Quartz.Diagnostics.LogProvider.SetLogProvider(loggerFactory)`.

| Log scope | Carries | Opened |
|---|---|---|
| the scheduler's | `quartz.scheduler.name`, `quartz.scheduler.id` | once per scheduling loop; always |
| the firing's | `quartz.job.name`, `quartz.job.group`, `quartz.trigger.name`, `quartz.trigger.group`, `quartz.fire.instance.id` | once per firing, from 4.3, with `q.AddJobLogScope()` — see [A log scope per firing](../tutorial/job-execution-middleware.md#a-log-scope-per-firing) |

The names are the span attributes above. Set `IncludeScopes = true` on the OpenTelemetry logger to export
them.

For job and trigger history as log entries rather than traces, use the [history plugins](quartz-plugins.md).
