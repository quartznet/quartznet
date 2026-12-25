using Microsoft.Extensions.Hosting;

using Quartz.Impl;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/schedule-only.md.
/// </summary>
public static class ScheduleOnlySamples
{
    public static void Observer(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_configuration_schedule_only_observer

        // Program.cs of the process that only schedules
        builder.AddQuartz(q =>
        {
            // The name of the scheduler that runs the jobs
            q.ConfigureScheduler(options => options.InstanceName = "orders");

            q.UseThreadPool<ZeroSizeThreadPool>();

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseClusterObserver();
            });
        });

        #endregion
    }
}
