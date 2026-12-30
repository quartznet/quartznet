---
title: Set up the HTTP API
description: Read and control your schedulers from scripts, other services and other languages over HTTP.
moved_from: [/packages/http-api/]
---

One set of endpoints serves every scheduler in your app. A request names the scheduler it is for.

## Add it to a web app

```shell
dotnet add package Quartz.AspNetCore
dotnet add package Microsoft.AspNetCore.Authentication.JwtBearer
```

<!-- snippet: sample_http_api_setup -->
```csharp title="Program.cs"
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization();
builder.Services.AddQuartzHttpApi();

WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapQuartzHttpApi().RequireAuthorization();

app.Run();
```
<!-- endSnippet -->

Quartz checks what a caller may do, but not who they are. `AddJwtBearer()` stands for the sign-in of your app: any ASP.NET Core authentication scheme works.

:::danger[Never open this API to everyone]
A caller can delete every job, and can schedule any job type the app can load. If [`NativeJob`](../integrations/quartz-jobs.md) is among them, that means running any program on your server.
:::

## Try it

In development, `dotnet user-jwts` makes a token that `AddJwtBearer()` accepts. Use the address your app prints when it starts:

```shell
TOKEN=$(dotnet user-jwts create --role ops-admin --output token)

curl -H "Authorization: Bearer $TOKEN" http://localhost:5000/quartz-api/schedulers
```

```json
[
  {
    "name": "QuartzScheduler",
    "schedulerInstanceId": "NON_CLUSTERED",
    "status": "Running",
    "origin": "Container",
    "target": null,
    "members": [],
    "lastSeenUtc": null
  }
]
```

Use the `name` in all other paths. This runs a job now:

```shell
curl -X POST -H "Authorization: Bearer $TOKEN" \
  http://localhost:5000/quartz-api/schedulers/QuartzScheduler/jobs/reports/nightly-report/trigger
```

The endpoints also appear in the OpenAPI document of your app, if it generates one.

## If the app does not start

The app stops with "The Quartz HTTP API is mapped with no authorization" when nothing says who may call it. Add one of these:

| Add | Who may call |
|---|---|
| `MapQuartzHttpApi().RequireAuthorization()` | Every signed-in caller, or those a policy you name allows |
| `OperationAuthorizationPolicy` | Each caller by role, as below |
| `SchedulerAuthorizationPolicy` | Each caller, on the schedulers you allow |
| `MapQuartzHttpApi().AllowAnonymous()` | Everyone. Only for a closed test environment |

A fallback policy of your app counts too. If you map the API in a `MapGroup` or in `UseEndpoints`, the check comes just after the start, and requests can get in for a moment.

:::caution[Map it on the app, not in an anonymous group]
`AllowAnonymous()` on a `MapGroup` opens everything in the group, even an API that says `RequireAuthorization()`. The start-up check cannot tell that this was a mistake.
:::

## Limit what callers may do

`RequireAuthorization()` alone trusts every signed-in caller with everything. Give each caller a role instead (4.8 and later), and allow only your own job types:

<!-- snippet: sample_http_api_setup_roles -->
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

builder.Services.AddQuartzHttpApi(options =>
{
    options.OperationAuthorizationPolicy = "QuartzOperators";
    options.IsJobTypeAllowed = jobType =>
        jobType.StartsWith("Acme.Jobs.", StringComparison.Ordinal);
});
```
<!-- endSnippet -->

- Viewers read. Operators also pause, resume, run and interrupt. Administrators do everything else.
- `IsJobTypeAllowed` receives the type name as the caller wrote it. Compare the start of the name, because one type can be written with or without its assembly version.
- [Jobs without a class](../jobs/delegates.md) have the type `Quartz.Impl.DelegateJob, Quartz`. Allow it if callers send such a job back.

[Secure the dashboard, HTTP API and MCP](../operations/security.md) lists the operations of each role, and shows how to limit callers to some schedulers and how to audit changes.

For a process that only feeds a monitoring tool, turn off every change:

<!-- snippet: sample_http_api_setup_read_only -->
```csharp
builder.Services.AddQuartzHttpApi(options => options.ReadOnly = true);
```
<!-- endSnippet -->

## Options

| Option | Default | What it does |
|---|---|---|
| `ApiPath` | `/quartz-api` | Base path. `MapQuartzHttpApi("/ops/api")` wins over it |
| `ReadOnly` | `false` | Answers `403` to every change |
| `OperationAuthorizationPolicy` | none | Policy asked for each operation, with the role it needs |
| `SchedulerAuthorizationPolicy` | none | Policy asked for each scheduler. It also filters the list of schedulers |
| `IsJobTypeAllowed` | all | Which job types a request may name. Others get `403` |
| `MaskedJobDataKeys` | none | Job data keys whose values [only administrators get](../operations/security.md#keep-secrets-out-of-job-data) (4.11 and later), as `*password*` |
| `AllowedOrigins` | not checked | Web pages that may call the API (4.9 and later), as `https://ops.example.com` |
| `MaxPageSize` | `1000` | Most items in one [page](conventions.md#paging). `0` means no limit |
| `EventStreamHeartbeatInterval` | 15 seconds | Longest silence on the [event stream](events.md) |
| `IncludeStackTraceInProblemDetails` | `false` | Adds stack traces and internal error messages to answers. For development only |

The options hold for the whole process, not for one scheduler. So do serializers of your own trigger and calendar types: [register them in the container](../stores/serialization.md#custom-calendars-and-triggers), because the API does not see those of a single scheduler.

:::caution[Do not sign callers in with a cookie]
A browser sends cookies by itself, so any page an operator visits could shut your scheduler down. Use a bearer token or an API key in a header. If you must use a cookie, list your own pages in `AllowedOrigins`.
:::

Quartz does not limit the rate of requests. Use the rate limiter of ASP.NET Core for that.

## Next

- [Routes](routes.md): every endpoint
- [Names, paging and errors](conventions.md): what requests and answers have in common
- [Change jobs and triggers](jobs-and-triggers.md): schedule, pause, reschedule
- [.NET client](client.md): the same API as an `IScheduler`
- [Set up the dashboard](../dashboard/index.md): the same control in a browser
