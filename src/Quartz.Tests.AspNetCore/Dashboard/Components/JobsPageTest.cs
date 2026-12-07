using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Jobs page: what a failed action and a failed reload leave on it, and what a second click sends.
/// </summary>
public class JobsPageTest
{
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
    /// A failed action leaves the page it was taken from as it was: the toast and the Action Log say why.
    /// </summary>
    /// <remarks>
    /// The listing was read and is still true; only the pause failed. Replacing it with the error and its
    /// Retry button took away the page the reader was acting on, to repeat what the toast already said.
    /// </remarks>
    [Test]
    public void AFailedPauseLeavesTheListingAndRaisesAToast()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._))
            .Throws(new InvalidOperationException("the store is not answering"));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("the store is not answering");
            page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
                "the listing was read and is still true; only the pause failed");
            page.FindAll(".qz-error-alert").Should().BeEmpty("the toast is the report, not an error in place of the page");
        });
    }

    /// <summary>
    /// A read that fails once the listing has been read keeps it, marked stale beside the time it was read,
    /// rather than putting the error in its place.
    /// </summary>
    [Test]
    public void AFailedReloadKeepsTheListingAndMarksItStale()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        // The resume answers; the read of the listing after it does not.
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Resume").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("Resumed job reports.job-1.");
            page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
                "the listing stays until a new one arrives");
            page.FindAll(".qz-error-alert").Should().BeEmpty("a page with a listing to show is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the store is not answering");
        });
    }

    /// <summary>
    /// The confirm dialog closes as soon as it is confirmed, before the call returns, so a second click on
    /// Confirm sends nothing.
    /// </summary>
    /// <remarks>
    /// It stayed open with Confirm live until the call returned, so a second click deleted again and logged a
    /// second entry. The second click is sent as the dialog's own confirmation: over a slow connection, a
    /// double click's second event reaches the page before the browser has drawn the dialog closed.
    /// </remarks>
    [Test]
    public async Task ASecondConfirmSendsNothing()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 1));
        TaskCompletionSource deleting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<string>._, A<string>._))
            .Returns(deleting.Task);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        Button(page, "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        Task secondClick = page.InvokeAsync(() => page.FindComponent<ConfirmDialog>().Instance.OnConfirm.InvokeAsync());

        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.DeleteJob(A<string>._, A<string>._, A<string>._))
                .MustHaveHappenedOnceExactly();
            page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes as soon as it is confirmed, while the call is out");
        });

        deleting.SetResult();
        await secondClick;

        page.WaitForAssertion(() => context.ActionLog.GetLatest(10).Should().ContainSingle(
            "one delete was sent, so one is recorded"));
    }

    /// <summary>
    /// <em>Trigger now</em> and <em>Trigger group</em> are disabled while their request is out, so a double
    /// click fires the job, or every job in the group, once.
    /// </summary>
    [TestCase("Trigger now")]
    [TestCase("Trigger group")]
    public void ATriggerButtonIsDisabledWhileItsRequestIsOut(string label)
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 1));
        TaskCompletionSource triggering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<string>._, A<string>._))
            .Returns(triggering.Task);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        Button(page, label).Click();

        page.WaitForAssertion(() => Button(page, label).HasAttribute("disabled").Should().BeTrue(
            "its request is still out, and a second click would fire again"));

        triggering.SetResult();

        page.WaitForAssertion(() => Button(page, label).HasAttribute("disabled").Should().BeFalse("the request has answered"));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<string>._, A<string>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The listing scrolls inside its card when the card is narrower than its columns, as on a phone, rather
    /// than giving the key nothing and running its actions off the card's edge.
    /// </summary>
    [Test]
    public void TheListingScrollsInsideItsCard()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 1));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.WaitForAssertion(() => page.FindAll(".qz-section > .qz-table-scroll > table.qz-jobs-table").Should().ContainSingle());
    }

    /// <summary>
    /// The read an action starts keeps the listing on screen until it answers: the row's Pause, which the reader
    /// pressed, stays where it was.
    /// </summary>
    /// <remarks>
    /// The read put the spinner in the listing's place. A page is drawn at the first wait of the handler that changed
    /// it, so on a store that answers the action at once and the read after a delay, the listing and the button with
    /// it left the screen while the read was out, and focus fell to the page's body.
    /// </remarks>
    [Test]
    public void AnActionsReadKeepsTheListingOnScreenUntilItAnswers()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(2));
        TaskCompletionSource<List<JobKeyDto>> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).Returns(reread.Task);

        Button(page, "Pause").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._))
            .MustHaveHappenedTwiceExactly());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
            "the listing stays until the new one arrives");
        page.TextOfAll("button").Should().Contain("Pause");

        reread.SetResult(DashboardComponentContext.JobKeys("reports", 1));

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The spinner stays for a page with nothing read to show: the first read puts it up until it answers.
    /// </summary>
    [Test]
    public void TheFirstReadShowsTheSpinner()
    {
        TaskCompletionSource<List<JobKeyDto>> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).Returns(first.Task);

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll(".qz-loading-spinner").Should().ContainSingle("there is nothing read to show yet");

        first.SetResult(DashboardComponentContext.JobKeys("reports", 2));

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// Choosing a time zone draws the time the listing was read again in it, and reads nothing.
    /// </summary>
    /// <remarks>
    /// The zone picker raised the scheduler-changed event, so the page emptied its listing and read it again,
    /// though only the formatting had changed. Told only that, a page that did not draw again would go on showing
    /// the time in the zone left.
    /// </remarks>
    [Test]
    public void AZoneChangeRedrawsTheTimeTheListingWasReadAndReadsNothing()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        IRenderedComponent<DashboardLayout> layout = context.RenderInLayout<Jobs>();
        layout.WaitForAssertion(() => layout.Find(".qz-last-updated").TextContent.Should().Contain("Last updated: 14:23:00"));

        layout.Find("#qz-timezone-select").Change(DashboardComponentContext.ZoneNineHoursAhead.Id);

        layout.WaitForAssertion(() => layout.Find(".qz-last-updated").TextContent.Should().Contain("Last updated: 23:23:00",
            "the time the listing was read is drawn again in the zone chosen"));
        layout.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"]);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A row's Delete is handed to its dialog, which gives focus back to it as it closes, with the listing, which focus
    /// goes to instead when the button has left the page by then. Without the button, focus goes back to whatever had
    /// it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is the page's heading
    /// or its body.
    /// </summary>
    [Test]
    public void TheDeleteDialogIsHandedTheControlThatOpenedIt()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        string listing = page.Find("[data-testid=job-results]").ReferenceOf();

        // Read off the control's first render, the only one that carries its reference.
        string control = RowButton(page, "reports.job-1", "Delete").ReferenceOf();

        RowButton(page, "reports.job-1", "Delete").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, listing));
    }

    /// <summary>
    /// A row's Delete closes its dialog before the call, so focus goes back to the row's button, and the read after it
    /// takes the row away with the button: focus goes on to the listing rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingARowsDeleteMovesFocusToTheListingOnceItsRowHasGone()
    {
        List<JobKeyDto> listed = DashboardComponentContext.JobKeys("reports", 3);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<JobKeyDto>>([.. listed]));
        TaskCompletionSource deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.DeleteJob(DashboardComponentContext.SchedulerName, "reports", "job-2")).Returns(deleted.Task);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        string listing = page.Find("[data-testid=job-results]").ReferenceOf();
        RowButton(page, "reports.job-2", "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        listed.RemoveAt(1);
        deleted.SetResult();

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-3"]));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// The rows are keyed by their job, so a job an action's read lists above the others gets a row of its own, whose
    /// Delete its dialog is handed. Drawn again in place, as a read draws a listing it keeps on screen, each row would
    /// show the job listed above the one it was drawn for: the new job's Delete would be one recorded for another job,
    /// and every other row's dialog would give focus back to the row above its own.
    /// </summary>
    [Test]
    public void AJobAReadListsAboveTheOthersHandsItsDialogItsOwnControl()
    {
        List<JobKeyDto> listed = DashboardComponentContext.JobKeys("reports", 2, firstIndex: 2);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<JobKeyDto>>([.. listed]));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-2", "reports.job-3"]));
        listed.InsertRange(0, DashboardComponentContext.JobKeys("reports", 1));
        RowButton(page, "reports.job-2", "Pause").Click();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2", "reports.job-3"]));

        // Only a row drawn for the new job carries a reference: one drawn again in place does not.
        string newRowsDelete = RowButton(page, "reports.job-1", "Delete").ReferenceOf();
        RowButton(page, "reports.job-1", "Delete").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        page.Find(".qz-confirm-dialog p").TextContent.Should().Contain("reports.job-1");
        context.LastDialogOpened().ReturnFocus.Should().Be(newRowsDelete);
    }

    /// <summary>
    /// A read that answers after a newer one is dropped. The listing stays on screen while an action's read is out, so a
    /// reader can take another action before the read a Pause started answers, and that read, the older, would write the
    /// jobs as they were before the newer read's.
    /// </summary>
    [Test]
    public async Task AnActionsReadThatAnswersAfterANewerActionsReadIsDropped()
    {
        List<JobKeyDto> listed = DashboardComponentContext.JobKeys("reports", 3);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<JobKeyDto>>([.. listed]));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2", "reports.job-3"]));
        TaskCompletionSource<List<JobKeyDto>> pausesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).Returns(pausesRead.Task).Once();

        // The Pause's handler is done once the Pause and the read after it are.
        Task paused = RowButton(page, "reports.job-1", "Pause").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).MustHaveHappenedTwiceExactly());

        // Another reader deletes job-2, and this reader's Resume reads the listing without it.
        listed.RemoveAt(1);
        await RowButton(page, "reports.job-3", "Resume").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-3"]));

        pausesRead.SetResult(DashboardComponentContext.JobKeys("reports", 3));
        await paused;

        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-3"],
            "the Pause's read was taken before the Resume's, which wrote the listing");
    }

    /// <summary>
    /// A read still out as the reader switches scheduler is dropped when it answers: a Delete's read wrote the jobs of the
    /// scheduler left under the one switched to, and moved focus to that listing.
    /// </summary>
    [Test]
    public async Task ADeletesReadThatAnswersAfterASchedulerSwitchIsDropped()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 3));
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.GetJobKeys("other", A<string?>._)).Returns(DashboardComponentContext.JobKeys("billing", 1));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(3));
        TaskCompletionSource<List<JobKeyDto>> deletesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJobKeys(DashboardComponentContext.SchedulerName, A<string?>._)).Returns(deletesRead.Task).Once();
        RowButton(page, "reports.job-2", "Delete").Click();

        // The dialog's Confirm is done once the Delete and the read after it are.
        Task deleted = page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetJobKeys(DashboardComponentContext.SchedulerName, A<string?>._))
            .MustHaveHappenedTwiceExactly());

        await page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "other");
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["billing.job-1"]));
        int focusedSoFar = context.Focused().Count;

        deletesRead.SetResult([.. DashboardComponentContext.JobKeys("reports", 1), .. DashboardComponentContext.JobKeys("reports", 1, firstIndex: 3)]);
        await deleted;

        page.TextOfAll(".qz-key-badge-value").Should().Equal(["billing.job-1"], "the page shows the jobs of the scheduler it is on");
        context.Focused().Should().HaveCount(focusedSoFar, "the reader has moved on to another scheduler, and the Delete's read wrote nothing");
    }

    /// <summary>
    /// <em>Pause group</em> pauses the group in one call rather than a call per job, so the group's header,
    /// which reads the group's own pause, then says Paused (#4319).
    /// </summary>
    [Test]
    public void PauseGroupPausesTheGroupInOneCallAndItsHeaderThenReadsPaused()
    {
        GivenJobs([.. DashboardComponentContext.JobKeys("reports", 2), .. DashboardComponentContext.JobKeys("reports-archive", 3)]);
        bool paused = false;
        A.CallTo(() => context.Api.IsJobGroupPaused(A<string>._, "reports")).ReturnsLazily(() => paused);
        A.CallTo(() => context.Api.PauseJobGroup(A<string>._, A<string>._)).Invokes(() => paused = true);
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Normal"));

        GroupButton(page, "reports", "Pause group").Click();

        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Paused",
            "the header reads the group's own pause, which only a pause of the group writes"));
        A.CallTo(() => context.Api.PauseJobGroup(A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseJobGroup(DashboardComponentContext.SchedulerName, "reports")).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be("Paused job group reports.");
        context.ActionLog.GetLatest(10).Should().ContainSingle("one click is one entry")
            .Which.Should().BeEquivalentTo(
                new { Action = "PausedJobGroup", Target = "reports", Succeeded = true, Message = (string?) null },
                options => options.ExcludingMissingMembers());
    }

    /// <summary>
    /// <em>Resume group</em> resumes the group in one call, which lifts a group pause however it was made,
    /// so a group paused through the scheduler's own API then reads Normal (#4319).
    /// </summary>
    [Test]
    public void ResumeGroupResumesTheGroupInOneCallAndItsHeaderThenReadsNormal()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        bool paused = true;
        A.CallTo(() => context.Api.IsJobGroupPaused(A<string>._, "reports")).ReturnsLazily(() => paused);
        A.CallTo(() => context.Api.ResumeJobGroup(A<string>._, A<string>._)).Invokes(() => paused = false);
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Paused"));

        GroupButton(page, "reports", "Resume group").Click();

        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Normal",
            "resuming every job leaves a pause of the group in place; resuming the group lifts it"));
        A.CallTo(() => context.Api.ResumeJobGroup(DashboardComponentContext.SchedulerName, "reports")).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be("Resumed job group reports.");
        context.ActionLog.GetLatest(10).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(
                new { Action = "ResumedJobGroup", Target = "reports", Succeeded = true, Message = (string?) null },
                options => options.ExcludingMissingMembers());
    }

    /// <summary>
    /// A group pause that fails says so as every other action does, with a toast and one Action Log entry.
    /// </summary>
    [Test]
    public void AFailedGroupPauseRaisesAToastAndRecordsTheFailure()
    {
        GivenJobs(DashboardComponentContext.JobKeys("reports", 2));
        A.CallTo(() => context.Api.PauseJobGroup(A<string>._, A<string>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        GroupButton(page, "reports", "Pause group").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("the store is not answering"));
        context.ActionLog.GetLatest(10).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(
                new { Action = "PausedJobGroup", Target = "reports", Succeeded = false, Message = "the store is not answering" },
                options => options.ExcludingMissingMembers());
    }

    /// <summary>
    /// <em>Trigger group</em> stays a loop, a scheduler having no group-level trigger: it fires each job of the
    /// group it names, not of the groups that merely contain the name, and says how many in one entry.
    /// </summary>
    [Test]
    public void TriggerGroupFiresEachJobOfTheGroupItNamesAndNotOfTheOnesThatMerelyContainIt()
    {
        GivenJobs([.. DashboardComponentContext.JobKeys("reports", 2), .. DashboardComponentContext.JobKeys("reports-archive", 3)]);
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        GroupButton(page, "reports", "Trigger group").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered 2 job(s) in group reports."));
        A.CallTo(() => context.Api.TriggerJob(DashboardComponentContext.SchedulerName, "reports", A<string>._)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => context.Api.TriggerJob(A<string>._, "reports-archive", A<string>._)).MustNotHaveHappened();
        context.ActionLog.GetLatest(10).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(
                new { Action = "TriggeredJobGroup", Target = "reports", Message = "2 job(s)" },
                options => options.ExcludingMissingMembers());
    }

    /// <summary>The state the header of <paramref name="group" />'s section reads.</summary>
    private static string? GroupState(IRenderedComponent<Jobs> page, string group)
    {
        return Section(page, group).QuerySelector(".qz-row .qz-state-indicator")?.GetAttribute("title");
    }

    /// <summary>The group button of that label in <paramref name="group" />'s section.</summary>
    private static IElement GroupButton(IRenderedComponent<Jobs> page, string group, string label)
    {
        return Section(page, group).QuerySelectorAll(".qz-group-actions button").First(button => button.TextContent.Trim() == label);
    }

    private static IElement Section(IRenderedComponent<Jobs> page, string group)
    {
        return page.FindAll("section.qz-section").Single(section => section.QuerySelector("h2")?.TextContent.Trim() == group);
    }

    /// <summary>The button of that label in the row of the job with that key.</summary>
    private static IElement RowButton(IRenderedComponent<Jobs> page, string job, string label)
    {
        return page.FindAll("tr.qz-row-link")
            .Single(row => row.QuerySelector(".qz-key-badge-value")?.TextContent.Trim() == job)
            .QuerySelectorAll("td.qz-col-actions button")
            .First(button => button.TextContent.Trim() == label);
    }

    private static IElement Button(IRenderedComponent<Jobs> page, string label)
    {
        return page.FindAll("button").First(button => button.TextContent.Trim() == label);
    }

    private void GivenJobs(IReadOnlyList<JobKeyDto> jobs)
    {
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).Returns([.. jobs]);
    }
}
