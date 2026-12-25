---
title: Schedulers in other processes
description: Show and control the schedulers of other apps in one dashboard, over their HTTP API.
---

One dashboard can cover many apps. There are three ways to reach them. Each arrow starts at the side that opens the connection:

```mermaid
flowchart LR
  accTitle: Three ways to reach a scheduler
  accDescr: The dashboard calls the HTTP API of one app. It reads the database that the nodes of a cluster share. An app with the agent, in another network, connects to the dashboard.
  subgraph Another network
    W[App with the agent]
  end
  W -- Agent --> D[Dashboard]
  D -- HTTP API --> A[App]
  D -- Database --> S[(Job store)]
  N[Nodes of a cluster] --> S
```

| | HTTP API | [Database](database.md) | [Agent](agent.md) |
|---|---|---|---|
| Choose it when | The dashboard can call the app | Several nodes share a database | The app is behind a firewall, or not trusted with your network |
| The app needs | The HTTP API | Nothing | A package and an outgoing connection |
| The dashboard needs | An address and a credential | The database password | A token to accept |
| Start, standby, shutdown | Yes | No | Yes |
| Live Logs | Yes | No | Yes |

This page covers the HTTP API.

## Add the apps

First, [set up the HTTP API](../http-api/index.md) in each app. Then name each app as a **target** in the dashboard:

<!-- snippet: sample_dashboard_remote_targets -->
```csharp
// The dashboard's Program.cs
foreach (string worker in new[] { "worker-1", "worker-2" })
{
    builder.Services.AddHttpClient(worker, client =>
    {
        client.BaseAddress = new Uri($"https://{worker}.internal/quartz-api/");
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.Add("X-Api-Key", builder.Configuration["ApiKey"]);
    });

    builder.Services.AddQuartzHttpClient(options =>
    {
        options.SchedulerName = "QuartzScheduler"; // its name in the worker
        options.HttpClientName = worker;
        options.Target = worker;
    });
}

builder.Services.AddQuartzDashboard(options =>
    options.AuthorizationPolicy = "SchedulerAdmins");
```
<!-- endSnippet -->

`AddQuartzHttpClient` is in the package `Quartz.HttpClient`.

The dashboard lists `worker-1/QuartzScheduler` and `worker-2/QuartzScheduler` beside its own schedulers. All pages and actions work, and run in the app that owns the scheduler. History and Live Logs are that app's own.

- **`SchedulerName` must match** the name in the app. The default is `QuartzScheduler`.
- **A target name** is unique and cannot contain `/` or `+`.
- **Set a short timeout.** Pages wait for the app to answer, and the default of `HttpClient` is 100 seconds.
- **In code**, get a target's scheduler with `GetRequiredKeyedService<IScheduler>("worker-1")`.

## Who may do what

:::caution[The app does not see who is signed in]
The dashboard calls the app with one credential, whoever uses it. Decide what visitors may do in the dashboard, with its [roles](../operations/security.md). Limit what the dashboard itself may do in the app.
:::

`ReadOnly` in the dashboard only protects what goes through the dashboard. To allow no changes over the API at all, set `QuartzHttpApiOptions.ReadOnly` in the app.

## Nodes of a cluster

Behind a load balancer, one address reaches a different node each time. Jobs, triggers and running jobs are still right, because they are in the database. These are not, because they belong to one node:

- start, standby and shutdown
- live events
- history in memory
- the number of jobs run, and the running time

There are two good ways:

- **[Attach to the database](database.md)** if you do not need those.
- **Give each node a target of its own**, with its own address.

The dashboard notices that such targets share a database and shows them as one scheduler, `node-1+node-2/QuartzScheduler`:

| | In a merged cluster |
|---|---|
| Jobs, triggers, calendars, history | Read and changed through one node that answers |
| Live Logs | Events of all nodes |
| Start, standby, shutdown | A button for each node on the [Cluster page](pages.md#cluster) |
| Execution limits | Set on every node |
| Jobs run | The sum of all nodes |

- It looks for clusters at start and then every minute. `ClusterDetectionInterval` changes that, and `null` turns it off.
- If the node it uses goes down, pages show an error until the next look, and then use another node.
- A node that stops answering stays in the list as unreachable.
- Without `UseExecutionHistory()`, the history is that of one node. [Keep it in the database](../operations/history.md).

## Older versions

The dashboard works with apps on earlier 4.x releases. What the app does not support is left out or says so. Upgrade the apps to get all of it.

## Next

- [Set up the HTTP API](../http-api/index.md)
- [.NET client](../http-api/client.md): use the same connection from code
- [Attach to a database](database.md)
- [Connect workers with the agent](agent.md)
