using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Dashboard.Services.Timeline;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// Timeline page behaviour: refresh split, refused menu items, history gap, Back links, null fire times.
/// </summary>
public class TimelinePageTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
        context.Navigate("/quartz/timeline?window=1h");
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>
    /// The Timeline's past runs are the History's, so a clustered scheduler whose history is in this process's memory
    /// shows this node's alone, and the page says so (#4506).
    /// </summary>
    [TestCase(true, true, true)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    public void AClusterNodesInMemoryHistoryIsThisNodesAndThePageSaysSo(bool inMemory, bool clustered, bool noted)
    {
        context.Dispose();
        context = new DashboardComponentContext(historyInProcessMemory: inMemory);
        context.WithScheduler(clustered: clustered, persistent: clustered);
        context.Navigate("/quartz/timeline?window=1h");
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() => page.Find("[data-testid=timeline-gantt]").Should().NotBeNull());
        if (noted)
        {
            page.WaitForAssertion(() => System.Text.RegularExpressions.Regex.Replace(page.Find("[data-testid=timeline-node-scope]").TextContent, @"\s+", " ").Trim()
                .Should().StartWith("This node's runs only: the history is kept in this process's memory."));
        }
        else
        {
            page.FindAll("[data-testid=timeline-node-scope]").Should().BeEmpty();
        }
    }

    /// <summary>
    /// A page that is left or reloaded can end its circuit while the chart asks the browser to let go of its listeners.
    /// The rest of the chart is let go of all the same.
    /// </summary>
    [Test]
    public async Task ACircuitThatEndsWhileTheChartIsDisposedLeavesNothingOfItBehind()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));
        context.JSInterop.SetupVoid("quartzDashboardDom.detachTimelineStickyPin", _ => true).SetCanceled();
        context.JSInterop.SetupVoid("quartzDashboardDom.detachTimelineAxisPan", _ => true).SetCanceled();
        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => context.Invoked("quartzDashboardDom.attachTimelineStickyPin").Should().ContainSingle());
        DotNetObjectReference<TimelineChart> chart = context.Invoked("quartzDashboardDom.attachTimelineAxisPan").Should().ContainSingle()
            .Which.Arguments.OfType<DotNetObjectReference<TimelineChart>>().Should().ContainSingle().Subject;

        await context.DisposeComponentsAsync();

        context.Invoked("quartzDashboardDom.detachTimelineStickyPin").Should().ContainSingle();
        context.Invoked("quartzDashboardDom.detachTimelineAxisPan").Should().ContainSingle("the first call that was cancelled is not the last thing to do");
        chart.Invoking(reference => reference.Value).Should().Throw<ObjectDisposedException>();
    }

    [Test]
    public void ATriggersRefreshUpdatesBarsWithoutRereadingHeadersOrUpcomingFires()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-gantt]").Should().NotBeNull());

        A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.GetUpcomingFireTimes(A<string>._, A<TriggerKeyDto>._, A<int>._, A<CancellationToken>._))
            .MustHaveHappened();
        Fake.ClearRecordedCalls(context.Api);

        // Cheap Triggers tick: bars and live fires only. Headers wait until a fire leaves executing.
        page.Find("#timeline-triggers-refresh").Change("10s");
        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
                .MustHaveHappened();
            A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
                .MustHaveHappened();
            A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .MustNotHaveHappened();
            A.CallTo(() => context.Api.GetUpcomingFireTimes(A<string>._, A<TriggerKeyDto>._, A<int>._, A<CancellationToken>._))
                .MustNotHaveHappened();
            // Trigger row, schedule text, and actions button must all survive a Triggers-only refresh.
            page.Find("[data-testid=timeline-trigger-row]").Should().NotBeNull();
            page.Find("[data-testid=timeline-trigger-row]").TextContent.Should().Contain("every 30s");
            page.FindAll("[data-testid=timeline-trigger-actions]").Should().NotBeEmpty(
                "operator access allows mutations so the actions button must remain visible after a Triggers refresh");
        });
    }

    [Test]
    public void ATriggersRefreshClearsStateOnAFinishedManualTrigger()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        TriggerHeaderDto scheduled = CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5));
        TriggerHeaderDto manual = CreateTrigger("DEFAULT", "MT_finished", nextFire: null, state: TriggerState.Normal);
        GivenHistory(
            now.AddMinutes(-1),
            entryId: "entry-manual",
            triggerGroup: "DEFAULT",
            triggerName: "MT_finished");
        GivenTriggersOfJob("demo", "demo-job", scheduled, manual);
        // A live fire puts the manual trigger in the executing set so the next tick can detect it leaving.
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>(
                [
                    new FireInstanceDto(
                        FireInstanceId: "fire-manual",
                        TriggerKey: new TriggerKeyDto("DEFAULT", "MT_finished"),
                        JobKey: new JobKeyDto("demo", "demo-job"),
                        SchedulerInstanceId: "instance-1",
                        State: FireInstanceState.Executing,
                        FireTimeUtc: now.AddMinutes(-1),
                        ScheduledFireTimeUtc: now.AddMinutes(-1),
                        ExecutionGroup: null)
                ],
                HasMore: false,
                TotalCount: 1));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            IReadOnlyList<IElement> rows = page.FindAll("[data-testid=timeline-trigger-row]");
            rows.Count.Should().Be(2);
            IElement manualRow = rows.Single(row => row.TextContent.Contains("MT_finished", StringComparison.Ordinal));
            manualRow.QuerySelector(".qz-state-indicator")!.GetAttribute("title").Should().Be("Executing");
        });

        A.CallTo(() => context.Api.GetTriggersOfJob(
                A<string>._,
                A<JobKeyDto>.That.Matches(key => key.Group == "demo" && key.Name == "demo-job"),
                A<CancellationToken>._))
            .Returns(new List<TriggerHeaderDto> { scheduled });
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([], HasMore: false, TotalCount: 0));
        Fake.ClearRecordedCalls(context.Api);

        page.Find("#timeline-triggers-refresh").Change("10s");

        // History bar stays as an orphan row; the state indicator must not (Run now finished).
        page.WaitForAssertion(() =>
        {
            // Leaving the executing set must re-read headers so a finished manual trigger can drop off.
            A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .MustHaveHappened();
            IReadOnlyList<IElement> rows = page.FindAll("[data-testid=timeline-trigger-row]");
            rows.Count.Should().Be(2);
            IElement manualRow = rows.Single(row => row.TextContent.Contains("MT_finished", StringComparison.Ordinal));
            manualRow.QuerySelectorAll(".qz-state-indicator").Should().BeEmpty();
        });
    }

    /// <summary>
    /// A trigger's actions are the shared MenuButton, as a row's rare actions are on Jobs and Triggers: a button that
    /// names the trigger and opens its list as a popover, which the browser closes on Escape and on a click beside it
    /// and gives focus back from. The list is in the top layer, so the Timeline's sticky header and scroll box do not
    /// clip it, and the stylesheet places it: nothing is measured before it opens. Unschedule is drawn as the other
    /// items are: red is the confirming button's.
    /// </summary>
    [Test]
    public void ATriggersActionsAreTheSharedMenu()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-trigger-actions]").Should().NotBeNull());

        IElement button = page.Find("[data-testid=timeline-trigger-actions]");
        button.ClassList.Should().Contain("qz-menu-button");
        button.GetAttribute("aria-label").Should().Be("Actions for demo.demo-trigger", "the button names what it acts on");
        IElement list = page.Find("#" + button.GetAttribute("popovertarget"));
        list.GetAttribute("popover").Should().Be("auto");
        list.QuerySelectorAll(".qz-menu-item").Select(item => item.TextContent.Trim()).Should().Contain(["Pause", "Unschedule"]);
    }

    [Test]
    public void ColumnHeadsCarryShortLabelsForNarrowLayout()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find(".qz-timeline-column-head").Should().NotBeNull());

        IElement head = page.Find(".qz-timeline-column-head");
        head.QuerySelectorAll(".qz-timeline-head-full").Select(node => node.TextContent.Trim())
            .Should().Equal(["Schedule", "Start", "Previous", "Next", "End"]);
        head.QuerySelectorAll(".qz-timeline-head-short").Select(node => node.TextContent.Trim())
            .Should().Equal(
                ["Sched", "Start", "Prev", "Next", "End"],
                "phone CSS swaps to these so 390 px does not read as SCH STA PRE NEX END");
    }

    [Test]
    public void JobRowToggleCollapsesTriggerTracks()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Normal));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=timeline-job-toggle]").GetAttribute("aria-expanded").Should().Be("true");
            page.FindAll("[data-testid=timeline-trigger-row]").Should().NotBeEmpty();
        });

        page.Find("[data-testid=timeline-job-toggle]").Click();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=timeline-job-toggle]").GetAttribute("aria-expanded").Should().Be("false");
            page.FindAll("[data-testid=timeline-trigger-row]").Should().BeEmpty();
        });
    }

    [Test]
    public void AMissingJobShowsAStatusMarkWithoutActionsOrJobLink()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job");
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("gone"));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=timeline-job-status][data-status=missing]").Should().NotBeNull();
            page.FindAll("[data-testid=timeline-job-actions]").Should().BeEmpty();
            page.FindAll(".qz-timeline-job a.qz-timeline-entity-link").Should().BeEmpty();
            page.FindAll("[data-testid=timeline-trigger-row]").Should().NotBeEmpty(
                "history bars remain as orphan trigger tracks");
        });
    }

    [Test]
    public void AFullyPausedJobShowsAPausedStatusMark()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Paused));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=timeline-job-status][data-status=paused]").Should().NotBeNull();
            page.FindAll("[data-testid=timeline-job-actions]").Should().NotBeEmpty();
        });
    }

    [Test]
    public void JobActionsMenuOffersPauseWhenALiveTriggerIsNotPaused()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Normal));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-job-actions]").Should().NotBeNull());

        page.WaitForAssertion(() =>
        {
            IElement menu = page.Find(".qz-timeline-job .qz-menu-popover");
            menu.TextContent.Should().Contain("Pause");
            menu.TextContent.Should().NotContain("Resume");
            menu.TextContent.Should().Contain("Trigger now");
            menu.TextContent.Should().Contain("Delete");
        });
    }

    [Test]
    public void JobActionsMenuOffersResumeWhenEveryLiveTriggerIsPaused()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Paused));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-job-actions]").Should().NotBeNull());

        page.WaitForAssertion(() =>
        {
            IElement menu = page.Find(".qz-timeline-job .qz-menu-popover");
            menu.TextContent.Should().Contain("Resume");
            menu.TextContent.Should().NotContain("Pause");
        });
    }

    [TestCase(SchedulerAccess.Operate, true)]
    [TestCase(SchedulerAccess.View, false)]
    public void JobActionsButtonFollowsAuthorization(SchedulerAccess role, bool actionsVisible)
    {
        context.WithOperatorRole(role);

        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Normal));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            if (actionsVisible)
            {
                page.FindAll("[data-testid=timeline-job-actions]").Should().NotBeEmpty();
            }
            else
            {
                page.FindAll("[data-testid=timeline-job-actions]").Should().BeEmpty();
            }
        });
    }

    [TestCase(SchedulerAccess.Operate, true)]
    [TestCase(SchedulerAccess.View, false)]
    public void ARefusedOperationHidesItsMenuItem(SchedulerAccess role, bool actionsVisible)
    {
        // Render under the policy with the role already set: Allows refuses until LoadOperations
        // has answered, so flipping the role on an existing page can hide the button for any role.
        context.WithOperatorRole(role);

        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Normal));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=timeline-trigger-row]").Should().NotBeNull(
                "the trigger row is drawn for both Operate and View");
            if (actionsVisible)
            {
                page.FindAll(".qz-menu-button").Should().NotBeEmpty(
                    "Operate may mutate, so the actions button is drawn");
            }
            else
            {
                page.FindAll(".qz-menu-button").Should().BeEmpty(
                    "View may not mutate, so the actions control is not drawn");
            }
        });
    }

    [Test]
    public void HistoryUnavailableShowsTheMessage()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("history not served"));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() =>
        {
            string text = page.Find("[data-testid=timeline-history-unavailable]").TextContent;
            string collapsed = string.Join(' ', text.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries));
            collapsed.Should().Contain("does not serve execution history");
            page.MainContent().GetAttribute("data-testid").Should().Be("timeline-history-unavailable", "it stands in for the chart");
        });
    }

    [Test]
    public void JobTriggerAndExecutionLinksCarryFromTimeline()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10), entryId: "entry-1");
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("[data-testid=timeline-bar-link]").Should().NotBeNull());

        page.WaitForAssertion(() =>
        {
            page.Find(".qz-timeline-row-name").GetAttribute("href").Should().Contain("from=timeline");
            page.Find(".qz-timeline-row-trigger-name").GetAttribute("href").Should().Contain("from=timeline");
            page.Find("[data-testid=timeline-bar-link]").GetAttribute("href").Should().Contain("from=timeline")
                .And.Contain("history/entry-1");
        });
    }

    [Test]
    public void ANullFireTimeRendersAsAnEmDash()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob(
            "demo",
            "demo-job",
            CreateTrigger("demo", "demo-trigger", nextFire: null, previousFire: null, start: null, end: null));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() =>
            page.Find("[data-testid=timeline-trigger-row]").TextContent.Should().Contain("—"));
    }

    [Test]
    public void NameFilterWaitsForDebounceBeforeQueryingTriggers()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("#timeline-name").Should().NotBeNull());
        Fake.ClearRecordedCalls(context.Api);

        page.Find("#timeline-name").Input("slo");

        A.CallTo(() => context.Api.QueryTriggers(
                A<string>._,
                A<DashboardTriggerQuery>.That.Matches(query => query.NameContains == "slo"),
                A<CancellationToken>._))
            .MustNotHaveHappened();

        page.WaitForAssertion(() =>
            A.CallTo(() => context.Api.QueryTriggers(
                    A<string>._,
                    A<DashboardTriggerQuery>.That.Matches(query => query.NameContains == "slo"),
                    A<CancellationToken>._))
                .MustHaveHappenedOnceExactly());
    }

    /// <summary>
    /// The name box is named by its "Name" label, not by its "contains" hint, which an aria-label made its name.
    /// </summary>
    [Test]
    public void TheNameBoxIsNamedByItsLabel()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() => page.Find("#timeline-name").HasAttribute("aria-label").Should().BeFalse());
        page.Find("label[for=timeline-name]").TextContent.Trim().Should().Be("Name");
    }

    [Test]
    public void TriggerRowsRemainVisibleAfterHydrateAndTriggersRefresh()
    {
        // Circuit-safety: row.Triggers must not be cleared before the await completes, so a
        // renderer running in the gap would not see an empty list.
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        // After hydration the trigger row must be visible.
        page.WaitForAssertion(() =>
            page.Find("[data-testid=timeline-trigger-row]").Should().NotBeNull(
                "trigger rows must appear after hydration completes"));

        // A Triggers-only refresh must keep the rows visible.
        page.Find("#timeline-triggers-refresh").Change("10s");
        page.WaitForAssertion(() =>
            page.FindAll("[data-testid=timeline-trigger-row]").Should().NotBeEmpty(
                "trigger rows must survive a Triggers-only refresh"));
    }

    /// <summary>
    /// The live badge is a tag, as the other badges are, in text that reads at AA on its tint; it was 12 px of muted
    /// text beside the title.
    /// </summary>
    [Test]
    public void TheLiveBadgeIsATagAsTheOtherBadgesAre()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() => page.Find(".qz-timeline-live").TextContent.Should().Be("Live · 5s"));
        IElement badge = page.Find(".qz-timeline-live");
        badge.ClassList.Should().Contain("qz-tag").And.NotContain("qz-muted");
        badge.ParentElement!.ClassList.Should().Contain("qz-page-header-title", "it sits on the title's line");
    }

    /// <summary>
    /// A trigger's state dot on the Timeline has no visible word beside it, so a screen reader gets the word: the dot and
    /// the 8 % lane wash under it are colour alone, and a title on a span is no reliable name.
    /// </summary>
    [Test]
    public void ATriggersStateDotSaysItsStateToAScreenReader()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5), state: TriggerState.Paused));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() => page.Find("[data-testid=timeline-trigger-row] .qz-state-indicator").Should().NotBeNull());
        IElement dot = page.Find("[data-testid=timeline-trigger-row] .qz-state-indicator");
        dot.QuerySelector(".qz-sr-only")!.TextContent.Should().Be("Paused");
        dot.QuerySelectorAll(".qz-state-label").Should().BeEmpty("the Timeline's row shows the dot without a visible word");
    }

    /// <summary>
    /// The rows on a page are behind More filters with the two refreshes, so the card is the fields and the summary, two
    /// rows, at 1024 px too; and a page size other than the default opens it, as any applied choice there does.
    /// </summary>
    [Test]
    public void TheRowsOnAPageAreBehindMoreFiltersWhichOpensWhenTheyAreNotTheDefault()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() => page.Find("#timeline-page-size").Closest(".qz-filter-card-more").Should().NotBeNull());
        page.Find("[data-testid=filter-more-toggle]").GetAttribute("aria-expanded").Should().Be("false", "25 a page is the default");
        page.FindAll(".qz-filter-card-row .qz-form-label").Select(label => label.TextContent).Should().Equal(["Window", "Job group", "Name"]);

        page.Dispose();
        context.Navigate("/quartz/timeline?window=1h&pageSize=50");
        IRenderedComponent<Timeline> fifty = context.Render<Timeline>();

        fifty.WaitForAssertion(() => fifty.Find("[data-testid=filter-more-toggle]").GetAttribute("aria-expanded").Should().Be("true",
            "a page size someone chose is never out of sight"));
        fifty.Find(".qz-filter-more-count").TextContent.Should().EndWith("1");
        fifty.Find("#timeline-page-size").GetAttribute("value").Should().Be("50");
    }

    [Test]
    public void TurningTriggersRefreshOffUpdatesTheLiveBadge()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));

        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find(".qz-timeline-live").TextContent.Should().Contain("5s"));

        page.Find("#timeline-triggers-refresh").Change("Off");

        page.WaitForAssertion(() => page.Find(".qz-timeline-live").TextContent.Trim().Should().Be("Live · Off"));
    }

    [Test]
    public void AStoredOneSecondTriggersRefreshShowsFiveSecondsInTheSelect()
    {
        // ParseTriggersRefreshInterval coerces "1s" to 5s; the select binds _triggersRefreshKey, which
        // ApplyRefreshPreferences must coerce too — otherwise the option list has no "1s" to show.
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz-timeline-triggers-refresh")
            .SetResult("1s");

        IRenderedComponent<Timeline> page = context.Render<Timeline>();

        page.WaitForAssertion(() =>
        {
            page.Find("#timeline-triggers-refresh").GetAttribute("value").Should().Be("5s",
                "a stored 1s preference must show as the 5s floor in the Triggers refresh select");
            page.Find(".qz-timeline-live").TextContent.Should().Contain("5s");
        });
    }

    /// <summary>
    /// Each dialog is handed the actions button whose menu opened it, which focus goes back to as it closes, and the
    /// heading, which focus goes to instead when a refresh has taken the button's row away by then. The menu, and the
    /// item pressed in it, are hidden as the dialog opens, so without the button focus would fall to the page's body.
    /// </summary>
    [TestCase("timeline-trigger-actions", "Pause")]
    [TestCase("timeline-trigger-actions", "Unschedule")]
    [TestCase("timeline-job-actions", "Pause")]
    [TestCase("timeline-job-actions", "Delete")]
    public void EachDialogIsHandedTheActionsButtonThatOpenedIt(string menu, string item)
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));
        IRenderedComponent<Timeline> page = RenderHoldingPreferences(out string heading);

        page.WaitForElement("[data-testid=" + menu + "]");
        string opener = page.FindComponents<MenuButton>().Single(button => button.Instance.TestId == menu).Instance.Button.Id;

        page.WaitForAssertion(() => ItemOf(page, menu, item).Click());

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(opener, heading));
    }

    /// <summary>
    /// Unschedule closes its dialog before the call, so focus goes back to the trigger's actions button, and the read
    /// after it takes the trigger's live row away with the button: focus goes on to the heading rather than fall to the
    /// page's body.
    /// </summary>
    [Test]
    public void ConfirmingUnscheduleMovesFocusToTheHeadingOnceTheTriggersRowHasGone()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));
        A.CallTo(() => context.Api.UnscheduleJob(TestData.SchedulerName, new TriggerKeyDto("demo", "demo-trigger"), A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                GivenTriggersOfJob("demo", "demo-job");
                return new ValueTask<bool>(true);
            });
        IRenderedComponent<Timeline> page = RenderHoldingPreferences(out string heading);
        page.WaitForAssertion(() => ItemOf(page, "timeline-trigger-actions", "Unschedule").Click());

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=timeline-trigger-actions]").Should().BeEmpty());
        page.WaitForAssertion(() => context.LastFocused().Should().Be(heading));
    }

    /// <summary>
    /// Delete job closes its dialog before the call, as Unschedule does, and the read after it draws the job as missing,
    /// with no actions button: focus goes on to the heading rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingDeleteJobMovesFocusToTheHeadingOnceTheJobsActionsHaveGone()
    {
        DateTimeOffset now = context.Clock.GetUtcNow();
        GivenHistory(now.AddMinutes(-10));
        GivenTriggersOfJob("demo", "demo-job", CreateTrigger("demo", "demo-trigger", nextFire: now.AddMinutes(5)));
        A.CallTo(() => context.Api.DeleteJob(TestData.SchedulerName, new JobKeyDto("demo", "demo-job"), A<CancellationToken>._))
            .ReturnsLazily(() =>
            {
                GivenTriggersOfJob("demo", "demo-job");
                A.CallTo(() => context.Api.GetJobDetail(A<string>._, new JobKeyDto("demo", "demo-job"), A<CancellationToken>._))
                    .Throws(new KeyNotFoundException("Job 'demo.demo-job' was not found."));
                return new ValueTask<bool>(true);
            });
        IRenderedComponent<Timeline> page = RenderHoldingPreferences(out string heading);
        page.WaitForAssertion(() => ItemOf(page, "timeline-job-actions", "Delete").Click());

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=timeline-job-actions]").Should().BeEmpty());
        page.WaitForAssertion(() => context.LastFocused().Should().Be(heading));
    }

    [Test]
    public async Task ASecondChoiceBeforeTheAddressOfTheFirstComesBackKeepsTheFirst()
    {
        context.Dispose();
        context = DashboardComponentContext.OnALateBrowser("/quartz/timeline?window=1h", out LateNavigationManager browser);
        GivenHistory(context.Clock.GetUtcNow().AddMinutes(-10));
        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        page.WaitForAssertion(() => page.Find("#timeline-page-size"));
        while (await page.InvokeAsync(browser.Answer))
        {
        }

        browser.Navigations.Clear();
        page.Find("#timeline-window").Change("6h");
        page.Find("#timeline-page-size").Change("50");
        page.WaitForAssertion(() => browser.Navigations.Should().HaveCount(2));
        while (await page.InvokeAsync(browser.Answer))
        {
        }

        browser.Uri.Should().Contain("window=6h").And.Contain("pageSize=50");
        page.WaitForAssertion(() =>
        {
            page.Find("#timeline-window").GetAttribute("value").Should().Be("6h");
            page.Find("#timeline-page-size").GetAttribute("value").Should().Be("50");
        });
    }

    /// <summary>
    /// The page with the read of its refresh preferences, which it makes after its first render, held: the page draws
    /// itself again once that read answers, and only the first render's markup carries the heading's reference.
    /// </summary>
    private IRenderedComponent<Timeline> RenderHoldingPreferences(out string heading)
    {
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz-timeline-jobs-refresh");
        IRenderedComponent<Timeline> page = context.Render<Timeline>();
        heading = page.Find("h1").ReferenceOf();
        return page;
    }

    /// <summary>The item with these words in the list of the menu with this test id.</summary>
    private static IElement ItemOf(IRenderedComponent<Timeline> page, string menu, string item)
    {
        return page.Find("[data-testid=" + menu + "] + .qz-menu-popover").QuerySelectorAll(".qz-menu-item")
            .Single(button => button.TextContent.Trim() == item);
    }

    private void GivenHistory(
        DateTimeOffset firedAt,
        string entryId = "entry-1",
        string triggerGroup = "demo",
        string triggerName = "demo-trigger")
    {
        DashboardHistoryEntry entry = new(
            TestData.SchedulerName,
            "instance-1",
            JobGroup: "demo",
            JobName: "demo-job",
            TriggerGroup: triggerGroup,
            TriggerName: triggerName,
            FiredAtUtc: firedAt,
            Duration: TimeSpan.FromMinutes(1),
            Succeeded: true,
            ExceptionMessage: null)
        {
            EntryId = entryId,
            Result = JobRunResult.Succeeded
        };

        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<DashboardHistoryEntry>([entry], HasMore: false, TotalCount: 1));
    }

    private void GivenTriggersOfJob(string group, string name, params TriggerHeaderDto[] triggers)
    {
        A.CallTo(() => context.Api.GetTriggersOfJob(
                A<string>._,
                A<JobKeyDto>.That.Matches(key => key.Group == group && key.Name == name),
                A<CancellationToken>._))
            .Returns(triggers.ToList());
        A.CallTo(() => context.Api.GetUpcomingFireTimes(A<string>._, A<TriggerKeyDto>._, A<int>._, A<CancellationToken>._))
            .Returns([]);
        A.CallTo(() => context.Api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: false, TotalCount: 0));
    }

    private static TriggerHeaderDto CreateTrigger(
        string group,
        string name,
        DateTimeOffset? nextFire,
        DateTimeOffset? previousFire = null,
        DateTimeOffset? start = null,
        DateTimeOffset? end = null,
        TriggerState state = TriggerState.Normal) =>
        new(group, name, "simple", "every 30s", state, ExecutionGroup: null)
        {
            NextFireTimeUtc = nextFire,
            PreviousFireTimeUtc = previousFire,
            StartTimeUtc = start,
            EndTimeUtc = end
        };
}
