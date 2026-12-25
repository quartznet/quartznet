using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/startup.md.
/// </summary>
public static class StartupSamples
{
    public static void StopTheHost(IHostApplicationBuilder builder)
    {
        #region sample_operations_startup_stop_host

        // Program.cs
        builder.AddQuartzHostedService(options =>
        {
            options.WaitForJobsToComplete = true;
            options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost;
        });

        #endregion
    }

    public static void StartItYourself(IHostApplicationBuilder builder)
    {
        #region sample_operations_startup_auto_start

        builder.AddQuartzHostedService(options =>
        {
            options.WaitForJobsToComplete = true;
            options.AutoStart = false;
        });

        #endregion
    }

    #region sample_operations_startup_start_later

    public sealed class MessageBusConnected(IScheduler scheduler)
    {
        public async ValueTask Handle(CancellationToken cancellationToken)
        {
            await scheduler.Start(cancellationToken);
        }
    }

    #endregion
}
