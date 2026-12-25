using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/shutdown.md.
/// </summary>
public static class ShutdownSamples
{
    public static void Wait(IHostApplicationBuilder builder)
    {
        #region sample_operations_shutdown_wait

        // Program.cs
        builder.AddQuartz(q => q.ConfigureScheduler(options =>
            options.ShutdownJobInterruption = ShutdownJobInterruption.Always));

        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        // How long the host waits in all. The default is 30 seconds.
        builder.Services.Configure<HostOptions>(options =>
            options.ShutdownTimeout = TimeSpan.FromSeconds(60));

        #endregion
    }

    public static void HandBack(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_shutdown_hand_back

        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
                options.ShutdownJobInterruption = ShutdownJobInterruption.Always);

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options =>
                {
                    options.StoreJobDataAsStrings = true;
                    options.RecoverFiringsCancelledByShutdown = true;
                });
            });

            q.AddJob<ImportOrders>(job => job
                .WithIdentity("import-orders")
                .RequestRecovery()
                .StoreDurably());
        });

        #endregion
    }

    public sealed class ImportOrders : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default) => default;
    }
}
