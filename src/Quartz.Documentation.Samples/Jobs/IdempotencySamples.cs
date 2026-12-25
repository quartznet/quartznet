using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/idempotency.md.
/// </summary>
public static class IdempotencySamples
{
    public interface IBilling
    {
        ValueTask ChargeOnce(string key, CancellationToken cancellationToken);
    }

    #region sample_jobs_idempotency_key

    public sealed class ChargeSubscriptions(IBilling billing) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            FiringOccurrence occurrence = context.GetOccurrence();
            string key = $"{context.JobDetail.Key}:{occurrence.OccurrenceUtc:O}";

            // Writes the key and the charge in one transaction.
            // A unique index on the key refuses the second attempt.
            await billing.ChargeOnce(key, cancellationToken);
        }
    }

    #endregion

    public static void Recovery(IHostApplicationBuilder builder)
    {
        #region sample_jobs_idempotency_recovery

        builder.AddQuartz(q => q.ScheduleJob<ChargeSubscriptions>(
            trigger => trigger
                .WithIdentity("charge-subscriptions")
                .WithCronSchedule("0 0 4 1 * ?"),
            job => job
                .WithIdentity("charge-subscriptions")
                .RequestRecovery()));

        #endregion
    }

    public static void Recovering(IJobExecutionContext context, ILogger logger)
    {
        #region sample_jobs_idempotency_recovering

        if (context.Recovering)
        {
            logger.LogWarning("Repeating a run of {Trigger}", context.RecoveringTriggerKey);
        }

        #endregion
    }

    public static void HandBack(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_jobs_idempotency_hand_back

        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
                options.ShutdownJobInterruption = ShutdownJobInterruption.WhenWaitingForJobs);

            q.UsePersistentStore(store =>
            {
                store.UsePostgres(connectionString);
                store.ConfigureStore(options =>
                    options.RecoverFiringsCancelledByShutdown = true);
            });
        });

        #endregion
    }
}
