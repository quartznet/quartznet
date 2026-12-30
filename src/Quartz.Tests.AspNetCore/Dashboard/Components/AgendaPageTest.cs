using System.Globalization;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Agenda page (#4438): every fire of every trigger in a window, grouped by the hours of the header's zone, with
/// <em>Pause selected</em> and <em>Resume selected</em> over the fires' triggers.
/// </summary>
/// <remarks>
/// The context's clock reads 14:23 UTC on 5 October 2026, and its zone is UTC unless a case names another.
/// </remarks>
public sealed class AgendaPageTest
{
    private static readonly DateTimeOffset now = new(2026, 10, 5, 14, 23, 0, TimeSpan.Zero);
    private static readonly TriggerKeyDto nightly = new("reports", "nightly");
    private static readonly TriggerKeyDto hourly = new("reports", "hourly");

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
    public void ItOpensOnTheNext24HoursAndNamesTheZoneAndItsOffset()
    {
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";
        GivenFires([]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryUpcomingFires(
                TestData.SchedulerName,
                A<DashboardUpcomingFiresQuery>.That.Matches(query => query.From == now && query.To == now.AddHours(24) && query.GroupContains == null),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
        page.Find("[data-testid=agenda-zone]").TextContent.Trim().Should().Be("Times in Europe/Helsinki (UTC+03:00)");
        page.Find("[data-testid=page-header] .qz-page-header-title [data-testid=agenda-zone]").Should().NotBeNull(
            "the zone is a tag beside the title, so the header is one row and the fires start a row sooner");
        page.FindAll("[data-testid=page-header] .qz-page-header-below").Should().BeEmpty("nothing stands under the title");
        string markup = page.Markup;
        markup.IndexOf("data-testid=\"agenda-zone\"", StringComparison.Ordinal).Should()
            .BeLessThan(markup.IndexOf("data-testid=\"agenda-filters\"", StringComparison.Ordinal), "the zone is said before the window is chosen in it");
        page.Find("[data-preset=next-24-hours]").GetAttribute("aria-pressed").Should().Be("true");
        page.FindAll("[aria-pressed=true]").Should().ContainSingle();
    }

    [Test]
    public void FiresAreGroupedByTheHourTheyFireInWithACount()
    {
        GivenFires([Fire(nightly, now.AddMinutes(7)), Fire(hourly, now.AddMinutes(22)), Fire(nightly, now.AddMinutes(47))]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.TextOfAll("[data-testid=agenda-hour-label]").Should().Equal(["Mon 5 Oct, 14:00", "Mon 5 Oct, 15:00"]));
        page.TextOfAll(".qz-agenda-hour-count").Should().Equal(["2 fires", "1 fire"]);
        page.TextOfAll(".qz-agenda-time").Should().Equal(["14:30:00", "14:45:00", "15:10:00"]);
    }

    /// <summary>
    /// The autumn change in Helsinki repeats 03:00 to 04:00: once at UTC+03:00 and once at UTC+02:00. Each is an hour
    /// of its own, keyed by its start in UTC and labelled with its offset, so neither is merged into the other.
    /// </summary>
    [Test]
    public void ARepeatedAutumnHourIsTwoHoursEachWithItsOffset()
    {
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";
        DateTimeOffset first = new(2026, 10, 25, 0, 15, 0, TimeSpan.Zero);
        GivenFires([Fire(nightly, first), Fire(nightly, first.AddHours(1)), Fire(nightly, first.AddHours(2))]);
        context.Navigate("/quartz/agenda?from=2026-10-25T00:00:00Z&to=2026-10-25T03:00:00Z");

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.TextOfAll("[data-testid=agenda-hour-label]").Should().Equal(
            ["Sun 25 Oct, 03:00 (UTC+03:00)", "Sun 25 Oct, 03:00 (UTC+02:00)", "Sun 25 Oct, 04:00 (UTC+02:00)"]));
        page.TextOfAll(".qz-agenda-time").Should().Equal(["03:15:00", "03:15:00", "04:15:00"]);
    }

    [Test]
    public void RowsLinkTheTriggerAndTheJobAndSayTheirStateInWords()
    {
        GivenFires([
            Fire(nightly, now.AddMinutes(10), TriggerState.Paused) with { ScheduleDescription = "Every day at 02:15 (UTC)", ExecutionGroup = "batch" },
            Fire(hourly, now.AddMinutes(20)) with { OnlyTheNext = true },
        ]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().HaveCount(2));
        IElement paused = page.FindAll("[data-testid=agenda-fire]")[0];
        paused.QuerySelectorAll("td.qz-agenda-col-key a").Select(link => link.GetAttribute("href")).Should().Equal(
            ["quartz/triggers/reports/nightly", "quartz/jobs/reports/export"]);
        page.ControlsInsideLinks().Should().BeEmpty("a key's copy button stands beside its link");
        paused.QuerySelector("td.qz-agenda-col-state")!.TextContent.Trim().Should().Be("Paused", "a state is said in words, not by colour alone");
        paused.QuerySelector("td.qz-agenda-col-schedule")!.TextContent.Trim().Should().Be("Every day at 02:15 (UTC)");
        paused.QuerySelector("td.qz-agenda-col-execution-group")!.TextContent.Trim().Should().Be("batch");
        page.FindAll("[data-testid=agenda-fire]")[1].QuerySelector(".qz-agenda-only-next")!.TextContent
            .Should().Contain("Only the next fire is known");
        IElement header = paused.QuerySelector("th[scope=row]")!;
        Normalized(header).Should().Be("Mon 5 Oct, 14:33:00", "the time heads its row, with its day for a screen reader, so each cell is heard with its hour");
        header.QuerySelector(".qz-sr-only")!.TextContent.Should().Be("Mon 5 Oct, ");
    }

    [Test]
    public void ACutListSaysWhereItWasCutAndUncomputedTriggersAreNamed()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(47))], cutAt: now.AddMinutes(47), notComputed: 2);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Normalized(page.Find("[data-testid=agenda-cut]")).Should().Be(
            "Showing the first 2 fires, up to Mon 5 Oct 15:10. Later fires in the window are not listed: narrow the window or filter by group."));
        Normalized(page.Find("[data-testid=agenda-not-computed]")).Should().StartWith("2 triggers due in the window could not be computed");
    }

    [Test]
    public void AWindowWithNothingInItSaysSo()
    {
        GivenFires([]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Normalized(page.Find("[data-testid=agenda-empty] .qz-empty-state-text")).Should().Be("Nothing fires between Mon 5 Oct 14:23 and Tue 6 Oct 14:23."));
        page.Find("[data-testid=agenda-empty] .qz-empty-state-title").TextContent.Should().Be("Nothing fires in this window",
            "an empty window is an empty state of its own, its title over the sentence");
        page.FindAll("table").Should().BeEmpty("an empty window is a sentence, not an empty table");
        page.FindAll("[data-testid=agenda-window]").Should().BeEmpty("the sentence is said once, not as a count of none first");
        page.FindAll(".qz-agenda-clear-group").Should().BeEmpty("there is no group filter to clear");
        page.FindAll("[data-testid=agenda-bulk-actions]").Should().BeEmpty("with nothing listed there is nothing to select");
    }

    /// <summary>
    /// Under a custom dashboard path the prerender's navigation base is the application's, not the dashboard root the
    /// page's links are relative to: the address the page writes stays under the dashboard, and an address that already
    /// says the view is left alone (#4500).
    /// </summary>
    [TestCase("/admin/scheduler/agenda", "http://localhost/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler/agenda?preset=next-hour", "http://localhost/admin/scheduler/agenda?preset=next-hour")]
    public void UnderACustomPathThePageWritesItsAddressUnderTheDashboard(string address, string written)
    {
        context.Dispose();
        context = new DashboardComponentContext(options => options.DashboardPath = "/admin/scheduler");
        context.WithScheduler();
        GivenFires([]);
        context.Navigate(address);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Queried().Should().ContainSingle());
        context.CurrentUri.Should().Be(written);
    }

    [Test]
    public void AnEmptyWindowUnderAGroupFilterNamesItAndOffersToClearIt()
    {
        GivenFires([]);
        context.Navigate("/quartz/agenda?preset=next-hour&group=zzzz");
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Normalized(page.Find("[data-testid=agenda-empty] .qz-empty-state-text")).Should().Be(
            "Nothing fires between Mon 5 Oct 14:23 and Mon 5 Oct 15:23 in trigger groups containing 'zzzz'."));
        page.Find(".qz-agenda-clear-group").Click();

        page.WaitForAssertion(() => Queried()[^1].Should().Match<DashboardUpcomingFiresQuery>(query =>
            query.GroupContains == null && query.To == now.AddHours(1)));
        context.CurrentUri.Should().EndWith("agenda?preset=next-hour", "the window stays the preset, over every group");
        page.Find("#agenda-group").GetAttribute("value").Should().BeEmpty();
    }

    /// <summary>
    /// The selection is fires and the action takes their distinct triggers: two fires of one trigger and one of
    /// another pause two triggers, in one call, with the reason asked for once, and the prompt says they stay paused.
    /// </summary>
    [Test]
    public void PauseSelectedPausesTheSelectedFiresTriggersOnceEachAndSaysTheyStayPaused()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(20)), Fire(nightly, now.AddMinutes(40))]);
        A.CallTo(() => context.Api.PauseTriggersWith(TestData.SchedulerName, A<IReadOnlyCollection<TriggerKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._))
            .ReturnsLazily((string _, IReadOnlyCollection<TriggerKeyDto> keys, PauseDetails? _, CancellationToken _) => keys.ToList());
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => page.FindAll("input.qz-agenda-select-fire").Should().HaveCount(3));

        for (int i = 0; i < 3; i++)
        {
            // Found again each time: a change re-renders the rows.
            page.FindAll("input.qz-agenda-select-fire")[i].Change(true);
        }

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("2 triggers selected (3 fires)"));
        page.Find(".qz-bulk-pause").Click();
        page.WaitForElement(".qz-pause-dialog");
        page.Find(".qz-pause-dialog-note").TextContent.Should().Be(
            "They stay paused until resumed: nothing resumes them when the window ends. On resume, each trigger's misfire instruction decides what happens to the fires it missed.");
        page.Find(".qz-pause-dialog p").TextContent.Should().Be("Pause 2 triggers (3 fires)?");
        page.TextOfAll("[data-testid=agenda-pause-keys] li").Should().Equal(["reports.hourly", "reports.nightly"],
            "the dialog says which triggers it pauses, each once");
        page.ConfirmPause("database maintenance");

        page.WaitForAssertion(() => A.CallTo(() => context.Api.PauseTriggersWith(
                TestData.SchedulerName,
                A<IReadOnlyCollection<TriggerKeyDto>>.That.Matches(keys => keys.SequenceEqual(new[] { hourly, nightly })),
                A<PauseDetails>.That.Matches(details => details.Reason == "database maintenance"),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
        page.WaitForAssertion(() => context.Toasts.Messages[^1].Message.Should().Be("Paused 2 of 2 selected triggers."));
        context.ActionLog.GetLatest(2).Should().BeEquivalentTo(
            [
                new { Action = "PauseTrigger", Target = "reports.nightly", Succeeded = true, Message = "one of 2 selected; reason: database maintenance" },
                new { Action = "PauseTrigger", Target = "reports.hourly", Succeeded = true, Message = "one of 2 selected; reason: database maintenance" }
            ],
            options => options.ExcludingMissingMembers(),
            "each trigger is recorded under its own key, as the Triggers listing records it");
        // Read again, so the rows show what the pause did.
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("No fires selected", "the selection is spent once it has been acted on");
        page.Find(".qz-bulk-pause").GetAttribute("aria-disabled").Should().Be("true",
            "the button stays where it was, with the focus the dialog gave back to it, and says it has nothing to act on");
    }

    /// <summary>
    /// The dialog names the triggers a pause takes, the first ten and how many more, so the operator sees what the
    /// count stands for.
    /// </summary>
    [Test]
    public void ThePauseDialogNamesTheFirstTenTriggersAndHowManyMore()
    {
        List<UpcomingFireDto> fires = [.. Enumerable.Range(1, 12).Select(i => Fire(new TriggerKeyDto("batch", "MT_64134849303892925" + i.ToString("D2", CultureInfo.InvariantCulture)), now.AddMinutes(10 + i)))];
        GivenFires(fires);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForElement("input.qz-agenda-select-hour");
        foreach (IElement box in page.FindAll("input.qz-agenda-select-hour").ToList())
        {
            box.Change(true);
        }

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("12 triggers selected (12 fires)"));
        page.Find(".qz-bulk-pause").Click();

        page.WaitForAssertion(() => page.TextOfAll("[data-testid=agenda-pause-keys] li").Should().Equal(fires.Take(10).Select(fire => "batch." + fire.Trigger.Name)));
        page.Find("[data-testid=agenda-pause-more]").TextContent.Trim().Should().Be("and 2 more");
        page.FindAll("[data-testid=agenda-pause-keys] [data-testid=agenda-pause-more]").Should().BeEmpty(
            "how many more is said under the keys' box, never scrolled out of sight inside it");
    }

    /// <summary>
    /// The pause dialog gives focus back to <em>Pause selected</em>, named, rather than to whatever had focus as it
    /// opened: a click that moves no focus, as Safari's on a button, leaves that on the page's heading, and the next Tab
    /// would go on from the top of the page.
    /// </summary>
    [Test]
    public void ThePauseDialogGivesFocusBackToPauseSelected()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        string pauseSelected = DashboardMarkup.ReferenceOf(page.WaitForElement(".qz-bulk-pause"));
        page.Find("input.qz-agenda-select-fire").Change(true);

        page.WaitForAssertion(() => page.Find(".qz-bulk-pause").HasAttribute("aria-disabled").Should().BeFalse());
        page.Find(".qz-bulk-pause").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        IReadOnlyList<object?> arguments = context.Invoked("quartzDashboardDialog.open")[0].Arguments;
        arguments.Should().HaveCount(2, "the dialog is handed the control focus goes back to");
        ((ElementReference) arguments[1]!).Id.Should().Be(pauseSelected);
    }

    /// <summary>
    /// An action's read drops, from above the reader, the fires that passed since the last read. The rows in view are
    /// noted before it and the reader is put back after it, for a browser that does not anchor the scroll.
    /// </summary>
    [Test]
    public void AnActionHoldsTheReadersPlaceAcrossTheReadAgain()
    {
        TaskCompletionSource<UpcomingFiresDto> reread = new();
        List<UpcomingFireDto> fires = [Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(20))];
        int reads = 0;
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .ReturnsLazily(() => ++reads == 1
                ? ValueTask.FromResult(new UpcomingFiresDto(now, now.AddHours(24), fires))
                : new ValueTask<UpcomingFiresDto>(reread.Task));
        A.CallTo(() => context.Api.ResumeTriggers(TestData.SchedulerName, A<IReadOnlyCollection<TriggerKeyDto>>._, A<CancellationToken>._))
            .ReturnsLazily((string _, IReadOnlyCollection<TriggerKeyDto> keys, CancellationToken _) => keys.ToList());
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        string results = DashboardMarkup.ReferenceOf(page.WaitForElement("[data-testid=agenda-results]"));
        page.WaitForElement("input.qz-agenda-select-fire").Change(true);

        page.WaitForElement(".qz-bulk-resume").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardPlace.hold").Should().ContainSingle());
        IReadOnlyList<object?> hold = context.Invoked("quartzDashboardPlace.hold")[0].Arguments;
        ((ElementReference) hold[0]!).Id.Should().Be(results);
        hold[1].Should().Be("[data-testid=agenda-fire]");
        context.Invoked("quartzDashboardPlace.restore").Should().BeEmpty("the fires have not been read again yet");

        reread.SetResult(new UpcomingFiresDto(now, now.AddHours(24), [fires[1]]));

        page.WaitForAssertion(() => context.Invoked("quartzDashboardPlace.restore").Should().ContainSingle());
        page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle("the fire that passed is no longer listed");
    }

    /// <summary>
    /// The bar is there before the first box is ticked, so ticking it moves no row, and its count is announced.
    /// </summary>
    [Test]
    public void TheSelectionBarIsThereBeforeTheFirstBoxAndItsCountIsAStatus()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(20))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("No fires selected"));
        page.Find("[data-testid=agenda-selection-count]").GetAttribute("role").Should().Be("status");
        page.FindAll("[data-testid=agenda-bulk-actions] button").Select(button => button.GetAttribute("aria-disabled")).Should().AllBe("true");
        page.FindAll("[data-testid=agenda-bulk-actions] button").Should().OnlyContain(button => !button.HasAttribute("disabled"),
            "a disabled button leaves the focus order, and the focus with it");

        page.Find(".qz-bulk-pause").Click();
        page.FindAll(".qz-pause-dialog").Should().BeEmpty("there is nothing to pause");

        page.FindAll("input.qz-agenda-select-fire")[0].Change(true);

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("1 trigger selected (1 fire)"));
        page.FindAll("[data-testid=agenda-bulk-actions] button").Should().OnlyContain(button => !button.HasAttribute("aria-disabled"));
    }

    [Test]
    public void SelectThisHourSelectsItsFiresAndResumeSelectedResumesTheirTriggers()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(20)), Fire(nightly, now.AddMinutes(47))]);
        A.CallTo(() => context.Api.ResumeTriggers(TestData.SchedulerName, A<IReadOnlyCollection<TriggerKeyDto>>._, A<CancellationToken>._))
            .ReturnsLazily((string _, IReadOnlyCollection<TriggerKeyDto> keys, CancellationToken _) => keys.ToList());
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => page.FindAll("input.qz-agenda-select-hour").Should().HaveCount(2));

        page.FindAll("input.qz-agenda-select-hour")[0].Change(true);

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("2 triggers selected (2 fires)",
            "the first hour holds a fire of each trigger"));
        page.Find(".qz-bulk-resume").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.ResumeTriggers(
                TestData.SchedulerName,
                A<IReadOnlyCollection<TriggerKeyDto>>.That.Matches(keys => keys.Count == 2),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>
    /// <em>Clear selection</em> stays where it was, saying it has nothing to act on, so the focus on it stays too
    /// rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ClearingTheSelectionKeepsTheButtonAndItsFocus()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForElement("input.qz-agenda-select-fire").Change(true);
        page.WaitForAssertion(() => page.Find(".qz-bulk-clear").HasAttribute("aria-disabled").Should().BeFalse());

        page.Find(".qz-bulk-clear").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("No fires selected"));
        page.Find(".qz-bulk-clear").GetAttribute("aria-disabled").Should().Be("true");
        context.Focused().Should().BeEmpty("the button that had the focus is still there, so nothing moves it");
    }

    /// <summary>
    /// A pause empties the selection; the bar and its button stay, and the fires stay on screen while they are read
    /// again, rather than give way to a spinner.
    /// </summary>
    [Test]
    public void APauseKeepsTheFiresAndTheBarOnScreenWhileTheyAreReadAgain()
    {
        TaskCompletionSource<UpcomingFiresDto> reread = new();
        List<UpcomingFireDto> fires = [Fire(nightly, now.AddMinutes(10)), Fire(hourly, now.AddMinutes(20))];
        int reads = 0;
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .ReturnsLazily(() => ++reads == 1
                ? ValueTask.FromResult(new UpcomingFiresDto(now, now.AddHours(24), fires))
                : new ValueTask<UpcomingFiresDto>(reread.Task));
        A.CallTo(() => context.Api.PauseTriggersWith(TestData.SchedulerName, A<IReadOnlyCollection<TriggerKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._))
            .ReturnsLazily((string _, IReadOnlyCollection<TriggerKeyDto> keys, PauseDetails? _, CancellationToken _) => keys.ToList());
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForElement("input.qz-agenda-select-hour").Change(true);

        page.WaitForElement(".qz-bulk-pause").Click();
        page.ConfirmPause();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-selection-count]").TextContent.Should().Be("No fires selected"));
        page.FindAll("[data-testid=agenda-bulk-actions] .qz-bulk-pause").Should().ContainSingle("the button the dialog gives focus back to is still there");
        context.Focused().Should().BeEmpty();
        page.FindAll("[data-testid=agenda-fire]").Should().HaveCount(2, "the fires stay on screen while the agenda is read again");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();

        reread.SetResult(new UpcomingFiresDto(now, now.AddHours(24), [.. fires.Select(fire => fire with { State = TriggerState.Paused })]));
        page.WaitForAssertion(() => page.TextOfAll("td.qz-agenda-col-state").Should().Equal(["Paused", "Paused"]));
    }

    [Test]
    public void DismissingTheResultMovesFocusToTheFires()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        A.CallTo(() => context.Api.ResumeTriggers(TestData.SchedulerName, A<IReadOnlyCollection<TriggerKeyDto>>._, A<CancellationToken>._))
            .Returns(new List<TriggerKeyDto>());
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        string results = DashboardMarkup.ReferenceOf(page.WaitForElement("[data-testid=agenda-results]"));
        page.WaitForElement("input.qz-agenda-select-fire").Change(true);
        page.WaitForElement(".qz-bulk-resume").Click();
        page.WaitForElement("[data-testid=agenda-bulk-result]");
        int focusedSoFar = context.Focused().Count;

        page.Find(".qz-bulk-result-dismiss").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-bulk-result]").Should().BeEmpty());
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(results);
    }

    [Test]
    public void AReadOnlyDashboardOffersNoSelection()
    {
        context.Options.ReadOnly = true;
        GivenFires([Fire(nightly, now.AddMinutes(10))]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle());
        page.FindAll("input[type=checkbox]").Should().BeEmpty();
    }

    [Test]
    public void AViewerSeesTheAgendaWithoutSelection()
    {
        context.WithOperatorRole(SchedulerAccess.View);
        GivenFires([Fire(nightly, now.AddMinutes(10))]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle("the agenda is a read, which View allows"));
        page.FindAll("input[type=checkbox]").Should().BeEmpty("pausing and resuming need Operate");
    }

    [Test]
    public void ASourceThatCannotListTheAgendaSaysSo()
    {
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._)).CallsBaseMethod();

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-unavailable]").TextContent.Should().Contain("cannot list what fires between two times"));
        page.MainContent().GetAttribute("data-testid").Should().Be("agenda-unavailable", "it stands in for the listing");
        page.FindAll("table").Should().BeEmpty();
    }

    [Test]
    public void ARefusalIsShownInItsOwnWords()
    {
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .Throws(new ArgumentException("More than 10,000 triggers are due before 2026-10-06 14:23 UTC: narrow the window or filter by trigger group.", "query"));

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-refusal]").TextContent.Should().Be(
            "More than 10,000 triggers are due before 2026-10-06 14:23 UTC: narrow the window or filter by trigger group.",
            "the scheduler's words, without the parameter the exception names"));
    }

    [Test]
    public void APresetReadsItsWindowFromNow()
    {
        GivenFires([]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.Find("[data-preset=next-hour]").Click();
        page.Find("[data-preset=rest-of-today]").Click();
        page.Find("[data-preset=next-7-days]").Click();

        page.WaitForAssertion(() => Queried().Select(query => query.To - query.From!.Value).Should().Equal(
            [TimeSpan.FromHours(24), TimeSpan.FromHours(1), TimeSpan.FromHours(9) + TimeSpan.FromMinutes(37), TimeSpan.FromDays(7)]));
        page.Find("[data-preset=next-7-days]").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Test]
    public async Task ASecondPresetBeforeTheAddressOfTheFirstComesBackStays()
    {
        context.Dispose();
        context = DashboardComponentContext.OnALateBrowser("/quartz/agenda?preset=next-24-hours", out LateNavigationManager browser);
        GivenFires([]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.Find("[data-preset=next-hour]").Click();
        page.Find("[data-preset=next-7-days]").Click();
        browser.Navigations.Should().HaveCount(2);

        await page.InvokeAsync(browser.Answer);
        page.Find("[data-preset=next-7-days]").GetAttribute("aria-pressed").Should().Be("true");

        await page.InvokeAsync(browser.Answer);
        page.Find("[data-preset=next-7-days]").GetAttribute("aria-pressed").Should().Be("true");
        browser.Uri.Should().EndWith("agenda?preset=next-7-days");
        Queried().Should().HaveCount(3, "each window is read once, and its address coming back reads nothing");
    }

    /// <summary>
    /// The page writes its address once its first read has ended, for a visit that names no window. A window chosen
    /// meanwhile has written its own.
    /// </summary>
    [Test]
    public async Task APresetChosenDuringTheFirstReadKeepsItsAddress()
    {
        TaskCompletionSource<UpcomingFiresDto> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GivenFires([]);
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>.That.Matches(query => query.To == now.AddHours(24)), A<CancellationToken>._))
            .Returns(new ValueTask<UpcomingFiresDto>(first.Task));
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.Find("[data-preset=next-7-days]").Click();
        int before = page.RenderCount;
        await page.InvokeAsync(() => first.SetResult(new UpcomingFiresDto(now, now.AddHours(24), [])));
        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(before));

        context.CurrentUri.Should().EndWith("agenda?preset=next-7-days");
        page.Find("[data-preset=next-7-days]").GetAttribute("aria-pressed").Should().Be("true");
    }

    /// <summary>
    /// The first window's read answers after the second's, with fires or with a failure: the page keeps the fires of the
    /// window whose preset is pressed.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AReadThatAnswersAfterANewerOneIsDropped(bool fails)
    {
        TaskCompletionSource<UpcomingFiresDto> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GivenFires([Fire(nightly, now.AddDays(2))]);
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>.That.Matches(query => query.To == now.AddHours(24)), A<CancellationToken>._))
            .Returns(new ValueTask<UpcomingFiresDto>(first.Task));
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.Find("[data-preset=next-7-days]").Click();
        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle());

        int before = page.RenderCount;
        await page.InvokeAsync(() =>
        {
            if (fails)
            {
                first.SetException(new InvalidOperationException("the first read failed"));
            }
            else
            {
                first.SetResult(new UpcomingFiresDto(now, now.AddHours(24), [Fire(nightly, now.AddMinutes(10)), Fire(nightly, now.AddMinutes(20))]));
            }
        });
        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(before));

        page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle("the listing is the newer window's");
        page.Markup.Should().NotContain("the first read failed");
    }

    /// <summary>
    /// A refresh keeps its fires on screen until the new ones arrive, and a window chosen meanwhile does not: they are not
    /// its own.
    /// </summary>
    [Test]
    public void AWindowChosenDuringARefreshDoesNotShowTheFiresOfTheLastOne()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle());
        TaskCompletionSource<UpcomingFiresDto> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<UpcomingFiresDto>(held.Task));

        page.Find("[data-testid=refresh]").Click();
        page.WaitForAssertion(() => Queried().Should().HaveCount(2));
        page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle("the refresh reads the same window");
        page.Find("[data-preset=next-7-days]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().BeEmpty());
    }

    /// <summary>
    /// Refresh keeps the fires on screen, and while a window just chosen is read there are none of its own: those of the
    /// last window do not come back under its heading, also when the refresh fails.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ARefreshBeforeTheWindowChosenIsReadDoesNotShowTheFiresOfTheLastOne(bool fails)
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().ContainSingle());
        TaskCompletionSource<UpcomingFiresDto> chosen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<UpcomingFiresDto> refreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .ReturnsNextFromSequence(new ValueTask<UpcomingFiresDto>(chosen.Task), new ValueTask<UpcomingFiresDto>(refreshed.Task));
        UpcomingFiresDto ofTheWindow = new(now, now.AddDays(7), [Fire(nightly, now.AddDays(2)), Fire(nightly, now.AddDays(3))]);

        page.Find("[data-preset=next-7-days]").Click();
        page.WaitForAssertion(() => Queried().Should().HaveCount(2));
        page.Find("[data-testid=refresh]").Click();
        page.WaitForAssertion(() => Queried().Should().HaveCount(3));
        page.FindAll("[data-testid=agenda-fire]").Should().BeEmpty("the fires read are the last window's");

        await page.InvokeAsync(() => chosen.SetResult(ofTheWindow));
        if (fails)
        {
            await page.InvokeAsync(() => refreshed.SetException(new InvalidOperationException("the refresh failed")));
            page.WaitForAssertion(() => page.Find(".qz-error-alert").TextContent.Should().Contain("the refresh failed"));
            page.FindAll("[data-testid=agenda-fire]").Should().BeEmpty();
        }
        else
        {
            await page.InvokeAsync(() => refreshed.SetResult(ofTheWindow));
            page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-fire]").Should().HaveCount(2));
        }
    }

    [Test]
    public void ACustomWindowIsReadInTheHeadersZone()
    {
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";
        GivenFires([]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.Find("#agenda-from").Change("2026-10-06T02:00");
        page.Find("#agenda-to").Change("2026-10-06T04:00");
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => Queried()[^1].Should().Match<DashboardUpcomingFiresQuery>(query =>
            query.From == new DateTimeOffset(2026, 10, 5, 23, 0, 0, TimeSpan.Zero) && query.To == new DateTimeOffset(2026, 10, 6, 1, 0, 0, TimeSpan.Zero)));
        page.FindAll("[aria-pressed=true]").Should().BeEmpty("a window typed in is no preset");
    }

    [TestCase("2026-10-06T04:00", "2026-10-06T02:00", "To must be after From.")]
    [TestCase("2026-10-06T02:00", "2026-10-14T02:00", "The window may be at most 7 days long.")]
    [TestCase("tomorrow", "2026-10-06T02:00", "From and To must each be a date and time.")]
    [TestCase("2026-10-01T00:00", "2026-10-02T00:00", "To must be later than now, Mon 5 Oct 14:23: the agenda lists what will fire. History lists what ran.")]
    [TestCase("2026-11-10T00:00", "2026-11-11T00:00", "To may be at most 30 days ahead, until Wed 4 Nov 14:23.")]
    [TestCase("2026-10-01T00:00", "2026-10-12T15:00", "The window may be at most 7 days long.")]
    public void AWindowThePageCanRefuseIsRefusedInlineWithoutARead(string from, string to, string words)
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => Queried().Should().ContainSingle());
        page.WaitForElement("[data-testid=agenda-listing]");

        page.Find("#agenda-from").Change(from);
        page.Find("#agenda-to").Change(to);
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be(words));
        Queried().Should().ContainSingle("nothing was asked of the scheduler for a window the page could refuse itself");
        page.FindAll("[data-testid=agenda-listing]").Should().BeEmpty("what was listed for the last window would read as the refused one's");
        page.FindAll("[data-testid=agenda-bulk-actions]").Should().BeEmpty();
        page.Find("[data-testid=agenda-invalid]").TextContent.Should().Contain("Nothing is listed");
        page.MainContent().GetAttribute("data-testid").Should().Be("agenda-invalid", "it stands in for the listing");
        page.FindAll("[aria-pressed=true]").Should().BeEmpty("no preset is what the inputs say");

        page.Find("[data-preset=next-hour]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=agenda-input-error]").Should().BeEmpty());
        page.WaitForElement("[data-testid=agenda-listing]");
        page.Find("[data-preset=next-hour]").GetAttribute("aria-pressed").Should().Be("true");
    }

    /// <summary>
    /// A window the address names is held to the same rules before anything is read, and refused in the page's words
    /// and the header's zone, never in the scheduler's UTC. Helsinki is UTC+03:00 on 5 October and UTC+02:00 in November.
    /// </summary>
    [TestCase("2026-10-01T09:00:00Z", "2026-10-01T11:00:00Z", "2026-10-01T12:00", "To must be later than now, Mon 5 Oct 17:23: the agenda lists what will fire. History lists what ran.")]
    [TestCase("2026-10-06T00:00:00Z", "2026-10-05T23:00:00Z", "2026-10-06T03:00", "To must be after From.")]
    [TestCase("2026-11-10T00:00:00Z", "2026-11-11T00:00:00Z", "2026-11-10T02:00", "To may be at most 30 days ahead, until Wed 4 Nov 16:23.")]
    [TestCase("2026-10-06T00:00:00Z", "2026-10-14T00:00:00Z", "2026-10-06T03:00", "The window may be at most 7 days long.")]
    public void AWindowInTheAddressThePageCanRefuseIsRefusedInTheHeadersZoneWithoutARead(string from, string to, string fromInput, string words)
    {
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        string address = "agenda?from=" + Uri.EscapeDataString(from) + "&to=" + Uri.EscapeDataString(to);
        context.Navigate("/quartz/" + address);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be(words));
        page.Find("[data-testid=agenda-input-error]").TextContent.Should().NotContain("UTC", "the header names the zone every time on the page is in");
        page.Find("#agenda-from").GetAttribute("value").Should().Be(fromInput, "the inputs show the window the address names, in the header's zone");
        Queried().Should().BeEmpty("nothing was asked of the scheduler for a window the page could refuse itself");
        page.Find("[data-testid=agenda-invalid]").TextContent.Should().Contain("Nothing is listed");
        page.FindAll("[aria-pressed=true]").Should().BeEmpty("the address names no preset");
        context.CurrentUri.Should().EndWith(address, "the address keeps the window it named");
    }

    /// <summary>
    /// A window typed in ends; Refresh holds it to the rules again before reading, and says so in the header's zone.
    /// </summary>
    [Test]
    public void RefreshingAWindowThatHasEndedSaysSoInTheHeadersZoneWithoutARead()
    {
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        context.Navigate("/quartz/agenda?from=2026-10-05T14:00:00Z&to=2026-10-05T15:00:00Z");
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForElement("[data-testid=agenda-listing]");

        context.Clock.Advance(TimeSpan.FromHours(1));
        page.Find("[data-testid=refresh]").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be(
            "To must be later than now, Mon 5 Oct 18:23: the agenda lists what will fire. History lists what ran."));
        Queried().Should().ContainSingle("the ended window was not asked for again");
        page.FindAll("[data-testid=agenda-listing]").Should().BeEmpty();
    }

    /// <summary>
    /// A window the page refuses is what the address says while it is on screen, so a reload shows the same refusal,
    /// not the preset the page was on before.
    /// </summary>
    [Test]
    public void ARefusedWindowIsWrittenIntoTheAddressAsTyped()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("agenda?preset=next-24-hours"));

        page.Find("#agenda-from").Change("2026-10-06T04:00");
        page.Find("#agenda-to").Change("2026-10-06T02:00");
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be("To must be after From."));
        context.CurrentUri.Should().EndWith("agenda?from=2026-10-06T04%3A00%3A00Z&to=2026-10-06T02%3A00%3A00Z");
        page.Find("#agenda-from").GetAttribute("value").Should().Be("2026-10-06T04:00", "the inputs keep what was typed");
        Queried().Should().ContainSingle();

        page.Find("#agenda-from").Change(string.Empty);
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be("From and To must each be a date and time."));
        context.CurrentUri.Should().EndWith("agenda", "an input that says no time names no window and no preset");
        page.Find("[data-testid=agenda-input-error]").TextContent.Should().Be("From and To must each be a date and time.",
            "the page's own change of address leaves the refusal on screen");
        Queried().Should().ContainSingle();
    }

    [Test]
    public void TheWindowAndTheGroupRoundTripThroughTheAddress()
    {
        GivenFires([]);
        context.Navigate("/quartz/agenda?from=2026-10-06T00:00:00Z&to=2026-10-06T06:00:00Z&group=reports");

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Queried().Should().ContainSingle().Which.Should().Match<DashboardUpcomingFiresQuery>(query =>
            query.From == new DateTimeOffset(2026, 10, 6, 0, 0, 0, TimeSpan.Zero)
            && query.To == new DateTimeOffset(2026, 10, 6, 6, 0, 0, TimeSpan.Zero)
            && query.GroupContains == "reports"));
        page.Find("#agenda-from").GetAttribute("value").Should().Be("2026-10-06T00:00");
        page.Find("#agenda-group").GetAttribute("value").Should().Be("reports");

        page.Find("#agenda-group").Change("billing");
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("agenda?from=2026-10-06T00%3A00%3A00Z&to=2026-10-06T06%3A00%3A00Z&group=billing"));
        Queried()[^1].GroupContains.Should().Be("billing");
    }

    [Test]
    public void TheDefaultWindowIsWrittenIntoTheAddress()
    {
        GivenFires([]);

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("agenda?preset=next-24-hours",
            "a reload or a bookmark computes the preset's window again from now, so it never goes stale"));
        Queried().Should().ContainSingle("writing the address reads nothing again");
        page.Find("[data-preset=next-24-hours]").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Test]
    public void APresetInTheAddressIsComputedFromNowAndPressed()
    {
        GivenFires([]);
        context.Navigate("/quartz/agenda?preset=next-hour&group=reports");

        IRenderedComponent<Agenda> page = context.Render<Agenda>();

        page.WaitForAssertion(() => Queried().Should().ContainSingle().Which.Should().Match<DashboardUpcomingFiresQuery>(query =>
            query.From == now && query.To == now.AddHours(1) && query.GroupContains == "reports"));
        page.Find("[data-preset=next-hour]").GetAttribute("aria-pressed").Should().Be("true");
        context.CurrentUri.Should().EndWith("agenda?preset=next-hour&group=reports", "the address keeps the preset, not a window");

        context.Clock.Advance(TimeSpan.FromHours(2));
        page.Find("[data-testid=refresh]").Click();

        // A preset's window is computed again from now.
        page.WaitForAssertion(() => Queried()[^1].Should().Match<DashboardUpcomingFiresQuery>(query =>
            query.From == now.AddHours(2) && query.To == now.AddHours(3)));
    }

    [Test]
    public void ChoosingAPresetWritesItIntoTheAddressAndATypedWindowWritesTheWindow()
    {
        GivenFires([]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => Queried().Should().ContainSingle());

        page.Find("[data-preset=next-7-days]").Click();
        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("agenda?preset=next-7-days"));

        page.Find("#agenda-from").Change("2026-10-06T00:00");
        page.Find("#agenda-to").Change("2026-10-06T06:00");
        page.Find(".qz-agenda-apply").Click();

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("agenda?from=2026-10-06T00%3A00%3A00Z&to=2026-10-06T06%3A00%3A00Z"));
        page.FindAll("[aria-pressed=true]").Should().BeEmpty();
    }

    /// <summary>
    /// One read can compute over thousands of triggers, so the page reads on load, on a change and on Refresh only.
    /// </summary>
    [Test]
    public void ThePageReadsNothingOnATimer()
    {
        GivenFires([Fire(nightly, now.AddMinutes(10))]);
        IRenderedComponent<Agenda> page = context.Render<Agenda>();
        page.WaitForAssertion(() => Queried().Should().ContainSingle());

        context.Clock.Advance(TimeSpan.FromMinutes(5));

        Queried().Should().ContainSingle();
        page.Find("[data-testid=refresh]").Click();
        page.WaitForAssertion(() => Queried().Should().HaveCount(2, "Refresh reads the same window again"));
    }

    [Test]
    public void TheNavigationHasTheAgendaAfterTheTimelineAndHighlightsItOnThePage()
    {
        context.Navigate("/quartz/agenda");

        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        List<string> labels = menu.TextOfAll(".qz-nav-link-text");
        labels.IndexOf("Agenda").Should().Be(labels.IndexOf("Timeline") + 1);
        menu.FindAll("a.qz-nav-active").Select(link => link.TextContent.Trim()).Should().Equal(["Agenda"]);
    }

    private List<DashboardUpcomingFiresQuery> Queried()
    {
        return Fake.GetCalls(context.Api)
            .Where(call => call.Method.Name == nameof(IQuartzApiClient.QueryUpcomingFires))
            .Select(call => call.GetArgument<DashboardUpcomingFiresQuery>(1)!)
            .ToList();
    }

    private void GivenFires(List<UpcomingFireDto> fires, DateTimeOffset? cutAt = null, int notComputed = 0)
    {
        A.CallTo(() => context.Api.QueryUpcomingFires(A<string>._, A<DashboardUpcomingFiresQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardUpcomingFiresQuery query, CancellationToken _) =>
                new UpcomingFiresDto(query.From ?? now, query.To, fires) { Cut = cutAt is not null, CutAtUtc = cutAt, TriggersNotComputed = notComputed });
    }

    private static UpcomingFireDto Fire(TriggerKeyDto trigger, DateTimeOffset at, TriggerState state = TriggerState.Normal)
    {
        return new UpcomingFireDto(at, trigger, new JobKeyDto("reports", "export"), state);
    }

    private static string Normalized(IElement element)
    {
        return string.Join(' ', element.TextContent.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries));
    }
}