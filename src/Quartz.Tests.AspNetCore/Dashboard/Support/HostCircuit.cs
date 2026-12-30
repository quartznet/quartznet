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

using System.Security.Claims;

using Bunit;
using Bunit.Rendering;
using Bunit.TestDoubles;

using FakeItEasy;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;

namespace Quartz.Tests.AspNetCore.Dashboard.Support;

/// <summary>Where an application says who may open the dashboard: each is a way the startup guard accepts.</summary>
public enum StatedBy
{
    AuthorizationPolicyOption,
    RequireAuthorizationOnTheMapping,
    FallbackPolicy,
}

/// <summary>What opens the dashboard's pages in the circuit.</summary>
public enum OpenedBy
{
    /// <summary>The application's router, in an application that cascades its authentication state.</summary>
    ApplicationsRouter,

    /// <summary>The application's router, in an application that cascades nothing.</summary>
    ApplicationsRouterWithoutACascade,

    /// <summary>The dashboard's own router, in the dashboard's own document.</summary>
    DashboardsRouter,
}

/// <summary>
/// An application with the dashboard, one circuit of it, and the browser's half: bUnit renders the router over the
/// circuit's services.
/// </summary>
internal sealed class HostCircuit : IAsyncDisposable
{
    public const string Policy = "SchedulerAdmins";
    public const string Role = "scheduler-admin";
    public const string Scheduler = "AcmeScheduler";
    public const string Refusal = "[data-testid=page-not-authorized]";

    /// <summary>What the application's own router shows for a page of the dashboard that it refuses.</summary>
    public const string RoutersRefusal = "[data-refused^='Quartz.Dashboard.']";

    public static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());
    public static readonly ClaimsPrincipal SignedIn = Visitor("reader");
    public static readonly ClaimsPrincipal Admin = Visitor("admin", Role);

    private readonly WebApplication app;
    private readonly AsyncServiceScope circuit;
    private readonly BunitContext browser = new();

    private HostCircuit(WebApplication app, IQuartzApiClient api, FakeSchedulerEventSource events, string? shown, DisplayPreferences? painted)
    {
        this.app = app;
        Api = api;
        Events = events;
        circuit = app.Services.CreateAsyncScope();

        browser.JSInterop.Mode = JSRuntimeMode.Loose;
        Persisted = browser.AddBunitPersistentComponentState();
        browser.Services.AddFallbackServiceProvider(circuit.ServiceProvider);
        browser.Services.AddSingleton(circuit.ServiceProvider.GetRequiredService<AuthenticationStateProvider>());

        // bUnit has a placeholder for each of these, so it would not ask the fallback for the application's.
        browser.Services.AddSingleton(circuit.ServiceProvider.GetRequiredService<IAuthorizationService>());
        browser.Services.AddSingleton(circuit.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>());

        // What a component looks up in the container it is handed, which is bUnit's and does not ask the fallback.
        browser.Services.AddSingleton<ISchedulerEventSource>(events);
        browser.Services.AddSingleton<TimeProvider>(Clock);
        browser.Services.AddSingleton<DashboardConnection>(Connection);
        browser.Services.AddSingleton(Services.GetRequiredService<IOptions<QuartzDashboardOptions>>());

        if (shown is not null)
        {
            Persisted.Persist(DashboardLayout.SchedulerStateKey, shown);
        }

        if (painted is not null)
        {
            Persisted.Persist(DashboardPage.DisplayPreferencesStateKey, painted);
        }
    }

    /// <summary>What the pages read from.</summary>
    public IQuartzApiClient Api { get; }

    public FakeSchedulerEventSource Events { get; }

    /// <summary>The clock the pages refresh on.</summary>
    public FakeTimeProvider Clock { get; } = new();

    /// <summary>The circuit's own services.</summary>
    public IServiceProvider Services => circuit.ServiceProvider;

    public WatchedConnection Connection => (WatchedConnection) Services.GetRequiredService<DashboardConnection>();

    /// <summary>The scheduler the dashboard is about, and the ones it offers.</summary>
    public SchedulerState Schedulers => Services.GetRequiredService<SchedulerState>();

    /// <summary>What the pages ask of the browser.</summary>
    public BunitJSInterop Script => browser.JSInterop;

    /// <summary>What a prerender hands on to its circuit.</summary>
    public BunitPersistentComponentState Persisted { get; }

    /// <summary>What the router shows.</summary>
    public IRenderedComponent<ContainerFragment> Page { get; private set; } = null!;

    /// <summary>Where the browser is.</summary>
    public string Address => browser.Services.GetRequiredService<NavigationManager>().Uri;

    /// <summary>A browser's requests to the application, beside the circuit: what a prerender answers.</summary>
    public HttpClient Client() => app.GetTestClient();

    /// <summary>A visitor who is signed in, and holds <paramref name="roles" />.</summary>
    public static ClaimsPrincipal Visitor(string name, params string[] roles)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name), .. roles.Select(static role => new Claim(ClaimTypes.Role, role))], "test"));
    }

    /// <summary>
    /// Whether the application's router asks about the dashboard's pages before the dashboard does. From .NET 11 on, an
    /// <see cref="AuthorizeRouteView" /> holds a page to the <see cref="AuthorizationOptions.FallbackPolicy" /> when its
    /// class states nothing itself, which the dashboard's pages do not. It does not know what their mapping states.
    /// </summary>
    public static bool RouterAsks(StatedBy? statedBy, OpenedBy openedBy = OpenedBy.ApplicationsRouter)
    {
        return Environment.Version.Major >= 11 && statedBy == StatedBy.FallbackPolicy && openedBy == OpenedBy.ApplicationsRouter;
    }

    /// <summary>What a visitor sees whom the policy does not admit: the refusal of whichever asks it first.</summary>
    public static string RefusalOf(StatedBy? statedBy, OpenedBy openedBy = OpenedBy.ApplicationsRouter)
    {
        return RouterAsks(statedBy, openedBy) ? RoutersRefusal : Refusal;
    }

    /// <param name="statedBy">Where the application says who may open the dashboard, or nowhere.</param>
    /// <param name="visitor">Whom the circuit starts for.</param>
    /// <param name="policy">What the application asks of them: the role, unless this says otherwise.</param>
    /// <param name="map">What the application does with the mapped dashboard.</param>
    /// <param name="mapsTheDashboard">Whether the application maps the dashboard at all.</param>
    /// <param name="startsAt">The address the circuit starts at.</param>
    /// <param name="openedBy">What opens the pages.</param>
    /// <param name="sentTo">
    /// Whom the dashboard's own document was sent to: <paramref name="visitor" />, unless this says otherwise.
    /// </param>
    /// <param name="listing">The schedulers each read lists: <see cref="Scheduler" />, unless this says otherwise.</param>
    /// <param name="shown">The scheduler the dashboard's own document was about.</param>
    /// <param name="painted">The display preferences the application's prerender drew a page of the dashboard with.</param>
    /// <param name="configure">Configures the dashboard further.</param>
    /// <param name="services">Registers what the application has besides.</param>
    public static async Task<HostCircuit> Open(
        StatedBy? statedBy,
        ClaimsPrincipal visitor,
        Action<AuthorizationPolicyBuilder>? policy = null,
        Action<IEndpointConventionBuilder>? map = null,
        bool mapsTheDashboard = true,
        string startsAt = "/host-page",
        OpenedBy openedBy = OpenedBy.ApplicationsRouter,
        ClaimsPrincipal? sentTo = null,
        Func<Task<string[]>>? listing = null,
        string? shown = null,
        DisplayPreferences? painted = null,
        Action<QuartzDashboardOptions>? configure = null,
        Action<IServiceCollection>? services = null)
    {
        policy ??= static policy => policy.RequireRole(Role);
        listing ??= static () => Task.FromResult<string[]>([Scheduler]);

        IQuartzApiClient api = A.Fake<IQuartzApiClient>();
        A.CallTo(() => api.GetSchedulers(A<CancellationToken>._)).ReturnsLazily(() => new ValueTask<List<SchedulerHeaderDto>>(List()));
        FakeSchedulerEventSource events = new();

        async Task<List<SchedulerHeaderDto>> List()
        {
            return [.. (await listing()).Select(static name => new SchedulerHeaderDto(name, "node-1", SchedulerStatus.Running, SchedulerOrigin.Container))];
        }

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services
            .AddAuthentication(TestAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(Policy, policy);
            if (statedBy == StatedBy.FallbackPolicy)
            {
                options.FallbackPolicy = options.GetPolicy(Policy);
            }
        });
        builder.Services.AddQuartz();
        builder.Services.AddSingleton(api);
        builder.Services.AddScoped<DashboardConnection, WatchedConnection>();
        builder.Services.AddQuartzDashboard(options =>
        {
            options.AuthorizationPolicy = statedBy == StatedBy.AuthorizationPolicyOption ? Policy : null;
            configure?.Invoke(options);
        });
        builder.Services.AddSingleton<ISchedulerEventSource>(events);
        services?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.UseAntiforgery();
        IEndpointConventionBuilder? dashboard = null;
        if (openedBy == OpenedBy.DashboardsRouter)
        {
            dashboard = app.MapQuartzDashboard();
        }
        else
        {
            RazorComponentsEndpointConventionBuilder blazor = app.MapRazorComponents<TestHostDocument>().AddInteractiveServerRenderMode();
            dashboard = mapsTheDashboard ? app.MapQuartzDashboard(blazor) : null;
        }

        if (dashboard is not null)
        {
            if (statedBy == StatedBy.RequireAuthorizationOnTheMapping)
            {
                dashboard.RequireAuthorization(Policy);
            }

            map?.Invoke(dashboard);
        }

        await app.StartAsync();

        HostCircuit circuit = new(app, api, events, shown, painted);
        circuit.SetVisitor(visitor);
        circuit.Navigate(startsAt);

        string document = VisitorIdentity.Of(sentTo ?? visitor);
        circuit.Page = circuit.browser.Render(builder =>
        {
            builder.OpenComponent<HeadOutlet>(5);
            builder.CloseComponent();
            switch (openedBy)
            {
                case OpenedBy.DashboardsRouter:
                    builder.OpenComponent<Routes>(0);
                    builder.AddComponentParameter(1, nameof(Routes.SentTo), document);
                    builder.CloseComponent();
                    break;
                case OpenedBy.ApplicationsRouterWithoutACascade:
                    builder.OpenComponent<TestHostRoutes>(2);
                    builder.CloseComponent();
                    break;
                default:
                    builder.OpenComponent<CascadingAuthenticationState>(3);
                    builder.AddComponentParameter(4, nameof(CascadingAuthenticationState.ChildContent), (RenderFragment) (static content =>
                    {
                        content.OpenComponent<TestHostRoutes>(0);
                        content.AddComponentParameter(1, nameof(TestHostRoutes.Authorizes), true);
                        content.CloseComponent();
                    }));
                    builder.CloseComponent();
                    break;
            }
        });
        return circuit;
    }

    /// <summary>What a component threw that ends a circuit, or <see langword="null" />.</summary>
    public Exception? EndedBy => browser.Renderer.UnhandledException is { IsCompletedSuccessfully: true } unhandled ? unhandled.Result : null;

    /// <summary>Goes to <paramref name="address" /> as a link of the application does: in the circuit, with no request.</summary>
    public void Navigate(string address)
    {
        browser.Services.GetRequiredService<NavigationManager>().NavigateTo(address);
    }

    /// <summary>Makes <paramref name="schedulerName" /> the one the pages are about.</summary>
    public void Select(string schedulerName)
    {
        Schedulers.ActiveSchedulerName = schedulerName;
    }

    /// <summary>Runs <paramref name="action" /> as Blazor runs what the browser sends: an event of the page, for one.</summary>
    public Task Act(Func<Task> action)
    {
        return Connection.CreateInboundActivityHandler(_ => browser.Renderer.Dispatcher.InvokeAsync(action))(null!);
    }

    /// <summary>Runs <paramref name="action" /> where the components run.</summary>
    public Task Run(Action action) => browser.Renderer.Dispatcher.InvokeAsync(action);

    /// <summary>Reports a visitor to the circuit, as the application's <c>AuthenticationStateProvider</c> does.</summary>
    public Task SignInAs(ClaimsPrincipal visitor)
    {
        return browser.Renderer.Dispatcher.InvokeAsync(() => SetVisitor(visitor));
    }

    /// <summary>Runs once everything the renderer was given before has run.</summary>
    public Task Rendered() => browser.Renderer.Dispatcher.InvokeAsync(static () => { });

    public async ValueTask DisposeAsync()
    {
        await browser.DisposeAsync();
        await circuit.DisposeAsync();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    /// <summary>As Blazor seeds a circuit with the visitor its connection was signed in as.</summary>
    private void SetVisitor(ClaimsPrincipal visitor)
    {
        ((IHostEnvironmentAuthenticationStateProvider) circuit.ServiceProvider.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(visitor)));
    }
}

/// <summary>The circuit's connection, which says when a page asked it something while the browser was gone.</summary>
internal sealed class WatchedConnection(AuthenticationStateProvider provider) : DashboardConnection(provider)
{
    private int skipped;
    private int waiting;

    /// <summary>How many times a timer asked, and was told that nobody is there.</summary>
    public int Skipped => Volatile.Read(ref skipped);

    /// <summary>How many times something began to wait for the browser.</summary>
    public int Waiting => Volatile.Read(ref waiting);

    public override bool IsAway
    {
        get
        {
            bool away = base.IsAway;
            if (away)
            {
                Interlocked.Increment(ref skipped);
            }

            return away;
        }
    }

    public override Task WhenBack(CancellationToken cancellationToken)
    {
        Task back = base.WhenBack(cancellationToken);
        if (!back.IsCompleted)
        {
            Interlocked.Increment(ref waiting);
        }

        return back;
    }
}

/// <summary>A provider that reports whomever it finds before it answers, and answers when the test says so.</summary>
internal sealed class HeldVisitor : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private Task<AuthenticationState> visitor = null!;
    private bool holding;

    /// <summary>The lookups that wait for their answer, the first one first.</summary>
    public List<TaskCompletionSource<ClaimsPrincipal>> Held { get; } = [];

    /// <summary>From now on every lookup waits.</summary>
    public void Hold() => holding = true;

    /// <summary>From now on every lookup finds <paramref name="next" /> at once.</summary>
    public void Becomes(ClaimsPrincipal next)
    {
        holding = false;
        visitor = Task.FromResult(new AuthenticationState(next));
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        Task<AuthenticationState> found = visitor;
        if (holding)
        {
            TaskCompletionSource<ClaimsPrincipal> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Held.Add(answer);
            found = Task.FromResult(new AuthenticationState(await answer.Task));
        }

        NotifyAuthenticationStateChanged(found);
        return await found;
    }

    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        visitor = authenticationStateTask;
        NotifyAuthenticationStateChanged(authenticationStateTask);
    }
}

/// <summary>When a <see cref="ReportingVisitor" /> reports.</summary>
public enum Reports
{
    AtOnce,
    AfterAWait,
    AfterItsAnswer,

    /// <summary>At once, with a task that ends when the visitor is known.</summary>
    AtOnceUnfinished,

    /// <summary>After its answer, with a task that ends later still.</summary>
    AfterItsAnswerUnfinished,
}

/// <summary>A provider that reports whomever it finds each time it is asked.</summary>
internal sealed class ReportingVisitor(Reports reports) : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    /// <summary>More than any test needs. It stops reporting there, so that a test fails rather than never ends.</summary>
    public const int Many = 300;

    private Task<AuthenticationState> visitor = null!;
    private int asked;

    /// <summary>How many times it was asked.</summary>
    public int Asked => Volatile.Read(ref asked);

    /// <summary>Another visitor, whom it finds and reports when it is asked next.</summary>
    public void Becomes(ClaimsPrincipal next) => visitor = Task.FromResult(new AuthenticationState(next));

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        bool said = Interlocked.Increment(ref asked) >= Many;
        if (reports == Reports.AfterAWait)
        {
            await Task.Yield();
        }

        if (reports == Reports.AtOnceUnfinished)
        {
            Task<AuthenticationState> known = Later(visitor);
            if (!said)
            {
                NotifyAuthenticationStateChanged(known);
            }

            return await known;
        }

        if (reports is Reports.AfterItsAnswer or Reports.AfterItsAnswerUnfinished)
        {
            _ = Report(TimeSpan.FromMilliseconds(1));
        }
        else if (!said)
        {
            NotifyAuthenticationStateChanged(visitor);
        }

        return await visitor;

        async Task Report(TimeSpan later)
        {
            await Task.Delay(later);
            if (!said)
            {
                NotifyAuthenticationStateChanged(reports == Reports.AfterItsAnswer ? visitor : Later(visitor));
            }
        }

        static async Task<AuthenticationState> Later(Task<AuthenticationState> state)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1));
            return await state;
        }
    }

    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        visitor = authenticationStateTask;
        NotifyAuthenticationStateChanged(authenticationStateTask);
    }
}

/// <summary>A provider that looks the visitor up, as one does that reads a user store: the answer can be held back.</summary>
internal sealed class LookedUpVisitor : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private Task<AuthenticationState> visitor = null!;
    private TaskCompletionSource? held;
    private int asked;

    /// <summary>How many times it was asked while the answer was held back.</summary>
    public int AskedWhileHeld => Volatile.Read(ref asked);

    public void Hold() => held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release()
    {
        TaskCompletionSource? holding = held;
        held = null;
        holding?.SetResult();
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (held is { } holding)
        {
            Interlocked.Increment(ref asked);
            await holding.Task;
        }

        return await visitor;
    }

    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        visitor = authenticationStateTask;
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }
}
