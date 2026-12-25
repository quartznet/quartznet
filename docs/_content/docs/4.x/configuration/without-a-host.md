---
title: Run without a host
description: Build, start and dispose a scheduler in a console app, a tool or a test.
moved_from: [/tutorial/standalone-scheduler/]
---

`QuartzSchedulerBuilder` builds a scheduler where there is no host. If your app has a `HostApplicationBuilder` or a `WebApplicationBuilder`, use [`builder.AddQuartz(…)`](index.md) instead.

<!-- snippet: sample_configuration_without_a_host_program -->
```csharp title="Program.cs"
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q =>
    {
        q.UseDefaultThreadPool(maxConcurrency: 5);
        q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0 0 7 ? * MON-FRI"));
    })
    .Build();

IScheduler scheduler = await factory.GetScheduler();
await scheduler.Start();

Console.WriteLine("Press Enter to stop");
Console.ReadLine();

await scheduler.Shutdown(waitForJobsToComplete: true);
```
<!-- endSnippet -->

`Create` takes the same callback as `AddQuartz`. Everything in [Configure a scheduler](index.md) works here, database stores and clustering included.

## Who stops the scheduler

You do. Disposing the factory shuts the scheduler down, and then disposes the services it created.

- **Disposing does not wait for running jobs.** Call `Shutdown(waitForJobsToComplete: true)` first, as above.
- Prefer `await using`. `Dispose()` blocks the thread until the shutdown is done.
- After a shutdown, the factory cannot give you another scheduler. Build a new factory. To pause and go on, use `Standby()` and `Start()`.

If the scheduler lives as long as the process and nothing needs to be cleaned up, skip the factory:

<!-- snippet: sample_configuration_without_a_host_build_scheduler -->
```csharp
IScheduler scheduler = await QuartzSchedulerBuilder
    .Create(q => q.AddDeclaredJobs())
    .BuildScheduler();
```
<!-- endSnippet -->

## Register services and logging

The builder has a service container of its own. Register what your jobs need on `q.Services`:

<!-- snippet: sample_configuration_without_a_host_services -->
```csharp
QuartzSchedulerBuilder builder = QuartzSchedulerBuilder.Create(q =>
{
    q.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
    q.Services.AddLogging(logging => logging.AddConsole());

    q.AddDeclaredJobs();
});
```
<!-- endSnippet -->

Without a logging provider here, Quartz writes no logs. If you already have a logger factory, hand it over once instead, before you build the scheduler:

<!-- snippet: sample_configuration_without_a_host_log_provider -->
```csharp
LogProvider.SetLogProvider(loggerFactory);
```
<!-- endSnippet -->

`LogProvider` is in the namespace `Quartz.Diagnostics`.

## Read a configuration file

<!-- snippet: sample_configuration_without_a_host_configuration -->
```csharp
IConfiguration configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json")
    .AddEnvironmentVariables()
    .Build();

await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q => q.AddDeclaredJobs())
    .UseConfiguration(configuration.GetSection("Quartz"))
    .Build();
```
<!-- endSnippet -->

The section has the same form as [under a host](json.md), jobs and triggers included. If a setting is in both places, code wins, whatever the order of the calls. `UseProperties(…)` reads [flat `quartz.*` keys](../reference/property-keys.md).

## What differs from a host

| | With a host | Without |
|---|---|---|
| Start and stop | `AddQuartzHostedService` | You call `Start()` and `Shutdown()` |
| Schedulers | Several, each with a name | One for each builder |
| Scheduler name | The name given to `AddQuartz` | `ConfigureScheduler(options => options.InstanceName = "reports")` |
| Wrong options | Stop the app's start | Throw from `GetScheduler()` |
| Missing services of a job | Found at start in Development | Throw from `Build()` |
| Health checks, HTTP API, dashboard | Yes | No |

Two factories know nothing of each other, even in the same process. That makes them safe for tests that run in parallel.

## Next

- [Configure a scheduler](index.md)
- [Test jobs and schedules](../jobs/testing.md)
- [Control the clock](time-provider.md)
- [Use Quartz inside a library](../extend/libraries.md)
