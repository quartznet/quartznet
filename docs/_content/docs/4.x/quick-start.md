---
title: Quick start
description: Run your first scheduled job in a .NET app, then keep its schedule in a database.
moved_from: [/tutorial/, /tutorial/using-quartz/]
---

You need the .NET 10 SDK or later. Quartz.NET runs inside your app, so there is no server to install. For .NET Framework or an older .NET, use [Quartz.NET 3.x](/docs/3.x/), which is maintained too.

## 1. Create an app

```shell
dotnet new worker --name Digest
cd Digest
rm Worker.cs
dotnet add package Quartz
```

A web app works the same way: `WebApplication.CreateBuilder(args)` has the same `AddQuartz` methods. [Packages](reference/packages.md) lists what else there is.

## 2. Write and schedule a job

There are three equal ways to declare a job. Pick one. [Run a job on a schedule](jobs/recurring.md) compares them.

Each file starts with `using Quartz;`.

::::tabs[Declare a job]

:::tab[Attributes]

<!-- snippet: sample_quick_start_attributes_job -->
```csharp title="SendDigest.cs"
[QuartzJob]
[CronTrigger("0/10 * * * * ?")]
public sealed class SendDigest(ILogger<SendDigest> logger) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Sending the digest");
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_quick_start_attributes -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

:::

:::tab[Fluent]

<!-- snippet: sample_quick_start_fluent_job -->
```csharp title="SendDigest.cs"
public sealed class SendDigest(ILogger<SendDigest> logger) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Sending the digest");
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_quick_start_fluent -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
    .WithIdentity("send-digest")
    .WithCronSchedule("0/10 * * * * ?")));
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

:::

:::tab[Lambda]

<!-- snippet: sample_quick_start_lambda -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.ScheduleJob(
    "send-digest",
    static (ILogger<Program> logger) => logger.LogInformation("Sending the digest"),
    trigger => trigger.WithCronSchedule("0/10 * * * * ?")));
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

builder.Build().Run();
```
<!-- endSnippet -->

:::

::::

- `0/10 * * * * ?` means every ten seconds. [Cron triggers](triggers/cron.md) explains the format. A mistake in it fails the build.
- Quartz creates a new job object for each run, in its own dependency injection scope. The constructor takes any service your app has registered.
- `WaitForJobsToComplete` lets running jobs finish when the app stops.

## 3. Run it

```shell
dotnet run
```

```text
info: Quartz.Core.QuartzScheduler[1002]
      Scheduler QuartzScheduler_$_NON_CLUSTERED started.
info: SendDigest[0]
      Sending the digest
info: SendDigest[0]
      Sending the digest
```

## Run a job once

Ask for `IScheduler` anywhere in your app and hand it a job with its input. This sends an email five minutes from now:

<!-- snippet: sample_quick_start_run_once -->
```csharp
public sealed class SignUp(IScheduler scheduler)
{
    public async ValueTask Complete(string email, CancellationToken cancellationToken)
    {
        await scheduler.ScheduleJob<SendWelcomeEmail, string>(
            email,
            TimeSpan.FromMinutes(5),
            cancellationToken: cancellationToken);
    }
}
```
<!-- endSnippet -->

The input arrives as a parameter of the job:

<!-- snippet: sample_quick_start_typed_job -->
```csharp
public sealed class SendWelcomeEmail(ILogger<SendWelcomeEmail> logger) : IJob<string>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        string email,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Welcome, {Email}", email);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

[Run a job once](jobs/run-once.md) shows how to cancel or replace such a run.

## Keep schedules in a database

Quartz keeps jobs in memory unless you tell it otherwise, and forgets them when the app stops. A run planned for next week needs a database:

<!-- snippet: sample_quick_start_database -->
```csharp
builder.AddQuartz(q =>
{
    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseExecutionHistory();

        if (builder.Environment.IsDevelopment())
        {
            store.ProvisionSchema(); // creates the tables that are missing
        }
    });

    q.AddDeclaredJobs();
});
```
<!-- endSnippet -->

Add the driver for your database as well:

| Database | Call | Package |
|---|---|---|
| SQL Server | `UseSqlServer` | `Microsoft.Data.SqlClient` |
| PostgreSQL | `UsePostgres` | `Npgsql` |
| MySQL | `UseMySqlConnector` | `MySqlConnector` |
| Oracle | `UseOracle` | `Oracle.ManagedDataAccess.Core` |
| Firebird | `UseFirebird` | `FirebirdSql.Data.FirebirdClient` |
| SQLite, a file for trying it out | `UseSqlite` | `Microsoft.Data.Sqlite` |

`ProvisionSchema()` only creates tables. It never changes or drops one, and it needs the permission to create them. In production, run the scripts yourself: [Set up a database store](stores/database.md) shows how.

To share the work between several servers, add `store.UseClustering()`. [Clustering](operations/clustering.md) says what else a cluster needs.

## Change settings without a rebuild

`builder.AddQuartz(…)` reads the `Quartz` section of your configuration. An option has the same name there as in code:

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduler": { "InstanceName": "Digest" },
    "ThreadPool": { "MaxConcurrency": 5 }
  }
}
```

The default is ten jobs at once. [Configuration options](reference/configuration/index.md) lists every setting.

## Next

| You want to | Read |
|---|---|
| Know the words Quartz uses | [Jobs, triggers and the scheduler](concepts.md) |
| Give a job data, retry it, or limit it | [Write a job](jobs/index.md) |
| Choose when it runs | [Triggers](triggers/index.md) |
| See and control your jobs in a browser | [Set up the dashboard](dashboard/index.md) |
| Go to production | [Before you go live](operations/index.md) |
| Use Quartz in a console app or a test without a host | [Run without a host](configuration/without-a-host.md) |

The repository has [thirteen small programs](https://github.com/quartznet/quartznet/blob/main/src/Quartz.Examples/README.md) to run and change.
