using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

using Quartz.Diagnostics;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/telemetry.md.
/// </summary>
public static class TelemetrySamples
{
    public static void Subscribe(IHostApplicationBuilder builder)
    {
        #region sample_operations_telemetry_subscribe

        // Program.cs
        builder.Services.AddOpenTelemetry()
            .WithTracing(tracing => tracing
                .AddSource(QuartzInstrumentation.ActivitySourceName)
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddMeter(QuartzInstrumentation.MeterName)
                .AddOtlpExporter());

        #endregion
    }

    public static void Options(IHostApplicationBuilder builder)
    {
        #region sample_operations_telemetry_options

        builder.AddQuartz(q => q.ConfigureScheduler(options =>
        {
            // No traces from an idle scheduler asking its store for work
            options.TraceRootStoreOperations = false;

            // Exceptions in the log only, not also as span events
            options.RecordExceptionSpanEvents = false;
        }));

        #endregion
    }

    public static void View(MeterProviderBuilder metrics)
    {
        #region sample_operations_telemetry_view

        metrics.AddView(
            QuartzInstrumentation.Instruments.JobExecutionStartDelay,
            new ExplicitBucketHistogramConfiguration
            {
                // Keep the group, drop the job and trigger names
                TagKeys =
                [
                    ActivityTags.SchedulerName,
                    ActivityTags.TriggerGroup,
                    ActivityTags.FiringOrigin
                ],
                Boundaries = [0.1, 0.5, 1, 2, 5, 10, 30, 60, 300]
            });

        #endregion
    }

    public static void LogScopes(IHostApplicationBuilder builder)
    {
        #region sample_operations_telemetry_logs

        // Program.cs
        builder.AddQuartz(q => q.AddJobLogScope());

        builder.Logging.AddOpenTelemetry(logging => logging.IncludeScopes = true);

        #endregion
    }
}
