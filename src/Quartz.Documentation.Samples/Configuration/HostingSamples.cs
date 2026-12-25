using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/hosting.md.
/// </summary>
public static class HostingSamples
{
    public static void Worker(string[] args)
    {
        #region sample_configuration_hosting_worker

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static void Web(string[] args)
    {
        #region sample_configuration_hosting_web

        // Program.cs
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        WebApplication app = builder.Build();
        app.Run();

        #endregion
    }

    public static void MoreTimeToStop(IHostApplicationBuilder builder)
    {
        #region sample_configuration_hosting_shutdown_timeout

        builder.Services.Configure<HostOptions>(options =>
            options.ShutdownTimeout = TimeSpan.FromMinutes(2));

        #endregion
    }

    public static void StartItYourself(IHostApplicationBuilder builder)
    {
        #region sample_configuration_hosting_auto_start

        builder.AddQuartzHostedService(options =>
        {
            options.AutoStart = false;
            options.WaitForJobsToComplete = true;
        });

        #endregion
    }

    #region sample_configuration_hosting_starter

    public sealed class SchedulerStarter(IScheduler scheduler)
    {
        public ValueTask OnBusConnected(CancellationToken cancellationToken)
        {
            return scheduler.Start(cancellationToken);
        }
    }

    #endregion

    public static void AroundTheLifecycle(IHostApplicationBuilder builder)
    {
        #region sample_configuration_hosting_lifecycle_registration

        // Program.cs
        builder.AddQuartzHostedService<WarmUpService>(options =>
            options.WaitForJobsToComplete = true);

        #endregion
    }

    #region sample_configuration_hosting_lifecycle

    // WarmUpService.cs
    public sealed class WarmUpService(
        IHostApplicationLifetime lifetime,
        IServiceProvider services,
        IOptionsMonitor<QuartzHostedServiceOptions> options,
        IReportCache cache)
        : QuartzHostedService(lifetime, services, options)
    {
        public override Task StartingAsync(CancellationToken cancellationToken)
        {
            return cache.Fill(cancellationToken);
        }
    }

    #endregion

    public static void AnotherSection(HostApplicationBuilder builder)
    {
        #region sample_configuration_hosting_section

        IConfigurationSection section = builder.Configuration.GetSection("Scheduling");

        builder.Services.AddQuartz(section, q => q.AddDeclaredJobs());

        #endregion
    }

    public interface IReportCache
    {
        Task Fill(CancellationToken cancellationToken);
    }
}
