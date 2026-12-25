using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Documentation.Samples.HttpApi;

/// <summary>
/// Samples for docs/_content/docs/4.x/http-api/index.md.
/// </summary>
public static class SetupSamples
{
    public static void Setup(string[] args)
    {
        #region sample_http_api_setup

        // Program.cs
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Services.AddAuthentication().AddJwtBearer();
        builder.Services.AddAuthorization();
        builder.Services.AddQuartzHttpApi();

        WebApplication app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapQuartzHttpApi().RequireAuthorization();

        app.Run();

        #endregion
    }

    public static void Roles(WebApplicationBuilder builder)
    {
        #region sample_http_api_setup_roles

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("QuartzOperators", policy => policy
                .RequireAuthenticatedUser()
                .RequireSchedulerRoles(roles =>
                {
                    roles.Viewers.Add("ops-viewer");
                    roles.Operators.Add("ops-operator");
                    roles.Administrators.Add("ops-admin");
                }));

        builder.Services.AddQuartzHttpApi(options =>
        {
            options.OperationAuthorizationPolicy = "QuartzOperators";
            options.IsJobTypeAllowed = jobType =>
                jobType.StartsWith("Acme.Jobs.", StringComparison.Ordinal);
        });

        #endregion
    }

    public static void ReadOnly(WebApplicationBuilder builder)
    {
        #region sample_http_api_setup_read_only

        builder.Services.AddQuartzHttpApi(options => options.ReadOnly = true);

        #endregion
    }
}

/// <summary>
/// Stands in for the Microsoft.AspNetCore.Authentication.JwtBearer package, which this project does not
/// reference. The pages tell the reader to add it.
/// </summary>
internal static class JwtBearerStandIn
{
    public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder) => builder;
}
