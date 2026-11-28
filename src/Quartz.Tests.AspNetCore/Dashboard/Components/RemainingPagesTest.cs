using System.Reflection;
using System.Text.Json;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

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
