---
title: Limit concurrent jobs
description: Cap how many jobs of one kind run at once, per server, per cluster or per tenant.
moved_from: [/tutorial/execution-groups/]
---

Put the jobs in an execution group, and give the group a limit. At most two reports now run at once, and the other jobs keep their workers:

<!-- snippet: sample_jobs_execution_groups_job -->
```csharp
[ExecutionGroup("reports")]
public sealed class BuildReport : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // ...
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_jobs_execution_groups_limits -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseExecutionLimits(limits => limits
    .ForGroup("reports", maxConcurrent: 2)
    .ForOtherGroups(maxConcurrent: 8)));
```
<!-- endSnippet -->

The attribute needs 4.3 or later. A trigger you build yourself reads it only from `TriggerBuilder.Create<BuildReport>()`, not from `TriggerBuilder.Create()`.

To set or change the group of one trigger, use `WithExecutionGroup`:

<!-- snippet: sample_jobs_execution_groups_trigger -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<BuildReport>(trigger => trigger
    .WithIdentity("build-yearly-report")
    .WithExecutionGroup("yearly-reports")
    .WithCronSchedule("0 0 3 1 1 ?")));
```
<!-- endSnippet -->

To stop only overlapping runs of *one* job, you need no group: use [`[DisallowConcurrentExecution]`](index.md#overlap). To limit all jobs together, set `MaxConcurrency` of the [thread pool](../operations/sizing.md).

## Set limits

| Method | Key in configuration | Applies to |
|---|---|---|
| `ForGroup("reports", 2)` | `reports` | This group |
| `ForGroupsWithPrefix("tenant:", 2)` | `tenant:*` | Each group that starts with the text, on its own (4.3 and later) |
| `ForOtherGroups(8)` | `*` | Each group without a limit of its own |
| `ForDefaultGroup(10)` | `_` | Triggers without a group |
| `Unlimited("mail")` | `mail`, with the value `unlimited` | This group: no limit |

The most specific limit applies: the group, then the longest prefix, then the other groups. `0` means that the group never runs. A group without any limit is limited only by the thread pool.

In configuration:

```json title="appsettings.json"
{
  "Quartz": {
    "ExecutionLimit": {
      "reports": 2,
      "*": 8
    },
    "ClusterExecutionLimit": {
      "tenant:*": 2
    }
  }
}
```

## Per server or per cluster {#scope}

A limit counts on each server by default: with `2` and three servers, six reports can run. That suits a limit that protects the server's memory or CPU.

To count across all servers, pass `ExecutionLimitScope.Cluster`, or use the `ClusterExecutionLimit` section. That suits a limit that protects something shared, such as a database, or a quota for a customer. [Cluster-wide concurrency limits](../operations/cluster-limits.md) says what it costs.

## Limit each tenant {#tenants}

Name the group after the tenant. The part in braces comes from the trigger's job data (4.3 and later):

<!-- snippet: sample_jobs_execution_groups_tenant_job -->
```csharp
[ExecutionGroup("tenant:{TenantId}")]
public sealed class SyncTenant : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // ...
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_jobs_execution_groups_tenant -->
```csharp
builder.AddQuartz(q =>
{
    q.UseExecutionLimits(limits => limits
        .ForGroupsWithPrefix("tenant:", 2, ExecutionLimitScope.Cluster)
        .ForGroup("tenant:acme", 8, ExecutionLimitScope.Cluster));

    q.ScheduleJob<SyncTenant>(trigger => trigger
        .WithIdentity("sync-acme")
        .UsingJobData("TenantId", "acme") // the group becomes tenant:acme
        .WithCronSchedule("0 0/15 * * * ?"));
});
```
<!-- endSnippet -->

Every tenant gets two at once, and `acme` gets eight. New tenants need no change.

- If the trigger's data has no such key, building the trigger throws `FormatException`.
- `WithExecutionGroup` accepts the same braces. Schedule files do not.

A job that you [run once](run-once.md) with an input has no job data to read from. Name the group in the call, or it throws `FormatException`:

<!-- snippet: sample_jobs_execution_groups_one_off -->
```csharp
await scheduler.ScheduleJob<ExportTenant, TenantExport>(
    export,
    TimeSpan.Zero,
    new OneOffJobOptions { ExecutionGroup = $"tenant:{export.TenantId}" },
    cancellationToken);
```
<!-- endSnippet -->

If your trigger groups are already one per tenant, call `limits.UseTriggerGroupWhenUnset()`. The trigger's group then counts as its execution group. `ForDefaultGroup` no longer applies, and [routing](../operations/routing.md) still sees no group. [A group per tenant](../tenancy/groups.md) explains that model.

## Limits from a service or at run time {#dynamic}

Read limits from your options or a service when the scheduler is built:

<!-- snippet: sample_jobs_execution_groups_from_services -->
```csharp
builder.AddQuartz(q => q.UseExecutionLimits((services, limits) =>
{
    QuotaOptions quotas = services
        .GetRequiredService<IOptions<QuotaOptions>>().Value;

    foreach ((string tenant, int limit) in quotas.PerTenant)
    {
        limits.ForGroup($"tenant:{tenant}", limit, ExecutionLimitScope.Cluster);
    }
}));
```
<!-- endSnippet -->

Or replace them while the scheduler runs:

<!-- snippet: sample_jobs_execution_groups_runtime -->
```csharp
await scheduler.SetExecutionLimits(
    ExecutionLimitsBuilder.Create()
        .ForGroup("reports", 4)
        .ForOtherGroups(8)
        .Build(),
    cancellationToken);
```
<!-- endSnippet -->

This replaces all limits of this server, until it restarts. Pass `null` to remove them.

## What happens at the limit {#at-the-limit}

A trigger at its limit is not queued. It waits in the store and fires when a place is free.

:::caution[Waiting triggers can misfire]
A trigger that waits longer than the misfire threshold, one minute with a database store, is a [misfire](../triggers/misfires.md). Its instruction then decides whether the run is late or skipped. Give the triggers of a limited group a longer threshold with `WithMisfireThreshold` (4.6 and later) if no run may be skipped.
:::

- A lower limit does not stop jobs that are running.
- A job you start by hand counts too. It takes the group from the job's attribute, or from the job's triggers if they all share one (4.6 and later).

## Limit starts per hour {#rate}

A limit caps how many jobs run at once, not how many start. For a rate, wait for a permit in [middleware](middleware.md):

<!-- snippet: sample_jobs_execution_groups_rate_middleware -->
```csharp
public sealed class RateLimitMiddleware(
    PartitionedRateLimiter<IJobExecutionContext> limiter) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        using RateLimitLease lease =
            await limiter.AcquireAsync(context, 1, cancellationToken);
        if (!lease.IsAcquired)
        {
            throw new JobExecutionException("The rate limiter's queue is full.");
        }

        await next(context, cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_jobs_execution_groups_rate_register -->
```csharp
// 100 starts an hour for each execution group
PartitionedRateLimiter<IJobExecutionContext> limiter =
    PartitionedRateLimiter.Create<IJobExecutionContext, string>(context =>
        RateLimitPartition.GetSlidingWindowLimiter(
            context.Trigger.ExecutionGroup ?? "",
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromHours(1),
                SegmentsPerWindow = 6,
                QueueLimit = int.MaxValue
            }));

builder.AddQuartz(q =>
{
    q.AddJobMiddleware(new RateLimitMiddleware(limiter));
    q.UseExecutionLimits(limits => limits.ForOtherGroups(2));
});
```
<!-- endSnippet -->

- A waiting job holds a worker. Always set an execution limit as well, or one group can block all workers.
- If you use [timeouts](timeouts.md), register this first. Otherwise the wait counts as run time.
- The rate counts per server, and starts over when the app restarts.

## Names

A group name cannot be `*`, `_` or `null`, and a name with a limit cannot end in `*`. An empty name means no group.

To run a group only on certain servers, see [Route work to nodes](../operations/routing.md).

## Next

- [Cluster-wide concurrency limits](../operations/cluster-limits.md)
- [Route work to nodes](../operations/routing.md)
- [A group per tenant](../tenancy/groups.md)
- [Size the pools](../operations/sizing.md)
