using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/security.md.
/// </summary>
public static class SecuritySamples
{
    public static void Policies(WebApplicationBuilder builder)
    {
        #region sample_operations_security_policies

        // Program.cs
        builder.Services.AddAuthorizationBuilder()
            // People, signed in with the application's own scheme
            .AddPolicy("QuartzVisitors", policy => policy.RequireAuthenticatedUser())
            // Scripts and AI agents, with a bearer token only
            .AddPolicy("QuartzMachines", policy => policy
                .AddAuthenticationSchemes("Bearer")
                .RequireAuthenticatedUser())
            // What each of them may do
            .AddPolicy("QuartzRoles", policy => policy.RequireSchedulerRoles(roles =>
            {
                roles.Viewers.Add("ops-readonly");
                roles.Operators.Add("ops-oncall");
                roles.Administrators.Add("ops-admin");
            }));

        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "QuartzVisitors";
            options.OperationAuthorizationPolicy = "QuartzRoles";
        });
        builder.Services.AddQuartzHttpApi(options =>
            options.OperationAuthorizationPolicy = "QuartzRoles");
        builder.Services.AddQuartzMcp(options =>
            options.OperationAuthorizationPolicy = "QuartzRoles");

        #endregion
    }

    public static void Map(WebApplication app)
    {
        #region sample_operations_security_map

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapQuartzDashboard();
        app.MapQuartzHttpApi().RequireAuthorization("QuartzMachines");
        app.MapQuartzMcp().RequireAuthorization("QuartzMachines");

        #endregion
    }

    public static void MoveAnOperation(AuthorizationPolicyBuilder policy)
    {
        #region sample_operations_security_move_operation

        policy.RequireSchedulerRoles(roles =>
        {
            roles.Operators.Add("ops-oncall");
            roles.Administrators.Add("ops-admin");

            // Whoever is on call may also change a schedule
            roles.Operations["RescheduleJob"] = SchedulerAccess.Operate;
        });

        #endregion
    }

    #region sample_operations_security_tenant_handler

    public sealed class SchedulerOwner : IAuthorizationRequirement;

    public sealed class SchedulerOwnerHandler
        : AuthorizationHandler<SchedulerOwner, SchedulerResource>
    {
        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context,
            SchedulerOwner requirement,
            SchedulerResource resource)
        {
            // Scheduler names ignore case
            string? tenant = context.User.FindFirstValue("tenant");
            if (string.Equals(
                tenant, resource.SchedulerName, StringComparison.OrdinalIgnoreCase))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    #endregion

    public static void Tenants(WebApplicationBuilder builder)
    {
        #region sample_operations_security_tenant

        // Program.cs
        builder.Services.AddSingleton<IAuthorizationHandler, SchedulerOwnerHandler>();
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("SchedulerOwner", policy => policy
                .AddRequirements(new SchedulerOwner()));

        builder.Services.AddQuartzDashboard(options =>
            options.SchedulerAuthorizationPolicy = "SchedulerOwner");
        builder.Services.AddQuartzHttpApi(options =>
            options.SchedulerAuthorizationPolicy = "SchedulerOwner");

        #endregion
    }

    public static void JobTypes(WebApplicationBuilder builder)
    {
        #region sample_operations_security_job_types

        static bool IsOurs(string jobType) =>
            jobType.StartsWith("Acme.Jobs.", StringComparison.Ordinal);

        builder.Services.AddQuartzDashboard(options => options.IsJobTypeAllowed = IsOurs);
        builder.Services.AddQuartzHttpApi(options => options.IsJobTypeAllowed = IsOurs);

        #endregion
    }

    public static void MaskedKeys(WebApplicationBuilder builder)
    {
        #region sample_operations_security_masked_keys

        string[] secrets = ["*password*", "*secret*", "*token*", "*connectionstring*"];

        builder.Services.AddQuartzDashboard(options => options.MaskedJobDataKeys.AddRange(secrets));
        builder.Services.AddQuartzHttpApi(options => options.MaskedJobDataKeys.AddRange(secrets));

        #endregion
    }

    public static void Origins(WebApplicationBuilder builder)
    {
        #region sample_operations_security_origins

        builder.Services.AddQuartzHttpApi(options =>
            options.AllowedOrigins.Add("https://ops.example.com"));

        #endregion
    }

    public static void Framing(WebApplication app)
    {
        #region sample_operations_security_framing

        app.Use(async (context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            await next(context);
        });

        #endregion
    }

    public interface IAuditTrail
    {
        ValueTask Append(
            string? user,
            string operation,
            string scheduler,
            string result,
            CancellationToken cancellationToken);
    }

    #region sample_operations_security_auditor

    public sealed class ChangeAuditor(IAuditTrail trail) : IOperatorActionAuditor
    {
        // Before the change. If this throws, the change is refused.
        public async ValueTask<OperatorActionDecision> Authorize(
            OperatorAction action,
            CancellationToken cancellationToken = default)
        {
            if (action.User.IsInRole("shared-account"))
            {
                return OperatorActionDecision.Refuse("sign in as yourself");
            }

            await Append(action, "Asked", cancellationToken);
            return OperatorActionDecision.Allow();
        }

        // After it: Done, NotApplied, Refused or Failed
        public ValueTask Record(
            OperatorAction action,
            OperatorActionOutcome outcome,
            CancellationToken cancellationToken = default)
        {
            return Append(action, outcome.Result.ToString(), cancellationToken);
        }

        private ValueTask Append(
            OperatorAction action, string result, CancellationToken cancellationToken)
        {
            return trail.Append(
                action.User.Identity?.Name,
                action.Operation,
                action.SchedulerName,
                result,
                cancellationToken);
        }
    }

    #endregion

    public static void RegisterTheAuditor(WebApplicationBuilder builder)
    {
        #region sample_operations_security_auditor_registration

        // Program.cs
        builder.Services.AddScoped<IOperatorActionAuditor, ChangeAuditor>();

        #endregion
    }
}
