using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/rename.md.
/// </summary>
public static class RenameSamples
{
    public sealed class SendDailyReport : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }

    public static void Alias(IHostApplicationBuilder builder)
    {
        #region sample_jobs_rename_alias

        builder.AddQuartz(q => q.UseTypeLoader(types =>
            types.Map("Acme.Jobs.NightlyReport, Acme.Jobs", typeof(SendDailyReport))));

        #endregion
    }

    public static async ValueTask Reset(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_rename_reset

        await scheduler.ResetTriggerFromErrorState(
            new TriggerKey("daily-report"),
            cancellationToken);

        #endregion
    }
}
