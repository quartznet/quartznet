using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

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

    private static IElement Button(IRenderedComponent<Jobs> page, string label)
    {
        return page.FindAll("button").First(button => button.TextContent.Trim() == label);
    }

    private void GivenJobs(IReadOnlyList<JobKeyDto> jobs)
    {
        A.CallTo(() => context.Api.GetJobKeys(A<string>._, A<string?>._)).Returns([.. jobs]);
    }
}
