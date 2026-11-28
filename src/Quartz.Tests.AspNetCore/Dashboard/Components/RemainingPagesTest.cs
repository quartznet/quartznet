using System.Reflection;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Impl.Calendar;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The pages whose own logic is small enough not to earn a file of their own, rendered and pinned where
/// they say something.
/// </summary>
/// <remarks>
/// Together with the other files in this folder, every component the dashboard routes to is rendered by
/// something — which is what lets the Sonar coverage exclusion for <c>*.razor</c> go away.
/// </remarks>
public class RemainingPagesTest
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

    [Test]
    public void TheActionLogShowsOnlyTheActiveSchedulersActions()
    {
        context.ActionLog.Record(TestData.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
        context.ActionLog.Record("other", "PauseJob", "elsewhere.job-1", succeeded: true);

        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.TextOfAll("tbody td").Should().Contain("reports.job-1");
        page.Markup.Should().NotContain("elsewhere.job-1");
    }

    /// <summary>
    /// The page lists the active scheduler's latest hundred, however many actions another scheduler took
    /// since.
    /// </summary>
    /// <remarks>
    /// The log is one list for every scheduler in the process. Taking the latest hundred of that list and
    /// then keeping the active scheduler's left nothing once another scheduler had been busier.
    /// </remarks>
    [Test]
    public void TheActionLogFindsTheActiveSchedulersActionsBehindABusierScheduler()
    {
        context.ActionLog.Record(TestData.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
        for (int index = 0; index < 100; index++)
        {
            context.ActionLog.Record("other", "PauseJob", "elsewhere.job-" + index, succeeded: true);
        }

        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.TextOfAll("tbody td").Should().Contain("reports.job-1",
            "the log still holds the entry, and a hundred newer ones on another scheduler are not this page's");
        page.Markup.Should().NotContain("elsewhere.job-");
    }

    /// <summary>
    /// Leaving the page stops it listening for scheduler changes.
    /// </summary>
    /// <remarks>
    /// The page subscribes to <see cref="SchedulerState.OnSchedulerChanged" /> and unsubscribes in
    /// <c>Dispose</c>, which Blazor only calls on a component that declares <see cref="IDisposable" />.
    /// Without it each visit left one more handler on the circuit's state.
    /// </remarks>
    [Test]
    public async Task LeavingTheActionLogStopsItListeningForSchedulerChanges()
    {
        int before = SchedulerChangedHandlers(context.SchedulerState);
        context.Render<ActionLog>();
        SchedulerChangedHandlers(context.SchedulerState).Should().Be(before + 1, "the page listens while it is shown");

        await context.DisposeComponentsAsync();

        SchedulerChangedHandlers(context.SchedulerState).Should().Be(before,
            "a page that is gone has nothing to refresh when the scheduler changes");
        Action switchScheduler = () => context.SchedulerState.ActiveSchedulerName = "other";
        switchScheduler.Should().NotThrow();
    }

    /// <summary>
    /// How many handlers <see cref="SchedulerState.OnSchedulerChanged" /> has. A field-like event's
    /// delegate is a private field of the same name.
    /// </summary>
    private static int SchedulerChangedHandlers(SchedulerState state)
    {
        FieldInfo? field = typeof(SchedulerState).GetField(nameof(SchedulerState.OnSchedulerChanged), BindingFlags.Instance | BindingFlags.NonPublic);
        field.Should().NotBeNull("a field-like event's delegate is a field of its name; an event with its own accessors needs another way to count");
        return (field!.GetValue(state) as EventHandler)?.GetInvocationList().Length ?? 0;
    }

    [Test]
    public void TheActionLogSaysWhenNothingHasHappenedYet()
    {
        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.Markup.Should().Contain("No recorded admin actions yet.",
            "an empty table reads as a rendering fault");
    }

    /// <summary>
    /// The Action Log says where each action landed: the scheduler's origin, that a remote one ran
    /// somewhere else, and — for an action that reached one node — which node that was.
    /// </summary>
    /// <remarks>
    /// "Who paused this" was answerable from this page; "where did it land" was not, and for a scheduler
    /// fronted over HTTP the answer is another process entirely.
    /// </remarks>
    [Test]
    public void TheActionLogSaysWhereEachActionLanded()
    {
        context.SchedulerState.AvailableSchedulers =
            [TestData.Dashboard.SchedulerHeader(origin: SchedulerOrigin.Remote)];

        context.ActionLog.Record(TestData.SchedulerName, "PauseTrigger", "reports.nightly", succeeded: true);
        context.ActionLog.Record(TestData.SchedulerName, "ShutdownScheduler", TestData.SchedulerName, succeeded: true, nodeLocal: true);

        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.Markup.Should().Contain("Remote", "an action on a scheduler in another process says so");
        page.Markup.Should().Contain("in another process");
        page.Markup.Should().Contain("on node " + TestData.SchedulerInstanceId,
            "a shutdown reached the node that answered, and nothing else in the cluster");
        page.TextOfAll("tbody td").Should().NotContain(text => text.Contains("on node reports.nightly"));
    }

    /// <summary>
    /// An action on a scheduler this circuit never listed says nothing about where it landed, rather than
    /// claiming it was this container's.
    /// </summary>
    [Test]
    public void TheActionLogClaimsNoOriginForASchedulerItNeverListed()
    {
        context.ActionLog.Record(TestData.SchedulerName, "PauseTrigger", "reports.nightly", succeeded: true);

        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.Markup.Should().Contain("reports.nightly");
        page.Markup.Should().NotContain("Container");
        page.Markup.Should().NotContain("in another process");
    }

    [Test]
    public void CurrentlyExecutingNamesTheNodeThatOwnsEachFiring()
    {
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<FireInstanceDto>([
                new FireInstanceDto(
                    "fire-1",
                    new TriggerKeyDto("nightly", "trigger-1"),
                    new JobKeyDto("reports", "job-1"),
                    "node-b",
                    FireInstanceState.Executing,
                    TestData.Dashboard.FiredAt,
                    TestData.Dashboard.FiredAt,
                    "batch")
            ]));

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();

        page.Markup.Should().Contain("node-b",
            "with a persistent job store the listing is cluster-wide, so which node owns a firing is the "
            + "difference between interrupting it here and asking another node to");
        page.Markup.Should().Contain("reports.job-1");
        page.Markup.Should().Contain("batch");
    }

    [Test]
    public void CurrentlyExecutingSaysSoWhenNothingIsRunning()
    {
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<FireInstanceDto>([]));

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();

        page.Markup.Should().Contain("No jobs currently executing.");
    }

    [Test]
    public void InterruptingAFiringThatHasFinishedSaysSoRatherThanLookingLikeItWorked()
    {
        GivenRunningFiring(interrupted: false);

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Interrupt").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be(
                "Execution fire-1 was not interrupted - it is no longer running on this node.",
                "the listing refreshes every second, so the firing behind the button is routinely gone "
                + "by the time it is pressed");
    }

    [Test]
    public void InterruptingARunningFiringSaysNothingBeyondRefreshingTheListing()
    {
        GivenRunningFiring(interrupted: true);

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Interrupt").Click();

        A.CallTo(() => context.Api.InterruptFireInstance(TestData.SchedulerName, "fire-1", A<CancellationToken>._))
            .MustHaveHappened();
        context.Toasts.Messages.Should().BeEmpty(
            "the interrupt was delivered, and the row leaving the listing is the whole of the news");
    }

    /// <summary>
    /// An interrupt is recorded in the Action Log, and recorded as node-local.
    /// </summary>
    /// <remarks>
    /// It was the one mutating action a page took without recording anything at all, so "who stopped that
    /// job" had nowhere to be answered from. Node-local because an interrupt reaches the node running the
    /// firing and no other, which is what the entry then says.
    /// </remarks>
    [Test]
    public void InterruptingAFiringIsRecordedAsANodeLocalAction()
    {
        GivenRunningFiring(interrupted: true);

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Interrupt").Click();

        DashboardActionLogEntry entry = context.ActionLog.GetLatest(1).Should().ContainSingle().Which;
        entry.Action.Should().Be("InterruptFireInstance");
        entry.Target.Should().Be("fire-1", "the fire instance is what tells one execution of a job from another");
        entry.Succeeded.Should().BeTrue();
        entry.NodeLocal.Should().BeTrue();
    }

    /// <summary>
    /// An interrupt the target refused is recorded as the failure it was, node and reason included.
    /// </summary>
    [Test]
    public void AnInterruptThatFailedIsRecordedWithItsReason()
    {
        GivenRunningFiring(interrupted: true);
        A.CallTo(() => context.Api.InterruptFireInstance(A<string>._, "fire-1", A<CancellationToken>._))
            .Throws(new SchedulerException("the target is unreachable"));

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Interrupt").Click();

        DashboardActionLogEntry entry = context.ActionLog.GetLatest(1).Should().ContainSingle().Which;
        entry.Succeeded.Should().BeFalse();
        entry.Message.Should().Be("the target is unreachable");
        entry.NodeLocal.Should().BeTrue();
    }

    /// <summary>
    /// An interrupt that failed says so in a toast, as a failed action on every other page does.
    /// </summary>
    /// <remarks>
    /// Only a refusal for the visitor's role used to raise one. Any other failure set an error on the page,
    /// which the refresh a second later cleared, so the reader was never told.
    /// </remarks>
    [Test]
    public void AnInterruptThatFailedRaisesAToast()
    {
        GivenRunningFiring(interrupted: true);
        A.CallTo(() => context.Api.InterruptFireInstance(A<string>._, "fire-1", A<CancellationToken>._))
            .Throws(new SchedulerException("the target is unreachable"));

        IRenderedComponent<CurrentlyExecuting> page = context.Render<CurrentlyExecuting>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Interrupt").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("the target is unreachable");
            page.FindAll(".qz-error-alert").Should().BeEmpty("the toast is the report, and the listing is still true");
        });
    }

    /// <summary>
    /// A firing that is running, and what interrupting it answers.
    /// </summary>
    private void GivenRunningFiring(bool interrupted)
    {
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<FireInstanceDto>([
                new FireInstanceDto(
                    "fire-1",
                    new TriggerKeyDto("nightly", "trigger-1"),
                    new JobKeyDto("reports", "job-1"),
                    "node-a",
                    FireInstanceState.Executing,
                    TestData.Dashboard.FiredAt,
                    TestData.Dashboard.FiredAt,
                    "batch")
            ]));
        A.CallTo(() => context.Api.InterruptFireInstance(A<string>._, "fire-1", A<CancellationToken>._))
            .Returns(interrupted);
    }

    [Test]
    public void TheJobDetailPageShowsTheJobAndItsTriggers()
    {
        GivenJob();

        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.Markup.Should().Contain("Dummy job description");
        page.Markup.Should().Contain("nightly.trigger-1", "the triggers that fire the job belong on its page");
        page.TextOfAll("td").Should().Contain("TestValue", "the job data map is what a job is configured with");
    }

    [Test]
    public void AJobThatIsGoneSaysSoRatherThanRenderingBlanks()
    {
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("no such job"));

        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.Markup.Should().Contain("no such job");
    }

    [Test]
    public void ReadOnlyModeHidesTheJobDetailPagesActions()
    {
        context.Options.ReadOnly = true;
        GivenJob();

        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.HasButton("Trigger now").Should().BeFalse();
        page.HasButton("Delete").Should().BeFalse();
        page.Markup.Should().NotContain("Trigger with JobDataMap overrides",
            "an override editor with no button to submit it is worse than no editor");
    }

    [Test]
    public void TheCalendarsPageListsWhatTheSchedulerKnows()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .Returns(new List<string> { "holidays", "maintenance" });

        IRenderedComponent<Calendars> page = context.Render<Calendars>();

        page.Markup.Should().Contain("holidays").And.Contain("maintenance");
        page.Markup.Should().Contain("New calendar");
    }

    [Test]
    public void ReadOnlyModeHidesTheCalendarEditor()
    {
        context.Options.ReadOnly = true;
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .Returns(new List<string> { "holidays" });

        IRenderedComponent<Calendars> page = context.Render<Calendars>();

        page.Markup.Should().NotContain("New calendar");
        page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty();
        page.Markup.Should().Contain("holidays", "reading the calendars is still allowed");
    }

    [Test]
    public void TheCalendarDetailPageDescribesTheCalendarItself()
    {
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays", A<CancellationToken>._))
            .Returns(TestData.HolidayCalendar);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters
            .Add(x => x.CalendarName, "holidays"));

        page.Markup.Should().Contain("holidays");
        page.Markup.Should().Contain("Test HolidayCalendar",
            "the calendar arrives as itself, so its description is readable without parsing JSON");
    }

    [Test]
    public void DeletingAJobFromItsPageReturnsToTheListingOnlyWhenItWasThere()
    {
        GivenJob();
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns(false);

        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Job reports.job-1 was not deleted - it no longer exists.");
        context.Services.GetRequiredService<NavigationManager>().Uri.Should().NotEndWith("/quartz/jobs",
            "the page navigates away because the job is gone, and nothing went anywhere here");

        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns(true);
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/quartz/jobs",
            "the job the page was showing is gone, so staying on it would show a not-found page");
    }

    /// <summary>
    /// A job's page disables both of its trigger buttons while a trigger is out, so a double click fires the
    /// job once.
    /// </summary>
    [Test]
    public void TriggeringAJobFromItsPageIsDisabledWhileTheRequestIsOut()
    {
        GivenJob();
        TaskCompletionSource triggering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Returns(new ValueTask(triggering.Task));
        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Trigger now").Click();

        page.WaitForAssertion(() => page.FindAll("button")
            .Where(button => button.TextContent.Trim() is "Trigger now" or "Trigger with overrides")
            .Should().HaveCount(2).And.OnlyContain(button => button.HasAttribute("disabled"),
                "both fire the same job, and its trigger is still out"));

        triggering.SetResult();

        page.WaitForAssertion(() => page.FindAll("button").First(button => button.TextContent.Trim() == "Trigger now")
            .HasAttribute("disabled").Should().BeFalse("the request has answered"));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void DeletingACalendarSaysWhetherThereWasOneToDelete()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .Returns(new List<string> { "holidays" });
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays", A<CancellationToken>._)).Returns(true);

        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Deleted calendar holidays.");

        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays", A<CancellationToken>._)).Returns(false);
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages[^1].Message.Should().Be(
            "Calendar holidays was not deleted - it no longer exists.",
            "a calendar another node removed is the case the flag exists for");
    }

    [Test]
    public void ACalendarDetailPageReturnsToTheListingOnlyWhenItDeletedSomething()
    {
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays", A<CancellationToken>._))
            .Returns(TestData.HolidayCalendar);
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays", A<CancellationToken>._)).Returns(false);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters
            .Add(x => x.CalendarName, "holidays"));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete calendar").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Calendar holidays was not deleted - it no longer exists.");
        context.Services.GetRequiredService<NavigationManager>().Uri.Should().NotEndWith("/quartz/calendars");

        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays", A<CancellationToken>._)).Returns(true);
        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete calendar").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/quartz/calendars",
            "the calendar the page was showing is gone");
    }

    [Test]
    public void TheNavigationMenuLinksUnderTheDashboardPath()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        menu.FindAll("a").Select(link => link.GetAttribute("href")).Should()
            .Equal(["quartz", "quartz/jobs", "quartz/triggers", "quartz/calendars", "quartz/executing", "quartz/schedulers", "quartz/cluster", "quartz/history", "quartz/timeline", "quartz/agenda", "quartz/live", "quartz/actions"],
                "the links are base-relative, so they survive an application path base as well as a "
                + "custom dashboard path");
    }

    [Test]
    public void ADetailPageKeepsItsSectionHighlighted()
    {
        context.Navigate("/quartz/jobs/reports/job-1");

        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        ActiveLinks(menu).Should().Equal(["Jobs"],
            "a job's detail page is still the Jobs section, and exactly one section is the current one");
    }

    [Test]
    public void TheOverviewIsHighlightedOnlyOnTheDashboardRoot()
    {
        context.Navigate("/quartz");
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();
        ActiveLinks(menu).Should().Equal(["Dashboard"]);

        context.Navigate("/quartz/triggers");

        ActiveLinks(menu).Should().Equal(["Triggers"],
            "the root's link prefixes every other one, so an unguarded prefix match would light it up everywhere");
    }

    private static List<string> ActiveLinks(IRenderedComponent<NavMenu> menu)
    {
        List<string> active = [];
        foreach (IElement link in menu.FindAll("a.qz-nav-active"))
        {
            active.Add(link.QuerySelector(".qz-nav-link-text")?.TextContent.Trim() ?? string.Empty);
        }

        return active;
    }

    [Test]
    public void AnUnknownFromOnJobDetailShowsNoBackLink()
    {
        context.Navigate("/quartz/jobs/reports/job-1?from=something-unknown");
        GivenJob();

        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=detail-back]").Should().BeEmpty(
                "a job detail opened with an unrecognised from= shows no Back link, because there is "
                + "no safe page to return to");
        });
    }

    [Test]
    public void AnUnknownFromOnTriggerDetailShowsNoBackLink()
    {
        context.Navigate("/quartz/triggers/nightly/trigger-1?from=something-unknown");
        A.CallTo(() => context.Api.GetTrigger(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerBuilder.Create()
                .WithIdentity("trigger-1", "nightly")
                .ForJob("job-1", "reports")
                .WithCronSchedule("0/30 * * * * ?")
                .Build());
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Normal);

        IRenderedComponent<TriggerDetail> page = context.Render<TriggerDetail>(parameters => parameters
            .Add(x => x.Group, "nightly")
            .Add(x => x.Name, "trigger-1"));

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=detail-back]").Should().BeEmpty(
                "a trigger detail opened with an unrecognised from= shows no Back link");
        });
    }

    private void GivenJob()
    {
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new JobDetailDto(
                "job-1",
                "reports",
                "Quartz.Tests.AspNetCore.Support.DummyJob",
                "Dummy job description",
                Durable: true,
                RequestsRecovery: false,
                ConcurrentExecutionDisallowed: true,
                PersistJobDataAfterExecution: false,
                JobDataMap: new JobDataMap { ["TestKey"] = "TestValue" }));
        A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.TriggerHeaders("nightly", 1));
    }

    private IRenderedComponent<JobDetail> RenderJobDetail()
    {
        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "reports")
            .Add(x => x.Name, "job-1"));
    }

    /// <summary>
    /// A page with nothing to list says so in an empty state, an icon, a title and one line, never a bare sentence: the
    /// Action Log when it is fresh, and Currently Executing while nothing runs, which shows no empty table either.
    /// </summary>
    [Test]
    public void APageWithNothingToListSaysSoInAnEmptyState()
    {
        IRenderedComponent<ActionLog> actions = context.Render<ActionLog>();
        actions.Find(".qz-empty-state-title").TextContent.Should().Be("No actions yet");
        actions.Find(".qz-empty-state svg").GetAttribute("data-icon").Should().Be("scroll-text");

        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<FireInstanceDto>([]));
        IRenderedComponent<CurrentlyExecuting> executing = context.Render<CurrentlyExecuting>();
        executing.WaitForAssertion(() => executing.Find(".qz-empty-state-title").TextContent.Should().Be("Nothing is running"));
        executing.FindAll("[data-testid=executing-table]").Should().BeEmpty("an empty table reads as a rendering fault");
    }
}
