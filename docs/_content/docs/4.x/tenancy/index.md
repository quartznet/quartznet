---
title: Choose a tenancy model
description: Four ways to run the jobs of many customers, and how to pick one.
moved_from: [/tenancy-patterns/, /multi-tenancy/]
---

Quartz has no tenant type. You separate tenants with what it has: a group, a scheduler or a database. Start with [a group per tenant](groups.md), and give a scheduler of their own to the few tenants that need more.

## Pick a model

Take the first line that fits:

1. **All tenants need the same work at the same time.** Use [one job over every tenant](#one-job-over-every-tenant). There is nothing to register for a tenant.
2. **A tenant's data must be in its own database or place.** Use [a scheduler per tenant](schedulers.md), each with its own database.
3. **A few tenants need isolation, the others do not.** Use one shared scheduler with a group per tenant, and a scheduler each for those few. This is common for SaaS with a premium tier.
4. **There are many tenants, or they come and go.** Use [a group per tenant](groups.md).
5. **There are a few tenants, and each is configured differently.** Use [a scheduler per tenant](schedulers.md).

## Compare them

| | A group per tenant | A scheduler per tenant | One job over all |
|---|---|---|---|
| Add a tenant | Schedule a trigger | [Add a scheduler](runtime.md), also at run time | Nothing to do |
| Schedule of its own | Yes | Yes | No |
| Limit on concurrent jobs | [Yes](groups.md#limit-each-tenant) | Yes, its own thread pool | Only if it [starts a run per tenant](#start-a-run-per-tenant) |
| Pause one tenant | Yes | Yes | No |
| Own access to dashboard and HTTP API | No | [Yes](schedulers.md#let-a-tenant-see-only-its-own-scheduler) | No |
| Own database | No | Yes | No |
| Cost of an idle tenant | Some rows | A scheduling loop, a thread pool and database connections | None |
| Works for | Thousands | Tens | Any number |

A scheduler per tenant costs the same whether the tenant has work or not. That is fine for twenty tenants and a burden for a thousand.

:::caution[A group is not a security boundary]
Quartz sorts jobs by tenant. It does not stop the code of one tenant's job from reading another tenant's data. Take the tenant from the run and use it in every query. Anyone who may use the dashboard or the HTTP API sees all groups of a scheduler.
:::

## One database or several

Schedulers with different names can share one set of tables. Every row carries the name, and every statement filters by it. So a shared database is enough unless you need more:

| You need | Use |
|---|---|
| Tenants that do not see each other's jobs | One database, different scheduler names |
| Backup, restore or permissions for each tenant | A `TablePrefix` for each tenant |
| Data in a separate place | A database for each tenant |

With prefixes, create one set of tables for each. If two schedulers in one app share a database but not a prefix, Quartz logs a warning, because a typing mistake looks the same. Ignore it when you did this on purpose.

:::caution[Never use a name twice]
Two unrelated schedulers with the same name in one database take each other's triggers. Quartz checks this only within one app. Derive the name from the tenant's id, not from a file that someone can copy.
:::

## One job over every tenant

One job reads the list of tenants each time and works through it. A new tenant is in the next run.

<!-- snippet: sample_tenancy_index_every_tenant -->
```csharp
[DisallowConcurrentExecution]
public sealed class SendAllInvoices(ITenants tenants, IInvoices invoices) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        List<JobRunItem> items = [];
        foreach (string tenant in await tenants.GetActive(cancellationToken))
        {
            try
            {
                await invoices.Send(tenant, cancellationToken);
                items.Add(JobRunItem.Succeeded(tenant));
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                items.Add(JobRunItem.Failed(tenant, e.Message));
            }
        }

        context.Result = JobRunReport.FromItems(items);
    }
}
```
<!-- endSnippet -->

- **Catch errors for each tenant.** One failure then does not stop the others. The [result](../jobs/results.md#items) lists every tenant (4.10 and later), and the run counts as failed when one of them failed. It is [not retried](../jobs/results.md#report-or-throw): only an exception is, and then for all tenants.
- **Make the work safe to repeat.** A [recovered run](../jobs/idempotency.md#recovery) starts again with the first tenant.
- **Create a scope for each tenant** when services such as a `DbContext` must not be shared.
- **One server does the whole run**, and it takes one slot of the thread pool.

### Start a run per tenant

If tenants need their own retries, history or limits, let the job start a run for each (4.10 and later):

<!-- snippet: sample_tenancy_index_dispatch -->
```csharp
public sealed class DispatchInvoices(ITenants tenants) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // The same time on a retry or a recovery, so a tenant is not queued twice
        DateTimeOffset due = context.GetOccurrence().OccurrenceUtc;
        foreach (string tenant in await tenants.GetActive(cancellationToken))
        {
            TriggerJobOptions options = new()
            {
                TriggerKey = new TriggerKey($"send-invoices@{due:O}", tenant)
            };
            try
            {
                await context.Scheduler.TriggerJob(
                    new JobKey("send-invoices"), options, cancellationToken);
            }
            catch (ObjectAlreadyExistsException)
            {
                // An earlier attempt queued this tenant
            }
        }
    }
}
```
<!-- endSnippet -->

The trigger's group is the tenant, so everything on [A group per tenant](groups.md) applies. The runs also spread over the servers of a cluster. The job `send-invoices` needs no trigger, but it must be [durable](../jobs/index.md).

- Do not put `[DisallowConcurrentExecution]` on that job. Tenants would then run one after the other.
- The first job succeeds when all runs are queued, not when they are done.
- Keep the work safe to repeat. Once a run has finished, starting it again for the same time is not refused.

## What Quartz does not do

- **Limit the rate.** Execution limits count jobs at the same time, not jobs per hour. [Job middleware](../jobs/execution-groups.md#rate) can wait for a rate limiter, which counts per server.
- **Tell tenants apart in metrics by itself.** Metrics, traces and logs carry the scheduler's name and the trigger's group. Use the plain tenant id for whichever you choose, and [group by it](../operations/telemetry.md). Leave out job and trigger names, or your metrics store gets one series for each tenant and trigger.

## Avoid

- **The tenant inside a job's name**, such as `send-invoices-acme`. You cannot list or pause by it. Use the group.
- **A job class per tenant.** Use one class that reads the tenant from its run.
- **A limit per server where you meant one for the cluster.** A limit counts per server unless you write `ExecutionLimitScope.Cluster`.

## Next

- [A group per tenant](groups.md)
- [A scheduler per tenant](schedulers.md)
- [Add tenants at run time](runtime.md)
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
