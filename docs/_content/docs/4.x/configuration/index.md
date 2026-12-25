---
title: Configure a scheduler
description: Choose the name, the pool size, the job store and the jobs of a scheduler in one call.
moved_from: [/tutorial/configuration-resource-usage-and-scheduler-factory/, /packages/microsoft-di-integration/]
---

`builder.AddQuartz(…)` registers a scheduler, and `builder.AddQuartzHostedService(…)` starts and stops it with your app. Everything else is a setting inside the first call:

<!-- snippet: sample_configuration_index_program -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options => options.InstanceName = "Digest");
    q.UseDefaultThreadPool(maxConcurrency: 20);

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseClustering();
        store.UseExecutionHistory();
    });

    q.ScheduleJob<SendDigest>(trigger => trigger
        .WithIdentity("send-digest")
        .WithCronSchedule("0 0 7 ? * MON-FRI"));
});

builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

All settings are optional. `builder.AddQuartz()` alone gives you a scheduler that keeps jobs in memory and runs ten at once.

## What you can set

| To choose | Call | Default |
|---|---|---|
| Name, node id, batching, time zone | `ConfigureScheduler(…)` | `QuartzScheduler` |
| How many jobs run at once | `UseDefaultThreadPool(20)` | 10 |
| Where jobs are kept | `UsePersistentStore(…)` or `UseInMemoryStore(…)`, see [job stores](../stores/index.md) | In memory |
| Jobs and triggers | `AddDeclaredJobs()`, `ScheduleJob(…)`, `AddJob(…)`, `AddTrigger(…)`, see [three ways](../jobs/recurring.md) | None |
| Days without runs | `AddCalendar(…)`, see [calendars](../triggers/calendars.md) | None |
| Retries for all jobs | `UseDefaultRetryPolicy(…)`, see [retries](../jobs/retries.md) | No retry |
| A time limit for all jobs | `AddJobTimeout(…)`, see [timeouts](../jobs/timeouts.md) | No limit |
| Limits for groups of jobs | `UseExecutionLimits(…)`, see [limits](../jobs/execution-groups.md) | No limit |
| Code around each run | `AddJobMiddleware<T>()`, see [middleware](../jobs/middleware.md) | None |
| Code that hears of events | `AddJobListener<T>()` and others, see [listeners](../jobs/listeners.md) | None |
| Plugins | `AddPlugin<T>()`, see [plugins](../integrations/plugins.md) | None |

[Configuration options](../reference/configuration/index.md) lists every option with its default. [Extension points](../extend/index.md) lists the parts you can replace.

:::caution[Name every job and trigger]
Without `WithIdentity`, each start stores another copy of a job or trigger in the database, and every copy of a trigger fires. Quartz logs warning `4030` for each one. [What a restart changes](restarts.md) explains how names are used.
:::

## Code or appsettings.json

An option has the same name in both places. `builder.AddQuartz(…)` reads the `Quartz` section by itself:

```json title="appsettings.json"
{
  "Quartz": {
    "ThreadPool": { "MaxConcurrency": 20 }
  }
}
```

If a setting is in both, **code wins**. So leave out of the code what you want to change per environment. [Configure from appsettings.json](json.md) has the details.

Options are checked when the app starts. A wrong value stops the start, and the message names the option.

## Use your own options

The callback runs before the service container exists. Where a value comes from a service or from your own options, use the overload that receives the service provider:

<!-- snippet: sample_configuration_index_from_services -->
```csharp
builder.Services.AddOptions<DigestOptions>()
    .BindConfiguration("Digest")
    .ValidateOnStart();

builder.AddQuartz(q => q.ScheduleJob<SendDigest>((services, trigger) =>
{
    DigestOptions digest = services
        .GetRequiredService<IOptions<DigestOptions>>().Value;

    trigger
        .WithIdentity("send-digest")
        .WithCronSchedule(digest.Cron);
}));
```
<!-- endSnippet -->

These methods have such an overload: `AddJob`, `AddTrigger`, `ScheduleJob`, `AddCalendar`, `AddPlugin`, `AddJobListener`, `AddTriggerListener`, `AddSchedulerListener`, `AddJobMiddleware`, `UseExecutionLimits`, `AddJobTimeout` and `UseJobStore`.

For any other option, configure its options class:

<!-- snippet: sample_configuration_index_options_from_service -->
```csharp
builder.Services.AddOptions<AdoJobStoreOptions>()
    .Configure<ITablePrefixSource>((options, source) =>
        options.TablePrefix = source.TablePrefix);
```
<!-- endSnippet -->

For a [named scheduler](several-schedulers.md), pass its name: `AddOptions<AdoJobStoreOptions>("reports")`.

## How jobs get their services

- Each run gets a new dependency injection scope and a new job object. A job can take scoped services such as a `DbContext`.
- `AddJob`, `ScheduleJob` and `AddDeclaredJobs` register the job class as a scoped service. If you registered it yourself before, your registration stays. A singleton serves all runs with one object: it must be thread-safe and cannot take scoped services.
- Give a job one public constructor.
- In the Development environment, a missing dependency stops the app at start and names the job. For a job that only a [schedule file](schedule-files.md) names, it shows at the first run instead: the trigger goes to the `ERROR` state.

:::caution[Do not inject the scheduler into a job]
A job class registered with Quartz cannot take `IScheduler`, `ISchedulerFactory`, `IJobStore` or Quartz's own options in its constructor. The app does not start. Use `context.Scheduler`, which is always the scheduler that runs the job.
:::

To prepare the scope of a run, for example with the tenant the job belongs to:

<!-- snippet: sample_configuration_index_job_scope -->
```csharp
builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
    scope.ServiceProvider.GetRequiredService<CurrentTenant>().Name =
        bundle.JobDetail.Key.Group));
```
<!-- endSnippet -->

## Without IHostApplicationBuilder

`services.AddQuartz(…)` and `services.AddQuartzHostedService(…)` do the same for code that has only an `IServiceCollection`. They do not find your configuration, so pass it: `services.AddQuartz(configuration.GetSection("Quartz"), q => …)`.

## Next

- [Run under a host](hosting.md): start, stop and shutdown
- [Configure from appsettings.json](json.md)
- [What a restart changes](restarts.md)
- [Several schedulers in one process](several-schedulers.md)
- [Set up a database store](../stores/database.md)
- [Run without a host](without-a-host.md): console apps and tests
