using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Documentation.Samples.DashboardPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/dashboard/index.md.
/// </summary>
public static class SetupSamples
{
    public static void Setup(string[] args)
    {
        #region sample_dashboard_index_setup

        // Program.cs
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        // Your app's own sign-in goes here: a cookie, OpenID Connect, Windows
        builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie();

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("SchedulerAdmins", policy => policy.RequireRole("scheduler-admin"));

        builder.Services.AddQuartzDashboard(options =>
            options.AuthorizationPolicy = "SchedulerAdmins");

        WebApplication app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapStaticAssets(); // the dashboard's styles and scripts
        app.MapQuartzDashboard();

        app.Run();

        #endregion
    }

    public static void Anonymous(WebApplication app)
    {
        #region sample_dashboard_index_anonymous

        app.MapQuartzDashboard().AllowAnonymous();

        #endregion
    }

    public static void Path(WebApplication app)
    {
        #region sample_dashboard_index_path

        app.MapQuartzDashboard("/admin/scheduler");

        #endregion
    }

    public static void ForwardedPrefix(WebApplication app)
    {
        #region sample_dashboard_index_forwarded_prefix

        // Before static files and routing
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedPrefix
        });
        app.UseRouting();

        #endregion
    }
}
