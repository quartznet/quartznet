using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/restarts.md.
/// </summary>
public static class RestartsSamples
{
    public static void KeepWhatAnOperatorChanged(IHostApplicationBuilder builder)
    {
        #region sample_configuration_restarts_keep

        builder.Services.Configure<QuartzOptions>(options =>
            options.Scheduling.ExistingTriggers = ExistingTriggerHandling.Keep);

        #endregion
    }

    public static void OneTriggerStaysTheCodes(IHostApplicationBuilder builder)
    {
        #region sample_configuration_restarts_replace_one

        builder.AddQuartz(q => q.ScheduleJob<AuditImports>(trigger => trigger
            .WithIdentity("audit-imports")
            .WithCronSchedule("0 0 3 * * ?")
            .WithExistingTriggerHandling(ExistingTriggerHandling.Replace)));

        #endregion
    }

    public static void RemoveWhatTheCodeNoLongerDeclares(IHostApplicationBuilder builder)
    {
        #region sample_configuration_restarts_prune

        builder.Services.Configure<QuartzOptions>(options =>
            options.Scheduling.PruneUndeclaredInGroups.Add("imports"));

        #endregion
    }

    public sealed class AuditImports : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }
}
