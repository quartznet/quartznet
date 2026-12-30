#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using System.Net.Http.Headers;

using FirebirdSql.Data.FirebirdClient;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Logging;

using MySqlConnector;

using Npgsql;

using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

using Oracle.ManagedDataAccess.Client;

using Quartz.AspNetCore;
using Quartz.Diagnostics;

namespace Quartz.Dashboard.Host;

/// <summary>
/// The host: what <c>Quartz:Dashboard</c> says, turned into the dashboard's registrations and routes.
/// </summary>
internal static class DashboardHost
{
    /// <summary>
    /// The settings the host starts from, beneath every file, variable and argument: the same log levels
    /// a new ASP.NET Core application's <c>appsettings.json</c> has.
    /// </summary>
    private static readonly Dictionary<string, string?> Defaults = new(StringComparer.Ordinal)
    {
        ["Logging:LogLevel:Default"] = "Information",
        ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
    };

    /// <summary>
    /// Reads the configuration and registers what it describes, or, when it cannot be served, only the
    /// guard that refuses to start and says why.
    /// </summary>
    public static DashboardHostPlan AddDashboardHost(this WebApplicationBuilder builder)
    {
        builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource { InitialData = Defaults });

        builder.Services.PostConfigure<LoggerFilterOptions>(ClampTokenBearingCategories);

        DashboardHostPlan plan = DashboardHostPlan.Read(builder.Configuration);
        string dashboardPath = DashboardPath(plan.Settings.DashboardPath);

        builder.Services.AddSingleton(plan);
        builder.Services.AddHostedService(provider => new HostStartupGuard(plan, dashboardPath, provider.GetRequiredService<ILoggerFactory>()));

        if (!plan.CanStart)
        {
            return plan;
        }

        builder.Services.AddHealthChecks();
        builder.Services.AddHostAuthentication(plan);

        IDataProtectionBuilder dataProtection = builder.Services.AddDataProtection().SetApplicationName("Quartz.Dashboard.Host");
        if (!string.IsNullOrWhiteSpace(plan.Settings.DataProtection.KeysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(plan.Settings.DataProtection.KeysPath));
        }

        AddTelemetry(builder);

        builder.Services.AddQuartzDashboard(options =>
        {
            DashboardHostSettings settings = plan.Settings;

            options.DashboardPath = dashboardPath;
            options.AuthorizationPolicy = HostAuthentication.VisitorPolicy;
            options.OperationAuthorizationPolicy = HostAuthentication.OperationPolicy;
            options.ReadOnly = settings.ReadOnly ?? options.ReadOnly;
            options.HistoryRetention = settings.HistoryRetention ?? options.HistoryRetention;
            options.HistoryMaxEntriesPerScheduler = settings.HistoryMaxEntriesPerScheduler ?? options.HistoryMaxEntriesPerScheduler;

            options.MaskedJobDataKeys.AddRange(settings.MaskedJobDataKeys);

            if (settings.ClusterDetectionInterval is { } interval)
            {
                // Configuration has no null to say "never"; zero says it.
                options.ClusterDetectionInterval = interval == TimeSpan.Zero ? null : interval;
            }

            foreach (StoreTargetPlan target in plan.StoreTargets)
            {
                options.AttachStore(
                    target.Name,
                    store => ConfigureStore(store, target),
                    attach => attach.RediscoveryInterval = target.RediscoveryInterval);
            }

            if (plan.AcceptsAgents)
            {
                options.AcceptAgents(agents => ConfigureAgents(agents, settings.Agents));
            }
        });

        foreach (HttpTargetPlan target in plan.HttpTargets)
        {
            AddHttpTarget(builder.Services, target);
        }

        if (plan.ServesHttpApi)
        {
            // The API for the whole fleet: a request names a scheduler behind a target with ?target=, and is held
            // to the same operator roles as the dashboard's own buttons (#4218).
            builder.Services.AddQuartzHttpApi(options =>
            {
                options.ApiPath = plan.HttpApiPath;
                options.ReadOnly = plan.Settings.HttpApi.ReadOnly ?? plan.Settings.ReadOnly ?? false;
                options.OperationAuthorizationPolicy = HostAuthentication.OperationPolicy;
                options.MaskedJobDataKeys.AddRange(plan.Settings.MaskedJobDataKeys);
            });
        }

        if (plan.ServesMcp)
        {
            // An AI agent's endpoint for the whole fleet, held to the operator roles the dashboard's buttons are, and
            // read-only unless Quartz:Dashboard:Mcp:ReadOnly says otherwise (#4245).
            builder.Services.AddQuartzMcp(options =>
            {
                options.ReadOnly = plan.Settings.Mcp.ReadOnly;
                options.OperationAuthorizationPolicy = HostAuthentication.OperationPolicy;
                options.AllowedOrigins.AddRange(plan.Settings.AllowedOrigins);
            });
        }

        return plan;
    }

    /// <summary>
    /// The pipeline and the routes: sign-in, the health probe, the assets and the dashboard.
    /// </summary>
    public static void UseDashboardHost(this WebApplication app, DashboardHostPlan plan)
    {
        if (!plan.CanStart)
        {
            // Nothing to serve: the guard refuses the start and logs why.
            return;
        }

        string dashboardPath = DashboardPath(plan.Settings.DashboardPath);

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapStaticAssets();

        // Liveness only: the process is up and answering. Whether a target or a database answers is the
        // dashboard's to show, and a probe that failed on it would restart a host that is working.
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        app.MapGet("/", (HttpContext context) => Results.Redirect(context.Request.PathBase + dashboardPath)).AllowAnonymous();

        app.MapHostAuthentication(plan, dashboardPath);

        if (plan.ServesHttpApi)
        {
            // Bearer only, never a token in the address, and a browser request from an origin not listed is refused
            // before anything else: the cookie a visitor signed in with is never what lets a request in here.
            IEndpointConventionBuilder api = app.MapQuartzHttpApi(plan.HttpApiPath).RequireAuthorization(HostAuthentication.ApiPolicy);
            HostAuthentication.RefuseTokenInAddress(api);
            new QuartzRequestGuard(plan.Settings.AllowedOrigins).Apply(api);
        }

        if (plan.ServesMcp)
        {
            // The same: bearer only and never a token in the address. The origin guard is MapQuartzMcp's own, over the
            // same AllowedOrigins.
            IEndpointConventionBuilder mcp = app.MapQuartzMcp(plan.McpPath).RequireAuthorization(HostAuthentication.ApiPolicy);
            HostAuthentication.RefuseTokenInAddress(mcp);
        }

        app.MapQuartzDashboard();
    }

    /// <summary>
    /// The categories whose lines can carry a token, and the lowest level each is let through at, whatever the
    /// configuration says.
    /// </summary>
    /// <remarks>
    /// The hosting layer logs a request's address at Information, and an address can carry a token (<c>?t=</c>, or a
    /// mistyped one). The MCP SDK writes whole JSON-RPC messages at Debug and Trace, and a message's arguments can
    /// carry a confirmation token.
    /// </remarks>
    private static readonly (string Category, LogLevel Floor)[] Clamped =
    [
        ("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning),
        ("ModelContextProtocol", LogLevel.Information),
    ];

    /// <summary>
    /// Holds every clamped category at its floor, however the configuration names it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two ways round a rule for the category, and each is closed. A rule that names a provider outranks one that does
    /// not, so a rule with no provider would lose to <c>Logging:Console:LogLevel:Default=Information</c>: a rule is added
    /// for every provider the configuration names, and for none, after the configured ones, and the last rule that
    /// matches decides among equals. A rule for a longer category outranks a shorter one, so
    /// <c>Logging:LogLevel:ModelContextProtocol.Server=Trace</c> would win over a rule for <c>ModelContextProtocol</c>:
    /// every configured rule for a category under a clamped one is raised to the floor.
    /// </para>
    /// <para>
    /// Run as the last configuration of the options, after the configuration's own rules are read.
    /// </para>
    /// </remarks>
    internal static void ClampTokenBearingCategories(LoggerFilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        for (int i = 0; i < options.Rules.Count; i++)
        {
            LoggerFilterRule rule = options.Rules[i];
            foreach ((string category, LogLevel floor) in Clamped)
            {
                if (rule.CategoryName is { } name
                    && name.StartsWith(category, StringComparison.OrdinalIgnoreCase)
                    && (rule.LogLevel is null || rule.LogLevel < floor))
                {
                    options.Rules[i] = new LoggerFilterRule(rule.ProviderName, name, floor, rule.Filter);
                }
            }
        }

        string?[] providers = [.. options.Rules.Select(rule => rule.ProviderName).Distinct(StringComparer.Ordinal)];
        if (!providers.Contains(null))
        {
            providers = [.. providers, null];
        }

        foreach (string? provider in providers)
        {
            foreach ((string category, LogLevel floor) in Clamped)
            {
                options.Rules.Add(new LoggerFilterRule(provider, category, floor, filter: null));
            }
        }
    }

    /// <summary>
    /// The dashboard's path as the dashboard itself normalizes it: rooted, without a trailing slash, and
    /// <c>/quartz</c> when unset.
    /// </summary>
    internal static string DashboardPath(string? configured)
    {
        string trimmed = configured?.Trim().Trim('/') ?? "";
        return trimmed.Length == 0 ? "/quartz" : "/" + trimmed;
    }

    internal static void ConfigureStore(IPersistentStoreBuilder store, StoreTargetPlan target)
    {
        // The drivers' own factories rather than their type names: nothing is resolved by name, and the
        // provider is the dialect the store speaks.
        switch (target.Provider)
        {
            case DataSourceOptions.Providers.SqlServer:
                store.UseSqlServer(SqlClientFactory.Instance, target.ConnectionString);
                break;
            case DataSourceOptions.Providers.Npgsql:
                store.UsePostgres(NpgsqlFactory.Instance, target.ConnectionString);
                break;
            case DataSourceOptions.Providers.MySqlConnector:
                store.UseMySqlConnector(MySqlConnectorFactory.Instance, target.ConnectionString);
                break;
            case DataSourceOptions.Providers.Oracle:
                store.UseOracle(OracleClientFactory.Instance, target.ConnectionString);
                break;
            case DataSourceOptions.Providers.Sqlite:
                store.UseSqlite(SqliteFactory.Instance, target.ConnectionString);
                break;
            case DataSourceOptions.Providers.Firebird:
                store.UseFirebird(FirebirdClientFactory.Instance, target.ConnectionString);
                break;
            default:
                throw new InvalidOperationException($"No driver for provider '{target.Provider}'; DashboardHostPlan should have refused it.");
        }

        if (target.TablePrefix is { Length: > 0 } prefix)
        {
            store.ConfigureStore(options => options.TablePrefix = prefix);
        }

        if (target.Serializer == DashboardHostPlan.NewtonsoftSerializer)
        {
            store.UseNewtonsoftJsonSerializer();
        }
        else
        {
            store.UseSystemTextJsonSerializer();
        }

        if (target.ExecutionHistory)
        {
            store.UseExecutionHistory();
        }
    }

    private static void ConfigureAgents(DashboardAgentHubOptions agents, AgentSettings settings)
    {
        agents.Tokens.Primary = NullIfEmpty(settings.Tokens.Primary);
        agents.Tokens.Secondary = NullIfEmpty(settings.Tokens.Secondary);
        agents.HeartbeatInterval = settings.HeartbeatInterval ?? agents.HeartbeatInterval;
        agents.OfflineAfterMissedHeartbeats = settings.OfflineAfterMissedHeartbeats ?? agents.OfflineAfterMissedHeartbeats;
        agents.OperationTimeout = settings.OperationTimeout ?? agents.OperationTimeout;
        agents.MaxMessageBytes = settings.MaxMessageBytes ?? agents.MaxMessageBytes;
        agents.ForgetAfter = settings.ForgetAfter ?? agents.ForgetAfter;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static void AddHttpTarget(IServiceCollection services, HttpTargetPlan target)
    {
        string clientName = "Quartz.Dashboard.Host.Target." + target.Name;

        services.AddHttpClient(clientName, client =>
        {
            client.BaseAddress = target.BaseAddress;

            if (target.Timeout is { } timeout)
            {
                client.Timeout = timeout;
            }

            foreach ((string name, string value) in target.Headers)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
            }

            if (!string.IsNullOrEmpty(target.BearerToken))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", target.BearerToken);
            }
        });

        services.AddQuartzHttpClient(options =>
        {
            options.SchedulerName = target.SchedulerName;
            options.HttpClientName = clientName;
            options.Target = target.Name;
        });
    }

    /// <summary>
    /// Quartz's spans and instruments, ASP.NET Core's instruments and the host's logs, to the collector
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> names — which an Aspire AppHost sets — and to nowhere when it is
    /// not set. ASP.NET Core's request spans are left out: a span carries the request's address, and an
    /// address can carry a token.
    /// </summary>
    private static void AddTelemetry(WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            return;
        }

        builder.Services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddSource(QuartzInstrumentation.ActivitySourceName))
            .WithMetrics(metrics => metrics.AddMeter(
                QuartzInstrumentation.MeterName,
                "Microsoft.AspNetCore.Hosting",
                "Microsoft.AspNetCore.Server.Kestrel",
                "System.Net.Http"))
            .WithLogging()
            .UseOtlpExporter();
    }
}
