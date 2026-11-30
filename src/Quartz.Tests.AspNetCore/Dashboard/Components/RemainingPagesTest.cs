using System.Reflection;
using System.Text.Json;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;

using CalendarsPage = Quartz.Dashboard.Components.Pages.Calendars;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The pages whose own logic is small enough not to earn a file of their own, rendered and pinned where
/// they say something.
/// </summary>
public class RemainingPagesTest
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
        context.ActionLog.Record(DashboardComponentContext.SchedulerName, "PauseJob", "reports.job-1", succeeded: true);
        for (int index = 0; index < 100; index++)
        {
            context.ActionLog.Record("other", "PauseJob", "elsewhere.job-" + index, succeeded: true);
        }

        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        page.FindAll("tbody td").Select(cell => cell.TextContent).Should().Contain("reports.job-1",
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
    /// An interrupt that failed says so in a toast, as a failed action on every other page does.
    /// </summary>
    /// <remarks>
    /// It raised none. The failure set an error on the page, which the refresh a second later cleared, so the
    /// reader was never told.
    /// </remarks>
    [Test]
    public void AnInterruptThatFailedRaisesAToast()
    {
        GivenRunningJob();
        A.CallTo(() => context.Api.InterruptJob(A<string>._, "reports", "job-1"))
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
    /// A job's page disables both of its trigger buttons while a trigger is out, so a double click fires the
    /// job once.
    /// </summary>
    [Test]
    public void TriggeringAJobFromItsPageIsDisabledWhileTheRequestIsOut()
    {
        GivenJob();
        TaskCompletionSource triggering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<string>._, A<string>._))
            .Returns(triggering.Task);
        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Trigger now").Click();

        page.WaitForAssertion(() => page.FindAll("button")
            .Where(button => button.TextContent.Trim() is "Trigger now" or "Trigger with overrides")
            .Should().HaveCount(2).And.OnlyContain(button => button.HasAttribute("disabled"),
                "both fire the same job, and its trigger is still out"));

        triggering.SetResult();

        page.WaitForAssertion(() => page.FindAll("button").First(button => button.TextContent.Trim() == "Trigger now")
            .HasAttribute("disabled").Should().BeFalse("the request has answered"));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<string>._, A<string>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The read an action starts keeps the job's page on screen until it answers: Pause, which the reader pressed,
    /// stays where it was, with the job's triggers.
    /// </summary>
    /// <remarks>
    /// The read emptied the page and put the spinner in its place. A page is drawn at the first wait of the handler
    /// that changed it, so on a store that answers the action at once and the read after a delay, the page and the
    /// button with it left the screen while the read was out, and focus fell to the page's body.
    /// </remarks>
    [Test]
    public void AnActionsReadKeepsTheJobOnScreenUntilItAnswers()
    {
        GivenJob();
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "nightly.trigger-1"]));
        TaskCompletionSource<JobDetailDto> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJob(A<string>._, A<string>._, A<string>._)).Returns(reread.Task);

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "nightly.trigger-1"],
            "the job and its triggers stay until the new read arrives");
        page.TextOfAll("button").Should().Contain("Pause");

        reread.SetResult(Job("job-1"));

        page.WaitForAssertion(() => page.FindAll(".qz-loading-spinner").Should().BeEmpty());
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "nightly.trigger-1"]);
    }

    /// <summary>
    /// The spinner stays for a job's page opened on another job, while it reads that one: the job on screen is not
    /// the one asked for.
    /// </summary>
    [Test]
    public void AJobsPageOpenedOnAnotherJobShowsTheSpinner()
    {
        GivenJob();
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Contain("reports.job-1"));
        TaskCompletionSource<JobDetailDto> other = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJob(A<string>._, "reports", "job-2")).Returns(other.Task);

        page.Render(parameters => parameters.Add(x => x.Name, "job-2"));

        page.WaitForAssertion(() => page.FindAll(".qz-loading-spinner").Should().ContainSingle("the job on screen is not the one asked for"));

        other.SetResult(Job("job-2"));

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Contain("reports.job-2"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The read an action starts keeps the trigger's page on screen until it answers: Pause, which the reader pressed,
    /// stays where it was.
    /// </summary>
    /// <remarks>
    /// The read put the spinner in the page's place. A page is drawn at the first wait of the handler that changed it,
    /// so on a store that answers the action at once and the read after a delay, the page and the button with it left
    /// the screen while the read was out, and focus fell to the page's body.
    /// </remarks>
    [Test]
    public void AnActionsReadKeepsTheTriggerOnScreenUntilItAnswers()
    {
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(Trigger());
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggerDetail> page = context.Render<TriggerDetail>(parameters => parameters
            .Add(x => x.Group, "nightly")
            .Add(x => x.Name, "trigger-1"));
        page.WaitForAssertion(() => page.TextOfAll(".qz-state-label").Should().Equal(["Normal"]));
        TaskCompletionSource<TriggerDetailDto> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(reread.Task);

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1"], "the trigger stays until the new read arrives");
        page.TextOfAll("button").Should().Contain("Pause");

        A.CallTo(() => context.Api.GetTriggerState(A<string>._, "nightly", "trigger-1")).Returns("Paused");
        reread.SetResult(Trigger());

        page.WaitForAssertion(() => page.TextOfAll(".qz-state-label").Should().Equal(["Paused"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The read a delete starts keeps the calendars on screen until it answers, and then lists those that are left.
    /// </summary>
    /// <remarks>
    /// The read emptied the listing and put the spinner in its place. A page is drawn at the first wait of the handler
    /// that changed it, so on a store that answers the delete at once and the read after a delay, the listing left the
    /// screen while the read was out, and focus fell to the page's body.
    /// </remarks>
    [Test]
    public void ADeletesReadKeepsTheCalendarsOnScreenUntilItAnswers()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Returns(["holidays", "weekends"]);
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["holidays", "weekends"]));
        TaskCompletionSource<List<string>> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Returns(reread.Task);

        page.FindAll(".qz-list-item-actions button").First().Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays")).MustHaveHappenedOnceExactly());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-list-item-main a").Should().Equal(["holidays", "weekends"], "the names stay until the new ones arrive");

        reread.SetResult(["weekends"]);

        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["weekends"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// Job Detail's Delete question is handed Delete, which focus goes back to as it closes, and the heading, which focus
    /// goes to instead when a read has taken the button away by then. Without the button, focus goes back to whatever
    /// had it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is the page's
    /// heading or its body.
    /// </summary>
    [Test]
    public void JobDetailsDeleteDialogIsHandedTheControlThatOpenedIt()
    {
        GivenJob();
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        string heading = page.Find("h1").ReferenceOf();
        string control = Action(page, "Delete").ReferenceOf();

        Action(page, "Delete").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// Trigger Detail's Unschedule question is handed Unschedule and the heading, as Job Detail's Delete is.
    /// </summary>
    [Test]
    public void TriggerDetailsUnscheduleDialogIsHandedTheControlThatOpenedIt()
    {
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(Trigger());
        IRenderedComponent<TriggerDetail> page = RenderTriggerDetail("trigger-1");
        string heading = page.Find("h1").ReferenceOf();
        string control = Action(page, "Unschedule").ReferenceOf();

        Action(page, "Unschedule").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// Calendar Detail's Delete question is handed Delete calendar and the heading, as Job Detail's Delete is.
    /// </summary>
    [Test]
    public void CalendarDetailsDeleteDialogIsHandedTheControlThatOpenedIt()
    {
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays")).Returns(Calendar("Holidays off"));
        IRenderedComponent<CalendarDetail> page = RenderCalendarDetail("holidays");
        string heading = page.Find("h1").ReferenceOf();
        string control = Action(page, "Delete calendar").ReferenceOf();

        Action(page, "Delete calendar").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// The Calendars listing hands a row's Delete to its dialog with the listing, which focus goes to instead when the
    /// row has gone by the time the dialog closes.
    /// </summary>
    [Test]
    public void TheCalendarsDeleteDialogIsHandedTheControlThatOpenedIt()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Returns(["holidays", "weekends"]);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        string control = CalendarRowDelete(page, "weekends").ReferenceOf();

        CalendarRowDelete(page, "weekends").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, listing));
    }

    /// <summary>
    /// A row's Delete closes its dialog before the call, so focus goes back to the row's button, and the read after it
    /// takes the row away with the button: focus goes on to the listing rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingACalendarsDeleteMovesFocusToTheListingOnceItsRowHasGone()
    {
        List<string> listed = ["holidays", "weekends"];
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).ReturnsLazily(() => Task.FromResult<List<string>>([.. listed]));
        TaskCompletionSource deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays")).Returns(deleted.Task);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        CalendarRowDelete(page, "holidays").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        listed.RemoveAt(0);
        deleted.SetResult();

        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["weekends"]));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// A delete whose read after it fails puts the error in the listing's place, which takes the row's Delete away with
    /// the rows, so focus goes on to the listing then too, rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ADeleteWhoseReadFailsMovesFocusToTheListing()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Returns(Task.FromResult<List<string>>(["holidays", "weekends"]));
        TaskCompletionSource deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, "holidays")).Returns(deleted.Task);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        CalendarRowDelete(page, "holidays").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Throws(new InvalidOperationException("the store is not answering"));
        deleted.SetResult();

        page.WaitForAssertion(() => page.Markup.Should().Contain("the store is not answering"));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// A read that answers after a newer one is dropped. The listing and the form stay on screen while a delete's read is
    /// out, so a reader can save a calendar before it answers, and the delete's read, the older, would take the saved
    /// calendar off the listing and move focus to it.
    /// </summary>
    [Test]
    public async Task ADeletesReadThatAnswersAfterASavesReadIsDropped()
    {
        List<string> listed = ["holidays", "weekends"];
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).ReturnsLazily(() => Task.FromResult<List<string>>([.. listed]));
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.AddCalendar(A<string>._, A<AddCalendarRequest>._)).Returns(Task.CompletedTask);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["holidays", "weekends"]));
        TaskCompletionSource<List<string>> deletesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).Returns(deletesRead.Task).Once();
        CalendarRowDelete(page, "holidays").Click();

        // The dialog's Confirm is done once the delete and the read after it are.
        Task deleted = page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).MustHaveHappenedTwiceExactly());
        int focusedSoFar = context.Focused().Count;

        listed.Remove("holidays");
        listed.Insert(0, "month-end");
        page.Find("#calendar-name").Change("month-end");
        await page.FindAll("button").First(button => button.TextContent.Trim() == "Save calendar").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["month-end", "weekends"]));

        deletesRead.SetResult(["weekends"]);
        await deleted;

        page.TextOfAll(".qz-list-item-main a").Should().Equal(["month-end", "weekends"],
            "the delete's read was taken before the save's, which wrote the listing");
        context.Focused().Should().HaveCount(focusedSoFar, "the reader has moved on to the form, and the delete's read wrote nothing");
    }

    /// <summary>
    /// The calendars are keyed by name, so a calendar a read lists above the others gets a row of its own, whose Delete
    /// its dialog is handed. Drawn again in place, the row would be one recorded for another calendar.
    /// </summary>
    [Test]
    public void ACalendarAReadListsAboveTheOthersHandsItsDialogItsOwnControl()
    {
        List<string> listed = ["weekends", "year-end"];
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._)).ReturnsLazily(() => Task.FromResult<List<string>>([.. listed]));
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<CalendarsPage> page = context.Render<CalendarsPage>();
        listed.Remove("year-end");
        listed.Insert(0, "holidays");
        CalendarRowDelete(page, "year-end").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.TextOfAll(".qz-list-item-main a").Should().Equal(["holidays", "weekends"]));

        // Only a row drawn for the new calendar carries a reference: one drawn again in place does not.
        string newRowsDelete = CalendarRowDelete(page, "holidays").ReferenceOf();
        CalendarRowDelete(page, "holidays").Click();

        page.WaitForAssertion(() => page.Find(".qz-confirm-dialog p").TextContent.Should().Contain("holidays"));
        context.LastDialogOpened().ReturnFocus.Should().Be(newRowsDelete);
    }

    /// <summary>
    /// The first render reads the job once, with its triggers, and shows the spinner until that read answers. The page
    /// read everything twice, once as it was initialized and once as its parameters were set, which Blazor does on the
    /// first render too.
    /// </summary>
    [Test]
    public void TheFirstRenderReadsTheJobOnce()
    {
        TaskCompletionSource<JobDetailDto> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJob(A<string>._, A<string>._, A<string>._)).Returns(first.Task);
        A.CallTo(() => context.Api.GetJobTriggers(A<string>._, A<string>._, A<string>._))
            .Returns([new TriggerHeaderDto("nightly", "trigger-1")]);

        IRenderedComponent<JobDetail> page = RenderJobDetail();

        page.FindAll(".qz-loading-spinner").Should().ContainSingle("there is nothing read to show yet");
        first.SetResult(Job("job-1"));
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "nightly.trigger-1"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
        A.CallTo(() => context.Api.GetJob(A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.GetJobTriggers(A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The first render reads the trigger once, with its state, and shows the spinner until that read answers.
    /// </summary>
    [Test]
    public void TheFirstRenderReadsTheTriggerOnce()
    {
        TaskCompletionSource<TriggerDetailDto> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(first.Task);

        IRenderedComponent<TriggerDetail> page = RenderTriggerDetail("trigger-1");

        page.FindAll(".qz-loading-spinner").Should().ContainSingle("there is nothing read to show yet");
        first.SetResult(Trigger());
        page.WaitForAssertion(() => page.Markup.Should().Contain("Every night"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
        A.CallTo(() => context.Api.GetTrigger(A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The first render reads the calendar once, and shows the spinner until that read answers.
    /// </summary>
    [Test]
    public void TheFirstRenderReadsTheCalendarOnce()
    {
        TaskCompletionSource<CalendarDetailDto> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays")).Returns(first.Task);

        IRenderedComponent<CalendarDetail> page = RenderCalendarDetail("holidays");

        page.FindAll(".qz-loading-spinner").Should().ContainSingle("there is nothing read to show yet");
        first.SetResult(Calendar("Holidays off"));
        page.WaitForAssertion(() => page.Markup.Should().Contain("Holidays off"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
        A.CallTo(() => context.Api.GetCalendar(A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The read an action starts is dropped when it answers after the page has moved to another job. The page stays on
    /// screen while that read is out, so a reader can move on before it answers, and the read went on with the new job's
    /// key: it wrote the first job, with the second job's triggers, over the second.
    /// </summary>
    [Test]
    public void AReadThatAnswersAfterThePageMovedToAnotherJobIsDropped()
    {
        GivenJob();
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.GetJob(A<string>._, "reports", "job-2")).Returns(Job("job-2") with { JobType = "Billing.CloseBooksJob" });
        A.CallTo(() => context.Api.GetJobTriggers(A<string>._, "reports", "job-2")).Returns([new TriggerHeaderDto("monthly", "trigger-9")]);
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "nightly.trigger-1"]));
        TaskCompletionSource<JobDetailDto> pausesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetJob(A<string>._, "reports", "job-1")).Returns(pausesRead.Task);
        int readsSoFar = Calls(nameof(IQuartzApiClient.GetJob));
        Action(page, "Pause").Click();
        page.WaitForAssertion(() => Calls(nameof(IQuartzApiClient.GetJob)).Should().Be(readsSoFar + 1, "the Pause's read is out"));

        page.Render(parameters => parameters.Add(x => x.Name, "job-2"));
        page.WaitForAssertion(() => page.Markup.Should().Contain("Billing.CloseBooksJob"));
        int rendersSoFar = page.RenderCount;
        pausesRead.SetResult(Job("job-1"));

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the Pause's read has answered"));
        page.Markup.Should().Contain("Billing.CloseBooksJob", "the page shows the job it is on");
        page.Markup.Should().NotContain("Quartz.Tests.AspNetCore.Support.DummyJob", "the first job's answer is dropped");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-2", "monthly.trigger-9"]);
    }

    /// <summary>
    /// The read an action starts is dropped when it answers after the page has moved to another trigger, as Job Detail's
    /// is: it went on with the new trigger's key, and wrote the first trigger with the second trigger's state.
    /// </summary>
    [Test]
    public void AReadThatAnswersAfterThePageMovedToAnotherTriggerIsDropped()
    {
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(Trigger());
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-2"))
            .Returns(new TriggerDetailDto(JsonSerializer.SerializeToElement(new { TriggerType = "Cron", Description = "Every noon" })));
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, "nightly", "trigger-2")).Returns("Paused");
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggerDetail> page = RenderTriggerDetail("trigger-1");
        page.WaitForAssertion(() => page.Markup.Should().Contain("Every night"));
        TaskCompletionSource<TriggerDetailDto> pausesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTrigger(A<string>._, "nightly", "trigger-1")).Returns(pausesRead.Task);
        int readsSoFar = Calls(nameof(IQuartzApiClient.GetTrigger));
        Action(page, "Pause").Click();
        page.WaitForAssertion(() => Calls(nameof(IQuartzApiClient.GetTrigger)).Should().Be(readsSoFar + 1, "the Pause's read is out"));

        page.Render(parameters => parameters.Add(x => x.Name, "trigger-2"));
        page.WaitForAssertion(() => page.Markup.Should().Contain("Every noon"));
        int rendersSoFar = page.RenderCount;
        pausesRead.SetResult(Trigger());

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the Pause's read has answered"));
        page.Markup.Should().Contain("Every noon", "the page shows the trigger it is on");
        page.Markup.Should().NotContain("Every night", "the first trigger's answer is dropped");
    }

    /// <summary>
    /// A read still out as the page moves to another calendar is dropped when it answers, and leaves the spinner up for
    /// the newer read: it wrote the first calendar's rows beside the second's, and took the spinner away while the
    /// second calendar was still being read.
    /// </summary>
    [Test]
    public async Task AReadThatAnswersAfterThePageMovedToAnotherCalendarIsDropped()
    {
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays")).Returns(Calendar("Holidays off"));
        IRenderedComponent<CalendarDetail> page = RenderCalendarDetail("holidays");
        page.WaitForAssertion(() => page.Markup.Should().Contain("Holidays off"));
        TaskCompletionSource<CalendarDetailDto> stale = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<CalendarDetailDto> weekends = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "holidays")).Returns(stale.Task);
        A.CallTo(() => context.Api.GetCalendar(A<string>._, "weekends")).Returns(weekends.Task);

        // Another scheduler: the page reads the calendar again, and moves to another before that read answers.
        await page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "other");
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetCalendar("other", "holidays")).MustHaveHappenedOnceExactly());
        page.Render(parameters => parameters.Add(x => x.CalendarName, "weekends"));
        int rendersSoFar = page.RenderCount;
        stale.SetResult(Calendar("Holidays off"));

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the read for the scheduler change has answered"));
        page.FindAll(".qz-loading-spinner").Should().ContainSingle("the calendar the page is on is still being read");
        page.Markup.Should().NotContain("Holidays off", "the first calendar's answer is dropped");

        weekends.SetResult(Calendar("Weekends off"));

        page.WaitForAssertion(() => page.Markup.Should().Contain("Weekends off"));
        page.Markup.Should().NotContain("Holidays off");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>How many calls of that member the pages made of the data source.</summary>
    private int Calls(string member)
    {
        return Fake.GetCalls(context.Api).Count(call => call.Method.Name == member);
    }

    /// <summary>The page's own action of that label, beside its key.</summary>
    private static IElement Action<TPage>(IRenderedComponent<TPage> page, string label)
        where TPage : Microsoft.AspNetCore.Components.IComponent
    {
        return page.FindAll(".qz-actions button").First(button => button.TextContent.Trim() == label);
    }

    /// <summary>The Delete in the Calendars listing's row of that calendar.</summary>
    private static IElement CalendarRowDelete(IRenderedComponent<CalendarsPage> page, string calendarName)
    {
        return page.FindAll(".qz-list li")
            .Single(row => row.QuerySelector(".qz-list-item-main a")?.TextContent.Trim() == calendarName)
            .QuerySelector(".qz-list-item-actions button")!;
    }

    /// <summary>A calendar, as the store answers for it, with that description.</summary>
    private static CalendarDetailDto Calendar(string description)
    {
        return new CalendarDetailDto(JsonSerializer.SerializeToElement(new { CalendarType = "Holiday", Description = description }));
    }

    private IRenderedComponent<TriggerDetail> RenderTriggerDetail(string name)
    {
        return context.Render<TriggerDetail>(parameters => parameters
            .Add(x => x.Group, "nightly")
            .Add(x => x.Name, name));
    }

    private IRenderedComponent<CalendarDetail> RenderCalendarDetail(string calendarName)
    {
        return context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, calendarName));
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

    /// <summary>
    /// A job that is running, which is what the Currently Executing page offers to interrupt.
    /// </summary>
    private void GivenRunningJob()
    {
        context.Executing.Add(new CurrentlyExecutingJobDto(
            new JobKeyDto("reports", "job-1"),
            new TriggerKeyDto("nightly", "trigger-1"),
            DashboardComponentContext.FiredAt,
            "fire-1"));
    }

    private void GivenJob()
    {
        A.CallTo(() => context.Api.GetJob(A<string>._, A<string>._, A<string>._)).Returns(Job("job-1"));
        A.CallTo(() => context.Api.GetJobTriggers(A<string>._, A<string>._, A<string>._))
            .Returns([new TriggerHeaderDto("nightly", "trigger-1")]);
    }

    /// <summary>The job of that name in <c>reports</c>, as the store answers for it.</summary>
    private static JobDetailDto Job(string name)
    {
        return new JobDetailDto(
            name,
            "reports",
            "Quartz.Tests.AspNetCore.Support.DummyJob",
            "Dummy job description",
            Durable: true,
            RequestsRecovery: false,
            ConcurrentExecutionDisallowed: true,
            PersistJobDataAfterExecution: false,
            JobDataMap: JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["TestKey"] = "TestValue" }));
    }

    /// <summary>A simple trigger, as the store answers for it.</summary>
    private static TriggerDetailDto Trigger()
    {
        return new TriggerDetailDto(JsonSerializer.SerializeToElement(new { TriggerType = "Simple", Description = "Every night" }));
    }

    private IRenderedComponent<JobDetail> RenderJobDetail()
    {
        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "reports")
            .Add(x => x.Name, "job-1"));
    }
}
