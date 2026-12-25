using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/middleware.md.
/// </summary>
public static class MiddlewareSamples
{
    #region sample_jobs_middleware_write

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

    #endregion

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_jobs_middleware_register

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.AddJobLogScope();
            q.AddJobMiddleware<TenantLogScope>();
        });

        #endregion
    }

    public interface IFeatureFlags
    {
        bool IsEnabled(string name);
    }

    #region sample_jobs_middleware_skip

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

    #endregion

    public interface IAuditLog
    {
        ValueTask Started(JobKey job, CancellationToken cancellationToken);
    }

    #region sample_jobs_middleware_scoped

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

    #endregion

    public sealed class TenantHolder
    {
        public string? Tenant { get; set; }
    }

    public static void JobScope(IHostApplicationBuilder builder)
    {
        #region sample_jobs_middleware_job_scope

        builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
        {
            TenantHolder holder = scope.ServiceProvider.GetRequiredService<TenantHolder>();
            holder.Tenant = bundle.Trigger.Key.Group;
        }));

        #endregion
    }

    #region sample_jobs_middleware_jitter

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

    #endregion
}
