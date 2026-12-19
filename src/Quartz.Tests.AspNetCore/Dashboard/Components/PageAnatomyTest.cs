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

using AngleSharp.Dom;

using Bunit;
using Bunit.Rendering;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The page-anatomy rule of <c>maintainers/dashboard-ui.md</c>: every settled state of every page has exactly one main
/// content, marked <c>data-qz-main</c>, and a page that is still reading has none. A browser check measures where the
/// marked element starts; these cases hold that there is one to measure.
/// </summary>
public class PageAnatomyTest
{
    private const string Main = "[data-qz-main]";

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>The sixteen pages, each with the route values it is opened with and whether it reads as it opens.</summary>
    private static IEnumerable<TestCaseData> Pages()
    {
        yield return Page<Quartz.Dashboard.Components.Pages.Dashboard>();
        yield return Page<Jobs>();
        yield return Page<JobDetail>(("Group", "reports"), ("Name", "nightly"));
        yield return Page<Triggers>();
        yield return Page<TriggerDetail>(("Group", "reports"), ("Name", "nightly"));
        yield return Page<Calendars>();
        yield return Page<CalendarDetail>(("CalendarName", "holidays"));
        yield return Page<CurrentlyExecuting>();
        yield return Page<Schedulers>();
        yield return Page<Cluster>();
        yield return Page<History>();
        yield return Page<ExecutionDetail>(("EntryId", "run-1"));
        yield return Page<Timeline>();
        yield return Page<Agenda>();
        // The two pages that read nothing as they open: one lists what this process recorded, the other what arrives.
        yield return Page<LiveLogs>(readsOnOpen: false);
        yield return Page<ActionLog>(readsOnOpen: false);
    }

    private static TestCaseData Page<TPage>(params (string Name, string Value)[] route) where TPage : IComponent
    {
        return Page<TPage>(readsOnOpen: true, route);
    }

    private static TestCaseData Page<TPage>(bool readsOnOpen, params (string Name, string Value)[] route) where TPage : IComponent
    {
        return new TestCaseData(typeof(TPage), route, readsOnOpen).SetArgDisplayNames(typeof(TPage).Name);
    }

    [TestCaseSource(nameof(Pages))]
    public void APageThatHasReadHasOneMainContent(Type page, (string Name, string Value)[] route, bool readsOnOpen)
    {
        IRenderedComponent<ContainerFragment> rendered = Render(page, route);

        rendered.WaitForAssertion(() => rendered.FindAll(Main).Should().ContainSingle(
            "the content, or the empty state that stands in for it, is the page's one main content"));
    }

    [TestCaseSource(nameof(Pages))]
    public void APageWhoseReadsFailHasOneMainContent(Type page, (string Name, string Value)[] route, bool readsOnOpen)
    {
        A.CallTo(context.Api).Throws(() => new InvalidOperationException("The store is not answering."));

        IRenderedComponent<ContainerFragment> rendered = Render(page, route);

        rendered.WaitForAssertion(() => rendered.FindAll(Main).Should().ContainSingle(
            "the error that stands in for the content is then the page's one main content"));
    }

    [TestCaseSource(nameof(Pages))]
    public void APageThatIsStillReadingHasNoMainContent(Type page, (string Name, string Value)[] route, bool readsOnOpen)
    {
        A.CallTo(context.Api).WithNonVoidReturnType().ReturnsLazily(call => Pending(call.Method.ReturnType));

        IRenderedComponent<ContainerFragment> rendered = Render(page, route);

        rendered.FindAll(Main).Should().HaveCount(readsOnOpen ? 0 : 1,
            "a loading line is not a main content: the marker is what says the page has settled");
    }

    /// <summary>
    /// A thing that is not there is said by an empty state, which is then the page's one main content: a bare sentence
    /// under the title was not one, and a red alert with nothing to press was not either. The scheduler says so by a
    /// <see cref="KeyNotFoundException" />, whose words name the key it looked for, or by answering nothing. A detail page
    /// with a listing says it once: its header and tab say the thing is not found, where they said "Job Detail" over the
    /// card, and the card says what was looked for, in the scheduler's words where it said any, with the way to the listing.
    /// </summary>
    [TestCase(typeof(JobDetail), "Job not found", Gone, "quartz/jobs", true)]
    [TestCase(typeof(JobDetail), "Job not found", "Job 'reports.nightly' was not found.", "quartz/jobs", false)]
    [TestCase(typeof(TriggerDetail), "Trigger not found", Gone, "quartz/triggers", true)]
    [TestCase(typeof(CalendarDetail), "Calendar not found", Gone, "quartz/calendars", true)]
    [TestCase(typeof(ExecutionDetail), "Execution not found", "Execution 'run-1' was not found: it may have been trimmed from the history since the listing was read.", "quartz/history", false)]
    public void AThingThatIsNotThereIsSaidByThePagesOneMainContent(Type page, string? header, string card, string? listing, bool asAnError)
    {
        KeyNotFoundException gone = new(Gone);
        if (asAnError)
        {
            A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Throws(gone);
            A.CallTo(() => context.Api.GetTrigger(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._)).Throws(gone);
            A.CallTo(() => context.Api.GetCalendar(A<string>._, A<string>._, A<CancellationToken>._)).Throws(gone);
        }
        else
        {
            A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns((JobDetailDto) null!);
            A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._)).Returns((DashboardHistoryEntry?) null);
        }

        (string Name, string Value)[] route = page == typeof(CalendarDetail)
            ? [("CalendarName", "holidays")]
            : page == typeof(ExecutionDetail) ? [("EntryId", "run-1")] : [("Group", "reports"), ("Name", "nightly")];

        IRenderedComponent<ContainerFragment> rendered = Render(page, route);

        rendered.WaitForAssertion(() => rendered.FindAll(Main).Should().ContainSingle());
        IElement main = rendered.FindAll(Main).Single();
        main.QuerySelector(".qz-empty-state-title")!.TextContent.Should().Be(card, "the card says what was looked for");
        rendered.FindAll(".qz-error-alert").Should().BeEmpty("a thing that is not there is not a failure a retry can change");
        if (header is not null)
        {
            rendered.Find("[data-testid=page-header] h1").TextContent.Should().Be(header, "the header says what the page is");
            main.TextContent.Should().NotContain(header, "the card does not say it again");
        }

        if (listing is not null)
        {
            main.QuerySelector("a")!.GetAttribute("href").Should().Be(listing, "the way on is the thing's listing");
        }
    }

    /// <summary>What the scheduler says of a key it does not hold, in these cases.</summary>
    private const string Gone = "'reports.nightly' was not found in scheduler 'Test'.";

    /// <summary>
    /// An address under the dashboard that names no page is the router's "Page not found", drawn in the layout. Its
    /// header says so, as every page's does, and its one main content says what was asked for, with the way to the
    /// Overview: the heading and the card said "Not Found" and "Page not found" one over the other.
    /// </summary>
    [Test]
    public void AnAddressThatNamesNoPageIsTheRoutersOneMainContent()
    {
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("quartz/nosuchpage");

        IRenderedComponent<Routes> routes = context.Render<Routes>();

        routes.WaitForAssertion(() => routes.FindAll(Main).Should().ContainSingle()
            .Which.QuerySelector(".qz-empty-state-title")!.TextContent.Should().Be("The dashboard has no page at /quartz/nosuchpage."));
        routes.Find("[data-testid=page-header] h1").TextContent.Should().Be("Page not found");
        routes.Find("[data-qz-main] a").TextContent.Should().Be("Go to the Overview");
        routes.Find(".qz-content").Should().NotBeNull("it is drawn in the layout");
    }

    /// <summary>
    /// Going on from "Page not found" to a page keeps the layout it was drawn in. The router swapped one layout for
    /// another, which disposed the first in the middle of the location change; its header search's handler, already
    /// called, then cancelled a disposed token and ended the circuit. No page names a layout of its own, which is what
    /// lets the router hold one for every address.
    /// </summary>
    [Test]
    public void GoingOnFromPageNotFoundKeepsTheLayout()
    {
        NavigationManager navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("quartz/nosuchpage");
        IRenderedComponent<Routes> routes = context.Render<Routes>();
        routes.WaitForAssertion(() => routes.Find("[data-testid=page-header] h1").TextContent.Should().Be("Page not found"));
        DashboardLayout layout = routes.FindComponent<DashboardLayout>().Instance;

        navigation.NavigateTo("quartz/jobs");

        routes.WaitForAssertion(() => routes.FindComponents<Jobs>().Should().ContainSingle());
        routes.FindComponent<DashboardLayout>().Instance.Should().BeSameAs(layout, "the layout stays from one address to the next");
        typeof(Routes).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes<RouteAttribute>().Any())
            .Should().OnlyContain(type => type.GetCustomAttribute<LayoutAttribute>() == null,
                "a page that named its own layout would be drawn inside the router's");
    }

    /// <summary>The refusal the layout draws in a page's place is a main content too.</summary>
    [Test]
    public void ARefusalStandsInForThePage()
    {
        IRenderedComponent<SchedulerNotAuthorized> refusal = context.Render<SchedulerNotAuthorized>();

        refusal.FindAll(Main).Should().ContainSingle();
    }

    private IRenderedComponent<ContainerFragment> Render(Type page, (string Name, string Value)[] route)
    {
        return context.Render(builder =>
        {
            builder.OpenComponent(0, page);
            foreach ((string name, string value) in route)
            {
                builder.AddAttribute(1, name, value);
            }

            builder.CloseComponent();
        });
    }

    /// <summary>An answer that never arrives: a <see cref="ValueTask" /> or <see cref="ValueTask{TResult}" /> nothing completes.</summary>
    private static object? Pending(Type returnType)
    {
        if (returnType == typeof(ValueTask))
        {
            return new ValueTask(new TaskCompletionSource().Task);
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            Type source = typeof(TaskCompletionSource<>).MakeGenericType(returnType.GetGenericArguments()[0]);
            object task = source.GetProperty(nameof(TaskCompletionSource<int>.Task))!.GetValue(Activator.CreateInstance(source))!;
            return Activator.CreateInstance(returnType, task);
        }

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }
}
