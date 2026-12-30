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
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// An application's own layout has neither the scheduler picker nor the toasts of the dashboard's, so what a page is
/// drawn by does both there: it selects the default scheduler before it draws the page, says so instead of the page where
/// there is none, and draws what an action did.
/// </summary>
public class HostBlazorSchedulerTest
{
    private const string Role = HostCircuit.Role;
    private const string Scheduler = HostCircuit.Scheduler;
    private const string Refusal = HostCircuit.Refusal;

    private const string Spinner = ".qz-loading-spinner";
    private const string PageHeader = "[data-testid=page-header]";
    private const string Main = "[data-qz-main]";
    private const string Toasts = ".qz-toast-stack";

    /// <summary>The heading that stands while the schedulers are listed.</summary>
    private const string Waiting = "Loading schedulers";

    /// <summary>What Blazor calls in the browser to focus an element.</summary>
    private const string Focus = "Blazor._internal.domWrapper.focus";

    private static readonly ClaimsPrincipal SignedIn = HostCircuit.SignedIn;
    private static readonly ClaimsPrincipal Admin = HostCircuit.Admin;

    private static readonly OpenedBy[] ApplicationsRouters = [OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade];

    [Test]
    public async Task APageOpensOnTheDefaultScheduler([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: Listing("first", "second"));
        GivenAJobPerScheduler(circuit);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal("first"));
        circuit.Schedulers.ActiveSchedulerName.Should().Be("first");
    }

    [Test]
    public async Task TheDefaultSchedulerIsOneTheVisitorMaySee([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            HostCircuit.Visitor("reports admin", Role, "reports"),
            openedBy: openedBy,
            listing: Listing("payroll", "reports"),
            configure: static options => options.SchedulerAuthorizationPolicy = "SchedulerVisitors",
            services: static services => services.AddAuthorizationBuilder().AddPolicy("SchedulerVisitors", static policy => policy.RequireAssertion(static context =>
                context.Resource is SchedulerResource scheduler && context.User.IsInRole(scheduler.SchedulerName))));
        GivenAJobPerScheduler(circuit);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal("reports"));
        circuit.Schedulers.AvailableSchedulers.Select(static scheduler => scheduler.Key).Should().Equal("reports");
    }

    [Test]
    public async Task AChoiceMadeOnTheSchedulersPageStaysAcrossPages([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: Listing("first", "second"));
        GivenAJobPerScheduler(circuit);
        circuit.Navigate("/quartz/schedulers");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("table").TextContent.Should().Contain("second"));
        await circuit.Page.FindAll("table a").Single(static link => link.TextContent == "second").ClickAsync();
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Overview"));
        await circuit.Rendered();
        Fake.ClearRecordedCalls(circuit.Api);

        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal("second"));
        circuit.Navigate("/quartz/triggers");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Triggers"));
        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal("second"));

        circuit.Schedulers.ActiveSchedulerName.Should().Be("second");
        A.CallTo(() => circuit.Api.GetSchedulers(A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task APageSaysThatThereIsNoSchedulerInsteadOfAnEmptyListing(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values("/quartz/jobs", "/quartz/agenda")] string address)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: Listing());

        circuit.Navigate(address);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Main + " h1").TextContent.Should().Be("No scheduler"));
        circuit.Page.Find(Main).TextContent.Should().Contain("There is no scheduler here that you can see.");
        circuit.Page.Find(Main + " a").GetAttribute("href").Should().Be("quartz/schedulers");
        circuit.Page.Find("title").TextContent.Should().Be("No scheduler · Quartz.NET");
        circuit.Page.FindAll(Main).Should().ContainSingle();
        circuit.Page.FindAll(PageHeader).Should().BeEmpty("the page is not drawn");
        circuit.Script.Invocations[Focus].Should().BeEmpty("the visitor went here");
        Fake.GetCalls(circuit.Api).Select(static call => call.Method.Name).Should().Equal([nameof(IQuartzApiClient.GetSchedulers)], "the page reads nothing");
    }

    [Test]
    public async Task APageSaysThatTheListingFailedAndRetryDrawsIt(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values("/quartz/jobs", "/quartz/agenda")] string address)
    {
        Func<Task<string[]>> listing = Failing;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: () => listing());

        circuit.Navigate(address);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-error-alert").TextContent.Should().Contain("The store is not answering."));
        circuit.Page.FindAll(Main).Should().ContainSingle();
        circuit.Page.Find("h1").TextContent.Should().Be("Schedulers unavailable");
        circuit.Script.Invocations[Focus].Should().BeEmpty("the visitor went here");

        listing = Listing(Scheduler);
        await circuit.Page.Find(".qz-error-alert-retry").ClickAsync();

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        circuit.Page.FindAll(".qz-error-alert-retry").Should().BeEmpty();
        circuit.Schedulers.ActiveSchedulerName.Should().Be(Scheduler);
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        circuit.Script.Invocations[Focus].Should().ContainSingle("the button that had it went");
        circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find(PageHeader + " h1"));
    }

    [Test]
    public async Task ARetryThatFindsNoSchedulerHandsItsFocusToTheHeading([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        Func<Task<string[]>> listing = Failing;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing());
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(".qz-error-alert-retry").Should().ContainSingle());

        listing = Listing();
        await circuit.Page.Find(".qz-error-alert-retry").ClickAsync();

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Main + " h1").TextContent.Should().Be("No scheduler"));
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        circuit.Script.Invocations[Focus].Should().ContainSingle();
        circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find(Main + " h1"));
    }

    [Test]
    public async Task AnotherVisitorWithNoSchedulerGetsTheFocusOfThePageBefore([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        Func<Task<string[]>> listing = Listing(Scheduler);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing());
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());

        listing = Listing();
        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Main + " h1").TextContent.Should().Be("No scheduler"));
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        circuit.Script.Invocations[Focus].Should().ContainSingle();
        circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find(Main + " h1"));
    }

    [Test]
    public async Task ASchedulerSelectedLaterDrawsThePage([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: Failing);
        GivenAJobPerScheduler(circuit);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(".qz-error-alert-retry").Should().ContainSingle());

        circuit.Select(Scheduler);

        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal(Scheduler));
    }

    [Test]
    public async Task TheSchedulersPageAndTheActionLogNeedNoScheduler(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values("/quartz/schedulers", "/quartz/actions")] string address,
        [Values] bool listingFails)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: listingFails ? Failing : Listing());

        circuit.Navigate(address);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        circuit.Page.Find("h1").TextContent.Should().BeOneOf("Schedulers", "Action Log");
    }

    /// <summary>The page lists the schedulers itself, so it would wait twice for a target that does not answer.</summary>
    [Test]
    public async Task TheSchedulersPageIsDrawnWhileTheSchedulersAreListed(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values] bool listingFails)
    {
        TaskCompletionSource<string[]> read = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: () => read.Task);

        circuit.Navigate("/quartz/schedulers");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        Schedulers page = circuit.Page.FindComponents<Schedulers>()[^1].Instance;

        await Answer(circuit, read, listingFails, Scheduler);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(".qz-page").TextContent.Should().Contain(listingFails ? "The store is not answering." : Scheduler));
        circuit.Schedulers.ActiveSchedulerName.Should().Be(listingFails ? null : Scheduler);
        circuit.Page.Find("h1").TextContent.Should().Be("Schedulers");
        circuit.Page.FindComponents<Schedulers>()[^1].Instance.Should().BeSameAs(page);
    }

    /// <summary>
    /// With nothing selected the log is that of every scheduler the visitor may see, and the selected one's once there is
    /// one, as under the dashboard's own layout.
    /// </summary>
    [Test]
    public async Task TheActionLogIsDrawnWhileTheSchedulersAreListed([Values] OpenedBy openedBy, [Values] bool listingFails)
    {
        TaskCompletionSource<string[]> read = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy, listing: () => read.Task);
        DashboardActionLog log = circuit.Services.GetRequiredService<DashboardActionLog>();
        await circuit.Act(() =>
        {
            log.Record("first", "Pause all", "first", succeeded: true);
            log.Record("second", "Pause all", "second", succeeded: true);
            return Task.CompletedTask;
        });

        circuit.Navigate("/quartz/actions");

        circuit.Page.WaitForAssertion(() => SchedulersLogged(circuit).Should().Equal("second", "first"));
        ActionLog page = circuit.Page.FindComponents<ActionLog>()[^1].Instance;

        await Answer(circuit, read, listingFails, "first", "second");
        await circuit.Rendered();

        circuit.Page.WaitForAssertion(() => SchedulersLogged(circuit).Should().Equal(listingFails ? ["second", "first"] : ["first"]));
        circuit.Page.FindComponents<ActionLog>()[^1].Instance.Should().BeSameAs(page);
        circuit.EndedBy.Should().BeNull();
    }

    [Test]
    public async Task ASpinnerStandsWhereThePageWillBeWhileTheSchedulersAreListed([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        TaskCompletionSource<string[]> read = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: () => read.Task);
        GivenAJobPerScheduler(circuit);

        circuit.Navigate("/quartz/jobs");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Spinner).Should().ContainSingle());
        circuit.Page.FindAll(PageHeader).Should().BeEmpty();
        circuit.Page.FindAll(Main).Should().BeEmpty("nothing has settled");

        await circuit.Run(() => read.SetResult([Scheduler]));

        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal(Scheduler));
    }

    /// <summary>The page of the visitor before still listens while the next one's scheduler is selected.</summary>
    [TestCaseSource(nameof(PagesUnderAnApplicationsRouter))]
    public async Task ThePageOfAnotherVisitorReadsWhatTheFirstOpeningDid(OpenedBy openedBy, string address)
    {
        // A page may write its settings into its address as it opens, and the next visitor's page starts from that one.
        string kept;
        await using (HostCircuit before = await OpenPage(openedBy, address))
        {
            kept = before.Address;
        }

        await using HostCircuit circuit = await OpenPage(openedBy, kept);
        List<string> first = Reads(circuit);
        Fake.ClearRecordedCalls(circuit.Api);

        await circuit.SignInAs(HostCircuit.Visitor("another admin", Role));
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.VisitorChanged.Should().BeTrue());
        await circuit.Rendered();

        Reads(circuit).Should().Equal(first);
    }

    [Test]
    public async Task ThePrerenderWaitsForTheListing()
    {
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string[]> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            // The request's visitor has a name and no role.
            policy: static policy => policy.RequireAuthenticatedUser(),
            listing: () =>
            {
                asked.TrySetResult();
                return read.Task;
            });
        using HttpClient client = circuit.Client();
        client.DefaultRequestHeaders.Add(TestAuthenticationHandler.UserHeader, "admin");

        Task<string> answered = client.GetStringAsync("/quartz/jobs");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Long enough for an answer that does not wait to have been written.
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        read.SetResult([Scheduler]);
        string document = await answered;

        document.Should().Contain("data-testid=\"page-header\"").And.NotContain("qz-loading-spinner");
    }

    /// <summary>
    /// An application's router focuses the heading of what it opens, which here is the one that waits for the schedulers.
    /// </summary>
    [Test]
    public async Task WhatTakesTheWaitingHeadingsPlaceTakesItsFocusAndNoOtherDoes(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values] Settles settles,
        [Values] Waited waited)
    {
        TaskCompletionSource<string[]> read = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, openedBy: openedBy, listing: () => read.Task);
        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be(Waiting));
        circuit.Page.Find("h1").GetAttribute("tabindex").Should().Be("-1");
        circuit.Page.Find("title").TextContent.Should().Be($"{Waiting} · Quartz.NET");
        if (waited != Waited.WithoutTheFocus)
        {
            await circuit.Page.Find("h1").FocusAsync(new FocusEventArgs());
        }

        if (waited == Waited.UntilTheVisitorMovedOn)
        {
            await circuit.Page.Find("h1").BlurAsync(new FocusEventArgs());
        }

        await Answer(circuit, read, settles == Settles.OnAFailure, settles == Settles.OnThePage ? [Scheduler] : []);

        string heading = settles switch
        {
            Settles.OnThePage => "Jobs",
            Settles.OnNoScheduler => "No scheduler",
            _ => "Schedulers unavailable",
        };
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be(heading));
        await circuit.Rendered();
        if (waited == Waited.WithTheFocus)
        {
            await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
            circuit.Script.Invocations[Focus].Should().ContainSingle();
            circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find("h1"));
        }
        else
        {
            circuit.Script.Invocations[Focus].Should().BeEmpty();
        }
    }

    [Test]
    public async Task ARetryThatTakesTimeKeepsItsFocus(
        [ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy,
        [Values] bool movesOn)
    {
        Func<Task<string[]>> listing = Failing;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing());
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(".qz-error-alert-retry").Should().ContainSingle());

        TaskCompletionSource<string[]> read = new();
        listing = () => read.Task;
        await circuit.Page.Find(".qz-error-alert-retry").ClickAsync();

        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be(Waiting));
        await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 0);
        circuit.Script.Invocations[Focus].Should().ContainSingle("the button that had it went");
        circuit.Script.Invocations[Focus][0].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find("h1"));
        if (movesOn)
        {
            await circuit.Page.Find("h1").BlurAsync(new FocusEventArgs());
        }

        await Answer(circuit, read, fails: false, Scheduler);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        await circuit.Rendered();
        if (movesOn)
        {
            circuit.Script.Invocations[Focus].Should().ContainSingle("the visitor has moved on");
        }
        else
        {
            await Eventually.Until(() => circuit.Script.Invocations[Focus].Count > 1);
            circuit.Script.Invocations[Focus][1].Arguments[0].ShouldBeElementReferenceTo(circuit.Page.Find(PageHeader + " h1"));
        }
    }

    [Test]
    public async Task AListingAskedForByAPageThatWasLeftIsNotUsed([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        TaskCompletionSource<string[]> late = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => late.Task);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Spinner).Should().ContainSingle());
        circuit.Navigate("/host-page");
        await circuit.Rendered();

        await circuit.Run(() => late.SetResult([Scheduler]));
        await circuit.Rendered();

        circuit.Schedulers.ActiveSchedulerName.Should().BeNull();
        circuit.Schedulers.AvailableSchedulers.Should().BeEmpty();
        circuit.EndedBy.Should().BeNull();
    }

    /// <summary>A filter typed while the listing is out has the page asked about again, which lists again.</summary>
    [Test]
    public async Task OnlyTheLastListingIsUsed([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        TaskCompletionSource<string[]> late = new();
        Func<Task<string[]>> listing = () => late.Task;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => listing());
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Spinner).Should().ContainSingle());
        listing = Listing("reports");
        circuit.Navigate("/quartz/jobs?group=nightly");
        circuit.Page.WaitForAssertion(() => circuit.Schedulers.ActiveSchedulerName.Should().Be("reports"));

        await circuit.Run(() => late.SetResult(["payroll"]));
        await circuit.Rendered();

        circuit.Schedulers.AvailableSchedulers.Select(static scheduler => scheduler.Key).Should().Equal("reports");
    }

    /// <summary>The policy has not admitted the next visitor yet, so nothing has cleared the circuit for them.</summary>
    [Test]
    public async Task AListingThatArrivesWhileThePolicyIsAskedAboutSomebodyElseIsNotUsed([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        TaskCompletionSource<bool> membership = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string[]> late = new();
        Func<Task<string[]>> listing = () => late.Task;
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption,
            Admin,
            policy: policy => policy.RequireAssertion(context => context.User.IsInRole(Role) ? Task.FromResult(true) : membership.Task),
            startsAt: "/quartz/jobs",
            openedBy: openedBy,
            listing: () => listing());
        GivenAJobPerScheduler(circuit);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Spinner).Should().ContainSingle());
        await circuit.SignInAs(SignedIn);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Spinner).Should().BeEmpty());

        await circuit.Run(() => late.SetResult(["payroll"]));
        await circuit.Rendered();

        circuit.Schedulers.ActiveSchedulerName.Should().BeNull();
        circuit.Schedulers.AvailableSchedulers.Should().BeEmpty();

        listing = Listing("reports");
        membership.SetResult(true);

        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal("reports"));
    }

    [Test]
    public async Task TheResultOfAnActionIsShownOnce([Values] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy);
        GivenAJobPerScheduler(circuit);
        // The page that opened the circuit read before the fake knew the job.
        circuit.Navigate("/quartz/triggers");
        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => GroupsListed(circuit).Should().Equal(Scheduler));

        await circuit.Page.FindAll("button").Single(static button => button.TextContent.Trim() == "Trigger now").ClickAsync();

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Toasts).Should().ContainSingle()
            .Which.TextContent.Should().Contain($"Triggered job {Scheduler}.nightly."));
    }

    [Test]
    public async Task ARefusalHasNoToastsBesideIt([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        await circuit.Run(() => circuit.Services.GetRequiredService<ToastService>().Error("payroll.nightly was not deleted"));
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Toasts).Should().ContainSingle());

        await circuit.SignInAs(SignedIn);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Refusal).Should().ContainSingle());
        circuit.Page.FindAll(Toasts).Should().BeEmpty();
    }

    /// <summary>What a listing of the schedulers ends on.</summary>
    public enum Settles
    {
        OnThePage,
        OnNoScheduler,
        OnAFailure,
    }

    /// <summary>Where the focus was while the schedulers were listed.</summary>
    public enum Waited
    {
        WithoutTheFocus,
        WithTheFocus,
        UntilTheVisitorMovedOn,
    }

    /// <summary>Every page of the dashboard, under each of the application's routers.</summary>
    private static IEnumerable<TestCaseData> PagesUnderAnApplicationsRouter()
    {
        return
            from openedBy in ApplicationsRouters
            from type in typeof(QuartzDashboardApp).Assembly.GetTypes()
            let route = type.GetCustomAttribute<RouteAttribute>()
            where route is not null
            select new TestCaseData(openedBy, Regex.Replace(route.Template, "{[^}]*}", "x")).SetArgDisplayNames(openedBy.ToString(), type.Name);
    }

    /// <summary>A circuit that starts at a page, once the page is drawn.</summary>
    private static async Task<HostCircuit> OpenPage(OpenedBy openedBy, string address)
    {
        HostCircuit circuit = await HostCircuit.Open(StatedBy.AuthorizationPolicyOption, Admin, startsAt: address, openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(PageHeader).Should().ContainSingle());
        await circuit.Rendered();
        return circuit;
    }

    private static List<string> Reads(HostCircuit circuit)
    {
        return [.. Fake.GetCalls(circuit.Api).Select(static call => call.Method.Name).Order(StringComparer.Ordinal)];
    }

    private static Func<Task<string[]>> Listing(params string[] schedulers) => () => Task.FromResult(schedulers);

    private static Task<string[]> Failing() => Task.FromException<string[]>(new InvalidOperationException("The store is not answering."));

    /// <summary>One job in each scheduler, in a group of the scheduler's name, so a listing says whose it is.</summary>
    private static void GivenAJobPerScheduler(HostCircuit circuit)
    {
        A.CallTo(() => circuit.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string scheduler, DashboardJobQuery _, CancellationToken _) =>
                new ValueTask<PagedResult<JobKeyDto>>(new PagedResult<JobKeyDto>([new JobKeyDto(scheduler, "nightly")], HasMore: false, TotalCount: 1)));
        A.CallTo(() => circuit.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobGroupDto>([], HasMore: false, TotalCount: 0));
    }

    /// <summary>Ends a listing that is out, where the components run.</summary>
    private static Task Answer(HostCircuit circuit, TaskCompletionSource<string[]> read, bool fails, params string[] schedulers)
    {
        return circuit.Run(() =>
        {
            if (fails)
            {
                read.SetException(new InvalidOperationException("The store is not answering."));
            }
            else
            {
                read.SetResult(schedulers);
            }
        });
    }

    private static IEnumerable<string> SchedulersLogged(HostCircuit circuit)
    {
        return circuit.Page.FindAll(".qz-action-log-scheduler-name").Select(static name => name.TextContent);
    }

    private static IEnumerable<string> GroupsListed(HostCircuit circuit)
    {
        return circuit.Page.FindAll("[data-testid=job-group] h2").Select(static heading => heading.TextContent);
    }
}
