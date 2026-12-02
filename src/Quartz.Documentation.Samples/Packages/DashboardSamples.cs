using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Packages;

/// <summary>
/// Samples for docs/documentation/quartz-4.x/packages/dashboard.md.
/// </summary>
public static class DashboardSamples
{
    public static void Registration(string[] args)
    {
        #region sample_dashboard_registration

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.AddQuartz();

        builder.Services.AddQuartzHttpApi(options =>
        {
            options.ApiPath = "/quartz-api";
        });

        builder.Services.AddQuartzDashboard();
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    public static void Pipeline(WebApplicationBuilder builder)
    {
        #region sample_dashboard_pipeline

        WebApplication app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        // the dashboard's stylesheet and scripts are static web assets, so something
        // has to serve them
        app.MapStaticAssets();

        app.MapQuartzHttpApi().RequireAuthorization();
        app.MapQuartzDashboard().RequireAuthorization();

        #endregion
    }

    public static void MapAtAPath(WebApplication app)
    {
        #region sample_dashboard_map_path

        app.MapQuartzDashboard("/my-api/quartz").RequireAuthorization();

        #endregion
    }

    public static void PathFromOptions(IServiceCollection services)
    {
        #region sample_dashboard_options_path

        services.AddQuartzDashboard(options =>
        {
            options.DashboardPath = "/my-api/quartz";
        });

        #endregion
    }

    public static void InsideAnApplication(IServiceCollection services)
    {
        #region sample_dashboard_inside_an_application

        services.AddQuartzDashboard(options =>
        {
            // the sidebar's first row reads "Back to Fueling admin" and leads to /admin
            options.ApplicationPath = "/admin";
            // and every tab title ends with the name: "Jobs · Quartz.NET · Fueling admin"
            options.ApplicationName = "Fueling admin";
        });

        #endregion
    }

    public static void PathBase(WebApplication app)
    {
        #region sample_dashboard_path_base

        app.UsePathBase("/my-api");
        app.UseRouting();

        #endregion
    }

    public static void ForwardedPrefix(WebApplication app)
    {
        #region sample_dashboard_forwarded_prefix

        // The proxy strips /my-api and names it in X-Forwarded-Prefix, which becomes the path base.
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedPrefix
        });
        app.UseRouting();

        #endregion
    }

    public static void FixedPathBase(WebApplication app)
    {
        #region sample_dashboard_fixed_path_base

        // The proxy strips /my-api and says nothing, so the application puts it back.
        app.Use((context, next) =>
        {
            context.Request.PathBase = "/my-api";
            return next(context);
        });
        app.UseRouting();

        #endregion
    }

    public static void HistoryPlugins(WebApplicationBuilder builder)
    {
        #region sample_dashboard_history_plugins

        builder.AddQuartz(q =>
        {
            q.UseJobHistoryLogging();
            q.UseTriggerHistoryLogging();
        });

        #endregion
    }

    public static void HistoryBounds(IServiceCollection services)
    {
        #region sample_dashboard_history_bounds

        services.AddQuartzExecutionHistory(options =>
        {
            options.Retention = TimeSpan.FromDays(7);
            options.MaxEntriesPerScheduler = 20_000;
        });

        // Leaves those bounds alone.
        services.AddQuartzDashboard();

        #endregion
    }

    public static void RemoteHttpTarget(string[] args)
    {
        #region sample_dashboard_remote_http

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        // The credential and the timeout are the HttpClient's: the dashboard adds nothing of its own.
        // A short timeout matters — every page reading this scheduler waits on it.
        builder.Services.AddHttpClient("quartz", client =>
        {
            client.BaseAddress = new Uri("https://scheduler.internal/quartz-api/");
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.Add("X-Api-Key", "…");
        });

        // The scheduler's name has to be the one the target goes by: it is in every route.
        builder.Services.AddQuartzHttpClient("QuartzScheduler", "quartz");

        builder.Services.AddQuartzDashboard();

        #endregion
    }

    public static void NamedHttpTargets(string[] args)
    {
        #region sample_dashboard_http_targets_named

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.Services.AddHttpClient("worker-1", client => client.BaseAddress = new Uri("https://worker-1.internal/quartz-api/"));
        builder.Services.AddHttpClient("worker-2", client => client.BaseAddress = new Uri("https://worker-2.internal/quartz-api/"));

        // Both workers run the default scheduler, QuartzScheduler. The target tells them apart: the
        // dashboard lists w1/QuartzScheduler and w2/QuartzScheduler, and resolves each by that key.
        builder.Services.AddQuartzHttpClient(options =>
        {
            options.SchedulerName = "QuartzScheduler";
            options.HttpClientName = "worker-1";
            options.Target = "w1";
        });

        builder.Services.AddQuartzHttpClient(options =>
        {
            options.SchedulerName = "QuartzScheduler";
            options.HttpClientName = "worker-2";
            options.Target = "w2";
        });

        builder.Services.AddQuartzDashboard();

        #endregion
    }

    public static void ClusterDetection(IServiceCollection services)
    {
        #region sample_dashboard_cluster_detection

        services.AddQuartzDashboard(options =>
        {
            // Targets on one clustered persistent store are merged into one row, w1+w2/QuartzScheduler,
            // at host start and then this often; null never merges them.
            options.ClusterDetectionInterval = TimeSpan.FromSeconds(30);
        });

        #endregion
    }

    public static void AttachedStoreTarget(string[] args, string connectionString)
    {
        #region sample_dashboard_attach_store

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.Services.AddQuartz();

        builder.Services.AddQuartzDashboard(options => options.AttachStore("prod", store =>
        {
            // The cluster's own store configuration, not an approximation of it: the window reads
            // the blobs the nodes wrote, so the dialect, the table prefix, the serializer and any
            // custom trigger serializers all have to be the ones they were written with.
            store.UseSqlServer(connectionString);

            // The nodes keep their history in the database, so the window can read it. Leave this
            // out and the window's History page has nothing to show: an in-memory history is the
            // process's own, and no node's process is this one.
            store.UseExecutionHistory();
        }));

        #endregion
    }

    public static void AttachedStoreRediscovery(IServiceCollection services, string connectionString)
    {
        #region sample_dashboard_attach_store_rediscovery

        services.AddQuartzDashboard(options => options.AttachStore(
            "prod",
            store => store.UsePostgres(connectionString),

            // Every five minutes rather than every minute, for a database whose set of schedulers
            // changes rarely. null asks once, at start-up, and never again.
            attach => attach.RediscoveryInterval = TimeSpan.FromMinutes(5)));

        #endregion
    }

    public static void JobTypeAllowList(IServiceCollection services)
    {
        #region sample_dashboard_job_type_allow_list

        services.AddQuartzDashboard(options =>
        {
            // The predicate sees the job type name as it was written, so a namespace prefix covers
            // every spelling of the same type. The HTTP API takes the same predicate under
            // QuartzHttpApiOptions.IsJobTypeAllowed; the two surfaces are configured separately.
            options.IsJobTypeAllowed = jobType => jobType.StartsWith("Acme.Jobs.", StringComparison.Ordinal);
        });

        #endregion
    }

    public static void OperatorRoles(WebApplicationBuilder builder)
    {
        #region sample_dashboard_operator_roles

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("Operations", policy => policy.RequireAuthenticatedUser())
            .AddPolicy("QuartzOperators", policy => policy.RequireSchedulerRoles(roles =>
            {
                roles.Viewers.Add("ops-readonly");
                roles.Operators.Add("ops-oncall");
                roles.Administrators.Add("ops-admin");
            }));

        builder.Services.AddQuartzDashboard(options =>
        {
            // Who reaches the dashboard at all
            options.AuthorizationPolicy = "Operations";

            // What each of them may do once they are in
            options.OperationAuthorizationPolicy = "QuartzOperators";
        });

        #endregion
    }

    public static void OperatorActionAuditor(WebApplicationBuilder builder, Action<DbContextOptionsBuilder> database)
    {
        #region sample_dashboard_operator_action_auditor_registration

        // database: your provider, as in options => options.UseSqlServer(connectionString)
        builder.Services.AddDbContextFactory<AuditDbContext>(database);
        builder.Services.AddScoped<IOperatorActionAuditor, DatabaseAuditor>();

        #endregion
    }

    public static void AcceptAgents(WebApplicationBuilder builder)
    {
        #region sample_dashboard_accept_agents

        builder.Services.AddQuartzDashboard(options => options.AcceptAgents(agents =>
        {
            // The token every agent presents, as an Authorization: Bearer header. Keep it in a
            // secret store: whoever holds it can register a scheduler on this dashboard.
            agents.Tokens.Primary = builder.Configuration["Dashboard:AgentToken"];
        }));

        #endregion
    }

    public static void AgentTokenRotation(WebApplicationBuilder builder)
    {
        #region sample_dashboard_agent_token_rotation

        builder.Services.AddQuartzDashboard(options => options.AcceptAgents(agents =>
        {
            // Both are accepted while the rotation runs: set Secondary to the new token, roll the
            // agents over to it, move it to Primary, and clear Secondary.
            agents.Tokens.Primary = builder.Configuration["Dashboard:AgentToken"];
            agents.Tokens.Secondary = builder.Configuration["Dashboard:NextAgentToken"];
        }));

        #endregion
    }

    public static void AgentHubPolicy(WebApplicationBuilder builder)
    {
        #region sample_dashboard_agent_hub_policy

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("agents", policy => policy.RequireAuthenticatedUser().RequireRole("quartz-agent"));

        builder.Services.AddQuartzDashboard(options => options.AcceptAgents(agents =>
        {
            // No shared secret: the hub is held to the host's own authentication, and an agent
            // presents what its AccessTokenProvider hands it. With Tokens set as well, both apply.
            agents.AuthorizationPolicy = "agents";

            // A liveness judgement of 20 s × 3, instead of 15 s × 3; the agents adopt the interval.
            agents.HeartbeatInterval = TimeSpan.FromSeconds(20);
            agents.OfflineAfterMissedHeartbeats = 3;
        }));

        #endregion
    }

    public static void AuthorizationPolicy(WebApplicationBuilder builder)
    {
        #region sample_dashboard_authorization_policy

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("QuartzDashboardOps", policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireRole("Operations", "SchedulerAdmin");
            });
        });

        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = "QuartzDashboardOps";
        });

        #endregion
    }

    public static void RequireAuthorization(WebApplication app)
    {
        #region sample_dashboard_require_authorization

        app.MapQuartzHttpApi().RequireAuthorization("QuartzDashboardOps");
        app.MapQuartzDashboard();

        #endregion
    }

    public static void HostAppRegistration(WebApplicationBuilder builder)
    {
        #region sample_dashboard_host_app_registration

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddQuartzDashboard();

        #endregion
    }

    public static void HostAppPipeline(WebApplication app)
    {
        #region sample_dashboard_host_app_pipeline

        app.UseAntiforgery();

        RazorComponentsEndpointConventionBuilder blazor = app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        app.MapQuartzHttpApi().RequireAuthorization();
        app.MapQuartzDashboard(blazor).RequireAuthorization();

        #endregion
    }
}

#region sample_dashboard_operator_action_auditor

public sealed class AuditEntry
{
    public long Id { get; set; }

    public required string User { get; set; }

    public required string Operation { get; set; }

    public required string Scheduler { get; set; }

    public DateTimeOffset AskedAtUtc { get; set; }

    // Null until the change has ended
    public string? Result { get; set; }

    public string? Message { get; set; }
}

public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public DbSet<AuditEntry> Entries => Set<AuditEntry>();
}

public sealed class DatabaseAuditor(
    IDbContextFactory<AuditDbContext> contexts,
    IHostEnvironment environment,
    TimeProvider time) : IOperatorActionAuditor
{
    private const string Prefix = "audit:";

    public async ValueTask<OperatorActionDecision> Authorize(OperatorAction action, CancellationToken cancellationToken = default)
    {
        // A shared account names nobody
        if (environment.IsProduction() && action.User.IsInRole("shared-account"))
        {
            return OperatorActionDecision.Refuse("a shared account may not change production; sign in as yourself");
        }

        // Over the HTTP API, requestedBy is the caller's word: hold it to who called. A dashboard calling this
        // host names its visitor, so its own credential may name somebody else.
        if (action.Channel == OperatorChannel.HttpApi
            && action.RequestedBy is { } named
            && named != action.User.Identity?.Name
            && !action.User.IsInRole("quartz-dashboard"))
        {
            return OperatorActionDecision.Refuse("name yourself as the requester");
        }

        // The intent, before the change. If this throws, the change is refused.
        await using AuditDbContext db = await contexts.CreateDbContextAsync(cancellationToken);
        AuditEntry entry = Entry(action);
        db.Entries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);

        // A run or a pause records this as its requester, which leads back to the entry
        return OperatorActionDecision.Allow(Prefix + entry.Id);
    }

    public async ValueTask Record(OperatorAction action, OperatorActionOutcome outcome, CancellationToken cancellationToken = default)
    {
        await using AuditDbContext db = await contexts.CreateDbContextAsync(cancellationToken);

        // On a refusal the requester is the one asked for, which a caller may have spelled like an entry's id.
        // So the intent written above is completed only while it is open and this action's.
        AuditEntry? entry = action.RequestedBy is { } requester
                            && requester.StartsWith(Prefix, StringComparison.Ordinal)
                            && long.TryParse(requester.AsSpan(Prefix.Length), out long id)
            ? await db.Entries.FindAsync([id], cancellationToken)
            : null;

        if (entry is null || !IsOpenFor(entry, action))
        {
            entry = Entry(action);
            db.Entries.Add(entry);
        }

        entry.Result = outcome.Result.ToString();
        entry.Message = outcome.Message;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsOpenFor(AuditEntry entry, OperatorAction action) =>
        entry.Result is null
        && entry.User == UserOf(action)
        && entry.Operation == action.Operation
        && entry.Scheduler == action.SchedulerName;

    private static string UserOf(OperatorAction action) => action.User.Identity?.Name ?? "(anonymous)";

    private AuditEntry Entry(OperatorAction action) => new()
    {
        User = UserOf(action),
        Operation = action.Operation,
        Scheduler = action.SchedulerName,
        AskedAtUtc = time.GetUtcNow(),
    };
}

#endregion
