---
title: A group per tenant
description: Run all tenants on one scheduler, with the tenant's id as the trigger group.
---

One scheduler serves all tenants. The group of a trigger is the tenant's id, so you can list, pause and limit a tenant with one call. A new tenant costs a few rows. [Choose a tenancy model](index.md) compares this with the other ways.

## Set it up

Register each job once, and limit how much a tenant can run at a time:

<!-- snippet: sample_tenancy_groups_register -->
```csharp
builder.AddQuartz(q =>
{
    q.AddJob<SendInvoices>(job => job
        .WithIdentity("send-invoices")
        .StoreDurably());

    q.UseExecutionLimits(limits => limits
        .UseTriggerGroupWhenUnset()
        .ForGroup("acme", 8, ExecutionLimitScope.Cluster)
        .ForOtherGroups(2, ExecutionLimitScope.Cluster));
});
```
<!-- endSnippet -->

The job reads the tenant from its trigger:

<!-- snippet: sample_tenancy_groups_job -->
```csharp
public sealed class SendInvoices(IInvoices invoices) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        string tenantId = context.Trigger.Key.Group;
        return invoices.Send(tenantId, cancellationToken);
    }
}
```
<!-- endSnippet -->

When a tenant signs up, add its trigger:

<!-- snippet: sample_tenancy_groups_schedule -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("send-invoices", tenantId)
    .ForJob("send-invoices")
    .WithCronSchedule("0 30 2 * * ?")
    .Build();

await scheduler.ScheduleJob(trigger, cancellationToken: cancellationToken);
```
<!-- endSnippet -->

That is all: no restart and no registration.

:::caution
`[DisallowConcurrentExecution]` works on the job. With one job for all tenants, only one tenant would run at a time. If a tenant's own runs must not overlap, set an [overlap policy](../triggers/overlap.md) on its trigger.
:::

## Limit each tenant

Without a limit, one busy tenant can take every thread. In the sample above, `UseTriggerGroupWhenUnset()` makes each trigger group its own [execution group](../jobs/execution-groups.md#tenants):

| Line | Meaning |
|---|---|
| `ForGroup("acme", 8, …)` | Acme runs at most 8 jobs at once |
| `ForOtherGroups(2, …)` | Every other tenant runs at most 2, each with its own count |
| `ExecutionLimitScope.Cluster` | Counted over all servers. Without it, each server allows that many |

- **A limit for the cluster is exact** (4.6 and later). It costs a lock each time a server looks for work. See [Cluster-wide concurrency limits](../operations/cluster-limits.md).
- **A trigger with an `ExecutionGroup` of its own** counts there, not with its tenant.
- **`SetExecutionLimits`** changes limits while the app runs, on that server only.

:::caution[A tenant at its limit can miss runs]
Its triggers wait. If they wait longer than the misfire threshold, they count as [misfires](../triggers/misfires.md), and the misfire instruction decides whether they still run. The threshold is one minute in a database store. Set a longer one on the triggers of a tenant with a tight limit.
:::

To give a tenant servers of its own, see [Route work to nodes](../operations/routing.md).

## Pause, resume and list a tenant

<!-- snippet: sample_tenancy_groups_pause -->
```csharp
GroupMatcher<TriggerKey> tenant = GroupMatcher<TriggerKey>.GroupEquals(tenantId);

await scheduler.PauseTriggerGroups(tenant, cancellationToken);
await scheduler.ResumeTriggerGroups(tenant, cancellationToken);

PagedResult<TriggerHeader> triggers = await scheduler.QueryTriggers(
    new TriggerQuery { Group = tenant, Take = 100 },
    cancellationToken);
```
<!-- endSnippet -->

A trigger you add to a paused group starts paused. [Pause and resume](../triggers/pause.md) shows how to record who paused it and why. [List jobs, triggers and firings](../triggers/query.md) covers filters and paging.

When a tenant leaves, delete its triggers. The shared job stays, because it is durable.

:::caution[Pausing by prefix]
A matcher such as `GroupStartsWith("eu-")` pauses the groups that exist now. A tenant added later with that prefix is not paused.
:::

## Pass the tenant to your services

A service such as a `DbContext` often needs the tenant before the job starts. Keep it in a scoped object:

<!-- snippet: sample_tenancy_groups_scope -->
```csharp
public sealed class CurrentTenant
{
    public string? Id { get; set; }
}
```
<!-- endSnippet -->

Quartz calls `ConfigureJobScope` for each run, before it creates the job:

<!-- snippet: sample_tenancy_groups_scope_setup -->
```csharp
builder.Services.AddScoped<CurrentTenant>();

builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
    scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id =
        bundle.Trigger.Key.Group));
```
<!-- endSnippet -->

Any service in the scope of the run can now take `CurrentTenant`.

- The callback cannot be asynchronous. Load the tenant's settings in the job or in the service.
- The arguments also give you the job's data and the scheduler.
- A service that needs the tenant only when it is called can take [](api:Quartz.IJobExecutionContextAccessor) instead. Its `Current` is the run in progress, or `null` outside one.

## Limits

- **Tenants are not hidden from each other** on the dashboard or in the HTTP API. Quartz authorizes a whole scheduler, not a group. If tenants need access, build your own API in front, or give them [a scheduler each](schedulers.md).
- **A filter by group is not protection.** The caller can change it.
- **All tenants share** the thread pool, the calendars and the store.

## Next

- [Limit concurrent jobs](../jobs/execution-groups.md)
- [Cluster-wide concurrency limits](../operations/cluster-limits.md)
- [One job over every tenant](index.md#one-job-over-every-tenant)
- [Test jobs and schedules](../jobs/testing.md)
