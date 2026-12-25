---
title: A scheduler per tenant
description: Give each tenant its own store, threads, listeners and access rules in one app.
---

Each tenant gets a named scheduler with its own thread pool and job store. Use this for tens of tenants that need isolation. For more, use [a group per tenant](groups.md).

<!-- snippet: sample_tenancy_schedulers_register -->
```csharp title="Program.cs"
foreach ((string tenant, string connectionString) in tenants)
{
    builder.AddQuartz(tenant, q =>
    {
        q.UsePersistentStore(store =>
        {
            store.UsePostgres(connectionString);
            store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
            store.UseClustering();
        });
        q.UseDefaultThreadPool(maxConcurrency: 5);
        q.ScheduleJob<SendInvoices>(trigger => trigger
            .WithIdentity("send-invoices")
            .WithCronSchedule("0 30 2 * * ?"));
    });
}

builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

One `AddQuartzHostedService` starts and stops all of them. The tenants can also [share one database](index.md#one-database-or-several), because their names keep them apart.

- **If one scheduler fails to start, the app fails to start**, and those already created are shut down.
- **They stop at the same time.** `HostOptions.ShutdownTimeout` covers them all.
- **Count the connections.** Each scheduler with its own connection string has its own pool. See [Size the pools](../operations/sizing.md).

To describe tenants in `appsettings.json`, see [Several schedulers in one process](../configuration/several-schedulers.md#configure-them-from-a-file). For tenants that arrive later, see [Add tenants at run time](runtime.md).

## Get a tenant's scheduler

The name is the key of the service:

<!-- snippet: sample_tenancy_schedulers_inject -->
```csharp
public sealed class AcmeAdmin([FromKeyedServices("acme")] IScheduler scheduler);
```
<!-- endSnippet -->

<!-- snippet: sample_tenancy_schedulers_resolve -->
```csharp
IScheduler scheduler = services.GetRequiredKeyedService<IScheduler>(tenant);
```
<!-- endSnippet -->

:::caution[Spell the name the same everywhere]
These lookups are case-sensitive: `acme` does not find `Acme`. But Quartz treats the two as one name when you register them, and refuses the second. Use the tenant's id as it is, everywhere.
:::

An `IScheduler` without a key is the default scheduler, from `AddQuartz` without a name. If you register only named ones, there is none.

Inside a job, use `context.Scheduler`. It is always the scheduler that runs the job.

## List the tenants

[](api:Quartz.ISchedulerRegistry) knows every registered scheduler, and creates none by asking:

<!-- snippet: sample_tenancy_schedulers_list -->
```csharp
foreach (SchedulerRegistration tenant in await registry.QuerySchedulers())
{
    Console.WriteLine($"{tenant.Name}: {tenant.Status?.ToString() ?? "not created"}");
}
```
<!-- endSnippet -->

`Status` is `null` for a scheduler that was not created yet, or that was shut down.

## What each tenant has of its own

| For each scheduler | Shared by all |
|---|---|
| Thread pool, job store, data source | The app's services and job classes |
| Jobs, triggers, calendars | Loggers |
| Options, and its clock with `UseTimeProvider` | The default clock |
| Listeners and plugins added in its `AddQuartz` | Listeners registered as plain services. A plugin registered that way reaches only the default scheduler |
| Execution limits | Type names and aliases, `UseTypeLoader` |
| Custom JSON types, when set on its store | JSON types for the HTTP API and the dashboard |

Log entries, traces and metrics carry `quartz.scheduler.name`, so you can filter them by tenant.

### Add something to all tenants

<!-- snippet: sample_tenancy_schedulers_every -->
```csharp
builder.Services.ConfigureAllQuartzSchedulers(q =>
    q.AddJobListener<AuditListener>());
```
<!-- endSnippet -->

It applies to schedulers registered before and after this line, and to those added at run time. Each gets an instance of its own. An option set here wins over the tenant's own value. A job store or thread pool set here does not.

## Give a job the tenant's services

Job classes come from your app's container, which does not know the tenant. Let the job read the tenant from `context.Scheduler.SchedulerName` and choose what it needs. [Pass the tenant to your services](groups.md#pass-the-tenant-to-your-services) works here too: take the name from the `scheduler` argument.

If one tenant needs its job built differently, register that:

<!-- snippet: sample_tenancy_schedulers_job_type -->
```csharp
builder.AddQuartz("acme", q => q.AddJobType<SendInvoices>(services =>
    new SendInvoices(services.GetRequiredKeyedService<IInvoices>("acme"))));
```
<!-- endSnippet -->

:::caution[Do not inject a scheduler into a job]
A job class that takes `IScheduler`, `ISchedulerFactory` or another part of a scheduler in its constructor would get the default scheduler's. Quartz refuses such a registration at startup. Use `context.Scheduler`.
:::

## Check each tenant's health

<!-- snippet: sample_tenancy_schedulers_health -->
```csharp
builder.AddQuartz("acme", q => q.AddQuartzHealthChecks());
```
<!-- endSnippet -->

The check is named `quartz-scheduler-acme`. [Health checks and probes](../operations/health.md) says what it reports.

## Let a tenant see only its own scheduler

The dashboard and the HTTP API ask a policy of yours for each scheduler. You write what decides, here a claim named `tenant`:

<!-- snippet: sample_tenancy_schedulers_owner -->
```csharp
public sealed class SchedulerOwner : IAuthorizationRequirement;

public sealed class SchedulerOwnerHandler
    : AuthorizationHandler<SchedulerOwner, SchedulerResource>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        SchedulerOwner requirement,
        SchedulerResource scheduler)
    {
        string? tenant = context.User.FindFirst("tenant")?.Value;
        if (string.Equals(
                tenant,
                scheduler.SchedulerName,
                StringComparison.OrdinalIgnoreCase))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_tenancy_schedulers_authorize -->
```csharp
builder.Services.AddSingleton<IAuthorizationHandler, SchedulerOwnerHandler>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("SchedulerOwner", policy => policy.AddRequirements(new SchedulerOwner()));

builder.Services.AddQuartzHttpApi(options =>
    options.SchedulerAuthorizationPolicy = "SchedulerOwner");
builder.Services.AddQuartzDashboard(options =>
    options.SchedulerAuthorizationPolicy = "SchedulerOwner");
```
<!-- endSnippet -->

- **HTTP API:** the list shows only the caller's schedulers. Any other name answers 403, whether it exists or not.
- **Dashboard:** other schedulers are not offered, and their pages show "not authorized".
- **What a caller may do** is a second policy, `OperationAuthorizationPolicy` (4.8 and later).

This policy does not ask users to sign in. [Secure the dashboard, HTTP API and MCP](../operations/security.md) covers the rest.

## Next

- [Add tenants at run time](runtime.md)
- [Several schedulers in one process](../configuration/several-schedulers.md)
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
- [Traces, metrics and logs](../operations/telemetry.md)
