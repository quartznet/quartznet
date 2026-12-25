using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Start;

/// <summary>
/// Samples for docs/_content/docs/4.x/from-hangfire.md. The Hangfire calls are comments, because this
/// project does not reference Hangfire.
/// </summary>
public static class FromHangfireSamples
{
    public static async ValueTask RunOnce(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_start_from_hangfire_once

        // BackgroundJob.Enqueue<IMailer>(mailer => mailer.SendWelcome("ada@example.com"))
        await scheduler.ScheduleJob<SendWelcomeEmail, string>(
            "ada@example.com",
            TimeSpan.Zero,
            cancellationToken: cancellationToken);

        // BackgroundJob.Schedule<IMailer>(mailer => …, TimeSpan.FromDays(1))
        ScheduledOneOffJob tomorrow = await scheduler.ScheduleJob<SendWelcomeEmail, string>(
            "ada@example.com",
            TimeSpan.FromDays(1),
            cancellationToken: cancellationToken);

        // BackgroundJob.Delete(jobId)
        await scheduler.UnscheduleJob(tomorrow.TriggerKey, cancellationToken);

        #endregion
    }

    public static void Recurring(IHostApplicationBuilder builder)
    {
        #region sample_start_from_hangfire_recurring

        // RecurringJob.AddOrUpdate<Importer>("nightly-import", importer => importer.Run(), "0 2 * * *")
        builder.AddQuartz(q =>
        {
            q.UseDefaultTimeZone(TimeZoneInfo.Utc);

            q.ScheduleJob<NightlyImport>(trigger => trigger
                .WithIdentity("nightly-import")
                .WithCronSchedule("0 0 2 * * ?"));
        });

        #endregion
    }

    public static void Retry(IHostApplicationBuilder builder)
    {
        #region sample_start_from_hangfire_retry

        builder.AddQuartz(q => q.UseDefaultRetryPolicy(RetryPolicy.Exponential(
            maxAttempts: 10,
            initialDelay: TimeSpan.FromSeconds(15),
            factor: 2,
            maxDelay: TimeSpan.FromHours(1),
            jitter: 0.2)));

        #endregion
    }

    public static void Queues(IHostApplicationBuilder builder)
    {
        #region sample_start_from_hangfire_queues

        builder.AddQuartz(q =>
        {
            // [Queue("reports")]
            q.ScheduleJob<MonthlyReport>(trigger => trigger
                .WithIdentity("monthly-report")
                .WithCronSchedule("0 0 3 1 * ?")
                .WithExecutionGroup("reports"));

            // BackgroundJobServerOptions.Queues: this server runs nothing else
            q.ServeExecutionGroups("reports");

            // At most two at a time, counted over all servers
            q.UseExecutionLimits(limits =>
                limits.ForGroup("reports", maxConcurrent: 2, ExecutionLimitScope.Cluster));
        });

        #endregion
    }

    #region sample_start_from_hangfire_job

    // SendWelcomeEmail.cs
    public sealed class SendWelcomeEmail(IMailer mailer) : IJob<string>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            string email,
            CancellationToken cancellationToken = default)
        {
            return mailer.SendWelcome(email, cancellationToken);
        }
    }

    #endregion

    public sealed class NightlyImport : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    public sealed class MonthlyReport : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    public interface IMailer
    {
        ValueTask SendWelcome(string email, CancellationToken cancellationToken = default);
    }
}
