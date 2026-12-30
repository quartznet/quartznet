using System.Globalization;
using System.Text.RegularExpressions;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// What the History page computes over the page it is showing, and how it writes it.
/// </summary>
/// <remarks>
/// The average and the p95 are the only arithmetic the dashboard does over a listing, and their
/// formatting is what a reader compares two runs by — a duration shown in the wrong unit reads as a
/// three-order-of-magnitude regression.
/// </remarks>
public class HistoryPageTest
{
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

    /// <summary>
    /// A clustered scheduler whose history is in this process's memory has this node's runs alone, and the page says
    /// so, and how to see every node's; the node filter's "all nodes" is this node then (#4506).
    /// </summary>
    [Test]
    public void AClusterNodesInMemoryHistoryIsThisNodesAndThePageSaysSo()
    {
        context.Dispose();
        context = new DashboardComponentContext(historyInProcessMemory: true);
        context.WithScheduler(clustered: true, persistent: true);

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => Regex.Replace(page.Find("[data-testid=history-node-scope]").TextContent, @"\s+", " ").Trim().Should().Be(
            "This node's runs only: the history is kept in this process's memory. Add UseExecutionHistory() to the persistent store to see every node's."));
        page.Find("#history-node-filter option").TextContent.Should().Be("This node");
    }

    /// <summary>
    /// With the history in this process's memory, the node filter offers this node alone: the cluster's other nodes
    /// recorded nothing here, so choosing one would show an empty page.
    /// </summary>
    [Test]
    public void AClusterNodesInMemoryHistoryOffersOnlyThisNodeInTheNodeFilter()
    {
        context.Dispose();
        context = new DashboardComponentContext(historyInProcessMemory: true);
        context.WithScheduler(clustered: true, persistent: true);
        GivenHistory(Entry(100, node: "node-a"));
        GivenClusterNodes();

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.TextOfAll("#history-node-filter option").Should().Equal(["This node", "node-a"],
            "node-b and node-c keep their runs in their own memory, which this page cannot read"));
    }

    /// <summary>
    /// A node the address already names stays in the list even then, so the filter shows what is applied and can be
    /// cleared.
    /// </summary>
    [Test]
    public void ANodeTheAddressNamesStaysOfferedWhileTheHistoryIsThisNodes()
    {
        context.Dispose();
        context = new DashboardComponentContext(historyInProcessMemory: true);
        context.WithScheduler(clustered: true, persistent: true);
        GivenHistory();
        GivenClusterNodes();
        context.Navigate("/quartz/history?node=node-b");

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.TextOfAll("#history-node-filter option").Should().Equal(["This node", "node-a", "node-b"]));
        page.Find("#history-node-filter").GetAttribute("value").Should().Be("node-b");
    }

    private void GivenClusterNodes()
    {
        A.CallTo(() => context.Api.QueryClusterNodes(TestData.SchedulerName, A<CancellationToken>._))
            .Returns(new List<ClusterNodeDto>
            {
                new("node-a", null, null, ClusterNodeState.Alive, IsCurrentNode: true),
                new("node-b", null, null, ClusterNodeState.Alive, IsCurrentNode: false),
                new("node-c", null, null, ClusterNodeState.Failed, IsCurrentNode: false)
            });
    }

    /// <summary>
    /// Anywhere else the page claims nothing: a history every node writes to, a scheduler that is not clustered, and a
    /// client that cannot say where the history is.
    /// </summary>
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(null, true)]
    public void OtherwiseThePageClaimsNoScope(bool? inMemory, bool clustered)
    {
        context.Dispose();
        context = new DashboardComponentContext(historyInProcessMemory: inMemory);
        context.WithScheduler(clustered: clustered, persistent: clustered);

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("#history-node-filter option").TextContent.Should().Be("All nodes"));
        page.FindAll("[data-testid=history-node-scope]").Should().BeEmpty();
    }

    [Test]
    public void SubSecondDurationsAreShownInMilliseconds()
    {
        GivenHistory(
            Entry(100),
            Entry(200),
            Entry(300),
            Entry(400));

        IRenderedComponent<History> page = context.Render<History>();

        page.Figure("average").Should().Be("250 ms",
            "the average of 100, 200, 300 and 400 milliseconds is 250, and a sub-second duration is "
            + "unreadable in any larger unit");
        page.Figure("95th percentile").Should().Be("400 ms",
            "the p95 of four values is the fourth: ceil(4 * 0.95) - 1 indexes the last one");
    }

    [Test]
    public void ADurationOfZeroIsCountedAsARunButNotAsADuration()
    {
        GivenHistory(
            Entry(100),
            Entry(200),
            Entry(300),
            Entry(400),
            Entry(0));

        IRenderedComponent<History> page = context.Render<History>();

        page.Figure("average").Should().Be("250 ms",
            "a run the store recorded no duration for would otherwise drag every average toward zero");
        page.Figure("succeeded").Should().Be("100.0 %",
            "it is still a run that succeeded, so it counts toward the success rate");
    }

    [Test]
    public void DurationsCrossAUnitBoundaryOnePageAtATime()
    {
        GivenHistory(
            Entry(1_500),
            Entry(2_000),
            Entry(90_000));

        IRenderedComponent<History> page = context.Render<History>();

        page.Figure("average").Should().Be("31.17 s",
            "the average of 1.5, 2 and 90 seconds is 31.166…, and anything under a minute reads in seconds");
        page.Figure("95th percentile").Should().Be("0:01:30",
            "a minute or more is spelled out rather than shown as 90 s");
    }

    [Test]
    public void AFailedRunIsCountedAndShown()
    {
        GivenHistory(
            Entry(100),
            Entry(200, succeeded: false, exceptionMessage: "job blew up"),
            Entry(300),
            Entry(400));

        IRenderedComponent<History> page = context.Render<History>();

        page.Figure("failed").Should().Be("1");
        page.Figure("succeeded").Should().Be("75.0 %",
            "three of four succeeded, and the rate is written as a percentage rather than a ratio");
        page.Markup.Should().Contain("job blew up",
            "the failure's message is the reason a reader opened the page");
    }

    [Test]
    public void APageWithoutADurationSaysSoRatherThanShowingZero()
    {
        GivenHistory(Entry(0), Entry(0));

        IRenderedComponent<History> page = context.Render<History>();

        page.Figure("average").Should().Be("n/a",
            "there is nothing to average, and 0 ms would read as an execution that took no time");
        page.Figure("95th percentile").Should().Be("n/a");
    }

    [Test]
    public void AStoreHoldingNothingShowsAnEmptyPageRatherThanAFault()
    {
        IRenderedComponent<History> page = context.Render<History>();

        page.Markup.Should().Contain("No execution history yet",
            "a store that has recorded nothing answers with an empty page, which is the only "
            + "'no history' answer there is now that the client cannot say it keeps none");
        page.Markup.Should().NotContain("qz-stat-card",
            "there is nothing to compute an average over");
    }

    [Test]
    public void TheAppliedFiltersAreSummarizedAboveTheTable()
    {
        GivenHistory(Entry(100));

        context.Navigate("/quartz/history?job=DummyGroup.DummyJob&trigger=%20CronTriggerGroup%20");

        IRenderedComponent<History> page = context.Render<History>();

        page.Markup.Should().Contain("Job: DummyGroup.DummyJob · Trigger: CronTriggerGroup",
            "the summary says what the listing is narrowed to, with the query values trimmed as they "
            + "were applied");

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query =>
                    query.JobFilter == "DummyGroup.DummyJob"
                    && query.TriggerFilter == "CronTriggerGroup"
                    && query.SchedulerName == TestData.SchedulerName
                    && query.IncludeTotalCount),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void ThePagerTranslatesTheRequestedPageIntoSkipAndTake()
    {
        GivenHistory(60, Entry(100));

        context.Navigate("/quartz/history?page=3");

        context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Skip == 50 && query.Take == 25),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void APageBeyondTheEndIsClampedToTheLastOne()
    {
        GivenHistory(30, Entry(100));

        context.Navigate("/quartz/history?page=99");

        IRenderedComponent<History> page = context.Render<History>();

        page.Find(".qz-pagination-info").TextContent.Should().Be("Page 2 of 2",
            "asking for page 99 of 2 means the last one, which is what a job or trigger listing does too");
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Skip == 25),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void EachRowSaysWhichNodeRanIt()
    {
        GivenHistory(
            Entry(100, node: "node-a"),
            Entry(200, node: "node-b"));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-history-node").Should().Equal(["node-a", "node-b"],
            "every node of a cluster keeps its own history, and a row that does not name one cannot be "
            + "attributed to a machine");
    }

    [Test]
    public void TheNodeFilterNarrowsTheListingAndTheFiguresSaySo()
    {
        GivenHistory(Entry(100, node: "node-b"));

        context.Navigate("/quartz/history?node=node-b");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.SchedulerInstanceId == "node-b"),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Figure("succeeded").Should().Be("100.0 %");
        page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("the rows on this page, node-b",
            "the figures are over one node's rows now, so their line has to say which node they cover");
        page.Markup.Should().Contain("Node: node-b",
            "the summary above the table says what the listing is narrowed to");
    }

    [Test]
    public void AnUnfilteredListingSaysItCoversEveryNode()
    {
        GivenHistory(Entry(100));

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("#history-node-filter option").TextContent.Should().Be("All nodes",
            "a reader has to be able to tell 'every node' from 'the one node this page happens to show'");
        page.Figure("succeeded").Should().Be("100.0 %");
        page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("the rows on this page", "and the figures name no node");
        page.FindAll("[data-testid=history-filter-summary]").Should().BeEmpty("nothing narrows the listing, so no line lists the defaults");
    }

    [Test]
    public void TheNodeFilterOffersTheClusterNodesEvenWhereNoRowNamesThem()
    {
        GivenHistory(Entry(100, node: "node-a"));
        A.CallTo(() => context.Api.QueryClusterNodes(TestData.SchedulerName, A<CancellationToken>._))
            .Returns(new List<ClusterNodeDto>
            {
                new("node-a", null, null, ClusterNodeState.Alive, IsCurrentNode: true),
                new("node-b", null, null, ClusterNodeState.Failed, IsCurrentNode: false)
            });

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll("#history-node-filter option").Should().Equal(["All nodes", "node-a", "node-b"],
            "a node that has produced nothing on this page is still a node worth asking about — most "
            + "of all the one that stopped");
    }

    [Test]
    public void ChoosingANodePutsItInTheUrlSoTheViewCanBeShared()
    {
        GivenHistory(Entry(100, node: "node-a"), Entry(200, node: "node-b"));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-node-filter").Change("node-b");

        context.CurrentUri.Should().EndWith("/quartz/history?node=node-b",
            "the filters are query parameters so a narrowed listing is a link someone can send");
    }

    [Test]
    public void MisfiresAreListedBesideTheExecutions()
    {
        GivenHistory(Entry(100));
        GivenMisfires(
            TestData.Dashboard.MisfireEntry("nightly", jobKey: new JobKeyDto("reports", "rollup")),
            TestData.Dashboard.MisfireEntry("hourly", schedulerInstanceId: "node-b"));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-misfire-node").Should().Equal([TestData.SchedulerInstanceId, "node-b"]);
        page.Markup.Should().Contain("nightly").And.Contain("hourly");
        page.Markup.Should().Contain("reports.rollup",
            "the job a missed trigger points at is what a reader is looking for");
    }

    [Test]
    public void AFiringTheOverlapPolicySkippedIsToldApartFromAMisfire()
    {
        GivenHistory(Entry(100));
        GivenMisfires(
            TestData.Dashboard.MisfireEntry("skipped") with { Reason = MisfireReason.Overlap },
            TestData.Dashboard.MisfireEntry("missed"));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-misfire-reason").Should().Equal(["Overlap", "Misfire"],
            "a skip is the trigger doing what it was told, and a reader chasing a slow scheduler needs to tell it from one");
    }

    /// <summary>
    /// The Overview's Misfires tile links to <c>history#misfires</c>. The page draws the section after its reads, where
    /// the browser's own jump to the fragment found nothing, so once it has drawn it the page scrolls it to the top of
    /// the content, and only once: a later render, as a refresh's, leaves the reader where they are. An address without
    /// a fragment scrolls nowhere.
    /// </summary>
    [TestCase("quartz/history#misfires", "misfires")]
    [TestCase("quartz/history", null)]
    public void TheSectionTheAddressNamesIsScrolledToOnceThePageHasDrawnIt(string address, string? section)
    {
        GivenHistory(Entry(100));
        GivenMisfires(TestData.Dashboard.MisfireEntry("nightly"));
        context.Navigate(address);

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("#misfires").Should().NotBeNull());
        page.Render();
        List<JSRuntimeInvocation> reveals = context.JSInterop.Invocations
            .Where(invocation => invocation.Identifier == "quartzDashboardDom.revealById")
            .ToList();
        if (section is null)
        {
            reveals.Should().BeEmpty("the address names no section");
        }
        else
        {
            reveals.Should().ContainSingle("the page scrolls once, after it has drawn the section")
                .Which.Arguments.Should().Equal(section, "start");
        }
    }

    [Test]
    public void ASchedulerWithNoMisfiresSaysSoRatherThanShowingNothing()
    {
        GivenHistory(Entry(100));
        GivenMisfires();

        IRenderedComponent<History> page = context.Render<History>();

        page.Markup.Should().Contain("No misfires recorded",
            "an empty section says the scheduler is healthy; a missing one says nothing at all");
    }

    /// <summary>
    /// The other half of the overview's misfire tile: it links to <c>#misfires</c>, and a fragment
    /// that names nothing lands the reader at the top of the page with no sign anything went wrong.
    /// </summary>
    [Test]
    public void TheMisfiresSectionCarriesTheIdTheOverviewsTileLinksTo()
    {
        GivenHistory(Entry(100));
        GivenMisfires(TestData.Dashboard.MisfireEntry("nightly"));

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("#misfires").ClassList.Should().Contain("qz-misfires",
            "the overview's tile links to quartz/history#misfires, so this id is what makes that link land");
    }

    /// <summary>
    /// A scheduler in another process whose API serves no history is told apart from one that has run
    /// nothing.
    /// </summary>
    /// <remarks>
    /// "No execution history yet. Run a job to populate history." would be a statement about a scheduler
    /// that may have been running jobs all day, and an error with a retry button would invite a reader
    /// to ask again for something that will not arrive.
    /// </remarks>
    [Test]
    public void ATargetThatServesNoHistorySaysSoRatherThanShowingAnEmptyPage()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("the target does not serve history"));

        IRenderedComponent<History> page = context.Render<History>();

        page.Markup.Should().Contain("history-unavailable");
        page.Markup.Should().Contain("runs in another process");
        page.MainContent().GetAttribute("data-testid").Should().Be("history-unavailable", "what stands in for the listing is the page's main content");
        page.Markup.Should().NotContain("No execution history yet",
            "a scheduler that keeps a history this page cannot read has not been shown to have run nothing");
        page.Markup.Should().NotContain("qz-alert-error",
            "nothing failed: the target answered, and what it said is that it has no history route");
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
        page.WaitForAssertion(() => page.FindAll("[data-testid=history-job]").Should().HaveCount(2));

        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the history store is not answering"));
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=history-job]").Should().HaveCount(2, "the rows stay until new ones arrive");
            page.FindAll(".qz-error-alert").Should().BeEmpty("one failed refresh is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the history store is not answering");
        });

        GivenHistory(Entry(100), Entry(200), Entry(300));
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=stale-marker]").Should().BeEmpty("the next refresh that answers clears the mark");
            page.FindAll("[data-testid=history-job]").Should().HaveCount(3);
        });
    }

    /// <summary>
    /// A hidden tab stops the once-a-second read, and showing it again reads once and starts the timer again.
    /// </summary>
    /// <remarks>
    /// The page read every second for as long as it was open, in a tab nobody was looking at too. The hook is
    /// driven the way the browser drives it: through the reference the page handed the script.
    /// </remarks>
    [Test]
    public async Task AHiddenTabStopsTheReadsAndShowingItReadsOnce()
    {
        GivenHistory(Entry(100));
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => HistoryReads().Should().Be(1));
        DotNetObjectReference<AutoRefresh> tab = VisibilityHook();

        await page.InvokeAsync(() => tab.Value.OnVisibilityChanged(visible: false));
        context.Clock.Advance(TimeSpan.FromSeconds(5));

        // A tick the clock made due is queued on the renderer before this, so it has run once this has.
        await page.InvokeAsync(() => { });
        HistoryReads().Should().Be(1, "nothing reads while the tab is hidden");

        await page.InvokeAsync(() => tab.Value.OnVisibilityChanged(visible: true));
        HistoryReads().Should().Be(2, "showing the tab reads once, at once");

        context.Clock.Advance(TimeSpan.FromSeconds(1));
        page.WaitForAssertion(() => HistoryReads().Should().Be(3, "and the timer runs again"));
    }

    /// <summary>
    /// Leaving the page cancels the read it has in flight.
    /// </summary>
    /// <remarks>
    /// Leaving stopped the timer but not the read: a slow query on a persistent store, or a round trip to a
    /// remote target, ran to its end and its answer was thrown away.
    /// </remarks>
    [Test]
    public async Task LeavingThePageCancelsTheReadInFlight()
    {
        TaskCompletionSource<PagedResult<DashboardHistoryEntry>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken read = default;
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .ReturnsLazily((DashboardHistoryQuery _, CancellationToken cancellationToken) =>
            {
                read = cancellationToken;
                return new ValueTask<PagedResult<DashboardHistoryEntry>>(answer.Task);
            });

        context.Render<History>();
        read.CanBeCanceled.Should().BeTrue("the page hands every read a token it can cancel");
        read.IsCancellationRequested.Should().BeFalse("the reader is still on the page");

        await context.DisposeComponentsAsync();

        read.IsCancellationRequested.Should().BeTrue("a read whose answer nobody will see is stopped");
        answer.SetCanceled(read);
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
        GivenHistory(60, Entry(100));
        context.Navigate("/quartz/history?page=3");
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder =>
            {
                builder.OpenComponent<History>(0);
                builder.CloseComponent();
            }));
        layout.WaitForAssertion(() => layout.Find(".qz-pagination-info").TextContent.Should().Be("Page 3 of 3"));
        int reads = HistoryReads();

        // Named by its IANA id, which every runner resolves: Windows maps it, and Linux and macOS read it from
        // tzdata. Nine hours from the UTC the fixture pins, and Japan has kept no daylight saving since 1951.
        layout.Find("#qz-timezone-select").Change("Asia/Tokyo");

        layout.WaitForAssertion(() =>
        {
            layout.Find(".qz-history-fired").TextContent.Should().Contain("16:08:09 +09:00",
                "the run fired at 07:08:09 UTC, and the row is drawn again in the zone chosen");
            layout.Find(".qz-pagination-info").TextContent.Should().Be("Page 3 of 3",
                "only the formatting changed, so the reader stays on the page they were reading");
        });
        HistoryReads().Should().Be(reads, "nothing about the scheduler changed, so nothing is read again");
    }

    [Test]
    public void AFailureThatIsGoingToBeRetriedIsNotTheSameRowAsOneThatGaveUp()
    {
        GivenHistory(
            Failed(retryAttempt: 0, retryScheduled: true),
            Failed(retryAttempt: 1, retryScheduled: false),
            Entry(100));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-state-label").Should().Equal(["Failed (retrying)", "Failed", "Succeeded"],
            "a page that called both failures the same thing made a job under a retry policy look "
            + "several times as broken as it was");
    }

    /// <summary>
    /// The listing holds its columns to the page, so Run again is never pushed off it: the table is laid out
    /// with fixed widths, the fire time is a date and a time that each stay whole, and an error is cut with
    /// its whole text in the title.
    /// </summary>
    [Test]
    public void TheListingKeepsRunAgainOnThePage()
    {
        string error = string.Join(" ", Enumerable.Repeat("the upstream system refused the connection", 10));
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1", ExceptionMessage = error });

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("table.qz-table").ClassList.Should().Contain("qz-history-table",
            "the modifier is what gives the columns fixed widths, without which the keys and the error widen the table");
        page.FindAll("thead th").Select(th => th.ClassName).Should().Equal(
            ["qz-col-key", "qz-col-key", "qz-col-node", "qz-col-fired", "qz-col-duration", "qz-col-late", "qz-col-result", "qz-col-summary", "qz-col-error", "qz-col-actions"]);
        page.Find("td.qz-col-node").Should().NotBeNull("the node cell is the one the narrower layouts hide, so it carries the class too");
        page.Find("td.qz-col-actions [data-testid=history-run-again]").Should().NotBeNull();

        IElement fired = page.Find("[data-testid=history-execution-link]");
        fired.Children.Select(part => part.TagName).Should().Equal(["SPAN", "SPAN"], "a date and a time, each kept on one line");
        fired.Children[0].TextContent.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}$");
        fired.TextContent.Should().Be(fired.Children[0].TextContent + " " + fired.Children[1].TextContent);

        IElement shown = page.Find("[data-testid=history-error] .qz-history-clamp");
        shown.GetAttribute("title").Should().Be(error, "the cell is cut to two lines, and the title carries the whole message");
    }

    /// <summary>
    /// A key reads name first, group second: in a narrow column a key read from the left showed every row's
    /// group and none of its name, so the rows looked the same.
    /// </summary>
    [Test]
    public void AKeyShowsItsNameOverItsGroupAndCopiesWhole()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));
        context.JSInterop.Setup<bool>("quartzDashboardClipboard.copyText", "DummyGroup.DummyJob").SetResult(true);

        IRenderedComponent<History> page = context.Render<History>();

        IElement job = page.Find("[data-testid=history-job] .qz-history-key");
        job.QuerySelector(".qz-history-key-text")!.Children.Select(part => (part.ClassName, part.TextContent)).Should().Equal(
            [("qz-history-key-name", "DummyJob"), ("qz-history-key-group", "DummyGroup")],
            "the name is what tells one row from the next, so it comes first");
        job.GetAttribute("title").Should().Be("DummyGroup.DummyJob", "the whole key is readable on hover");

        IElement trigger = page.Find("[data-testid=history-trigger] .qz-history-key");
        trigger.QuerySelector(".qz-history-key-name")!.TextContent.Should().Be("CronTriggerKey");
        trigger.QuerySelector(".qz-history-key-group")!.TextContent.Should().Be("CronTriggerGroup");

        job.QuerySelector("button.qz-history-key-copy")!.Click();

        context.JSInterop.VerifyInvoke("quartzDashboardClipboard.copyText")
            .Arguments.Should().Equal(["DummyGroup.DummyJob"], "the copy is of the key as Quartz writes it, group first");
        page.WaitForAssertion(() => page.Find("[data-testid=history-job] button.qz-history-key-copy")
            .GetAttribute("aria-label").Should().Be("Copied DummyGroup.DummyJob"));
    }

    /// <summary>
    /// A key is never cut short, and never crushed: it wraps at its words, every column but Job and Trigger has a
    /// width, and at every step the table is never narrower than its fixed columns, two keys of 12rem and its borders,
    /// so below that it scrolls inside its card and never takes the page sideways. The node and the summary give way
    /// before anything else, and the actions never. bUnit has no layout, so the widths are held here by arithmetic on
    /// the stylesheet and measured in a browser.
    /// </summary>
    [Test]
    public void AKeyWrapsAtItsWordsAndKeepsItsFloor()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with
        {
            JobGroup = "demo",
            JobName = "demoBlockingJobTrigger2",
            TriggerGroup = "backfill:DEFAULT",
            TriggerName = "Cron Trigger@2026-11-28T16:31:54Z"
        });

        IRenderedComponent<History> page = context.Render<History>();

        IElement table = page.Find("table.qz-history-table");
        table.ParentElement!.ClassList.Should().Contain(["qz-table-scroll", "qz-history-scroll"],
            "below the width that keeps both keys their floor the table scrolls inside its card");
        IElement name = page.Find("[data-testid=history-job] .qz-history-key-name");
        name.InnerHtml.Should().Be("demo<wbr>Blocking<wbr>Job<wbr>Trigger2", "the name breaks between its words, as a key badge's does");
        name.TextContent.Should().Be("demoBlockingJobTrigger2", "the breaks add no text");
        page.Find("[data-testid=history-trigger] .qz-history-key-group").InnerHtml.Should().Be("backfill:DEFAULT");

        string css = File.ReadAllText(DashboardStylesheet());
        string keys = Regex.Match(css, @"(?m)^\.qz-history-key-name,\s*\.qz-history-key-group \{([^}]*)\}").Groups[1].Value;
        keys.Should().Contain("white-space: normal;").And.Contain("overflow-wrap: anywhere;", "a word longer than the column breaks as the last resort")
            .And.NotContain("ellipsis", "a listing never cuts a key short");
        css.Should().MatchRegex(@"(?m)^\.qz-history-error-type \{[^}]*white-space: nowrap;[^}]*\}", "a type never breaks inside its name")
            .And.MatchRegex(@"(?m)^\.qz-history-error-type \{[^}]*text-overflow: ellipsis;");

        // Each step's fixed columns, with two key floors and the table's two 1px borders, never exceed its minimum width.
        // The floor is 12rem, and 11.5rem at the narrowest step, which a 1280px window beside the open sidebar holds.
        const int TwoKeyFloors = 2 * 12 * 16;
        const int TwoNarrowKeyFloors = 2 * 184;
        const int Borders = 2;
        string[] everyFixed = ["node", "fired", "duration", "late", "result", "summary", "error", "actions"];
        Dictionary<string, int> widths = everyFixed.ToDictionary(column => column, column => Px(css, column));
        HistoryMinWidth(css).Should().BeGreaterThanOrEqualTo(widths.Values.Sum() + TwoKeyFloors + Borders, "with the node and the summary shown");

        (int Breakpoint, string Body)[] steps = [.. Regex.Matches(css, @"@media \(max-width: (\d+)px\) \{(.*?)\n\}", RegexOptions.Singleline)
            .Where(m => m.Groups[2].Value.Contains(".qz-history-table {", StringComparison.Ordinal))
            .Select(m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value))];
        steps.Select(s => s.Breakpoint).Should().Equal([1719, 1439], "the node and the summary go first, then the narrow columns step down");

        steps[0].Body.Should().MatchRegex(@"\.qz-history-table \.qz-col-node,\s*\.qz-history-table \.qz-col-summary \{\s*display: none;");
        widths.Remove("node");
        widths.Remove("summary");
        HistoryMinWidth(steps[0].Body).Should().BeGreaterThanOrEqualTo(widths.Values.Sum() + TwoKeyFloors + Borders, "below 1720px");

        foreach (string column in widths.Keys.ToList())
        {
            if (Regex.IsMatch(steps[1].Body, @"td\.qz-col-" + column + " "))
            {
                widths[column] = Px(steps[1].Body, column);
            }
        }

        int narrowest = HistoryMinWidth(steps[1].Body);
        narrowest.Should().BeGreaterThanOrEqualTo(widths.Values.Sum() + TwoNarrowKeyFloors + Borders, "below 1440px");
        narrowest.Should().BeLessThanOrEqualTo(1280 - 240 - 2 * 24 - 10,
            "at 1280px beside the open sidebar, its padding and a scrollbar, both keys keep their floor without scrolling");
        css.Should().NotMatchRegex(@"\.qz-history-table [^{]*\.qz-col-actions[^{]*\{\s*display: none",
            "the actions are what the layout exists to keep");
    }

    /// <summary>
    /// A failure that will be retried has the longest result there is, wider than the result column below 1440px. A
    /// state keeps to one line elsewhere, so there it ran over the error beside it; here it wraps between its words.
    /// </summary>
    [Test]
    public void AResultWrapsInsideItsColumnRatherThanRunningOverTheError()
    {
        GivenHistory(Failed(retryAttempt: 0, retryScheduled: true));

        IRenderedComponent<History> page = context.Render<History>();

        page.Find(".qz-history-table td.qz-col-result .qz-state-indicator .qz-state-label").TextContent.Should().Be("Failed (retrying)");

        string css = File.ReadAllText(DashboardStylesheet());
        Regex.Match(css, @"(?m)^\.qz-state-indicator \{([^}]*)\}").Groups[1].Value.Should()
            .Contain("white-space: nowrap;", "the shared rule this column has to override");
        Regex.Match(css, @"(?m)^\.qz-history-table td\.qz-col-result \.qz-state-indicator \{([^}]*)\}").Groups[1].Value.Should()
            .Contain("white-space: normal;", "the label wraps rather than running into the next column");
    }

    /// <summary>The first width in px a History column declares in <paramref name="css" />.</summary>
    private static int Px(string css, string column)
    {
        Match declared = Regex.Match(css, @"\.qz-history-table th\.qz-col-" + column + @",\s*\.qz-history-table td\.qz-col-" + column + @" \{[^}]*?width: (\d+)px;");
        declared.Success.Should().BeTrue($"the {column} column has a width");
        return int.Parse(declared.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static int HistoryMinWidth(string css)
    {
        Match declared = Regex.Match(css, @"\.qz-history-table \{[^}]*min-width: (\d+)px;");
        declared.Success.Should().BeTrue("the table declares the width below which it scrolls");
        return int.Parse(declared.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Every listing's filters are the one filter card, styled once, its labels over its fields: the Timeline's floating
    /// labels, drawn on their fields' borders under a rule of its own page, are gone with them. The older filter classes,
    /// which the trigger editor still uses, keep their shared definitions only (#4303).
    /// </summary>
    [Test]
    public void EveryFilterCardHasItsLabelsOverItsFields()
    {
        string css = File.ReadAllText(DashboardStylesheet());

        List<string> selectors = Regex.Matches(css, @"(?m)^([^\s/*@}][^{]*)\{")
            .Select(match => Regex.Replace(match.Groups[1].Value, @"\s+", " ").Trim())
            .ToList();

        selectors.Where(selector => selector.Contains(".qz-live-filter", StringComparison.Ordinal)).Should().Equal(
            [".qz-live-filter-grid", ".qz-live-filter-item"],
            "only the shared definitions may style the older filter classes");
        selectors.Should().NotContain(selector => selector.StartsWith(".qz-page-timeline", StringComparison.Ordinal)
                && (selector.Contains(".qz-form-label", StringComparison.Ordinal) || selector.Contains(".qz-form-group", StringComparison.Ordinal)),
            "the Timeline's fields are the filter card's, with no labels of their own");
        Regex.Matches(css, @"(?m)^[^{}]*\.qz-form-label[^{}]*\{([^}]*)\}").Select(static rule => rule.Groups[1].Value)
            .Should().NotContain(body => body.Contains("position: absolute;", StringComparison.Ordinal),
                "a field's label sits over it on every page, never on its border");
    }

    internal static string DashboardStylesheet()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "src", "Quartz.Dashboard", "wwwroot", "css", "quartz-dashboard.css");
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("quartz-dashboard.css was not found above " + AppContext.BaseDirectory);
    }

    [Test]
    public void RunAgainIsOfferedOnlyWhereTheOccurrenceGaveUp()
    {
        GivenHistory(
            Failed(retryAttempt: 0, retryScheduled: true),
            Failed(retryAttempt: 1, retryScheduled: false),
            Entry(100));

        IRenderedComponent<History> page = context.Render<History>();

        page.FindAll("[data-testid=history-run-again]").Should().HaveCount(1,
            "a row the trigger is about to retry already has another attempt coming, and a success has "
            + "nothing to run again");
    }

    [Test]
    public void RunAgainFiresTheJobAndIsRecordedInTheActionLog()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>.That.Matches(key => key.Group == "DummyGroup" && key.Name == "DummyJob"),
                null,
                A<CancellationToken>._))
            .MustHaveHappened();

        context.ActionLog.GetLatest().Should().ContainSingle(
                "every mutation the dashboard makes is recorded, and this one is a mutation like any other")
            .Which.Should().Match<DashboardActionLogEntry>(
                entry => entry.Action == "TriggerJob" && entry.Target == "DummyGroup.DummyJob" && entry.Succeeded);
    }

    /// <summary>
    /// Run again reads the row by its key, because a listing leaves the input out, and fires the job with
    /// the input the failed run had.
    /// </summary>
    [Test]
    public void RunAgainPassesTheRecordedInputBack()
    {
        const string input = "{\"invoiceId\":42}";
        DashboardHistoryEntry listed = Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" };
        GivenHistory(listed);
        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .Returns(listed with { Input = input });

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>.That.Matches(key => key.Group == "DummyGroup" && key.Name == "DummyJob"),
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == input),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Action.Should().Be("TriggerJobWithData", "the run carries data, as Job Detail's Trigger with data does");
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered job DummyGroup.DummyJob with the original input.");
    }

    /// <summary>
    /// A row the history recorded no input for fires the job with no map, as Run again always did.
    /// </summary>
    [Test]
    public void RunAgainWithoutARecordedInputIsAPlainTriggerJob()
    {
        DashboardHistoryEntry listed = Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" };
        GivenHistory(listed);
        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .Returns(listed);

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle().Which.Action.Should().Be("TriggerJob");
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered job DummyGroup.DummyJob without input.",
                "the operator is told the job ran without the input, rather than left to assume it had it");
    }

    /// <summary>
    /// A row whose input was too large to keep says so on the button and in the toast, and is fired
    /// without asking for an input it knows is not there.
    /// </summary>
    [Test]
    public void RunAgainOfARowWhoseInputWasTooLargeSaysSo()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1", InputTooLarge = true });

        IRenderedComponent<History> page = context.Render<History>();
        IElement button = page.Find("[data-testid=history-run-again]");
        button.GetAttribute("title").Should().Contain("without input").And.Contain("too large");

        button.Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered job DummyGroup.DummyJob without input: the run's input was too large for the history to keep.");
    }

    /// <summary>
    /// A listing that carries the input, as the in-memory history's does, is not read again.
    /// </summary>
    [Test]
    public void RunAgainUsesAnInputTheListingAlreadyCarries()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1", Input = "\"listed\"" });

        IRenderedComponent<History> page = context.Render<History>();
        IElement button = page.Find("[data-testid=history-run-again]");
        button.GetAttribute("title").Should().Be("Fires the job again with the original input");

        button.Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == "\"listed\""),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// A row trimmed from the history since the listing was read has no input left to give.
    /// </summary>
    [Test]
    public void RunAgainOfARowTrimmedSinceTheListingFiresWithoutInput()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" });
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns((DashboardHistoryEntry?) null);

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").GetAttribute("title").Should().Contain("when the history recorded one");
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>
    /// A target that serves no single executions has no input to give, so Run again fires the job as before.
    /// </summary>
    [Test]
    public void RunAgainAgainstATargetWithoutSingleExecutionsFiresWithoutInput()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" });
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("the target does not serve single executions"));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().EndWith("without input.");
    }

    /// <summary>
    /// A job that was not durable is deleted with its last trigger, so Run again on a spent one-off has
    /// nothing to fire. The page says so about the job, where the store's refusal speaks of a trigger the
    /// operator never made.
    /// </summary>
    [Test]
    public void RunAgainOfAJobNoLongerStoredSaysWhyAndHowToKeepIt()
    {
        const string refusal = "The job (DummyGroup.DummyJob) referenced by the trigger does not exist.";
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Throws(new JobPersistenceException(refusal));
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("Job 'DummyGroup.DummyJob' was not found in scheduler 'TestScheduler'."));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be(
            "The job DummyGroup.DummyJob is no longer stored. A job that isn't durable is deleted with its last "
            + "trigger; store it with StoreDurably() to run it again."));
        page.Find(".qz-error-alert").TextContent.Should().Contain(
            "The job DummyGroup.DummyJob is no longer stored. A job that isn't durable is deleted with its last "
            + "trigger; store it with StoreDurably() to run it again.",
            "the page's error says what the toast says");
        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(
                entry => entry.Action == "TriggerJob" && !entry.Succeeded && entry.Message == refusal,
                "the action log keeps what the scheduler answered");
    }

    /// <summary>
    /// Only a job the scheduler says it does not hold is called gone. A job still stored, a question that
    /// cannot be answered, and a scheduler that is itself gone all keep the failure's own message.
    /// </summary>
    [TestCase("stored")]
    [TestCase("unanswered")]
    [TestCase("scheduler gone")]
    public void RunAgainThatFailsForAnotherReasonKeepsTheFailuresMessage(string why)
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));
        Exception failure = why == "scheduler gone"
            ? new KeyNotFoundException("No scheduler goes by TestScheduler.")
            : new SchedulerException("the scheduler is shutting down");
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Throws(failure);
        if (why == "unanswered")
        {
            A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .Throws(new InvalidOperationException("the database went away"));
        }
        else if (why == "scheduler gone")
        {
            A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .Throws(new KeyNotFoundException("No scheduler goes by TestScheduler."));
        }

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be(failure.Message, "only a job the scheduler says it does not hold is called gone"));
        if (why == "scheduler gone")
        {
            A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .MustNotHaveHappened();
        }
    }

    [Test]
    public void ReadOnlyModeOffersNoWayToRunAnythingAgain()
    {
        context.Options.ReadOnly = true;
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));

        IRenderedComponent<History> page = context.Render<History>();

        page.FindAll("[data-testid=history-run-again]").Should().BeEmpty();
        page.TextOfAll("th").Should().NotContain("Actions",
            "an empty column reads as a rendering fault rather than as a policy");
    }

    /// <summary>
    /// Run again passes the run's input back, and triggering a job with job data is Administer. A row the
    /// listing says carried input is not offered to an operator; a row it says nothing of keeps its button,
    /// whose title says a run with input is not run again.
    /// </summary>
    [Test]
    public void AnOperatorIsNotOfferedRunAgainOfARowTheListingSaysCarriedInput()
    {
        context.WithOperatorRole(SchedulerAccess.Operate);
        GivenHistory(
            Failed(retryAttempt: 1, retryScheduled: false) with { JobName = "with-input", EntryId = "entry-1", Input = "\"listed\"" },
            Failed(retryAttempt: 1, retryScheduled: false) with { JobName = "unknown-input", EntryId = "entry-2" },
            Failed(retryAttempt: 1, retryScheduled: false) with { JobName = "too-large", EntryId = "entry-3", InputTooLarge = true });

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=history-job]").Should().HaveCount(3));
        page.FindAll("[data-testid=history-job]")
            .Select(cell => (cell.QuerySelector(".qz-history-key-name")!.TextContent, cell.ParentElement!.QuerySelector("[data-testid=history-run-again]") is not null))
            .Should().Equal(
                [("with-input", false), ("unknown-input", true), ("too-large", true)],
                "only the run the listing says carried input needs Administer to run again; a run whose input was "
                + "too large to keep is fired without one, at Operate");
        page.TextOfAll("th").Should().Contain("Actions", "an operator may run again the rows that carried no input");
        page.FindAll("[data-testid=history-run-again]")[0].GetAttribute("title").Should().Be(
            "Fires the job again when the history recorded no input for the run. Running it again with its input needs Administer.");
    }

    /// <summary>
    /// A listing that leaves the input out keeps the button, and Run again reads the row. When the run carried
    /// input, an operator's press sends nothing, with the input or without it: the toast says why, and the
    /// Action Log has no refused entry, because nothing reached the scheduler for a rule to refuse.
    /// </summary>
    [Test]
    public void AnOperatorsRunAgainOfARunThatCarriedInputSendsNothingAndSaysWhy()
    {
        context.WithOperatorRole(SchedulerAccess.Operate);
        DashboardHistoryEntry listed = Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" };
        GivenHistory(listed);
        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .Returns(listed with { Input = "{\"invoiceId\":42}" });
        GivenTheClientRefusesJobDataBelowAdminister();

        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=history-run-again]").Should().ContainSingle());
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() =>
        {
            ToastMessage toast = context.Toasts.Messages.Should().ContainSingle().Which;
            toast.Message.Should().Be("The job DummyGroup.DummyJob was not run. Running it again with its input needs Administer.");
            toast.Level.Should().Be(ToastLevel.Warning, "the page declined to send anything, so nothing failed");
        });

        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        context.ActionLog.GetLatest().Should().BeEmpty("nothing was sent, so nothing was refused");
        page.FindAll(".qz-error-alert").Should().BeEmpty("the listing is still good");
    }

    /// <summary>
    /// A run that carried no input, or one whose input was too large to keep, is fired without input at
    /// Operate, as it always was.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AnOperatorRunsAgainARunWithoutInput(bool inputTooLarge)
    {
        context.WithOperatorRole(SchedulerAccess.Operate);
        DashboardHistoryEntry listed = Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1", InputTooLarge = inputTooLarge };
        GivenHistory(listed);
        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .Returns(listed);
        GivenTheClientRefusesJobDataBelowAdminister();

        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=history-run-again]").Should().ContainSingle());
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(entry => entry.Action == "TriggerJob" && entry.Succeeded);
    }

    /// <summary>
    /// An administrator, and a dashboard with no operation policy, run a run again with its input, whether
    /// the listing carried it or it was read on demand.
    /// </summary>
    /// <param name="role">The visitor's role, or <see langword="null" /> for a dashboard with no operation policy.</param>
    /// <param name="listingCarriesInput">Whether the listing carries the input, or leaves it to be read.</param>
    [TestCase(SchedulerAccess.Administer, true)]
    [TestCase(SchedulerAccess.Administer, false)]
    [TestCase(null, true)]
    [TestCase(null, false)]
    public void RunAgainPassesTheInputBackForAnAdministratorOrWithoutARolePolicy(SchedulerAccess? role, bool listingCarriesInput)
    {
        const string input = "{\"invoiceId\":42}";
        if (role is { } access)
        {
            context.WithOperatorRole(access);
        }

        DashboardHistoryEntry listed = Failed(retryAttempt: 1, retryScheduled: false) with { EntryId = "entry-1" };
        GivenHistory(listingCarriesInput ? listed with { Input = input } : listed);
        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .Returns(listed with { Input = input });

        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=history-run-again]").Should().ContainSingle());
        page.Find("[data-testid=history-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == input),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(entry => entry.Action == "TriggerJobWithData" && entry.Succeeded);
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered job DummyGroup.DummyJob with the original input.");
    }

    [Test]
    public void TheOutcomeFilterAsksTheStoreForTheOccurrencesThatGaveUp()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));

        context.Navigate("/quartz/history?outcome=failed");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.FailedFinally == true),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Markup.Should().Contain("Failed after retries",
            "the summary above the table says what the listing is narrowed to");
    }

    [Test]
    public void AnUnfilteredListingAsksForEveryOutcome()
    {
        GivenHistory(Entry(100));

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.FailedFinally == null),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.FindAll("[data-testid=history-filter-summary]").Should().BeEmpty("no filter is applied, so none is summarised");
    }

    [Test]
    public void ChoosingAnOutcomePutsItInTheUrlSoTheViewCanBeShared()
    {
        GivenHistory(Failed(retryAttempt: 1, retryScheduled: false));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-outcome-filter").Change("failed");

        context.CurrentUri.Should().EndWith("/quartz/history?outcome=failed",
            "the filters are query parameters so a narrowed listing is a link someone can send");
    }

    [Test]
    public void AnOutcomeNobodyRecognisesNarrowsNothing()
    {
        GivenHistory(Entry(100));

        context.Navigate("/quartz/history?outcome=sideways");

        IRenderedComponent<History> page = context.Render<History>();

        // A hand-edited URL, or a link from a version that knows another value, reads as no filter
        // rather than as an empty page.
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.FailedFinally == null),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.FindAll("[data-testid=history-filter-summary]").Should().BeEmpty("no filter is applied, so none is summarised");
    }

    [Test]
    public void EachRowSaysWhatItsRunAchieved()
    {
        GivenHistory(
            Run(JobRunResult.Succeeded),
            Run(JobRunResult.Skipped),
            Run(JobRunResult.Failed) with { RetryScheduled = true },
            Run(JobRunResult.Failed),
            Run(JobRunResult.Cancelled),
            Entry(100, succeeded: false, exceptionMessage: "a 4.3 row"));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-state-label").Should().Equal(
            ["Succeeded", "Skipped", "Failed (retrying)", "Failed", "Cancelled", "Failed"],
            "a run that found nothing to do and one that was stopped are neither a success nor a fault, and a row written "
            + "before 4.4 still says what its success implies");
        page.FindAll(".qz-state-indicator").Single(indicator => indicator.TextContent.Contains("Cancelled", StringComparison.Ordinal))
            .ClassList.Should().Contain("qz-state-paused", "a stopped run wears the amber a paused thing does, not a fault's red");
    }

    [Test]
    public void ARowShowsItsSummaryItsMetricsAndWhetherItWasAskedForByHand()
    {
        GivenHistory(Run(JobRunResult.Skipped) with
        {
            Summary = "no stale reservations",
            MetricsJson = """{"scanned":1200,"note":"café","ok":true}""",
            Manual = true
        });

        IRenderedComponent<History> page = context.Render<History>();

        page.Find(".qz-history-summary-text").TextContent.Should().Be("no stale reservations");
        page.TextOfAll(".qz-metric-chip").Should().Equal(["scanned: 1200", "note: café", "ok: true"],
            "each metric reads as its name and its value, a string without its quotes");
        page.Find(".qz-metric-chip").GetAttribute("title").Should().Be("scanned: 1200",
            "a chip stays on one line and a long one is cut with an ellipsis, so its title carries the whole of it");
        page.FindAll("[data-testid=history-manual]").Should().ContainSingle("the run was asked for, not fired by a schedule");
    }

    [Test]
    public void ALateColumnShowsHowLateEachRunStarted()
    {
        GivenHistory(
            Entry(100) with { StartDelay = TimeSpan.FromSeconds(12) },
            Entry(100) with { StartDelay = TimeSpan.FromMilliseconds(400) },
            Entry(100));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll("[data-testid=history-late]").Should().Equal(["12 s", "", "—"],
            "a run that started twelve seconds late says so, one under a second reads as on time, and a row written before 4.9 does not say");
    }

    [Test]
    public void ABackfilledRunWearsABackfillBadgeAndAManualOneItsManualBadge()
    {
        GivenHistory(
            Entry(100) with { Origin = FiringOrigin.Backfill },
            Entry(100) with { Manual = true },
            Entry(100) with { Origin = FiringOrigin.Schedule });

        IRenderedComponent<History> page = context.Render<History>();

        page.FindAll("[data-testid=history-backfill]").Should().ContainSingle("the run filled a slot the schedule had");
        page.FindAll("[data-testid=history-manual]").Should().ContainSingle(
            "the run was asked for, and a row written before 4.9 still says so by the manual flag it was written with");
    }

    /// <summary>
    /// A manual or backfill run's badge says who asked for it, in its tooltip and its accessible name (#4504).
    /// </summary>
    [Test]
    public void ARunsBadgeSaysWhoAskedForIt()
    {
        GivenHistory(
            Entry(100) with { Origin = FiringOrigin.Manual, Manual = true, RequestedBy = "alice" },
            Entry(100) with { Origin = FiringOrigin.Backfill, RequestedBy = "ops" },
            Entry(100) with { Origin = FiringOrigin.Manual, Manual = true });

        IRenderedComponent<History> page = context.Render<History>();

        IReadOnlyList<AngleSharp.Dom.IElement> manual = page.FindAll("[data-testid=history-manual]");
        manual.Should().HaveCount(2);
        manual[0].GetAttribute("title").Should().EndWith(". Requested by alice");
        manual[0].TextContent.Should().Be("Manual, asked for by alice", "the badge's accessible name says who asked");
        manual[0].QuerySelector(".qz-sr-only")!.TextContent.Should().Be(", asked for by alice",
            "the badge stays one word wide on screen; the name is in its tooltip and read out after the word");
        manual[1].GetAttribute("title").Should().NotContain("Requested by", "a run nobody named says nobody");
        manual[1].TextContent.Should().Be("Manual");
        page.Find("[data-testid=history-backfill]").TextContent.Should().Be("Backfill, asked for by ops");
        page.Find("[data-testid=history-backfill]").GetAttribute("title").Should().EndWith(". Requested by ops");
    }

    [Test]
    public void AnErrorCellShowsTheShortTypeWithTheWholeFailureInItsTitle()
    {
        GivenHistory(Entry(100, succeeded: false, exceptionMessage: "the upstream system is down") with
        {
            ExceptionType = "System.InvalidOperationException"
        });

        IRenderedComponent<History> page = context.Render<History>();

        IElement shown = page.Find("[data-testid=history-error] [data-testid=history-error-type]");
        shown.TextContent.Should().Be("InvalidOperationException",
            "the cell names the type a reader groups failures by, not the namespace it lives in");
        shown.GetAttribute("title").Should().Be("System.InvalidOperationException: the upstream system is down",
            "the type keeps to one line, and the title carries the whole of what failed");
        shown.GetAttribute("href").Should().Be("quartz/history?exceptionType=System.InvalidOperationException",
            "the type links to the listing narrowed to it by its full name, which the filter matches exactly");
        page.Find("label[for=history-exception-type-filter]").TextContent.Should().Contain("full name",
            "typed by hand, the filter needs the full name too, so its label asks for it");
    }

    /// <summary>
    /// A generic exception type's name is cut at its type arguments before its short name is taken: the last dot of
    /// the whole name is inside the arguments' assembly-qualified names.
    /// </summary>
    [Test]
    public void AGenericExceptionTypeShowsItsOwnShortName()
    {
        const string generic = "Acme.Jobs.RetryException`1[[System.String, System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]";
        GivenHistory(Entry(100, succeeded: false, exceptionMessage: "gave up") with { ExceptionType = generic });

        IRenderedComponent<History> page = context.Render<History>();

        IElement shown = page.Find("[data-testid=history-error-type]");
        shown.TextContent.Should().Be("RetryException`1", "the short name is the type's own, not a piece of its argument's assembly name");
        shown.GetAttribute("href").Should().Be("quartz/history?exceptionType=" + Uri.EscapeDataString(generic),
            "the link still carries the whole name the filter matches");
        History.ShortExceptionType("System.InvalidOperationException").Should().Be("InvalidOperationException");
        History.ShortExceptionType("Outer+NestedException").Should().Be("Outer+NestedException", "a name with no namespace is itself");
    }

    /// <summary>
    /// A run with failed items wears a chip under its result whose title is its count line, and a run whose items all
    /// went well says how many it had (#4520).
    /// </summary>
    [Test]
    public void ARunWithFailedItemsWearsAChipAndOneWithoutSaysHowManyItemsItHad()
    {
        GivenHistory(
            Run(JobRunResult.Failed) with { ItemCount = 20, FailedItemCount = 1 },
            Run(JobRunResult.Succeeded) with { ItemCount = 2, FailedItemCount = 1, Items = [JobRunItem.Failed("acme"), JobRunItem.Succeeded("globex")] },
            Run(JobRunResult.Succeeded) with { ItemCount = 20, FailedItemCount = 0 },
            Run(JobRunResult.Succeeded));

        IRenderedComponent<History> page = context.Render<History>();

        List<IElement> chips = [.. page.FindAll("[data-testid=history-failed-items]")];
        chips.Select(chip => chip.ChildNodes.OfType<IText>().Single().Data).Should().Equal(["1 failed", "1 failed"],
            "what the chip shows is the failures alone, so it reads whole in the result column at every width");
        chips.Select(chip => chip.QuerySelector(".qz-sr-only")?.TextContent).Should().Equal([" of 20 items", " of 2 items"],
            "a screen reader hears the total too, which the title alone does not reliably give it");
        chips.Select(chip => chip.TextContent).Should().Equal(["1 failed of 20 items", "1 failed of 2 items"]);
        chips[0].GetAttribute("title").Should().Be("20 items: 1 failed", "a listing carries the counts, and the title says what they are");
        chips[0].ClassList.Should().Contain("qz-item-chip-danger");
        chips[1].GetAttribute("title").Should().Be("2 items: 1 succeeded, 1 failed", "with every item at hand, the title tallies each result");
        chips[1].ClassList.Should().Contain("qz-item-chip-warning", "the job counted the run a success, and an item still failed");
        page.FindAll("[data-testid=history-item-count]").Should().ContainSingle()
            .Which.TextContent.Should().Be("20 items", "a run whose items all went well says only how many it had");
    }

    [Test]
    public void TheItemsFilterAsksForTheRunsWithFailedItemsAndTheChartFallsBackToThePage()
    {
        GivenHistory(Run(JobRunResult.Failed) with { ItemCount = 20, FailedItemCount = 1 });

        context.Navigate("/quartz/history?items=failed");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.HasFailedItems == true),
                A<CancellationToken>._))
            .MustHaveHappened();
        // The statistics count runs by result and know no items, so the chart would count runs the listing leaves out.
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        page.FindAll("[data-testid=history-window-stats]").Should().BeEmpty();
        page.Find("#history-items-filter").GetAttribute("value").Should().Be("failed");
        page.Markup.Should().Contain("With failed items", "the summary names the filter");
    }

    [TestCase("items=failed", "items")]
    [TestCase("origin=manual", "origin")]
    [TestCase("exceptionType=System.InvalidOperationException", "exception type")]
    [TestCase("origin=manual&items=failed", "origin or items")]
    public void AFilterThatRunsCannotBeCountedByIsNamedWhereTheChartWouldBe(string query, string named)
    {
        GivenHistory(Run(JobRunResult.Failed));
        context.Navigate("/quartz/history?" + query);

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=history-uncounted-filters-note]").TextContent.Should().Be(
            $"Runs cannot be counted by {named}, so there is no chart and no ranking of jobs, and the figures are over the rows on this page."));
        page.FindAll("[data-testid=history-chart-toggle], [data-testid=history-jobs-toggle]").Should().BeEmpty();
    }

    [Test]
    public void ChangingTheItemsFilterNarrowsTheListingAndTheLinkAndClearDropsIt()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-items-filter").Change("failed");

        context.CurrentUri.Should().EndWith("/quartz/history?items=failed",
            "the filter applies on change, as the origin does, and is a query parameter so a narrowed listing is a link");
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.HasFailedItems == true),
                A<CancellationToken>._))
            .MustHaveHappened());

        page.Find(".qz-filter-clear").Click();

        context.CurrentUri.Should().EndWith("/quartz/history", "Clear drops the Items filter with the rest");
        page.WaitForAssertion(() => page.Markup.Should().NotContain("· With failed items", "the summary no longer names the filter"));
    }

    [Test]
    public void AnItemsValueNobodyRecognisesListsEveryRun()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        context.Navigate("/quartz/history?items=sideways");

        context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.HasFailedItems == null),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>
    /// A scheduler in another process whose host is older than 4.10 cannot filter by failed items, and the page says
    /// so, as for the origin filter.
    /// </summary>
    [Test]
    public void ATargetTooOldForTheItemsFilterSaysSo()
    {
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.HasFailedItems != null),
                A<CancellationToken>._))
            .Throws(new Quartz.HttpApiContract.OlderHostException(
                "The scheduler 'QuartzScheduler' is reached over HTTP and its host runs Quartz 4.9.1, whose history routes ignore the failed-items filter.",
                new Version(4, 9, 1),
                new Version(4, 10)));

        context.Navigate("/quartz/history?items=failed");

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("[data-testid=history-filter-unsupported]").TextContent.Should().Contain("4.9.1");
        page.MainContent().GetAttribute("data-testid").Should().Be("history-filter-unsupported", "the refusal stands in for the listing");
        page.Find("#history-items-filter").Should().NotBeNull("the filter stays there to be cleared");
    }

    [Test]
    public void TheOriginFilterAsksForTheOriginTheUrlNames()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        context.Navigate("/quartz/history?origin=backfill");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Origin == FiringOrigin.Backfill),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Markup.Should().Contain("Origin: Backfill",
            "the summary names the origin the listing is narrowed to");
    }

    [Test]
    public void AnOriginNobodyRecognisesListsEveryOriginAgain()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        context.Navigate("/quartz/history?origin=sideways");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Origin == null),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.FindAll("[data-testid=history-filter-summary]").Should().BeEmpty(
            "an origin nobody recognises is dropped, as an unknown outcome is, rather than emptying the page");
    }

    [Test]
    public void ChangingTheOriginFilterNarrowsTheListingAndTheLink()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-origin-filter").Change("manual");

        context.CurrentUri.Should().EndWith("/quartz/history?origin=manual",
            "the origin applies on change, as the node and outcome filters do, and is a query parameter so a narrowed listing is a link");
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Origin == FiringOrigin.Manual),
                A<CancellationToken>._))
            .MustHaveHappened());
        page.WaitForAssertion(() => page.Markup.Should().Contain("Origin: Manual", "the summary names the origin it narrowed to"));
    }

    [Test]
    public void TheExceptionTypeFilterAsksForTheTypeTheUrlNames()
    {
        GivenHistory(Entry(100, succeeded: false, exceptionMessage: "the upstream system is down") with
        {
            ExceptionType = "System.InvalidOperationException"
        });

        context.Navigate("/quartz/history?exceptionType=System.InvalidOperationException");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.ExceptionType == "System.InvalidOperationException"),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Find("#history-exception-type-filter").GetAttribute("value").Should().Be("System.InvalidOperationException",
            "the input shows the filter the link applied, so it can be edited or cleared");
        page.Markup.Should().Contain("Exception type: System.InvalidOperationException",
            "the summary names the exception type the listing is narrowed to");
    }

    [Test]
    public void ATypedExceptionTypeIsAppliedWithApplyFilters()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-exception-type-filter").Change("System.TimeoutException");

        context.CurrentUri.Should().NotContain("exceptionType", "a typed filter waits for Apply, as the job and trigger filters do");

        page.Find(".qz-filter-apply").Click();

        context.CurrentUri.Should().EndWith("/quartz/history?exceptionType=System.TimeoutException");
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.ExceptionType == "System.TimeoutException"),
                A<CancellationToken>._))
            .MustHaveHappened());
    }

    /// <summary>
    /// Everything but the text fields applies at once, by changing the address, which hands the page its filters again:
    /// text still waiting for Apply is not part of that address, and stays in its field.
    /// </summary>
    [TestCaseSource(nameof(ChangesThatApplyAtOnce))]
    public void TypedTextWaitingForApplyStaysWhenSomethingElseChangesTheAddress(
        Action<IRenderedComponent<History>> change,
        Func<DashboardHistoryQuery, bool> asksForTheChange)
    {
        GivenHistory(60, Entry(100, node: "node-b"));
        context.Navigate("/quartz/history?job=night");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-job-filter").Change("nightly");
        page.Find("#history-trigger-filter").Change("cron");
        page.Find("#history-exception-type-filter").Change("System.TimeoutException");

        change(page);

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => asksForTheChange(query) && query.JobFilter == "night" && query.TriggerFilter == ""),
                A<CancellationToken>._))
            .MustHaveHappened());
        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["nightly", "cron", "System.TimeoutException"],
            "the change applied what it names and nothing else, so what is typed is still there to apply"));
    }

    private static IEnumerable<TestCaseData> ChangesThatApplyAtOnce()
    {
        yield return Change("a result", page => page.Find("#history-result-succeeded").Change(true), query => query.Results is { Count: 1 } results && results.Contains(JobRunResult.Succeeded));
        yield return Change("a node", page => page.Find("#history-node-filter").Change("node-b"), query => query.SchedulerInstanceId == "node-b");
        yield return Change("the window", page => page.Find("#history-window-filter").Change("24h"), query => query.FiredFrom is not null);
        yield return Change("the page", page => page.Find(".qz-pagination-controls button:last-child").Click(), query => query.Skip == 25);

        static TestCaseData Change(string name, Action<IRenderedComponent<History>> change, Func<DashboardHistoryQuery, bool> asksForTheChange)
        {
            return new TestCaseData(change, asksForTheChange).SetArgDisplayNames(name);
        }
    }

    [Test]
    public void AnAddressWithAnotherValueReplacesTheTypedTextOfThatFieldOnly()
    {
        GivenHistory(Entry(100));
        context.Navigate("/quartz/history?job=night&exceptionType=System.TimeoutException");

        IRenderedComponent<History> page = context.Render<History>();
        TextFilters(page).Should().Equal(["night", "", "System.TimeoutException"], "a link fills the fields it names");

        page.Find("#history-job-filter").Change("nightly");
        page.Find("#history-trigger-filter").Change("cron");
        context.Navigate("/quartz/history?job=reports");

        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["reports", "cron", ""],
            "the job and the exception type have another applied value, so their fields show it, and the trigger's applied value is as it was"));
    }

    [Test]
    public void ClearEmptiesTheTextFieldsAppliedOrOnlyTyped()
    {
        GivenHistory(Entry(100));
        context.Navigate("/quartz/history?job=night");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-trigger-filter").Change("cron");
        page.Find(".qz-filter-clear").Click();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history"));
        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["", "", ""], "Clear drops what is typed with what is applied"));
    }

    /// <summary>
    /// The browser is still on the address without a filter, so Clear took itself for done, and the filter's own address
    /// then applied it.
    /// </summary>
    [Test]
    public async Task ClearBeforeTheAddressOfTheFilterComesBackStaysCleared()
    {
        context.Dispose();
        context = DashboardComponentContext.OnALateBrowser("/quartz/history", out LateNavigationManager browser);
        GivenHistory(Entry(100));
        IRenderedComponent<History> page = context.Render<History>();

        page.Find("#history-job-filter").Change("nightly");
        page.Find(".qz-filter-apply").Click();
        page.Find(".qz-filter-clear").Click();
        browser.Navigations.Should().HaveCount(2);

        await page.InvokeAsync(browser.Answer);
        await page.InvokeAsync(browser.Answer);

        browser.Uri.Should().EndWith("/quartz/history");
        page.WaitForAssertion(() => TextFilters(page).Should().Equal(["", "", ""]));
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>.That.Matches(query => query.JobFilter == "nightly"), A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The second choice is made while the address of the first is under way, and adds to it: the address, the boxes and
    /// the runs have both.
    /// </summary>
    [Test]
    public async Task ASecondChoiceBeforeTheAddressOfTheFirstComesBackKeepsTheFirst()
    {
        context.Dispose();
        context = DashboardComponentContext.OnALateBrowser("/quartz/history", out LateNavigationManager browser);
        GivenHistory(Run(JobRunResult.Failed));
        IRenderedComponent<History> page = context.Render<History>();

        page.Find("#history-result-failed").Change(true);
        page.Find("#history-result-cancelled").Change(true);
        page.Find("#history-job-filter").Change("nightly");
        page.Find(".qz-filter-apply").Click();
        browser.Navigations.Should().HaveCount(3);
        while (await page.InvokeAsync(browser.Answer))
        {
        }

        browser.Uri.Should().Contain("job=nightly").And.Contain("failed").And.Contain("cancelled");
        page.WaitForAssertion(() =>
        {
            page.Find("#history-result-failed").HasAttribute("checked").Should().BeTrue();
            page.Find("#history-result-cancelled").HasAttribute("checked").Should().BeTrue();
        });
        DashboardHistoryQuery last = Fake.GetCalls(context.Api)
            .Last(call => call.Method.Name == nameof(IQuartzApiClient.QueryExecutions))
            .GetArgument<DashboardHistoryQuery>(0)!;
        last.JobFilter.Should().Be("nightly");
        last.Results.Should().BeEquivalentTo([JobRunResult.Failed, JobRunResult.Cancelled]);
    }

    /// <summary>What the job, the trigger and the exception type fields hold, in that order.</summary>
    private static List<string> TextFilters(IRenderedComponent<History> page)
    {
        return [Text("#history-job-filter"), Text("#history-trigger-filter"), Text("#history-exception-type-filter")];

        string Text(string field) => page.Find(field).GetAttribute("value") ?? string.Empty;
    }

    [Test]
    public void TheResultFilterAsksForTheResultsTheUrlNames()
    {
        GivenHistory(Run(JobRunResult.Failed));

        context.Navigate("/quartz/history?result=failed,CANCELLED,sideways");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query =>
                    query.Results != null && query.Results.SequenceEqual(new[] { JobRunResult.Failed, JobRunResult.Cancelled })),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Find("#history-result-failed").HasAttribute("checked").Should().BeTrue();
        page.Find("#history-result-succeeded").HasAttribute("checked").Should().BeFalse();
        page.Markup.Should().Contain("Results: Failed, Cancelled",
            "a result nobody recognises is dropped, as an unknown outcome is, rather than emptying the page");
    }

    [Test]
    public void TickingAResultPutsItInTheUrlSoTheViewCanBeShared()
    {
        GivenHistory(Run(JobRunResult.Skipped));

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-result-skipped").Change(true);

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?result=skipped",
            "the filters are query parameters so a narrowed listing is a link someone can send"));
    }

    [Test]
    public void TheResultsAreWrittenInTheOrderThePageOffersThem()
    {
        GivenHistory(Run(JobRunResult.Failed));
        context.Navigate("/quartz/history?result=failed");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-result-skipped").Change(true);

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?result=skipped,failed",
            "one set has one spelling, whatever order it was ticked in, so two links to the same view are the same link"));
    }

    [Test]
    public void UntickingTheLastResultListsEveryResultAgain()
    {
        GivenHistory(Run(JobRunResult.Failed));
        context.Navigate("/quartz/history?result=failed");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("#history-result-failed").Change(false);

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history",
            "no box ticked is every result, and not a page that matches nothing"));
    }

    [Test]
    public void TheExactJobFilterAsksForOneJobAndItsMisfires()
    {
        GivenHistory(Run(JobRunResult.Succeeded));

        context.Navigate("/quartz/history?jobGroup=billing&jobName=release-stale");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Job == new JobKeyDto("billing", "release-stale")),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryMisfires(
                A<DashboardMisfireQuery>.That.Matches(query => query.Job == new JobKeyDto("billing", "release-stale")),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Find("[data-testid=history-exact-job]").TextContent.Should().Contain("billing.release-stale");
        page.Markup.Should().Contain("Job: billing.release-stale only");
    }

    [Test]
    public void TheExactJobFilterIsClearedFromTheUrl()
    {
        GivenHistory(Run(JobRunResult.Succeeded));
        context.Navigate("/quartz/history?outcome=failed&jobGroup=billing&jobName=release-stale");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-exact-job-clear]").Click();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?outcome=failed",
            "clearing the job keeps every other filter the reader chose"));
    }

    [Test]
    public void TheExactTriggerFilterAsksForOneTriggerItsMisfiresAndItsRuns()
    {
        GivenHistory(Run(JobRunResult.Succeeded));
        TriggerKeyDto trigger = new("nightly", "at-midnight");

        context.Navigate("/quartz/history?triggerGroup=nightly&triggerName=at-midnight");

        IRenderedComponent<History> page = context.Render<History>();

        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Trigger == trigger && query.TriggerFilter == "" && query.IncludeBackfills),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryMisfires(
                A<DashboardMisfireQuery>.That.Matches(query => query.Trigger == trigger && query.IncludeBackfills),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.Trigger == new TriggerKey("at-midnight", "nightly") && query.IncludeBackfills),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Find("[data-testid=history-exact-trigger]").TextContent.Should().Contain("nightly.at-midnight");
        page.Find("[data-testid=history-exact-trigger-label]").TextContent.Should().Be("This trigger and its backfills",
            "a backfill runs each slot under a trigger of its own, and the view says it lists them");
        page.Markup.Should().Contain("Trigger: nightly.at-midnight and its backfills");
        page.FindAll("[data-testid=history-backfills-refused]").Should().BeEmpty();
    }

    [Test]
    public void TheExactTriggerViewListsTheSlotsBackfilledForTheTrigger()
    {
        IDashboardHistoryStore store = TestData.Dashboard.HistoryStore();
        DateTimeOffset firedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        DashboardHistoryEntry own = TestData.Dashboard.HistoryEntry(TimeSpan.FromSeconds(1)) with
        {
            TriggerGroup = "nightly",
            TriggerName = "at-midnight",
            FiredAtUtc = firedAt,
            Origin = FiringOrigin.Schedule
        };
        store.AddExecution(own).AsTask().GetAwaiter().GetResult();
        store.AddExecution(own with
        {
            TriggerGroup = "backfill:nightly",
            TriggerName = "at-midnight@2026-09-01T00:00:00Z",
            FiredAtUtc = firedAt.AddMinutes(1),
            Origin = FiringOrigin.Backfill
        }).AsTask().GetAwaiter().GetResult();
        store.AddExecution(own with { TriggerName = "at-midnight-2", FiredAtUtc = firedAt.AddMinutes(2) }).AsTask().GetAwaiter().GetResult();

        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .ReturnsLazily((DashboardHistoryQuery query, CancellationToken cancellationToken) => store.QueryExecutions(query, cancellationToken));

        context.Navigate("/quartz/history?triggerGroup=nightly&triggerName=at-midnight");
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=history-trigger] .qz-history-key").Select(key => key.GetAttribute("title")).Should().Equal(
            ["backfill:nightly.at-midnight@2026-09-01T00:00:00Z", "nightly.at-midnight"],
            "the slot a backfill ran for the trigger is listed with it, and at-midnight-2 is not"));
        page.FindAll("[data-testid=history-backfill]").Should().ContainSingle("the slot's row carries its Backfill badge");
    }

    [Test]
    public void ASourceThatCannotListBackfillsIsReadForTheTriggerAloneAndSaysSo()
    {
        static bool AsksForBackfills(FakeItEasy.Core.ICompletedFakeObjectCall call) =>
            call.Method.Name == nameof(IQuartzApiClient.QueryExecutions) && call.Arguments.Get<DashboardHistoryQuery>(0)!.IncludeBackfills;

        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>.That.Matches(query => query.IncludeBackfills), A<CancellationToken>._))
            .Throws(new Quartz.HttpApiContract.OlderHostException(
                "The scheduler 'QuartzScheduler' is reached over HTTP and its host runs Quartz 4.8.0, whose history routes ignore includeBackfills.",
                new Version(4, 8, 0),
                new Version(4, 9)));
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>.That.Matches(query => !query.IncludeBackfills), A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>([Run(JobRunResult.Succeeded)], 1));

        context.Navigate("/quartz/history?triggerGroup=nightly&triggerName=at-midnight");
        IRenderedComponent<History> page = context.Render<History>();

        page.FindAll("[data-testid=history-filter-unsupported]").Should().BeEmpty(
            "a host older than 4.9 still answers the trigger alone, as it did before, rather than leave the page empty");
        page.FindAll("[data-testid=history-trigger]").Should().ContainSingle();
        page.Find("[data-testid=history-exact-trigger-label]").TextContent.Should().Be("This trigger only");
        page.Find("[data-testid=history-backfills-refused]").GetAttribute("title").Should().Contain("4.8.0", "the source's own words say why");
        page.Markup.Should().Contain("Trigger: nightly.at-midnight only");
        A.CallTo(() => context.Api.QueryMisfires(A<DashboardMisfireQuery>.That.Matches(query => query.IncludeBackfills), A<CancellationToken>._))
            .MustNotHaveHappened();

        Fake.GetCalls(context.Api).Count(AsksForBackfills).Should().Be(1);
        int reads = HistoryReads();

        context.Clock.Advance(TimeSpan.FromSeconds(1));
        page.WaitForAssertion(() => HistoryReads().Should().Be(reads + 1, "the refresh reads again"));
        Fake.GetCalls(context.Api).Count(AsksForBackfills).Should().Be(1,
            "and does not ask a source that refused again, which would ask a host its version every second");
    }

    /// <summary>
    /// A source that cannot answer the read at all, a 4.9 host whose store keeps no history, is not a host too old for
    /// the backfills: the page says what the source said, as it does for any filter, and blames no version.
    /// </summary>
    [Test]
    public void ASourceThatKeepsNoHistoryIsNotTakenForAHostTooOldForBackfills()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("The scheduler 'QuartzScheduler' is reached over HTTP and its host keeps no history it can read."));

        context.Navigate("/quartz/history?triggerGroup=nightly&triggerName=at-midnight");
        IRenderedComponent<History> page = context.Render<History>();

        page.Find("[data-testid=history-filter-unsupported]").TextContent.Should().Contain("keeps no history",
            "the store's own words, as before");
        page.FindAll("[data-testid=history-backfills-refused]").Should().BeEmpty("nothing about the host's version was said");
        page.Find("[data-testid=history-exact-trigger-label]").TextContent.Should().Be("This trigger and its backfills");
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>.That.Matches(query => !query.IncludeBackfills), A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The Origin filter narrows the trigger and its backfills to one of the two, and the label and the summary say
    /// which is listed rather than promising backfills that are filtered out.
    /// </summary>
    [TestCase("schedule", "This trigger only", "Trigger: nightly.at-midnight only")]
    [TestCase("manual", "This trigger only", "Trigger: nightly.at-midnight only")]
    [TestCase("backfill", "Its backfills", "Trigger: nightly.at-midnight, its backfills only")]
    [TestCase("", "This trigger and its backfills", "Trigger: nightly.at-midnight and its backfills")]
    public void TheExactTriggerLabelSaysWhatTheOriginFilterLeaves(string origin, string label, string summary)
    {
        GivenHistory(Run(JobRunResult.Succeeded));
        context.Navigate("/quartz/history?triggerGroup=nightly&triggerName=at-midnight" + (origin.Length > 0 ? "&origin=" + origin : ""));

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("[data-testid=history-exact-trigger-label]").TextContent.Should().Be(label);
        page.Markup.Should().Contain(summary);
        page.Find("[data-testid=history-exact-trigger-label]").GetAttribute("title").Should().Contain(
            "A row written before 4.9 carries no origin", "the tooltip says what either Origin choice hides");
    }

    [Test]
    public void TheExactTriggerFilterIsClearedFromTheUrl()
    {
        GivenHistory(Run(JobRunResult.Succeeded));
        context.Navigate("/quartz/history?outcome=failed&triggerGroup=nightly&triggerName=at-midnight");

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-exact-trigger-clear]").Click();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?outcome=failed",
            "clearing the trigger keeps every other filter the reader chose"));
    }

    [Test]
    public void AVetoIsToldApartFromAMisfireAndAnOverlap()
    {
        GivenHistory(Entry(100));
        GivenMisfires(
            TestData.Dashboard.MisfireEntry("vetoed") with { Reason = MisfireReason.Vetoed },
            TestData.Dashboard.MisfireEntry("skipped") with { Reason = MisfireReason.Overlap },
            TestData.Dashboard.MisfireEntry("missed"));

        IRenderedComponent<History> page = context.Render<History>();

        page.TextOfAll(".qz-misfire-reason").Should().Equal(["Vetoed", "Overlap", "Misfire"],
            "a listener that refused a firing is a decision someone wrote, not a scheduler that fell behind");
        A.CallTo(() => context.Api.QueryMisfires(
                A<DashboardMisfireQuery>.That.Matches(query => query.Reasons == null),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>
    /// A scheduler in another process whose host is older than 4.4 serves its history but not the 4.4
    /// filters, and the page says that rather than that it serves no history.
    /// </summary>
    [Test]
    public void ATargetThatCannotFilterSaysSoRatherThanThatItHasNoHistory()
    {
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.Results != null),
                A<CancellationToken>._))
            .Throws(new NotSupportedException("its host runs Quartz 4.3.0.0, whose history routes ignore the result filter"));

        context.Navigate("/quartz/history?result=failed");

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("[data-testid=history-filter-unsupported]").TextContent.Should().Contain("4.3.0.0");
        page.FindAll("[data-testid=history-unavailable]").Should().BeEmpty(
            "the target serves history; what it cannot do is filter it, and clearing the filter shows it");
        page.Find("#history-result-failed").Should().NotBeNull("the filter stays there to be cleared");
    }

    private static DashboardHistoryEntry Run(JobRunResult result)
    {
        return Entry(100, succeeded: result is JobRunResult.Succeeded or JobRunResult.Skipped) with { Result = result };
    }

    private static DashboardHistoryEntry Entry(
        int durationMilliseconds,
        bool succeeded = true,
        string? exceptionMessage = null,
        string node = TestData.SchedulerInstanceId)
    {
        return TestData.Dashboard.HistoryEntry(
            TimeSpan.FromMilliseconds(durationMilliseconds),
            succeeded,
            exceptionMessage: exceptionMessage,
            schedulerInstanceId: node);
    }

    /// <summary>One failed attempt at an occurrence, which may or may not have another coming.</summary>
    private static DashboardHistoryEntry Failed(int retryAttempt, bool retryScheduled)
    {
        return Entry(100, succeeded: false, exceptionMessage: "the upstream system is down") with
        {
            RetryAttempt = retryAttempt,
            RetryScheduled = retryScheduled
        };
    }

    private void GivenHistory(params DashboardHistoryEntry[] entries)
    {
        GivenHistory(entries.Length, entries);
    }

    /// <summary>How many times the page has asked for a page of executions.</summary>
    private int HistoryReads()
    {
        return Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.QueryExecutions));
    }

    /// <summary>
    /// The reference the page's <see cref="AutoRefresh" /> handed the script, which the browser calls when the
    /// tab is hidden or shown.
    /// </summary>
    private DotNetObjectReference<AutoRefresh> VisibilityHook()
    {
        JSRuntimeInvocation observe = context.JSInterop.Invocations["quartzDashboardVisibility.observe"]
            .Should().ContainSingle("the page has one timer, and it asks to be told about the tab once").Subject;
        return observe.Arguments[0].Should().BeOfType<DotNetObjectReference<AutoRefresh>>().Subject;
    }

    /// <summary>
    /// The data source refuses a trigger that carries job data, as the dashboard's own client does for a
    /// visitor below Administer: what an operator who pressed Run again on a run with input met before the
    /// page knew to decline.
    /// </summary>
    private void GivenTheClientRefusesJobDataBelowAdminister()
    {
        A.CallTo(() => context.Api.TriggerJob(
                A<string>._,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.Count > 0),
                A<CancellationToken>._))
            .Throws(new OperationRefusedException("TriggerJob with job data", TestData.SchedulerName, SchedulerAccess.Administer));
    }

    private void GivenHistory(int totalCount, params DashboardHistoryEntry[] entries)
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>(entries, totalCount));
    }

    /// <remarks>
    /// Left unstubbed the misfire feed answers the empty page <see cref="DashboardComponentContext" />
    /// sets up, so a test that says nothing about misfires renders the section with nothing in it and
    /// the tests above are unaffected by one.
    /// </remarks>
    private void GivenMisfires(params DashboardMisfireEntry[] entries)
    {
        A.CallTo(() => context.Api.QueryMisfires(A<DashboardMisfireQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardMisfireEntry>(entries));
    }

    /// <summary>
    /// An empty listing says so once, in its empty state: the row count over it said "Showing 0 row(s)" as well.
    /// </summary>
    [Test]
    public void AnEmptyListingSaysSoOnce()
    {
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find(".qz-empty-state-title").TextContent.Should().Be("No runs yet"));
        page.FindAll("[data-testid=history-page-summary]").Should().BeEmpty("the empty state already says there are none");
    }

    /// <summary>
    /// The misfires' table scrolls inside its own box when it is wider than the page, as every wide table does: outside
    /// one, at 768 px, it took the whole content panel sideways.
    /// </summary>
    [Test]
    public void TheMisfiresTableScrollsInItsOwnBox()
    {
        GivenHistory(Entry(100));
        GivenMisfires(TestData.Dashboard.MisfireEntry("nightly"));

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("#misfires .qz-table-scroll > table.qz-table").Should().NotBeNull());
    }
}
