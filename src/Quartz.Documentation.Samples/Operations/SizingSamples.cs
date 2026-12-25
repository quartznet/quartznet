namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/sizing.md.
/// </summary>
public static class SizingSamples
{
    public static void Pools(IQuartzBuilder q, string connectionString)
    {
        #region sample_operations_sizing_pools

        q.UseDefaultThreadPool(maxConcurrency: 20);

        q.UsePersistentStore(store =>
        {
            // 20 jobs, 3 for the scheduler, 1 for the history, and some to spare
            store.UseSqlServer($"{connectionString};Max Pool Size=30");
            store.UseClustering();
            store.UseExecutionHistory();
        });

        #endregion
    }

    public static void Batch(IQuartzBuilder q)
    {
        #region sample_operations_sizing_batch

        q.ConfigureScheduler(options =>
            options.BatchTriggerAcquisitionFireAheadTimeWindow = TimeSpan.FromSeconds(1));

        #endregion
    }

    public static async Task ManyJobs(
        IScheduler scheduler,
        IReadOnlyCollection<string> customers,
        CancellationToken cancellationToken)
    {
        #region sample_operations_sizing_many_jobs

        Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> schedule = [];

        foreach (string customer in customers)
        {
            IJobDetail job = JobBuilder.Create<SendStatement>()
                .WithIdentity(customer, "statements")
                .UsingJobData("customer", customer)
                .Build();

            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity(customer, "statements")
                .ForJob(job)
                .WithCronSchedule("0 0 6 1 * ?")
                .Build();

            schedule.Add(job, [trigger]);
        }

        await scheduler.ScheduleJobs(
            schedule,
            new ScheduleJobOptions { Replace = true },
            cancellationToken);

        #endregion
    }

    public sealed class SendStatement : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
