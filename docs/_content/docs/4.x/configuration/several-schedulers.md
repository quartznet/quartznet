---
title: Several schedulers in one process
description: Give parts of an app their own job store, pool and settings, each under a name.
moved_from: [/packages/multiple-schedulers/]
---

Pass a name to `AddQuartz` to register a scheduler of its own. It has its own jobs, pool, store and listeners:

<!-- snippet: sample_configuration_several_schedulers_two -->
```csharp title="Program.cs"
builder.AddQuartz("notifications", q =>
{
    q.UseDefaultThreadPool(maxConcurrency: 5);

    q.ScheduleJob<SendNotifications>(trigger => trigger
        .WithIdentity("send-notifications")
        .WithSimpleSchedule(TimeSpan.FromSeconds(30)));
});

builder.AddQuartz("reports", q =>
{
    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
    });

    q.ScheduleJob<BuildReport>(trigger => trigger
        .WithIdentity("build-report")
        .WithCronSchedule("0 0 2 * * ?"));
});

// Starts and stops both
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

Most apps need one scheduler. A second one pays off when some jobs belong in memory and others in a database, or when slow jobs must never take the threads of urgent ones. To limit a few jobs only, [execution groups](../jobs/execution-groups.md) are simpler.

- Names must be unique. `Reports` and `reports` are the same name.
- The name is also the scheduler's `InstanceName`, so it identifies its jobs in the database.
- You can add one scheduler without a name. It is the one you get when you ask for plain `IScheduler`.

## Use one of them

Ask for the scheduler by its name:

<!-- snippet: sample_configuration_several_schedulers_inject -->
```csharp
public sealed class ReportRequests(
    [FromKeyedServices("reports")] IScheduler scheduler)
{
    public ValueTask RunNow(CancellationToken cancellationToken)
    {
        return scheduler.TriggerJob(
            new JobKey("build-report"),
            cancellationToken: cancellationToken);
    }
}
```
<!-- endSnippet -->

If the name is only known at run time, call `GetRequiredKeyedService<IScheduler>(name)` on the service provider. `ISchedulerRegistry.QuerySchedulers()` lists all of them, created or not.

:::caution[Before the app has started]
The injected scheduler is created at first use. Its methods are always safe, but `Status`, `Context`, `ListenerManager` and `SchedulerInstanceId` throw an `InvalidOperationException` until it exists. With the hosted service, that is once the app has started.
:::

## Configure them from a file

Each entry under `Schedulers` has the sections a single scheduler has, `Schedule` included:

```json title="appsettings.json"
{
  "Quartz": {
    "Schedulers": {
      "notifications": {
        "ThreadPool": { "MaxConcurrency": 5 }
      },
      "reports": {
        "ThreadPool": { "MaxConcurrency": 20 },
        "Scheduler": { "DefaultTimeZone": "Europe/Helsinki" }
      }
    }
  }
}
```

`builder.AddQuartz("reports", …)` finds its entry by the name. To register every entry of the file with one call:

<!-- snippet: sample_configuration_several_schedulers_configuration -->
```csharp
// One scheduler for each entry of Quartz:Schedulers
builder.AddQuartzSchedulers();
```
<!-- endSnippet -->

A file with `Schedulers` cannot also have `Scheduler`, `ThreadPool`, `Schedule` or another scheduler section directly under `Quartz`. The app fails to start. `builder.AddQuartz(…)` without a name also fails on such a file.

## Configure all of them

This applies to every scheduler of the app, registered before or after the call. Each gets its own instance of the listener:

<!-- snippet: sample_configuration_several_schedulers_all -->
```csharp
builder.Services.ConfigureAllQuartzSchedulers(q =>
    q.AddJobListener<LoggingJobListener>());
```
<!-- endSnippet -->

An option set here wins over the same option set on one scheduler.

## Start one differently

<!-- snippet: sample_configuration_several_schedulers_hosted -->
```csharp
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.AddQuartzHostedService("reports", options =>
    options.StartDelay = TimeSpan.FromMinutes(2));
```
<!-- endSnippet -->

## Next

- [A scheduler per tenant](../tenancy/schedulers.md): what is shared, and job classes that differ
- [Add tenants at run time](../tenancy/runtime.md): add, remove and restart schedulers
- [Limit concurrent jobs](../jobs/execution-groups.md)
- [Configure a scheduler](index.md)
