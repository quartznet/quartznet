---
title: Connect workers with the agent
description: Show a scheduler on a dashboard elsewhere, over one connection that the worker opens itself.
moved_from: [/packages/dashboard-agent/]
---

The agent is for a worker the dashboard cannot call: behind a firewall, at a customer, or in another network. The worker opens no port, and the dashboard needs no access to its database.

```mermaid
flowchart LR
  accTitle: The worker opens the connection to the dashboard
  B[Your browser] --> D[Dashboard]
  subgraph Other network
    W[Worker<br/>scheduler and agent]
  end
  W -- opens the connection --> D
```

Every page and action works, history and Live Logs included. If the dashboard can call the app, the [HTTP API](remote.md) is an alternative. For many nodes on one database, [attach to the database](database.md).

## 1. Accept agents in the dashboard

<!-- snippet: sample_dashboard_agent_accept -->
```csharp
// The dashboard's Program.cs
builder.Services.AddQuartzDashboard(options =>
{
    options.AuthorizationPolicy = "SchedulerAdmins";
    options.AcceptAgents(agents =>
        agents.Tokens.Primary = builder.Configuration["Dashboard:AgentToken"]);
});
```
<!-- endSnippet -->

The [container](host.md) does the same with the setting `Agents:Tokens:Primary`.

Agents connect to the dashboard's address followed by `/agents`. Whoever has the token can add a scheduler to your dashboard, so keep it in a secret store. Agents and people sign in separately: `AuthorizationPolicy` of the dashboard does not cover agents. Without a token or a policy for them, the app refuses to start.

## 2. Connect the worker

```shell
dotnet add package Quartz.Dashboard.Agent
```

<!-- snippet: sample_dashboard_agent_dial -->
```csharp
// The worker's Program.cs
builder.AddQuartz(q =>
{
    q.AddDeclaredJobs();
    q.UseDashboardAgent(); // reads Quartz:DashboardAgent
});
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

```json title="appsettings.json"
{
  "Quartz": {
    "DashboardAgent": {
      "Endpoint": "https://ops.example.com/quartz/agents",
      "Target": "worker-1"
    }
  }
}
```

Set the token outside the file, for example as the environment variable `Quartz__DashboardAgent__Token`.

The dashboard now lists `worker-1/QuartzScheduler`. Give every process a `Target` of its own. Without one, it is the name of the machine.

A dashboard that is down never delays or stops the worker. The agent logs it and tries again for as long as the scheduler runs.

## 3. Limit what the dashboard may do

:::caution[The dashboard may do almost everything by default]
Whoever controls the dashboard can change, delete and run the worker's jobs, and shut its scheduler down. Only limits set in the worker hold when the dashboard is taken over.
:::

<!-- snippet: sample_dashboard_agent_limits -->
```csharp
builder.AddQuartz(q => q.UseDashboardAgent(agent =>
{
    // Pause, resume, run and interrupt, but no edits and no deletes
    agent.MaxAccess = SchedulerAccess.Operate;

    // Refuse single operations by name
    agent.IsOperationAllowed = operation => operation is not "Standby";
}));
```
<!-- endSnippet -->

| Option | Default | Refuses |
|---|---|---|
| `MaxAccess` | `Administer` | With `Operate`: add, edit, delete, shut down, and run with changed job data. With `View`: every change (4.8 and later) |
| `ReadOnly` | `false` | Every change |
| `IsOperationAllowed` | all | The operations you name, as in the [HTTP API](../http-api/routes.md). To hide logs, refuse both `GetExecution` and `GetFireInstanceLog` |
| `IsJobTypeAllowed` | **none** | New jobs of a type you do not allow |

To keep secrets in the worker, name their job data keys in `MaskedJobDataKeys` (4.11 and later) and limit the agent as well:

```json title="appsettings.json"
{
  "Quartz": {
    "DashboardAgent": {
      "MaxAccess": "Operate",
      "MaskedJobDataKeys": ["*password*", "*token*"]
    }
  }
}
```

The dashboard then receives `••••••` for them. An agent that accepts changes of job data sends the real values, and it does so by default. It stops with `MaxAccess` below `Administer`, with `ReadOnly`, or when `IsOperationAllowed` refuses every operation that writes job data. [Keep secrets out of job data](../operations/security.md#keep-secrets-out-of-job-data) says what is not hidden.

The dashboard hides buttons that `MaxAccess` refuses. The others answer with an error when pressed.

The agent does not pass on who is signed in. Set [roles](../operations/security.md) in the dashboard to tell its visitors apart.

### Allow new job types

The dashboard's pages do not create jobs, but a program that uses its client can. It sends the job type as a name, and with `Quartz.Jobs` installed, that name could be `NativeJob`, which starts any program. So the agent refuses every type until you allow some:

<!-- snippet: sample_dashboard_agent_job_types -->
```csharp
builder.AddQuartz(q => q.UseDashboardAgent(agent =>
    agent.IsJobTypeAllowed = name =>
        name.StartsWith("Acme.Jobs.", StringComparison.Ordinal)));
```
<!-- endSnippet -->

Check the beginning of the name, not the whole. One type can be written in several ways.

Existing jobs do not need this. You can run them, pause them and give them triggers.

## Options

All of these are in `UseDashboardAgent(agent => …)`. Code wins over configuration.

| Option | Default | What it does |
|---|---|---|
| `Endpoint` | required | The dashboard's address followed by `/agents` |
| `Token` | required, or a provider | The token the dashboard accepts |
| `AccessTokenProvider` | none | Gets a credential before each connection. Code only |
| `Target` | machine name | The name on the dashboard. No `/` or `+` |
| `MaskedJobDataKeys` | none | Job data keys whose values are [kept in the worker](#3-limit-what-the-dashboard-may-do) (4.11 and later) |
| `MaxConcurrentOperations` | 4 | How many requests run at once |
| `MaxPageSize` | 1000 | The most items in one list. `0` is no limit |
| `HeartbeatInterval` | 15 seconds | The dashboard's value replaces it on connection |
| `ConfigureConnection` | none | Proxy, client certificate and other settings of the connection. Code only |

A named scheduler reads `Quartz:Schedulers:{name}:DashboardAgent` if it exists, and `Quartz:DashboardAgent` otherwise. Each scheduler in a worker needs its own agent and target.

Behind a proxy:

<!-- snippet: sample_dashboard_agent_proxy -->
```csharp
builder.AddQuartz(q => q.UseDashboardAgent(agent =>
    agent.ConfigureConnection = connection =>
        connection.Proxy = new WebProxy("http://proxy.internal:3128")));
```
<!-- endSnippet -->

On the dashboard's side, in `AcceptAgents(agents => …)`:

| Option | Default | What it does |
|---|---|---|
| `Tokens.Primary`, `Tokens.Secondary` | none | The accepted tokens |
| `AuthorizationPolicy` | none | A policy for agents. With tokens as well, both apply |
| `HeartbeatInterval` | 15 seconds | How often agents report |
| `OfflineAfterMissedHeartbeats` | 3 | After how many missed reports the status is `Unknown` |
| `OperationTimeout` | 30 seconds | How long one request may take |
| `MaxMessageBytes` | 4 MiB | The largest answer |
| `ForgetAfter` | 1 hour | How long a disconnected agent stays in the list |
| `IsJobTypeAllowed` | all | Job types the dashboard sends on. The agent still decides |

## Change the token

1. Set `Tokens.Secondary` to the new token. The dashboard accepts both.
2. Give the new token to all agents.
3. Move it to `Tokens.Primary` and clear `Tokens.Secondary`.

## Use your own sign-in for agents

If your machines have identities, such as a managed identity, use those instead of a shared token:

<!-- snippet: sample_dashboard_agent_policy -->
```csharp
// The dashboard's Program.cs
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Agents", policy => policy.RequireRole("quartz-agent"));

builder.Services.AddQuartzDashboard(options =>
{
    options.AuthorizationPolicy = "SchedulerAdmins";
    options.AcceptAgents(agents => agents.AuthorizationPolicy = "Agents");
});
```
<!-- endSnippet -->

<!-- snippet: sample_dashboard_agent_credential -->
```csharp
// The worker's Program.cs
builder.AddQuartz(q => q.UseDashboardAgent(agent =>
    agent.AccessTokenProvider = cancellationToken =>
        credential.GetToken("api://quartz-dashboard/.default", cancellationToken)));
```
<!-- endSnippet -->

`credential` stands for your identity library.

## When an agent does not appear

| You see | Cause |
|---|---|
| `9301` in the worker's log | It cannot reach the dashboard. Check the address and that the proxy forwards WebSockets |
| `9302` in the worker's log | The dashboard refused it. Another running process may use the same `Target`. It tries again every 30 seconds |
| `9111` in the dashboard's log | The token is missing or wrong |
| Status `Unknown` | The connection is lost. *Last seen* says since when |
| Status `Shutdown` | The worker stopped normally |

`9304` in the worker's log means that it refused an operation. [Log events](../reference/log-events.md) lists the others.

## Limits

- **Run one instance of the dashboard.** An agent is known only to the instance it connected to.
- **The history is in memory**, unless the worker [keeps it in a database](../operations/history.md).
- **Live Logs has a gap** while the connection is down. The history does not.
- **Live Logs shows a paused or resumed group** only when the agent and the dashboard are both 4.11 or later.

The package works in [trimmed and native AOT](../configuration/native-aot.md) apps.

## Next

- [Dashboard as a container](host.md): a dashboard for agents, without code
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
- [Aspire hosting for the dashboard](../integrations/aspire/dashboard.md): connects agents for you in development
