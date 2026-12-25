---
title: Job middleware
description: Run your own code around every job, for log scopes, feature flags or translated exceptions.
moved_from: [/tutorial/job-execution-middleware/]
---

Middleware wraps the call to the job, like middleware in ASP.NET Core. This one adds the tenant to everything the job logs:

<!-- snippet: sample_jobs_middleware_write -->
```csharp
public sealed class TenantLogScope(ILogger<TenantLogScope> logger) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        string? tenant = context.MergedJobDataMap.GetString("tenant");
        using IDisposable? scope = logger.BeginScope("Tenant {Tenant}", tenant);

        await next(context, cancellationToken);
    }
}
```
<!-- endSnippet -->

Register it with the scheduler:

<!-- snippet: sample_jobs_middleware_register -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.AddJobLogScope();
    q.AddJobMiddleware<TenantLogScope>();
});
```
<!-- endSnippet -->

`next` runs the rest of the chain and, at the end, the job. Pass it the same token you were given.

## What Quartz brings {#built-in}

| Method | What it adds |
|---|---|
| `AddJobLogScope()` | The names of the job and the trigger, and the id of the run, on each log line (4.3 and later) |
| `AddJobTimeout()` | [Job timeouts](timeouts.md) |
| `UseExecutionLogCapture()` | [The log of each run](progress.md#logs) in the history |

Your log provider must have scopes turned on to show the log scope, for example `IncludeScopes` for the console.

## Order

Middleware runs in the order you add it, the first one outermost. The first sees the run before all others, and its result after them. [The order of a run](listeners.md#order) shows when listeners are called around it.

- Add log scopes and log capture first, so that they cover the rest.
- Add anything that waits, such as a [rate limit](execution-groups.md#rate), before `AddJobTimeout()`.

## Skip a job {#skip}

If you do not call `next`, the job does not run. The run counts as a success:

<!-- snippet: sample_jobs_middleware_skip -->
```csharp
public sealed class FeatureFlagMiddleware(IFeatureFlags flags) : IJobExecutionMiddleware
{
    public ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        return flags.IsEnabled(context.JobDetail.Key.Name)
            ? next(context, cancellationToken)
            : ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

To have the skipped run recorded as such, set `context.Result = JobRunReport.Skipped("…")`.

## Handle exceptions {#exceptions}

You can catch what the job throws, and throw something else. Quartz treats an exception from middleware like one from the job, so a [retry policy](retries.md) applies.

:::caution[Do not retry in middleware]
Waiting and calling `next` again holds a worker, and a restart loses the attempt. Use a [retry policy](retries.md).
:::

## Use scoped services {#scoped}

:::caution[One object for all runs]
Middleware is created once and serves many runs at the same time. Keep nothing about a run in a field, and take only singletons in the constructor.
:::

Create a scope for anything else:

<!-- snippet: sample_jobs_middleware_scoped -->
```csharp
public sealed class AuditMiddleware(IServiceScopeFactory scopes) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IAuditLog audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();

        await audit.Started(context.JobDetail.Key, cancellationToken);
        await next(context, cancellationToken);
    }
}
```
<!-- endSnippet -->

This scope is not the job's own. To share a scoped object with the job, set up the job's scope instead.

## Set up the job's scope

`ConfigureJobScope` runs before the job and its services are created. Use it to tell scoped services about the run:

<!-- snippet: sample_jobs_middleware_job_scope -->
```csharp
builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
{
    TenantHolder holder = scope.ServiceProvider.GetRequiredService<TenantHolder>();
    holder.Tenant = bundle.Trigger.Key.Group;
}));
```
<!-- endSnippet -->

To give a value to a [listener](listeners.md), put it into `context.MergedJobDataMap`. An `AsyncLocal` set in middleware reaches the job, but not the listeners.

A service that needs the run only when it is called can take [](api:Quartz.IJobExecutionContextAccessor). Its `Current` is `null` outside a run.

## Spread jobs that start together {#jitter}

This waits a random time before jobs that ask for it:

<!-- snippet: sample_jobs_middleware_jitter -->
```csharp
public sealed class RandomDelay : IJobExecutionMiddleware
{
    public async ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        if (context.MergedJobDataMap.TryGetInt("max-delay-seconds", out int seconds))
        {
            TimeSpan delay = TimeSpan.FromSeconds(Random.Shared.NextDouble() * seconds);
            await Task.Delay(delay, cancellationToken);
        }

        await next(context, cancellationToken);
    }
}
```
<!-- endSnippet -->

The wait holds a worker, so keep it short. For cron triggers, [`H` in the expression](../reference/cron.md) spreads jobs without a wait.

## Middleware or listener {#or-listener}

| You want to | Use |
|---|---|
| Wrap the job: a scope, a timer, a transaction | Middleware |
| Catch or replace its exception | Middleware |
| Know what happened, for some jobs or triggers | A [listener](listeners.md) |
| Hear about pauses, misfires and errors of the scheduler | A [listener](listeners.md) |
| Prevent a run, and have it recorded as vetoed | A [listener](listeners.md#veto) |

## Next

- [Listeners](listeners.md)
- [Traces, metrics and logs](../operations/telemetry.md)
- [Choose a tenancy model](../tenancy/index.md)
