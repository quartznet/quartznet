---
title: Aspire
description: Give a scheduler its database, health check and telemetry from an Aspire AppHost.
moved_from: [/packages/aspire/, /how-tos/aspire/]
---

One call connects a scheduler to a database from your [Aspire](https://aspire.dev/) AppHost, and to the Aspire dashboard. In the worker, add the packages:

```shell
dotnet add package Quartz.Aspire
dotnet add package Aspire.Npgsql
```

<!-- Not a compiled sample: `AddServiceDefaults` comes from the generated ServiceDefaults project and
     `AddNpgsqlDataSource` from `Aspire.Npgsql`, neither of which the samples project references. -->

```csharp title="Orders.Worker/Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.AddNpgsqlDataSource("quartz"); // before AddQuartzPersistentStore

builder.AddQuartzPersistentStore("quartz");
builder.AddQuartz(q => q.ScheduleJob<SendInvoices>(trigger => trigger
    .WithIdentity("send-invoices")
    .WithCronSchedule("0 0 6 * * ?")));
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```

`AddQuartzPersistentStore` does all of this:

- It stores jobs in the database called `quartz`, and finds out which kind of database it is.
- It takes connections from the data source, if you registered one *before* it.
- It creates the tables during development.
- It adds a [health check](#health) for each scheduler.
- It adds the [metrics and traces](../../operations/telemetry.md) of Quartz to OpenTelemetry.

[Aspire client settings](settings.md) shows how to change each of these.

## The AppHost

<!-- Not a compiled sample: `Aspire.Hosting.PostgreSQL` and `Aspire.Hosting.Dotnet` are AppHost packages,
     which the samples project does not reference. src/Quartz.Examples.Aspire.AppHost compiles the same calls. -->

```csharp title="AppHost/Program.cs"
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<PostgresDatabaseResource> quartzDb = builder.AddPostgres("postgres")
    .WithDataVolume()
    .WithLifetime(ContainerLifetime.Persistent)
    .AddDatabase("quartz");

builder.AddDotnetProject("orders", "../Orders.Worker/Orders.Worker.csproj")
    .WithReference(quartzDb)
    .WaitFor(quartzDb);

builder.Build().Run();
```

- **The name must match.** `quartz` in `AddDatabase` is the name that the worker asks for.
- **Keep the data.** Without `WithDataVolume` and `WithLifetime`, you start with an empty database each time. If the worker never starts on the second run, the password of the kept database has changed: pass a fixed one, `AddPostgres("postgres", password: …)`.
- **On Aspire 13**, write `AddProject<Projects.Orders_Worker>("orders")` instead of `AddDotnetProject`, which needs Aspire 17.

`Quartz.Aspire` works with any version of Aspire, and also without an AppHost: it only reads `ConnectionStrings:quartz` from your configuration. Reference the driver yourself then, such as `Npgsql`.

The repository has a [working example](https://github.com/quartznet/quartznet/tree/main/src/Quartz.Examples.Aspire.AppHost).

## Create the tables in production {#tables}

When the environment is `Development`, the store creates its tables. Anywhere else, it only checks them. Create them with the [script for your database](../../stores/database.md) before the worker starts.

A small project that runs the script and ends fits Aspire best. Let the worker wait for it:

<!-- Not a compiled sample: AppHost calls, from `Aspire.Hosting` and `Aspire.Hosting.Dotnet`, which the
     samples project does not reference. -->

```csharp title="AppHost/Program.cs"
IResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource> migrations =
    builder.AddDotnetProject("migrations", "../Orders.Migrations/Orders.Migrations.csproj")
        .WithReference(quartzDb)
        .WaitFor(quartzDb);

builder.AddDotnetProject("orders", "../Orders.Worker/Orders.Worker.csproj")
    .WithReference(quartzDb)
    .WaitForCompletion(migrations);
```

`WaitFor(quartzDb)` alone is not enough: it waits for the server, not for the tables. Do not create them with `WithCreationScript`, which runs against another database and only logs its errors. `WithInitFiles` runs only once, when the data volume is new.

## Show health in the dashboard {#health}

The check needs an HTTP endpoint, which a worker project does not have. Change its SDK to `Microsoft.NET.Sdk.Web` and map one:

<!-- snippet: sample_integrations_aspire_web_worker -->
```csharp title="Program.cs"
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartzPersistentStore("quartz");
builder.AddQuartz();
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

WebApplication app = builder.Build();
app.MapHealthChecks("/health");
app.Run();
```
<!-- endSnippet -->

Then tell the AppHost where it is:

<!-- Not a compiled sample: `WithHttpHealthCheck` is an `Aspire.Hosting` method. -->

```csharp title="AppHost/Program.cs"
builder.AddDotnetProject("orders", "../Orders.Worker/Orders.Worker.csproj")
    .WithReference(quartzDb)
    .WaitFor(quartzDb)
    .WithHttpHealthCheck("/health");
```

`WithHttpHealthCheck` fails if the project has no HTTP endpoint. Give it a launch profile with a URL, or call `WithHttpEndpoint()`.

In a project that calls `MapDefaultEndpoints()`, `/health` is there already, but only during development. When deployed, map it yourself.

| Scheduler | `/health` answers |
|---|---|
| Runs, and its database answers | 200 |
| In standby, or waiting for your `Start()` | 200, with the text `Degraded` |
| Its database fails, it never started, or it has shut down | 503 |

The dashboard therefore shows a scheduler in standby as running. To see the difference, answer 503 for `Degraded` too:

<!-- snippet: sample_integrations_aspire_standby -->
```csharp
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    }
});
```
<!-- endSnippet -->

`/alive` does not include the check, because a scheduler in standby should not be restarted. [Health checks and probes](../../operations/health.md) has the other options.

## See jobs and logs {#dashboard}

Each run appears as a trace, `Quartz.Job.Execute`, and the meter `Quartz` counts runs, failures and misfires. Job logs carry the name of the scheduler. Nothing has to be set up.

The Aspire dashboard keeps all of this only while it runs. To pause, start and inspect the schedule itself, [add the Quartz dashboard](dashboard.md).

:::caution[Do not add an exporter]
The service defaults call `UseOtlpExporter()`. A second call, or `AddOtlpExporter()` next to it, throws a `NotSupportedException`.
:::

## Run several replicas {#replicas}

`WithReplicas(2)` starts two workers, but they are not a cluster yet. Turn clustering on, or they disturb each other's jobs:

<!-- snippet: sample_integrations_aspire_settings -->
```csharp
builder.AddQuartzPersistentStore("quartz", settings =>
{
    settings.Provider = DataSourceOptions.Providers.Npgsql;
    settings.Clustered = true;
});
```
<!-- endSnippet -->

Each worker then gets an instance id of its own. See [Clustering](../../operations/clustering.md).

## Next

- [Aspire client settings](settings.md)
- [Aspire hosting for the dashboard](dashboard.md)
- [Set up a database store](../../stores/database.md)
