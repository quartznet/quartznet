---
title: HTTP API and dashboard
description: What changes for the 3.x dashboard, Quartz.AspNetCore and remoting when you upgrade to 4.x.
---

The dashboard keeps its package, its setup and its address, `/quartz`. You have to say who may open it. The [HTTP API](../http-api/index.md) is new in 4.x, and replaces remoting.

| 3.x | 4.x |
|---|---|
| Dashboard without authorization | The application does not start. [Choose who may open it](#say-who-may-open-the-dashboard) |
| `AuthorizationFilter`, `IDashboardAuthorizationFilter` | `AuthorizationPolicy` |
| `QuartzDashboardOptions.ApiPath` | Gone. Nothing used it |
| `AddQuartzServer(…)` | `AddQuartzHostedService(…)`, and `AddHealthChecks().AddQuartz()` |
| `quartz.scheduler.exporter.*`, `quartz.scheduler.proxy.*` | [HTTP API and client](#replace-remoting) |

## Say who may open the dashboard

Whoever can use the dashboard can start jobs. In 3.x it was open to everyone unless you added authorization. 4.x checks this before the server listens, and the error names the ways to fix it. One of them is enough:

```diff lang=csharp
- app.MapQuartzDashboard();
+ app.MapQuartzDashboard().RequireAuthorization("Operators");
```

- Or set `AuthorizationPolicy` in `AddQuartzDashboard(options => …)`.
- Or give the application a fallback policy, or map the dashboard in a group with authorization.
- To leave it open on purpose, for example on your own computer, call `.AllowAnonymous()`.

:::caution[An authorization filter did nothing]
3.x accepted an `IDashboardAuthorizationFilter` but never called it. If you relied on one, your dashboard was open. Move the rule to an ASP.NET Core policy, and name it in `AuthorizationPolicy`.
:::

More options exist now: a policy for each scheduler, a policy for changes (4.8 and later), and a read-only mode. See [Secure the dashboard, HTTP API and MCP](../operations/security.md).

## What MapQuartzDashboard returns

It returns an `IEndpointConventionBuilder` for the pages and the live events of the dashboard, and for nothing else. In 3.x, `RequireAuthorization()` left the live events open.

If you called a Blazor method on the result, such as one for render modes, call it on your own `MapRazorComponents`. Then pass that to `MapQuartzDashboard`. See [Put it in your application](../dashboard/embed.md).

## Hosting and health checks

`AddQuartzServer` did two things: it ran the scheduler and added a health check. Now these are two calls, and both are in the `Quartz` package. Remove `using Quartz.AspNetCore;`. If you do not use the HTTP API, remove the package too.

```diff lang=csharp
- builder.Services.AddQuartzServer(options =>
+ builder.Services.AddQuartzHostedService(options =>
      options.WaitForJobsToComplete = true);
+ builder.Services.AddHealthChecks().AddQuartz();
```

- The check is still called `quartz-scheduler`. For a scheduler with a name of its own it is `quartz-scheduler-<name>`.
- Give the tags of the check in its options: `AddQuartz(options => options.Tags.Add("ready"))`.
- A scheduler in standby is `Degraded`, not `Healthy`.

See [Health checks and probes](../operations/health.md).

## Replace remoting

3.x could control a scheduler in another process through .NET remoting, on .NET Framework only. 4.x refuses the `quartz.scheduler.exporter.*` and `quartz.scheduler.proxy.*` keys. Instead, serve the HTTP API in the process with the scheduler:

<!-- snippet: sample_upgrade_http_api_server -->
```csharp
// Program.cs of the application with the scheduler
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddQuartz(q => q.ConfigureScheduler(options =>
    options.InstanceName = "orders"));
builder.Services.AddQuartzHostedService();
builder.Services.AddQuartzHttpApi();

WebApplication app = builder.Build();
app.MapQuartzHttpApi().RequireAuthorization();
app.Run();
```
<!-- endSnippet -->

And use the client in the other one:

<!-- snippet: sample_upgrade_http_api_client -->
```csharp
// Program.cs of the application that controls it
builder.Services.AddHttpClient("orders-scheduler", client =>
    client.BaseAddress = new Uri("https://orders.example.com/quartz-api/"));
builder.Services.AddQuartzHttpClient(
    schedulerName: "orders",
    httpClientName: "orders-scheduler");
```
<!-- endSnippet -->

You get an `IScheduler`, as with remoting. Some members do not work from another process, for example `Context` and `ListenerManager`: they throw `NotSupportedException`. See [.NET client](../http-api/client.md).

## Your own dashboard data source

You need this only if you implemented one of these interfaces, or listen to the hub of the dashboard yourself. All methods return `ValueTask` and take a `CancellationToken`. Pairs of `group` and `name` are one `JobKeyDto` or `TriggerKeyDto`.

### IQuartzApiClient

| 3.x | 4.x |
|---|---|
| `StartScheduler`, `StandbyScheduler`, `ShutdownScheduler` | `Start`, `Standby`, `Shutdown` |
| `GetJobKeys` | `QueryJobs` |
| `GetTriggerKeys` | `QueryTriggers` |
| `GetJob` | `GetJobDetail` |
| `GetJobTriggers` | `GetTriggersOfJob` |
| `GetCurrentlyExecutingJobs` | `QueryFireInstances` |
| `GetHistory` | `QueryExecutions` |
| `IsJobGroupPaused` | `QueryJobGroups` |
| `InterruptJob` | `Interrupt` |
| `TriggerJobWithData` | `TriggerJob`, with a `JobDataMap` |
| `PauseJobGroup`, `PauseTriggerGroup` | `PauseJobGroupWith`, `PauseTriggerGroupWith` |
| `IQuartzApiClientExecutionLimits` | Part of `IQuartzApiClient` |
| `JsonElement` values | `ITrigger`, `ICalendar` and `JobDataMap` |
| `InProcessQuartzApiClient` | Internal. Resolve `IQuartzApiClient` |

New and required are `QueryTriggerGroups`, `QueryClusterNodes`, `QueryMisfires`, `CountMisfires` and `InterruptFireInstance`.

### IDashboardHistoryStore

| 3.x | 4.x |
|---|---|
| `Add` | `AddExecution` |
| `GetPage` | `QueryExecutions` |
| Nothing | `AddMisfire`, `QueryMisfires`, `CountMisfires` |
| `DashboardHistoryEntry.DurationMs` | `Duration`, a `TimeSpan` |

To keep the history in your database, you no longer need a store of your own: call [`UseExecutionHistory()`](../operations/history.md). The history in memory keeps 24 hours and 2,000 rows for each scheduler. Change that with `HistoryRetention` and `HistoryMaxEntriesPerScheduler`.

### Hub messages

- Every message has a `SchedulerInstanceId`: the server it came from.
- `JobPaused` and `JobResumed` carry a `JobLifecycleDto`, `TriggerPaused` and `TriggerResumed` a `TriggerLifecycleDto`.
- `SchedulerStateDto.State`, a string, is `Status`, a `SchedulerStatus`.
- `JobExecutionResultDto.RunTimeMs` is `RunTime`, a `TimeSpan`.

## Next

- [Dashboard](../dashboard/index.md)
- [HTTP API](../http-api/index.md)
- [Configuration and hosting](configuration.md)
