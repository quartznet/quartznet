using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.DashboardPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/dashboard/agent.md.
/// </summary>
public static class AgentSamples
{
    /// <summary>Stands in for what the host authenticates machines with: a managed identity, an OIDC client.</summary>
    public interface IMachineCredential
    {
        ValueTask<string?> GetToken(string scope, CancellationToken cancellationToken = default);
    }

    public static void Accept(WebApplicationBuilder builder)
    {
        #region sample_dashboard_agent_accept

        // The dashboard's Program.cs
        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "SchedulerAdmins";
            options.AcceptAgents(agents =>
                agents.Tokens.Primary = builder.Configuration["Dashboard:AgentToken"]);
        });

        #endregion
    }

    public static void Worker(HostApplicationBuilder builder)
    {
        #region sample_dashboard_agent_dial

        // The worker's Program.cs
        builder.AddQuartz(q =>
        {
            q.AddDeclaredJobs();
            q.UseDashboardAgent(); // reads Quartz:DashboardAgent
        });
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    public static void Limits(HostApplicationBuilder builder)
    {
        #region sample_dashboard_agent_limits

        builder.AddQuartz(q => q.UseDashboardAgent(agent =>
        {
            // Pause, resume, run and interrupt, but no edits and no deletes
            agent.MaxAccess = SchedulerAccess.Operate;

            // Refuse single operations by name
            agent.IsOperationAllowed = operation => operation is not "Standby";
        }));

        #endregion
    }

    public static void JobTypes(HostApplicationBuilder builder)
    {
        #region sample_dashboard_agent_job_types

        builder.AddQuartz(q => q.UseDashboardAgent(agent =>
            agent.IsJobTypeAllowed = name =>
                name.StartsWith("Acme.Jobs.", StringComparison.Ordinal)));

        #endregion
    }

    public static void HubPolicy(WebApplicationBuilder builder)
    {
        #region sample_dashboard_agent_policy

        // The dashboard's Program.cs
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("Agents", policy => policy.RequireRole("quartz-agent"));

        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "SchedulerAdmins";
            options.AcceptAgents(agents => agents.AuthorizationPolicy = "Agents");
        });

        #endregion
    }

    public static void HostCredential(HostApplicationBuilder builder, IMachineCredential credential)
    {
        #region sample_dashboard_agent_credential

        // The worker's Program.cs
        builder.AddQuartz(q => q.UseDashboardAgent(agent =>
            agent.AccessTokenProvider = cancellationToken =>
                credential.GetToken("api://quartz-dashboard/.default", cancellationToken)));

        #endregion
    }

    public static void Proxy(HostApplicationBuilder builder)
    {
        #region sample_dashboard_agent_proxy

        builder.AddQuartz(q => q.UseDashboardAgent(agent =>
            agent.ConfigureConnection = connection =>
                connection.Proxy = new WebProxy("http://proxy.internal:3128")));

        #endregion
    }
}
