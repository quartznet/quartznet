using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/retries.md.
/// </summary>
public static class RetriesSamples
{
    public interface IFeed
    {
        ValueTask Import(CancellationToken cancellationToken);
    }

    #region sample_jobs_retries_attribute

    // Waits 30s, 1m, 2m, 4m and 8m, each up to 20% shorter or longer
    [RetryPolicy(5, "00:00:30", 2, MaxDelay = "00:10:00", Jitter = 0.2)]
    public sealed class ImportFeed(IFeed feed) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return feed.Import(cancellationToken);
        }
    }

    #endregion

    public static void Policies(IHostApplicationBuilder builder)
    {
        #region sample_jobs_retries_trigger

        builder.AddQuartz(q =>
        {
            // for every trigger that has no policy from itself or its job
            q.UseDefaultRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(1)));

            // for this trigger only
            q.ScheduleJob<ImportFeed>(trigger => trigger
                .WithIdentity("import-feed-nightly")
                .WithCronSchedule("0 0 2 * * ?")
                .WithRetryPolicy(RetryPolicy.Explicit(
                    TimeSpan.FromSeconds(10),
                    TimeSpan.FromMinutes(1),
                    TimeSpan.FromHours(1))));
        });

        #endregion
    }

    #region sample_jobs_retries_never

    [RetryPolicy(0)]
    public sealed class ChargeCard : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            // ...
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    #region sample_jobs_retries_permanent

    public sealed class ImportPriceList(IFeed feed) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await feed.Import(cancellationToken);
            }
            catch (FormatException e)
            {
                // The file is broken, and trying again will not repair it
                context.Result = JobRunReport.Failed(e.Message);
            }
        }
    }

    #endregion

    #region sample_jobs_retries_listener

    public sealed class GaveUpListener(ILogger<GaveUpListener> logger) : ITriggerListener
    {
        public ValueTask TriggerRetriesExhausted(
            ITrigger trigger,
            IJobExecutionContext context,
            JobExecutionException exception,
            CancellationToken cancellationToken = default)
        {
            logger.LogError(
                exception,
                "{Job} gave up after {Retries} retries",
                context.JobDetail.Key,
                context.RetryAttempt);
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_jobs_retries_listener_register

        builder.AddQuartz(q => q.AddTriggerListener<GaveUpListener>());

        #endregion
    }

    public static async ValueTask Change(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_retries_change

        await scheduler.UpdateTriggerDetails(
            new TriggerKey("import-feed-nightly"),
            new TriggerDetailsUpdate()
                .WithRetryPolicy(RetryPolicy.Fixed(5, TimeSpan.FromMinutes(2))),
            cancellationToken);

        #endregion
    }

    public interface IPublisher
    {
        ValueTask Publish(CancellationToken cancellationToken);
    }

    public static async ValueTask Refire(
        IPublisher publisher,
        IJobExecutionContext context,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_retries_refire

        try
        {
            await publisher.Publish(cancellationToken);
        }
        catch (HttpRequestException e) when (context.RefireCount < 3)
        {
            throw new JobExecutionException(e) { RefireImmediately = true };
        }

        #endregion
    }
}
