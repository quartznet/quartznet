using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Documentation.Samples.DashboardPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/dashboard/remote.md and database.md.
/// </summary>
public static class RemoteSamples
{
    public static void HttpTargets(WebApplicationBuilder builder)
    {
        #region sample_dashboard_remote_targets

        // The dashboard's Program.cs
        foreach (string worker in new[] { "worker-1", "worker-2" })
        {
            builder.Services.AddHttpClient(worker, client =>
            {
                client.BaseAddress = new Uri($"https://{worker}.internal/quartz-api/");
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.Add("X-Api-Key", builder.Configuration["ApiKey"]);
            });

            builder.Services.AddQuartzHttpClient(options =>
            {
                options.SchedulerName = "QuartzScheduler"; // its name in the worker
                options.HttpClientName = worker;
                options.Target = worker;
            });
        }

        builder.Services.AddQuartzDashboard(options =>
            options.AuthorizationPolicy = "SchedulerAdmins");

        #endregion
    }

    public static void AttachStore(WebApplicationBuilder builder, string connectionString)
    {
        #region sample_dashboard_database_attach

        // The dashboard's Program.cs
        builder.Services.AddQuartz();

        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "SchedulerAdmins";

            options.AttachStore("prod", store =>
            {
                // The same store settings as the nodes have
                store.UseSqlServer(connectionString);
                store.UseExecutionHistory();
            });
        });

        #endregion
    }
}
