using System.Collections.Concurrent;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.HowTos;

/// <summary>
/// Samples for docs/documentation/quartz-4.x/how-tos/job-outcomes.md.
/// </summary>
public sealed class JobOutcomesSamples
{
    #region sample_job_outcome_report

    public sealed class ReleaseStaleReservationsJob : IJob
    {
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            int scanned = await CountReservations(cancellationToken);
            int released = await ReleaseStale(cancellationToken);

            // A run that found nothing to do is a success, recorded as Skipped.
            context.Result = released == 0
                ? JobRunReport.Skipped("no stale reservations").With("scanned", scanned)
                : JobRunReport.Succeeded($"released {released}").With("scanned", scanned).With("released", released);
        }

        private static ValueTask<int> CountReservations(CancellationToken cancellationToken) => new(1200);

        private static ValueTask<int> ReleaseStale(CancellationToken cancellationToken) => new(0);
    }

    #endregion

    #region sample_job_outcome_items

    [DisallowConcurrentExecution]
    public sealed class SendInvoicesJob(ITenantDirectory tenants, IInvoiceSender invoices) : IJob
    {
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            ConcurrentBag<JobRunItem> items = [];

            try
            {
                await Parallel.ForEachAsync(
                    await tenants.List(cancellationToken),
                    new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
                    async (tenant, token) =>
                    {
                        try
                        {
                            int sent = await invoices.Send(tenant, token);
                            items.Add(sent == 0 ? JobRunItem.Skipped(tenant, "no invoices due") : JobRunItem.Succeeded(tenant, $"{sent} sent"));
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            // One tenant's failure is that tenant's item, not the run's exception.
                            items.Add(JobRunItem.Failed(tenant, e.Message));
                        }
                    });
            }
            finally
            {
                // Failed when any tenant failed, otherwise Succeeded, otherwise Skipped. Set even when the run is
                // cancelled, which the history records as Cancelled with the tenants it finished.
                context.Result = JobRunReport.FromItems(items, "nightly invoices");
            }
        }
    }

    public interface ITenantDirectory
    {
        ValueTask<IReadOnlyList<string>> List(CancellationToken cancellationToken);
    }

    public interface IInvoiceSender
    {
        ValueTask<int> Send(string tenant, CancellationToken cancellationToken);
    }

    #endregion

    public static void ReportingASuccessWithItems(IJobExecutionContext context, List<JobRunItem> items)
    {
        #region sample_job_outcome_items_success

        // Recorded and shown all the same, and the job's status and health stay green.
        context.Result = JobRunReport.Succeeded("nightly invoices") with { Items = items };

        #endregion
    }

    public static void KeepingHistoryByResult(IHostApplicationBuilder builder)
    {
        #region sample_job_outcome_retention

        builder.Services.AddQuartzExecutionHistory(options =>
        {
            options.Retention = TimeSpan.FromDays(1);
            options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(30);
            options.RetentionByResult[JobRunResult.Skipped] = TimeSpan.FromHours(1);
            options.MisfireRetention = TimeSpan.FromDays(7);

            // A job that runs every second keeps its latest 100 runs, and every failure.
            options.MaxEntriesPerJob = 100;
            options.MaxEntriesPerScheduler = 20_000;
        });

        #endregion
    }

    public static void RecordingInputs(IHostApplicationBuilder builder)
    {
        #region sample_job_outcome_record_input

        builder.Services.AddQuartzExecutionHistory(options =>
        {
            // Off by default: an input can hold secrets, and the history keeps it as plain text.
            options.RecordInput = true;
            options.MaxInputBytes = 64 * 1024;
        });

        #endregion
    }

    public static async Task RunningAFailureAgain(IScheduler scheduler, IExecutionHistoryStore history, string entryId)
    {
        #region sample_job_outcome_run_again

        ExecutionHistoryEntry? failed = await history.GetExecution(scheduler.SchedulerName, entryId);
        if (failed is null)
        {
            return;
        }

        // The input is the string the scheduler stored, so it goes back as it is. No input: the job's own data.
        JobDataMap? data = failed.Input is { } input ? new JobDataMap { [SchedulerConstants.JobInput] = input } : null;
        await scheduler.TriggerJob(new JobKey(failed.JobName, failed.JobGroup), data);

        #endregion
    }

    public static async Task ReachingTheHistory(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_job_outcome_history_store

        // The store the scheduler's recorder writes, or null when the scheduler keeps no history.
        IExecutionHistoryStore? history = await scheduler.GetExecutionHistoryStore(cancellationToken);
        if (history is null)
        {
            return;
        }

        // The store can hold other schedulers' rows, so every read names this one.
        PagedResult<ExecutionHistoryEntry> latest = await history.QueryExecutions(
            new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Take = 20 },
            cancellationToken);

        #endregion

        _ = latest;
    }

    public static async Task ReadingAStatus(IExecutionHistoryStore history, string schedulerName)
    {
        #region sample_job_outcome_status

        JobRunStatus? status = await history.GetJobRunStatus(schedulerName, new JobKey("release-stale", "billing"));
        if (status is { ConsecutiveFailures: > 0 })
        {
            Console.WriteLine($"failing {status.ConsecutiveFailures}x since {status.LastSucceededAtUtc}: {status.LastFailureMessage}");
        }

        PagedResult<JobRunStatus> failing = await history.QueryJobRunStatuses(
            new JobRunStatusQuery { SchedulerName = schedulerName, Failing = true });

        #endregion

        _ = failing;
    }

    public static async Task ReadingTriggerStatuses(IExecutionHistoryStore history, string schedulerName)
    {
        #region sample_trigger_run_status

        // One read for every trigger a page lists, as the dashboard's Triggers listing makes it.
        PagedResult<TriggerRunStatus> statuses = await history.QueryTriggerRunStatuses(new TriggerRunStatusQuery
        {
            SchedulerName = schedulerName,
            Triggers = [new TriggerKey("hourly", "billing"), new TriggerKey("nightly", "billing")]
        });

        foreach (TriggerRunStatus status in statuses.Items)
        {
            if (status.ConsecutiveFailures > 0)
            {
                Console.WriteLine($"{status.Trigger} failing {status.ConsecutiveFailures}x: {status.LastFailureMessage}");
            }
        }

        #endregion
    }

    public static void DeclaringASuccessWindow(IHostApplicationBuilder builder)
    {
        #region sample_job_outcome_declared_window

        builder.Services.AddQuartz(q =>
        {
            // Degraded once the reservations have not been released for two hours.
            q.AddJob<ReleaseStaleReservationsJob>(job => job
                .WithIdentity("release-stale", "billing")
                .StoreDurably()
                .RequireSuccessWithin(TimeSpan.FromHours(2)));
        });

        #endregion
    }

    public static async Task ListingTheJobsThatNeedAttention(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_job_outcome_job_health

        List<JobHealth> needAttention = await scheduler.GetJobHealth(cancellationToken: cancellationToken);
        foreach (JobHealth job in needAttention)
        {
            // Failing, TriggerInError for each trigger in ERROR, NoSuccessWithin once its window has passed.
            string why = string.Join(", ", job.Reasons.Select(reason => reason.Kind));
            Console.WriteLine($"{job.Job} is {job.Status}: {why}");
        }

        #endregion
    }

    public static void AlertingWhenAJobStopsSucceeding(IHostApplicationBuilder builder)
    {
        #region sample_job_outcome_health_check

        builder.Services.AddQuartzExecutionHistory();
        builder.Services.AddHealthChecks().AddQuartz(options =>
        {
            // Degraded once the nightly report has not succeeded for 26 hours.
            options.RequireSuccessWithin(new JobKey("nightly-report", "reports"), TimeSpan.FromHours(26));

            // Unhealthy, so the node leaves the rotation, once the ledger has not closed for 90 minutes.
            options.RequireSuccessWithin(new JobKey("ledger-close", "billing"), TimeSpan.FromMinutes(90), HealthStatus.Unhealthy);
        });

        #endregion
    }

    public static async Task FilteringTheHistory(IExecutionHistoryStore history, string schedulerName, DateTimeOffset since)
    {
        #region sample_job_outcome_query

        PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = schedulerName,
            Job = new JobKey("release-stale", "billing"),
            FiredFrom = since,
            Results = [JobRunResult.Failed, JobRunResult.Cancelled]
        });

        foreach (ExecutionHistoryEntry row in page.Items)
        {
            // EffectiveResult answers for rows written before 4.4, which carry no Result.
            Console.WriteLine($"{row.FiredAtUtc:O} {row.EffectiveResult} {row.Summary} {row.MetricsJson}");
        }

        #endregion
    }

    public static async Task ReadingOneFiringsOutcome(IExecutionHistoryStore history, string schedulerName, string fireInstanceId)
    {
        #region sample_job_outcome_by_firing

        // fireInstanceId came from IJobExecutionContext.FireInstanceId, JobProgressChanged or QueryFireInstances.
        PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery
        {
            SchedulerName = schedulerName,
            FireInstanceId = fireInstanceId
        });

        if (page.Items.FirstOrDefault() is { } outcome)
        {
            Console.WriteLine($"{outcome.EffectiveResult} after {outcome.Duration}: {outcome.Summary ?? outcome.ExceptionMessage}");
        }

        #endregion
    }

    public static async Task CountingRunsOverTime(IExecutionHistoryStore history, string schedulerName, DateTimeOffset since)
    {
        #region sample_job_outcome_statistics

        ExecutionStatistics statistics = await history.QueryExecutionStatistics(new ExecutionStatisticsQuery
        {
            SchedulerName = schedulerName,
            Job = new JobKey("release-stale", "billing"),
            FiredFrom = since,
            BucketSize = TimeSpan.FromHours(1)
        });

        foreach (ExecutionStatisticsBucket bucket in statistics.Buckets)
        {
            // One bucket per hour that holds a run, oldest first.
            Console.WriteLine($"{bucket.StartUtc:O} {bucket.RunCount} runs, {bucket.FailedCount} failed, p95 {bucket.P95Duration}");
        }

        #endregion
    }
}
