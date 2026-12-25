---
title: Jobs, job data and job factories
description: How job classes, job data, job builders and job factories change from 3.x to 4.x.
---

Every job class changes, but the change is one line. Job data and job factories need more care, because some of it compiles and then behaves differently.

| You have | Read |
|---|---|
| Any job | [Tasks changed to ValueTask](#tasks-changed-to-valuetask) |
| Calls such as `GetIntValue` | [Read job data](#read-job-data) |
| `PutAsString`, `SetJobData` or a map you build yourself | [Write job data](#write-job-data) |
| Helpers that take a `JobBuilder` | [Job builders](#job-builders) |
| A job factory of your own | [Job factories](#job-factories) |
| `new JobExecutionException(…, true)` | [Exceptions from a job](#exceptions-from-a-job) |
| `SendMailJob`, `DirectoryScanJob`, `NativeJob` | [The shipped jobs](#the-shipped-jobs) |

## Tasks changed to ValueTask {#tasks-changed-to-valuetask}

`Execute` returns `ValueTask` and takes a `CancellationToken`:

```diff lang=csharp
- public async Task Execute(IJobExecutionContext context)
+ public async ValueTask Execute(
+     IJobExecutionContext context,
+     CancellationToken cancellationToken = default)
  {
-     await httpClient.GetAsync(url);
+     await httpClient.GetAsync(url, cancellationToken);
  }
```

- **Pass the token on.** It is the same one as `context.CancellationToken`. The analyzer `CA2016` finds each call that does not forward it. A job that ignores it cannot be interrupted and delays the shutdown.
- **Everything else changed too.** The members of `IScheduler`, the listeners, the plugins and the job factory all return `ValueTask`. A listener with an old signature still compiles, so read [Listeners](listeners.md#listeners-are-told-which-scheduler-is-calling).

:::caution[Await a ValueTask once]
Do not await it twice, and do not read `.Result` before it has completed. To keep it, to combine it with `Task.WhenAll` or to block on it, call `.AsTask()` once and use that task.
:::

## Read job data

The typed methods have one short name each. A value stored as text is parsed for you, so the `…FromString` methods are gone too:

| 3.x | 4.x |
|---|---|
| `GetIntValue`, `GetLongValue`, `GetFloatValue`, `GetDoubleValue`, `GetBooleanValue` | `GetInt`, `GetLong`, `GetFloat`, `GetDouble`, `GetBoolean` |
| `GetDateTimeOffsetValue` | `GetDateTimeOffset` |
| `GetDateTime`, `GetTimeSpan`, `GetGuid`, `GetChar`, and the same with `Value` | `Get<DateTime>`, `Get<TimeSpan>`, `Get<Guid>`, `Get<char>` |
| `TryGetIntValue` and the like | `TryGetInt`. Without a short name, `TryGet<Guid>` |
| `GetNullableGuid`, `GetNullableGuidValue` | `TryGet<Guid>` |
| `map.Get(key)` | `map[key]`, or `TryGetValue` |

- **Some reads give another answer.** Read [the table of differences](behavior.md#reading-job-data) before you replace the names.
- **Keep your own `TryGetValue<T>` extension** if you have one. `TryGet<T>` converts, and yours may not.
- **The base classes are gone**: `DirtyFlagMap` and `StringKeyDirtyFlagMap`. Type such a variable as `JobDataMap` or `IDictionary<string, object?>`.
- **`JobDataMap` and `SchedulerContext` are sealed**, and are no longer an untyped `IDictionary` or `ICollection`.
- **`JobKey` and `TriggerKey` refuse `null`** as name or group, with an `ArgumentNullException`.

In new jobs, declare the data as a type with [`IJob<TInput>`](../jobs/data.md). Do not convert a stored job in one step: triggers from 3.x have no typed input, and such a run fails. Until they are gone, read both forms:

<!-- snippet: sample_upgrade_jobs_drain_old_data -->
```csharp
public ValueTask Execute(
    IJobExecutionContext context,
    CancellationToken cancellationToken = default)
{
    JobDataMap data = context.MergedJobDataMap;

    Invoice invoice = context.TryGetInput(out Invoice? input) && input is not null
        ? input
        : new Invoice(data.GetString("customer")!, data.GetString("subject")!);

    return Send(invoice, cancellationToken);
}
```
<!-- endSnippet -->

## Write job data

- **`UsingJobData(key, value)`** is one method for all types. Your calls compile. It also takes the property: `UsingJobData(x => x.Retries, 3)`.
- **`SetJobData(map)`** is gone. `UsingJobData(map)` merges into what the builder has, so start with a new builder to replace it.
- **`PutAsString`** writes a `DateTime` and a `DateTimeOffset` in the round-trip format, such as `2026-01-02T15:04:05.0000000`. Check other programs that read this column.
- **`PutAsString(key, text)`** does not compile. Write `map[key] = text`.
- **`PutAsString(key, guid)`** with a `Guid?` does not compile. Pass the value, or call `map.Remove(key)`.
- **`new JobDataMap(IDictionary)`** takes only a dictionary of `string` to `object?`.
- **`Dirty` and `ClearDirtyFlag()`** are gone. To force a rewrite, add the entry `SchedulerConstants.ForceJobDataMapDirty` to the dictionary that you build the map from.
- **Two maps are equal** if their values are equal. 3.x compared only the keys. A changed nested map is now saved.

## Job builders

The builder types carry the job type: `JobBuilder<TJob>`, `TriggerBuilder<TJob>`, `IJobConfigurator<TJob>` and `ITriggerConfigurator<TJob>`. Chained calls stay as they are. A variable or a helper needs the new type:

```diff lang=csharp
- Action<ITriggerConfigurator> hourly = t => t.StartNow().WithCronSchedule("0 0 * * * ?");
- q.ScheduleJob<SendDigest>(hourly);
+ static void Hourly<TJob>(ITriggerConfigurator<TJob> t) where TJob : IJob
+     => t.StartNow().WithCronSchedule("0 0 * * * ?");
+ q.ScheduleJob<SendDigest>(Hourly);
```

| 3.x | 4.x |
|---|---|
| `JobBuilder.Create(type)` | `JobBuilder.Create().OfType(type)` |
| `JobBuilder` as a type | `JobBuilder<IJob>`, from `JobBuilder.Create()` |
| `jobDetail.JobType` as a `Type` | `jobDetail.JobType.Type`. It can throw if the class cannot be loaded |
| A job type from a name | `.OfType((JobType) typeName)` |
| `JobKey.Create(name, group)` | `new JobKey(name, group)` |

- `JobBuilder.Create<TJob>().OfType(type)` throws if the type is not a `TJob`. So does `ForJob(job)` on a `TriggerBuilder<TJob>`.
- An `IJobDetail` of your own implements `WithJobData(map)` in place of `GetJobBuilder()`. It returns a copy with that data.
- A class name in the database that is not an `IJob` fails with a `JobInstantiationException`, before any of its code runs. It was an `InvalidCastException`.
- If you renamed or moved a job class, declare [an alias](../jobs/rename.md). You no longer need your own `ITypeLoadHelper` for that.
- `[DisallowConcurrentExecution]` on an interface now also counts when a database store fetches triggers.
- A trimmed build reports `IL2xxx` for a `Type` variable that you pass as a job type. See [Native AOT](../configuration/native-aot.md).

## Job factories

The factory is part of the configuration, so `scheduler.JobFactory = …` is gone:

```diff lang=csharp
- scheduler.JobFactory = new TenantJobFactory();
+ services.AddQuartz(q => q.UseJobFactory(new TenantJobFactory()));
```

**You may not need one.** Jobs come from the container, in a scope of their own. To prepare that scope, for example to set the tenant, use a callback:

<!-- snippet: sample_upgrade_jobs_scope -->
```csharp
builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
    CurrentTenant.Name.Value = bundle.Trigger.Key.Group));
```
<!-- endSnippet -->

It runs before the job is created. An `AsyncLocal` that it sets is visible in `Execute`.

If you keep your factory:

| 3.x | 4.x |
|---|---|
| `IJob NewJob(bundle, scheduler)` | `ValueTask<JobScope> CreateJob(bundle, scheduler, cancellationToken)` |
| `void ReturnJob(job)` | `ValueTask ReturnJob(scope, cancellationToken)` |
| `InstantiateJob` in a subclass | `CreateJobInstance`, which returns a `ValueTask<JobScope>` |
| `IJobWrapper` | Gone. `context.JobInstance` is your job |
| `WarnIfPropertyNotFound`, `ThrowIfPropertyNotFound` | `PropertyMismatchBehavior`: `Ignore` (the default), `Warn` or `Throw` |
| `JobFactoryOptions.CreateScope`, `AllowDefaultConstructor` | Gone. Each run has a scope, and a job that is not registered is created too |

A `JobScope` holds the job and whatever you need to clean up, such as a service scope. You get it back in `ReturnJob`.

:::caution[Two traps in a factory]
- **A job that is disposed twice.** `SimpleJobFactory.ReturnJob` disposes the job and then the state. If the job came from the scope, both dispose it. Create it with `ActivatorUtilities.CreateInstance`, or override `ReturnJob`.
- **A lost `AsyncLocal`.** Do not make `CreateJob` or `CreateJobInstance` an `async` method if it sets one. The value is gone when the method returns.
:::

**Entries of `scheduler.Context` no longer fill job properties.** The property keeps its default, without an error. Read `context.Scheduler.Context` in the job, or override `BuildJobDataMap` in the factory.

**A dependency that exists only after startup**, such as a connected message bus, was a reason to set the factory late. Now give the factory an `IServiceProvider` and ask for the service in `CreateJob`, which runs for each job.

## The job context

- `context.Put` and `context.Get` are gone. For a listener, set `context.Result`. In one run, use a scoped service.
- `context.RecoveringTriggerKey` is `null` when the run is not a recovery. 3.x threw.
- `IncrementRefireCount()` and the setter of `JobRunTime` are internal.
- `ICancellableJobExecutionContext` is gone. Call `scheduler.InterruptFireInstance(context.FireInstanceId)`.

## Exceptions from a job

The flags are properties, set where you throw:

```diff lang=csharp
- throw new JobExecutionException(message, exception, true);
+ throw new JobExecutionException(message, exception) { RefireImmediately = true };
```

`JobExecutionException` is sealed. To give a listener more, throw it around an exception of your own, or fill `Exception.Data`. To run a failed job again after a delay, use a [retry policy](../jobs/retries.md).

## The shipped jobs

Each job in `Quartz.Jobs` has an options class, such as `UsingDirectoryScanOptions(new DirectoryScanOptions { … })`. The old job data keys still work, and jobs stored by 3.x run as before. See [Quartz.Jobs](../integrations/quartz-jobs.md).

:::caution[Move the SMTP password out of job data]
A database store saves it as readable data, and the dashboard shows it. Register a `CredentialCache` for your mail server instead. `SendMailJob` refuses to send with a bare `NetworkCredential`, because that would answer any host that a job names. The old keys still work, with a warning.
:::

<!-- snippet: sample_upgrade_jobs_smtp_credentials -->
```csharp
CredentialCache credentials = new();
credentials.Add("smtp.example.com", 587, "Basic", new NetworkCredential(
    builder.Configuration["Smtp:User"],
    builder.Configuration["Smtp:Password"]));

builder.Services.AddSingleton<ICredentialsByHost>(credentials);
```
<!-- endSnippet -->

| Job | What changed |
|---|---|
| `DirectoryScanJob` | Finds its listener only under `IDirectoryScanListener`, by key, or in `scheduler.Context`. `AddSingleton<InboxListener>()` alone is not enough |
| `IDirectoryScanListener` | Both methods return `ValueTask` and take a token |
| `IDirectoryProvider` | `GetDirectoriesToScan` returns a `List<string>` |
| `DirectoryScanJob.GetUpdatedOrNewFiles` | Private. The listener gets the files |
| `FileScanJob.GetLastModifiedDate` | `GetLastModifiedTime`, a `DateTimeOffset?`. `null` means there is no file |
| `SendMailJob.Send` | Returns `ValueTask` and takes a token |
| `SendMailJob.BuildMessageFromParameters` | `BuildMessage(SendMailOptions)`. `GetRequiredParameter` and `GetOptionalParameter` are gone |
| `MailInfo` | A top-level class, set once. `SmtpUserName` and `SmtpPassword` are `Credentials` |
| `NativeJob` | Redirects the output only if `ConsumeStreams` is on. Before, a process with much output could hang |

## Next

- [Triggers, schedules and time](schedules.md)
- [Listeners, plugins and middleware](listeners.md)
- [Job data](../jobs/data.md)
- [Retries](../jobs/retries.md)
