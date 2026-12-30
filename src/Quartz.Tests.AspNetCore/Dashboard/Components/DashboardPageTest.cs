using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

using DashboardPage = Quartz.Dashboard.Components.Pages.Dashboard;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The overview page: its controls, the tiles, and what read-only mode takes away.
/// </summary>
public class DashboardPageTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
        GivenCounts(jobs: 0, triggers: 0, errorTriggers: 0, executing: 0);
        GivenNodes(Node(TestData.SchedulerInstanceId, ClusterNodeState.Alive));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>
    /// The page is named Overview, the name the documentation gives it, in its heading as in the tab and the menu, and
    /// the scheduler's controls are its first row (#4506).
    /// </summary>
    /// <remarks>
    /// It was headed "Quartz Dashboard", which said nothing inside the dashboard, and then a row "Scheduler status" that
    /// repeated the header's status: about 100 px before the first control.
    /// </remarks>
    [Test]
    public void TheOverviewIsNamedForWhatItIsAndOpensOnItsControls()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.WaitForAssertion(() => page.HasButton("Pause all").Should().BeTrue());
        page.Find("h1").TextContent.Should().Be("Overview");
        page.TextOfAll("h2").Should().NotContain("Scheduler status");
        page.FindAll(".qz-state-dot.qz-state-running").Should().BeEmpty("the header shows the scheduler's status, and the page does not repeat it");

        IElement controls = page.Find(".qz-scheduler-controls");
        controls.GetAttribute("role").Should().Be("group");
        controls.GetAttribute("aria-label").Should().Be("Scheduler controls");
        page.Find("[data-testid=page-header]").NextElementSibling!.ClassList.Should().Contain("qz-scheduler-controls",
            "the controls are the page's first row");
    }

    [Test]
    public void TheTilesShowTheTotalsRatherThanTheItemsOnAPage()
    {
        GivenCounts(jobs: 137, triggers: 250, errorTriggers: 3, executing: 2);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Total Jobs").Should().Be("137");
        page.StatCardValue("Total Triggers").Should().Be("250");
        page.StatCardValue("Currently Executing").Should().Be("2");
        page.StatCardValue("Error Triggers").Should().Be("3");

        A.CallTo(() => context.Api.QueryJobs(
                TestData.SchedulerName,
                A<DashboardJobQuery>.That.Matches(query => query.Take == 0),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>
    /// A failed read of what is executing, which the page repeats every second, keeps the page and marks it
    /// stale beside the time it was read; the next read that answers clears the mark.
    /// </summary>
    /// <remarks>
    /// One failed read used to replace the whole overview with the error until Retry was pressed: a dropped
    /// read out of sixty a minute took every figure on the page with it.
    /// </remarks>
    [Test]
    public void AFailedRefreshKeepsTheOverviewAndMarksItStale()
    {
        GivenCounts(jobs: 137, triggers: 250, errorTriggers: 3, executing: 2);
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("137"));

        // The once-a-second count, and nothing else: the execution-groups panel reads firings of its own.
        A.CallTo(() => context.Api.QueryFireInstances(
                A<string>._,
                A<DashboardFireInstanceQuery>.That.Matches(query => query.Take == 0),
                A<CancellationToken>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll(".qz-error-alert").Should().BeEmpty("one failed refresh is not a page that failed to load");
            page.StatCardValue("Total Jobs").Should().Be("137", "what the page read is still true enough to show");
            page.StatCardValue("Currently Executing").Should().Be("2", "the last count read stays until another is");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the store is not answering");
        });

        GivenCounts(jobs: 137, triggers: 250, errorTriggers: 3, executing: 1);
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=stale-marker]").Should().BeEmpty("the next refresh that answers clears the mark");
            page.StatCardValue("Currently Executing").Should().Be("1");
        });
    }

    /// <summary>
    /// The executing count is read again every second and the other tiles every five, and a status that changed
    /// has the header read its own again.
    /// </summary>
    /// <remarks>
    /// Only the executing count was read again, so a trigger put in error, or the scheduler put in standby from
    /// elsewhere, stayed as it was until the page was loaded again. The other tiles are a dozen counting reads,
    /// one of them the history store's misfires, which is why they are not read every second.
    /// </remarks>
    [Test]
    public async Task TheExecutingCountIsReadEverySecondAndTheOtherTilesEveryFive()
    {
        GivenCounts(jobs: 137, triggers: 250, errorTriggers: 3, executing: 2);
        int headerReads = 0;
        context.SchedulerState.OnRefreshed += (_, _) => headerReads++;
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("137"));
        int tileReads = Reads(nameof(IQuartzApiClient.QueryJobs));

        GivenCounts(jobs: 140, triggers: 251, errorTriggers: 4, executing: 1);
        context.WithScheduler(status: SchedulerStatus.Standby);
        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() => page.StatCardValue("Currently Executing").Should().Be("1", "the executing count is read every second"));

        // A tick the clock made due is queued on the renderer before this, so it has run once this has.
        await page.InvokeAsync(() => { });
        Reads(nameof(IQuartzApiClient.QueryJobs)).Should().Be(tileReads, "the other tiles are not read every second");
        page.StatCardValue("Total Jobs").Should().Be("137");

        context.Clock.Advance(TimeSpan.FromSeconds(4));

        page.WaitForAssertion(() =>
        {
            page.StatCardValue("Total Jobs").Should().Be("140", "the other tiles are read every five seconds");
            page.StatCardValue("Error Triggers").Should().Be("4");
            page.Find("[data-testid=scheduler-start]").ClassList.Should().Contain("qz-button-primary",
                "the page read the status it puts Start first for");
            headerReads.Should().Be(1, "the header showed the status read before, and reads it again now the page has read another");
        });
    }

    /// <summary>
    /// The page reading the same routing again does not make the execution-groups panel read its own figures
    /// again: the panel reads on its own five seconds alone.
    /// </summary>
    /// <remarks>
    /// The panel reads again when it is handed new lists, and every read of the scheduler's details answers
    /// new ones: handed over as they came, the panel would read twice on every read of the page.
    /// </remarks>
    [Test]
    public async Task TheSameRoutingReadAgainDoesNotMakeThePanelReadAgain()
    {
        A.CallTo(() => context.Api.GetScheduler(TestData.SchedulerName, A<CancellationToken>._))
            .ReturnsLazily(() => TestData.Dashboard.SchedulerDetail() with { ServedExecutionGroups = ["reports"] });
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("0"));
        int panelReads = Reads(nameof(IQuartzApiClient.GetExecutionLimits));

        GivenCounts(jobs: 5, triggers: 0, errorTriggers: 0, executing: 0);
        context.Clock.Advance(TimeSpan.FromSeconds(5));
        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("5", "the page has read again"));

        // The panel's own tick came due with the page's: once this has run, so has it.
        await page.InvokeAsync(() => { });
        Reads(nameof(IQuartzApiClient.GetExecutionLimits)).Should().Be(panelReads + 1,
            "the panel reads on its own tick, and the routing read again is the routing it already read for");
    }

    /// <summary>
    /// Standing the scheduler down has the header read its status once.
    /// </summary>
    /// <remarks>
    /// The page's own read after the action saw the status change and had the header read it, and then the
    /// action told every page the scheduler had changed, which had the header read it a second time and the
    /// page read itself again.
    /// </remarks>
    [Test]
    public async Task StandingTheSchedulerDownHasTheHeaderReadItsStatusOnce()
    {
        SchedulerStatus status = SchedulerStatus.Running;
        A.CallTo(() => context.Api.GetScheduler(TestData.SchedulerName, A<CancellationToken>._))
            .ReturnsLazily(() => TestData.Dashboard.SchedulerDetail(status));
        A.CallTo(() => context.Api.Standby(TestData.SchedulerName, A<CancellationToken>._))
            .Invokes(() => status = SchedulerStatus.Standby);
        int headerReads = 0;
        context.SchedulerState.OnRefreshed += (_, _) => headerReads++;
        context.SchedulerState.OnSchedulerChanged += (_, _) => headerReads++;
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.Find("[data-testid=scheduler-start]").ClassList.Should().NotContain("qz-button-primary"));

        page.FindAll("button").First(button => button.TextContent.Trim() == "Standby").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=scheduler-start]").ClassList.Should().Contain("qz-button-primary",
            "the page read the scheduler on standby"));
        await page.InvokeAsync(() => { });
        headerReads.Should().Be(1, "one read of the status after the action is enough for the header");
    }

    /// <summary>
    /// The Nodes tile counts what the cluster has, and says how much of it is not answering.
    /// </summary>
    /// <remarks>
    /// A bare count is no news — a four-node cluster has four nodes on its best day and on its worst.
    /// What an operator glances for is the second number, so it is in the tile's value rather than a
    /// click away, and the tile turns red to earn the glance.
    /// </remarks>
    [Test]
    public void TheNodesTileNamesTheNodesThatAreNotAnswering()
    {
        GivenNodes(
            Node("node-a", ClusterNodeState.Alive),
            Node("node-b", ClusterNodeState.Overdue),
            Node("node-c", ClusterNodeState.Failed));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Nodes").Should().Be("3 (2 overdue/failed)");
        page.StatCardClasses("Nodes").Should().Contain("qz-stat-card-error",
            "a cluster with a node that stopped checking in is not an informational fact");
    }

    [Test]
    public void TheNodesTileIsACountAloneWhenEveryNodeIsAlive()
    {
        GivenNodes(Node("node-a", ClusterNodeState.Alive), Node("node-b", ClusterNodeState.Alive));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Nodes").Should().Be("2", "a healthy cluster has nothing to qualify");
        page.StatCardLinkHref("Nodes").Should().Be("quartz/cluster",
            "the tile is the way to the page that explains it");
    }

    /// <summary>
    /// A rolling upgrade that has not finished changes what the cluster does, so the tile says so and the
    /// Cluster page it links to says how (#4411).
    /// </summary>
    [Test]
    public void TheNodesTileSaysWhenTheLiveNodesRunDifferentVersions()
    {
        GivenNodes(
            Node("node-a", ClusterNodeState.Alive) with { QuartzVersion = "4.9.0" },
            Node("node-b", ClusterNodeState.Alive) with { QuartzVersion = "4.8.1" });

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Nodes").Should().Be("2, mixed versions");
        page.StatCardClasses("Nodes").Should().Contain("qz-stat-card-warning");
    }

    [Test]
    public void ReadOnlyModeHidesTheSchedulerControls()
    {
        context.Options.ReadOnly = true;

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.HasButton("Start").Should().BeFalse();
        page.HasButton("Standby").Should().BeFalse();
        page.HasButton("Pause all").Should().BeFalse();
        page.HasButton("Shutdown").Should().BeFalse();
        page.StatCardValue("Total Jobs").Should().Be("0", "a read-only dashboard still reports");
    }

    [Test]
    public void StandingTheSchedulerDownRecordsTheActionAndSaysSo()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Standby").Click();

        A.CallTo(() => context.Api.Standby(TestData.SchedulerName, A<CancellationToken>._)).MustHaveHappened();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be("Scheduler is in standby.");

        DashboardActionLogEntry entry = context.ActionLog.GetLatest(1).Should().ContainSingle().Which;
        entry.Action.Should().Be("StandbyScheduler");
        entry.NodeLocal.Should().BeTrue(
            "standing down acts on the node that answered, not on the scheduling data every node shares");
    }

    /// <summary>
    /// An action that failed is recorded as one, and is still marked node-local.
    /// </summary>
    /// <remarks>
    /// A shutdown that was refused is the entry an operator most wants afterwards: it says the attempt
    /// reached that one node and what it answered.
    /// </remarks>
    [Test]
    public void ASchedulerActionThatFailedIsRecordedWithItsReason()
    {
        A.CallTo(() => context.Api.Standby(A<string>._, A<CancellationToken>._))
            .Throws(new SchedulerException("the scheduler has been shut down"));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Standby").Click();

        DashboardActionLogEntry entry = context.ActionLog.GetLatest(1).Should().ContainSingle().Which;
        entry.Succeeded.Should().BeFalse();
        entry.Message.Should().Be("the scheduler has been shut down");
        entry.NodeLocal.Should().BeTrue();
    }

    [Test]
    public void ShuttingDownAsksFirst()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Shutdown").Click();
        A.CallTo(() => context.Api.Shutdown(A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
        page.Markup.Should().Contain("Running jobs may be interrupted",
            "shutting a scheduler down is not undone by clicking Start again");

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        A.CallTo(() => context.Api.Shutdown(TestData.SchedulerName, A<CancellationToken>._)).MustHaveHappened();
    }

    /// <summary>
    /// Each dialog is handed the control that opened it, which focus goes back to as it closes, and the heading, which
    /// focus goes to instead when a read has taken that control away by then: the page reads every five seconds, and a
    /// read that fails leaves no controls. Without the control, focus goes back to whatever had it as the dialog opened:
    /// after a click that moves no focus, as Safari's on a button, that is the page's heading or its body.
    /// </summary>
    [TestCase("Pause all")]
    [TestCase("Shutdown")]
    public void EachDialogIsHandedTheControlThatOpenedIt(string opener)
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.HasButton(opener).Should().BeTrue());
        string heading = page.Find("h1").ReferenceOf();
        string control = page.FindAll("button").Single(button => button.TextContent.Trim() == opener).ReferenceOf();

        page.FindAll("button").Single(button => button.TextContent.Trim() == opener).Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// The read an action starts keeps the page on screen until it answers, as the five-second read does: Pause all,
    /// which the reader pressed, stays where it was, and nothing else takes focus. Behind the spinner, on a store or a
    /// host that answers after a delay, the page and the button with it would leave the screen while the read is out,
    /// and focus would fall to the page's body as the page shrank.
    /// </summary>
    [Test]
    public void AnActionsReadKeepsThePageOnScreenUntilItAnswers()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.HasButton("Pause all").Should().BeTrue());
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Pause all").Click();
        TaskCompletionSource<SchedulerDetailDto> reread = new();
        A.CallTo(() => context.Api.GetScheduler(A<string>._, A<CancellationToken>._))
            .Returns(new ValueTask<SchedulerDetailDto>(reread.Task));
        int reads = Reads(nameof(IQuartzApiClient.GetScheduler));
        int focusedSoFar = context.Focused().Count;

        page.WaitForElement(".qz-pause-confirm").Click();

        page.WaitForAssertion(() => Reads(nameof(IQuartzApiClient.GetScheduler)).Should().BeGreaterThan(reads));
        page.FindAll(".qz-pause-dialog").Should().BeEmpty("the dialog closes as the read goes out");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.FindAll(".qz-stat-card").Should().NotBeEmpty("the figures stay until the new ones arrive");
        page.HasButton("Pause all").Should().BeTrue();
        context.Focused().Should().HaveCount(focusedSoFar, "focus stays on Pause all, which the dialog gave it back to");

        reread.SetResult(TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, TestData.SchedulerName, clustered: false, persistent: false));

        page.WaitForAssertion(() => page.HasButton("Pause all").Should().BeTrue());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    [Test]
    public void OnlyTheActiveSchedulersActionsAreListed()
    {
        context.ActionLog.Record(TestData.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
        context.ActionLog.Record("other", "PauseJob", "elsewhere.job-1", succeeded: true);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.Markup.Should().Contain("reports.job-1");
        page.Markup.Should().NotContain("elsewhere.job-1",
            "the log is process-wide, and an action taken against another scheduler is not this page's history");
    }

    /// <summary>
    /// Recent admin actions are the active scheduler's latest ten, however many actions another scheduler
    /// took since.
    /// </summary>
    /// <remarks>
    /// Taking the process-wide latest ten and then keeping the active scheduler's showed nothing once
    /// another scheduler had been busier.
    /// </remarks>
    [Test]
    public void RecentActionsFindTheActiveSchedulersActionsBehindABusierScheduler()
    {
        context.ActionLog.Record(TestData.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
        for (int index = 0; index < 10; index++)
        {
            context.ActionLog.Record("other", "PauseJob", "elsewhere.job-" + index, succeeded: true);
        }

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.Markup.Should().Contain("reports.job-1",
            "ten newer actions on another scheduler are not this scheduler's recent actions");
        page.Markup.Should().NotContain("elsewhere.job-");
    }

    /// <summary>
    /// With no admin action recorded, Recent admin actions says so as every empty listing does, an icon, a title and a
    /// line, in its compact form inside the section's card rather than a card in a card; it was a bare muted sentence.
    /// </summary>
    [Test]
    public void NoRecentActionIsACompactEmptyStateInsideItsSection()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        IElement empty = page.Find("[data-testid=recent-actions-empty]");
        empty.ClassList.Should().Contain(["qz-empty-state", "qz-empty-state-compact"]);
        empty.QuerySelector(".qz-empty-state-title")!.TextContent.Should().Be("No actions yet");
        empty.Closest(".qz-section")!.QuerySelector("h2")!.TextContent.Should().Be("Recent admin actions");
        page.Markup.Should().NotContain("No actions recorded yet.");

        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());
        css.Should().MatchRegex(@"\.qz-empty-state\.qz-empty-state-compact \{[^}]*background-color: transparent;[^}]*border: none;",
            "the section is its card");
    }

    /// <summary>
    /// Recent admin actions are this process's, and the section says so, naming it and leading to the Action Log, which
    /// says what it keeps (#4506).
    /// </summary>
    [Test]
    public void RecentActionsSayTheyAreThisProcesss()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        IElement scope = page.Find("[data-testid=recent-actions-scope]");
        System.Text.RegularExpressions.Regex.Replace(scope.TextContent, @"\s+", " ").Trim().Should().Be(
            "This process only (" + Environment.MachineName + "): each instance keeps its own Action Log.");
        scope.QuerySelector("a")!.GetAttribute("href").Should().Be("quartz/actions");
        scope.Closest(".qz-section")!.QuerySelector("h2")!.TextContent.Should().Be("Recent admin actions");
    }

    [Test]
    public void WithNoSchedulerSelectedThePageShowsZerosRatherThanFailing()
    {
        context.SchedulerState.ActiveSchedulerName = null;

        IRenderedComponent<DashboardPage> page = RenderInTheDashboardsRouter();

        page.StatCardValue("Total Jobs").Should().Be("0");
    }

    /// <summary>
    /// The page as the dashboard's own router draws it, at once. In an application's router, which a page rendered by
    /// itself stands for, a scheduler is selected first.
    /// </summary>
    private IRenderedComponent<DashboardPage> RenderInTheDashboardsRouter()
    {
        return context.Render<DashboardPage>(static parameters => parameters.AddCascadingValue(new Routes()));
    }

    /// <summary>
    /// The page an operator lands on when the scheduler they picked is a registration nothing has built.
    /// </summary>
    /// <remarks>
    /// The listing carries such a registration now, so it can be the active scheduler — after shutting
    /// the only one down, or by following it from the Schedulers page. Every read this page makes would
    /// answer "no such scheduler", which reads as a fault rather than as the state the listing already
    /// reported.
    /// </remarks>
    [Test]
    public void ASchedulerNothingHasBuiltSaysSoRatherThanReportingAFault()
    {
        context.SchedulerState.AvailableSchedulers = new List<SchedulerHeaderDto>
        {
            TestData.Dashboard.RegisteredSchedulerHeader("acme")
        };
        context.SchedulerState.ActiveSchedulerName = "acme";

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.Markup.Should().Contain("registered but has not been created");
        page.MainContent().ClassList.Should().Contain("qz-empty-state", "what stands in for the overview is its main content");
        page.FindAll(".qz-stat-card").Should().BeEmpty("there is nothing to count");
        A.CallTo(() => context.Api.GetScheduler("acme", A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// The histogram breaks the triggers down by state, each count its own <c>Take = 0</c> query.
    /// </summary>
    /// <remarks>
    /// Four numbers used to be all the overview had, and none of them said how many triggers were
    /// paused, blocked or finished — the three answers to "why is nothing running" that the page was
    /// most often opened for.
    /// </remarks>
    [Test]
    public void TheHistogramCountsTheTriggersInEachState()
    {
        GivenTriggerStates(
            (TriggerState.Normal, 40),
            (TriggerState.Paused, 7),
            (TriggerState.Blocked, 2),
            (TriggerState.Error, 3),
            (TriggerState.Complete, 11));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        HistogramCounts(page).Should().Equal(["40", "7", "2", "3", "11"]);
        page.StatCardValue("Error Triggers").Should().Be("3",
            "the tile and the histogram row are the same count read once, so they cannot disagree");

        foreach (TriggerState state in new[] { TriggerState.Normal, TriggerState.Paused, TriggerState.Blocked, TriggerState.Error, TriggerState.Complete })
        {
            A.CallTo(() => context.Api.QueryTriggers(
                    TestData.SchedulerName,
                    A<DashboardTriggerQuery>.That.Matches(query => query.Take == 0 && query.State == state),
                    A<CancellationToken>._))
                .MustHaveHappened();
        }
    }

    [Test]
    public void EachHistogramCountLinksToTheTriggersBehindIt()
    {
        GivenTriggerStates((TriggerState.Paused, 7));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.TextOfAll("a").Should().NotBeEmpty();
        page.FindAll("tbody a").Select(link => link.GetAttribute("href")).Should().Contain(
            "quartz/triggers?state=Paused",
            "a count nobody can follow is a count nobody can act on");
    }

    /// <summary>
    /// Pausing a trigger group and pausing a job group are different acts with the same consequence, and
    /// the tile reports both.
    /// </summary>
    [Test]
    public void ThePausedGroupsTileCountsBothKindsOfGroup()
    {
        GivenPausedGroups(triggerGroups: 2, jobGroups: 1);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Paused Groups").Should().Be("2 trigger, 1 job");
        page.FindAll(".qz-stat-card-warning").Should().NotBeEmpty(
            "a paused group is why work is not being done, which is not an informational fact");

        A.CallTo(() => context.Api.QueryTriggerGroups(
                TestData.SchedulerName,
                A<DashboardGroupQuery>.That.Matches(query => query.Take == 0 && query.Paused == true),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryJobGroups(
                TestData.SchedulerName,
                A<DashboardGroupQuery>.That.Matches(query => query.Take == 0 && query.Paused == true),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void NoPausedGroupsIsAnInformationalTileRatherThanAWarning()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Paused Groups").Should().Be("0 trigger, 0 job");
        page.FindAll(".qz-stat-card-warning").Should().BeEmpty();
    }

    /// <summary>
    /// The misfire tile counts over the history store's own retention window, and says which window
    /// that is.
    /// </summary>
    /// <remarks>
    /// A fixed "last 24 h" would overstate a store configured to remember an hour: the count could never
    /// exceed what is retained, so the label would be promising a day it had already forgotten.
    /// </remarks>
    [Test]
    public void TheMisfireTileCountsOverTheWindowTheHistoryStoreKeeps()
    {
        A.CallTo(() => context.Api.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._)).Returns(4);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Misfires (last 24 h)").Should().Be("4");
        page.FindAll(".qz-stat-card-warning").Should().NotBeEmpty(
            "a scheduler that has missed four firings is not an informational fact");
    }

    [Test]
    public void TheMisfireTileNamesTheRetentionWindowItWasConfiguredWith()
    {
        context.HistoryOptions.Retention = TimeSpan.FromMinutes(30);
        A.CallTo(() => context.Api.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._)).Returns(0);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Misfires (last 30 min)").Should().Be("0");
    }

    /// <summary>
    /// The window is the history's, not the dashboard's: a history sized by <c>AddQuartzExecutionHistory</c> alone
    /// names its own, and a misfire retention of its own wins over the general one, as it does in the store.
    /// </summary>
    [Test]
    public void TheMisfireTileCountsOverTheHistorysMisfireWindow()
    {
        context.HistoryOptions.Retention = TimeSpan.FromDays(7);
        context.HistoryOptions.MisfireRetention = TimeSpan.FromHours(2);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Misfires (last 2 h)").Should().Be("0");
        A.CallTo(() => context.Api.CountMisfires(
                A<string>._,
                A<DateTimeOffset>.That.Matches(since => since >= before - TimeSpan.FromHours(2) && since < before - TimeSpan.FromHours(1)),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>
    /// Nothing has been counted until a scheduler answers, which is not the same as having counted and
    /// found none.
    /// </summary>
    [Test]
    public void ATileOverNoSchedulerSaysSoRatherThanReportingZero()
    {
        context.SchedulerState.ActiveSchedulerName = null;

        IRenderedComponent<DashboardPage> page = RenderInTheDashboardsRouter();

        page.StatCardValue("Misfires (last 24 h)").Should().Be("—",
            "a dashboard that says '0 misfires' when it never counted is worse than one that says "
            + "nothing");
    }

    /// <summary>
    /// A scheduler whose history is kept somewhere this dashboard cannot read leaves the tile at its
    /// dash rather than reporting zero misfires.
    /// </summary>
    /// <remarks>
    /// A scheduler in another process whose Quartz HTTP API predates the history routes answers
    /// <see cref="NotSupportedException" />. "0" would be a number nobody gave, and an operator would
    /// read it as "nothing is wrong".
    /// </remarks>
    [Test]
    public void ATileOverATargetThatServesNoHistorySaysSoRatherThanReportingZero()
    {
        A.CallTo(() => context.Api.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("the target does not serve history"));

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardValue("Misfires (last 24 h)").Should().Be("—");
        page.Markup.Should().NotContain("qz-alert-error",
            "the rest of the overview is answerable, so one tile that is not must not take the page down with it");
    }

    /// <summary>
    /// The misfire tile is a link to the History page's misfires section, the way the Nodes tile is a
    /// link to the Cluster page.
    /// </summary>
    /// <remarks>
    /// A count with no way through to what it counts leaves an operator to find the page themselves.
    /// The fragment names the section on the History page; <see cref="HistoryPageTest" /> holds the
    /// other half of that contract.
    /// </remarks>
    [Test]
    public void TheMisfireTileIsTheWayToTheMisfiresItCounted()
    {
        A.CallTo(() => context.Api.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._)).Returns(4);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.StatCardLinkHref("Misfires (last 24 h)").Should().Be("quartz/history#misfires",
            "the tile is the way to the section that lists what it counted");
    }

    [Test]
    public void TheOverviewCarriesTheExecutionGroupPanel()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.TextOfAll("h2").Should().Contain("Execution groups",
            "the limits execution-groups.md teaches were configurable and invisible");
        A.CallTo(() => context.Api.GetExecutionLimits(TestData.SchedulerName, A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>
    /// The counts each state row shows, in the order the histogram lists them.
    /// </summary>
    private static List<string> HistogramCounts(IRenderedComponent<DashboardPage> page)
    {
        List<string> counts = [];
        foreach (IElement row in page.FindAll("tbody tr"))
        {
            IElement? count = row.QuerySelector("a");
            if (count is not null)
            {
                counts.Add(count.TextContent.Trim());
            }
        }

        return counts;
    }

    private void GivenTriggerStates(params (TriggerState State, int Count)[] states)
    {
        Dictionary<TriggerState, int> byState = new();
        foreach ((TriggerState state, int count) in states)
        {
            byState[state] = count;
        }

        A.CallTo(() => context.Api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardTriggerQuery query, CancellationToken _) =>
                new PagedResult<TriggerHeaderDto>(
                    [],
                    HasMore: false,
                    TotalCount: query.State is { } state && byState.TryGetValue(state, out int count) ? count : 0));
    }

    private void GivenPausedGroups(int triggerGroups, int jobGroups)
    {
        A.CallTo(() => context.Api.QueryTriggerGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerGroupDto>([], HasMore: false, TotalCount: triggerGroups));
        A.CallTo(() => context.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobGroupDto>([], HasMore: false, TotalCount: jobGroups));
    }

    private void GivenCounts(int jobs, int triggers, int errorTriggers, int executing)
    {
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobKeyDto>([], HasMore: false, TotalCount: jobs));
        A.CallTo(() => context.Api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardTriggerQuery query, CancellationToken _) =>
                new PagedResult<TriggerHeaderDto>(
                    [],
                    HasMore: false,
                    TotalCount: query.State == TriggerState.Error ? errorTriggers : triggers));
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([], HasMore: false, TotalCount: executing));
    }

    /// <summary>How many times the page and its panel have called <paramref name="member" />.</summary>
    private int Reads(string member)
    {
        return Fake.GetCalls(context.Api).Count(call => call.Method.Name == member);
    }

    private void GivenNodes(params ClusterNodeDto[] nodes)
    {
        A.CallTo(() => context.Api.QueryClusterNodes(A<string>._, A<CancellationToken>._))
            .Returns(nodes.ToList());
    }

    private static ClusterNodeDto Node(string instanceId, ClusterNodeState state)
    {
        return new ClusterNodeDto(
            instanceId,
            TestData.Dashboard.FiredAt,
            TimeSpan.FromSeconds(15),
            state,
            IsCurrentNode: instanceId == TestData.SchedulerInstanceId);
    }

    /// <summary>
    /// The scheduler's controls are weighted by its state: Start is the page's primary action only while the scheduler
    /// has never been started or stands by, and Shutdown is outlined in the danger colour rather than filled.
    /// </summary>
    [TestCase(SchedulerStatus.Created, true)]
    [TestCase(SchedulerStatus.Standby, true)]
    [TestCase(SchedulerStatus.Running, false)]
    public void StartLeadsOnlyWhileTheSchedulerIsStoppedOrOnStandby(SchedulerStatus status, bool leads)
    {
        context.WithScheduler(status: status);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.WaitForAssertion(() => page.Find("[data-testid=scheduler-start]").ClassList.Contains("qz-button-primary").Should().Be(leads,
            "a filled Start while the scheduler runs asks for the one action that does nothing"));
        page.Find("[data-testid=scheduler-shutdown]").ClassList.Should().Contain("qz-button-danger-outline")
            .And.NotContain("qz-button-danger", "the page's strongest colour is not for the action it asks about first");
    }

    /// <summary>
    /// The controls keep 4.9.1's weights, each of them, in every state: Start filled while the scheduler has not been
    /// started or stands by and plain while it runs, the three between plain, Shutdown outlined in the danger colour.
    /// Making the row a named group, the first row of the page, changed none of them (#4506).
    /// </summary>
    [TestCase(SchedulerStatus.Created, "qz-button qz-button-primary")]
    [TestCase(SchedulerStatus.Standby, "qz-button qz-button-primary")]
    [TestCase(SchedulerStatus.Running, "qz-button")]
    public void TheControlsKeepTheirWeightsInTheirGroup(SchedulerStatus status, string start)
    {
        context.WithScheduler(status: status);

        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.WaitForAssertion(() => page.FindAll(".qz-scheduler-controls > button")
            .Select(static button => (button.TextContent.Trim(), button.GetAttribute("class")))
            .Should().Equal(
            [
                ("Start", start),
                ("Standby", "qz-button"),
                ("Pause all", "qz-button"),
                ("Resume all", "qz-button"),
                ("Shutdown", "qz-button qz-button-danger-outline")
            ]));
    }

    /// <summary>
    /// What needs attention leads the Overview (maintainers/dashboard-ui.md), over the counts that stood before it, and
    /// a count that a page lists is the link to that page: a number is a tile where it leads somewhere.
    /// </summary>
    [Test]
    public void NeedsAttentionLeadsAndACountLinksToWhatItCounts()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.WaitForAssertion(() => page.Find("[data-testid=overview-stats]"));
        page.Find("[data-qz-main]").GetAttribute("data-testid").Should().Be("needs-attention");
        string markup = page.Markup;
        markup.IndexOf("data-testid=\"needs-attention\"", StringComparison.Ordinal).Should()
            .BeLessThan(markup.IndexOf("data-testid=\"overview-stats\"", StringComparison.Ordinal));
        page.StatCardLinkHref("Total Jobs").Should().Be("quartz/jobs");
        page.StatCardLinkHref("Total Triggers").Should().Be("quartz/triggers");
        page.StatCardLinkHref("Currently Executing").Should().Be("quartz/executing");
        page.StatCardLinkHref("Error Triggers").Should().Be("quartz/triggers?state=Error");
        page.StatCardLinkHref("Paused Groups").Should().BeNull("paused groups have no listing of their own");
    }

    /// <summary>
    /// The seven cards are one grid, which the stylesheet lays out four over three, both rows full.
    /// </summary>
    [Test]
    public void TheSevenCardsAreTheOverviewsGrid()
    {
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();

        page.WaitForAssertion(() => page.Find("[data-testid=overview-stats]").Children.Should().HaveCount(7));
        page.Find("[data-testid=overview-stats]").ClassList.Should().Contain("qz-stat-grid-overview",
            "a grid of four columns left an empty slot under the fourth card");
    }
}
