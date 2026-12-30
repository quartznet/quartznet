using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Impl.Triggers;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Trigger Detail page's one decision — whether this trigger can be rescheduled from the dashboard —
/// and the payload it posts when it can.
/// </summary>
/// <remarks>
/// Rescheduling replaces the trigger, so a payload assembled from the fields on screen quietly drops
/// whatever the page does not show. The page therefore refuses any trigger it cannot rebuild faithfully,
/// which is the behaviour these tests pin.
/// </remarks>
public class TriggerDetailPageTest
{
    private const string TriggerGroup = "CronTriggerGroup";
    private const string TriggerName = "CronTriggerKey";

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Normal);
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>
    /// A masked value of the trigger's data is not drawn (#4321).
    /// </summary>
    [Test]
    public void AMaskedValueIsNotShown()
    {
        context.Options.MaskedJobDataKeys.Add("*password*");
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .UsingJobData("DbPassword", "hunter2")
            .UsingJobData("user", "alice")
            .WithCronSchedule("0 0 7 ? * MON-FRI")
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.FindAll("[data-testid=job-data-masked]").Should().ContainSingle());
        page.Markup.Should().NotContain("hunter2").And.Contain("alice");
    }

    [Test]
    public void AVisitFromTheTimelineReturnsToThatTimeline()
    {
        context.Navigate("/quartz/triggers/CronTriggerGroup/CronTriggerKey?from=timeline&window=1h&group=housekeeping&pan=15");

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            AngleSharp.Dom.IElement link = page.Find("[data-testid=detail-back]");
            link.TextContent.Should().Be("Back to timeline");
            link.GetAttribute("href").Should().EndWith("timeline?window=1h&group=housekeeping&pan=15",
                "the timeline's window, group and pan travel with the link so Back restores the view");
        });
    }

    /// <summary>
    /// The page says the schedule in words, as the listing does, and keeps the expression beside it (#4243).
    /// </summary>
    [Test]
    public void TheScheduleIsInWordsWithTheExpressionBesideIt()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0 0 7 ? * MON-FRI", x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=trigger-schedule] .qz-schedule-description").TextContent.Should().Be("Every weekday at 07:00 (UTC)");
            page.Find("[data-testid=trigger-schedule] .qz-schedule-expression").TextContent.Should().Be("0 0 7 ? * MON-FRI");
        });
    }

    /// <summary>
    /// A shape the describer shows as written is not written twice.
    /// </summary>
    [Test]
    public void AnExpressionWithNoWordsOfItsOwnIsShownOnce()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0 0-5 9-17 * * ?", x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=trigger-schedule] .qz-schedule-description").TextContent.Should().Be("0 0-5 9-17 * * ? (UTC)");
            page.FindAll("[data-testid=trigger-schedule] .qz-schedule-expression").Should().BeEmpty();
        });
    }

    [Test]
    public void ACronTriggerOffersItsExpressionForEditing()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-cron-expression").GetAttribute("value").Should().Be("0/25 * * * * ?",
            "the editor starts from the schedule the trigger is running with");
        page.FindAll("[data-testid=schedule-preview-unsaved]").Should().BeEmpty(
            "the preview is of an edit, and until there is one the saved schedule's fires are Upcoming fires");
    }

    [Test]
    public void SavingACronScheduleClonesTheTriggerAndComputesItsFirstFireFromNow()
    {
        // Started before the pages' clock: a trigger built without a start starts when it is built, on the real one.
        ITrigger trigger = CronTrigger("0/25 * * * * ?");
        ((Quartz.Extensibility.IMutableTrigger) trigger).StartTimeUtc = context.Clock.GetUtcNow().AddDays(-30);
        GivenTrigger(trigger);
        RescheduleRequest? sent = null;
        A.CallTo(() => context.Api.RescheduleJob(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName), A<RescheduleRequest>._, A<CancellationToken>._))
            .Invokes((string _, TriggerKeyDto _, RescheduleRequest request, CancellationToken _) => sent = request);
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-cron-expression").Input("0 0 12 * * ?");
        page.Find("button.qz-schedule-save").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-dialog]"));
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => sent.Should().NotBeNull());
        ICronTrigger cron = (ICronTrigger) sent!.NewTrigger;
        cron.CronExpressionString.Should().Be("0 0 12 * * ?");
        cron.Key.Name.Should().Be(TriggerName);
        cron.CalendarName.Should().Be("SomeCalendar");
        cron.PreviousFireTimeUtc.Should().BeNull("a reschedule replaces the trigger, as the dialog says");
        cron.NextFireTimeUtc.Should().Be(
            new CronExpression("0 0 12 * * ?", cron.TimeZone).GetNextValidTimeAfter(context.Clock.GetUtcNow()),
            "the first fire is the edited expression's first after now, on the dashboard's clock");
    }

    [Test]
    public void ATriggerTheDashboardCannotRebuildIsRefusedRatherThanGuessedAt()
    {
        // A cron trigger of a type the page cannot clone: it has a cron expression to show, so the
        // editor is offered, but posting a CronTriggerImpl back would replace it with a different
        // trigger than the one on screen.
        ICronTrigger foreignCronTrigger = A.Fake<ICronTrigger>();
        A.CallTo(() => foreignCronTrigger.CronExpressionString).Returns("0/25 * * * * ?");
        A.CallTo(() => foreignCronTrigger.Key).Returns(new TriggerKey(TriggerName, TriggerGroup));
        GivenTrigger(foreignCronTrigger);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=schedule-editor-refused]").TextContent.Should().Contain(
            "does not reschedule one", "refusing out loud, before anything is typed, beats rescheduling something the reader did not ask for"));
        page.FindAll("#trigger-cron-expression").Should().BeEmpty();
        page.FindAll("button.qz-schedule-save").Should().BeEmpty();
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public void AnEmptyExpressionIsRefusedBeforeAnythingIsPosted()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-cron-expression").Input("   ");
        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() =>
        {
            AngleSharp.Dom.IElement error = page.Find("[data-testid=schedule-cron-error]");
            error.TextContent.Should().Be("A cron expression is needed.", "said beside the field, as the calendar editor says its own");
            page.Find("#trigger-cron-expression").GetAttribute("aria-describedby").Should().Be(error.Id);
            page.Find("#trigger-cron-expression").GetAttribute("aria-invalid").Should().Be("true");
        });
        page.FindAll("[data-testid=reschedule-dialog]").Should().BeEmpty();
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public void TheHistoryLinkNarrowsToThisTriggerExactly()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.FindAll("a").Single(link => link.TextContent.Contains("View execution history", StringComparison.Ordinal))
            .GetAttribute("href").Should().EndWith($"history?triggerGroup={TriggerGroup}&triggerName={TriggerName}",
                "a text filter would also list a trigger whose name merely contains this one's");
    }

    [Test]
    public void ThePageShowsTheTriggersOverlapPolicy()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0/25 * * * * ?")
            .WithOverlapPolicy(OverlapPolicy.BufferOne)
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Markup.Should().Contain("<th>Overlap policy</th><td>BufferOne</td>",
            "what a trigger does when its last firing is still running is part of what it is"));
    }

    [Test]
    public void ThePageShowsTheTriggersMisfireThresholdOrTheStores()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0/25 * * * * ?")
            .WithMisfireThreshold(TimeSpan.FromMinutes(5))
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Markup.Should().Contain("<th>Misfire threshold</th><td>00:05:00</td>",
            "how late a trigger may fire before it misfires is part of what it is"));
    }

    [Test]
    public void ThePageShowsTheTriggersJobTimeout()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0/25 * * * * ?")
            .WithJobTimeout(TimeSpan.FromMinutes(10))
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=trigger-job-timeout]").TextContent.Should().Be("00:10:00",
            "how long a firing of the trigger may run is part of what it is (#4560)"));
    }

    [Test]
    public void ThePageSaysASimpleTriggerMeasuresFromCompletion()
    {
        GivenTrigger(TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever().MeasureIntervalFromCompletion())
            .Build());

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Markup.Should().Contain("<th>Interval</th><td>Measured from completion</td>",
            "whether the next run waits for this one to end is part of what the trigger is"));
        page.Markup.Should().Contain("5 minutes after each run completes", "and the schedule in words says so too");
    }

    [Test]
    public void ASimpleTriggerIsOfferedItsOwnScheduleEditor()
    {
        GivenTrigger(TestData.SimpleTrigger);

        IRenderedComponent<TriggerDetail> page = Render();

        page.FindAll("#trigger-cron-expression").Should().BeEmpty("a simple trigger's interval is not a cron expression");
        page.Find("[data-testid=schedule-editor-kind]").TextContent.Should().Be("Simple trigger");
        page.FindAll("#trigger-simple-interval").Should().ContainSingle();
        page.Markup.Should().Contain("Every 10377059999 milliseconds, 1001 times",
            "the schedule is said in the trigger's own terms instead: an interval of 120 days and change, to the millisecond");
    }

    /// <summary>
    /// Every kind the dashboard can rebuild is rescheduled in its own terms (#4412).
    /// </summary>
    [TestCase("Cron", "#trigger-cron-expression")]
    [TestCase("Simple", "#trigger-simple-interval")]
    [TestCase("CalendarInterval", "#trigger-calendar-interval")]
    [TestCase("DailyTimeInterval", "#trigger-daily-start")]
    [TestCase("Recurrence", "#trigger-recurrence-rule")]
    public void EveryKindIsOfferedTheFieldsOfItsOwnSchedule(string kind, string field)
    {
        GivenTrigger(TriggerOfKind(kind));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.FindAll(field).Should().ContainSingle());
        page.FindAll("#trigger-time-zone").Should().HaveCount(kind == "Simple" ? 0 : 1, "every kind but simple is read in a time zone");
        page.FindAll("[data-testid=schedule-editor-refused]").Should().BeEmpty();
    }

    [Test]
    public void AnEditIsPreviewedInWordsBeforeItIsSaved()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-simple-interval").Input("30");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=schedule-preview-unsaved]");
            page.Find("[data-testid=schedule-preview-description]").TextContent.Should().Be("Every 30 minutes",
                "the edit is said in words, as the saved schedule is above");
            page.FindAll("[data-testid=schedule-preview-fires] li").Should().HaveCount(5);
        });
    }

    [Test]
    public void ARescheduleSaysWhatItResetsAndPostsNothingUntilConfirmed()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        IRenderedComponent<TriggerDetail> page = Render();
        page.Find("#trigger-simple-interval").Input("30");

        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() =>
        {
            string effects = page.Find("[data-testid=reschedule-effects]").TextContent;
            effects.Should().Contain("its previous fire time, its count of fires and a pending retry are reset");
            effects.Should().NotContain("unpaused", "a trigger that is not paused stays as it is, so only the line that applies is said");
        });
        page.FindAll("[data-testid=reschedule-keeps-pause]").Should().BeEmpty("this trigger is not paused");
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        page.Find("[data-testid=reschedule-cancel]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=reschedule-dialog]").Should().BeEmpty());
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [TestCase("Cron")]
    [TestCase("Simple")]
    [TestCase("CalendarInterval")]
    [TestCase("DailyTimeInterval")]
    [TestCase("Recurrence")]
    public void EachKindIsRescheduledAsItself(string kind)
    {
        ITrigger trigger = TriggerOfKind(kind);
        GivenTrigger(trigger);
        RescheduleRequest? sent = null;
        A.CallTo(() => context.Api.RescheduleJob(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName), A<RescheduleRequest>._, A<CancellationToken>._))
            .Invokes((string _, TriggerKeyDto _, RescheduleRequest request, CancellationToken _) => sent = request);
        IRenderedComponent<TriggerDetail> page = Render();

        switch (kind)
        {
            case "Cron":
                page.Find("#trigger-cron-expression").Input("0 0 12 * * ?");
                break;
            case "Simple":
                page.Find("#trigger-simple-interval").Input("30");
                break;
            case "CalendarInterval":
                page.Find("#trigger-calendar-interval").Input("2");
                break;
            case "DailyTimeInterval":
                page.Find("#trigger-daily-end").Change("18:00:00");
                break;
            default:
                page.Find("#trigger-recurrence-rule").Input("FREQ=WEEKLY;BYDAY=TU;BYHOUR=9;BYMINUTE=0;BYSECOND=0");
                break;
        }

        page.Find("button.qz-schedule-save").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-confirm]"));
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => sent.Should().NotBeNull());
        sent!.NewTrigger.Should().BeOfType(trigger.GetType());
        sent.NewTrigger.Key.Should().Be(trigger.Key);
        sent.NewTrigger.CalendarName.Should().BeNull();
        sent.NewTrigger.NextFireTimeUtc.Should().BeOnOrAfter(context.Clock.GetUtcNow(), "a first fire behind now would be stored as a misfire");
        ((Quartz.Impl.Triggers.TriggerBase) sent.NewTrigger).HasSameScheduleAs((Quartz.Impl.Triggers.TriggerBase) trigger).Should().BeFalse();
        context.ActionLog.GetLatest(10).Should().Contain(entry => entry.Action == "RescheduleTrigger" && entry.Succeeded);
    }

    /// <summary>
    /// A paused trigger keeps its pause through the reschedule, decided by the store in the replace (#4581): the
    /// dashboard no longer pauses it again by hand, which kept the reason and lost the time (#4412).
    /// </summary>
    [Test]
    public void APausedTriggerKeepsItsPauseThroughTheRescheduleWithoutBeingPausedAgain()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Paused);
        A.CallTo(() => context.Api.GetTriggerPause(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(new PauseInfo("vendor outage", "alice", new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero)));
        RescheduleRequest? sent = null;
        A.CallTo(() => context.Api.RescheduleJob(TestData.SchedulerName, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .Invokes((string _, TriggerKeyDto _, RescheduleRequest request, CancellationToken _) => sent = request);
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-keeps-pause]").TextContent.Trim().Should()
            .Be("It is paused, and stays paused with its reason (vendor outage) and who asked (alice)."));
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => sent.Should().NotBeNull());
        sent!.KeepPause.Should().BeTrue("the store keeps the pause in the replace");
        A.CallTo(() => context.Api.PauseTriggerWith(A<string>._, A<TriggerKeyDto>._, A<PauseDetails>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The dialog's line reads as a sentence whatever the pause records. A paused group is said as a fact of its own,
    /// and the record keeps the ungrouped wording: the store cannot say whether the record is the trigger's or its
    /// group's, so it is never put in the group's name. Wording only: every reschedule keeps the pause.
    /// </summary>
    [TestCase("vendor outage", "alice", false, "It is paused, and stays paused with its reason (vendor outage) and who asked (alice).")]
    [TestCase("vendor outage", null, false, "It is paused, and stays paused with its reason (vendor outage).")]
    [TestCase(null, "bob", false, "It is paused, and stays paused, as bob asked.")]
    [TestCase(null, null, false, "It is paused, and stays paused.")]
    [TestCase("own trigger reason", "carol", true, "Its group is paused. It is paused, and stays paused with its reason (own trigger reason) and who asked (carol).")]
    [TestCase("group freeze", null, true, "Its group is paused. It is paused, and stays paused with its reason (group freeze).")]
    [TestCase(null, "carol", true, "Its group is paused. It is paused, and stays paused, as carol asked.")]
    [TestCase(null, null, true, "Its group is paused. It is paused, and stays paused.")]
    public void TheDialogSaysWhatPauseIsKeptInASentence(string? reason, string? requestedBy, bool groupPaused, string expected)
    {
        GivenTrigger(TriggerOfKind("Simple"));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Paused);
        A.CallTo(() => context.Api.GetTriggerPause(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(reason is null && requestedBy is null ? null : new PauseInfo(reason, requestedBy, new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero)));
        if (groupPaused)
        {
            A.CallTo(() => context.Api.QueryTriggerGroups(TestData.SchedulerName, A<DashboardGroupQuery>._, A<CancellationToken>._))
                .Returns(new PagedResult<TriggerGroupDto>([new TriggerGroupDto(TriggerGroup, Paused: true)], HasMore: false, TotalCount: 1));
        }

        IRenderedComponent<TriggerDetail> page = Render();
        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-keeps-pause]").TextContent.Trim().Should().Be(expected));
    }

    [Test]
    public void ATriggerWhoseJobsGroupIsPausedSaysSoBeforeTheRecord()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Paused);
        A.CallTo(() => context.Api.GetTriggerPause(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(new PauseInfo("month end", null, new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero)));
        A.CallTo(() => context.Api.QueryJobGroups(TestData.SchedulerName, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobGroupDto>([new JobGroupDto("CronJobGroup", Paused: true)], HasMore: false, TotalCount: 1));

        IRenderedComponent<TriggerDetail> page = Render();
        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-keeps-pause]").TextContent.Trim().Should()
            .Be("Its job's group is paused. It is paused, and stays paused with its reason (month end)."));
    }

    /// <summary>
    /// A trigger the page read as not paused is rescheduled keeping its pause all the same: one another operator
    /// paused while the dialog was open stays paused, because the store decides from the trigger as it is then.
    /// </summary>
    [Test]
    public void ATriggerReadAsNotPausedIsRescheduledKeepingAPauseMadeSince()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        RescheduleRequest? sent = null;
        A.CallTo(() => context.Api.RescheduleJob(TestData.SchedulerName, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .Invokes((string _, TriggerKeyDto _, RescheduleRequest request, CancellationToken _) => sent = request);
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-confirm]"));
        page.FindAll("[data-testid=reschedule-keeps-pause]").Should().BeEmpty("the trigger is not paused as the page read it");
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => sent.Should().NotBeNull());
        sent!.KeepPause.Should().BeTrue();
        A.CallTo(() => context.Api.PauseTriggerWith(A<string>._, A<TriggerKeyDto>._, A<PauseDetails>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The router's FocusOnNavigate focuses the heading only when the page type changes; a move to another trigger's
    /// page - a stored duplicate's among them - is this same page, which focuses its heading itself.
    /// </summary>
    [Test]
    public void AMoveToAnotherTriggersPageFocusesItsHeading()
    {
        GivenTrigger(TriggerOfKind("Cron"));
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForElement("#trigger-cron-expression");

        // Read at the first render: bunit drops the attribute from its markup when it draws the heading again.
        string heading = page.Find("h1").GetAttribute("blazor:elementreference")!;
        context.JSInterop.Invocations.Should().NotContain(
            invocation => invocation.Identifier == "Blazor._internal.domWrapper.focus",
            "the first visit's heading is the router's to focus");

        page.Render(parameters => parameters
            .Add(x => x.Group, TriggerGroup)
            .Add(x => x.Name, TriggerName + "-copy"));

        page.WaitForAssertion(() => ((ElementReference) LastFocused()).Id.Should().Be(heading));
    }

    /// <summary>
    /// Each of the page's own dialogs is handed the control that opened it, which focus goes back to as it closes, and
    /// the heading, which focus goes to instead when a read has taken that control away by then. Without the control,
    /// focus goes back to whatever had it as the dialog opened: after a click that moves no focus, as Safari's on a
    /// button, that is the page's heading or its body.
    /// </summary>
    [TestCase("Pause")]
    [TestCase("Unschedule")]
    [TestCase("Backfill…")]
    public void EachDialogIsHandedTheControlThatOpenedIt(string opener)
    {
        GivenTrigger(TriggerOfKind("Simple"));
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.HasButton(opener).Should().BeTrue());
        string heading = page.Find("h1").ReferenceOf();
        string control = Button(page, opener).ReferenceOf();

        Button(page, opener).Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, heading));
    }

    /// <summary>
    /// The read an action starts keeps the page on screen until it answers, as Refresh does: Pause the reader
    /// pressed stays where it was, and nothing else takes focus. Behind the spinner, on a store or a host that answers
    /// after a delay, the page and the control with it would leave the screen while the read is out, and focus would fall
    /// to the page's body as the page shrank.
    /// </summary>
    [Test]
    public void AnActionsReadKeepsTheTriggerOnScreenUntilItAnswers()
    {
        ITrigger trigger = TriggerOfKind("Simple");
        GivenTrigger(trigger);
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.HasButton("Pause").Should().BeTrue());
        Button(page, "Pause").Click();
        TaskCompletionSource<ITrigger> reread = new();
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<ITrigger>(reread.Task));
        int reads = Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetTrigger));
        int focusedSoFar = context.Focused().Count;

        page.WaitForElement(".qz-pause-confirm").Click();

        page.WaitForAssertion(() => Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.GetTrigger))
            .Should().BeGreaterThan(reads));
        page.FindAll(".qz-pause-dialog").Should().BeEmpty("the dialog closes as the read goes out");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.FindAll(".qz-key-badge").Should().NotBeEmpty("the trigger stays until the new read arrives");
        page.HasButton("Pause").Should().BeTrue();
        context.Focused().Should().HaveCount(focusedSoFar, "focus stays on the Pause the dialog gave it back to");

        reread.SetResult(trigger);

        page.WaitForAssertion(() => page.FindAll(".qz-key-badge").Should().NotBeEmpty());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The page opened on another trigger, as its continuation link or a copy opens it, clears what it read, so the
    /// spinner stands in until that trigger is read: the trigger on screen is not the one the page is now on.
    /// </summary>
    [Test]
    public void AnotherTriggersPageShowsTheSpinnerUntilThatTriggerArrives()
    {
        ITrigger trigger = TriggerOfKind("Simple");
        GivenTrigger(trigger);
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.HasButton("Pause").Should().BeTrue());
        TaskCompletionSource<ITrigger> other = new();
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<ITrigger>(other.Task));

        page.Render(parameters => parameters
            .Add(x => x.Group, TriggerGroup)
            .Add(x => x.Name, TriggerName + "-copy"));

        page.WaitForAssertion(() => page.FindAll(".qz-loading-spinner").Should().ContainSingle("the trigger on screen is not the one the page is now on"));
        other.SetResult(trigger);
        page.WaitForAssertion(() => page.FindAll(".qz-loading-spinner").Should().BeEmpty());
    }

    /// <summary>
    /// A read still out as the page moves to another trigger is dropped when it answers: it would otherwise go on with
    /// the new trigger's key and write the first trigger over the second. The page's links stay on screen while a
    /// refresh or an action's read is out, so a reader can move on before it answers.
    /// </summary>
    [Test]
    public void AReadThatAnswersAfterThePageMovedToAnotherTriggerIsDropped()
    {
        TaskCompletionSource<ITrigger> firstRead = new();
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName), A<CancellationToken>._))
            .Returns(new ValueTask<ITrigger>(firstRead.Task));
        ITrigger second = TriggerBuilder.Create()
            .WithIdentity(TriggerName + "-copy", TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCronSchedule("0 0 12 * * ?")
            .Build();
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName + "-copy"), A<CancellationToken>._))
            .Returns(second);
        IRenderedComponent<TriggerDetail> page = Render();
        page.Render(parameters => parameters
            .Add(x => x.Group, TriggerGroup)
            .Add(x => x.Name, TriggerName + "-copy"));
        page.WaitForAssertion(() => page.Find("#trigger-cron-expression").GetAttribute("value").Should().Be("0 0 12 * * ?"));
        int rendersSoFar = page.RenderCount;

        firstRead.SetResult(TriggerOfKind("Simple"));

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the first read has answered"));
        page.Find("#trigger-cron-expression").GetAttribute("value").Should().Be("0 0 12 * * ?", "the page shows the trigger it is on");
        page.FindAll("#trigger-simple-interval").Should().BeEmpty("the first trigger's answer is dropped");
    }

    /// <summary>
    /// The reschedule dialog gives focus back to Save schedule, which opened it, whatever had focus as it opened.
    /// </summary>
    [Test]
    public void TheRescheduleDialogReturnsFocusToSaveSchedule()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        IRenderedComponent<TriggerDetail> page = Render();
        string save = page.WaitForElement("button.qz-schedule-save").GetAttribute("blazor:elementreference")!;

        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() =>
        {
            Bunit.JSRuntimeInvocation open = context.JSInterop.Invocations.Last(invocation => invocation.Identifier == "quartzDashboardDialog.open");
            open.Arguments.Should().HaveCount(2, "the dialog is handed the control focus goes back to");
            ((ElementReference) open.Arguments[1]!).Id.Should().Be(save);
        });
    }

    [Test]
    public void RescheduleSaysItIsReschedulingAndSendsOnce()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .Returns(new ValueTask(pending.Task));
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();
        page.WaitForElement("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() =>
        {
            AngleSharp.Dom.IElement save = page.Find("button.qz-schedule-save");
            save.TextContent.Trim().Should().Be("Rescheduling…");
            save.HasAttribute("disabled").Should().BeTrue();
            save.GetAttribute("aria-busy").Should().Be("true");
        });
        page.Find("button.qz-schedule-save").Click();
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        pending.SetResult();
    }

    /// <summary>
    /// The first fire is computed again when the reschedule is confirmed: one computed when Save schedule was pressed
    /// is behind now once the dialog has been open a while, and RescheduleJob keeps it, so the store would fire the
    /// trigger at once as a misfire.
    /// </summary>
    [Test]
    public void AConfirmLeftOpenPostsTheFirstFireAfterTheConfirm()
    {
        GivenTrigger(TriggerOfKind("Simple"));
        RescheduleRequest? sent = null;
        A.CallTo(() => context.Api.RescheduleJob(TestData.SchedulerName, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .Invokes((string _, TriggerKeyDto _, RescheduleRequest request, CancellationToken _) => sent = request);
        IRenderedComponent<TriggerDetail> page = Render();

        // Every 30 minutes from 09:00 a year ago: at 14:23 the first fire is 14:30.
        page.Find("#trigger-simple-interval").Input("30");
        page.Find("button.qz-schedule-save").Click();
        page.WaitForElement("[data-testid=reschedule-confirm]");

        context.Clock.Advance(TimeSpan.FromMinutes(20));
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => sent.Should().NotBeNull());
        sent!.NewTrigger.NextFireTimeUtc.Should().Be(new DateTimeOffset(2026, 10, 5, 15, 0, 0, TimeSpan.Zero),
            "the dialog was confirmed at 14:43, so the first fire is the 15:00 slot, not the 14:30 one Save computed");
        sent.NewTrigger.StartTimeUtc.Should().Be(sent.NewTrigger.NextFireTimeUtc!.Value);
    }

    [Test]
    public void SavingAnUnchangedScheduleSendsNothing()
    {
        GivenTrigger(TriggerOfKind("CalendarInterval"));
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("button.qz-schedule-save").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=schedule-editor-unchanged]"));
        page.FindAll("[data-testid=reschedule-dialog]").Should().BeEmpty();
    }

    [Test]
    public void ARefusalIsShownInTheEditor()
    {
        GivenTrigger(TriggerOfKind("Recurrence"));
        A.CallTo(() => context.Api.RescheduleJob(A<string>._, A<TriggerKeyDto>._, A<RescheduleRequest>._, A<CancellationToken>._))
            .Throws(new SchedulerException("Calendar not found: holidays"));
        IRenderedComponent<TriggerDetail> page = Render();

        page.Find("#trigger-recurrence-rule").Input("FREQ=DAILY;BYHOUR=10;BYMINUTE=0;BYSECOND=0");
        page.Find("button.qz-schedule-save").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=reschedule-confirm]"));
        page.Find("[data-testid=reschedule-confirm]").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=schedule-editor-errors]").TextContent.Should().Contain("Calendar not found: holidays"));
        context.ActionLog.GetLatest(10).Should().Contain(entry => entry.Action == "RescheduleTrigger" && !entry.Succeeded);
    }

    /// <summary>
    /// A trigger its scheduler's start-up declares is stored again at the next start, over whatever an editor
    /// saves, and each editor says so (#4412).
    /// </summary>
    [Test]
    public void TheEditorsOfADeclaredTriggerSayTheChangeLastsUntilTheNextStart()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        GivenDeclaredAtStartup(true);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=declared-at-startup-note]").TextContent.Should().Be(
            "Declared at start-up: this change lasts until the next start.",
            "the cron editor saves a reschedule the next start undoes"));

        page.Find("button.qz-trigger-edit").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=trigger-editor] [data-testid=declared-at-startup-note]").Should().ContainSingle(
            "Edit details is undone the same way"));
    }

    [TestCase(false)]
    [TestCase(null)]
    public void AnEditorSaysNothingOfATriggerTheNextStartDoesNotStoreAgain(bool? declared)
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        GivenDeclaredAtStartup(declared);

        IRenderedComponent<TriggerDetail> page = Render();
        page.Find("button.qz-trigger-edit").Click();

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=trigger-editor]").Should().ContainSingle();
            page.FindAll("[data-testid=declared-at-startup-note]").Should().BeEmpty(
                declared is null ? "a source that cannot say warns of nothing" : "a trigger added at run time keeps an edit");
        });
    }

    [Test]
    public void ADeclarationThatCannotBeReadCostsTheWarningAndNotThePage()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        A.CallTo(() => context.Api.IsTriggerDeclaredAtStartup(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .ThrowsAsync(new HttpRequestException("the host went away"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            page.Find("#trigger-cron-expression").GetAttribute("value").Should().Be("0/25 * * * * ?");
            page.FindAll("[data-testid=declared-at-startup-note]").Should().BeEmpty();
        });
    }

    [Test]
    public void ReadOnlyModeHidesEveryMutatingAction()
    {
        context.Options.ReadOnly = true;
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        GivenDeclaredAtStartup(true);

        IRenderedComponent<TriggerDetail> page = Render();

        // A visitor who may edit nothing needs no warning about an edit.
        A.CallTo(() => context.Api.IsTriggerDeclaredAtStartup(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        page.HasButton("Pause").Should().BeFalse();
        page.HasButton("Resume").Should().BeFalse();
        page.HasButton("Unschedule").Should().BeFalse();
        page.FindAll("[data-testid=schedule-editor]").Should().BeEmpty(
            "a read-only dashboard shows the schedule but does not offer to change it");
        page.Markup.Should().Contain("Upcoming fires",
            "reading the schedule is exactly what a read-only dashboard is for");
        page.FindAll("[data-testid=schedule-preview]").Should().BeEmpty("with no editor there is no edit to preview");
    }

    [Test]
    public void UnschedulingAsksFirstAndThenReturnsToTheListing()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        A.CallTo(() => context.Api.UnscheduleJob(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(true);
        IRenderedComponent<TriggerDetail> page = Render();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Unschedule").Click();
        page.Markup.Should().Contain("Unschedule CronTriggerGroup.CronTriggerKey?",
            "an irreversible action names what it is about to remove");

        A.CallTo(() => context.Api.UnscheduleJob(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        A.CallTo(() => context.Api.UnscheduleJob(
                TestData.SchedulerName,
                new TriggerKeyDto(TriggerGroup, TriggerName),
                A<CancellationToken>._))
            .MustHaveHappened();
        context.Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/quartz/triggers",
            "the trigger the page was showing no longer exists, so staying on it would show a not-found page");
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Action.Should().Be("UnscheduleTrigger",
                "an action taken from the dashboard is recorded whether or not anyone was watching");
    }

    [Test]
    public void UnschedulingATriggerSomebodyElseAlreadyRemovedSaysSoAndStays()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        A.CallTo(() => context.Api.UnscheduleJob(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(false);
        IRenderedComponent<TriggerDetail> page = Render();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Unschedule").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be(
                "Trigger CronTriggerGroup.CronTriggerKey was not unscheduled - it no longer exists.",
                "the scheduler answers whether the trigger was there, and a page that reported success "
                + "either way would tell an operator a cluster peer's removal was their own");
        context.Services.GetRequiredService<NavigationManager>().Uri.Should().NotEndWith("/quartz/triggers",
            "nothing was removed, so there is nothing to return from");
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Succeeded.Should().BeFalse(
                "the action log records what happened, and nothing happened");
    }

    /// <summary>
    /// A waiting trigger's two rows: the parent, as a link to the page that shows it, and the outcomes
    /// that release the wait.
    /// </summary>
    [Test]
    public void AWaitingTriggerLinksToTheTriggerItIsWaitingFor()
    {
        GivenTrigger(ContinuationTrigger(ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, new TriggerKeyDto("nightly", "import"), A<CancellationToken>._))
            .Returns(TriggerState.Normal);

        IRenderedComponent<TriggerDetail> page = Render();

        page.Markup.Should().Contain("Continues after");
        page.Find("td a.qz-details-link[href*='triggers/nightly/import']").TextContent.Should().Be("nightly.import",
            "the parent is a trigger with a page of its own, and 'what is this waiting for' is a "
            + "question whose answer is one click away");
        page.Markup.Should().Contain("Failure or cancellation",
            "the condition is spelled out rather than shown as the flags value the enum prints");
    }

    /// <summary>
    /// A parent somebody removed leaves the continuation naming a trigger that is not there, and parked
    /// in <see cref="TriggerState.Error" />. The page says both rather than linking to a page that would
    /// report the trigger as not found.
    /// </summary>
    [Test]
    public void AWaitingTriggerWhoseParentIsGoneNamesItWithoutLinkingToIt()
    {
        GivenTrigger(ContinuationTrigger(ContinuationCondition.OnSuccess));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, new TriggerKeyDto("nightly", "import"), A<CancellationToken>._))
            .Returns(TriggerState.None);

        IRenderedComponent<TriggerDetail> page = Render();

        page.FindAll("td a.qz-details-link[href*='triggers/nightly/import']").Should().BeEmpty();
        page.Markup.Should().Contain("nightly.import");
        page.Markup.Should().Contain("no longer scheduled",
            "a key that resolves to nothing is what an operator has to know, and a dead link says it "
            + "only to whoever clicks it");
    }

    [Test]
    public void AnOrdinaryTriggerHasNoContinuationRows()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.Markup.Should().NotContain("Continues after",
            "a trigger that waits for nothing has nothing to say about waiting");
    }

    /// <summary>
    /// "Why isn't it firing?" (#4411): a blocked trigger names the firing that holds its job, the node and
    /// since when, and <em>Interrupt</em> asks that firing to stop.
    /// </summary>
    [Test]
    public void ABlockedTriggerNamesTheFiringThatHoldsItsJobAndInterruptsIt()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Blocked);
        A.CallTo(() => context.Api.QueryFireInstances(TestData.SchedulerName, A<DashboardFireInstanceQuery>.That.Matches(query => query.Job != null), A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([HoldingFiring()], HasMore: false, TotalCount: 1));
        A.CallTo(() => context.Api.InterruptFireInstance(TestData.SchedulerName, "fire-7", A<CancellationToken>._)).Returns(true);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("tr[data-check=\"Its job's firings\"]").TextContent.Should()
            .Contain("One running: on node node-b since 2026-10-05 13:00:00"));
        page.Find("[data-testid=trigger-diagnosis-summary]").TextContent.Trim().Should().Be("2 findings may stop this trigger firing.",
            "the trigger is blocked, and the firing is what blocks it");
        page.FindAll("[data-testid=trigger-diagnosis-findings] tr").Select(row => row.GetAttribute("data-check")).Should()
            .Equal(["Trigger", "Its job's firings"], "the findings open the section, ahead of the checks that passed");
        page.FindAll("[data-testid=trigger-diagnosis-checks]").Should().BeEmpty("the checks that passed are behind the toggle");
        page.Find("[data-testid=trigger-diagnosis-toggle]").TextContent.Should().Be("Show the 7 other checks");

        page.Find("[data-testid=trigger-diagnosis-toggle]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=trigger-diagnosis-checks] tr").Should().HaveCount(7));
        page.Find("[data-testid=trigger-diagnosis-toggle]").TextContent.Should().Be("Hide the other checks");
        A.CallTo(() => context.Api.QueryFireInstances(TestData.SchedulerName, A<DashboardFireInstanceQuery>.That.Matches(query =>
                query.Job == new JobKeyDto("CronJobGroup", "CronJobKey")), A<CancellationToken>._))
            .MustHaveHappened();
        page.Find(".qz-diagnosis-interrupt").GetAttribute("aria-label").Should().Be("Interrupt firing fire-7",
            "a screen reader says which firing the button stops");

        page.Find(".qz-diagnosis-interrupt").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.InterruptFireInstance(TestData.SchedulerName, "fire-7", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>
    /// A serial job's trigger whose own firing runs reads Executing, never Blocked (#1416), and is held all the
    /// same once its next fire time passes: the page names the firing that holds it, with Interrupt, and Interrupt
    /// is acknowledged where the button was as well as in a toast.
    /// </summary>
    [Test]
    public void AnExecutingTriggerHeldByItsJobsRunningFiringSaysSoAndInterruptsIt()
    {
        ITrigger trigger = Scheduled(CronTrigger("0 0 12 * * ?"));
        ((Quartz.Extensibility.IMutableTrigger) trigger).NextFireTimeUtc = new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);
        GivenTrigger(trigger);
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Executing);
        A.CallTo(() => context.Api.QueryFireInstances(TestData.SchedulerName, A<DashboardFireInstanceQuery>.That.Matches(query => query.Job != null), A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([HoldingFiring()], HasMore: false, TotalCount: 1));
        A.CallTo(() => context.Api.GetJobDetail(TestData.SchedulerName, new JobKeyDto("CronJobGroup", "CronJobKey"), A<CancellationToken>._))
            .Returns(new JobDetailDto("CronJobKey", "CronJobGroup", "Example.SerialJob", null, Durable: true, RequestsRecovery: false,
                ConcurrentExecutionDisallowed: true, PersistJobDataAfterExecution: null, new JobDataMap()));
        A.CallTo(() => context.Api.InterruptFireInstance(TestData.SchedulerName, "fire-7", A<CancellationToken>._)).Returns(true);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("tr[data-check=\"Its job's firings\"]").TextContent.Should()
            .Contain("Held by its job's running firing fire-7 on node node-b since 2026-10-05 13:00:00"));
        page.Find("[data-testid=trigger-diagnosis-summary]").TextContent.Trim().Should().Be("One finding may stop this trigger firing.");

        page.Find(".qz-diagnosis-interrupt").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=diagnosis-interrupt-requested]").TextContent.Should().Be("Interrupt requested"));
        page.FindAll(".qz-diagnosis-interrupt").Should().BeEmpty("the request was accepted, and the button would only send it again");
        A.CallTo(() => context.Api.InterruptFireInstance(TestData.SchedulerName, "fire-7", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().StartWith("Interrupt requested for firing fire-7");
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).MustHaveHappenedTwiceExactly();
    }

    [Test]
    public void ATriggerWithNothingWrongSaysSo()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis-summary]").TextContent.Trim()
            .Should().Be("Nothing found that stops this trigger firing."));

        // One line, and every check behind the toggle beside it.
        page.FindAll("[data-testid=trigger-diagnosis-checks]").Should().BeEmpty("with nothing found the section is one line until it is opened");
        page.FindAll("[data-testid=trigger-diagnosis-findings]").Should().BeEmpty();
        page.Find("[data-testid=trigger-diagnosis-toggle]").TextContent.Should().Be("Show the 9 checks");
        page.Find("[data-testid=trigger-diagnosis-toggle]").GetAttribute("aria-expanded").Should().Be("false");
    }

    /// <summary>
    /// The toggle says what it will do: "Show the 9 checks" while they are folded away, "Hide the checks" once
    /// they show, and it says which with aria-expanded.
    /// </summary>
    [Test]
    public void TheDiagnosisToggleSaysWhetherItWillShowOrHide()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis-toggle]"));

        page.Find("[data-testid=trigger-diagnosis-toggle]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=trigger-diagnosis-checks] tbody tr").Should().HaveCount(9));
        AngleSharp.Dom.IElement toggle = page.Find("[data-testid=trigger-diagnosis-toggle]");
        toggle.TextContent.Should().Be("Hide the checks");
        toggle.GetAttribute("aria-expanded").Should().Be("true");
        toggle.GetAttribute("aria-controls").Should().Be(page.Find("[data-testid=trigger-diagnosis-checks]").Id);

        toggle.Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=trigger-diagnosis-checks]").Should().BeEmpty());
        page.Find("[data-testid=trigger-diagnosis-toggle]").TextContent.Should().Be("Show the 9 checks");
    }

    /// <summary>
    /// A paused trigger's upcoming fires are its schedule's times, which it does not fire: the page says so above
    /// the list.
    /// </summary>
    [TestCase(TriggerState.Paused, true)]
    [TestCase(TriggerState.Normal, false)]
    public void UpcomingFiresSayWhenThePausedTriggerFiresNone(TriggerState state, bool said)
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(state);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis]"));
        page.FindAll("[data-testid=upcoming-fires-paused]").Should().HaveCount(said ? 1 : 0);
        if (said)
        {
            page.Find("[data-testid=upcoming-fires-paused]").TextContent.Should().Contain("fires none of them until it is resumed");
        }
    }

    /// <summary>
    /// A trigger group's pause shows who paused it, when and why, as the trigger's own and the job group's do.
    /// </summary>
    [Test]
    public void APausedTriggerGroupsReasonShowsInItsFinding()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(TriggerState.Paused);
        A.CallTo(() => context.Api.QueryTriggerGroups(TestData.SchedulerName, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerGroupDto>([new TriggerGroupDto(TriggerGroup, Paused: true)], HasMore: false, TotalCount: 1));
        A.CallTo(() => context.Api.GetTriggerGroupPause(TestData.SchedulerName, TriggerGroup, A<CancellationToken>._))
            .Returns(new PauseInfo("vendor outage", "alice", new DateTimeOffset(2026, 10, 5, 13, 0, 0, TimeSpan.Zero)));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("tr[data-check=\"Trigger group\"]").TextContent.Should()
            .Contain("'CronTriggerGroup' is paused by alice at 2026-10-05 13:00:00").And.Contain("(vendor outage)"));
    }

    /// <summary>
    /// The first render reads the trigger once, and its diagnosis with it: the page read everything twice, once
    /// as it was initialized and once as its parameters were set.
    /// </summary>
    [Test]
    public void TheFirstRenderReadsTheTriggerOnce()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis]"));
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.GetExecutionLimits(TestData.SchedulerName, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A render of the same trigger reads nothing; a navigation to another trigger's page reads that one.
    /// </summary>
    [Test]
    public void AnotherTriggersPageReadsThatTrigger()
    {
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis]"));

        page.Render(parameters => parameters.Add(x => x.Group, TriggerGroup).Add(x => x.Name, TriggerName));
        page.Render(parameters => parameters.Add(x => x.Group, TriggerGroup).Add(x => x.Name, "OtherTrigger"));

        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, "OtherTrigger"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The actions the diagnosis offers keep their own operations: read-only mode offers neither.
    /// </summary>
    [Test]
    public void ReadOnlyModeOffersNoActionInTheDiagnosis()
    {
        context.Options.ReadOnly = true;
        GivenTrigger(Scheduled(CronTrigger("0 0 12 * * ?")));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(TriggerState.Blocked);
        A.CallTo(() => context.Api.QueryFireInstances(TestData.SchedulerName, A<DashboardFireInstanceQuery>.That.Matches(query => query.Job != null), A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([HoldingFiring()], HasMore: false, TotalCount: 1));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=trigger-diagnosis]"));
        page.FindAll(".qz-diagnosis-interrupt, .qz-diagnosis-reset").Should().BeEmpty();
    }

    private static FireInstanceDto HoldingFiring()
    {
        DateTimeOffset firedAt = new(2026, 10, 5, 13, 0, 0, TimeSpan.Zero);
        return new FireInstanceDto("fire-7", new TriggerKeyDto(TriggerGroup, "other"), new JobKeyDto("CronJobGroup", "CronJobKey"), "node-b",
            FireInstanceState.Executing, firedAt, firedAt, ExecutionGroup: null);
    }

    /// <summary>A trigger as a store holds it: with its first fire time computed.</summary>
    private static ITrigger Scheduled(ITrigger trigger)
    {
        ((Quartz.Extensibility.IOperableTrigger) trigger).ComputeFirstFireTimeUtc(null);
        return trigger;
    }

    private static ITrigger ContinuationTrigger(ContinuationCondition condition)
    {
        return TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .StartAfter(new TriggerKey("import", "nightly"), condition)
            .WithCronSchedule("0 0 12 * * ?")
            .Build();
    }

    private static ITrigger CronTrigger(string cronExpression)
    {
        return TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .WithCalendarName("SomeCalendar")
            .WithCronSchedule(cronExpression)
            .Build();
    }

    /// <summary>
    /// A trigger of each kind under this page's key, started a year before the pages' clock, at 09:00 UTC, with no
    /// calendar.
    /// </summary>
    private static ITrigger TriggerOfKind(string kind)
    {
        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(TriggerName, TriggerGroup)
            .ForJob("CronJobKey", "CronJobGroup")
            .StartAt(new DateTimeOffset(2025, 10, 5, 9, 0, 0, TimeSpan.Zero));

        return (kind switch
        {
            "Cron" => builder.WithCronSchedule("0 0 9 * * ?", x => x.InTimeZone(TimeZoneInfo.Utc)),
            "Simple" => builder.WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(15)).RepeatForever()),
            "CalendarInterval" => builder.WithCalendarIntervalSchedule(x => x.WithInterval(1, IntervalUnit.Day).InTimeZone(TimeZoneInfo.Utc)),
            "DailyTimeInterval" => builder.WithDailyTimeIntervalSchedule(x => x
                .OnMondayThroughFriday()
                .StartingDailyAt(new TimeOnly(9, 0))
                .EndingDailyAt(new TimeOnly(17, 0))
                .WithInterval(1, IntervalUnit.Hour)
                .InTimeZone(TimeZoneInfo.Utc)),
            _ => builder.WithRecurrenceSchedule("FREQ=DAILY;BYHOUR=9;BYMINUTE=0;BYSECOND=0", x => x.InTimeZone(TimeZoneInfo.Utc)),
        }).Build();
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<TriggerDetail> page, string label)
    {
        return page.FindAll("button").Single(button => button.TextContent.Trim() == label);
    }

    private object LastFocused()
    {
        return context.JSInterop.Invocations
            .Where(invocation => invocation.Identifier == "Blazor._internal.domWrapper.focus")
            .Last()
            .Arguments[0]!;
    }

    private void GivenDeclaredAtStartup(bool? declared)
    {
        A.CallTo(() => context.Api.IsTriggerDeclaredAtStartup(TestData.SchedulerName, new TriggerKeyDto(TriggerGroup, TriggerName), A<CancellationToken>._))
            .Returns(declared);
    }

    /// <summary>
    /// The upcoming fires stand beside the properties, in the same element, where they stood under the table's fifteen
    /// rows and started a screen down; the stylesheet puts them side by side from a 1280 px window.
    /// </summary>
    [Test]
    public void TheUpcomingFiresStandBesideTheProperties()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=upcoming-fires]"));
        AngleSharp.Dom.IElement columns = page.Find(".qz-detail-columns");
        columns.Children.Select(child => child.ClassName).Should().Equal("qz-table-scroll", "qz-detail-aside");
        columns.Children[0].QuerySelectorAll("table.qz-properties-table").Should().ContainSingle();
        columns.Children[1].QuerySelector("h2")!.TextContent.Should().Be("Upcoming fires");
        columns.Children[1].QuerySelectorAll("[data-testid=upcoming-fires]").Should().ContainSingle();
    }

    /// <summary>
    /// The page offers the actions the trigger's state allows (maintainers/dashboard-ui.md): Pause or Resume,
    /// whichever applies and never both, and Reset error state only for a trigger in error. A normal trigger's row of
    /// actions is five buttons, where it was seven.
    /// </summary>
    [TestCase(TriggerState.Normal, true, false, false)]
    [TestCase(TriggerState.Blocked, true, false, false)]
    [TestCase(TriggerState.Paused, false, true, false)]
    [TestCase(TriggerState.Error, true, false, true)]
    public void TheActionsFollowTheTriggersState(TriggerState state, bool pause, bool resume, bool reset)
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(state);

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.HasButton("Unschedule").Should().BeTrue());
        List<string> actions = page.TextOfAll(".qz-detail-actions button");
        actions.Contains("Pause").Should().Be(pause);
        actions.Contains("Resume").Should().Be(resume);
        actions.Contains("Reset error state").Should().Be(reset);
        if (state == TriggerState.Normal)
        {
            actions.Should().Equal("Pause", "Edit details", "Backfill…", "Duplicate…", "Unschedule");
        }
    }

    /// <summary>
    /// A reset that works takes Reset error state away, the trigger being in error no longer: focus goes on to Pause
    /// beside it rather than fall to the page's body.
    /// </summary>
    [Test]
    public void AResetThatWorksMovesFocusToPauseBesideIt()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));
        TriggerState state = TriggerState.Error;
        A.CallTo(() => context.Api.GetTriggerState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).ReturnsLazily(() => state);
        A.CallTo(() => context.Api.ResetTriggerFromErrorState(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(true);
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.HasButton("Reset error state").Should().BeTrue());
        string pause = Button(page, "Pause").ReferenceOf();
        int focusedSoFar = context.Focused().Count;

        state = TriggerState.Normal;
        page.Find(".qz-detail-actions").QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Reset error state").Click();

        page.WaitForAssertion(() => page.HasButton("Reset error state").Should().BeFalse());
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(pause);
    }

    private void GivenTrigger(ITrigger trigger)
    {
        A.CallTo(() => context.Api.GetTrigger(TestData.SchedulerName, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(trigger);
    }

    private IRenderedComponent<TriggerDetail> Render()
    {
        return context.Render<TriggerDetail>(parameters => parameters
            .Add(x => x.Group, TriggerGroup)
            .Add(x => x.Name, TriggerName));
    }

    /// <summary>The page's own Unschedule is outlined in red and filled on hover, as Shutdown is.</summary>
    [Test]
    public void UnscheduleIsOutlined()
    {
        GivenTrigger(CronTrigger("0/25 * * * * ?"));

        IRenderedComponent<TriggerDetail> page = Render();

        page.WaitForAssertion(() => page.FindAll("button").Single(button => button.TextContent.Trim() == "Unschedule")
            .ClassList.Should().Contain("qz-button-danger-outline").And.NotContain("qz-button-danger"));
    }
}
