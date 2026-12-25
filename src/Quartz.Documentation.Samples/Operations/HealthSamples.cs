using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/health.md.
/// </summary>
public static class HealthSamples
{
    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_operations_health_register

        // Program.cs
        builder.Services.AddHealthChecks().AddQuartz(options =>
        {
            options.Tags.Add("ready");

            // Also notice a scheduler that runs but has stopped firing
            options.StaleFiringTolerance = 3;
        });

        #endregion
    }

    public static void Probes(WebApplication app)
    {
        #region sample_operations_health_probes

        // Liveness: the process answers. It runs no checks.
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false
        });

        // Readiness: the scheduler can fire
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready")
        });

        #endregion
    }

    public static void Named(IHostApplicationBuilder builder)
    {
        #region sample_operations_health_named

        builder.AddQuartz("reporting", q => q.AddQuartzHealthChecks(options =>
            options.Tags.Add("ready")));

        #endregion
    }
}
