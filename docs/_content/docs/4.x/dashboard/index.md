---
title: Set up the dashboard
description: Add the Quartz.NET dashboard to an ASP.NET Core app and decide who may open it.
moved_from: [/packages/dashboard/]
liquid: true
---

The dashboard shows and controls the schedulers of your app in a browser: jobs, triggers, runs, failures and what comes next.

{% screenshot "overview", alt: "The Overview: an overdue trigger and a failing job under Needs attention, a chart of the runs of the last 24 hours, and the number of jobs, triggers and nodes.", height: 1100 %}

## 1. Add the package

```shell
dotnet add package Quartz.Dashboard
```

If your project has no `.razor` files, such as an API project, add this to the project file too:

```xml title="Acme.Api.csproj" nocheck
<PropertyGroup>
  <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
</PropertyGroup>
```

## 2. Add it to your app

<!-- snippet: sample_dashboard_index_setup -->
```csharp title="Program.cs"
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

// Your app's own sign-in goes here: a cookie, OpenID Connect, Windows
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie();

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("SchedulerAdmins", policy => policy.RequireRole("scheduler-admin"));

builder.Services.AddQuartzDashboard(options =>
    options.AuthorizationPolicy = "SchedulerAdmins");

WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets(); // the dashboard's styles and scripts
app.MapQuartzDashboard();

app.Run();
```
<!-- endSnippet -->

Replace the cookie with the sign-in your app already has. Quartz checks what a visitor may do, but does not sign anyone in.

Run the app, sign in and open `/quartz`.

## 3. Decide who may do what

:::danger[Treat access to the dashboard like a shell on the server]
A visitor can run, change and delete jobs, read job data and exception messages, and shut the scheduler down.
:::

| Setting | Decides |
|---|---|
| `AuthorizationPolicy` | Who may open the dashboard |
| `OperationAuthorizationPolicy` | What each visitor may do: view, operate or administer (4.8 and later) |
| `SchedulerAuthorizationPolicy` | Which schedulers each visitor sees |
| `ReadOnly` | Whether anyone may change anything |

Without the last three, everyone who gets in may do everything. [Secure the dashboard, HTTP API and MCP](../operations/security.md) shows the roles, the policies and how to audit every change.

### When the app refuses to start

A dashboard that nothing protects stops the app at startup. Do one of these:

- Set `AuthorizationPolicy`, as above. It covers the pages, their connection and their files.
- Call `app.MapQuartzDashboard().RequireAuthorization()`.
- Set a `FallbackPolicy` for the whole app.
- Allow everyone, on a machine only you can reach. Leave `AuthorizationPolicy` unset then:

<!-- snippet: sample_dashboard_index_anonymous -->
```csharp
app.MapQuartzDashboard().AllowAnonymous();
```
<!-- endSnippet -->

### Before production

- **Do not put secrets in job data.** The pages show it as plain text, unless its key matches `MaskedJobDataKeys`, such as `*password*` (4.11 and later). `*` stands for any text, case is ignored and the list is empty by default. Nobody sees a masked value and no button reveals it, but exception messages and log lines are not masked. See [Secure the dashboard, HTTP API and MCP](../operations/security.md).
- **Forbid framing.** Quartz sends no security headers. Add `Content-Security-Policy: frame-ancestors 'none'`, so that another site cannot trick an operator into clicking.
- **Forward WebSockets** through your reverse proxy. Use sticky sessions when the app runs on several servers.
- **Allow static files for everyone** when you use a `FallbackPolicy` and have a public sign-in page: `app.MapStaticAssets().AllowAnonymous()`.

:::caution[Anonymous access on .NET 11]
When the app also has a `FallbackPolicy`, an open page of a dashboard mapped with `AllowAnonymous()` does not come back after a lost connection. The visitor has to load it again. ASP.NET Core [has a bug](https://github.com/dotnet/aspnetcore/issues/69624) that applies the fallback to the connection. To avoid it, use an app without a `FallbackPolicy`.
:::

## Where your schedulers run

The dashboard finds every scheduler in its own app by itself, named ones included. It can also show others:

| Your schedulers | Use |
|---|---|
| In this app | Nothing more |
| In a database that several servers share | [Attach to the database](database.md) |
| In other apps the dashboard can call | [Their HTTP API](remote.md) |
| Behind a firewall or in another network | [The agent](agent.md) |
| Anywhere, and you want no web app of your own | [The dashboard as a container](host.md) |

A cluster shows as one scheduler: jobs, triggers and running jobs are those of all nodes.

## Options

Set these in `AddQuartzDashboard(options => …)`:

| Option | Default | What it does |
|---|---|---|
| `DashboardPath` | `/quartz` | The address of the dashboard |
| `ApplicationPath`, `ApplicationName` | none | A link back to your app, and its name in tab titles. See [Put it in your application](embed.md) (4.10 and later) |
| `AuthorizationPolicy`, `OperationAuthorizationPolicy`, `SchedulerAuthorizationPolicy` | none | See [above](#3-decide-who-may-do-what) |
| `ReadOnly` | `false` | Hides and refuses every change made in the dashboard. The HTTP API has its own setting |
| `IsJobTypeAllowed` | every type | Which job types a call through the dashboard's client may name |
| `MaskedJobDataKeys` | empty | Job data keys whose values the pages hide. See [Before production](#before-production) (4.11 and later) |
| `HistoryRetention` | 24 hours | How long the in-memory history keeps a run. For a database, see [Attach to a database](database.md#how-far-back-the-history-goes) |
| `HistoryMaxEntriesPerScheduler` | 2000 | How many runs it keeps |
| `ClusterDetectionInterval` | 1 minute | How often it looks for [targets of the same cluster](remote.md#nodes-of-a-cluster). `null` turns it off |

The two history options replace those of [`AddQuartzExecutionHistory`](../operations/history.md) when you change them from their defaults.

`AttachStore` and `AcceptAgents` are methods on the same options.

## Change the address

<!-- snippet: sample_dashboard_index_path -->
```csharp
app.MapQuartzDashboard("/admin/scheduler");
```
<!-- endSnippet -->

Pages, files and the connection all move with it. The path must start with `/` and cannot contain route parameters.

Behind a reverse proxy, it depends on what the proxy does with the prefix `/my-api`:

| The proxy | Do this |
|---|---|
| Forwards the full path | Set `DashboardPath` to `/my-api/quartz` |
| Removes the prefix and sends `X-Forwarded-Prefix` | Keep the default path and use the forwarded headers below |
| Removes the prefix and says nothing | Set `context.Request.PathBase = "/my-api"` in a middleware, then call `UseRouting()` |

<!-- snippet: sample_dashboard_index_forwarded_prefix -->
```csharp
// Before static files and routing
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedPrefix
});
app.UseRouting();
```
<!-- endSnippet -->

ASP.NET Core ignores the header unless the proxy is on the same machine or listed in `KnownProxies` or `KnownIPNetworks`. If you call `app.UsePathBase(…)`, call `app.UseRouting()` right after it, or every page returns 404.

The proxy must forward WebSockets for `{DashboardPath}/_blazor`, or for `/_blazor` when you keep the default path.

## When pages have no styles or do not respond

Open the browser's network tab and look at `blazor.web.js`:

| It returns | Fix |
|---|---|
| 404 | Call `app.MapStaticAssets()`, and set `RequiresAspNetWebAssets` as in step 1 |
| 200 with 0 bytes | You run an unpublished build outside `Development`. Set `ASPNETCORE_ENVIRONMENT=Development`, or run the published app |
| 200 with content | The WebSocket connection fails. Check the proxy |

## Next

- [Dashboard pages](pages.md): what is where
- [Find out what is wrong](triage.md)
- [Execution history](../operations/history.md): keep it in the database, so it survives a restart
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
