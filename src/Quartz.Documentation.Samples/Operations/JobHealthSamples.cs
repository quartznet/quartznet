using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/job-health.md.
/// </summary>
public static class JobHealthSamples
{
    public static void Declare(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_job_health_declare

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseExecutionHistory();
            });

            q.AddJob<CloseLedger>(job => job
                .WithIdentity("close-ledger", "billing")
                .StoreDurably()
                .RequireSuccessWithin(TimeSpan.FromHours(26)));

            q.AddTrigger<CloseLedger>(trigger => trigger
                .ForJob("close-ledger", "billing")
                .WithIdentity("close-ledger-nightly", "billing")
                .WithCronSchedule("0 0 2 * * ?"));
        });

        #endregion
    }

    public static async Task Ask(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_job_health_ask

        List<JobHealth> jobs = await scheduler.GetJobHealth(
            cancellationToken: cancellationToken);

        foreach (JobHealth job in jobs)
        {
            string reasons = string.Join(", ", job.Reasons.Select(reason => reason.Kind));
            Console.WriteLine($"{job.Job} is {job.Status}: {reasons}");
        }

        #endregion
    }

    public static void Check(IHostApplicationBuilder builder)
    {
        #region sample_operations_job_health_check

        builder.Services.AddHealthChecks().AddQuartz(options =>
            options.RequireSuccessWithin(
                new JobKey("send-digest"),
                TimeSpan.FromHours(2),
                HealthStatus.Unhealthy));

        #endregion
    }

    public sealed class CloseLedger : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }
}
