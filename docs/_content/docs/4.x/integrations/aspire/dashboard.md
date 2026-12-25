---
title: Aspire hosting for the dashboard
description: Run the Quartz dashboard as a resource of your Aspire AppHost.
moved_from: [/packages/aspire-hosting/]
---

The dashboard runs in a container next to your workers (4.8 and later). It needs Aspire 13.6.5 or later. Add the package to the AppHost:

```shell
dotnet add AppHost package Quartz.Aspire.Hosting
```

<!-- Not a compiled sample: AppHost calls. The same calls are compiled in src/Quartz.Examples.Aspire.AppHost. -->

```csharp title="AppHost/Program.cs"
builder.AddQuartzDashboard("quartz-dashboard")
    .WithAttachedStore(quartzDb);
```

That is all. It shows every scheduler in the database `quartzDb`, and your workers need no change. Open the dashboard from the resource list in Aspire: the link signs you in as administrator.

## Read the database or connect the worker {#choose}

| | `WithAttachedStore` | `WithReference(dashboard)` |
|---|---|---|
| Shows | Every scheduler in a database | The scheduler of one worker |
| Works with | A [database store](../../stores/database.md) | Any store, also in memory |
| Worker with replicas | Shows the whole cluster | Shows only one replica at a time |
| Live updates, start and standby | No | Yes |

Use only one of them for a scheduler. Otherwise it is listed twice.

To connect a worker, reference the dashboard from it:

<!-- Not a compiled sample: AppHost calls. The same calls are compiled in src/Quartz.Examples.Aspire.AppHost. -->

```csharp title="AppHost/Program.cs"
IResourceBuilder<QuartzDashboardResource> dashboard =
    builder.AddQuartzDashboard("quartz-dashboard");

builder.AddDotnetProject("orders", "../Orders.Worker/Orders.Worker.csproj")
    .WithReference(quartzDb)
    .WaitFor(quartzDb)
    .WithReference(dashboard);
```

In the worker, add the package `Quartz.Dashboard.Agent` and one line. The address and the token come from the AppHost:

<!-- snippet: sample_integrations_aspire_agent -->
```csharp
builder.AddQuartz(q => q.UseDashboardAgent());
```
<!-- endSnippet -->

The worker calls the dashboard, so it opens no port and does not wait. [Connect workers with the agent](../../dashboard/agent.md) says what the dashboard may do there.

## Options

| Call | What it sets |
|---|---|
| `AddQuartzDashboard(name, port, adminToken, agentToken)` | The port on your machine, and tokens of your own |
| `WithAttachedStore(database, target, configure)` | The name in the dashboard, and how the store is configured |
| `WithReference(dashboard, schedulerName)` | Which scheduler to connect, if the worker has several |
| `WithImageTag("4.10.1")` | Another version of the image. The default is the version of the package |

Tell `WithAttachedStore` what your workers use, if it is not the default: `Provider`, `TablePrefix`, `Serializer`, `ExecutionHistory` and `RediscoveryInterval`. Each name in the dashboard can be used once. A second use fails.

## Sign in

The AppHost creates two secrets and keeps them between runs:

| Parameter | For |
|---|---|
| `quartz-dashboard-admin-token` | People. It is part of the link in Aspire |
| `quartz-dashboard-agent-token` | Workers that connect |

To choose them yourself, set `Parameters:quartz-dashboard-admin-token` in the secrets of the AppHost, or pass a parameter.

:::caution[The link is a password]
Anyone with the link is an administrator. Do not share it.
:::

## Limits

- Run one replica of the dashboard. It keeps its connections in memory, and a second one would see only some of them.
- An attached store can show only job data of the built-in types.

## Next

- [Attach to a database](../../dashboard/database.md)
- [Dashboard as a container](../../dashboard/host.md)
- [Aspire](index.md)
