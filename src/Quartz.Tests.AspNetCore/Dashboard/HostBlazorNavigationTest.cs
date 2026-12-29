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
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;

using Bunit;
using Bunit.Rendering;

using FakeItEasy;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// Inside an application's own Blazor app, a visitor goes from one of the application's pages to the dashboard's
/// without an HTTP request, so what the pages' endpoints ask for is asked in the circuit as well.
/// </summary>
/// <remarks>
/// Each case runs the application's real container and endpoints, and renders the application's router as its circuit
/// does: the visitor is the one the circuit was given, and the address changes with no request.
/// </remarks>
public class HostBlazorNavigationTest
{
    private const string Policy = "SchedulerAdmins";
    private const string Role = "scheduler-admin";
    private const string Scheduler = "AcmeScheduler";
    private const string Refusal = "[data-testid=page-not-authorized]";

    /// <summary>The layout's list of schedulers, which is read and drawn with every page.</summary>
    private const string Picker = ".qz-scheduler-selector";

    private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());
    private static readonly ClaimsPrincipal SignedIn = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], "test"));
    private static readonly ClaimsPrincipal Admin = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, Role)], "test"));

    /// <summary>Where an application says who may open the dashboard.</summary>
    public enum StatedBy
    {
        AuthorizationPolicyOption,
        RequireAuthorizationOnTheMapping,
        FallbackPolicy,
    }

    /// <summary>Every page of the dashboard, so one added later is held to this too.</summary>
    private static IEnumerable<TestCaseData> Pages()
    {
        return typeof(QuartzDashboardApp).Assembly.GetTypes()
            .Where(static type => type.GetCustomAttribute<RouteAttribute>() is not null)
            .Select(static type => new TestCaseData(Regex.Replace(type.GetCustomAttribute<RouteAttribute>()!.Template, "{[^}]*}", "x")).SetArgDisplayNames(type.Name));
    }

    [TestCaseSource(nameof(Pages))]
    public async Task NoPageOpensForAVisitorThePolicyRefuses(string address)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Anonymous);

        circuit.Navigate(address);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Page.FindAll(".qz-layout").Should().BeEmpty("neither the page is drawn nor the menu and the picker around it");
        Fake.GetCalls(circuit.Api).Should().BeEmpty("a page that is refused reads nothing on the visitor's behalf");
    }

    [Test]
    public async Task ARefusedVisitorIsOfferedTheAddressThroughTheServer()
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Anonymous);

        circuit.Navigate("/quartz/jobs?group=reports");

        AngleSharp.Dom.IElement link = circuit.Page.Find(Refusal + " a");
        link.GetAttribute("href").Should().EndWith("/quartz/jobs?group=reports");
        link.GetAttribute("target").Should().Be("_top",
            "Blazor follows a link without a target in the circuit, which would refuse again; a request gets the application's sign-in");
    }

    [Test]
    public async Task WhoeverMayOpenTheAddressMayNavigateToIt([Values] StatedBy statedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(statedBy, Admin);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));
        circuit.Page.FindAll(Refusal).Should().BeEmpty();
    }

    [Test]
    public async Task WhoeverMayNotOpenTheAddressMayNotNavigateToIt([Values] StatedBy statedBy, [Values] bool signedIn)
    {
        await using HostCircuit circuit = await HostCircuit.Open(statedBy, signedIn ? SignedIn : Anonymous);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        Fake.GetCalls(circuit.Api).Should().BeEmpty();
    }

    /// <summary>A circuit starts at the address its client names, which need not be the one a request was answered for.</summary>
    [Test]
    public async Task ACircuitThatStartsOnAPageIsAskedToo()
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Anonymous, startsAt: "/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        Fake.GetCalls(circuit.Api).Should().BeEmpty();
    }

    [Test]
    public async Task ADashboardOpenToEveryoneStaysOpen()
    {
        await using HostCircuit circuit = await HostCircuit.Open(statedBy: null, Anonymous);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));
    }

    [Test]
    public async Task WhatTheApplicationOpensToEveryoneIsOpen([Values] StatedBy statedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(statedBy, Anonymous, map: static dashboard => dashboard.AllowAnonymous());

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));
    }

    /// <summary>
    /// The application's router can know the pages though nothing mapped the dashboard, as where only some environments
    /// do. No endpoint states anything then. A policy of the application's admits whoever it names, and without one the
    /// pages are nobody's, because nothing offered them.
    /// </summary>
    [TestCase(StatedBy.AuthorizationPolicyOption, true)]
    [TestCase(StatedBy.FallbackPolicy, true)]
    [TestCase(null, false)]
    public async Task APageNothingMappedOpensOnlyForWhoeverAPolicyAdmits(StatedBy? statedBy, bool opensForAnAdmin)
    {
        await using HostCircuit circuit = await HostCircuit.Open(statedBy, Anonymous, mapsTheDashboard: false);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        Fake.GetCalls(circuit.Api).Should().BeEmpty();

        await circuit.SignInAs(Admin);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Picker).Should().HaveCount(opensForAnAdmin ? 1 : 0));
        circuit.Page.FindAll(Refusal).Should().HaveCount(opensForAnAdmin ? 0 : 1);
    }

    /// <summary>
    /// An application that cascades its authentication state has its own <c>[Authorize]</c> pages go when the visitor signs
    /// out in an open circuit, and the dashboard's go with them.
    /// </summary>
    [Test]
    public async Task AnOpenPageGoesWhenTheVisitorSignsOutAndComesBackWhenTheySignIn()
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin);
        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));

        await circuit.SignInAs(Anonymous);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Page.Markup.Should().NotContain(Scheduler);

        await circuit.SignInAs(Admin);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));
        circuit.Page.FindAll(Refusal).Should().BeEmpty();
    }

    /// <summary>
    /// A policy can take its time, reading a table of members for one. A page the visitor has left by then is not started:
    /// it would read for nobody, and one that uses what it let go of would end the circuit.
    /// </summary>
    [TestCaseSource(nameof(Pages))]
    public async Task APageLeftBeforeThePolicyAnsweredIsNeverStarted(string address)
    {
        TaskCompletionSource<bool> membership = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, policy: policy => policy.RequireAssertion(_ => membership.Task));
        circuit.Navigate(address);
        circuit.Page.FindAll(Refusal).Should().BeEmpty("nobody has been refused yet");

        circuit.Navigate("/host-page");
        membership.SetResult(true);

        // The Action Log reads nothing and its picker the schedulers, once, so whatever else was read, the page that was
        // left did.
        circuit.Navigate("/quartz/actions");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Picker).TextContent.Should().Contain(Scheduler));
        circuit.EndedBy.Should().BeNull();
        A.CallTo(() => circuit.Api.GetSchedulers()).MustHaveHappenedOnceExactly();
        Fake.GetCalls(circuit.Api).Select(static call => call.Method.Name).Should()
            .BeSubsetOf([nameof(IQuartzApiClient.GetSchedulers), nameof(IQuartzApiClient.GetScheduler)]);
    }

    /// <summary>The policy's answer about who the visitor was can come after its answer about who they are now.</summary>
    [Test]
    public async Task AnAnswerFromBeforeTheVisitorSignedOutOpensNothing()
    {
        TaskCompletionSource asAdmin = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: policy => policy.RequireAssertion(async context =>
            {
                if (!context.User.IsInRole(Role))
                {
                    return false;
                }

                await asAdmin.Task;
                return true;
            }));
        circuit.Navigate("/quartz/jobs");
        await circuit.SignInAs(Anonymous);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());

        asAdmin.SetResult();

        // Long enough for the late answer to arrive: a page it had opened would have read by then.
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        circuit.Page.FindAll(Refusal).Should().ContainSingle();
        Fake.GetCalls(circuit.Api).Should().BeEmpty();
    }

    /// <summary>
    /// One layout holds the page that is left and the one that is wanted, and the policy is asked about each: the wanted
    /// page is not started on the answer that let the visitor see the other.
    /// </summary>
    [Test]
    public async Task ThePageOnScreenStaysUntilThePolicyAnsweredForTheNext()
    {
        ConcurrentQueue<TaskCompletionSource<bool>> questions = [];
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, policy: policy => policy.RequireAssertion(_ =>
        {
            TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            questions.Enqueue(answer);
            return answer.Task;
        }));
        circuit.Navigate("/quartz/actions");
        Answer(true);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindComponents<ActionLog>().Should().ContainSingle());

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => questions.Should().ContainSingle());
        circuit.Page.FindComponents<ActionLog>().Should().ContainSingle();
        circuit.Page.FindComponents<Jobs>().Should().BeEmpty();

        Answer(false);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Page.FindAll(".qz-layout").Should().BeEmpty();

        void Answer(bool admitted)
        {
            TaskCompletionSource<bool>? question = null;
            circuit.Page.WaitForState(() => questions.TryDequeue(out question));
            question!.SetResult(admitted);
        }
    }

    /// <summary>
    /// In a document of the dashboard's own, a circuit starts the router only for a visitor whose request for a page was
    /// authorized, so the pages do not ask again: a policy that reads the request, as one about an address or a port does,
    /// has none to read there.
    /// </summary>
    [Test]
    public async Task TheDashboardsOwnRouterLeavesThePolicyToItsEndpoints()
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: static policy => policy.RequireAssertion(static context => context.Resource is HttpContext));

        IRenderedComponent<Routes> standalone = circuit.RenderTheDashboardsOwnRouter("/quartz/jobs");

        standalone.WaitForAssertion(() => standalone.Find(Picker).TextContent.Should().Contain(Scheduler));
        standalone.FindComponents<Jobs>().Should().ContainSingle();
    }

    /// <summary>
    /// The application, one circuit of it, and the browser's half: bUnit renders the application's router over the
    /// circuit's services.
    /// </summary>
    private sealed class HostCircuit : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly AsyncServiceScope circuit;
        private readonly BunitContext browser = new();

        private HostCircuit(WebApplication app, IQuartzApiClient api)
        {
            this.app = app;
            Api = api;
            circuit = app.Services.CreateAsyncScope();

            browser.JSInterop.Mode = JSRuntimeMode.Loose;
            browser.AddBunitPersistentComponentState();
            browser.Services.AddFallbackServiceProvider(circuit.ServiceProvider);
            browser.Services.AddSingleton(circuit.ServiceProvider.GetRequiredService<AuthenticationStateProvider>());
        }

        /// <summary>What the pages read from.</summary>
        public IQuartzApiClient Api { get; }

        /// <summary>What the application's router shows.</summary>
        public IRenderedComponent<ContainerFragment> Page { get; private set; } = null!;

        public static async Task<HostCircuit> Open(
            StatedBy? statedBy,
            ClaimsPrincipal visitor,
            Action<AuthorizationPolicyBuilder>? policy = null,
            Action<IEndpointConventionBuilder>? map = null,
            bool mapsTheDashboard = true,
            string startsAt = "/host-page")
        {
            policy ??= static policy => policy.RequireRole(Role);

            IQuartzApiClient api = A.Fake<IQuartzApiClient>();
            A.CallTo(() => api.GetSchedulers()).ReturnsLazily(() => Task.FromResult<List<SchedulerHeaderDto>>(
                [new SchedulerHeaderDto(Scheduler, "node-1", "Running")]));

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
            builder.Services.AddQuartzDashboard(options =>
                options.AuthorizationPolicy = statedBy == StatedBy.AuthorizationPolicyOption ? Policy : null);

            WebApplication app = builder.Build();
            app.UseAntiforgery();
            RazorComponentsEndpointConventionBuilder blazor = app.MapRazorComponents<TestHostDocument>().AddInteractiveServerRenderMode();
            if (mapsTheDashboard)
            {
                RazorComponentsEndpointConventionBuilder dashboard = app.MapQuartzDashboard(blazor);
                if (statedBy == StatedBy.RequireAuthorizationOnTheMapping)
                {
                    dashboard.RequireAuthorization(Policy);
                }

                map?.Invoke(dashboard);
            }

            await app.StartAsync();

            HostCircuit circuit = new(app, api);
            circuit.SetVisitor(visitor);
            circuit.Navigate(startsAt);
            circuit.Page = circuit.browser.Render(static builder =>
            {
                builder.OpenComponent<CascadingAuthenticationState>(0);
                builder.AddComponentParameter(1, nameof(CascadingAuthenticationState.ChildContent), (RenderFragment) (static content =>
                {
                    content.OpenComponent<TestHostRoutes>(0);
                    content.CloseComponent();
                }));
                builder.CloseComponent();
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

        public Task SignInAs(ClaimsPrincipal visitor)
        {
            return browser.Renderer.Dispatcher.InvokeAsync(() => SetVisitor(visitor));
        }

        public IRenderedComponent<Routes> RenderTheDashboardsOwnRouter(string address)
        {
            Navigate(address);
            return browser.Render<Routes>();
        }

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
}
