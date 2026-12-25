using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/configuration.md.
/// </summary>
public static class ConfigurationSamples
{
    public static void InHost(string[] args)
    {
        #region sample_upgrade_configuration_host

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0 0 6 * * ?")));
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static async Task WithoutHost()
    {
        #region sample_upgrade_configuration_without_host

        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q => q
                .UseDefaultThreadPool(20)
                .ScheduleJob<SendDigest>(trigger => trigger
                    .WithIdentity("send-digest")
                    .WithCronSchedule("0 0 6 * * ?")))
            .Build();

        IScheduler scheduler = await factory.GetScheduler();
        await scheduler.Start();

        #endregion
    }

    private sealed class SendDigest : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
