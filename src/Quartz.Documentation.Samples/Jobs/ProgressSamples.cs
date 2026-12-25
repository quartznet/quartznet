using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/progress.md.
/// </summary>
public static class ProgressSamples
{
    public interface ICatalog
    {
        ValueTask ExportPage(int page, CancellationToken cancellationToken);
    }

    #region sample_jobs_progress_report

    public sealed class ExportCatalog(ICatalog catalog) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            const int pages = 40;
            for (int page = 1; page <= pages; page++)
            {
                await catalog.ExportPage(page, cancellationToken);
                context.ReportProgress(page * 100 / pages, $"page {page} of {pages}");
            }
        }
    }

    #endregion

    public static async ValueTask Read(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_progress_read

        PagedResult<FireInstance> running = await scheduler.QueryFireInstances(
            new FireInstanceQuery(),
            cancellationToken);

        foreach (FireInstance run in running.Items)
        {
            Console.WriteLine($"{run.JobKey}: {run.Progress}% {run.ProgressMessage}");
        }

        #endregion
    }

    #region sample_jobs_progress_listener

    public sealed class ProgressFeed(ILogger<ProgressFeed> logger) : IJobListener
    {
        public ValueTask JobProgressChanged(
            IJobExecutionContext context,
            FireInstanceProgress progress,
            CancellationToken cancellationToken = default)
        {
            logger.LogInformation("{Job}: {Percent}%", context.JobDetail.Key, progress.Percent);
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static void Capture(IHostApplicationBuilder builder)
    {
        #region sample_jobs_progress_capture

        builder.AddQuartz(q => q.UseExecutionLogCapture());

        #endregion
    }

    public static async ValueTask ReadLog(
        IScheduler scheduler,
        string entryId,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_progress_read_log

        IExecutionHistoryStore? history =
            await scheduler.GetExecutionHistoryStore(cancellationToken);

        if (history is not null)
        {
            ExecutionHistoryEntry? run = await history.GetExecution(
                scheduler.SchedulerName,
                entryId,
                cancellationToken);
            Console.WriteLine(run?.Log);
        }

        #endregion
    }
}
