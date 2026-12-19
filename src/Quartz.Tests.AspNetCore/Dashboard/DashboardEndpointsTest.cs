using System.Net;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Quartz.AspNetCore;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

public class DashboardEndpointsTest
{
    /// <remarks>
    /// A test here that starts its application says <c>AllowAnonymous()</c> at the map site unless it is
    /// about authorization: the startup guard refuses a dashboard mapping that states nothing, and what
    /// these tests are about is paths, assets and markup rather than who may see them. The ones that
    /// configure a fail-closed <c>FallbackPolicy</c> have already answered the question and say nothing.
    /// </remarks>
    private static WebApplication CreateApp(
        Action<QuartzDashboardOptions>? configureDashboard = null,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartzDashboard(configureDashboard);
        configureBuilder?.Invoke(builder);
        return builder.Build();
    }

    private static List<RouteEndpoint> GetRouteEndpoints(WebApplication app)
    {
        return ((IEndpointRouteBuilder) app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();
    }

    private static RouteEndpoint GetStaticAssetEndpoint(WebApplication app)
    {
        return GetRouteEndpoints(app).Single(e => e.RoutePattern.RawText == "_content/Quartz.Dashboard/{**path}");
    }

    [Test]
    public async Task StaticAssetEndpointShouldAllowAnonymousWithoutPolicy()
    {
        await using WebApplication app = CreateApp();
        app.MapQuartzDashboard();

        RouteEndpoint assets = GetStaticAssetEndpoint(app);
        assets.Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        assets.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();
    }

    [Test]
    public async Task StaticAssetEndpointShouldRequireConfiguredPolicy()
    {
        await using WebApplication app = CreateApp(options => options.AuthorizationPolicy = "dashboard-policy");
        app.MapQuartzDashboard();

        RouteEndpoint assets = GetStaticAssetEndpoint(app);
        assets.Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        assets.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
    }

    [Test]
    public async Task StandalonePolicyShouldCoverPagesHubAndFrameworkEndpoints()
    {
        await using WebApplication app = CreateApp(options => options.AuthorizationPolicy = "dashboard-policy");
        app.MapQuartzDashboard();

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);

        RouteEndpoint dashboardPage = endpoints.First(e => e.RoutePattern.RawText == "/quartz");
        dashboardPage.Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");

        RouteEndpoint hub = endpoints.First(e => e.RoutePattern.RawText == "/quartz/hub");
        hub.Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");

        // Endpoints not backed by a page component (the /_blazor circuit endpoints) must carry
        // the policy too so that fail-closed FallbackPolicy configurations keep working (#3097)
        List<RouteEndpoint> frameworkEndpoints = endpoints
            .Where(e => e.RoutePattern.RawText?.StartsWith("/_blazor", StringComparison.Ordinal) == true)
            .ToList();
        frameworkEndpoints.Should().NotBeEmpty();
        frameworkEndpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<IAuthorizeData>() != null);
    }

    [Test]
    public async Task StandaloneWithoutPolicyShouldAllowAnonymousCircuitButProtectPages()
    {
        // #3117: without a dashboard policy the Blazor circuit (/_blazor) opts out of authorization
        // so it stays reachable under a fail-closed FallbackPolicy, while the dashboard pages and the
        // live-events hub carry no metadata of their own and remain governed by the host's policies
        // (so scheduler data is never silently exposed to anonymous users).
        await using WebApplication app = CreateApp();
        app.MapQuartzDashboard();

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);

        // the /_blazor circuit endpoints are marked anonymous
        List<RouteEndpoint> frameworkEndpoints = endpoints
            .Where(e => e.RoutePattern.RawText?.StartsWith("/_blazor", StringComparison.Ordinal) == true)
            .ToList();
        frameworkEndpoints.Should().NotBeEmpty();
        frameworkEndpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<IAllowAnonymous>() != null);

        // dashboard pages stay subject to the host fallback (neither anonymous nor explicitly authorized)
        RouteEndpoint dashboardPage = endpoints.First(e => e.RoutePattern.RawText == "/quartz");
        dashboardPage.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        dashboardPage.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();

        // the live-events hub also stays behind the host fallback (it carries scheduler data)
        RouteEndpoint hub = endpoints.First(e => e.RoutePattern.RawText == "/quartz/hub");
        hub.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        hub.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();
    }

    [Test]
    public async Task IntegratedPolicyShouldNotLeakToHostEndpoints()
    {
        // regression test for #3066
        await using WebApplication app = CreateApp(options => options.AuthorizationPolicy = "dashboard-policy");
        var blazor = app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
        app.MapQuartzDashboard(blazor);

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);

        RouteEndpoint hostPage = endpoints.First(e => e.RoutePattern.RawText == "/host-page");
        hostPage.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();

        RouteEndpoint dashboardPage = endpoints.First(e => e.RoutePattern.RawText == "/quartz");
        dashboardPage.Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
    }

    [Test]
    public async Task CustomDashboardPathShouldRewriteDashboardEndpoints()
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/ops/scheduler");
        app.MapQuartzDashboard();

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);
        List<string?> patterns = endpoints.Select(e => e.RoutePattern.RawText).ToList();

        patterns.Should().Contain("/ops/scheduler");
        patterns.Should().Contain("/ops/scheduler/jobs");
        patterns.Should().Contain("/ops/scheduler/jobs/{Group}/{Name}");
        patterns.Should().Contain("/ops/scheduler/hub");

        // no dashboard page endpoints are left under the default path
        patterns.Should().NotContain("/quartz");
        patterns.Where(p => p?.StartsWith("/quartz/", StringComparison.Ordinal) == true).Should().BeEmpty();

        // the Blazor circuit endpoints move under the dashboard path so a reverse proxy that
        // forwards only the dashboard prefix can reach them (#3134)
        patterns.Where(p => p?.StartsWith("/_blazor", StringComparison.Ordinal) == true).Should().BeEmpty();
        patterns.Should().Contain(p => p != null && p.StartsWith("/ops/scheduler/_blazor", StringComparison.Ordinal));
        patterns.Should().Contain(p => p != null && p.StartsWith("/ops/scheduler/_blazor", StringComparison.Ordinal) && p.EndsWith("negotiate", StringComparison.Ordinal));

        // dashboard-owned framework script, opaque-redirect and static asset endpoints exist under
        // the dashboard path; the root-level asset endpoint stays for backwards compatibility
        patterns.Should().Contain("/ops/scheduler/_framework/blazor.web.js");
        patterns.Should().Contain("/ops/scheduler/_framework/opaque-redirect");
        patterns.Should().Contain("/ops/scheduler/_framework/{**file}");
        patterns.Should().Contain("/ops/scheduler/_content/Quartz.Dashboard/{**path}");
        patterns.Should().Contain("/ops/scheduler/_content/{**file}");
        patterns.Should().Contain("_content/Quartz.Dashboard/{**path}");
    }

    [Test]
    public async Task CustomDashboardPathPolicyShouldCoverRerootedEndpoints()
    {
        await using WebApplication app = CreateApp(options =>
        {
            options.DashboardPath = "/ops/scheduler";
            options.AuthorizationPolicy = "dashboard-policy";
        });
        app.MapQuartzDashboard();

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);

        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/hub")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");

        List<RouteEndpoint> circuitEndpoints = endpoints
            .Where(e => e.RoutePattern.RawText?.StartsWith("/ops/scheduler/_blazor", StringComparison.Ordinal) == true)
            .ToList();
        circuitEndpoints.Should().NotBeEmpty();
        circuitEndpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<IAuthorizeData>() != null);

        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/blazor.web.js")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/opaque-redirect")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/{**file}")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_content/Quartz.Dashboard/{**path}")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_content/{**file}")
            .Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
    }

    [Test]
    public async Task CustomDashboardPathWithoutPolicyShouldAllowAnonymousPlumbingButProtectPages()
    {
        // #3117 semantics must hold for the re-rooted endpoints too: the Blazor plumbing opts out of
        // authorization so it stays reachable under a fail-closed FallbackPolicy, while the pages and
        // the live-events hub remain governed by the host's policies
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/ops/scheduler");
        app.MapQuartzDashboard();

        List<RouteEndpoint> endpoints = GetRouteEndpoints(app);

        List<RouteEndpoint> circuitEndpoints = endpoints
            .Where(e => e.RoutePattern.RawText?.StartsWith("/ops/scheduler/_blazor", StringComparison.Ordinal) == true)
            .ToList();
        circuitEndpoints.Should().NotBeEmpty();
        circuitEndpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<IAllowAnonymous>() != null);

        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/blazor.web.js")
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/opaque-redirect")
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_framework/{**file}")
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_content/Quartz.Dashboard/{**path}")
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/_content/{**file}")
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();

        RouteEndpoint dashboardPage = endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler");
        dashboardPage.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        dashboardPage.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();

        RouteEndpoint hub = endpoints.First(e => e.RoutePattern.RawText == "/ops/scheduler/hub");
        hub.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        hub.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull();
    }

    [Test]
    public async Task CustomDashboardPathShouldThrowWhenIntegratingWithExistingBlazorApp()
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/ops/scheduler");
        var blazor = app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();

        Action act = () => app.MapQuartzDashboard(blazor);
        act.Should().Throw<InvalidOperationException>().WithMessage("*DashboardPath*");
    }

    [Test]
    public async Task StaticAssetsShouldBeServedUnderFailClosedFallbackPolicy()
    {
        // end-to-end repro of #3097: a FallbackPolicy that denies endpoints without explicit
        // authorization metadata must not block dashboard static assets
        await using WebApplication app = CreateApp(
            configureBuilder: builder =>
            {
                builder.Services
                    .AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
                builder.Services.AddAuthorization(options =>
                {
                    options.FallbackPolicy = new AuthorizationPolicyBuilder()
                        .RequireAssertion(_ => false)
                        .Build();
                });
                builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
                {
                    ["_content/Quartz.Dashboard/css/quartz-dashboard.css"] = "body { }"u8.ToArray(),
                });
            });

        app.MapQuartzDashboard();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage cssResponse = await client.GetAsync("/_content/Quartz.Dashboard/css/quartz-dashboard.css");
            cssResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            cssResponse.Content.Headers.ContentType!.MediaType.Should().Be("text/css");

            // dashboard pages remain subject to the fail-closed fallback policy
            using HttpResponseMessage pageResponse = await client.GetAsync("/quartz");
            pageResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathShouldServeShellWithDashboardRootedBaseHref()
    {
        // end-to-end repro of #3134: with a custom path the shell must root the document at the
        // dashboard itself so the framework script, stylesheet and circuit resolve under the prefix
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/my-api/quartz");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("<base href=\"/my-api/quartz/\"");
            body.Should().Contain("_framework/blazor.web.js");

            // route matching tolerates the trailing-slash form of the dashboard root
            using HttpResponseMessage slashResponse = await client.GetAsync("/my-api/quartz/");
            slashResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task DefaultDashboardPathShouldKeepPathBaseRootedBaseHref()
    {
        // regression guard: default-path behavior must stay unchanged by the #3134 fix
        await using WebApplication app = CreateApp(
            configureBuilder: builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/quartz");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("<base href=\"/\"");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task ThePrerenderedPageIsPaintedWithThePreferencesTheRequestsCookiesCarry()
    {
        // The first frame the browser paints is this markup, before any script has run: a theme, a rail or a zone
        // that arrived only with the circuit would switch in front of the reader.
        await using WebApplication app = CreateApp(configureBuilder: builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();
            using HttpRequestMessage request = new(HttpMethod.Get, "/quartz");
            request.Headers.Add("Cookie", "qz_theme=dark; qz_tz=UTC; qz_sidebar_collapsed=1");

            using HttpResponseMessage response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().MatchRegex("<div class=\"qz-dashboard\"[^>]* data-theme=\"dark\"");
            body.Should().Contain("class=\"qz-layout qz-sidebar-collapsed\"");
            body.Should().MatchRegex("<option value=\"UTC\"[^>]* selected>");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathShouldHonorApplicationPathBase()
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder => builder.Services.AddQuartz());

        // UsePathBase only affects routing when UseRouting is (re-)registered after it
        app.UsePathBase("/app");
        app.UseRouting();
        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/app/my-api/quartz");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("<base href=\"/app/my-api/quartz/\"");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The Agenda writes its preset into the address while it prerenders, which answers the request with a redirect.
    /// The redirect stays under the dashboard, under a custom path and a path base too, and an address that already
    /// names the preset is answered directly (#4500: a custom path redirected to <c>/agenda</c> at the application root).
    /// </summary>
    [TestCase(null, "/quartz")]
    [TestCase(null, "/admin/scheduler")]
    [TestCase("/app", "/quartz")]
    [TestCase("/app", "/admin/scheduler")]
    public async Task AgendaWritesItsPresetUnderTheDashboard(string? pathBase, string dashboardPath)
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = dashboardPath,
            builder => builder.Services.AddQuartz());

        if (pathBase is not null)
        {
            // UsePathBase only affects routing when UseRouting is (re-)registered after it
            app.UsePathBase(pathBase);
            app.UseRouting();
        }

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();
            string agenda = pathBase + dashboardPath + "/agenda";

            using HttpResponseMessage redirect = await client.GetAsync(agenda);
            redirect.StatusCode.Should().Be(HttpStatusCode.Redirect, "the page writes the preset it opened on into the address");
            new Uri(client.BaseAddress!, redirect.Headers.Location!).PathAndQuery.Should().Be(agenda + "?preset=next-24-hours");

            using HttpResponseMessage page = await client.GetAsync(agenda + "?preset=next-24-hours");
            page.StatusCode.Should().Be(HttpStatusCode.OK, "the address already names the preset, so there is nothing to write");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathShouldServeFrameworkScriptAndStaticAssets()
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder => builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
            {
                // On .NET 10+ the framework script is a static web asset exposed through the web root
                // rather than an embedded manifest, so a host serves it from the WebRootFileProvider
                // (see the RequiresAspNetWebAssets note in the dashboard docs).
                ["_framework/blazor.web.js"] = "// blazor.web.js"u8.ToArray(),
                ["_content/Quartz.Dashboard/css/quartz-dashboard.css"] = "body { }"u8.ToArray(),
            }));

        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            // the framework script is mirrored under the dashboard path and served from the web root
            // (a static web asset on .NET 10+, the embedded manifest on .NET 8/9)
            using HttpResponseMessage scriptResponse = await client.GetAsync("/my-api/quartz/_framework/blazor.web.js");
            scriptResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            scriptResponse.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
            (await scriptResponse.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

            using HttpResponseMessage cssResponse = await client.GetAsync("/my-api/quartz/_content/Quartz.Dashboard/css/quartz-dashboard.css");
            cssResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            cssResponse.Content.Headers.ContentType!.MediaType.Should().Be("text/css");

            // root-level endpoints stay reachable for backwards compatibility
            using HttpResponseMessage rootCssResponse = await client.GetAsync("/_content/Quartz.Dashboard/css/quartz-dashboard.css");
            rootCssResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The standalone shell links the Quartz.NET mark as the document's icon, relative to its base as the stylesheet is,
    /// so the browser asks for it under a custom dashboard path too, and the asset endpoint serves it there as an SVG.
    /// </summary>
    [TestCase(null, "/quartz", "/_content/Quartz.Dashboard/img/quartz-mark.svg")]
    [TestCase("/my-api/quartz", "/my-api/quartz", "/my-api/quartz/_content/Quartz.Dashboard/img/quartz-mark.svg")]
    public async Task StandaloneShellShouldLinkTheMarkAsItsIcon(string? dashboardPath, string page, string icon)
    {
        string mark = Path.Combine(Path.GetDirectoryName(Components.HistoryPageTest.DashboardStylesheet())!, "..", "img", "quartz-mark.svg");
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = dashboardPath ?? options.DashboardPath,
            builder =>
            {
                builder.Services.AddQuartz();
                builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
                {
                    ["_content/Quartz.Dashboard/img/quartz-mark.svg"] = File.ReadAllBytes(mark),
                });
            });

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage pageResponse = await client.GetAsync(page);
            pageResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await pageResponse.Content.ReadAsStringAsync();
            Match link = Regex.Match(body, "<link rel=\"icon\" type=\"image/svg\\+xml\" href=\"([^\"]+)\"");
            link.Success.Should().BeTrue("the shell names an SVG icon, which a browser prefers to /favicon.ico");
            string baseHref = Regex.Match(body, "<base href=\"([^\"]+)\"").Groups[1].Value;
            new Uri(new Uri("http://localhost" + baseHref), link.Groups[1].Value).AbsolutePath.Should().Be(icon,
                "the icon resolves against the shell's base, as the stylesheet and the framework script do");

            using HttpResponseMessage iconResponse = await client.GetAsync(icon);
            iconResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            iconResponse.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");
            (await iconResponse.Content.ReadAsStringAsync()).Should().StartWith("<svg ");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The standalone shell links the stylesheet in its own head, ahead of the head outlet. The outlet is interactive:
    /// when the circuit starts it removes what it prerendered and draws its content again only after the layout, so a
    /// stylesheet inside it left the page unstyled until it was fetched again, the mark as wide as the window.
    /// </summary>
    [Test]
    public async Task StandaloneShellShouldLinkTheStylesheetOutsideTheHeadOutlet()
    {
        await using WebApplication app = CreateApp(configureBuilder: builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/quartz");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            string head = body[..body.IndexOf("</head>", StringComparison.Ordinal)];

            const string stylesheet = "<link rel=\"stylesheet\" href=\"_content/Quartz.Dashboard/css/quartz-dashboard.css\"";
            Regex.Matches(body, Regex.Escape(stylesheet)).Should().ContainSingle("the document links the stylesheet once");
            int outlet = head.IndexOf("<!--Blazor:", StringComparison.Ordinal);
            outlet.Should().BePositive("the head outlet is an interactive root, prerendered between Blazor's markers");
            head.IndexOf(stylesheet, StringComparison.Ordinal).Should().BeInRange(0, outlet - 1,
                "the stylesheet is the document's own, which the circuit never removes");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathScriptShouldSupportHeadAndConditionalRequests()
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder => builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
            {
                // the framework script is a static web asset served from the web root on .NET 10+
                ["_framework/blazor.web.js"] = "// blazor.web.js"u8.ToArray(),
            }));
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();
            const string scriptUrl = "/my-api/quartz/_framework/blazor.web.js";

            // HEAD returns the headers without a body (probes, link checkers)
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, scriptUrl);
            using HttpResponseMessage headResponse = await client.SendAsync(headRequest);
            headResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            (await headResponse.Content.ReadAsByteArrayAsync()).Should().BeEmpty();

            using HttpResponseMessage getResponse = await client.GetAsync(scriptUrl);
            getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            string etag = getResponse.Headers.ETag!.ToString();

            // revalidation with the served validator returns 304 without a body
            using var conditionalRequest = new HttpRequestMessage(HttpMethod.Get, scriptUrl);
            conditionalRequest.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using HttpResponseMessage notModified = await client.SendAsync(conditionalRequest);
            notModified.StatusCode.Should().Be(HttpStatusCode.NotModified);

            // RFC 9110: "*" matches any current representation
            using var anyRequest = new HttpRequestMessage(HttpMethod.Get, scriptUrl);
            anyRequest.Headers.TryAddWithoutValidation("If-None-Match", "*");
            using HttpResponseMessage anyNotModified = await client.SendAsync(anyRequest);
            anyNotModified.StatusCode.Should().Be(HttpStatusCode.NotModified);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// An address under the dashboard that names no page is the dashboard's own "Page not found", in its layout,
    /// with status 404: it was an empty 404 from the host, since no endpoint matched it and the dashboard's router
    /// never ran. A known page still wins, and so does a deeper address that only looks like one. The page names the
    /// address as the reader typed it, its escapes undone, and its tab says "Page not found" as every page names itself.
    /// </summary>
    [TestCase(null, "/quartz/nosuchpage", "/quartz/nosuchpage")]
    [TestCase(null, "/quartz/jobs/reports/nightly/more", "/quartz/jobs/reports/nightly/more")]
    [TestCase(null, "/quartz/no%20such", "/quartz/no such")]
    [TestCase("/my-api/quartz", "/my-api/quartz/nosuchpage", "/my-api/quartz/nosuchpage")]
    public async Task AnAddressThatNamesNoPageIsTheDashboardsPageNotFound(string? dashboardPath, string address, string named)
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = dashboardPath ?? QuartzDashboardOptions.DefaultDashboardPath,
            builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync(address);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("class=\"qz-content\"", "the page is drawn inside the dashboard's layout");
            body.Should().MatchRegex("<h1[^>]*>Page not found</h1>", "the header says what the page is");
            body.Should().MatchRegex("data-qz-main[^>]*>[\\s\\S]*The dashboard has no page at " + Regex.Escape(named) + "\\.",
                "the empty state, the page's main content, says what was asked for");
            PageTitleTest.Titles(body).Should().Equal(["Page not found · Quartz.NET"], "the tab names the page, as every page's does");
            Regex.Matches(body, "data-qz-main").Should().ContainSingle("it is the page's one main content");
            body.Should().Contain("Go to the Overview");
            body.Should().Contain("_framework/blazor.web.js", "the page starts the circuit, so its sidebar and links work");

            using HttpResponseMessage page = await client.GetAsync((dashboardPath ?? QuartzDashboardOptions.DefaultDashboardPath) + "/jobs");
            page.StatusCode.Should().Be(HttpStatusCode.OK, "a page the dashboard has is not a 404");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The "Page not found" is a fallback: it answers only what nothing else under the dashboard's path does. An
    /// endpoint the host maps there is the host's, and a file the dashboard does not have stays a plain 404, since a
    /// script or stylesheet request answered with a page of HTML would be read as the file.
    /// </summary>
    [Test]
    public async Task WhatTheHostMapsOrAFileThatIsNotThereIsNotThePageNotFound()
    {
        await using WebApplication app = CreateApp(configureBuilder: builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapGet("/quartz/custom/{**rest}", () => "the host's");
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage hosts = await client.GetAsync("/quartz/custom/report");
            hosts.StatusCode.Should().Be(HttpStatusCode.OK);
            (await hosts.Content.ReadAsStringAsync()).Should().Be("the host's", "an endpoint the host maps under the path wins");

            using HttpResponseMessage response = await client.GetAsync("/quartz/missing.js");
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The "Page not found" draws the layout, which names the schedulers, so it is held to what the pages are held
    /// to: the dashboard's policy, what the map site says, or the host's fallback. In integrated hosting the
    /// application's own router and pipeline answer an unknown address, so the dashboard maps nothing for it.
    /// </summary>
    [Test]
    public async Task ThePageNotFoundIsAuthorizedAsThePagesAre()
    {
        await using (WebApplication withPolicy = CreateApp(options => options.AuthorizationPolicy = "dashboard-policy"))
        {
            withPolicy.MapQuartzDashboard();
            RouteEndpoint notFound = NotFoundEndpoint(withPolicy);
            notFound.Metadata.GetMetadata<IAuthorizeData>()!.Policy.Should().Be("dashboard-policy");
            notFound.Metadata.GetMetadata<QuartzEndpointMarker>().Should().NotBeNull(
                "it answers with the layout, which names the schedulers, so the startup guard holds it to a stated authorization");
        }

        await using (WebApplication anonymous = CreateApp())
        {
            anonymous.MapQuartzDashboard().AllowAnonymous();
            NotFoundEndpoint(anonymous).Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull("what the map site says reaches it");
        }

        await using (WebApplication unstated = CreateApp())
        {
            unstated.MapQuartzDashboard();
            RouteEndpoint notFound = NotFoundEndpoint(unstated);
            notFound.Metadata.GetMetadata<IAuthorizeData>().Should().BeNull("the host's fallback governs it, as it does the pages");
            notFound.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        }

        await using (WebApplication integrated = CreateApp())
        {
            var blazor = integrated.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
            integrated.MapQuartzDashboard(blazor).AllowAnonymous();
            GetRouteEndpoints(integrated).Should().NotContain(e => e.RoutePattern.RawText!.Contains("{**path:nonfile}"));
        }

        static RouteEndpoint NotFoundEndpoint(WebApplication app)
        {
            return GetRouteEndpoints(app).Should().ContainSingle(e => e.RoutePattern.RawText == "/quartz/{**path:nonfile}").Subject;
        }
    }

    [Test]
    public async Task APatternGivenAtTheMapSiteServesTheDashboard()
    {
        await using WebApplication app = CreateApp();
        app.MapQuartzDashboard("/ops/scheduler");

        List<string?> patterns = GetRouteEndpoints(app).Select(e => e.RoutePattern.RawText).ToList();

        patterns.Should().Contain("/ops/scheduler");
        patterns.Should().Contain("/ops/scheduler/jobs");
        patterns.Should().Contain("/ops/scheduler/hub");
        patterns.Should().NotContain("/quartz",
            "naming the path where the endpoints are mapped is the same act as configuring DashboardPath");
    }

    [Test]
    public async Task APatternGivenAtTheMapSiteBeatsTheConfiguredPath()
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/configured");
        app.MapQuartzDashboard("/mapped");

        List<string?> patterns = GetRouteEndpoints(app).Select(e => e.RoutePattern.RawText).ToList();

        patterns.Should().Contain("/mapped");
        patterns.Should().NotContain("/configured", "the pattern at the map site is the more specific of the two");
    }

    [Test]
    public async Task APatternGivenAtTheMapSiteReachesTheComponents()
    {
        // The pages build their links, their <base href> and their client-side route matching from the
        // same options, so a path only the endpoints knew about would serve pages that navigate away.
        await using WebApplication app = CreateApp(configureBuilder: builder => builder.Services.AddQuartz());

        app.UseAntiforgery();
        app.MapQuartzDashboard("/my-api/quartz").AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/my-api/quartz");
            response.StatusCode.Should().Be(HttpStatusCode.OK);

            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("<base href=\"/my-api/quartz/\"");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [TestCase("")]
    [TestCase("quartz")]
    [TestCase("/tenant{env}")]
    [TestCase("/ops/../quartz")]
    [TestCase("/ops?x=1")]
    [TestCase("/ops#frag")]
    [TestCase("/ops//scheduler")]
    public async Task AnInvalidPatternAtTheMapSiteIsRejected(string pattern)
    {
        await using WebApplication app = CreateApp();

        Action act = () => app.MapQuartzDashboard(pattern);

        act.Should().Throw<ArgumentException>().WithParameterName("pattern",
            "a pattern given at the map site is held to the same rule as the configured path, and the "
            + "options validator has already run by then");
    }

    [TestCase("/tenant{env}")]
    [TestCase("/ops/../quartz")]
    [TestCase("/ops?x=1")]
    [TestCase("/ops#frag")]
    [TestCase("/ops//scheduler")]
    public async Task InvalidDashboardPathShouldFailValidation(string dashboardPath)
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = dashboardPath);

        Action act = () => app.MapQuartzDashboard();
        act.Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>().WithMessage("*DashboardPath*");
    }

    [Test]
    public async Task CustomDashboardPathShouldForwardOpaqueRedirectToRootEndpoint()
    {
        // the framework emits enhanced-navigation redirects as URLs relative to the document base,
        // so with a dashboard-rooted <base href> the browser requests them under the dashboard path
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/my-api/quartz");
        app.MapQuartzDashboard().AllowAnonymous();

        GetRouteEndpoints(app).Select(e => e.RoutePattern.RawText)
            .Should().Contain("/my-api/quartz/_framework/opaque-redirect");

        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            // the framework endpoint rejects the missing protected payload (400); a 404 would mean
            // the mirror found nothing to forward to, and a throw from the mirror itself would
            // surface as a test error rather than passing vacuously
            using HttpResponseMessage response = await client.GetAsync("/my-api/quartz/_framework/opaque-redirect");
            response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The dashboard-rooted base sends every relative request under the dashboard path, and Blazor imports each JS
    /// initializer the page lists relative to it: the .NET 11 SDK's hot-reload initializer in a Debug build (#4224),
    /// and the initializer of every Razor class library the host references, which Blazor loads into every Blazor app in
    /// the process (#4553). A 404 on one stops <c>Blazor.start</c>.
    /// </summary>
    [TestCase("_framework", "Microsoft.NET.Sdk.BlazorWeb.DotNetWatch.abc123.lib.module.js", "Microsoft.NET.Sdk.BlazorWeb.DotNetWatch.BrowserTools.js")]
    [TestCase("_content/Other.Library", "Other.Library.abc123.lib.module.js", "sibling.js")]
    public async Task CustomDashboardPathShouldForwardTheHostsFilesToItsRootEndpoints(string folder, string initializer, string sibling)
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/my-api/quartz");
        app.MapQuartzDashboard().AllowAnonymous();

        // As MapStaticAssets registers them: a literal route per file, with or without the leading slash
        app.MapGet("/" + folder + "/" + initializer, () => Results.Text("export function beforeWebStart() { }", "text/javascript")).AllowAnonymous();
        app.MapGet(folder + "/" + sibling, () => Results.Text("// sibling", "text/javascript")).AllowAnonymous();

        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage initializerResponse = await client.GetAsync("/my-api/quartz/" + folder + "/" + initializer);
            initializerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            (await initializerResponse.Content.ReadAsStringAsync()).Should().Contain("beforeWebStart");

            using HttpResponseMessage siblingResponse = await client.GetAsync("/my-api/quartz/" + folder + "/" + sibling);
            siblingResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using HttpResponseMessage missing = await client.GetAsync("/my-api/quartz/" + folder + "/nothing-serves-this.js");
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

            using HttpResponseMessage climbing = await client.GetAsync("/my-api/quartz/" + folder + "/..%2F..%2Fappsettings.json");
            climbing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// A host that serves static web assets through <c>UseStaticFiles</c> rather than <c>MapStaticAssets</c> has no
    /// endpoint for a file, and the web root has it.
    /// </summary>
    [TestCase("_framework/Microsoft.NET.Sdk.BlazorWeb.DotNetWatch.abc123.lib.module.js")]
    [TestCase("_content/Other.Library/Other.Library.abc123.lib.module.js")]
    public async Task CustomDashboardPathShouldServeTheHostsFilesFromTheWebRoot(string file)
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder => builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
            {
                [file] = "export function beforeWebStart() { }"u8.ToArray(),
            }));
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage response = await client.GetAsync("/my-api/quartz/" + file);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// The mirrors serve the host's own files, so a visitor gets one only where the host would serve it at the root:
    /// what the file's endpoint states, or the <c>FallbackPolicy</c> where the endpoint states nothing or there is no
    /// endpoint. A refusal is a 404, and the mirror never runs an endpoint that does not answer the request's method.
    /// The dashboard's own assets keep their endpoint beside the mirror, which would refuse the anonymous visitor here.
    /// </summary>
    [TestCase("_framework")]
    [TestCase("_content/Other.Library")]
    public async Task CustomDashboardPathShouldServeTheHostsFilesOnlyWhereTheHostWould(string folder)
    {
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder =>
            {
                builder.Services
                    .AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
                builder.Services.AddAuthorization(options =>
                {
                    options.FallbackPolicy = new AuthorizationPolicyBuilder()
                        .RequireAuthenticatedUser()
                        .Build();
                    options.AddPolicy("refusing", policy => policy.RequireAssertion(_ => false));
                });
                builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
                {
                    [folder + "/in-the-web-root.js"] = "// web root"u8.ToArray(),
                    ["_content/Quartz.Dashboard/css/quartz-dashboard.css"] = "body { }"u8.ToArray(),
                });
            });
        app.MapQuartzDashboard();

        app.MapGet("/" + folder + "/anonymous.js", () => Results.Text("// anonymous", "text/javascript")).AllowAnonymous();
        app.MapGet("/" + folder + "/unstated.js", () => Results.Text("// unstated", "text/javascript"));
        app.MapGet("/" + folder + "/refused.js", () => Results.Text("// refused", "text/javascript")).RequireAuthorization("refusing");
        app.MapPost("/" + folder + "/post-only.js", () => Results.Text("// post", "text/javascript")).AllowAnonymous();

        await app.StartAsync();
        try
        {
            using HttpClient anonymous = app.GetTestClient();
            using HttpClient signedIn = app.GetTestClient();
            signedIn.DefaultRequestHeaders.Add(TestAuthenticationHandler.UserHeader, "operator");

            async Task<HttpStatusCode> StatusOf(HttpClient client, string path)
            {
                using HttpResponseMessage response = await client.GetAsync("/my-api/quartz/" + path);
                return response.StatusCode;
            }

            (await StatusOf(anonymous, folder + "/anonymous.js")).Should().Be(HttpStatusCode.OK, "the host serves it to anyone");
            (await StatusOf(anonymous, folder + "/unstated.js")).Should().Be(HttpStatusCode.NotFound, "the FallbackPolicy refuses an anonymous visitor an endpoint that states nothing");
            (await StatusOf(anonymous, folder + "/in-the-web-root.js")).Should().Be(HttpStatusCode.NotFound, "a file of the web root is held to the FallbackPolicy");
            (await StatusOf(anonymous, folder + "/post-only.js")).Should().Be(HttpStatusCode.NotFound, "a GET never runs an endpoint that answers POST alone");
            (await StatusOf(anonymous, "_content/Quartz.Dashboard/css/quartz-dashboard.css")).Should().Be(HttpStatusCode.OK, "the dashboard's own assets keep their endpoint");

            (await StatusOf(signedIn, folder + "/unstated.js")).Should().Be(HttpStatusCode.OK, "the FallbackPolicy admits a signed-in visitor");
            (await StatusOf(signedIn, folder + "/in-the-web-root.js")).Should().Be(HttpStatusCode.OK, "and so does the web root");
            (await StatusOf(signedIn, folder + "/refused.js")).Should().Be(HttpStatusCode.NotFound, "the endpoint's own policy refuses whoever it refuses");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathShouldServeBlazorNegotiate()
    {
        await using WebApplication app = CreateApp(options => options.DashboardPath = "/my-api/quartz");
        app.MapQuartzDashboard().AllowAnonymous();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            // proves the re-rooted SignalR circuit endpoints still dispatch correctly
            using HttpResponseMessage response = await client.PostAsync("/my-api/quartz/_blazor/negotiate?negotiateVersion=1", content: null);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("availableTransports");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Test]
    public async Task CustomDashboardPathAssetsShouldBeServedUnderFailClosedFallbackPolicy()
    {
        // the #3097/#3117 guarantees must hold for the endpoints mirrored under a custom path
        await using WebApplication app = CreateApp(
            options => options.DashboardPath = "/my-api/quartz",
            builder =>
            {
                builder.Services
                    .AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
                builder.Services.AddAuthorization(options =>
                {
                    options.FallbackPolicy = new AuthorizationPolicyBuilder()
                        .RequireAssertion(_ => false)
                        .Build();
                });
                builder.Environment.WebRootFileProvider = new TestFileProvider(new Dictionary<string, byte[]>
                {
                    // served from the web root as static web assets on .NET 10+
                    ["_framework/blazor.web.js"] = "// blazor.web.js"u8.ToArray(),
                    ["_content/Quartz.Dashboard/css/quartz-dashboard.css"] = "body { }"u8.ToArray(),
                });
            });

        app.MapQuartzDashboard();
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage cssResponse = await client.GetAsync("/my-api/quartz/_content/Quartz.Dashboard/css/quartz-dashboard.css");
            cssResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using HttpResponseMessage scriptResponse = await client.GetAsync("/my-api/quartz/_framework/blazor.web.js");
            scriptResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            // dashboard pages remain subject to the fail-closed fallback policy
            using HttpResponseMessage pageResponse = await client.GetAsync("/my-api/quartz");
            pageResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
