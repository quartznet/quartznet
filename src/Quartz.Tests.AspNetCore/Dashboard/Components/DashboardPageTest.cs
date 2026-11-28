using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Services;

using DashboardPage = Quartz.Dashboard.Components.Pages.Dashboard;
using SchedulerSelector = Quartz.Dashboard.Components.Layout.SchedulerSelector;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The overview page.
/// </summary>
public class DashboardPageTest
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
        context.ActionLog.Record(DashboardComponentContext.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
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

        // The once-a-second count: the page has read everything else, and until it reads the whole of it
        // again, only its refresh asks what is executing.
        A.CallTo(() => context.Api.GetCurrentlyExecutingJobs(A<string>._))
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
    /// The read an action starts keeps the page on screen until it answers: Pause all, which the reader pressed,
    /// stays where it was, and the page reads itself once.
    /// </summary>
    /// <remarks>
    /// The read put the spinner in the page's place, and the page then told every page the scheduler had changed so
    /// that the header read its status, which had this page read itself a second time behind the spinner. A page is
    /// drawn at the first wait of the handler that changed it, so on a store that answers the action at once and the
    /// read after a delay, the figures and the button with them left the screen while the read was out, and focus
    /// fell to the page's body.
    /// </remarks>
    [Test]
    public void AnActionsReadKeepsThePageOnScreenUntilItAnswers()
    {
        GivenCounts(jobs: 3, triggers: 2, errorTriggers: 0, executing: 0);
        GivenTheScheduler("Started");
        A.CallTo(() => context.Api.PauseAll(A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("3"));
        TaskCompletionSource<SchedulerDetailDto> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetScheduler(A<string>._)).Returns(reread.Task);

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause all").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetScheduler(A<string>._)).MustHaveHappenedTwiceExactly());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.StatCardValue("Total Jobs").Should().Be("3", "the figures stay until the new ones arrive");
        page.TextOfAll("button").Should().Contain("Pause all");

        GivenCounts(jobs: 4, triggers: 2, errorTriggers: 0, executing: 0);
        reread.SetResult(new SchedulerDetailDto(DashboardComponentContext.SchedulerName + "-instance", DashboardComponentContext.SchedulerName, "Started"));

        page.WaitForAssertion(() => page.StatCardValue("Total Jobs").Should().Be("4"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
        Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetScheduler)).Should().Be(2,
            "the page reads itself once after the action, and only the header is told to read its status");
    }

    /// <summary>
    /// The header reads the scheduler's status again after an action on the page, as the page reads its figures.
    /// </summary>
    [Test]
    public void TheHeaderReadsTheStatusAgainAfterAnAction()
    {
        GivenTheScheduler("Standby");
        A.CallTo(() => context.Api.StartScheduler(A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<SchedulerSelector> header = context.Render<SchedulerSelector>();
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        header.WaitForAssertion(() => header.Find(".qz-scheduler-status").TextContent.Trim().Should().Be("Standby"));
        GivenTheScheduler("Started");

        page.FindAll("button").First(button => button.TextContent.Trim() == "Start").Click();

        header.WaitForAssertion(() => header.Find(".qz-scheduler-status").TextContent.Trim().Should().Be("Started",
            "the scheduler the header shows was started"));
    }

    /// <summary>
    /// The Shutdown question is handed Shutdown, which focus goes back to as it closes, and the heading, which focus goes
    /// to instead when a read has taken the button away by then: a read that fails leaves no controls. Without the
    /// button, focus goes back to whatever had it as the dialog opened: after a click that moves no focus, as Safari's
    /// on a button, that is the page's heading or its body.
    /// </summary>
    [Test]
    public void TheShutdownDialogIsHandedTheControlThatOpenedIt()
    {
        GivenCounts(jobs: 1, triggers: 1, errorTriggers: 0, executing: 0);
        GivenTheScheduler("Started");
        IRenderedComponent<DashboardPage> page = context.Render<DashboardPage>();
        page.WaitForAssertion(() => page.TextOfAll("button").Should().Contain("Shutdown"));
        string heading = page.Find("h1").ReferenceOf();
        string control = Shutdown(page).ReferenceOf();

        Shutdown(page).Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    private static AngleSharp.Dom.IElement Shutdown(IRenderedComponent<DashboardPage> page)
    {
        return page.FindAll("button").Single(button => button.TextContent.Trim() == "Shutdown");
    }

    /// <summary>
    /// The active scheduler, the only one there is, in <paramref name="status" />: what the page and the header read
    /// of it, and the list an action reads again.
    /// </summary>
    private void GivenTheScheduler(string status)
    {
        const string schedulerName = DashboardComponentContext.SchedulerName;
        A.CallTo(() => context.Api.GetSchedulers())
            .Returns([new SchedulerHeaderDto(schedulerName, schedulerName + "-instance", status)]);
        A.CallTo(() => context.Api.GetScheduler(A<string>._))
            .Returns(new SchedulerDetailDto(schedulerName + "-instance", schedulerName, status));
    }

    /// <remarks>
    /// The page counts the triggers in error among the first 25 it lists, which is where these are.
    /// </remarks>
    private void GivenCounts(int jobs, int triggers, int errorTriggers, int executing)
    {
        List<TriggerKeyDto> triggerKeys = DashboardComponentContext.TriggerKeys("nightly", triggers);
        HashSet<string> inError = [.. triggerKeys.Take(errorTriggers).Select(trigger => trigger.Name)];

        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._))
            .Returns(DashboardComponentContext.JobKeys("reports", jobs));
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._))
            .Returns(triggerKeys);
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, A<string>._, A<string>._))
            .ReturnsLazily((string _, string _, string name) => inError.Contains(name) ? "Error" : "Normal");
        A.CallTo(() => context.Api.GetCurrentlyExecutingJobs(A<string>._))
            .Returns([.. Enumerable.Range(1, executing).Select(Executing)]);
    }

    private static CurrentlyExecutingJobDto Executing(int index)
    {
        return new CurrentlyExecutingJobDto(
            new JobKeyDto("reports", "job-" + index),
            new TriggerKeyDto("nightly", "trigger-" + index),
            DashboardComponentContext.FiredAt,
            "fire-" + index);
    }
}
