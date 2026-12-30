using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Job Detail page's own actions and where focus goes around them.
/// </summary>
public class JobDetailPageTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();

        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(Job());
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>
    /// Each dialog is handed the control that opened it, which focus goes back to as it closes, and the heading, which
    /// focus goes to instead when a read has taken that control away by then. Without the control, focus goes back to
    /// whatever had it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is the
    /// page's heading or its body.
    /// </summary>
    [TestCase("Pause")]
    [TestCase("Delete")]
    public void EachDialogIsHandedTheControlThatOpenedIt(string opener)
    {
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
        page.WaitForAssertion(() => page.HasButton(opener).Should().BeTrue());
        string heading = page.Find("h1").ReferenceOf();
        string control = Button(page, opener).ReferenceOf();

        Button(page, opener).Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// A read still out as the page moves to another job is dropped when it answers: it would otherwise go on with the
    /// new job's key and write the first job over the second.
    /// </summary>
    [Test]
    public void AReadThatAnswersAfterThePageMovedToAnotherJobIsDropped()
    {
        TaskCompletionSource<JobDetailDto> firstRead = new();
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, new JobKeyDto("billing", "release-stale"), A<CancellationToken>._))
            .Returns(new ValueTask<JobDetailDto>(firstRead.Task));
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, new JobKeyDto("billing", "close-books"), A<CancellationToken>._))
            .Returns(Job() with { Name = "close-books", JobType = "Billing.CloseBooksJob" });
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
        page.Render(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "close-books"));
        page.WaitForAssertion(() => page.Markup.Should().Contain("Billing.CloseBooksJob"));
        int rendersSoFar = page.RenderCount;

        firstRead.SetResult(Job());

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the first read has answered"));
        page.Markup.Should().Contain("Billing.CloseBooksJob", "the page shows the job it is on");
        page.Markup.Should().NotContain("Quartz.Tests.AspNetCore.Support.DummyJob", "the first job's answer is dropped");
    }

    /// <summary>
    /// The first render reads the job once, and its triggers with it: the page read everything twice, once as it was
    /// initialized and once as its parameters were set, as Trigger Detail did before it.
    /// </summary>
    [Test]
    public void TheFirstRenderReadsTheJobOnce()
    {
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.HasButton("Pause").Should().BeTrue());
        A.CallTo(() => context.Api.GetJobDetail(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.GetTriggersOfJob(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The job's own job timeout, kept in its data, is shown as a property of the job; one with none says so with a
    /// dash (#4560).
    /// </summary>
    [TestCase("00:10:00", "00:10:00")]
    [TestCase("00:00:00", "None")]
    [TestCase(null, "—")]
    public void ThePageShowsTheJobsOwnJobTimeout(string? stored, string shown)
    {
        JobDataMap data = new();
        if (stored is not null)
        {
            data[SchedulerConstants.JobTimeout] = stored;
        }

        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(Job() with { JobDataMap = data });

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.Find("[data-testid=job-job-timeout]").TextContent.Should().Be(shown));
    }

    /// <summary>
    /// The read an action starts keeps the page on screen until it answers, as Refresh does: Pause the reader
    /// pressed stays where it was, and nothing else takes focus. Behind the spinner, on a store or a host that answers
    /// after a delay, the page and the control with it would leave the screen while the read is out, and focus would fall
    /// to the page's body as the page shrank.
    /// </summary>
    [Test]
    public void AnActionsReadKeepsTheJobOnScreenUntilItAnswers()
    {
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
        page.WaitForAssertion(() => page.HasButton("Pause").Should().BeTrue());
        Button(page, "Pause").Click();
        TaskCompletionSource<JobDetailDto> reread = new();
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<JobDetailDto>(reread.Task));
        int reads = Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetJobDetail));
        int focusedSoFar = context.Focused().Count;

        page.WaitForElement(".qz-pause-confirm").Click();

        page.WaitForAssertion(() => Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetJobDetail))
            .Should().BeGreaterThan(reads));
        page.FindAll(".qz-pause-dialog").Should().BeEmpty("the dialog closes as the read goes out");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.Markup.Should().Contain("Quartz.Tests.AspNetCore.Support.DummyJob", "the job stays until the new read arrives");
        page.HasButton("Pause").Should().BeTrue();
        context.Focused().Should().HaveCount(focusedSoFar, "focus stays on the Pause the dialog gave it back to");

        reread.SetResult(Job());

        page.WaitForAssertion(() => page.Markup.Should().Contain("Quartz.Tests.AspNetCore.Support.DummyJob"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The page leads with what a visitor comes for (maintainers/dashboard-ui.md): the job's triggers stand before its
    /// definition and its data map, where they were the last thing on the page, 1,858 px down. One element holds the
    /// blocks, and it is the page's main content.
    /// </summary>
    [Test]
    public void ThePageLeadsWithTheJobsTriggersBeforeItsDefinition()
    {
        A.CallTo(() => context.Api.GetTriggersOfJob(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.TriggerHeaders("billing", 1));

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.FindAll(".qz-job-triggers-table tbody tr").Should().ContainSingle());
        AngleSharp.Dom.IElement main = page.Find("[data-qz-main]");
        main.ClassList.Should().Contain("qz-detail-body");
        main.Children.Where(child => child.TagName == "H2").Select(heading => heading.TextContent.Trim())
            .Should().ContainInOrder("Associated triggers", "Definition", "JobDataMap", "Trigger with JobDataMap overrides");
        main.PreviousElementSibling!.ClassList.Should().Contain("qz-detail-actions", "the actions come after what they act on, and before the thing itself");
        string markup = page.Markup;
        markup.IndexOf("qz-job-triggers-table", StringComparison.Ordinal).Should()
            .BeLessThan(markup.IndexOf("<h2>Definition</h2>", StringComparison.Ordinal));
    }

    /// <summary>
    /// The page offers Pause while a trigger of the job is not paused and Resume while one is
    /// (maintainers/dashboard-ui.md), so both only for a job with some of each.
    /// </summary>
    [TestCase(TriggerState.Normal, TriggerState.Normal, true, false)]
    [TestCase(TriggerState.Paused, TriggerState.Paused, false, true)]
    [TestCase(TriggerState.Normal, TriggerState.Paused, true, true)]
    public void PauseAndResumeFollowTheJobsTriggers(TriggerState first, TriggerState second, bool pause, bool resume)
    {
        A.CallTo(() => context.Api.GetTriggersOfJob(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns([.. TestData.Dashboard.TriggerHeaders("billing", 1, first), .. TestData.Dashboard.TriggerHeaders("billing", 1, second, firstIndex: 2)]);

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.FindAll(".qz-job-triggers-table tbody tr").Should().HaveCount(2));
        List<string> actions = page.TextOfAll(".qz-detail-actions button");
        actions.Contains("Pause").Should().Be(pause);
        actions.Contains("Resume").Should().Be(resume);
        actions.Should().Contain("Trigger now").And.Contain("Delete", "which apply whatever the triggers' states");
    }

    /// <summary>
    /// Pausing the job takes Pause away once every trigger is paused, and resuming it takes Resume away: focus goes on
    /// to the button that took its place rather than fall to the page's body, where the next Tab starts the page again.
    /// </summary>
    [TestCase("Pause", "Resume", TriggerState.Normal, TriggerState.Paused)]
    [TestCase("Resume", "Pause", TriggerState.Paused, TriggerState.Normal)]
    public void FocusGoesOnToTheButtonThatTakesThePlaceOfTheOnePressed(string pressed, string takesItsPlace, TriggerState before, TriggerState after)
    {
        List<TriggerHeaderDto> triggers = TestData.Dashboard.TriggerHeaders("billing", 2, before);
        A.CallTo(() => context.Api.GetTriggersOfJob(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._))
            .ReturnsLazily(() => triggers);
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
        page.WaitForAssertion(() => page.TextOfAll(".qz-detail-actions button").Should().Contain(pressed).And.NotContain(takesItsPlace));
        string heading = page.Find("h1").ReferenceOf();
        string pressedButton = Button(page, pressed).ReferenceOf();
        int focusedSoFar = context.Focused().Count;

        triggers = TestData.Dashboard.TriggerHeaders("billing", 2, after);
        Button(page, pressed).Click();
        if (pressed == "Pause")
        {
            page.ConfirmPause();
        }

        page.WaitForAssertion(() => page.TextOfAll(".qz-detail-actions button").Should().Contain(takesItsPlace).And.NotContain(pressed));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1, "the page moves focus once, when the button that had it has gone"));
        context.LastFocused().Should().NotBe(pressedButton, "that button is gone").And.NotBe(heading, "the button that took its place is there to take it");
    }

    /// <summary>A job with no trigger, or a source that does not say their states, is offered both, as before.</summary>
    [Test]
    public void AJobWhoseTriggersStatesAreNotKnownIsOfferedPauseAndResume()
    {
        A.CallTo(() => context.Api.GetTriggersOfJob(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns([new TriggerHeaderDto("billing", "trigger-1", "Cron", "0/5 * * * * ?", State: null, ExecutionGroup: null)]);

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.FindAll(".qz-job-triggers-table tbody tr").Should().ContainSingle());
        page.TextOfAll(".qz-detail-actions button").Should().Contain("Pause").And.Contain("Resume");
    }

    /// <summary>
    /// A masked value of the job's data is in neither the map nor the override form (#4321), and triggering with the
    /// form untouched still sends it.
    /// </summary>
    [Test]
    public void AMaskedValueIsHiddenAndStillSentWithAnUntouchedOverride()
    {
        context.Options.MaskedJobDataKeys.Add("*password*");
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(Job() with { JobDataMap = new JobDataMap { ["DbPassword"] = "hunter2", ["user"] = "alice" } });
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.FindAll("[data-testid=job-data-masked]").Should().HaveCount(2));
        page.Markup.Should().NotContain("hunter2").And.Contain("alice");

        Button(page, "Trigger with overrides").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString("DbPassword") == "hunter2"),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    private static JobDetailDto Job() => new(
        "release-stale",
        "billing",
        "Quartz.Tests.AspNetCore.Support.DummyJob",
        Description: null,
        Durable: true,
        RequestsRecovery: false,
        ConcurrentExecutionDisallowed: false,
        PersistJobDataAfterExecution: false,
        JobDataMap: new JobDataMap());

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<JobDetail> page, string label)
    {
        return page.FindAll("button").Single(button => button.TextContent.Trim() == label);
    }

    /// <summary>
    /// A job that is not there is said so with the way to the listing and no Retry: asking again cannot bring it back,
    /// and Refresh is in the header for a reader who thinks otherwise. A read that failed for any other reason offers
    /// Retry, outlined, not in red.
    /// </summary>
    [Test]
    public void AJobThatIsNotThereOffersTheListingAndNoRetry()
    {
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("Job 'billing.gone' was not found."));

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "gone"));

        page.WaitForAssertion(() => page.Find("[data-testid=not-found]").TextContent.Should().Contain("Job 'billing.gone' was not found."));
        page.Find("[data-testid=page-header] h1").TextContent.Should().Be("Job not found", "the header says what the page is");
        page.Find("[data-testid=not-found] a").GetAttribute("href").Should().Be("quartz/jobs");
        page.FindAll(".qz-error-alert").Should().BeEmpty("a thing that is not there is not a failure");
        page.Find("[data-testid=not-found]").QuerySelectorAll("button").Should().BeEmpty("a retry cannot change a not found");
    }

    [Test]
    public void AReadThatFailsOffersAnOutlinedRetry()
    {
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the database went away"));

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.Find(".qz-error-alert button").TextContent.Trim().Should().Be("Retry"));
        page.Find(".qz-error-alert button").ClassList.Should().Contain("qz-button")
            .And.NotContain("qz-button-danger", "Retry is a way on, not a danger");
    }

    /// <summary>
    /// The detail pages share one header: the title with Refresh, the way back under it, then the key on the left with
    /// the state and the links grouped on the right, and the actions under them.
    /// </summary>
    [Test]
    public void TheKeyIsOnTheLeftAndTheStateAndTheLinksOnTheRight()
    {
        context.Navigate("/quartz/jobs/billing/release-stale?from=timeline&window=1h");

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.Find("[data-testid=detail-summary] .qz-detail-key .qz-key-badge").TextContent.Should().Contain("release-stale"));
        page.Find("[data-testid=page-header] h1").TextContent.Should().Be("Job Detail");
        page.Find("[data-testid=page-header] [data-testid=refresh]").Should().NotBeNull("Refresh is the header's");
        page.Find("[data-testid=page-header] .qz-page-header-below [data-testid=detail-back]").TextContent.Should().Be("Back to timeline",
            "the way back is under the title on every detail page");
        page.Find("[data-testid=detail-summary] .qz-detail-meta a").TextContent.Should().Be("View execution history");
        page.FindAll(".qz-detail-actions button").Select(static button => button.TextContent.Trim())
            .Should().Contain(["Pause", "Trigger now", "Delete"], "the actions have a row of their own under the summary");
    }

    /// <summary>
    /// The page's own danger action is outlined in red and filled on hover, as Shutdown is; its question's confirm stays
    /// solid. A page with nothing read yet says no "Last updated", where it said "n/a", and keeps Refresh.
    /// </summary>
    [Test]
    public void DeleteIsOutlinedAndANotFoundSaysNoLastUpdated()
    {
        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => Button(page, "Delete").ClassList.Should().Contain("qz-button-danger-outline")
            .And.NotContain("qz-button-danger"));

        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("Job 'billing.gone' was not found."));
        IRenderedComponent<JobDetail> gone = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "gone"));

        gone.WaitForAssertion(() => gone.Find("[data-testid=not-found]").Should().NotBeNull());
        gone.Find(".qz-last-updated").TextContent.Should().NotContain("Last updated", "nothing was read, so there is no time to give");
        gone.Find("[data-testid=refresh]").Should().NotBeNull();
    }
}
