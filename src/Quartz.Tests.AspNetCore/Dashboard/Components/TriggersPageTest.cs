using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Services;

using TriggersPage = Quartz.Dashboard.Components.Pages.Triggers;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Triggers page: what a failed reload leaves on it, and where focus goes around its dialog.
/// </summary>
public class TriggersPageTest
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
    /// A read that fails once the listing has been read keeps it, marked stale beside the time it was read,
    /// rather than putting the error in its place.
    /// </summary>
    [Test]
    public void AFailedReloadKeepsTheListingAndMarksItStale()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 2));
        A.CallTo(() => context.Api.ResumeTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();

        // The resume answers; the read of the listing after it does not.
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Resume").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("Resumed trigger nightly.trigger-1.");
            page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-2"],
                "the listing stays until a new one arrives");
            page.FindAll(".qz-error-alert").Should().BeEmpty("a page with a listing to show is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the store is not answering");
        });
    }

    /// <summary>
    /// A read of a trigger's state that fails after the listing itself answered keeps the listing with the
    /// states it was read with, marked stale, rather than a listing whose states say Unknown.
    /// </summary>
    [Test]
    public void AFailedStateReadKeepsTheStatesAndMarksThemStale()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 2));
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, "nightly", "trigger-1")).Returns("Paused");
        A.CallTo(() => context.Api.ResumeTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-col-state .qz-state-label").Should().Equal(["Paused", "Normal"]));

        // The resume and the listing answer; the read of a trigger's state after them does not.
        A.CallTo(() => context.Api.GetTriggerState(A<string>._, A<string>._, A<string>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Resume").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("Resumed trigger nightly.trigger-1.");
            page.TextOfAll(".qz-col-state .qz-state-label").Should().Equal(["Paused", "Normal"],
                "the states on screen are the ones last read, and the mark beside the time says so");
            page.FindAll(".qz-error-alert").Should().BeEmpty("a page with a listing to show is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the store is not answering");
        });
    }

    /// <summary>
    /// The listing scrolls inside its card when the card is narrower than its columns, as on a phone, rather
    /// than giving the key nothing and running its actions off the card's edge.
    /// </summary>
    [Test]
    public void TheListingScrollsInsideItsCard()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 1));
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();

        page.WaitForAssertion(() => page.FindAll(".qz-section > .qz-table-scroll > table.qz-triggers-table").Should().ContainSingle());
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
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 2));
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(2));
        TaskCompletionSource<List<TriggerKeyDto>> reread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).Returns(reread.Task);

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._))
            .MustHaveHappenedTwiceExactly());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-2"],
            "the listing stays until the new one arrives");
        page.TextOfAll("button").Should().Contain("Pause");

        reread.SetResult(DashboardComponentContext.TriggerKeys("nightly", 1));

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// A row's Unschedule is handed to its dialog, which gives focus back to it as it closes, with the listing, which
    /// focus goes to instead when the button has left the page by then. Without the button, focus goes back to whatever
    /// had it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is the page's
    /// heading or its body.
    /// </summary>
    [Test]
    public void TheUnscheduleDialogIsHandedTheControlThatOpenedIt()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 2));
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        string listing = page.Find("[data-testid=trigger-results]").ReferenceOf();

        // Read off the control's first render, the only one that carries its reference.
        string control = RowButton(page, "nightly.trigger-1", "Unschedule").ReferenceOf();

        RowButton(page, "nightly.trigger-1", "Unschedule").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, listing));
    }

    /// <summary>
    /// A row's Unschedule closes its dialog before the call, so focus goes back to the row's button, and the read after
    /// it takes the row away: focus goes on to the listing rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingARowsUnscheduleMovesFocusToTheListingOnceItsRowHasGone()
    {
        List<TriggerKeyDto> listed = DashboardComponentContext.TriggerKeys("nightly", 3);
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<TriggerKeyDto>>([.. listed]));
        TaskCompletionSource unscheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.UnscheduleJob(DashboardComponentContext.SchedulerName, "nightly", "trigger-2")).Returns(unscheduled.Task);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        string listing = page.Find("[data-testid=trigger-results]").ReferenceOf();
        RowButton(page, "nightly.trigger-2", "Unschedule").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        listed.RemoveAt(1);
        unscheduled.SetResult();

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-3"]));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// The rows are keyed by their trigger, so a trigger an action's read lists above the others gets a row of its own,
    /// whose Unschedule its dialog is handed. Drawn again in place, each row would show the trigger listed above the one
    /// it was drawn for, and a dialog would give focus back to another row's button.
    /// </summary>
    [Test]
    public void ATriggerAReadListsAboveTheOthersHandsItsDialogItsOwnControl()
    {
        List<TriggerKeyDto> listed = DashboardComponentContext.TriggerKeys("nightly", 2, firstIndex: 2);
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<TriggerKeyDto>>([.. listed]));
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-2", "nightly.trigger-3"]));
        listed.InsertRange(0, DashboardComponentContext.TriggerKeys("nightly", 1));
        RowButton(page, "nightly.trigger-2", "Pause").Click();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-2", "nightly.trigger-3"]));

        // Only a row drawn for the new trigger carries a reference: one drawn again in place does not.
        string newRowsUnschedule = RowButton(page, "nightly.trigger-1", "Unschedule").ReferenceOf();
        RowButton(page, "nightly.trigger-1", "Unschedule").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        page.Find(".qz-confirm-dialog p").TextContent.Should().Contain("nightly.trigger-1");
        context.LastDialogOpened().ReturnFocus.Should().Be(newRowsUnschedule);
    }

    /// <summary>
    /// A read that answers after a newer one is dropped. The listing stays on screen while an action's read is out, so a
    /// reader can take another action before the read an Unschedule started answers, and that read, the older, would
    /// write the triggers as they were before the newer read's, and move focus to the listing.
    /// </summary>
    [Test]
    public async Task AnUnschedulesReadThatAnswersAfterANewerActionsReadIsDropped()
    {
        List<TriggerKeyDto> listed = DashboardComponentContext.TriggerKeys("nightly", 3);
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).ReturnsLazily(() => Task.FromResult<List<TriggerKeyDto>>([.. listed]));
        A.CallTo(() => context.Api.UnscheduleJob(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-2", "nightly.trigger-3"]));
        TaskCompletionSource<List<TriggerKeyDto>> unschedulesRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).Returns(unschedulesRead.Task).Once();
        RowButton(page, "nightly.trigger-2", "Unschedule").Click();

        // The dialog's Confirm is done once the Unschedule and the read after it are.
        Task unscheduled = page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).MustHaveHappenedTwiceExactly());
        int focusedSoFar = context.Focused().Count;

        // The Unschedule took trigger-2 away, and another reader has scheduled trigger-4 since: the Pause's read lists both.
        listed.RemoveAt(1);
        listed.AddRange(DashboardComponentContext.TriggerKeys("nightly", 1, firstIndex: 4));
        await RowButton(page, "nightly.trigger-1", "Pause").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-3", "nightly.trigger-4"]));

        unschedulesRead.SetResult([.. DashboardComponentContext.TriggerKeys("nightly", 1), .. DashboardComponentContext.TriggerKeys("nightly", 1, firstIndex: 3)]);
        await unscheduled;

        page.TextOfAll(".qz-key-badge-value").Should().Equal(["nightly.trigger-1", "nightly.trigger-3", "nightly.trigger-4"],
            "the Unschedule's read was taken before the Pause's, which wrote the listing");
        context.Focused().Should().HaveCount(focusedSoFar, "the reader has moved on, and the Unschedule's read wrote nothing");
    }

    /// <summary>
    /// The states another page reads stop once a read of the listing starts after them, as a switch to another scheduler
    /// starts one. The read walked the page's rows while the switch emptied them, which threw and took the circuit down,
    /// and the first scheduler's state would label the second's trigger of the same key.
    /// </summary>
    [Test]
    public async Task AnotherPagesStateReadThatAnswersAfterASchedulerSwitchIsDropped()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 30));
        A.CallTo(() => context.Api.GetTriggerState("other", A<string>._, A<string>._)).Returns("Paused");
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        TaskCompletionSource<string> firstSchedulersState = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .Returns(firstSchedulersState.Task);

        // The page change is done once the states it reads are.
        Task paged = PagerButton(page, "2").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .MustHaveHappenedOnceExactly());
        await page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "other");
        page.WaitForAssertion(() => page.TextOfAll(".qz-col-state .qz-state-label").Should().HaveCount(25).And.OnlyContain(state => state == "Paused"));

        firstSchedulersState.SetResult("Normal");
        await paged;
        await PagerButton(page, "2").ClickAsync(new MouseEventArgs());

        page.TextOfAll(".qz-key-badge-value").Should().Equal(
            DashboardComponentContext.TriggerKeys("nightly", 5, firstIndex: 26).Select(trigger => trigger.Group + "." + trigger.Name));
        page.TextOfAll(".qz-col-state .qz-state-label").Should().OnlyContain(state => state == "Paused", "the states are the scheduler's the page is on");
    }

    /// <summary>
    /// The states a page reads keep to the rows they started with when the reader moves to another page before they
    /// answer. Walking the rows the move had drawn again threw, and an exception in a handler takes the circuit down.
    /// </summary>
    [Test]
    public async Task APagesStateReadThatAnswersAfterAnotherPageIsChosenFinishesItsPage()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 30));
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        TaskCompletionSource<string> pageTwosState = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .Returns(pageTwosState.Task).Once();

        // The page change is done once the states it reads are.
        Task paged = PagerButton(page, "2").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .MustHaveHappenedOnceExactly());
        await PagerButton(page, "1").ClickAsync(new MouseEventArgs());

        pageTwosState.SetResult("Paused");
        await paged;

        context.Renderer.UnhandledException.IsCompleted.Should().BeFalse("the read went on over the rows it started with");
        await PagerButton(page, "2").ClickAsync(new MouseEventArgs());
        page.TextOfAll(".qz-col-state .qz-state-label").First().Should().Be("Paused", "trigger-26's state was read once and kept");
        A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A state that cannot be read on another page keeps the listing and marks it stale, as a failed read of the listing
    /// does, rather than reaching the renderer, which ends the circuit.
    /// </summary>
    [Test]
    public async Task AStateReadThatFailsOnAPageChangeKeepsTheListingAndMarksItStale()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 30));
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .ThrowsAsync(new InvalidOperationException("the store is not answering"));

        await PagerButton(page, "2").ClickAsync(new MouseEventArgs());

        context.Renderer.UnhandledException.IsCompleted.Should().BeFalse("a state the page could not read is not a fault of the page");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(
            DashboardComponentContext.TriggerKeys("nightly", 5, firstIndex: 26).Select(trigger => trigger.Group + "." + trigger.Name),
            "the rows stay");
        page.FindAll(".qz-error-alert").Should().BeEmpty("a page with a listing to show is not a page that failed to load");
        page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be("The last refresh failed: the store is not answering");
    }

    /// <summary>
    /// A state read that fails after a read of the listing started since, as a switch to another scheduler starts one,
    /// marks nothing: the newer read writes the listing, and it answered.
    /// </summary>
    [Test]
    public async Task AStateReadThatFailsAfterASchedulerSwitchMarksNothing()
    {
        GivenTriggers(DashboardComponentContext.TriggerKeys("nightly", 30));
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        TaskCompletionSource<string> firstSchedulersState = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .Returns(firstSchedulersState.Task);

        // The page change is done once the states it reads are.
        Task paged = PagerButton(page, "2").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTriggerState(DashboardComponentContext.SchedulerName, "nightly", "trigger-26"))
            .MustHaveHappenedOnceExactly());
        await page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "other");
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));

        firstSchedulersState.SetException(new InvalidOperationException("the first scheduler is not answering"));
        await paged;

        context.Renderer.UnhandledException.IsCompleted.Should().BeFalse();
        page.FindAll("[data-testid=stale-marker]").Should().BeEmpty("the switch's read answered, and it writes the listing");
    }

    /// <summary>
    /// <em>Pause group</em> and <em>Resume group</em> act on the group in one call each, not a call per
    /// trigger, and each click is one Action Log entry naming the group (#4319).
    /// </summary>
    [Test]
    public void PauseGroupAndResumeGroupActOnTheGroupInOneCallEach()
    {
        GivenTriggers([
            .. DashboardComponentContext.TriggerKeys("nightly", 2),
            .. DashboardComponentContext.TriggerKeys("nightly-archive", 3)
        ]);
        A.CallTo(() => context.Api.PauseTriggerGroup(A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.ResumeTriggerGroup(A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        A.CallTo(() => context.Api.ResumeTrigger(A<string>._, A<string>._, A<string>._)).Returns(Task.CompletedTask);
        IRenderedComponent<TriggersPage> page = context.Render<TriggersPage>();

        GroupButton(page, "nightly", "Pause group").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Paused trigger group nightly."));
        A.CallTo(() => context.Api.PauseTriggerGroup(A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseTriggerGroup(DashboardComponentContext.SchedulerName, "nightly")).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseTrigger(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();

        GroupButton(page, "nightly", "Resume group").Click();

        page.WaitForAssertion(() => context.Toasts.Messages[^1].Message.Should().Be("Resumed trigger group nightly."));
        A.CallTo(() => context.Api.ResumeTriggerGroup(DashboardComponentContext.SchedulerName, "nightly")).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.ResumeTrigger(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        context.ActionLog.GetLatest(10).Select(entry => (entry.Action, entry.Target, entry.Message)).Should().Equal(
            [("ResumedTriggerGroup", "nightly", (string?) null), ("PausedTriggerGroup", "nightly", null)],
            "one entry per click, newest first, with the group as its target");
    }

    /// <summary>The group button of that label in <paramref name="group" />'s section.</summary>
    private static IElement GroupButton(IRenderedComponent<TriggersPage> page, string group, string label)
    {
        return page.FindAll("section.qz-section")
            .Single(section => section.QuerySelector("h2")?.TextContent.Trim() == group)
            .QuerySelectorAll(".qz-group-actions button")
            .First(button => button.TextContent.Trim() == label);
    }

    /// <summary>The pager's button for that page.</summary>
    private static IElement PagerButton(IRenderedComponent<TriggersPage> page, string label)
    {
        return page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == label);
    }

    /// <summary>The button of that label in the row of the trigger with that key.</summary>
    private static IElement RowButton(IRenderedComponent<TriggersPage> page, string trigger, string label)
    {
        return page.FindAll("tr.qz-row-link")
            .Single(row => row.QuerySelector(".qz-key-badge-value")?.TextContent.Trim() == trigger)
            .QuerySelectorAll("td.qz-col-actions button")
            .First(button => button.TextContent.Trim() == label);
    }

    private void GivenTriggers(IReadOnlyList<TriggerKeyDto> triggers)
    {
        A.CallTo(() => context.Api.GetTriggerKeys(A<string>._, A<string?>._)).Returns([.. triggers]);
    }
}
