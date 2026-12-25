using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.TenancyPages;

/// <summary>
/// Samples for the pages in docs/_content/docs/4.x/tenancy/.
/// </summary>
public static class TenancyPagesSamples
{
    public static void SchedulerPerTenant(
        IHostApplicationBuilder builder,
        IReadOnlyDictionary<string, string> tenants)
    {
        #region sample_tenancy_schedulers_register

        // Program.cs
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

        #endregion
    }

    #region sample_tenancy_schedulers_inject

    public sealed class AcmeAdmin([FromKeyedServices("acme")] IScheduler scheduler);

    #endregion

    public static void Resolve(IServiceProvider services, string tenant)
    {
        #region sample_tenancy_schedulers_resolve

        IScheduler scheduler = services.GetRequiredKeyedService<IScheduler>(tenant);

        #endregion
    }

    public static async Task List(ISchedulerRegistry registry)
    {
        #region sample_tenancy_schedulers_list

        foreach (SchedulerRegistration tenant in await registry.QuerySchedulers())
        {
            Console.WriteLine($"{tenant.Name}: {tenant.Status?.ToString() ?? "not created"}");
        }

        #endregion
    }

    public static void Every(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_schedulers_every

        builder.Services.ConfigureAllQuartzSchedulers(q =>
            q.AddJobListener<AuditListener>());

        #endregion
    }

    public static void JobTypes(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_schedulers_job_type

        builder.AddQuartz("acme", q => q.AddJobType<SendInvoices>(services =>
            new SendInvoices(services.GetRequiredKeyedService<IInvoices>("acme"))));

        #endregion
    }

    public static void Health(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_schedulers_health

        builder.AddQuartz("acme", q => q.AddQuartzHealthChecks());

        #endregion
    }

    #region sample_tenancy_schedulers_owner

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

    #endregion

    public static void Authorize(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_schedulers_authorize

        builder.Services.AddSingleton<IAuthorizationHandler, SchedulerOwnerHandler>();
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("SchedulerOwner", policy => policy.AddRequirements(new SchedulerOwner()));

        builder.Services.AddQuartzHttpApi(options =>
            options.SchedulerAuthorizationPolicy = "SchedulerOwner");
        builder.Services.AddQuartzDashboard(options =>
            options.SchedulerAuthorizationPolicy = "SchedulerOwner");

        #endregion
    }

    public static async Task ScheduleForTenant(
        IScheduler scheduler,
        string tenantId,
        CancellationToken cancellationToken)
    {
        #region sample_tenancy_groups_schedule

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("send-invoices", tenantId)
            .ForJob("send-invoices")
            .WithCronSchedule("0 30 2 * * ?")
            .Build();

        await scheduler.ScheduleJob(trigger, cancellationToken: cancellationToken);

        #endregion
    }

    public static void SharedJob(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_groups_register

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

        #endregion
    }

    public static async Task Suspend(
        IScheduler scheduler,
        string tenantId,
        CancellationToken cancellationToken)
    {
        #region sample_tenancy_groups_pause

        GroupMatcher<TriggerKey> tenant = GroupMatcher<TriggerKey>.GroupEquals(tenantId);

        await scheduler.PauseTriggerGroups(tenant, cancellationToken);
        await scheduler.ResumeTriggerGroups(tenant, cancellationToken);

        PagedResult<TriggerHeader> triggers = await scheduler.QueryTriggers(
            new TriggerQuery { Group = tenant, Take = 100 },
            cancellationToken);

        #endregion
    }

    #region sample_tenancy_groups_job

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

    #endregion

    #region sample_tenancy_groups_scope

    public sealed class CurrentTenant
    {
        public string? Id { get; set; }
    }

    #endregion

    public static void PrepareScope(IHostApplicationBuilder builder)
    {
        #region sample_tenancy_groups_scope_setup

        builder.Services.AddScoped<CurrentTenant>();

        builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
            scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id =
                bundle.Trigger.Key.Group));

        #endregion
    }

    #region sample_tenancy_index_every_tenant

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

    #endregion

    #region sample_tenancy_index_dispatch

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

    #endregion

    public static async Task Add(
        ISchedulerRuntime runtime,
        string tenantId,
        string connectionString,
        CancellationToken cancellationToken)
    {
        #region sample_tenancy_runtime_add

        IScheduler scheduler = await runtime.Add(
            tenantId,
            q =>
            {
                q.UsePersistentStore(store =>
                {
                    store.UsePostgres(connectionString);
                    store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                });
                q.ScheduleJob<SendInvoices>(trigger => trigger
                    .WithIdentity("send-invoices")
                    .WithCronSchedule("0 30 2 * * ?"));
            },
            cancellationToken: cancellationToken);

        #endregion
    }

    public static async Task Remove(
        ISchedulerRuntime runtime,
        string tenantId,
        CancellationToken cancellationToken)
    {
        #region sample_tenancy_runtime_remove

        bool removed = await runtime.Remove(
            tenantId,
            waitForJobsToComplete: true,
            cancellationToken);

        #endregion
    }

    public static async Task Restart(
        ISchedulerRuntime runtime,
        string tenantId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        #region sample_tenancy_runtime_restart

        try
        {
            await runtime.Restart(
                tenantId,
                new SchedulerRestartOptions { DrainTimeout = TimeSpan.FromMinutes(2) },
                cancellationToken);
        }
        catch (SchedulerRestartException e)
        {
            // The old scheduler is down, and no new one runs yet: call Restart again later
            logger.LogWarning(e, "{Count} jobs of {Tenant} still run",
                e.JobsStillExecuting, tenantId);
        }

        #endregion
    }

    public static async Task Standalone(string tenantId, string connectionString)
    {
        #region sample_tenancy_runtime_standalone

        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q => q
                .ConfigureScheduler(options => options.InstanceName = tenantId)
                .UsePersistentStore(store => store.UsePostgres(connectionString)))
            .Build();

        IScheduler scheduler = await factory.GetScheduler();
        await scheduler.Start();

        // Disposing the factory does not wait for running jobs, so ask for that first
        await scheduler.Shutdown(waitForJobsToComplete: true);

        #endregion
    }
}

public interface ITenants
{
    ValueTask<IReadOnlyList<string>> GetActive(CancellationToken cancellationToken = default);
}

public interface IInvoices
{
    ValueTask Send(string tenantId, CancellationToken cancellationToken = default);
}

public sealed class AuditListener : IJobListener;
