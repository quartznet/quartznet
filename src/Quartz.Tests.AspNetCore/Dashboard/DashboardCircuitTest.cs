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

using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using FakeItEasy;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The dashboard's own document and the circuit it starts, over the wire: the page is fetched, and Blazor's hub is called
/// with what is in it, as <c>blazor.web.js</c> does. So the visitors are the ones ASP.NET Core authenticates on the request
/// and on the connection.
/// </summary>
public class DashboardCircuitTest
{
    private const string OtherScheme = "other-scheme";
    private const string Path = "/ops/quartz";
    private const string Opened = "the dashboard is open";
    private const string Second = "second";

    /// <summary>
    /// The policies that open the document and that a circuit cannot answer: they need the request, or a scheme that is not
    /// the application's default. The circuit is the same visitor's, so it is not asked to.
    /// </summary>
    [Test]
    public async Task ADocumentsOwnVisitorNeedsNoAnswerFromTheCircuit([Values] StatedBy statedBy, [Values] bool otherScheme, [Values] bool besideABlazorApp)
    {
        await using Browser browser = await Browser.Start(statedBy, otherScheme, besideABlazorApp);
        string document = await browser.Get("admin");

        await using Circuit circuit = await browser.Connect("admin", document);

        await circuit.Shows(Opened);
        if (statedBy == StatedBy.FallbackPolicy && Environment.Version.Major >= 11)
        {
            // From .NET 11 on, SignalR holds a hub method that has any attribute to the fallback policy, though the hub is
            // open to everyone (dotnet/aspnetcore#69624). The compiler puts one on ConnectCircuit, and no request is there for
            // the policy. So the circuit works, and cannot be taken up again. When this fails, the framework is fixed: the
            // test then goes on below on every runtime, and embed.md need not say it.
            await circuit.Navigate("/actions");
            await circuit.Shows("Action Log");
            circuit.Text.Should().NotContain("Not authorized");
            Func<Task> reconnects = () => circuit.Reconnect("admin");
            (await reconnects.Should().ThrowAsync<HubException>()).WithMessage("Failed to invoke 'ConnectCircuit' because user is unauthorized*");
            return;
        }

        await circuit.Reconnect("admin");
        await circuit.Navigate("/actions");
        await circuit.Shows("Action Log");
        circuit.Text.Should().NotContain("Not authorized");
    }

    /// <summary>The browser remembers the scheduler of the last visit, and the document is about it from the start.</summary>
    [Test]
    public async Task ADocumentIsAboutTheSchedulerTheBrowserRemembers()
    {
        await using Browser browser = await Browser.Start(StatedBy.AuthorizationPolicyOption, otherScheme: false, besideABlazorApp: false);

        string document = await browser.Get("admin", remembered: Second);

        Regex.Match(document, "<option[^>]* selected[^>]*>").Value.Should().Contain($"value=\"{Second}\"");
    }

    [Test]
    public async Task ACircuitThatReturnsWithSomebodyElseIsAskedAbout()
    {
        await using Browser browser = await Browser.Start(StatedBy.RequireAuthorizationOnTheMapping, otherScheme: false, besideABlazorApp: true);
        await using Circuit circuit = await browser.Connect("admin", await browser.Get("admin"));
        await circuit.Shows(Opened);

        await circuit.Reconnect(user: null);

        await circuit.Shows("Not authorized");
    }

    /// <summary>The document's answer is about the visitor it was sent to. The circuit asks about any other.</summary>
    [Test]
    public async Task ACircuitOfSomebodyElseIsAskedAbout([Values] bool besideABlazorApp)
    {
        await using Browser browser = await Browser.Start(StatedBy.RequireAuthorizationOnTheMapping, otherScheme: false, besideABlazorApp);
        string document = await browser.Get("admin");
        Fake.ClearRecordedCalls(browser.Api);

        await using Circuit circuit = await browser.Connect(user: null, document);

        await circuit.Shows("Not authorized");
        circuit.Text.Should().NotContain(Opened);
        Fake.GetCalls(browser.Api).Should().BeEmpty();
    }

    /// <summary>
    /// What the browser sends is for the visitor whose page it is, whoever is there when it has been done. The toasts and
    /// the action log go by that.
    /// </summary>
    [Test]
    public async Task WhatTheBrowserSendsIsForTheVisitorOfItsPage()
    {
        await using Browser browser = await Browser.Start(StatedBy.AuthorizationPolicyOption, otherScheme: false, besideABlazorApp: false);
        TaskCompletionSource<string?> actingFor = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => browser.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._)).ReturnsLazily(() =>
        {
            actingFor.TrySetResult(browser.Connections.Last().ActingFor?.Identity?.Name);
            return new ValueTask<PagedResult<Quartz.Dashboard.Services.JobKeyDto>>(new PagedResult<Quartz.Dashboard.Services.JobKeyDto>([], HasMore: false, TotalCount: 0));
        });
        await using Circuit circuit = await browser.Connect("admin", await browser.Get("admin"));
        await circuit.Shows(Opened);

        await circuit.Navigate("/jobs");

        (await actingFor.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().Be("admin");
    }

    /// <summary>The connection of a circuit, which the test can look at.</summary>
    private sealed class SeenConnection : DashboardConnection
    {
        public SeenConnection(AuthenticationStateProvider provider, ConcurrentQueue<DashboardConnection> seen)
            : base(provider)
        {
            seen.Enqueue(this);
        }
    }

    /// <summary>A sign-in under <see cref="OtherScheme" />, named by a header as the default scheme's is.</summary>
    private sealed class OtherSchemeHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string UserHeader = "X-Other-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string? user = Request.Headers[UserHeader];
            return Task.FromResult(string.IsNullOrEmpty(user)
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], OtherScheme)), OtherScheme)));
        }
    }

    /// <summary>The application, and what a browser does with it.</summary>
    private sealed class Browser : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly string userHeader;

        private Browser(WebApplication app, IQuartzApiClient api, string userHeader)
        {
            this.app = app;
            this.userHeader = userHeader;
            Api = api;
        }

        public IQuartzApiClient Api { get; }

        /// <summary>What the circuits, and the documents before them, know of who is there.</summary>
        public ConcurrentQueue<DashboardConnection> Connections => app.Services.GetRequiredService<ConcurrentQueue<DashboardConnection>>();

        public static async Task<Browser> Start(StatedBy statedBy, bool otherScheme, bool besideABlazorApp)
        {
            IQuartzApiClient api = A.Fake<IQuartzApiClient>();
            A.CallTo(() => api.GetSchedulers(A<CancellationToken>._)).ReturnsLazily(static () => new ValueTask<List<SchedulerHeaderDto>>(
                [
                    new SchedulerHeaderDto(Opened, "node-1", SchedulerStatus.Running, SchedulerOrigin.Container),
                    new SchedulerHeaderDto(Second, "node-1", SchedulerStatus.Running, SchedulerOrigin.Container),
                ]));

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddRazorComponents().AddInteractiveServerComponents();
            builder.Services
                .AddAuthentication(TestAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null)
                .AddScheme<AuthenticationSchemeOptions, OtherSchemeHandler>(OtherScheme, null);
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy(HostCircuit.Policy, policy =>
                {
                    if (otherScheme)
                    {
                        policy.AddAuthenticationSchemes(OtherScheme);
                    }

                    policy.RequireAuthenticatedUser().RequireAssertion(static context => context.Resource is HttpContext);
                });
                if (statedBy == StatedBy.FallbackPolicy)
                {
                    options.FallbackPolicy = options.GetPolicy(HostCircuit.Policy);
                }
            });
            builder.Services.AddQuartz();
            builder.Services.AddSingleton(api);
            builder.Services.AddSingleton(new ConcurrentQueue<DashboardConnection>());
            builder.Services.AddScoped<DashboardConnection, SeenConnection>();
            builder.Services.AddQuartzDashboard(options =>
            {
                options.DashboardPath = Path;
                options.AuthorizationPolicy = statedBy == StatedBy.AuthorizationPolicyOption ? HostCircuit.Policy : null;
            });

            WebApplication app = builder.Build();
            app.UseAntiforgery();
            if (besideABlazorApp)
            {
                app.MapRazorComponents<TestHostApp>().AddInteractiveServerRenderMode();
            }

            IEndpointConventionBuilder dashboard = app.MapQuartzDashboard();
            if (statedBy == StatedBy.RequireAuthorizationOnTheMapping)
            {
                dashboard.RequireAuthorization(HostCircuit.Policy);
            }

            await app.StartAsync();
            return new Browser(app, api, otherScheme ? OtherSchemeHandler.UserHeader : TestAuthenticationHandler.UserHeader);
        }

        /// <summary>The document of the Schedulers page, as <paramref name="user" /> is sent it.</summary>
        public async Task<string> Get(string user, string? remembered = null)
        {
            using HttpClient client = app.GetTestClient();
            if (remembered is not null)
            {
                client.DefaultRequestHeaders.Add("Cookie", $"{SchedulerState.SchedulerCookieName}={remembered}");
            }

            client.DefaultRequestHeaders.Add(userHeader, user);
            return await client.GetStringAsync(Path + "/schedulers");
        }

        /// <summary>Starts a circuit with what is in <paramref name="document" />.</summary>
        public async Task<Circuit> Connect(string? user, string document)
        {
            Circuit circuit = new(async (text, connectingUser) =>
            {
                HubConnection connection = Connection(connectingUser, text);
                await connection.StartAsync();
                return connection;
            });
            await circuit.Start(user, app.GetTestServer().BaseAddress, document);
            return circuit;
        }

        private HubConnection Connection(string? user, Action<string> receive)
        {
            HubConnectionBuilder builder = new();
            builder.WithUrl(new Uri(app.GetTestServer().BaseAddress, Path + "/_blazor"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
                if (user is not null)
                {
                    options.Headers.Add(userHeader, user);
                }
            });

            // Blazor's own protocol, which the server has and does not publish.
            builder.Services.AddSingleton(app.Services.GetServices<IHubProtocol>().Single(static protocol => protocol.Name == "blazorpack"));

            HubConnection connection = builder.Build();
            connection.On<int, byte[]>("JS.RenderBatch", async (batch, data) =>
            {
                receive(Encoding.UTF8.GetString(data));
                await connection.SendAsync("OnRenderCompleted", (long) batch, null);
            });
            connection.On<string>("JS.Error", error => receive("circuit error: " + error));
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>One circuit, and the text it has drawn since its connection was made.</summary>
    private sealed class Circuit(Func<Action<string>, string?, Task<HubConnection>> connect) : IAsyncDisposable
    {
        private readonly StringBuilder text = new();
        private HubConnection connection = null!;
        private string secret = null!;
        private Uri server = null!;

        public string Text
        {
            get
            {
                lock (text)
                {
                    return text.ToString();
                }
            }
        }

        public async Task Start(string? user, Uri address, string document)
        {
            server = address;
            connection = await connect(Receive, user);

            string state = Regex.Match(document, "<!--Blazor-Server-Component-State:(.*?)-->").Groups[1].Value;
            secret = await connection.InvokeAsync<string>("StartCircuit", new Uri(server, Path + "/").ToString(), new Uri(server, Path + "/schedulers").ToString(), "[]", state);
            secret.Should().NotBeNullOrEmpty();

            JsonArray operations = [];
            foreach (Match match in Regex.Matches(document, "<!--Blazor:(\\{.*?\\})-->"))
            {
                JsonObject marker = JsonNode.Parse(match.Groups[1].Value)!.AsObject();
                if (marker["type"]?.GetValue<string>() == "server")
                {
                    operations.Add(new JsonObject { ["type"] = "add", ["ssrComponentId"] = operations.Count + 1, ["marker"] = marker.DeepClone() });
                }
            }

            operations.Should().HaveCount(2, "the document's head and its body are interactive");
            JsonObject batch = new() { ["batchId"] = 1, ["operations"] = operations };
            await connection.SendAsync("UpdateRootComponents", batch.ToJsonString(), state);
        }

        /// <summary>The connection is lost, and one that is <paramref name="user" />'s takes the circuit up again.</summary>
        public async Task Reconnect(string? user)
        {
            await connection.DisposeAsync();
            lock (text)
            {
                text.Clear();
            }

            connection = await connect(Receive, user);
            (await connection.InvokeAsync<bool>("ConnectCircuit", secret)).Should().BeTrue();
        }

        /// <summary>Goes to a page as a link of the dashboard does. What the circuit was told before has happened by then.</summary>
        public Task Navigate(string page) => connection.SendAsync("OnLocationChanged", new Uri(server, Path + page).ToString(), null, false);

        public async Task Shows(string expected)
        {
            await Eventually.Until(() => Text.Contains(expected, StringComparison.Ordinal));
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();

        private void Receive(string drawn)
        {
            lock (text)
            {
                text.Append(drawn);
            }
        }
    }
}
