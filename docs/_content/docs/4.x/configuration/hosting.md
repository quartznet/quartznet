---
title: Run under a host
description: Start and stop a scheduler with a worker service or a web app.
moved_from: [/packages/aspnet-core-integration/, /packages/hosted-services-integration/]
---

`AddQuartzHostedService` starts your schedulers when the app has started, and shuts them down when it stops. It is part of the `Quartz` package and works the same in every kind of host:

::::tabs[Host]

:::tab[Worker]

<!-- snippet: sample_configuration_hosting_worker -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

:::

:::tab[Web app]

<!-- snippet: sample_configuration_hosting_web -->
```csharp title="Program.cs"
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

WebApplication app = builder.Build();
app.Run();
```
<!-- endSnippet -->

:::

::::

- One call covers every scheduler in the app. It can come before or after `AddQuartz`.
- Without any `AddQuartz`, the app fails to start.
- A plain console project needs the `Microsoft.Extensions.Hosting` package as well.
- `Quartz.AspNetCore` is only needed for the [HTTP API](../http-api/index.md).

## Options

| Option | Default | Effect |
|---|---|---|
| `WaitForJobsToComplete` | `false` | A shutdown waits for running jobs. Set it to `true` |
| `AwaitApplicationStarted` | `true` | Start after the app has started. `false`: start as part of the app's start |
| `StartDelay` | None | Wait this long before the start, at most about 49 days |
| `AutoStart` | `true` | `false`: your code calls `Start()` |
| `StartFailureBehavior` (4.10.1 and later) | `Ignore` | `StopHost`: stop the app when the scheduler fails to start |

Set these in code. They have no section in `appsettings.json`. To change them for one scheduler only, pass its name first: `AddQuartzHostedService("reports", options => …)`.

:::caution[A failed start does not stop the app]
By default, a scheduler that cannot start is logged as error `4038`, and the app runs on without it. Set `StartFailureBehavior` to `SchedulerStartFailureBehavior.StopHost` if the app is of no use without its jobs. [When a start fails or waits](../operations/startup.md) compares the choices.
:::

## Give jobs time to finish

The host waits 30 seconds for everything to stop. After that, the app ends even if a job is still running. Raise the limit above your longest job:

<!-- snippet: sample_configuration_hosting_shutdown_timeout -->
```csharp
builder.Services.Configure<HostOptions>(options =>
    options.ShutdownTimeout = TimeSpan.FromMinutes(2));
```
<!-- endSnippet -->

A shutdown does not ask running jobs to stop unless you set `ShutdownJobInterruption`. All schedulers of the app stop at the same time and share the limit. [Shutdown](../operations/shutdown.md) covers both, and the limits of containers and orchestrators.

## Start the scheduler yourself

Turn off the automatic start when something else must come first, such as a connection to a message bus:

<!-- snippet: sample_configuration_hosting_auto_start -->
```csharp
builder.AddQuartzHostedService(options =>
{
    options.AutoStart = false;
    options.WaitForJobsToComplete = true;
});
```
<!-- endSnippet -->

Then start it when you are ready:

<!-- snippet: sample_configuration_hosting_starter -->
```csharp
public sealed class SchedulerStarter(IScheduler scheduler)
{
    public ValueTask OnBusConnected(CancellationToken cancellationToken)
    {
        return scheduler.Start(cancellationToken);
    }
}
```
<!-- endSnippet -->

The scheduler is still created with the app, so the dashboard shows it, and the host still shuts it down. Until you start it, its health check reports *degraded*. To let a leader election decide, see [Run under an external leader](../operations/leader-election.md).

## Run code before the start or after the stop

Derive from [](api:Quartz.QuartzHostedService) and override `StartingAsync`, `StartedAsync`, `StoppingAsync` or `StoppedAsync`:

<!-- snippet: sample_configuration_hosting_lifecycle -->
```csharp title="WarmUpService.cs"
public sealed class WarmUpService(
    IHostApplicationLifetime lifetime,
    IServiceProvider services,
    IOptionsMonitor<QuartzHostedServiceOptions> options,
    IReportCache cache)
    : QuartzHostedService(lifetime, services, options)
{
    public override Task StartingAsync(CancellationToken cancellationToken)
    {
        return cache.Fill(cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_configuration_hosting_lifecycle_registration -->
```csharp title="Program.cs"
builder.AddQuartzHostedService<WarmUpService>(options =>
    options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

`StartedAsync` runs before a scheduler that waits for the app has started.

## Health checks

`builder.Services.AddHealthChecks().AddQuartz()` reports whether the scheduler runs and reaches its database. [Health checks and probes](../operations/health.md) covers its options.

## Read another configuration section

`builder.AddQuartz(…)` reads the section `Quartz`. For a section with another name, use the service collection:

<!-- snippet: sample_configuration_hosting_section -->
```csharp
IConfigurationSection section = builder.Configuration.GetSection("Scheduling");

builder.Services.AddQuartz(section, q => q.AddDeclaredJobs());
```
<!-- endSnippet -->

A string passed to `builder.AddQuartz("reports", …)` is the name of a scheduler, not of a section.

## Next

- [Configure a scheduler](index.md)
- [Shutdown](../operations/shutdown.md)
- [When a start fails or waits](../operations/startup.md)
- [Before you go live](../operations/index.md)
