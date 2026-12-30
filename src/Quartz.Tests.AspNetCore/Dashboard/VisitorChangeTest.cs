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

using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The policy that opens the dashboard is about the visitor who is there: it is asked again when the visitor of an open
/// circuit changes, whichever router opened the page and whether or not the application cascades its authentication state.
/// </summary>
public class VisitorChangeTest
{
    private const string Role = HostCircuit.Role;
    private const string Scheduler = HostCircuit.Scheduler;
    private const string Refusal = HostCircuit.Refusal;

    /// <summary>What Blazor calls in the browser to focus an element.</summary>
    private const string Focus = "Blazor._internal.domWrapper.focus";

    private static readonly ClaimsPrincipal Anonymous = HostCircuit.Anonymous;
    private static readonly ClaimsPrincipal SignedIn = HostCircuit.SignedIn;
    private static readonly ClaimsPrincipal Admin = HostCircuit.Admin;

    /// <summary>Every page of the dashboard under every router, so one added later is held to this too.</summary>
    private static IEnumerable<TestCaseData> PagesUnderEveryRouter()
    {
        return
            from openedBy in Enum.GetValues<OpenedBy>()
            from type in typeof(QuartzDashboardApp).Assembly.GetTypes()
            let route = type.GetCustomAttribute<RouteAttribute>()
            where route is not null
            select new TestCaseData(openedBy, Regex.Replace(route.Template, "{[^}]*}", "x")).SetArgDisplayNames(openedBy.ToString(), type.Name);
    }

    [TestCaseSource(nameof(PagesUnderEveryRouter))]
    public async Task AnOpenPageGoesWithItsVisitor(OpenedBy openedBy, string address)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: address, openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());

        await circuit.SignInAs(Anonymous);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Page.FindAll("[data-testid=page-header]").Should().BeEmpty("nothing of the page itself is left");
        circuit.Page.Markup.Should().NotContain(Scheduler, "the dashboard's header names the schedulers too");
        circuit.EndedBy.Should().BeNull();
    }

    [Test]
    public async Task ThePolicyIsAskedAgainWhereverItIsStated([Values] StatedBy statedBy, [Values] OpenedBy openedBy)
    {
        string refusal = HostCircuit.RefusalOf(statedBy, openedBy);
        await using HostCircuit circuit = await HostCircuit.Open(statedBy, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));

        await circuit.SignInAs(SignedIn);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(refusal).Should().ContainSingle());
        circuit.Page.Markup.Should().NotContain(Scheduler);

        await circuit.SignInAs(Admin);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));
        circuit.Page.FindAll(refusal).Should().BeEmpty();
    }

    /// <summary>
    /// Open to everyone as far as the dashboard goes. An application's router that asks the fallback policy itself keeps to
    /// its own answer.
    /// </summary>
    [Test]
    public async Task ADashboardOpenToEveryoneStaysOpenWhoeverIsThere([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.FallbackPolicy, Admin, map: static dashboard => dashboard.AllowAnonymous(), startsAt: "/quartz/schedulers", openedBy: openedBy);

        await circuit.SignInAs(Anonymous);
        await circuit.Rendered();

        if (HostCircuit.RouterAsks(StatedBy.FallbackPolicy, openedBy))
        {
            circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(HostCircuit.RoutersRefusal).Should().ContainSingle());
            return;
        }

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));
        circuit.Page.FindAll(Refusal).Should().BeEmpty();
    }

    /// <summary>Currently Executing reads every second, until the page is not the visitor's any more.</summary>
    [Test]
    public async Task APageThatWentReadsNoMore([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/executing");
        circuit.Page.WaitForAssertion(() => Reads(circuit).Should().BePositive());
        int opened = Reads(circuit);
        circuit.Clock.Advance(TimeSpan.FromSeconds(1));
        circuit.Page.WaitForAssertion(() => Reads(circuit).Should().BeGreaterThan(opened));

        await circuit.SignInAs(Anonymous);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        Fake.ClearRecordedCalls(circuit.Api);
        for (int second = 0; second < 5; second++)
        {
            circuit.Clock.Advance(TimeSpan.FromSeconds(1));
            await circuit.Rendered();
        }

        // Another scheduler is what every page reads again for, as long as it listens.
        circuit.Select("another");
        await circuit.Rendered();

        Fake.GetCalls(circuit.Api).Should().BeEmpty();
    }

    [Test]
    public async Task AStreamEndsWithItsVisitor([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/live");
        circuit.Page.WaitForAssertion(() => circuit.Events.Open.Should().Be(1));

        await circuit.SignInAs(Anonymous);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());

        // The stream can end after the last render, and bUnit's waits look again only at a render, so this one waits by itself.
        await Eventually.Until(() => circuit.Events.Open == 0);
    }

    /// <summary>What a page has read for one visitor is not carried over to another, whom the policy admits as well.</summary>
    [Test]
    public async Task AnotherVisitorGetsAPageOfTheirOwn([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        Schedulers first = ThePage(circuit);

        await circuit.SignInAs(HostCircuit.Visitor("admin", Role));
        await circuit.Rendered();
        ThePage(circuit).Should().BeSameAs(first, "the same visitor was reported once more, as after a reconnect");

        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        circuit.Page.WaitForAssertion(() => ThePage(circuit).Should().NotBeSameAs(first));
    }

    /// <summary>A policy can take its time. The page is not the next visitor's in the meantime.</summary>
    [Test]
    public async Task NothingOfThePageIsThereWhileThePolicyIsAskedAboutSomebodyElse([Values] OpenedBy openedBy)
    {
        TaskCompletionSource<bool> membership = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: policy => policy.RequireAssertion(context => context.User.IsInRole(Role) ? Task.FromResult(true) : membership.Task),
            startsAt: "/quartz/schedulers",
            openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Scheduler));

        await circuit.SignInAs(SignedIn);

        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().NotContain(Scheduler));
        circuit.Page.FindAll(Refusal).Should().BeEmpty("nobody has been refused yet");

        membership.SetResult(true);

        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Scheduler));
    }

    /// <summary>A policy that could not be asked has admitted nobody, and fails as one of an <c>[Authorize]</c> page does.</summary>
    [Test]
    public async Task APolicyThatFailsLeavesNothingOpen([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: static policy => policy.RequireAssertion(static context => context.User.IsInRole(Role) ? true : throw new InvalidOperationException("the members could not be read")),
            startsAt: "/quartz/schedulers",
            openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Scheduler));

        await circuit.SignInAs(SignedIn);

        // bUnit raises what a component threw from its own waits, so this one waits by itself.
        await Eventually.Until(() => circuit.EndedBy is not null);
        circuit.EndedBy.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the members could not be read");
        circuit.Page.Markup.Should().NotContain(Scheduler);
    }

    /// <summary>
    /// The dashboard's own document is a request, so its policy may read one: about an address or a port, for instance.
    /// The circuit has none, and keeps that answer for the visitor the document was sent to.
    /// </summary>
    [Test]
    public async Task APolicyThatReadsTheRequestOpensTheDashboardsOwnDocument([Values] StatedBy statedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            statedBy,
            Admin,
            policy: static policy => policy.RequireAssertion(static context => context.Resource is HttpContext),
            startsAt: "/quartz/schedulers",
            openedBy: OpenedBy.DashboardsRouter);
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));

        await circuit.SignInAs(HostCircuit.Visitor("admin", Role));
        circuit.Navigate("/quartz/actions");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindComponents<ActionLog>().Should().ContainSingle());
        circuit.Page.FindAll(Refusal).Should().BeEmpty("the visitor is the same, reported again as after a reconnect");

        await circuit.SignInAs(SignedIn);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
    }

    /// <summary>
    /// The document's answer was about a visitor who has left since. When they sign in again the policy is asked, and may
    /// have changed its mind.
    /// </summary>
    [Test]
    public async Task TheDocumentsAnswerEndsWithItsVisitor()
    {
        bool member = true;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: policy => policy.RequireAssertion(context => context.User.IsInRole(Role) && member),
            startsAt: "/quartz/schedulers",
            openedBy: OpenedBy.DashboardsRouter);
        await circuit.SignInAs(Anonymous);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        member = false;

        await circuit.SignInAs(Admin);
        await circuit.Rendered();

        circuit.Page.FindAll(Refusal).Should().ContainSingle();
        circuit.Page.Markup.Should().NotContain(Scheduler);
    }

    /// <summary>The policy decides about whom the dashboard's document was not sent to, from the circuit's start.</summary>
    [Test]
    public async Task ACircuitThatStartsForSomebodyElseIsAskedAbout([Values] StatedBy statedBy, [Values] bool admitted, [Values("/quartz/schedulers", "/quartz/no-such-page")] string address)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            statedBy,
            admitted ? HostCircuit.Visitor("another admin", Role) : Anonymous,
            startsAt: address,
            openedBy: OpenedBy.DashboardsRouter,
            sentTo: Admin);

        if (admitted)
        {
            circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());
            circuit.Page.FindAll(Refusal).Should().BeEmpty();
        }
        else
        {
            circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
            Fake.GetCalls(circuit.Api).Should().BeEmpty("neither the page nor the header around it was started");
        }
    }

    /// <summary>
    /// While the browser is gone there is nobody to read for. When it returns, Blazor names who came with it, and what the
    /// page does on its own goes on after that.
    /// </summary>
    [Test]
    public async Task APageWaitsWhileItsBrowserIsGone([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/executing");
        circuit.Page.WaitForAssertion(() => Reads(circuit).Should().BePositive());
        await circuit.Rendered();

        await circuit.Connection.OnConnectionDownAsync(null!, CancellationToken.None);
        Fake.ClearRecordedCalls(circuit.Api);
        await SkippedTick(circuit);
        Reads(circuit).Should().Be(0);

        await circuit.Connection.OnConnectionUpAsync(null!, CancellationToken.None);
        await SkippedTick(circuit);
        Reads(circuit).Should().Be(0, "Blazor has not said yet who came back");

        await circuit.SignInAs(Admin);
        circuit.Clock.Advance(TimeSpan.FromSeconds(1));
        circuit.Page.WaitForAssertion(() => Reads(circuit).Should().BePositive());
    }

    [Test]
    public async Task AStreamWaitsWhileItsBrowserIsGoneAndLosesNothing([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/live");
        circuit.Page.WaitForAssertion(() => circuit.Events.Open.Should().Be(1));

        await circuit.Connection.OnConnectionDownAsync(null!, CancellationToken.None);
        circuit.Events.Push(Fired("while-gone"));
        await Eventually.Until(() => circuit.Connection.Waiting > 0);
        await circuit.Rendered();
        circuit.Page.Markup.Should().NotContain("while-gone");

        await circuit.Connection.OnConnectionUpAsync(null!, CancellationToken.None);
        await circuit.SignInAs(Admin);

        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain("while-gone"));
    }

    /// <summary>
    /// The scheduler a visitor has selected, and the ones they were offered, are not the next visitor's. The next one gets
    /// a scheduler of their own, also in an application's router, where no header selects one.
    /// </summary>
    [Test]
    public async Task ASelectionGoesWithItsVisitor([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            HostCircuit.Visitor("payroll admin", Role, "payroll"),
            startsAt: "/quartz/schedulers",
            openedBy: openedBy,
            listing: static () => Task.FromResult<string[]>(["payroll", "reports"]),
            configure: EachSchedulerHasItsVisitors,
            services: AddSchedulerVisitors);
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain("payroll"));
        circuit.Select("payroll");
        circuit.Schedulers.RememberedSchedulerKey = "payroll";
        circuit.Navigate("/quartz/live");
        circuit.Page.WaitForAssertion(() => circuit.Events.Subscribed.Should().Equal("payroll"));

        await circuit.SignInAs(HostCircuit.Visitor("reports admin", Role, "reports"));

        circuit.Page.WaitForAssertion(() => circuit.Events.Subscribed.Should().Equal("payroll", "reports"));
        circuit.Schedulers.ActiveSchedulerName.Should().Be("reports");
        circuit.Schedulers.RememberedSchedulerKey.Should().BeNull();
        circuit.Schedulers.AvailableSchedulers.Select(static scheduler => scheduler.Key).Should().Equal("reports");
        circuit.Page.Markup.Should().NotContain("payroll");
    }

    /// <summary>A policy that could not answer for the scheduler has not admitted the visitor, and the page says why.</summary>
    [Test]
    public async Task LiveLogsSaysThatItsSchedulerCouldNotBeAskedAbout([Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            openedBy: openedBy,
            configure: EachSchedulerHasItsVisitors,
            services: static services => services.AddAuthorizationBuilder().AddPolicy("SchedulerVisitors", static policy =>
                policy.RequireAssertion(static bool (_) => throw new TimeoutException("the members could not be read"))));
        circuit.Select(Scheduler);

        circuit.Navigate("/quartz/live");

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page").TextContent.Should().Contain("the members could not be read"));
        circuit.Events.Subscribed.Should().BeEmpty();
        circuit.EndedBy.Should().BeNull();
    }

    /// <summary>
    /// A provider may report whomever it finds each time it is asked. That is no reason to ask it again, unless it found
    /// another visitor.
    /// </summary>
    [Test]
    public Task AProviderThatReportsWhenItIsAskedIsNotAskedForever(
        [Values] OpenedBy openedBy,
        [Values(Reports.AtOnce, Reports.AfterAWait, Reports.AfterItsAnswer)] Reports reports,
        [Values] bool eachSchedulerHasAPolicy)
    {
        return AReportingProviderSettles(openedBy, reports, eachSchedulerHasAPolicy);
    }

    /// <summary>
    /// A report can come before the visitor is known. An application that cascades such a one takes its pages away itself
    /// while it is not finished, so it is not one of these.
    /// </summary>
    [Test]
    public Task AnUnfinishedReportIsAboutWhomeverItNamesInTheEnd(
        [Values(OpenedBy.ApplicationsRouterWithoutACascade, OpenedBy.DashboardsRouter)] OpenedBy openedBy,
        [Values(Reports.AtOnceUnfinished, Reports.AfterItsAnswerUnfinished)] Reports reports,
        [Values] bool eachSchedulerHasAPolicy)
    {
        return AReportingProviderSettles(openedBy, reports, eachSchedulerHasAPolicy);
    }

    /// <summary>What is asked for an action, such as the name it is recorded under, is about the same visitor.</summary>
    [Test]
    public async Task AnActionLeavesThePageOfAReportingProvider([Values] OpenedBy openedBy, [Values(Reports.AtOnce, Reports.AfterAWait, Reports.AfterItsAnswer)] Reports reports)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            startsAt: "/quartz/schedulers",
            openedBy: openedBy,
            services: services => services.AddScoped<AuthenticationStateProvider>(_ => new ReportingVisitor(reports)));
        ReportingVisitor provider = (ReportingVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        DashboardPage page = Drawn(circuit)!;
        int asked = provider.Asked;

        await circuit.Run(() => circuit.Services.GetRequiredService<DashboardActionLog>().PauseDetailsFor("maintenance"));
        await circuit.Services.GetRequiredService<SchedulerAuthorization>().RequesterName();
        await circuit.Services.GetRequiredService<SchedulerAuthorization>().Visitor();
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        await circuit.Rendered();

        Drawn(circuit).Should().BeSameAs(page);
        provider.Asked.Should().Be(asked + 3);
    }

    /// <summary>
    /// Two navigations can overlap, and the first one's question end last. Whom that found is not whom the page is drawn
    /// for, so the page still goes when a read finds them.
    /// </summary>
    [Test]
    public async Task AQuestionThatCameTooLateDoesNotHideWhomItFound()
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            startsAt: "/quartz/jobs",
            openedBy: OpenedBy.DashboardsRouter,
            services: static services => services.AddScoped<AuthenticationStateProvider, HeldVisitor>());
        HeldVisitor provider = (HeldVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        provider.Hold();
        circuit.Navigate("/quartz/jobs?search=first");
        int first = provider.Held.Count;
        first.Should().BePositive();
        circuit.Navigate("/quartz/jobs?search=second");
        provider.Held.Count.Should().BeGreaterThan(first);
        int rendered = circuit.Page.RenderCount;
        provider.Held.Skip(first).ToList().ForEach(static lookup => lookup.SetResult(Admin));
        circuit.Page.WaitForAssertion(() => circuit.Page.RenderCount.Should().BeGreaterThan(rendered));

        provider.Becomes(Anonymous);
        provider.Held.Take(first).ToList().ForEach(static lookup => lookup.SetResult(Anonymous));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        await circuit.Rendered();
        (await circuit.Services.GetRequiredService<PageAuthorization>().StillAdmits()).Should().BeFalse();

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
    }

    /// <summary>A report that comes while the policy takes its time is about the visitor it is being asked about.</summary>
    [Test]
    public async Task ASlowPolicyIsNotAskedAgainForAReportOfItsOwnVisitor([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: static policy => policy.RequireAssertion(static async context =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                return context.User.IsInRole(Role);
            }),
            startsAt: "/quartz/jobs",
            openedBy: openedBy,
            services: static services => services.AddScoped<AuthenticationStateProvider>(static _ => new ReportingVisitor(Reports.AfterItsAnswer)));
        ReportingVisitor provider = (ReportingVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull(), TimeSpan.FromSeconds(10));
        int asked = provider.Asked;

        provider.Becomes(HostCircuit.Visitor("another admin", Role));
        (await circuit.Services.GetRequiredService<PageAuthorization>().StillAdmits()).Should().BeTrue();

        circuit.Page.WaitForAssertion(() => circuit.Schedulers.VisitorChanged.Should().BeTrue(), TimeSpan.FromSeconds(10));
        (provider.Asked - asked).Should().BeLessThan(15);
    }

    /// <summary>A read can outlast its visitor. It finds the one who is there, and the page goes without another.</summary>
    [Test]
    public async Task AReadThatOutlastsItsVisitorIsThePagesLast([Values] OpenedBy openedBy)
    {
        Task answer = Task.CompletedTask;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            startsAt: "/quartz/schedulers",
            openedBy: openedBy,
            services: static services => services.AddScoped<AuthenticationStateProvider>(static _ => new ReportingVisitor(Reports.AtOnce)));
        ReportingVisitor provider = (ReportingVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        A.CallTo(() => circuit.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._)).ReturnsLazily(() => Read());
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/executing");
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain("Nothing is running"));
        await circuit.Rendered();
        TaskCompletionSource late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        answer = late.Task;
        int read = Reads(circuit);
        await Eventually.Until(() =>
        {
            circuit.Clock.Advance(TimeSpan.FromSeconds(1));
            return Reads(circuit) > read;
        });

        provider.Becomes(Anonymous);
        read = Reads(circuit);
        late.SetResult();

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Clock.Advance(TimeSpan.FromSeconds(1));
        await circuit.Rendered();
        Reads(circuit).Should().Be(read);
        circuit.EndedBy.Should().BeNull();

        async ValueTask<PagedResult<Quartz.Dashboard.Services.FireInstanceDto>> Read()
        {
            await answer;
            await circuit.Services.GetRequiredService<SchedulerAuthorization>().EnsureOpen();
            return new PagedResult<Quartz.Dashboard.Services.FireInstanceDto>([], HasMore: false, TotalCount: 0);
        }
    }

    private static async Task AReportingProviderSettles(OpenedBy openedBy, Reports reports, bool eachSchedulerHasAPolicy)
    {
        const string Read = "Nothing is running";
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            startsAt: "/quartz/schedulers",
            openedBy: openedBy,
            configure: options => options.SchedulerAuthorizationPolicy = eachSchedulerHasAPolicy ? "Everybody" : null,
            services: services =>
            {
                services.AddScoped<AuthenticationStateProvider>(_ => new ReportingVisitor(reports));
                services.AddAuthorizationBuilder().AddPolicy("Everybody", static policy => policy.RequireAssertion(static _ => true));
            });
        ReportingVisitor provider = (ReportingVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        A.CallTo(() => circuit.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._)).ReturnsLazily(() => ReadAsTheDashboardsClientDoes());
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page table").TextContent.Should().Contain(Scheduler));
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz/executing");
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Read));
        await NextRead();
        await circuit.Rendered();
        provider.Asked.Should().BeLessThan(ReportingVisitor.Many);

        // The clock stands still, so nobody has a reason to ask by now.
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        int asked = provider.Asked;
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        provider.Asked.Should().Be(asked);

        // Found by a read of the page, and then by one of the page that opened because of that.
        provider.Becomes(HostCircuit.Visitor("another admin", HostCircuit.Role));
        await NextRead(() => circuit.Schedulers.VisitorChanged);
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.VisitorChanged.Should().BeTrue());
        circuit.Select(Scheduler);
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Read));
        await circuit.Rendered();
        provider.Becomes(Anonymous);
        await NextRead(() => circuit.Page.FindAll(Refusal).Count > 0);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        provider.Asked.Should().BeLessThan(ReportingVisitor.Many);
        circuit.EndedBy.Should().BeNull();

        // The page takes no tick while it reads, so one can pass without a read. A read that is under way finds the next
        // visitor as well, and then the page goes, and there is no other one.
        async Task NextRead(Func<bool>? gone = null)
        {
            int read = Reads(circuit);
            await Eventually.Value(
                async () =>
                {
                    circuit.Clock.Advance(TimeSpan.FromSeconds(1));
                    bool done = false;
                    await circuit.Run(() => done = Reads(circuit) > read || gone?.Invoke() == true);
                    return done;
                },
                static done => done);
        }

        async ValueTask<PagedResult<Quartz.Dashboard.Services.FireInstanceDto>> ReadAsTheDashboardsClientDoes()
        {
            await circuit.Services.GetRequiredService<SchedulerAuthorization>().EnsureOpen();
            return new PagedResult<Quartz.Dashboard.Services.FireInstanceDto>([], HasMore: false, TotalCount: 0);
        }
    }

    /// <summary>What the dashboard told a visitor is about what they did.</summary>
    [Test]
    public async Task AToastGoesWithItsVisitor([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        ThePage(circuit).Should().NotBeNull();
        ToastService toasts = circuit.Services.GetRequiredService<ToastService>();
        toasts.Error("payroll.nightly was not deleted");

        await circuit.SignInAs(HostCircuit.Visitor("admin", Role));
        await circuit.Rendered();
        toasts.Messages.Should().ContainSingle("the same visitor was reported once more");

        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));

        circuit.Page.WaitForAssertion(() => toasts.Messages.Should().BeEmpty());
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());
        circuit.Page.Markup.Should().NotContain("payroll.nightly");
    }

    /// <summary>An action can take longer than its visitor stays. It was theirs, and the one who came is told nothing of it.</summary>
    [Test]
    public async Task AnActionThatOutlivesItsVisitorIsTheirs([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        ToastService toasts = circuit.Services.GetRequiredService<ToastService>();
        DashboardActionLog log = circuit.Services.GetRequiredService<DashboardActionLog>();
        circuit.Page.WaitForAssertion(() => ThePage(circuit).Should().NotBeNull());
        TaskCompletionSource done = new();
        Task action = circuit.Act(() => Pause(done.Task));
        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.VisitorChanged.Should().BeTrue());

        done.SetResult();
        await action;

        toasts.Messages.Should().BeEmpty();
        (await log.ReadLatest(Scheduler, via: null, 1)).Should().ContainSingle().Which.User.Should().Be("admin");

        await circuit.Act(() => Pause(Task.CompletedTask));

        toasts.Messages.Should().ContainSingle();
        (await log.ReadLatest(Scheduler, via: null, 1)).Should().ContainSingle().Which.User.Should().Be("another admin");

        async Task Pause(Task whenPaused)
        {
            await whenPaused;
            log.Record(Scheduler, "Pause all", Scheduler, succeeded: true);
            toasts.Success("Paused all triggers.");
        }
    }

    /// <summary>
    /// The focus that was in the page would fall to the document's body. A visitor who went to a page they may not open
    /// lost none.
    /// </summary>
    [Test]
    public async Task ARefusalThatTakesAPagesPlaceGetsItsFocus([Values] OpenedBy openedBy, [Values] bool wasOpen)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, wasOpen ? Admin : SignedIn, startsAt: "/quartz/jobs", openedBy: openedBy, sentTo: Admin);
        if (wasOpen)
        {
            circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
            await circuit.SignInAs(SignedIn);
        }

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        await circuit.Rendered();

        if (wasOpen)
        {
            await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
            circuit.Script.Invocations[Focus].Should().ContainSingle();
            circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find(Refusal + " h1"));
        }
        else
        {
            circuit.Script.Invocations[Focus].Should().BeEmpty();
        }
    }

    /// <summary>
    /// The page of the next visitor takes the place of an open one as a refusal does, also when it has something to read
    /// before it draws its heading. The dashboard's own router focuses it by itself.
    /// </summary>
    [Test]
    public async Task ThePageOfTheNextVisitorGetsTheFocusOfTheOneBefore(
        [Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy,
        [Values] bool readsFirst)
    {
        Task<string[]> listing = Task.FromResult<string[]>([Scheduler]);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing);
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        await circuit.SignInAs(HostCircuit.Visitor("admin", Role));
        await circuit.Rendered();
        circuit.Script.Invocations[Focus].Should().BeEmpty("the visitor went to this page, and is still there");
        TaskCompletionSource<string[]> read = new();
        if (readsFirst)
        {
            listing = read.Task;
        }

        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        await circuit.Rendered();
        int taken = 1;
        if (readsFirst)
        {
            // The heading that waits for the schedulers takes the focus first, and the page takes it from there.
            circuit.Page.Find("h1").TextContent.Should().Be("Loading schedulers");
            await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
            circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find("h1"));
            read.SetResult([Scheduler]);
            taken = 2;
        }

        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count >= taken);
        circuit.Script.Invocations[Focus].Should().HaveCount(taken);
        circuit.Script.Invocations[Focus][taken - 1].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find("[data-testid=page-header] h1"));

        circuit.Navigate("/quartz/triggers");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Triggers"));
        await circuit.Rendered();
        circuit.Script.Invocations[Focus].Should().HaveCount(taken, "the visitor went to this page");
    }

    /// <summary>The next visitor may go elsewhere while the schedulers are listed, and keeps the focus there.</summary>
    [Test]
    public async Task TheNextVisitorWhoHasMovedOnKeepsTheFocus(
        [Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy)
    {
        Task<string[]> listing = Task.FromResult<string[]>([Scheduler]);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing);
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        TaskCompletionSource<string[]> read = new();
        listing = read.Task;
        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);

        await circuit.Page.Find("h1").BlurAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs());
        read.SetResult([Scheduler]);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Jobs"));
        await circuit.Rendered();
        circuit.Script.Invocations[Focus].Should().ContainSingle("the visitor has moved on");
    }

    /// <summary>The visitor went to the page, and is reported once more while it reads what it draws its heading after.</summary>
    [Test]
    public async Task APageThatIsStillReadingDoesNotTakeTheFocusForItsOwnVisitor(
        [Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy)
    {
        Task<string[]> listing = Task.FromResult<string[]>([Scheduler]);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing);
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        TaskCompletionSource<string[]> read = new();
        listing = read.Task;
        // With nothing selected the next page lists the schedulers first, which is what it waits for here.
        circuit.Schedulers.ActiveSchedulerName = null;
        circuit.Navigate("/quartz/triggers");
        circuit.Page.Find("h1").TextContent.Should().Be("Loading schedulers");

        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        read.SetResult([Scheduler]);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Triggers"));
        await circuit.Rendered();
        circuit.Script.Invocations[Focus].Should().ContainSingle();
    }

    /// <summary>A page goes while nobody can say who is there, and comes back for the same visitor. Its focus does too.</summary>
    [Test]
    public async Task APageThatComesBackGetsItsFocus([Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, services: static services => services.AddScoped<AuthenticationStateProvider, HeldVisitor>());
        HeldVisitor provider = (HeldVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        provider.Hold();
        await circuit.SignInAs(Admin);
        circuit.Page.FindAll("h1").Should().BeEmpty();
        circuit.Script.Invocations[Focus].Should().BeEmpty();

        provider.Becomes(Admin);
        provider.Held.ForEach(static lookup => lookup.SetResult(Admin));

        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        circuit.Script.Invocations[Focus].Should().ContainSingle();
        circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find("[data-testid=page-header] h1"));
    }

    [Test]
    public async Task ARefusalNamesTheTab([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, configure: static options => options.ApplicationName = "Acme admin");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("title").TextContent.Should().Be("Jobs · Quartz.NET · Acme admin"));

        await circuit.SignInAs(Anonymous);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find("title").TextContent.Should().Be("Not authorized · Quartz.NET · Acme admin"));
    }

    /// <summary>Live Logs asks for its scheduler as the other pages do, and says so when it is not the visitor's.</summary>
    [Test]
    public async Task LiveLogsAsksForItsScheduler([Values(OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade)] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            HostCircuit.Visitor("reports admin", Role, "reports"),
            openedBy: openedBy,
            configure: EachSchedulerHasItsVisitors,
            services: AddSchedulerVisitors);
        circuit.Select("payroll");

        circuit.Navigate("/quartz/live");

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page").TextContent.Should().Contain("Not authorized for scheduler 'payroll'."));
        circuit.Events.Subscribed.Should().BeEmpty();

        circuit.Select("reports");

        circuit.Page.WaitForAssertion(() => circuit.Events.Subscribed.Should().Equal("reports"));
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page").TextContent.Should().NotContain("Not authorized"));
    }

    /// <summary>A listing that was asked for by the visitor before, and arrives late, is not the next one's.</summary>
    [Test]
    public async Task ALateListingIsNotTheNextVisitors([Values] OpenedBy openedBy, [Values("/quartz/jobs", "/quartz/schedulers")] string address)
    {
        // Completed where the components run, so what waits for it has gone on when Run returns.
        TaskCompletionSource<string[]> late = new();
        Func<Task<string[]>> listing = static () => Task.FromResult<string[]>([Scheduler]);
        int asked = 0;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            startsAt: address,
            openedBy: openedBy,
            listing: () => listing());
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());

        listing = () =>
        {
            Interlocked.Increment(ref asked);
            return late.Task;
        };
        await circuit.SignInAs(HostCircuit.Visitor("payroll admin", Role));
        await Eventually.Until(() => Volatile.Read(ref asked) > 0);

        listing = static () => Task.FromResult<string[]>(["reports"]);
        await circuit.SignInAs(HostCircuit.Visitor("reports admin", Role));
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.ActiveSchedulerName.Should().Be("reports"));
        await circuit.Run(() => late.SetResult(["payroll"]));
        await circuit.Rendered();

        circuit.Schedulers.AvailableSchedulers.Select(static scheduler => scheduler.Key).Should().Equal("reports");
        circuit.Schedulers.ActiveSchedulerName.Should().Be("reports");
    }

    /// <summary>The Overview reads the listing again after an operation, which takes as long as it takes.</summary>
    [Test]
    public async Task AListingReadAfterAnOperationIsNotTheNextVisitorsEither([Values] OpenedBy openedBy)
    {
        TaskCompletionSource<string[]> late = new();
        Func<Task<string[]>> listing = static () => Task.FromResult<string[]>([Scheduler]);
        int asked = 0;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy, listing: () => listing());
        circuit.Select(Scheduler);
        circuit.Navigate("/quartz");
        circuit.Page.WaitForAssertion(() => ResumeAll(circuit).Should().NotBeNull());

        listing = () =>
        {
            Interlocked.Increment(ref asked);
            return late.Task;
        };
        await circuit.Run(() => _ = ResumeAll(circuit)!.ClickAsync());
        await Eventually.Until(() => Volatile.Read(ref asked) > 0);

        listing = static () => Task.FromResult<string[]>(["reports"]);
        await circuit.SignInAs(HostCircuit.Visitor("reports admin", Role));
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.ActiveSchedulerName.Should().Be("reports"));
        await circuit.Run(() => late.SetResult(["payroll"]));
        await circuit.Rendered();

        circuit.Schedulers.AvailableSchedulers.Select(static scheduler => scheduler.Key).Should().Equal("reports");
        circuit.Schedulers.ActiveSchedulerName.Should().Be("reports");

        static AngleSharp.Dom.IElement? ResumeAll(HostCircuit circuit)
        {
            return circuit.Page.FindAll("button").SingleOrDefault(static button => button.TextContent.Trim() == "Resume all");
        }
    }

    /// <summary>The document says which scheduler it was about, for the circuit to open on. That is its visitor's as well.</summary>
    [Test]
    public async Task TheDocumentsSchedulerIsItsVisitors([Values] bool same)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            same ? Admin : HostCircuit.Visitor("another admin", Role),
            startsAt: "/quartz/schedulers",
            openedBy: OpenedBy.DashboardsRouter,
            sentTo: Admin,
            listing: static () => Task.FromResult<string[]>(["first", "second"]),
            shown: "second");

        circuit.Page.WaitForAssertion(() => circuit.Schedulers.ActiveSchedulerName.Should().Be(same ? "second" : "first"));
    }

    /// <summary>
    /// A filter writes the address, which is asked about like any other. That a provider takes its time to say who the
    /// visitor is does not mean that they changed, so the page keeps its focus and what was typed.
    /// </summary>
    [TestCaseSource(nameof(FiltersUnderEveryRouter))]
    public async Task AFilterKeepsItsPageWhileTheVisitorIsLookedUp(OpenedBy openedBy, string address)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: address, openedBy: openedBy, services: LookUpTheVisitor);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());
        LookedUpVisitor provider = (LookedUpVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();
        DashboardPage page = Drawn(circuit)!;

        provider.Hold();
        circuit.Navigate(address + "?search=nightly");
        await Eventually.Until(() => provider.AskedWhileHeld > 0);
        await circuit.Rendered();
        Drawn(circuit).Should().BeSameAs(page, "nobody has said that the visitor changed");

        provider.Release();
        await circuit.SignInAs(HostCircuit.Visitor("admin", Role));
        await circuit.Rendered();
        Drawn(circuit).Should().BeSameAs(page);
    }

    [Test]
    public async Task APageDoesNotWaitToLearnWhoWasReported([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, services: LookUpTheVisitor);
        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().NotBeNull());
        LookedUpVisitor provider = (LookedUpVisitor) circuit.Services.GetRequiredService<AuthenticationStateProvider>();

        provider.Hold();
        await circuit.SignInAs(SignedIn);

        circuit.Page.WaitForAssertion(() => Drawn(circuit).Should().BeNull());
        circuit.Page.FindAll(Refusal).Should().BeEmpty("nobody has been refused yet");

        provider.Release();
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
    }

    /// <summary>
    /// A circuit that started for somebody else has no answer from the document, for its visitor neither.
    /// </summary>
    [Test]
    public async Task TheDocumentsVisitorIsAskedAboutInACircuitThatStartedForSomebodyElse()
    {
        bool member = true;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            HostCircuit.Visitor("another admin", Role),
            policy: policy => policy.RequireAssertion(context => context.User.IsInRole(Role) && member),
            startsAt: "/quartz/schedulers",
            openedBy: OpenedBy.DashboardsRouter,
            sentTo: Admin);
        circuit.Page.WaitForAssertion(() => circuit.Page.Markup.Should().Contain(Scheduler));
        member = false;

        await circuit.SignInAs(Admin);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
    }

    private static readonly string[] Filtered = ["/quartz/history", "/quartz/jobs", "/quartz/triggers"];

    private static IEnumerable<TestCaseData> FiltersUnderEveryRouter()
    {
        return
            from openedBy in Enum.GetValues<OpenedBy>()
            from address in Filtered
            select new TestCaseData(openedBy, address);
    }

    private static void LookUpTheVisitor(IServiceCollection services) => services.AddScoped<AuthenticationStateProvider, LookedUpVisitor>();

    /// <summary>
    /// The page itself, or <see langword="null" />. An application's router creates another instance before it, which only
    /// asks.
    /// </summary>
    private static DashboardPage? Drawn(HostCircuit circuit)
    {
        return circuit.Page.FindComponents<PageHeader>().Count == 0
            ? null
            : circuit.Page.FindComponents<DashboardPage>()[^1].Instance;
    }

    private static Schedulers ThePage(HostCircuit circuit) => circuit.Page.FindComponents<Schedulers>()[^1].Instance;

    private static int Reads(HostCircuit circuit)
    {
        return Fake.GetCalls(circuit.Api).Count(static call => call.Method.Name == nameof(Quartz.Dashboard.Services.IQuartzApiClient.QueryFireInstances));
    }

    /// <summary>
    /// A tick the page has taken while nobody is there. The timer takes one at a time, so when it asks about the second,
    /// it is done with the first, and with the read that would have made.
    /// </summary>
    private static async Task SkippedTick(HostCircuit circuit)
    {
        circuit.Page.FindComponents<AutoRefresh>().Should().ContainSingle();
        for (int tick = 0; tick < 2; tick++)
        {
            int skipped = circuit.Connection.Skipped;
            circuit.Clock.Advance(TimeSpan.FromSeconds(1));
            await Eventually.Until(() => circuit.Connection.Skipped > skipped);
        }
    }

    /// <summary>What a visitor needs to see a scheduler, for the tests in which there are two: a role of its name.</summary>
    private static void EachSchedulerHasItsVisitors(QuartzDashboardOptions options) => options.SchedulerAuthorizationPolicy = "SchedulerVisitors";

    private static void AddSchedulerVisitors(IServiceCollection services)
    {
        services.AddAuthorizationBuilder().AddPolicy("SchedulerVisitors", static policy => policy.RequireAssertion(static context =>
            context.Resource is SchedulerResource scheduler && context.User.IsInRole(scheduler.SchedulerName)));
    }

    private static SchedulerEvent Fired(string job)
    {
        return new SchedulerEvent
        {
            Kind = SchedulerEventKind.JobExecuting,
            SchedulerName = Scheduler,
            SchedulerInstanceId = "node-1",
            OccurredAtUtc = DateTimeOffset.UnixEpoch,
            JobKey = new KeyDto(job, "reports"),
        };
    }
}
