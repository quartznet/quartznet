using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Diagnostics;

namespace Quartz;

/// <summary>
/// Registers the Quartz scheduler health check.
/// </summary>
/// <remarks>
/// The check reads <see cref="IScheduler.Status" /> and probes the job store, and needs nothing from
/// ASP.NET Core to do either — so it ships in <c>Quartz</c> rather than in <c>Quartz.AspNetCore</c>, and
/// a worker on a <c>dotnet/runtime</c> image can register it. Serving the report over HTTP is
/// <c>MapHealthChecks</c>, which is still ASP.NET Core's.
/// </remarks>
public static class QuartzHealthCheckExtensions
{
    /// <summary>
    /// Registers a health check for the scheduler this builder configures: healthy while it is running
    /// and can reach its store, degraded while it is in standby or waiting for the application to start
    /// it (<see cref="QuartzHostedServiceOptions.AutoStart" />), and unhealthy otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A named scheduler has its own health check, checking its own scheduler rather than the default
    /// one, and defaulting to a name of <c>quartz-scheduler-&lt;scheduler name&gt;</c> so several of
    /// them can be registered side by side.
    /// </para>
    /// <para>
    /// This is the only <c>AddQuartzHealthChecks</c>, and the receiver is why: a scheduler's builder
    /// knows which scheduler it is, so the check is registered for that one without the name being
    /// written twice. An application composing the check with its own goes through the health-checks
    /// builder — <c>services.AddHealthChecks().AddQuartz()</c>, or
    /// <c>AddQuartz("reporting")</c> for a named scheduler — which is the ecosystem's idiom and says the
    /// same thing said from the other end.
    /// </para>
    /// </remarks>
    /// <param name="builder">The scheduler's builder.</param>
    /// <param name="configure">
    /// Optional configuration for the health check registration, allowing the name, tags and failure
    /// status to be customized (for example to attach liveness/readiness probe tags).
    /// </param>
    public static IQuartzBuilder AddQuartzHealthChecks(
        this IQuartzBuilder builder,
        Action<QuartzHealthCheckOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IHealthChecksBuilder checks = builder.Services.AddHealthChecks();
        if (builder.SchedulerName.Length == 0)
        {
            checks.AddQuartz(configure);
        }
        else
        {
            checks.AddQuartz(builder.SchedulerName, configure);
        }

        return builder;
    }

    /// <summary>
    /// Adds a health check for the default Quartz scheduler, alongside an application's other checks.
    /// </summary>
    /// <param name="builder">The health checks builder.</param>
    /// <param name="configure">Configures the check's name, tags and failure status.</param>
    public static IHealthChecksBuilder AddQuartz(
        this IHealthChecksBuilder builder,
        Action<QuartzHealthCheckOptions>? configure = null)
    {
        return AddQuartzCheck(builder, schedulerName: null, configure);
    }

    /// <summary>
    /// Adds a health check for one named Quartz scheduler.
    /// </summary>
    /// <param name="builder">The health checks builder.</param>
    /// <param name="schedulerName">The name the scheduler was registered under with <c>AddQuartz(name, …)</c>.</param>
    /// <param name="configure">Configures the check's name, tags and failure status.</param>
    public static IHealthChecksBuilder AddQuartz(
        this IHealthChecksBuilder builder,
        string schedulerName,
        Action<QuartzHealthCheckOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schedulerName);
        return AddQuartzCheck(builder, schedulerName, configure);
    }

    /// <summary>
    /// Registers the check, reading its settings from the options pipeline rather than from a callback
    /// applied on the spot.
    /// </summary>
    /// <remarks>
    /// The registration is built when the health check service is, by which time every source of
    /// <see cref="QuartzHealthCheckOptions"/> has had its say — so
    /// <c>services.Configure&lt;QuartzHealthCheckOptions&gt;(…)</c> and a configuration section bound to
    /// the type mean something, which they did not while the options object was constructed and read
    /// inside this method. A scheduler's check reads the options registered under that scheduler's name,
    /// like every other per-scheduler setting.
    /// </remarks>
    private static IHealthChecksBuilder AddQuartzCheck(
        IHealthChecksBuilder builder,
        string? schedulerName,
        Action<QuartzHealthCheckOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        string optionsName = schedulerName ?? Options.DefaultName;

        if (configure is not null)
        {
            builder.Services.Configure(optionsName, configure);
        }

        // The value checks and the one that asks the history store whether it can answer RequiredJobs. On
        // start, so a requirement no store can read fails the host rather than every probe after it.
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<QuartzHealthCheckOptions>, QuartzHealthCheckOptionsValidator>());
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<QuartzHealthCheckOptions>, RequiredJobsHistoryValidator>());
        builder.Services.AddOptions<QuartzHealthCheckOptions>(optionsName).ValidateOnStart();

        // What the check judges required jobs with, shared with GetJobHealth and the dashboard. AddQuartz registers
        // it too; a container that only reaches a scheduler over HTTP may not have called it.
        builder.Services.TryAddSingleton<JobHealthEvaluators>();

        builder.Services
            .AddOptions<HealthCheckServiceOptions>()
            .Configure<IOptionsMonitor<QuartzHealthCheckOptions>>((healthChecks, quartz) =>
            {
                QuartzHealthCheckOptions options = quartz.Get(optionsName);

                // The health-check service builds a new check for every run, so what has to outlive a run lives in
                // the container's JobHealthEvaluators, shared with every other reader of the scheduler's jobs.
                healthChecks.Registrations.Add(new HealthCheckRegistration(
                    options.Name ?? DefaultCheckName(schedulerName),
                    serviceProvider => ActivatorUtilities.CreateInstance<QuartzHealthCheck>(
                        serviceProvider,
                        new SchedulerHealthCheckTarget(schedulerName)),
                    options.FailureStatus,
                    options.Tags));
            });

        return builder;
    }

    /// <summary>
    /// What a scheduler's check is called when nothing named it: distinct per scheduler, so several can
    /// be registered side by side.
    /// </summary>
    private static string DefaultCheckName(string? schedulerName)
    {
        return schedulerName is null ? "quartz-scheduler" : $"quartz-scheduler-{schedulerName}";
    }
}
