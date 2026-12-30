using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Execution History page: what a failed refresh and a change of time zone leave on it, and which part of it
/// names the page.
/// </summary>
public class HistoryPageTest
{
    /// <summary>The rows of the history listing, one per run.</summary>
    private const string HistoryRows = ".qz-table tbody tr";

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
    }

    [TearDown]
    public async Task TearDown()
    {
        await context.DisposeAsync();
    }

    /// <summary>
    /// A refresh that fails keeps the rows on screen and marks them stale beside the time they were read, and
    /// the next one that answers replaces them and clears the mark.
    /// </summary>
    /// <remarks>
    /// The rows used to be emptied before each read and the error shown when it failed, so over a flaky
    /// connection the page alternated between the two every second.
    /// </remarks>
    [Test]
    public void AFailedRefreshKeepsTheRowsAndMarksThemStale()
    {
        GivenHistory(Entry(100), Entry(200));
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.FindAll(HistoryRows).Should().HaveCount(2));

        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .Throws(new InvalidOperationException("the history store is not answering"));
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll(HistoryRows).Should().HaveCount(2, "the rows stay until new ones arrive");
            page.FindAll(".qz-error-alert").Should().BeEmpty("one failed refresh is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the history store is not answering");
        });

        GivenHistory(Entry(100), Entry(200), Entry(300));
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=stale-marker]").Should().BeEmpty("the next refresh that answers clears the mark");
            page.FindAll(HistoryRows).Should().HaveCount(3);
        });
    }

    /// <summary>
    /// The pager says which page of how many, so the line over the table counts rows and leaves the page out.
    /// </summary>
    [Test]
    public void ThePagerAloneSaysWhichPageTheReaderIsOn()
    {
        GivenHistory(Enumerable.Range(0, 30).Select(_ => Entry(100)).ToArray());

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 1 of 2"));
        page.Markup.Should().Contain("Total 30 row(s)")
            .And.NotContain("Page 1 / 2", "one place says which page the reader is on");
    }

    /// <summary>
    /// Choosing a time zone draws the rows again in it, on the page the reader is on, and reads nothing.
    /// </summary>
    /// <remarks>
    /// The zone picker raised the scheduler-changed event, so every page read everything again and History went
    /// back to page 1, though only the formatting had changed.
    /// </remarks>
    [Test]
    public void AZoneChangeKeepsThePageAndReadsNothing()
    {
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .ReturnsLazily((JobHistoryQueryDto query) => DashboardComponentContext.HistoryPage([Entry(100)], query.Page, totalCount: 60));
        context.Navigate("/quartz/history?page=3");
        IRenderedComponent<DashboardLayout> layout = context.RenderInLayout<History>();
        layout.WaitForAssertion(() => layout.Find(".qz-pagination-info").TextContent.Should().Be("Page 3 of 3"));
        int reads = HistoryReads();

        layout.Find("#qz-timezone-select").Change(DashboardComponentContext.ZoneNineHoursAhead.Id);

        layout.WaitForAssertion(() =>
        {
            layout.FindAll(HistoryRows).Single().TextContent.Should().Contain("+09:00", "the rows are drawn again in the zone chosen");
            layout.Find(".qz-pagination-info").TextContent.Should().Be("Page 3 of 3",
                "only the formatting changed, so the reader stays on the page they were reading");
        });
        HistoryReads().Should().Be(reads, "nothing about the scheduler changed, so nothing is read again");
    }

    /// <summary>
    /// The pager changes the address, which hands the page its filters again: text still waiting for Apply is not part
    /// of that address, and stays in its field.
    /// </summary>
    [Test]
    public void TypedTextWaitingForApplyStaysWhenThePageChanges()
    {
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .ReturnsLazily((JobHistoryQueryDto query) => DashboardComponentContext.HistoryPage([Entry(100)], query.Page, totalCount: 60));
        context.Navigate("/quartz/history?job=night");

        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 1 of 3"));
        page.Find("#history-job-filter").Change("nightly");
        page.Find("#history-trigger-filter").Change("cron");
        page.Find(".qz-pagination-controls button:last-child").Click();

        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 2 of 3"));
        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["nightly", "cron"],
            "the pager applied the page and nothing else, so what is typed is still there to apply"));
    }

    [Test]
    public void AnAddressWithAnotherValueReplacesTheTypedTextOfThatFieldOnly()
    {
        GivenHistory(Entry(100));
        context.Navigate("/quartz/history?job=night");

        IRenderedComponent<History> page = context.Render<History>();
        TextFilters(page).Should().Equal(["night", ""], "a link fills the fields it names");

        page.Find("#history-job-filter").Change("nightly");
        page.Find("#history-trigger-filter").Change("cron");
        context.Navigate("/quartz/history?job=reports");

        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["reports", "cron"],
            "the job has another applied value, so its field shows it, and the trigger's applied value is as it was"));
    }

    /// <summary>
    /// The browser is still on its way to the address of the filter when Clear writes the one it seems to be on.
    /// </summary>
    [Test]
    public async Task ClearBeforeTheAddressOfTheFilterComesBackStaysCleared()
    {
        LateNavigationManager browser = new("http://localhost/", "http://localhost/quartz/history");
        await context.DisposeAsync();
        context = new DashboardComponentContext(navigation: browser);
        GivenHistory(Entry(100));
        IRenderedComponent<History> page = context.Render<History>();

        page.Find("#history-job-filter").Change("nightly");
        Button(page, "Apply filters").Click();
        Button(page, "Clear").Click();
        while (await page.InvokeAsync(browser.Answer))
        {
        }

        browser.Uri.Should().EndWith("/quartz/history");
        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["", ""]));
        LastQuery().JobFilter.Should().BeEmpty();
    }

    /// <summary>The pager adds to the filter whose address is under way.</summary>
    [Test]
    public async Task APageChosenBeforeTheAddressOfTheFilterComesBackKeepsTheFilter()
    {
        LateNavigationManager browser = new("http://localhost/", "http://localhost/quartz/history");
        await context.DisposeAsync();
        context = new DashboardComponentContext(navigation: browser);
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .ReturnsLazily((JobHistoryQueryDto query) => DashboardComponentContext.HistoryPage([Entry(100)], query.Page, totalCount: 60));
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 1 of 3"));

        page.Find("#history-job-filter").Change("nightly");
        Button(page, "Apply filters").Click();
        page.Find(".qz-pagination-controls button:last-child").Click();
        while (await page.InvokeAsync(browser.Answer))
        {
        }

        browser.Uri.Should().EndWith("/quartz/history?page=2&job=nightly");
        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 2 of 3"));
        LastQuery().Should().BeEquivalentTo(new { Page = 2, JobFilter = "nightly" });
    }

    /// <summary>
    /// The page is read again every second, and a page chosen while that read is under way is read at once: the answer
    /// for the page before comes last, and changes nothing.
    /// </summary>
    [Test]
    public async Task APageChosenWhileARefreshIsReadIsShown()
    {
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .ReturnsLazily((JobHistoryQueryDto query) => DashboardComponentContext.HistoryPage([Entry(100)], query.Page, totalCount: 60));
        context.Navigate("/quartz/history");
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 1 of 3"));

        TaskCompletionSource<JobHistoryPageDto?> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>.That.Matches(query => query.Page == 1))).Returns(held.Task);
        int reads = HistoryReads();
        context.Clock.Advance(TimeSpan.FromSeconds(1));
        page.WaitForAssertion(() => HistoryReads().Should().Be(reads + 1));
        page.Find(".qz-pagination-controls button:last-child").Click();
        page.WaitForAssertion(() => page.Find(".qz-pagination-info").TextContent.Should().Be("Page 2 of 3"));
        page.WaitForAssertion(() => page.FindAll(HistoryRows).Should().ContainSingle());

        int before = page.RenderCount;
        await page.InvokeAsync(() => held.SetResult(DashboardComponentContext.HistoryPage([Entry(100), Entry(200)], 1, totalCount: 60)));
        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(before));

        page.Find(".qz-pagination-info").TextContent.Should().Be("Page 2 of 3");
        page.FindAll(HistoryRows).Should().ContainSingle("the rows are those of the page chosen");
    }

    private static IElement Button(IRenderedComponent<History> page, string text)
    {
        return page.FindAll("button").Single(button => button.TextContent.Trim() == text);
    }

    private JobHistoryQueryDto LastQuery()
    {
        return Fake.GetCalls(context.Api)
            .Last(call => call.Method.Name == nameof(IQuartzApiClient.GetHistory))
            .GetArgument<JobHistoryQueryDto>(0)!;
    }

    /// <summary>What the job and the trigger fields hold, in that order.</summary>
    private static List<string> TextFilters(IRenderedComponent<History> page)
    {
        return [Text("#history-job-filter"), Text("#history-trigger-filter")];

        string Text(string field) => page.Find(field).GetAttribute("value") ?? string.Empty;
    }

    private static HistoryEntry Entry(int durationMilliseconds)
    {
        return new HistoryEntry(
            DashboardComponentContext.SchedulerName,
            "reports",
            "job-1",
            "nightly",
            "trigger-1",
            DashboardComponentContext.FiredAt,
            durationMilliseconds,
            Succeeded: true,
            ExceptionMessage: null);
    }

    /// <summary>How many times the page has asked for a page of history.</summary>
    private int HistoryReads()
    {
        return Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetHistory));
    }

    private void GivenHistory(params HistoryEntry[] entries)
    {
        A.CallTo(() => context.Api.GetHistory(A<JobHistoryQueryDto>._))
            .Returns(DashboardComponentContext.HistoryPage(entries));
    }
}
