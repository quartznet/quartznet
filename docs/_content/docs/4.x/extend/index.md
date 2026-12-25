---
title: Extension points
description: Find the smallest extension point for what you want to add to Quartz.
moved_from: [/how-tos/extending-quartz/]
---

Take the first row that does what you need. The further down the table, the more code you own:

| You want to | Use |
|---|---|
| Run code around every job, or change its outcome | [Middleware](../jobs/middleware.md) |
| Be told what happens, or prevent a run | [A listener](../jobs/listeners.md) |
| Do something when the scheduler starts and stops | [A plugin](plugins.md) |
| Ship jobs and settings in a package | [A library](libraries.md) |
| Store a trigger class of your own in the tables | [A trigger persistence delegate](trigger-type.md) |
| Lock with something other than a database row | [A lock handler](lock-handler.md) |
| Use a database that Quartz has no support for | [A driver delegate](database.md) |
| Add logging, metrics or rules to a job store | [A store decorator](job-store.md#decorate-a-store) |
| Keep the history of runs in a system of your own | [A history store](history-store.md) |
| Keep jobs somewhere other than a relational database | [A job store](job-store.md) |

Smaller parts can be replaced as well:

| To change | Implement or derive from | Register with |
|---|---|---|
| How job objects are created | `IJobFactory` | `UseJobFactory` |
| Which threads run jobs | `IThreadPool`, or `TaskSchedulingThreadPool` for a `TaskScheduler` of your own | `UseThreadPool` |
| How stored type names become types | `ITypeLoader` | `UseTypeLoader` |
| How connections are created | `IDbProvider` | [`UseConnectionProvider`](../stores/drivers.md) |
| How job data is written | `IObjectSerializer` | [`UseSerializer`](../stores/serialization.md) |
| Which dates a trigger skips | `BaseCalendar` | [`AddCalendar`](../triggers/calendars.md) |
| What a scheduler does when you call it | `DelegatingScheduler` | Your own code: wrap the `IScheduler` |

## Register it

Every extension has a `Use…` or `Add…` method on the builder:

<!-- snippet: sample_extend_index_register -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.AddJobMiddleware<OutboxMiddleware>();
    q.AddPlugin<StartupReportPlugin>();

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.UseLockHandler<LeaseLockHandler>();
    });
});
```
<!-- endSnippet -->

- **The container creates your class.** Its constructor can take singleton services.
- **`Add…` adds** to what is there. **`Use…` chooses** one, and the first choice wins. Call yours *instead of* the built-in one, not after it.
- **Do not register your class on `Services`.** A scheduler with a name does not find it there.

## Stay compatible

All 4.x releases keep these promises, so your extension still compiles and runs after an update:

- A new member of an interface comes with a default implementation.
- New information arrives as a new property of a context object, never as a new parameter.

:::caution[Forward every member of an interface you wrap]
A class that wraps an `IJobStore` or an `IScheduler` must also forward the members with a default implementation. Otherwise the default runs, and the wrapped object never hears of the call. Derive from `DelegatingJobStore` or `DelegatingScheduler`, which forward for you.
:::

## What you cannot extend

- **The built-in stores.** You cannot derive from them. The one in memory can be [decorated](job-store.md#decorate-a-store), and the database store takes a delegate and a lock handler of your own.
- **How the tables hold times.** Points in time are UTC ticks and durations are milliseconds, in every database.
- **Job details.** A database store builds the standard `IJobDetail` when it reads a job. Extra properties on a class of your own are lost: use the [job data](../jobs/data.md).
- **Schedule files.** [XML and JSON files](../configuration/schedule-files.md) know only the built-in schedules. Schedule a trigger class of your own in code.
- **Reading from a replica.** `IDbProvider` is not told whether a connection is for reading.

If something is missing, [open an issue](https://github.com/quartznet/quartznet/issues). Describe what you are building, not only the member you would like to be public.

## Next

- [Use Quartz inside a library](libraries.md)
- [Write a plugin](plugins.md)
- [Write a job store](job-store.md)
