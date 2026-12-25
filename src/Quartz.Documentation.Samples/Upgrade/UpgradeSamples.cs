using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using OpenTelemetry.Metrics;

namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/: http-api.md, telemetry.md and schema/from-3x.md.
/// </summary>
public static class UpgradeSamples
{
    public static void Server(string[] args)
    {
        #region sample_upgrade_http_api_server

        // Program.cs of the application with the scheduler
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.AddQuartz(q => q.ConfigureScheduler(options =>
            options.InstanceName = "orders"));
        builder.Services.AddQuartzHostedService();
        builder.Services.AddQuartzHttpApi();

        WebApplication app = builder.Build();
        app.MapQuartzHttpApi().RequireAuthorization();
        app.Run();

        #endregion
    }

    public static void Client(IHostApplicationBuilder builder)
    {
        #region sample_upgrade_http_api_client

        // Program.cs of the application that controls it
        builder.Services.AddHttpClient("orders-scheduler", client =>
            client.BaseAddress = new Uri("https://orders.example.com/quartz-api/"));
        builder.Services.AddQuartzHttpClient(
            schedulerName: "orders",
            httpClientName: "orders-scheduler");

        #endregion
    }

    public static void NoTraceContext(IQuartzBuilder q)
    {
        #region sample_upgrade_telemetry_no_trace_context

        q.ConfigureScheduler(options => options.PropagateTraceContext = false);

        #endregion
    }

    public static void Metrics(IHostApplicationBuilder builder)
    {
        #region sample_upgrade_telemetry_metrics

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics.AddMeter("Quartz"));

        #endregion
    }

    public static async Task PauseGroup(IScheduler scheduler)
    {
        #region sample_upgrade_schema_pause_job_group

        await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("nightly"));

        #endregion
    }
}
