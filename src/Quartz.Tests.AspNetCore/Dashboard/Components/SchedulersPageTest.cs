using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Schedulers page: the fleet, built or not, and what each one that exists is made of.
/// </summary>
/// <remarks>
/// This is the page that answers "what does this process run" without starting anything, so the two
/// things it must get right are that a registration nothing has built is <em>listed</em> rather than
/// silently missing, and that the reads it makes per scheduler are the ones that have an answer — a
/// node query against an in-memory store costs a round trip to be told there is one node.
/// </remarks>
public class SchedulersPageTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void ARegistrationNothingHasBuiltIsListedWithNoMetadataRatherThanOmitted()
    {
        GivenSchedulers(TestData.Dashboard.RegisteredSchedulerHeader("acme"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        List<string> cells = RowCells(page, rowIndex: 0);
        cells[Scheduler].Should().Be("acme",
            "a tenant the container knows about is a tenant an operator came here to see, whether or not "
            + "anything has built it");
        cells[Status].Should().Contain("Not created");
        cells.Skip(Attention).Should().AllBe("—",
            "there is no scheduler to read metadata from, and a blank cell reads as a rendering fault");

        A.CallTo(() => context.Api.GetScheduler("acme", A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public void ABuiltSchedulerShowsWhatItIsMadeOf()
    {
        GivenSchedulers(TestData.Dashboard.SchedulerHeader("core"));
        GivenDetail("core", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "core"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        List<string> cells = RowCells(page, rowIndex: 0);
        TargetOf(page, rowIndex: 0).Should().Be("—", "a scheduler of this process is reached through no target");
        ReachedOf(page, rowIndex: 0).Should().Be("this process");
        cells[Scheduler].Should().Contain("core").And.Contain(TestData.SchedulerInstanceId);
        cells[Status].Should().Contain("Running");
        cells[JobStore].Should().Contain("RAMJobStore").And.Contain("in-memory");
        cells[Threads].Should().Be("10", "the pool size is the number an operator sizes a scheduler by");
        cells[RunningSince].Should().Be("2024-05-06 07:08:09 +00:00", "times are rendered in the zone the user picked");
        cells[JobsExecuted].Should().Be("42");
        cells[Version].Should().Be("4.0.0.0");
    }

    [Test]
    public void OnlyAPersistentClusteredSchedulerIsAskedForItsNodes()
    {
        GivenSchedulers(
            TestData.Dashboard.SchedulerHeader("core"),
            TestData.Dashboard.SchedulerHeader("reporting"));
        GivenDetail("core", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "core", clustered: true, persistent: true));
        GivenDetail("reporting", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "reporting"));
        A.CallTo(() => context.Api.QueryClusterNodes("core", A<CancellationToken>._))
            .Returns(new List<ClusterNodeDto> { Node("node-a", isCurrent: true), Node("node-b", isCurrent: false) });

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        RowCells(page, rowIndex: 0)[Nodes].Should().Be("2");
        RowCells(page, rowIndex: 1)[Nodes].Should().Be("—",
            "a store with no node table answers with the one node it is, so asking is a round trip per "
            + "scheduler for a number that is always one");

        A.CallTo(() => context.Api.QueryClusterNodes("reporting", A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// A cluster's nodes are its members, which the row already carries, so the store is not asked.
    /// </summary>
    [Test]
    public void AClusterRowShowsItsTargetAndItsMembersAsNodesWithoutAskingTheStore()
    {
        GivenSchedulers(
            TestData.Dashboard.SchedulerHeader("QuartzScheduler", origin: SchedulerOrigin.Cluster, target: "a+b", members: ["a", "b"]),
            TestData.Dashboard.SchedulerHeader("QuartzScheduler", origin: SchedulerOrigin.Remote, target: "c"));
        GivenDetail("a+b/QuartzScheduler", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "QuartzScheduler", clustered: true, persistent: true));
        GivenDetail("c/QuartzScheduler", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "QuartzScheduler"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        List<string> cluster = RowCells(page, rowIndex: 0);
        TargetOf(page, rowIndex: 0).Should().Be("a+b");
        ReachedOf(page, rowIndex: 0).Should().Be("cluster");
        cluster[Scheduler].Should().Be("QuartzScheduler", "a cluster is every node at once, so no instance id is shown under it");
        cluster[Nodes].Should().Be("2", "the members are the nodes");

        TargetOf(page, rowIndex: 1).Should().Be("c");
        ReachedOf(page, rowIndex: 1).Should().Be("HTTP");

        A.CallTo(() => context.Api.QueryClusterNodes(A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
        // The row is read through the cluster's key, which is what resolves it.
        A.CallTo(() => context.Api.GetScheduler("a+b/QuartzScheduler", A<CancellationToken>._)).MustHaveHappened();
    }

    [Test]
    public void RowsAreSortedByTargetWithThisProcessFirstThenByName()
    {
        GivenSchedulers(
            TestData.Dashboard.RegisteredSchedulerHeader("QuartzScheduler", SchedulerOrigin.Remote) with { Target = "w2" },
            TestData.Dashboard.RegisteredSchedulerHeader("zeta"),
            TestData.Dashboard.RegisteredSchedulerHeader("billing", SchedulerOrigin.Remote) with { Target = "w1" },
            TestData.Dashboard.RegisteredSchedulerHeader("alpha"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        page.FindAll("tbody tr").Select(row => RowCells(row)[Scheduler]).Should().Equal(["alpha", "zeta", "billing", "QuartzScheduler"],
            "the fleet reads as a list of places, each with what it holds");
    }

    [Test]
    public void FollowingATargetedSchedulersLinkMakesItsKeyTheActiveOne()
    {
        GivenSchedulers(TestData.Dashboard.SchedulerHeader("QuartzScheduler", origin: SchedulerOrigin.Remote, target: "w1"));
        GivenDetail("w1/QuartzScheduler", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "QuartzScheduler"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();
        page.FindAll("tbody tr")[0].QuerySelector("a")!.Click();

        context.SchedulerState.ActiveSchedulerName.Should().Be("w1/QuartzScheduler",
            "the key, not the name, is what the rest of the dashboard addresses the scheduler by");
    }

    private const int Target = 0;
    private const int Scheduler = 1;
    private const int Status = 2;
    private const int Attention = 3;
    private const int Nodes = 4;
    private const int JobStore = 5;
    private const int Threads = 6;
    private const int RunningSince = 7;
    private const int JobsExecuted = 8;
    private const int Version = 9;

    [Test]
    public void FollowingASchedulersLinkMakesItTheActiveOne()
    {
        GivenSchedulers(
            TestData.Dashboard.SchedulerHeader("core"),
            TestData.Dashboard.SchedulerHeader("reporting"));
        GivenDetail("core", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "core"));
        GivenDetail("reporting", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Standby, "reporting"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();
        page.FindAll("tbody tr")[1].QuerySelector("a")!.Click();

        context.SchedulerState.ActiveSchedulerName.Should().Be("reporting",
            "the row is how an operator switches the dashboard to a scheduler, which is the only reason "
            + "to list them all in one place");
    }

    [Test]
    public void ARegistrationNothingHasBuiltIsNotALink()
    {
        GivenSchedulers(TestData.Dashboard.RegisteredSchedulerHeader("acme"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        page.FindAll("tbody tr")[0].QuerySelectorAll("a").Should().BeEmpty(
            "there is no scheduler behind the name, so every page the link leads to would report a "
            + "scheduler it could not find");
    }

    /// <summary>
    /// One scheduler that cannot answer must not blank the fleet.
    /// </summary>
    [Test]
    public void ASchedulerThatCannotBeReadIsReportedInItsOwnRow()
    {
        GivenSchedulers(
            TestData.Dashboard.SchedulerHeader("core"),
            TestData.Dashboard.SchedulerHeader("remote"));
        GivenDetail("core", TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "core"));
        A.CallTo(() => context.Api.GetScheduler("remote", A<CancellationToken>._))
            .Throws(new InvalidOperationException("the other process is not answering"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        RowCells(page, rowIndex: 1)[Status].Should().Contain("the other process is not answering");
        RowCells(page, rowIndex: 0)[JobsExecuted].Should().Be("42",
            "the scheduler that did answer is still shown, which is the whole point of a fleet view");
    }

    [Test]
    public void AProcessWithNoSchedulersSaysSoRatherThanShowingAnEmptyTable()
    {
        GivenSchedulers();

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        page.Markup.Should().Contain("No schedulers registered.");
    }

    [Test]
    public void TheColumnsAreTenWithReachedUnderTheTarget()
    {
        GivenSchedulers(TestData.Dashboard.SchedulerHeader("core"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        page.FindAll("thead th").Select(header => header.TextContent).Should().Equal(
            ["Target", "Scheduler", "Status", "Needs attention", "Nodes", "Job store", "Threads", "Running since", "Jobs executed", "Version"]);
    }

    [TestCase(3, 0, "3 jobs")]
    [TestCase(1, 2, "1 job, 2 overdue")]
    [TestCase(null, 2, "2 overdue")]
    [TestCase(3, null, "3 jobs")]
    public void WhatNeedsAttentionIsALinkThatSaysWhichSchedulerItOpens(int? jobs, int? overdue, string expected)
    {
        GivenBuilt("core");
        GivenAttention("core", jobs, overdue);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        IElement link = AttentionCell(page, rowIndex: 0).QuerySelector("a")!;
        link.TextContent.Should().Be(expected);
        link.ClassList.Should().Contain("qz-failing-badge");
        link.GetAttribute("aria-label").Should().Be("core: " + expected + ". Open its overview");
        link.GetAttribute("href").Should().Be("quartz");
    }

    [Test]
    public void ASchedulerWithNothingToAttendToSaysNone()
    {
        GivenBuilt("core");
        GivenAttention("core", jobs: 0, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        IElement cell = AttentionCell(page, rowIndex: 0);
        cell.TextContent.Trim().Should().Be("None");
        cell.QuerySelector(".qz-muted")!.TextContent.Should().Be("None");
        cell.QuerySelectorAll("a").Should().BeEmpty();
    }

    [TestCase(null, 0)]
    [TestCase(0, null)]
    [TestCase(null, null)]
    public void WhatCannotBeKnownIsADash(int? jobs, int? overdue)
    {
        GivenBuilt("core");
        GivenAttention("core", jobs, overdue);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        AttentionCell(page, rowIndex: 0).TextContent.Trim().Should().Be("—");
    }

    [Test]
    public void AttentionThatCannotBeReadIsADashAndTheRestOfTheRowStays()
    {
        GivenBuilt("core");
        A.CallTo(() => context.Api.QueryTriggers("core", A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the history table is missing"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        List<string> cells = RowCells(page, rowIndex: 0);
        cells[Attention].Should().Be("—");
        cells[JobsExecuted].Should().Be("42");
        cells[Status].Should().Contain("Running").And.NotContain("history table");
    }

    [Test]
    public void TheRowsAreDrawnBeforeAttentionAnswersAndReadAsReading()
    {
        GivenBuilt("core");
        A.CallTo(() => context.Api.QueryTriggers("core", A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<TriggerHeaderDto>>(new TaskCompletionSource<PagedResult<TriggerHeaderDto>>().Task));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        List<string> cells = RowCells(page, rowIndex: 0);
        cells[Attention].Should().Be("Reading…");
        AttentionCell(page, rowIndex: 0).QuerySelector(".qz-muted")!.TextContent.Should().Be("Reading…");
        cells[JobsExecuted].Should().Be("42", "the details are read beside it");
        page.FindAll("[data-testid=fleet-attention]").Should().BeEmpty("the line waits for every read");
        page.FindAll("[data-qz-main]").Should().BeEmpty();
        page.Markup.Should().NotContain("Last updated");
    }

    [Test]
    public void ASchedulerThatIsNotCreatedHasADashForAttentionAndIsNeverAsked()
    {
        GivenSchedulers(TestData.Dashboard.RegisteredSchedulerHeader("acme"));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        RowCells(page, rowIndex: 0)[Attention].Should().Be("—");
        page.FindAll("[data-testid=fleet-attention]").Should().BeEmpty("no scheduler is created");
        NeverAsked("acme");
    }

    [Test]
    public void AnAgentWasLastSeenSoLongAgoAndTheTitleSaysWhen()
    {
        GivenSchedulers(TestData.Dashboard.SchedulerHeader(target: "worker") with { LastSeenUtc = context.Clock.GetUtcNow().AddMinutes(-3) });

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        IElement lastSeen = page.Find("[data-testid=fleet-last-seen]");
        lastSeen.TextContent.Should().Be("last seen 3m ago");
        lastSeen.GetAttribute("title").Should().StartWith("2026-10-05 14:20:00");
    }

    [Test]
    public void TheLineCountsTheSchedulersThatNeedAttention()
    {
        GivenBuilt("a", "b", "c", "d");
        GivenAttention("a", jobs: 1, overdue: 0);
        GivenAttention("b", jobs: 0, overdue: 2);
        GivenAttention("c", jobs: 2, overdue: 1);
        GivenAttention("d", jobs: 0, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("3 of 4 schedulers need attention.");
        page.Find("[data-testid=fleet-attention]").ClassList.Should().Contain("qz-figures");
    }

    [Test]
    public void TheLineSaysNeedsForOne()
    {
        GivenBuilt("a", "b", "c");
        GivenAttention("a", jobs: 1, overdue: 0);
        GivenAttention("b", jobs: 0, overdue: 0);
        GivenAttention("c", jobs: 0, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("1 of 3 schedulers needs attention.");
    }

    [Test]
    public void TheLineCountsOnlyThoseWhoseAttentionIsKnown()
    {
        GivenBuilt("a", "b");
        GivenAttention("a", jobs: 1, overdue: 0);
        GivenAttention("b", jobs: null, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("1 of 1 scheduler needs attention.");
    }

    [Test]
    public void TheLineSaysThatNoSchedulerNeedsAttention()
    {
        GivenBuilt("a", "b");
        GivenAttention("a", jobs: 0, overdue: 0);
        GivenAttention("b", jobs: 0, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("No scheduler needs attention.");
    }

    [Test]
    public void TheLineSaysHowManyDidNotAnswer()
    {
        GivenBuilt("a", "b", "c");
        GivenAttention("a", jobs: 1, overdue: 0);
        foreach (string silent in new[] { "b", "c" })
        {
            A.CallTo(() => context.Api.QueryTriggers(silent, A<DashboardTriggerQuery>._, A<CancellationToken>._))
                .Throws(new InvalidOperationException("down"));
        }

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("1 of 1 scheduler needs attention. 2 did not answer.");
    }

    [Test]
    public void TheLineDoesNotSayThatAllIsWellWhenNoSchedulerCouldTell()
    {
        GivenBuilt("a", "b");
        foreach (string silent in new[] { "a", "b" })
        {
            A.CallTo(() => context.Api.QueryTriggers(silent, A<DashboardTriggerQuery>._, A<CancellationToken>._))
                .Throws(new InvalidOperationException("down"));
        }

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        Summary(page).Should().Be("2 did not answer.");
    }

    [Test]
    public void ATargetThatNeverAnswersHoldsUpOnlyItsOwnRow()
    {
        GivenBuilt("core", "reporting", "silent");
        GivenAttention("core", jobs: 0, overdue: 0);
        GivenAttention("reporting", jobs: 2, overdue: 0);
        A.CallTo(() => context.Api.GetScheduler("silent", A<CancellationToken>._))
            .Returns(new ValueTask<SchedulerDetailDto>(new TaskCompletionSource<SchedulerDetailDto>().Task));
        A.CallTo(() => context.Api.QueryTriggers("silent", A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<TriggerHeaderDto>>(new TaskCompletionSource<PagedResult<TriggerHeaderDto>>().Task));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        // The clock has not moved.
        RowCells(page, rowIndex: 0)[JobsExecuted].Should().Be("42");
        RowCells(page, rowIndex: 0)[Attention].Should().Be("None");
        RowCells(page, rowIndex: 1)[JobsExecuted].Should().Be("42");
        RowCells(page, rowIndex: 1)[Attention].Should().Be("2 jobs");
        RowCells(page, rowIndex: 2)[Attention].Should().Be("Reading…");
        page.FindAll("[data-qz-main]").Should().BeEmpty("a read is still out");

        context.Clock.Advance(FleetReader.Deadline);

        page.WaitForAssertion(() => Summary(page).Should().Be("1 of 2 schedulers needs attention. 1 did not answer."));
        RowCells(page, rowIndex: 2)[Status].Should().Contain("No answer within 2 seconds.");
        RowCells(page, rowIndex: 2)[Attention].Should().Be("—");
        page.FindAll("[data-qz-main]").Should().ContainSingle();
        page.Markup.Should().Contain("Last updated");
    }

    [Test]
    public void AHostThatCannotSayWhichJobsNeedAttentionHasItsFailingJobsCounted()
    {
        GivenBuilt("core");
        GivenAttention("core", jobs: 0, overdue: 0);
        A.CallTo(() => context.Api.GetJobHealth("core", A<JobHealthQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException());
        A.CallTo(() => context.Api.QueryJobRunStatuses(A<JobRunStatusQuery>.That.Matches(query => query.SchedulerName == "core" && query.Failing == true), A<CancellationToken>._))
            .Returns(new PagedResult<JobRunStatus>([], HasMore: true, TotalCount: 2));

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        RowCells(page, rowIndex: 0)[Attention].Should().Be("2 jobs");
    }

    [Test]
    public void ASchedulerThePolicyHidesIsNeverAsked()
    {
        GivenBuilt("acme", "globex");
        context.WithSchedulerPolicy("acme");

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        page.FindAll("tbody tr").Should().ContainSingle();
        A.CallTo(() => context.Api.GetScheduler("acme", A<CancellationToken>._)).MustHaveHappened();
        NeverAsked("globex");
    }

    [Test]
    public void TheAttentionLinkSelectsTheSchedulerAndOpensItsOverview()
    {
        GivenBuilt("core", "reporting");
        GivenAttention("core", jobs: 0, overdue: 0);
        GivenAttention("reporting", jobs: 1, overdue: 0);

        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();
        AttentionCell(page, rowIndex: 1).QuerySelector("a")!.Click();

        page.WaitForAssertion(() => context.SchedulerState.ActiveSchedulerName.Should().Be("reporting"));
        page.WaitForAssertion(() => context.Invoked("quartzDashboardPrefs.set").Should().ContainSingle()
            .Which.Arguments.Should().Equal(SchedulerState.SchedulerCookieName, "reporting"));
        context.CurrentUri.Should().Be("http://localhost/quartz");
    }

    [Test]
    public void ARefreshKeepsEachRowsValuesUntilTheNewOnesArrive()
    {
        GivenBuilt("core", "gone");
        GivenAttention("core", jobs: 3, overdue: 0);
        GivenAttention("gone", jobs: 0, overdue: 0);
        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();

        TaskCompletionSource<SchedulerDetailDto> detail = new();
        TaskCompletionSource<PagedResult<TriggerHeaderDto>> overdue = new();
        TaskCompletionSource<SchedulerDetailDto> added = new();
        GivenBuilt("core", "new");
        A.CallTo(() => context.Api.GetScheduler("core", A<CancellationToken>._))
            .Returns(new ValueTask<SchedulerDetailDto>(detail.Task));
        A.CallTo(() => context.Api.QueryTriggers("core", A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<TriggerHeaderDto>>(overdue.Task));
        A.CallTo(() => context.Api.GetScheduler("new", A<CancellationToken>._))
            .Returns(new ValueTask<SchedulerDetailDto>(added.Task));
        GivenAttention("new", jobs: 0, overdue: 0);

        page.Find("[data-testid=refresh]").Click();

        page.WaitForAssertion(() => page.FindAll("tbody tr").Select(row => RowCells(row)[Scheduler]).Should().HaveCount(2)
            .And.NotContain(name => name.StartsWith("gone", StringComparison.Ordinal), "it is no longer listed"));
        RowCells(page, rowIndex: 0)[Attention].Should().Be("3 jobs");
        RowCells(page, rowIndex: 0)[JobsExecuted].Should().Be("42");
        Summary(page).Should().Be("1 of 2 schedulers needs attention.", "the line is written when every read has ended");
        page.FindAll("[data-qz-main]").Should().ContainSingle("the page has read before");
        page.Find("[data-testid=refresh]").HasAttribute("disabled").Should().BeTrue();

        detail.SetResult(TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "core") with { JobsExecuted = 43 });
        overdue.SetResult(new PagedResult<TriggerHeaderDto>([], HasMore: true, TotalCount: 2));
        added.SetResult(TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, "new"));

        page.WaitForAssertion(() => page.Find("[data-testid=refresh]").HasAttribute("disabled").Should().BeFalse());
        RowCells(page, rowIndex: 0)[Attention].Should().Be("3 jobs, 2 overdue");
        RowCells(page, rowIndex: 0)[JobsExecuted].Should().Be("43");
        RowCells(page, rowIndex: 1)[Attention].Should().Be("None");
    }

    [Test]
    public void ThePageReadsAgainEveryThirtySeconds()
    {
        GivenBuilt("core");
        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();
        page.FindComponent<AutoRefresh>().Instance.Every.Should().Be(TimeSpan.FromSeconds(30));

        GivenBuilt("core", "reporting");
        context.Clock.Advance(TimeSpan.FromSeconds(30));

        page.WaitForAssertion(() => page.FindAll("tbody tr").Should().HaveCount(2));
    }

    [Test]
    public async Task TheTimerSkipsWhileAReadIsOut()
    {
        A.CallTo(() => context.Api.GetSchedulers(A<CancellationToken>._))
            .Returns(new ValueTask<List<SchedulerHeaderDto>>(new TaskCompletionSource<List<SchedulerHeaderDto>>().Task));
        IRenderedComponent<Schedulers> page = context.Render<Schedulers>();
        // The page frame lists the schedulers as well, to select one; only what comes after counts.
        Fake.ClearRecordedCalls(context.Api);

        await page.InvokeAsync(page.FindComponent<AutoRefresh>().Instance.Refresh);

        A.CallTo(() => context.Api.GetSchedulers(A<CancellationToken>._)).MustNotHaveHappened();
    }

    private void NeverAsked(string schedulerName)
    {
        A.CallTo(() => context.Api.GetScheduler(schedulerName, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => context.Api.QueryTriggers(schedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => context.Api.GetJobHealth(schedulerName, A<JobHealthQuery>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => context.Api.QueryJobRunStatuses(A<JobRunStatusQuery>.That.Matches(query => query.SchedulerName == schedulerName), A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>Lists these schedulers, each built and running.</summary>
    private void GivenBuilt(params string[] names)
    {
        GivenSchedulers([.. names.Select(name => TestData.Dashboard.SchedulerHeader(name))]);
        foreach (string name in names)
        {
            GivenDetail(name, TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, name));
        }
    }

    /// <summary>
    /// How many jobs need attention and how many triggers are overdue; <see langword="null" /> for a source that
    /// cannot say.
    /// </summary>
    private void GivenAttention(string schedulerName, int? jobs, int? overdue)
    {
        if (overdue is int count)
        {
            A.CallTo(() => context.Api.QueryTriggers(schedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._))
                .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: count > 0, TotalCount: count));
        }
        else
        {
            A.CallTo(() => context.Api.QueryTriggers(schedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._))
                .Throws(new NotSupportedException());
        }

        if (jobs is int needing)
        {
            A.CallTo(() => context.Api.GetJobHealth(schedulerName, A<JobHealthQuery>._, A<CancellationToken>._))
                .Returns(Enumerable.Range(0, needing)
                    .Select(index => new JobHealth
                    {
                        Job = new JobKey("job-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), "reports"),
                        Status = HealthStatus.Degraded,
                        Reasons = [new JobHealthReason { Kind = JobHealthReasonKind.Failing, Status = HealthStatus.Degraded, ConsecutiveFailures = 1 }]
                    })
                    .ToList());
        }
        else
        {
            A.CallTo(() => context.Api.GetJobHealth(schedulerName, A<JobHealthQuery>._, A<CancellationToken>._))
                .Throws(new NotSupportedException());
        }
    }

    private static string Summary(IRenderedComponent<Schedulers> page)
    {
        return page.Find("[data-testid=fleet-attention]").TextContent;
    }

    private static IElement AttentionCell(IRenderedComponent<Schedulers> page, int rowIndex)
    {
        return page.FindAll("tbody tr")[rowIndex].QuerySelector("[data-testid=fleet-attention-cell]")!;
    }

    private static string TargetOf(IRenderedComponent<Schedulers> page, int rowIndex)
    {
        IElement cell = page.FindAll("tbody tr")[rowIndex].QuerySelectorAll("td")[Target];
        return string.Concat(cell.ChildNodes.OfType<IText>().Select(text => text.TextContent)).Trim();
    }

    private static string ReachedOf(IRenderedComponent<Schedulers> page, int rowIndex)
    {
        return page.FindAll("tbody tr")[rowIndex].QuerySelectorAll("td")[Target].QuerySelector("div.qz-muted")!.TextContent;
    }

    private static ClusterNodeDto Node(string instanceId, bool isCurrent)
    {
        return new ClusterNodeDto(
            instanceId,
            TestData.Dashboard.FiredAt,
            TimeSpan.FromSeconds(15),
            ClusterNodeState.Alive,
            isCurrent);
    }

    private static List<string> RowCells(IRenderedComponent<Schedulers> page, int rowIndex)
    {
        return RowCells(page.FindAll("tbody tr")[rowIndex]);
    }

    private static List<string> RowCells(IElement row)
    {
        List<string> cells = [];
        foreach (IElement cell in row.QuerySelectorAll("td"))
        {
            cells.Add(cell.TextContent.Trim());
        }

        return cells;
    }

    private void GivenSchedulers(params SchedulerHeaderDto[] schedulers)
    {
        A.CallTo(() => context.Api.GetSchedulers(A<CancellationToken>._)).Returns(schedulers.ToList());
    }

    private void GivenDetail(string schedulerName, SchedulerDetailDto detail)
    {
        A.CallTo(() => context.Api.GetScheduler(schedulerName, A<CancellationToken>._)).Returns(detail);
    }
}
