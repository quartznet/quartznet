---
title: Health checks and probes
description: Report whether a scheduler can fire, and take a node out of rotation when it cannot.
---

The core package has a health check. Register it with a tag:

<!-- snippet: sample_operations_health_register -->
```csharp title="Program.cs"
builder.Services.AddHealthChecks().AddQuartz(options =>
{
    options.Tags.Add("ready");

    // Also notice a scheduler that runs but has stopped firing
    options.StaleFiringTolerance = 3;
});
```
<!-- endSnippet -->

In a web app, map one endpoint for each probe:

<!-- snippet: sample_operations_health_probes -->
```csharp
// Liveness: the process answers. It runs no checks.
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
});

// Readiness: the scheduler can fire
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});
```
<!-- endSnippet -->

:::caution[Not in the liveness probe]
A failing liveness probe restarts your app. A restart does not repair a database, and it interrupts running jobs. Use the check for readiness only.
:::

## What it reports

| Scheduler | Status |
|---|---|
| Runs, and its job store answers | Healthy |
| In standby | Degraded, or what `StandbyStatus` says |
| Waits for your app to [start it](startup.md#start-it-yourself) | Degraded |
| A cluster node that does not check in | Degraded |
| Has a job that [needs attention](job-health.md) and declares how often it must succeed | Degraded or unhealthy, as the job says |
| Not started, shut down, or without a connection to its store | Unhealthy |

A *degraded* check answers with status `200`, so the node stays in rotation. That is right for most causes: another node would see the same failing job. Alert on the status instead. If a node in standby must leave the rotation, set `StandbyStatus` to `Unhealthy`.

## Notice a scheduler that stopped firing

A scheduler can run, reach its database and still fire nothing, for example when all its workers hang. `StaleFiringTolerance` finds that. It looks for a trigger that is overdue, measured in misfire thresholds, which are one minute each in a database store and five seconds in memory:

| With a tolerance of 3 | Status |
|---|---|
| A trigger is more than 3 thresholds late | Degraded |
| A trigger is more than 6 thresholds late | Unhealthy |

- The report names the trigger and says when it was due.
- It is off by default, because a scheduler that works through a backlog is late but not broken.
- Do not go below 3. Ordinary misfire handling can take two thresholds.
- Paused triggers do not count.

## Several schedulers

`AddHealthChecks().AddQuartz()` covers the default scheduler only. Each named scheduler has a check of its own, `quartz-scheduler-<name>`:

<!-- snippet: sample_operations_health_named -->
```csharp
builder.AddQuartz("reporting", q => q.AddQuartzHealthChecks(options =>
    options.Tags.Add("ready")));
```
<!-- endSnippet -->

## Options

| `QuartzHealthCheckOptions` | Default | What it does |
|---|---|---|
| `Name` | `quartz-scheduler` | The name of the check |
| `Tags` | None | Selects the check for a probe |
| `FailureStatus` | Unhealthy | What the check reports when it throws |
| `StandbyStatus` | Degraded | What a scheduler in standby reports |
| `StaleFiringTolerance` (4.2) | Off | How late a trigger may be |
| `ClusterCheckinTolerance` | `3` | How many check-in intervals a node may miss |
| `UnservedExecutionGroupTolerance` (4.6) | `3` | How late a trigger may be that this node [does not serve](routing.md) |
| `RequiredJobs` (4.4) | None | [Jobs that must succeed](job-health.md) within a time |
| `ReadDeclaredWindows` | `true` | Also checks the jobs that declare such a time themselves |

`null` turns a tolerance off. To set the options from your configuration, bind a section to `QuartzHealthCheckOptions`.

## What it does not tell you

- **Other nodes.** The check speaks for its own node. The dashboard and [](api:Quartz.IScheduler.QueryClusterNodes) show the whole cluster.
- **Single jobs.** A scheduler is healthy while one job fails every night. Use [Jobs that need attention](job-health.md).
- **An empty or paused schedule.** Nothing is late, so the check is healthy.

## Next

- [Jobs that need attention](job-health.md)
- [Traces, metrics and logs](telemetry.md)
- [Nothing is firing](diagnose.md)
