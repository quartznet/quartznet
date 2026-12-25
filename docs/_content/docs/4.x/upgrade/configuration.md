---
title: Configuration and hosting
description: How the code and settings that build a scheduler change from 3.x to 4.x.
---

The dependency injection container builds the scheduler now, and every setting is a typed option. Your `quartz.*` keys keep working. The code that builds a scheduler usually has to change.

In a host, this is the whole setup:

<!-- snippet: sample_upgrade_configuration_host -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
    .WithIdentity("send-digest")
    .WithCronSchedule("0 0 6 * * ?")));
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

It reads the section `Quartz` of `appsettings.json` by itself. The old calls on `IServiceCollection` are still there, for a section with another name. [Hosting](../configuration/hosting.md) has the options.

| You use | Read |
|---|---|
| `new StdSchedulerFactory(…)` or `SchedulerBuilder` | [Without a host](#without-a-host) |
| `services.AddQuartz(q => …)` | [The AddQuartz callback](#the-addquartz-callback) |
| `quartz.*` keys in a file | [Settings and keys](#settings-and-keys) |
| A database | [The database store](#the-database-store) |
| `Configure<QuartzOptions>(…)` | [QuartzOptions](#quartzoptions) |
| `AddQuartzHostedService` or `AddQuartzServer` | [The hosted service](#the-hosted-service) |

## Without a host

`QuartzSchedulerBuilder` replaces three classes. Its callback takes the same calls as `AddQuartz`:

<!-- snippet: sample_upgrade_configuration_without_host -->
```csharp
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q => q
        .UseDefaultThreadPool(20)
        .ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0 0 6 * * ?")))
    .Build();

IScheduler scheduler = await factory.GetScheduler();
await scheduler.Start();
```
<!-- endSnippet -->

| 3.x | 4.x |
|---|---|
| `new StdSchedulerFactory(properties)` | `QuartzSchedulerBuilder.Create().UseProperties(properties)` |
| `new StdSchedulerFactory()`, `GetDefaultScheduler()` | `QuartzSchedulerBuilder.Create()`. Keep the scheduler in a field: there is no global one |
| `SchedulerBuilder.Create()…` | `QuartzSchedulerBuilder.Create(q => …)` |
| `DirectSchedulerFactory` | The same, with `UseThreadPool(…)` and `UseJobStore(…)` for parts you built |
| `UseZeroSizeThreadPool()` | `UseThreadPool<ZeroSizeThreadPool>()`, see [Schedule only](../configuration/schedule-only.md) |
| `UseDedicatedThreadPool()` | `UseDefaultThreadPool(…)` |
| `UseMicrosoftDependencyInjectionJobFactory()` | Leave it out. It is the default |
| A subclass that allows keys of your own | `quartz.checkConfiguration = false` |

`Build()` returns a factory that you dispose with `await using`. That shuts the scheduler down. See [Without a host](../configuration/without-a-host.md).

:::caution[Two sources of settings are gone]
4.x reads neither a `quartz.config` file nor `quartz.*` environment variables. `new StdSchedulerFactory()` read both. Put the settings in `appsettings.json`, or load them with `IConfiguration` and pass them to `UseConfiguration`. If you set nothing on 3.x, read [the defaults that changed](behavior.md#defaults-that-changed).
:::

## The AddQuartz callback

The type of `q` is `IQuartzBuilder`. On 3.x it was `IServiceCollectionQuartzConfigurator`. Settings moved from properties to `ConfigureScheduler`:

```diff lang=csharp
  services.AddQuartz(q =>
  {
-     q.SchedulerName = "orders";
-     q.SchedulerId = "node-1";
-     q.MaxBatchSize = 5;
-     q.InterruptJobsOnShutdown = true;
+     q.ConfigureScheduler(options =>
+     {
+         options.InstanceName = "orders";
+         options.InstanceId = "node-1";
+         options.MaxBatchSize = 5;
+         options.ShutdownJobInterruption = ShutdownJobInterruption.WhenNotWaitingForJobs;
+     });
  });
```

| 3.x | 4.x |
|---|---|
| `AddJob<T>(jobKey, j => …)` | `AddJob<T>(j => j.WithIdentity(jobKey)…)` |
| `AddJob<T>()`, `AddJob<T>(jobKey)` | `AddJob<T>(j => j.WithIdentity(jobKey))`. The configurator is required |
| `AddCalendar<T>(name, replace: true, updateTriggers: true, …)` | `AddCalendar<T>(name, AddCalendarOptions.ReplacingAndUpdatingTriggers, …)` |
| `UsePlugin<T>(name)` | `AddPlugin<T>(name)` |
| `UseThreadPool<T>(o => o.MaxConcurrency = 20)` | `UseDefaultThreadPool(20)` |
| `UseJobAutoInterrupt(…)`, `UseShutdownHook(…)` | See [Listeners and plugins](listeners.md#plugins) |
| `InterruptJobsOnShutdown` | `ShutdownJobInterruption.WhenNotWaitingForJobs` |
| `InterruptJobsOnShutdownWithWait` | `ShutdownJobInterruption.WhenWaitingForJobs`. For both, `Always` |

### Use a service while configuring

The overload `AddQuartz((q, provider) => …)` is gone. Ask for the service where you need the value:

```diff lang=csharp
- services.AddQuartz((q, provider) =>
- {
-     string cron = provider.GetRequiredService<IOptions<DigestOptions>>().Value.Cron;
-     q.ScheduleJob<SendDigest>(t => t.WithIdentity("send-digest").WithCronSchedule(cron));
- });
+ services.AddQuartz(q => q.ScheduleJob<SendDigest>((provider, t) => t
+     .WithIdentity("send-digest")
+     .WithCronSchedule(provider.GetRequiredService<IOptions<DigestOptions>>().Value.Cron)));
```

- `AddJob`, `AddTrigger`, `AddCalendar`, `UseJobStore`, `UseExecutionLimits`, `AddJobTimeout` and the listener and plugin calls have such an overload.
- For a setting, use the options pattern: `services.AddOptions<AdoJobStoreOptions>().Configure<IMyService>(…)`.
- Options belong to one scheduler. For `AddQuartz("reports", …)`, use `AddOptions<AdoJobStoreOptions>("reports")`.

### Jobs are registered for you

`AddJob` and `ScheduleJob` register the job class as a scoped service, unless you have registered it yourself. Two things follow:

- **A missing dependency fails at startup** in the Development environment. On 3.x the first run failed.
- **A job must not take scheduler parts in its constructor**: `IScheduler`, `ISchedulerFactory`, `IJobStore`, `IThreadPool` or `IOptions<QuartzSchedulerOptions>`. The host refuses to start. Use `context.Scheduler` in `Execute`.

## Settings and keys

Flat keys and the sections of `appsettings.json` set the same options, so you can move over one at a time. [JSON configuration](../configuration/json.md) shows the new form, and [Property keys](../reference/property-keys.md) lists each key.

These are stricter now:

- **An unknown `quartz.*` key** in properties that you pass to `AddQuartz` throws `SchedulerConfigException`. A typing error such as `quartz.jobstore.type` used to give you a store in memory. To keep keys of your own, set `quartz.checkConfiguration` to `false`. Keys from `IConfiguration` are not checked.
- **A key without the prefix `quartz.`** in `QuartzOptions.Properties` stops the host.
- **Old type names still work** in a `….type` key, with a warning. See [Old names in settings and data](names.md#old-names).
- **Properties are any dictionary** of `string` to `string?`. A `NameValueCollection` still works.

| Key or option | In 4.x |
|---|---|
| `quartz.scheduler.proxy…`, `quartz.scheduler.exporter…` | Refused. Use the [HTTP API](../http-api/index.md) |
| `quartz.jobListener.…`, `quartz.triggerListener.…` | Refused. See [Listeners](listeners.md#register-and-remove) |
| `quartz.scheduler.threadName`, `quartz.scheduler.makeSchedulerThreadDaemon` | Refused. They have no effect to replace |
| `quartz.jobStore.makeThreadsDaemons` | Works. The option is `UseBackgroundThreads` |
| `quartz.jobStore.performSchemaValidation` | Works. The option is `SchemaProvisioning` |
| `quartz.jobStore.useProperties` | Works. The option is `StoreJobDataAsStrings` |
| `quartz.jobStore.lockHandler.lockTtlMilliseconds`, `.lockRetryIntervalMilliseconds` (Redis) | Stop the start. Write `.lockTimeToLive` and `.lockRetryInterval`, such as `00:00:30` |
| `quartz.timeProvider.type` | Works, but only if no code or service sets the clock |

### Values that are refused

Options are checked when the host starts, and the message lists every error:

- `IdleWaitTime` of zero or less. 3.x used 30 seconds instead.
- `BatchTriggerAcquisitionFireAheadTimeWindow` below zero.
- `MaxBatchSize` below zero or above the number of threads.
- A wait longer than about 49 days: `MisfireHandlerFrequency`, `MisfireThreshold`, `DbRetryInterval`, `TransientRetryInterval`, `CheckinInterval`, `StartDelay`.
- `UseClustering(c => c.Enabled = false)`. Leave the call out.
- `IgnoreDuplicates` together with `OverwriteExistingData`. `IgnoreDuplicates` alone now works: a job or trigger that exists is left as it is. On 3.x it was replaced.

## QuartzOptions

`QuartzOptions` was a dictionary that also held jobs and triggers. Now it holds little:

| 3.x | 4.x |
|---|---|
| `options["quartz.…"] = value` | `options.Properties["quartz.…"] = value`, or the typed option |
| `options.AddJob…`, `options.AddTrigger…` | `q.AddJob(…)`, `q.AddTrigger(…)` |
| `options.SchedulerName`, `options.SchedulerId` | `InstanceName`, `InstanceId` in `ConfigureScheduler` |
| `options.MisfireThreshold` | `MisfireThreshold` in `UseInMemoryStore` or `ConfigureStore` |
| `options.Scheduling = new …` | Set its properties, such as `options.Scheduling.IgnoreDuplicates` |
| `options.ToNameValueCollection()` | `options.ToProperties()` |

Do not bind the section to `QuartzOptions` any more. Nothing would be read from it:

```diff lang=csharp
- services.Configure<QuartzOptions>(configuration.GetSection("Quartz"));
- services.AddQuartz(q => { … });
+ services.AddQuartz(configuration.GetSection("Quartz"), q => { … });
```

## The database store

A scheduler has one database, so the data source has no name. Settings moved to `ConfigureStore`:

```diff lang=csharp
  q.UsePersistentStore(store =>
  {
-     store.UseProperties = true;
-     store.UseClustering();
-     store.UseSqlServer("orders-db", connectionString);
+     store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
+     store.UseClustering();
+     store.UseSqlServer(connectionString);
      store.UseSystemTextJsonSerializer();
  });
```

:::caution[UseSqlite is another driver than UseSQLite]
Fixing the capital letters compiles and changes your database driver.

| 3.x | 4.x | Driver |
|---|---|---|
| `UseSQLite` | `UseSystemDataSqlite` | System.Data.SQLite |
| `UseMicrosoftSQLite` | `UseSqlite` | Microsoft.Data.Sqlite |
:::

| 3.x | 4.x |
|---|---|
| `store.PerformSchemaValidation = false` | `options.SchemaProvisioning = SchemaProvisioning.None` |
| `Clustered`, `ClusterCheckinInterval`, `ClusterCheckinMisfireThreshold` | `Enabled`, `CheckinInterval`, `CheckinMisfireThreshold` in `UseClustering(c => …)` |
| `AcceptEnlistedTransactions()` | `options.AcceptEnlistedTransactions = true` |
| `RetryInterval` | `options.DbRetryInterval` |
| `IdleWaitTime`, in milliseconds | `IdleWaitTime` in `ConfigureScheduler`, a `TimeSpan` |
| `TxIsolationLevelSerializable` | `TransactionIsolationLevel`, an `IsolationLevel` |
| `UseDataSourceConnectionProvider()` with `AddDataSourceProvider()` | `store.UsePostgres(db => db.UseRegisteredDataSource = true)` |
| `DbProvider.RegisterDbMetadata` | The last argument of `UseGenericDatabase`, see [Drivers](../stores/drivers.md) |
| `DBConnectionManager.Instance` | `store.UseConnectionProvider(…)`, and `IDbProvider` from the container |

- **`UseRegisteredDataSource`** takes the one `DbDataSource` that you registered. For one of several, set `DataSourceServiceKey`.
- **Provider names** in `quartz.dataSource.….provider` are unchanged.
- **Oracle** now stores job data as a `BLOB`. The limit of 2,000 bytes is gone.

## The hosted service

- **Order does not matter.** `AddQuartzHostedService` starts every scheduler in the container, also when you call it before `AddQuartz`. Without any scheduler the host fails to start.
- **`AddQuartzServer` is gone.** Use `builder.AddQuartzHostedService(…)`, and for the health check `services.AddHealthChecks().AddQuartz()`. Tags go to `options.Tags.AddRange(…)`.
- **Several schedulers stop at the same time**, not one after the other.
- **Settings for one scheduler**: `AddQuartzHostedService("reports", options => …)`.

If you derive from `QuartzHostedService`:

- `StartAsync` and `StopAsync` cannot be overridden. Use `StartingAsync`, `StartedAsync`, `StoppingAsync` and `StoppedAsync`.
- The constructor takes an `IServiceProvider` and an `IOptionsMonitor<QuartzHostedServiceOptions>`.

## Find a scheduler

You can inject `IScheduler`. The global registries are gone:

| 3.x | 4.x |
|---|---|
| `SchedulerRepository.Instance` | `ISchedulerRepository` from the container |
| `factory.GetScheduler("reports")` | `factory.LookupScheduler("reports")`, or `GetRequiredScheduler`, which throws |
| `StdSchedulerFactory.GetSchedulerRepository()` | `ISchedulerRepository` from the container |
| Named schedulers | `[FromKeyedServices("reports")] IScheduler scheduler` |

- **A container sees only its own schedulers.** One from `AddQuartz` and one from `QuartzSchedulerBuilder` do not see each other.
- **A `Schedulers` section** needs `AddQuartzSchedulers(…)`. `AddQuartz(configuration)` throws if it finds one. See [Several schedulers](../configuration/several-schedulers.md).
- **An injected `IScheduler`** is built on first use. Before the host has started, `Status`, `Context`, `ListenerManager` and `SchedulerInstanceId` throw. The async members wait.
- **Dispose a container of your own** with `await using`, because that shuts down the scheduler.

## Components of your own

- A plugin, job store or thread pool gets its services through its constructor.
- `IInstanceIdGenerator.GenerateInstanceId` returns `ValueTask<string>`. Register it with `UseInstanceIdGenerator<T>()`.
- Properties of the shipped components can no longer be set. Use their options, such as `UseRedisLockHandler(o => …)` or `UseJobHistoryLogging(o => …)`.
- `FileSchedulingOptions.Files` and `QuartzHealthCheckOptions.Tags` are lists. Add to them.
- `XmlSchedulingOptions` and `JsonSchedulingOptions` are one type, `FileSchedulingOptions`.
- `IPropertySetter`, `PropertiesHolder` and `PropertiesSetter` are gone. A method that configures your component extends `IQuartzBuilder`.
- All options classes are sealed.
- `IJobStore` changed in many places. See [Custom job stores](job-stores.md).

## Next

- [Jobs, job data and job factories](jobs.md)
- [Listeners, plugins and middleware](listeners.md)
- [Configuration](../configuration/index.md)
- [Configuration options](../reference/configuration/index.md)
