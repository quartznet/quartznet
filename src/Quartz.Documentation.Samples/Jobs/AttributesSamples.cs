using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/attributes.md. The generator runs over them as it does over an
/// application, so every job key here is unique in the project.
/// </summary>
public static class AttributesSamples
{
    public interface IFeed
    {
        ValueTask Import(CancellationToken cancellationToken);
    }

    #region sample_jobs_attributes_job

    // ImportPrices.cs
    [QuartzJob(Name = "import-prices", Group = "imports")]
    [CronTrigger("0 0 6 ? * MON-FRI", TimeZone = "Europe/Helsinki")]
    [CronTrigger("0 0 12 ? * SAT", Name = "import-prices-saturday")]
    public sealed class ImportPrices(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_jobs_attributes_register

        // Program.cs
        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    #region sample_jobs_attributes_interval

    [QuartzJob(Name = "poll-orders")]
    [SimpleTrigger("00:10:00")]
    public sealed class PollOrders(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    #region sample_jobs_attributes_configuration

    [QuartzJob(Name = "import-stock")]
    [CronTrigger("0 0 6 * * ?", ConfigurationKey = "Jobs:ImportStock:Cron")]
    public sealed class ImportStock(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    #region sample_jobs_attributes_behavior

    [QuartzJob(Name = "import-customers", RequestRecovery = true)]
    [CronTrigger("0 0 1 * * ?")]
    [DisallowConcurrentExecution]
    [RetryPolicy(3, "00:05:00")]
    [JobTimeout("00:30:00")]
    [ExecutionGroup("imports")]
    public sealed class ImportCustomers(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    public static void OneScheduler(IHostApplicationBuilder builder)
    {
        #region sample_jobs_attributes_scheduler

        builder.AddQuartz("reporting", q => q.AddDeclaredJobs());

        #endregion
    }

    #region sample_jobs_attributes_scheduler_job

    [QuartzJob(Name = "build-reports", Scheduler = "reporting")]
    [CronTrigger("0 0 5 * * ?")]
    public sealed class BuildReports(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    public static void Beside(IHostApplicationBuilder builder)
    {
        #region sample_jobs_attributes_beside

        builder.AddQuartz(q =>
        {
            q.AddDeclaredJobs();

            q.AddTrigger<ImportPrices>(trigger => trigger
                .ForJob("import-prices", "imports")
                .WithIdentity("import-prices-campaign", "imports")
                .StartAt(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero))
                .EndAt(new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero))
                .WithCronSchedule("0 0 * * * ?"));
        });

        #endregion
    }
}
