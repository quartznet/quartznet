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
}
