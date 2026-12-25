using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Integrations;

/// <summary>
/// Samples for docs/_content/docs/4.x/integrations/plugins.md.
/// </summary>
public static class PluginsSamples
{
    public static void Logging(IHostApplicationBuilder builder)
    {
        #region sample_integrations_plugins_logging

        builder.AddQuartz(q =>
        {
            q.UseStructuredJobLogging();
            q.UseStructuredTriggerLogging();
        });

        #endregion
    }

    public static void Template(IQuartzBuilder q)
    {
        #region sample_integrations_plugins_template

        q.UseStructuredJobLogging(options =>
        {
            options.JobFailedMessage =
                "{JobGroup}.{JobName} failed at {FireTime} "
                + "({TriggerGroup}.{TriggerName}): {ExceptionMessage}";
        });

        #endregion
    }

    public static void ScheduleFile(IHostApplicationBuilder builder)
    {
        #region sample_integrations_plugins_schedule_file

        builder.AddQuartz(q => q.UseJsonSchedulingConfiguration("quartz_jobs.json"));

        #endregion
    }
}
