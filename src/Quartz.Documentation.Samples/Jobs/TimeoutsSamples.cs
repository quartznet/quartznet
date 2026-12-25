using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/timeouts.md.
/// </summary>
public static class TimeoutsSamples
{
    public interface IFeed
    {
        ValueTask Import(CancellationToken cancellationToken);
    }

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_jobs_timeouts_register

        // Program.cs
        builder.AddQuartz(q => q.AddJobTimeout(TimeSpan.FromMinutes(5)));

        #endregion
    }

    #region sample_jobs_timeouts_attribute

    [JobTimeout("00:30:00")]
    public sealed class ImportFeed(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            // Without the token, nothing can stop the import
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    public static void OnTrigger(IHostApplicationBuilder builder)
    {
        #region sample_jobs_timeouts_trigger

        builder.AddQuartz(q => q.ScheduleJob<ImportFeed>(trigger => trigger
            .WithIdentity("import-feed-weekend")
            .WithCronSchedule("0 0 2 ? * SAT")
            .WithJobTimeout(TimeSpan.FromHours(2))));

        #endregion
    }

    #region sample_jobs_timeouts_listener

    public sealed class OverrunListener(ILogger<OverrunListener> logger) : IJobListener
    {
        public ValueTask JobWasExecuted(
            IJobExecutionContext context,
            JobExecutionException? jobException,
            CancellationToken cancellationToken = default)
        {
            if (jobException?.InnerException is JobTimeoutException e)
            {
                logger.LogError("{Job} took over {Limit}", context.JobDetail.Key, e.Timeout);
            }

            return ValueTask.CompletedTask;
        }
    }

    #endregion
}
