using System.Threading.RateLimiting;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/execution-groups.md.
/// </summary>
public static class ExecutionGroupsSamples
{
    #region sample_jobs_execution_groups_job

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

    #endregion

    public static void Limits(IHostApplicationBuilder builder)
    {
        #region sample_jobs_execution_groups_limits

        // Program.cs
        builder.AddQuartz(q => q.UseExecutionLimits(limits => limits
            .ForGroup("reports", maxConcurrent: 2)
            .ForOtherGroups(maxConcurrent: 8)));

        #endregion
    }

    public static void OnTrigger(IHostApplicationBuilder builder)
    {
        #region sample_jobs_execution_groups_trigger

        builder.AddQuartz(q => q.ScheduleJob<BuildReport>(trigger => trigger
            .WithIdentity("build-yearly-report")
            .WithExecutionGroup("yearly-reports")
            .WithCronSchedule("0 0 3 1 1 ?")));

        #endregion
    }

    #region sample_jobs_execution_groups_tenant_job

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

    #endregion

    public static void PerTenant(IHostApplicationBuilder builder)
    {
        #region sample_jobs_execution_groups_tenant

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

        #endregion
    }

    public static async ValueTask OneOff(
        IScheduler scheduler,
        TenantExport export,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_execution_groups_one_off

        await scheduler.ScheduleJob<ExportTenant, TenantExport>(
            export,
            TimeSpan.Zero,
            new OneOffJobOptions { ExecutionGroup = $"tenant:{export.TenantId}" },
            cancellationToken);

        #endregion
    }

    public sealed record TenantExport(string TenantId);

    public sealed class ExportTenant : IJob<TenantExport>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            TenantExport input,
            CancellationToken cancellationToken = default) => default;
    }

    public sealed class QuotaOptions
    {
        public Dictionary<string, int> PerTenant { get; } = new();
    }

    public static void FromServices(IHostApplicationBuilder builder)
    {
        #region sample_jobs_execution_groups_from_services

        builder.AddQuartz(q => q.UseExecutionLimits((services, limits) =>
        {
            QuotaOptions quotas = services
                .GetRequiredService<IOptions<QuotaOptions>>().Value;

            foreach ((string tenant, int limit) in quotas.PerTenant)
            {
                limits.ForGroup($"tenant:{tenant}", limit, ExecutionLimitScope.Cluster);
            }
        }));

        #endregion
    }

    public static async ValueTask AtRunTime(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_execution_groups_runtime

        await scheduler.SetExecutionLimits(
            ExecutionLimitsBuilder.Create()
                .ForGroup("reports", 4)
                .ForOtherGroups(8)
                .Build(),
            cancellationToken);

        #endregion
    }

    #region sample_jobs_execution_groups_rate_middleware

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

    #endregion

    public static void RateLimit(IHostApplicationBuilder builder)
    {
        #region sample_jobs_execution_groups_rate_register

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

        #endregion
    }
}
