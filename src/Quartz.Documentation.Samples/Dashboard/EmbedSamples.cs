using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Documentation.Samples.DashboardPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/dashboard/embed.md.
/// </summary>
public static class EmbedSamples
{
    public static void BesideYourPages(WebApplicationBuilder builder)
    {
        #region sample_dashboard_embed_application

        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "SchedulerAdmins";
            options.DashboardPath = "/admin/scheduler";
            options.ApplicationPath = "/admin";       // where "Back to Acme admin" leads
            options.ApplicationName = "Acme admin";   // also ends every tab title
        });

        #endregion
    }

    public static void InYourLayoutServices(WebApplicationBuilder builder)
    {
        #region sample_dashboard_embed_layout_services

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddQuartzDashboard(options =>
            options.AuthorizationPolicy = "SchedulerAdmins");

        #endregion
    }

    public static void InYourLayout(WebApplication app)
    {
        #region sample_dashboard_embed_layout

        app.UseAntiforgery();
        app.MapStaticAssets();

        RazorComponentsEndpointConventionBuilder blazor = app
            .MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        app.MapQuartzDashboard(blazor);

        #endregion
    }
}
