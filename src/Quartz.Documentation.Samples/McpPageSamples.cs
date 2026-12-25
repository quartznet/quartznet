using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Documentation.Samples.HttpApi;

namespace Quartz.Documentation.Samples;

/// <summary>
/// Samples for docs/_content/docs/4.x/mcp.md.
/// </summary>
public static class McpPageSamples
{
    public static void Setup(string[] args)
    {
        #region sample_mcp_page_setup

        // Program.cs
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Services.AddAuthentication().AddJwtBearer();
        builder.Services.AddAuthorization();
        builder.Services.AddQuartzMcp();

        WebApplication app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapQuartzMcp().RequireAuthorization();

        app.Run();

        #endregion
    }

    public static void Changes(WebApplicationBuilder builder)
    {
        #region sample_mcp_page_changes

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("QuartzOperators", policy => policy
                .RequireAuthenticatedUser()
                .RequireSchedulerRoles(roles =>
                {
                    roles.Viewers.Add("ops-viewer");
                    roles.Operators.Add("ops-operator");
                    roles.Administrators.Add("ops-admin");
                }));

        builder.Services.AddQuartzMcp(options =>
        {
            options.ReadOnly = false;
            options.OperationAuthorizationPolicy = "QuartzOperators";
        });

        #endregion
    }

    public static void KeyRing(WebApplicationBuilder builder)
    {
        #region sample_mcp_page_key_ring

        builder.Services.AddDataProtection()
            .SetApplicationName("ops-scheduler")
            .PersistKeysToFileSystem(new DirectoryInfo("/var/lib/ops-scheduler/keys"));

        #endregion
    }
}
