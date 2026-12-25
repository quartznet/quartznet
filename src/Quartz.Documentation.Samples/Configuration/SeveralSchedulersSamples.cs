using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/several-schedulers.md.
/// </summary>
public static class SeveralSchedulersSamples
{
    public static void TwoSchedulers(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_configuration_several_schedulers_two

        // Program.cs
        builder.AddQuartz("notifications", q =>
        {
            q.UseDefaultThreadPool(maxConcurrency: 5);

            q.ScheduleJob<SendNotifications>(trigger => trigger
                .WithIdentity("send-notifications")
                .WithSimpleSchedule(TimeSpan.FromSeconds(30)));
        });

        builder.AddQuartz("reports", q =>
        {
            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
            });

            q.ScheduleJob<BuildReport>(trigger => trigger
                .WithIdentity("build-report")
                .WithCronSchedule("0 0 2 * * ?"));
        });

        // Starts and stops both
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    #region sample_configuration_several_schedulers_inject

    public sealed class ReportRequests(
        [FromKeyedServices("reports")] IScheduler scheduler)
    {
        public ValueTask RunNow(CancellationToken cancellationToken)
        {
            return scheduler.TriggerJob(
                new JobKey("build-report"),
                cancellationToken: cancellationToken);
        }
    }

    #endregion

    public static void FromConfiguration(IHostApplicationBuilder builder)
    {
        #region sample_configuration_several_schedulers_configuration

        // One scheduler for each entry of Quartz:Schedulers
        builder.AddQuartzSchedulers();

        #endregion
    }

    public static void ForAll(IHostApplicationBuilder builder)
    {
        #region sample_configuration_several_schedulers_all

        builder.Services.ConfigureAllQuartzSchedulers(q =>
            q.AddJobListener<LoggingJobListener>());

        #endregion
    }

    public static void OneStartsLater(IHostApplicationBuilder builder)
    {
        #region sample_configuration_several_schedulers_hosted

        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.AddQuartzHostedService("reports", options =>
            options.StartDelay = TimeSpan.FromMinutes(2));

        #endregion
    }

    public sealed class SendNotifications : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }

    public sealed class BuildReport : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }
}
