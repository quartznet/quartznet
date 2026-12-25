---
title: MCP endpoint
description: Let an AI agent look into your schedulers and, if you allow it, act on them.
moved_from: [/packages/mcp/]
---

Ask your agent "Why did the nightly report not run?" and it can look at the trigger, the history and the error by itself. The endpoint speaks the Model Context Protocol (MCP) over HTTP (4.9 and later). It is read-only until you change that.

## Add it to a web app

```shell
dotnet add package Quartz.Mcp
dotnet add package Microsoft.AspNetCore.Authentication.JwtBearer
```

<!-- snippet: sample_mcp_page_setup -->
```csharp title="Program.cs"
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization();
builder.Services.AddQuartzMcp();

WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapQuartzMcp().RequireAuthorization();

app.Run();
```
<!-- endSnippet -->

The endpoint is `/quartz-mcp`. `MapQuartzMcp("/ops/mcp")` changes that. `AddJwtBearer()` stands for the sign-in of your app. Use a bearer token or an API key, never a cookie: a browser sends cookies by itself.

The app does not start when nothing says who may call the endpoint. `RequireAuthorization()` or one of the two policies below is enough.

If you run the [dashboard host](dashboard/host.md), you need no code. Set `Quartz:Dashboard:Mcp:Enabled` to `true`, and the agent reaches every scheduler the host shows.

## Connect an agent

For VS Code, add `.vscode/mcp.json`. It asks for the token once and keeps it out of the file:

```json
{
  "servers": {
    "quartz": {
      "type": "http",
      "url": "https://ops.example.com/quartz-mcp",
      "headers": { "Authorization": "Bearer ${input:quartz-token}" }
    }
  },
  "inputs": [
    {
      "id": "quartz-token",
      "type": "promptString",
      "description": "Quartz token",
      "password": true
    }
  ]
}
```

Other agents need the same: the address, the transport "Streamable HTTP" and the `Authorization` header. There is no stdio transport.

## What an agent can read

| Tool | Answers |
|---|---|
| `list_schedulers`, `get_scheduler` | The schedulers and their state |
| `list_cluster_nodes` | The nodes of a cluster |
| `list_jobs`, `get_job` | Jobs, with their triggers and last result |
| `list_jobs_needing_attention` | Failing or late jobs, and why (4.10 and later) |
| `list_triggers`, `get_trigger` | Triggers, their state and next fire times |
| `list_executing` | What runs now |
| `query_history`, `get_job_run_status` | Past runs and their errors |

A list has 50 rows, or up to 200 when the agent asks for more.

The agent never sees the values of job data, only their keys. Inputs, logs, metrics and the scheduler context stay hidden too.

:::caution[Job text can mislead an agent]
Descriptions, error messages and summaries come from whoever writes or runs a job. Such a text can contain instructions meant for the agent. The tools tell the agent to ignore them, but that is no guarantee. Give the agent only the role it needs.
:::

## Allow changes

Turn off `ReadOnly` and give each caller a role. It is the same policy as for the dashboard and the HTTP API:

<!-- snippet: sample_mcp_page_changes -->
```csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("QuartzOperators", policy => policy
        .RequireAuthenticatedUser()
        .RequireSchedulerRoles(roles =>
        {
            roles.Viewers.Add("ops-viewer");
            roles.Operators.Add("ops-operator");
            roles.Administrators.Add("ops-admin");
        }));

builder.Services.AddQuartzMcp(options =>
{
    options.ReadOnly = false;
    options.OperationAuthorizationPolicy = "QuartzOperators";
});
```
<!-- endSnippet -->

| Tool | Role |
|---|---|
| `pause_trigger`, `pause_job`, `resume_trigger`, `resume_job` | Operate |
| `trigger_job`, `interrupt`, `reset_trigger_from_error` | Operate |
| `reschedule`, `unschedule` | Administer |

- An agent sees only the tools its caller may use.
- A pause needs a reason of 3 to 250 characters. Quartz records the user as "alice via MCP".
- `trigger_job` cannot send job data.
- `reschedule` takes a cron expression and a time zone.

An agent cannot add or delete jobs, start or stop a scheduler, pause everything, backfill, or change calendars and limits. Use the [dashboard](dashboard/index.md) or the [HTTP API](http-api/index.md) for these.

[Secure the dashboard, HTTP API and MCP](operations/security.md) shows how to change the role of an operation, limit callers to some schedulers and audit every change.

### Changes that need a yes

`reschedule` and `unschedule` change nothing at first. They answer a preview with the old and new schedule, and a `confirmationToken`. The agent should show you the preview, and call again with the token when you agree.

The token works once, for five minutes, for the same caller and the same change. It fails if somebody changed the trigger in between. A caller without a name or an id in the token of your app cannot use these two tools.

:::caution[The agent can confirm by itself]
Quartz cannot know whether a person said yes. Let your agent ask you before it calls these tools, or do not give it the Administer role.
:::

## Options

| Option | Default | What it does |
|---|---|---|
| `ReadOnly` | `true` | Offers only the tools that read. `false` needs `OperationAuthorizationPolicy` |
| `OperationAuthorizationPolicy` | none | Policy asked for each operation, with the role it needs |
| `SchedulerAuthorizationPolicy` | none | Policy asked for each scheduler |
| `MaxChangesPerMinute` | `20` | Changes per caller and minute. `0` means no limit |
| `ConfirmationLifetime` | 5 minutes | How long a token works, from 30 seconds to 30 minutes |
| `AllowedOrigins` | empty | Web pages that may call. Every other page gets `403` |

In the dashboard host, `Quartz:Dashboard:Mcp:ReadOnly` turns changes on.

`MaxChangesPerMinute` does not count reads. To limit those, use the rate limiter of ASP.NET Core.

## Several instances of the app

Share the Data Protection keys. Otherwise one instance refuses the confirmation tokens of another:

<!-- snippet: sample_mcp_page_key_ring -->
```csharp
builder.Services.AddDataProtection()
    .SetApplicationName("ops-scheduler")
    .PersistKeysToFileSystem(new DirectoryInfo("/var/lib/ops-scheduler/keys"));
```
<!-- endSnippet -->

`MaxChangesPerMinute` counts on each instance alone.

## Your own MCP tools

`MapQuartzMcp` throws when the app has other MCP tools in the same container. Serve those from another app.

## Errors

A failed call has `isError: true` and a `code`:

| Code | Meaning |
|---|---|
| `invalid_arguments` | An argument is missing, unknown or out of range |
| `read_only` | The endpoint does not allow changes |
| `forbidden` | The caller lacks the role that the message names |
| `not_found` | No such scheduler, job or trigger |
| `rate_limited` | Too many changes. `retryAfterSeconds` says how long to wait |
| `confirmation_refused` | The token is old, used or for another change |
| `target_fault` | The other process did not answer. With `mayHaveApplied: true`, read before you try again |
| `not_served` | This scheduler has no such data, for example no history |
| `scheduler_error` | The scheduler refused the call |

Every change is logged with the user, the tool and the key as event `9500`, and a refused one as `9501`. If the app has the dashboard, both are in its action log too.

## Next

- [Secure the dashboard, HTTP API and MCP](operations/security.md)
- [Job health](operations/job-health.md): define what "needs attention" means
- [Set up the dashboard](dashboard/index.md)
