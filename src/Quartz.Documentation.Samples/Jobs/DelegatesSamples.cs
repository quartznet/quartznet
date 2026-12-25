using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/delegates.md.
/// </summary>
public static class DelegatesSamples
{
    public interface ISessions
    {
        ValueTask<int> PurgeExpired(CancellationToken cancellationToken);
    }

    public sealed class Program;

    public static void Schedule(IHostApplicationBuilder builder)
    {
        #region sample_jobs_delegates_schedule

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob(
            "purge-sessions",
            static async (
                ISessions sessions,
                ILogger<Program> logger,
                CancellationToken cancellationToken) =>
            {
                int purged = await sessions.PurgeExpired(cancellationToken);
                logger.LogInformation("Purged {Count} sessions", purged);
            },
            trigger => trigger.WithCronSchedule("0 0 * * * ?")));

        #endregion
    }

    public static void Configure(IHostApplicationBuilder builder)
    {
        #region sample_jobs_delegates_add

        builder.AddQuartz(q =>
        {
            q.AddJob(
                "send-digest",
                static (
                    IEmailSender email,
                    IJobExecutionContext context,
                    CancellationToken cancellationToken) => email.SendDigest(cancellationToken),
                job => job.DisallowConcurrentExecution());

            q.AddTrigger(trigger => trigger
                .ForJob("send-digest")
                .WithIdentity("send-digest-weekdays")
                .WithCronSchedule("0 0 7 ? * MON-FRI")
                .WithRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(5))));
        });

        #endregion
    }
}
