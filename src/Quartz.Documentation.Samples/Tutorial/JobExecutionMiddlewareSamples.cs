using System.Diagnostics.Metrics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.Tutorial;

/// <summary>
/// Samples for docs/documentation/quartz-4.x/tutorial/job-execution-middleware.md.
/// </summary>
public static class JobExecutionMiddlewareSamples
{
    public static void Registering(IHostApplicationBuilder builder)
    {
        #region sample_job_middleware_register

        builder.AddQuartz(q =>
        {
            // built by the container, so it can take dependencies of its own
            q.AddJobMiddleware<TenantLogScopeMiddleware>();

            // built by you, from this scheduler's services
            q.AddJobMiddleware(provider => new MeteredMiddleware(provider.GetRequiredService<IMeterFactory>()));

            // one you already have
            q.AddJobMiddleware(new TenantScopeMiddleware());
        });

        #endregion
    }

    public static async Task Standalone()
    {
        #region sample_job_middleware_standalone

        IScheduler scheduler = await QuartzSchedulerBuilder
            .Create(q => q
                .UseInMemoryStore()
                .AddJobMiddleware<TenantLogScopeMiddleware>())
            .BuildScheduler();

        #endregion
    }

    public static void LogScope(IHostApplicationBuilder builder)
    {
        #region sample_job_middleware_log_scope

        builder.AddQuartz(q =>
        {
            // first, so that what every other middleware logs names the firing too
            q.AddJobLogScope();
        });

        #endregion
    }

    public static void PerFiringState(IHostApplicationBuilder builder)
    {
        #region sample_job_middleware_job_scope

        builder.AddQuartz(q =>
        {
            // Populated once per firing, before anything in the job's scope is resolved.
            q.ConfigureJobScope((scope, bundle, scheduler) =>
                scope.ServiceProvider.GetRequiredService<TenantHolder>().Tenant = bundle.Trigger.Key.Group);
        });

        #endregion
    }

    public static void Timeout(IHostApplicationBuilder builder)
    {
        #region sample_job_timeout_register

        builder.AddQuartz(q =>
        {
            // every job gets five minutes, unless it says otherwise
            q.AddJobTimeout(TimeSpan.FromMinutes(5));

            // or: no scheduler-wide budget, and only the jobs and triggers that carry one are bounded
            q.AddJobTimeout();
        });

        #endregion
    }

    public static async Task TimeoutOnTheTrigger(IScheduler scheduler, IReadOnlyList<ScheduledReport> reports)
    {
        #region sample_job_timeout_trigger

        // A schedule kept as data: each row holds a cron expression and a budget.
        foreach (ScheduledReport report in reports)
        {
            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity(report.Name, "reports")
                .ForJob("report", "reports")
                .WithCronSchedule(report.Cron)
                // null for none of its own; TimeSpan.Zero for no timeout, whatever the job or the scheduler says
                .WithJobTimeout(report.Timeout)
                .Build();

            await scheduler.ScheduleJob(trigger);
        }

        #endregion
    }

    public static void StartJitterRegistering(IHostApplicationBuilder builder)
    {
        #region sample_job_middleware_start_jitter_register

        builder.AddQuartz(q =>
        {
            q.AddJobMiddleware(provider => new StartJitterMiddleware(
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                Random.Shared));

            // each firing of this job waits a random time of up to 30 seconds before it runs
            q.AddJob<ReportJob>(job => job
                .WithIdentity("report")
                .UsingJobData(StartJitter.MaxDelaySeconds, 30));
        });

        #endregion
    }
}

#region sample_job_timeout_attribute

// Thirty seconds for this job, whatever the scheduler's default is.
[JobTimeout("00:00:30")]
public sealed class ReportJob : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        // Forward the token: a job that never looks at it cannot be stopped by anything, and is simply
        // reported as having timed out once it finally returns.
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    }
}

// No timeout at all, whatever the scheduler's default is.
[JobTimeout("00:00:00")]
public sealed class NightlyRebuildJob : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

#endregion

#region sample_job_cancellation_cause

public sealed class SyncJob(ILogger<SyncJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Interrupt, Shutdown or Timeout: whichever asked first.
            logger.LogInformation("Sync stopped: {Cause}", context.GetCancellationCause());
            throw;
        }
    }
}

#endregion

#region sample_job_timeout_listener

public sealed class OverrunAlertListener(ILogger<OverrunAlertListener> logger) : IJobListener
{
    public string Name => "overrun-alert";

    public ValueTask JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
    {
        // A timeout is a failure whose cause is a JobTimeoutException carrying the budget.
        if (jobException?.InnerException is JobTimeoutException timeout)
        {
            logger.LogError("{JobKey} ran past its {Timeout} budget", context.JobDetail.Key, timeout.Timeout);
        }
        else if (context.GetCancellationCause() == FiringCancellationCause.Shutdown)
        {
            logger.LogInformation("{JobKey} was stopped by a shutdown", context.JobDetail.Key);
        }

        return default;
    }
}

#endregion

/// <summary>
/// A row of an application's own schedule table, for the trigger-level timeout sample.
/// </summary>
public sealed record ScheduledReport(string Name, string Cron, TimeSpan? Timeout);

#region sample_job_middleware_start_jitter

public static class StartJitter
{
    // The job-data key a job sets to opt in: the most seconds its start may be delayed by.
    public const string MaxDelaySeconds = "start-jitter-max-seconds";
}

public sealed class StartJitterMiddleware(TimeProvider timeProvider, Random random) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        if (context.MergedJobDataMap.TryGetDouble(StartJitter.MaxDelaySeconds, out double maxSeconds) && maxSeconds > 0)
        {
            TimeSpan delay = TimeSpan.FromSeconds(random.NextDouble() * maxSeconds);

            // The firing's token, so interrupting the firing ends the wait and the job does not run.
            // ScheduledFireTimeUtc is left alone, so the firing's occurrence stays what the trigger said.
            await Task.Delay(delay, timeProvider, cancellationToken);
        }

        await next(context, cancellationToken);
    }
}

#endregion

#region sample_job_middleware_scoped

public sealed class AuditMiddleware(IServiceScopeFactory scopeFactory) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        // A middleware is built once, from the container's root, so a scoped service cannot be a
        // constructor parameter. Resolve it per firing instead.
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        AuditLog audit = scope.ServiceProvider.GetRequiredService<AuditLog>();

        await audit.Starting(context.JobDetail.Key, cancellationToken);
        await next(context, cancellationToken);
    }
}

#endregion

#region sample_job_middleware_writing

public sealed class TenantLogScopeMiddleware(ILogger<TenantLogScopeMiddleware> logger) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        // Which firing a line belongs to is AddJobLogScope's; this adds what only the application knows.
        using IDisposable? scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["tenant"] = context.MergedJobDataMap.GetString("tenant"),
        });

        await next(context, cancellationToken);
    }
}

#endregion

#region sample_job_middleware_translate

public sealed class TransientFailureMiddleware : IJobExecutionMiddleware
{
    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        try
        {
            await next(context, cancellationToken);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            // Quartz understands this; it does not understand HttpRequestException.
            throw new JobExecutionException(e) { RefireImmediately = true };
        }
    }
}

#endregion

#region sample_job_middleware_short_circuit

public sealed class FeatureFlagMiddleware(FeatureFlags flags) : IJobExecutionMiddleware
{
    public ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        // Not calling next means the job does not run. The firing still completes, the listeners are
        // still notified, and the trigger is left where a successful execution leaves it.
        return flags.IsEnabled(context.JobDetail.Key) ? next(context, cancellationToken) : default;
    }
}

#endregion

#region sample_job_middleware_ambient

public sealed class TenantScopeMiddleware : IJobExecutionMiddleware
{
    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        // An AsyncLocal, not a field: one instance of this middleware serves every firing the scheduler
        // performs, and several of them can be in flight at once.
        TenantScope.Current.Value = context.Trigger.Key.Group;
        try
        {
            await next(context, cancellationToken);
        }
        finally
        {
            TenantScope.Current.Value = null;
        }
    }
}

#endregion

/// <summary>
/// The supporting types the samples above name, which the page describes rather than shows.
/// </summary>
public static class TenantScope
{
    public static readonly AsyncLocal<string?> Current = new();
}

public sealed class TenantHolder
{
    public string? Tenant { get; set; }
}

public sealed class FeatureFlags
{
    public bool IsEnabled(JobKey jobKey) => true;
}

public sealed class AuditLog
{
    public ValueTask Starting(JobKey jobKey, CancellationToken cancellationToken = default) => default;
}

public sealed class MeteredMiddleware(IMeterFactory meterFactory) : IJobExecutionMiddleware
{
    public ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        return next(context, cancellationToken);
    }
}
