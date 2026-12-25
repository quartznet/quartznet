using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Integrations;

/// <summary>
/// Samples for docs/_content/docs/4.x/integrations/aspire/.
/// </summary>
public static class AspireSamples
{
    public static void Worker(string[] args)
    {
        #region sample_integrations_aspire_web_worker

        // Program.cs
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartzPersistentStore("quartz");
        builder.AddQuartz();
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        WebApplication app = builder.Build();
        app.MapHealthChecks("/health");
        app.Run();

        #endregion
    }

    public static void Settings(IHostApplicationBuilder builder)
    {
        #region sample_integrations_aspire_settings

        builder.AddQuartzPersistentStore("quartz", settings =>
        {
            settings.Provider = DataSourceOptions.Providers.Npgsql;
            settings.Clustered = true;
        });

        #endregion
    }

    public static void Standby(WebApplication app)
    {
        #region sample_integrations_aspire_standby

        app.MapHealthChecks("/health", new HealthCheckOptions
        {
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
            }
        });

        #endregion
    }

    public static void Agent(IHostApplicationBuilder builder)
    {
        #region sample_integrations_aspire_agent

        builder.AddQuartz(q => q.UseDashboardAgent());

        #endregion
    }

    public static void TwoSchedulers(IHostApplicationBuilder builder)
    {
        #region sample_aspire_two_schedulers

        builder.AddQuartz("orders");
        builder.AddQuartz("billing");

        builder.AddQuartzPersistentStore("orders-db", settings => settings.SchedulerName = "orders");
        builder.AddQuartzPersistentStore("billing-db", settings => settings.SchedulerName = "billing");

        #endregion
    }
}
