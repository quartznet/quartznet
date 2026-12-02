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
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// An application that runs Blazor Server of its own keeps its circuit's settings beside the dashboard, whichever of the
/// two it registers first and however it registers Blazor, and the dashboard still works beside it (#4521). So does the
/// keep-alive of its own WebSockets.
/// </summary>
public class HostBlazorRegistrationTest
{
    private static readonly TimeSpan HostClientTimeout = TimeSpan.FromMinutes(10);
    private const long HostMaximumReceiveMessageSize = 128 * 1024;
    private static readonly TimeSpan HostCircuitRetention = TimeSpan.FromMinutes(7);
    private const int HostCircuitsRetained = 7;
    private static readonly TimeSpan HostWebSocketKeepAlive = TimeSpan.FromSeconds(45);

    /// <summary>How the application registers Blazor Server.</summary>
    public enum HostBlazor
    {
        /// <summary><c>AddServerSideBlazor(...)</c>, as a Blazor Server application from before .NET 8 does.</summary>
        ServerSideBlazor,

        /// <summary><c>AddRazorComponents().AddInteractiveServerComponents(...)</c>, as a Blazor Web App does.</summary>
        InteractiveServerComponents,
    }

    /// <summary>Which of the two registrations comes first.</summary>
    public enum Order
    {
        HostFirst,
        DashboardFirst,
    }

    [Test]
    public async Task TheCircuitHubKeepsTheHostsOptions([Values] HostBlazor hostBlazor, [Values] Order order)
    {
        await using WebApplication app = CreateApp(hostBlazor, order);

        HubOptions hub = ComponentHubOptions(app.Services);

        hub.ClientTimeoutInterval.Should().Be(HostClientTimeout,
            "a second registration of Blazor Server copies SignalR's global options onto the circuit hub after the host's own");
        hub.MaximumReceiveMessageSize.Should().Be(HostMaximumReceiveMessageSize);
        hub.SupportedProtocols.Should().Equal(["blazorpack"], "Blazor's own setting of the hub still applies");
    }

    [Test]
    public async Task TheCircuitKeepsTheHostsOptions([Values] HostBlazor hostBlazor, [Values] Order order)
    {
        await using WebApplication app = CreateApp(hostBlazor, order);

        CircuitOptions circuit = app.Services.GetRequiredService<IOptions<CircuitOptions>>().Value;

        circuit.DisconnectedCircuitRetentionPeriod.Should().Be(HostCircuitRetention);
        circuit.DisconnectedCircuitMaxRetained.Should().Be(HostCircuitsRetained);
        circuit.DetailedErrors.Should().BeTrue();
    }

    /// <summary>
    /// Mapped on its own, under the default path and a custom one, the dashboard serves its pages and its circuit beside
    /// an application's own Blazor Server: an application that only called <c>AddServerSideBlazor</c> has no provider
    /// for the server render mode's endpoints of its own.
    /// </summary>
    [Test]
    public async Task TheStandaloneDashboardWorksBesideTheHostsBlazor(
        [Values] HostBlazor hostBlazor,
        [Values] Order order,
        [Values("/quartz", "/ops/scheduler")] string dashboardPath)
    {
        await using WebApplication app = CreateApp(hostBlazor, order, options => options.DashboardPath = dashboardPath);
        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();

        string circuitPath = dashboardPath == "/quartz" ? "/_blazor" : dashboardPath + "/_blazor";
        await ShouldServeTheDashboard(app, dashboardPath, circuitPath);
    }

    [Test]
    public async Task TheDashboardIntegratedIntoTheHostsBlazorWorks([Values] Order order)
    {
        await using WebApplication app = CreateApp(HostBlazor.InteractiveServerComponents, order);
        app.UseAntiforgery();
        RazorComponentsEndpointConventionBuilder blazor = app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
        app.MapQuartzDashboard(blazor).AllowAnonymous();

        await ShouldServeTheDashboard(app, "/quartz", "/_blazor");
    }

    /// <summary>
    /// The application's Blazor Server has registered SignalR whole, so the dashboard adds only its hubs' payload format.
    /// Every <c>AddSignalR</c> sets <c>WebSocketOptions.KeepAliveInterval</c> to zero, and one more would undo what the
    /// application configured since for its own WebSockets.
    /// </summary>
    [Test]
    public async Task TheHostsWebSocketKeepAliveStands([Values] HostBlazor hostBlazor)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        AddHostBlazor(builder.Services, hostBlazor);
        builder.Services.Configure<WebSocketOptions>(static options => options.KeepAliveInterval = HostWebSocketKeepAlive);
        builder.Services.AddQuartzDashboard();

        await using WebApplication app = builder.Build();
        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();

        app.Services.GetRequiredService<IOptions<WebSocketOptions>>().Value.KeepAliveInterval.Should().Be(HostWebSocketKeepAlive);
        ShouldWriteTheHubsEnumsAsNames(app.Services);
        await ShouldServeTheDashboard(app, "/quartz", "/_blazor");
    }

    [Test]
    public async Task AHostWithoutBlazorGetsItFromTheDashboard()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzDashboard();

        await using WebApplication app = builder.Build();
        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();

        ComponentHubOptions(app.Services).SupportedProtocols.Should().Equal(["blazorpack"]);
        ShouldWriteTheHubsEnumsAsNames(app.Services);
        await ShouldServeTheDashboard(app, "/quartz", "/_blazor");
    }

    private static WebApplication CreateApp(HostBlazor hostBlazor, Order order, Action<QuartzDashboardOptions>? configureDashboard = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();

        if (order == Order.HostFirst)
        {
            AddHostBlazor(builder.Services, hostBlazor);
            builder.Services.AddQuartzDashboard(configureDashboard);
        }
        else
        {
            builder.Services.AddQuartzDashboard(configureDashboard);
            AddHostBlazor(builder.Services, hostBlazor);
        }

        return builder.Build();
    }

    private static void AddHostBlazor(IServiceCollection services, HostBlazor hostBlazor)
    {
        Action<CircuitOptions> circuit = static options =>
        {
            options.DisconnectedCircuitRetentionPeriod = HostCircuitRetention;
            options.DisconnectedCircuitMaxRetained = HostCircuitsRetained;
            options.DetailedErrors = true;
        };

        IServerSideBlazorBuilder blazor = hostBlazor == HostBlazor.ServerSideBlazor
            ? services.AddServerSideBlazor(circuit)
            : services.AddRazorComponents().AddInteractiveServerComponents(circuit);

        blazor.AddHubOptions(static options =>
        {
            options.ClientTimeoutInterval = HostClientTimeout;
            options.MaximumReceiveMessageSize = HostMaximumReceiveMessageSize;
        });
    }

    /// <summary>
    /// The options of Blazor's circuit hub. Its type, <c>ComponentHub</c>, is internal to Blazor, so the options' type is
    /// made from it rather than named.
    /// </summary>
    private static HubOptions ComponentHubOptions(IServiceProvider services)
    {
        Type hub = typeof(CircuitOptions).Assembly.GetType("Microsoft.AspNetCore.Components.Server.ComponentHub", throwOnError: true)!;
        Type accessorType = typeof(IOptions<>).MakeGenericType(typeof(HubOptions<>).MakeGenericType(hub));
        object accessor = services.GetRequiredService(accessorType);
        return (HubOptions) accessorType.GetProperty(nameof(IOptions<object>.Value))!.GetValue(accessor)!;
    }

    /// <summary>The dashboard's hubs write the scheduler's status as its name, the way Quartz writes it on every other wire.</summary>
    private static void ShouldWriteTheHubsEnumsAsNames(IServiceProvider services)
    {
        JsonSerializerOptions payloads = services.GetRequiredService<IOptions<JsonHubProtocolOptions>>().Value.PayloadSerializerOptions;
        JsonSerializer.Serialize(SchedulerStatus.Standby, payloads).Should().Be("\"Standby\"");
    }

    /// <summary>The dashboard serves its page, the circuit the page connects to and its own hub.</summary>
    private static async Task ShouldServeTheDashboard(WebApplication app, string dashboardPath, string circuitPath)
    {
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();

            using HttpResponseMessage page = await client.GetAsync(dashboardPath);
            page.StatusCode.Should().Be(HttpStatusCode.OK);

            await ShouldNegotiate(client, circuitPath);
            await ShouldNegotiate(client, dashboardPath + "/hub");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task ShouldNegotiate(HttpClient client, string hubPath)
    {
        using HttpResponseMessage negotiation = await client.PostAsync(hubPath + "/negotiate?negotiateVersion=1", content: null);
        negotiation.StatusCode.Should().Be(HttpStatusCode.OK, "the hub at {0} answers a negotiation", hubPath);
        (await negotiation.Content.ReadAsStringAsync()).Should().Contain("connectionToken");
    }
}
