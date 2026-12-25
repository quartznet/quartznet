using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Start;

/// <summary>
/// Samples for docs/_content/docs/4.x/from-tickerq.md. The TickerQ calls are comments, because this
/// project does not reference TickerQ.
/// </summary>
public static class FromTickerQSamples
{
    public static void Declared(IHostApplicationBuilder builder)
    {
        #region sample_start_from_tickerq_register

        // Program.cs
        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    public static async ValueTask RunOnce(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_start_from_tickerq_once

        // await timeTickers.AddAsync<SendWelcomeEmail, string>(executionTime, email)
        await scheduler.ScheduleJob<SendWelcomeEmail, string>(
            "ada@example.com",
            TimeSpan.FromSeconds(30),
            cancellationToken: cancellationToken);

        #endregion
    }

    public static void Limits(IHostApplicationBuilder builder)
    {
        #region sample_start_from_tickerq_limits

        builder.AddQuartz(q =>
        {
            // scheduler.MaxConcurrency = 16
            q.UseDefaultThreadPool(maxConcurrency: 16);

            // maxConcurrency: 2 on the function, but counted over all servers
            q.UseExecutionLimits(limits =>
                limits.ForGroup("cleanup", maxConcurrent: 2, ExecutionLimitScope.Cluster));
        });

        #endregion
    }

    #region sample_start_from_tickerq_job

    // Cleanup.cs
    // 10.4: [TickerFunction("cleanup", "0 */6 * * *")]
    // 10.5: options.SeedCronTickers(crons => crons.Add("cleanup", "0 */6 * * *"))
    // Both: Retries = 3, RetryIntervals = [30, 120, 600]
    [QuartzJob(Name = "cleanup")]
    [CronTrigger("0 0 0/6 * * ?")]
    [RetryPolicy("00:00:30", "00:02:00", "00:10:00")]
    public sealed class Cleanup(ISessionStore sessions) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return sessions.DeleteExpired(cancellationToken);
        }
    }

    #endregion

    public sealed class SendWelcomeEmail : IJob<string>
    {
        public ValueTask Execute(IJobExecutionContext context, string input, CancellationToken cancellationToken = default) => default;
    }

    public interface ISessionStore
    {
        ValueTask DeleteExpired(CancellationToken cancellationToken = default);
    }
}
