using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.Diagnostics;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/without-a-host.md.
/// </summary>
public static class WithoutAHostSamples
{
    public static async Task Program()
    {
        #region sample_configuration_without_a_host_program

        // Program.cs
        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q =>
            {
                q.UseDefaultThreadPool(maxConcurrency: 5);
                q.ScheduleJob<SendDigest>(trigger => trigger
                    .WithIdentity("send-digest")
                    .WithCronSchedule("0 0 7 ? * MON-FRI"));
            })
            .Build();

        IScheduler scheduler = await factory.GetScheduler();
        await scheduler.Start();

        Console.WriteLine("Press Enter to stop");
        Console.ReadLine();

        await scheduler.Shutdown(waitForJobsToComplete: true);

        #endregion
    }

    public static async Task ForTheProcess()
    {
        #region sample_configuration_without_a_host_build_scheduler

        IScheduler scheduler = await QuartzSchedulerBuilder
            .Create(q => q.AddDeclaredJobs())
            .BuildScheduler();

        #endregion
    }

    public static void Services()
    {
        #region sample_configuration_without_a_host_services

        QuartzSchedulerBuilder builder = QuartzSchedulerBuilder.Create(q =>
        {
            q.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
            q.Services.AddLogging(logging => logging.AddConsole());

            q.AddDeclaredJobs();
        });

        #endregion
    }

    public static void Logging(ILoggerFactory loggerFactory)
    {
        #region sample_configuration_without_a_host_log_provider

        LogProvider.SetLogProvider(loggerFactory);

        #endregion
    }

    public static async Task FromAFile()
    {
        #region sample_configuration_without_a_host_configuration

        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json")
            .AddEnvironmentVariables()
            .Build();

        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q => q.AddDeclaredJobs())
            .UseConfiguration(configuration.GetSection("Quartz"))
            .Build();

        #endregion
    }

    public sealed class SendDigest(IEmailSender email) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return email.SendDigest(cancellationToken);
        }
    }

    public sealed class SmtpEmailSender : IEmailSender
    {
        public ValueTask SendDigest(CancellationToken cancellationToken = default) => default;
    }
}
