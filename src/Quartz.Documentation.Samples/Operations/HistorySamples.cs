using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/history.md.
/// </summary>
public static class HistorySamples
{
    public static void Database(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_history_database

        // Program.cs
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
            store.UseExecutionHistory();
        }));

        #endregion
    }

    public static void Memory(IHostApplicationBuilder builder)
    {
        #region sample_operations_history_memory

        builder.Services.AddQuartzExecutionHistory();

        #endregion
    }

    public static void Retention(IHostApplicationBuilder builder)
    {
        #region sample_operations_history_retention

        builder.Services.AddQuartzExecutionHistory(options =>
        {
            options.Retention = TimeSpan.FromDays(7);
            options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(30);
            options.MaxEntriesPerJob = 500;
            options.MaxEntriesPerScheduler = 50_000;
        });

        #endregion
    }

    public static async Task Read(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_history_read

        IExecutionHistoryStore? history =
            await scheduler.GetExecutionHistoryStore(cancellationToken);
        if (history is null)
        {
            return; // this scheduler keeps no history
        }

        PagedResult<ExecutionHistoryEntry> failures = await history.QueryExecutions(
            new ExecutionHistoryQuery
            {
                SchedulerName = scheduler.SchedulerName,
                Job = new JobKey("send-digest"),
                Results = [JobRunResult.Failed],
                Take = 20
            },
            cancellationToken);

        foreach (ExecutionHistoryEntry run in failures.Items)
        {
            Console.WriteLine($"{run.FiredAtUtc:u} {run.ExceptionMessage ?? run.Summary}");
        }

        #endregion
    }

    public static async Task Status(
        IExecutionHistoryStore history,
        IScheduler scheduler,
        CancellationToken cancellationToken)
    {
        #region sample_operations_history_status

        JobRunStatus? status = await history.GetJobRunStatus(
            scheduler.SchedulerName, new JobKey("send-digest"), cancellationToken);

        if (status is { ConsecutiveFailures: > 0 })
        {
            Console.WriteLine(
                $"Failed {status.ConsecutiveFailures} times in a row, "
                + $"last success {status.LastSucceededAtUtc:u}: {status.LastFailureMessage}");
        }

        #endregion
    }

    public static async Task Statistics(
        IExecutionHistoryStore history,
        IScheduler scheduler,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        #region sample_operations_history_statistics

        ExecutionStatistics statistics = await history.QueryExecutionStatistics(
            new ExecutionStatisticsQuery
            {
                SchedulerName = scheduler.SchedulerName,
                FiredFrom = timeProvider.GetUtcNow().AddDays(-1),
                BucketSize = TimeSpan.FromHours(1)
            },
            cancellationToken);

        foreach (ExecutionStatisticsBucket hour in statistics.Buckets)
        {
            Console.WriteLine(
                $"{hour.StartUtc:u} {hour.RunCount} runs, "
                + $"{hour.FailedCount} failed, p95 {hour.P95Duration}");
        }

        #endregion
    }

    public static async Task RankJobs(
        IExecutionHistoryStore history,
        IScheduler scheduler,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        #region sample_operations_history_job_ranking

        JobExecutionStatistics ranking = await history.QueryJobExecutionStatistics(
            new JobExecutionStatisticsQuery
            {
                SchedulerName = scheduler.SchedulerName,
                FiredFrom = timeProvider.GetUtcNow().AddDays(-7),
                Order = JobExecutionStatisticsOrder.MostFailures,
                Take = 5
            },
            cancellationToken);

        foreach (JobExecutionStatisticsEntry job in ranking.Jobs)
        {
            Console.WriteLine(
                $"{job.Job}: {job.FailedCount} of {job.RunCount} runs failed, "
                + $"{job.TotalDuration} in total");
        }

        #endregion
    }

    public static void RecordInput(IHostApplicationBuilder builder)
    {
        #region sample_operations_history_input

        builder.Services.AddQuartzExecutionHistory(options => options.RecordInput = true);

        #endregion
    }

    public static async Task RunAgain(
        IExecutionHistoryStore history,
        IScheduler scheduler,
        string entryId,
        CancellationToken cancellationToken)
    {
        #region sample_operations_history_run_again

        ExecutionHistoryEntry? failed = await history.GetExecution(
            scheduler.SchedulerName, entryId, cancellationToken);

        if (failed is { Input: { } input })
        {
            await scheduler.TriggerJob(
                new JobKey(failed.JobName, failed.JobGroup),
                new JobDataMap { [SchedulerConstants.JobInput] = input },
                cancellationToken);
        }

        #endregion
    }

    public static void WriteBehind(IHostApplicationBuilder builder)
    {
        #region sample_operations_history_write_behind

        builder.Services.AddQuartzExecutionHistory(options =>
            options.WriteBehindInterval = TimeSpan.FromSeconds(1));

        #endregion
    }
}
