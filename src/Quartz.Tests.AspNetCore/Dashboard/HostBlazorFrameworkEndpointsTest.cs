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

using System.Net;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// ASP.NET Core maps its own endpoints under <c>/_framework</c> once for every <c>MapRazorComponents</c> root, so a
/// dashboard mapped beside an application's own Blazor app brings a second copy of each. The application's copy answers,
/// where two equal ones were an <c>AmbiguousMatchException</c>, and the dashboard's answers where it is the only one (#4645).
/// </summary>
/// <remarks>
/// Every answer is compared with the one the application gives without the dashboard, because the runtime decides which of
/// the endpoints exist: the Hot Reload settings from .NET 11, and the script until .NET 9.
/// </remarks>
public class HostBlazorFrameworkEndpointsTest
{
    private const string OpaqueRedirect = "/_framework/opaque-redirect?url=x";
    private const string HotReloadSettings = "/_framework/dotnet-browser-tools/hot-reload-settings.json";
    private const string BlazorScript = "/_framework/blazor.web.js";

    private const string CustomPath = "/ops/scheduler";

    /// <summary>Which of the two Blazor roots the application maps first.</summary>
    public enum MappedFirst
    {
        Host,
        Dashboard,
    }

    [Test]
    public async Task TheHostsAddressesAnswerAsTheyDoWithoutTheDashboard(
        [Values(OpaqueRedirect, HotReloadSettings, BlazorScript)] string address,
        [Values("/quartz", CustomPath)] string dashboardPath,
        [Values] MappedFirst first)
    {
        (HttpStatusCode, string) alone = await AnswerOfTheHostAlone(address);

        await using WebApplication app = CreateApp(options => options.DashboardPath = dashboardPath);
        MapBoth(app, first, dashboard => dashboard.AllowAnonymous());

        (await AnswerOf(app, address)).Should().Be(alone);
    }

    /// <summary>
    /// A page at a custom path asks for the same addresses under that path, and the dashboard answers those from the copy
    /// at the root, whether the application has one of its own or not.
    /// </summary>
    [Test]
    public async Task TheSameAddressesAnswerUnderTheDashboardsPath(
        [Values(OpaqueRedirect, HotReloadSettings, BlazorScript)] string address,
        [Values] bool hostHasBlazor)
    {
        (HttpStatusCode, string) alone = await AnswerOfTheHostAlone(address);

        await using WebApplication app = CreateApp(options => options.DashboardPath = CustomPath);
        if (hostHasBlazor)
        {
            MapBoth(app, MappedFirst.Host, dashboard => dashboard.AllowAnonymous());
        }
        else
        {
            app.MapQuartzDashboard().AllowAnonymous();
        }

        (await AnswerOf(app, CustomPath + address)).Should().Be(alone);
    }

    [Test]
    public async Task TheDashboardsCopyAnswersAHostWithoutBlazor(
        [Values(OpaqueRedirect, HotReloadSettings, BlazorScript)] string address,
        [Values("/quartz", CustomPath)] string dashboardPath)
    {
        (HttpStatusCode, string) alone = await AnswerOfTheHostAlone(address);

        await using WebApplication app = CreateApp(options => options.DashboardPath = dashboardPath);
        app.MapQuartzDashboard().AllowAnonymous();

        (await AnswerOf(app, address)).Should().Be(alone);
    }

    /// <summary>
    /// The dashboard's copy yields to the same address only. A route of the application that takes every address, as a
    /// reverse proxy maps one, does not take this one.
    /// </summary>
    [Test]
    public async Task ACatchAllRouteOfTheHostDoesNotTakeTheDashboardsCopy()
    {
        (HttpStatusCode, string) alone = await AnswerOfTheHostAlone(OpaqueRedirect);

        await using WebApplication app = CreateApp();
        app.MapGet("/{**path}", () => "the application's catch-all");
        app.MapQuartzDashboard().AllowAnonymous();

        (await AnswerOf(app, OpaqueRedirect)).Should().Be(alone);
    }

    /// <summary>The dashboard's policy is about its own visitors, not about who reaches the application's pages.</summary>
    [Test]
    public async Task TheDashboardsPolicyDoesNotDecideTheHostsAddresses(
        [Values(OpaqueRedirect, HotReloadSettings, BlazorScript)] string address,
        [Values] MappedFirst first)
    {
        (HttpStatusCode, string) alone = await AnswerOfTheHostAlone(address);

        await using WebApplication app = CreateApp(
            options =>
            {
                options.DashboardPath = CustomPath;
                options.AuthorizationPolicy = "refusing";
            },
            services =>
            {
                services
                    .AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
                services.AddAuthorization(options => options.AddPolicy("refusing", policy => policy.RequireAssertion(_ => false)));
            });
        MapBoth(app, first);

        (await AnswerOf(app, address)).Should().Be(alone);
    }

    private static async Task<(HttpStatusCode Status, string Body)> AnswerOfTheHostAlone(string address)
    {
        await using WebApplication app = CreateApp();
        app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
        return await AnswerOf(app, address);
    }

    private static async Task<(HttpStatusCode Status, string Body)> AnswerOf(WebApplication app, string address)
    {
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();
            using HttpResponseMessage response = await client.GetAsync(address);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>In Development, where the framework maps its Hot Reload settings.</summary>
    private static WebApplication CreateApp(
        Action<QuartzDashboardOptions>? configureDashboard = null,
        Action<IServiceCollection>? configureServices = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddAuthorization();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzDashboard(configureDashboard);
        configureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.UseAntiforgery();
        return app;
    }

    private static void MapBoth(WebApplication app, MappedFirst first, Action<IEndpointConventionBuilder>? configureDashboard = null)
    {
        if (first == MappedFirst.Host)
        {
            app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
        }

        IEndpointConventionBuilder dashboard = app.MapQuartzDashboard();
        configureDashboard?.Invoke(dashboard);

        if (first == MappedFirst.Dashboard)
        {
            app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
        }
    }
}
