using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for <c>docs/_content/docs/4.x/upgrade/4.N.md</c>, the pages of the 4.x releases.
/// </summary>
public static class ReleasesSamples
{
    public static void KeepSingleAcquisition(IHostApplicationBuilder builder)
    {
        #region sample_upgrade_4_3_batch_size

        builder.AddQuartz(q => q.ConfigureScheduler(options => options.MaxBatchSize = 1));

        #endregion
    }

    public static void KeepVersion43Behavior(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_upgrade_4_4_keep_behavior

        builder.AddQuartz(q =>
        {
            // Record exceptions as span events, whatever the environment variable says
            q.ConfigureScheduler(options => options.RecordExceptionSpanEvents = true);

            q.UsePersistentStore(store =>
            {
                store.UsePostgres(connectionString);

                // Never put a trigger that fails to fire in the Error state
                store.ConfigureStore(options => options.MaxConsecutiveFireFailures = 0);
            });
        });

        #endregion
    }

    public static void AuditCronExpressions(IEnumerable<string> expressions)
    {
        #region sample_upgrade_4_10_cron_audit

        foreach (string expression in expressions)
        {
            if (!CronExpression.TryParse(expression, out _))
            {
                Console.WriteLine($"Refused: {expression}");
            }
        }

        #endregion
    }
}

#region sample_upgrade_4_11_timeout_listener

public sealed class TimeoutListener(ILogger<TimeoutListener> logger) : IJobListener
{
    public string Name => "timeouts";

    public ValueTask JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken = default)
    {
        if (jobException?.InnerException is JobTimeoutException timeout)
        {
            logger.LogWarning("Stopped after {Timeout}", timeout.Timeout);
        }

        return ValueTask.CompletedTask;
    }
}

#endregion
