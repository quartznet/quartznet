using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Impl.Calendar;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// Every built-in calendar type can be created from the Calendars page and edited on Calendar Detail (#4413),
/// and replacing a stored calendar asks whether the triggers that use it are updated.
/// </summary>
/// <remarks>
/// Before #4413 the Calendars page created a cron calendar and nothing else, in UTC, and no calendar could be
/// edited. The context's clock reads 14:23 UTC on Monday 5 October 2026.
/// </remarks>
public sealed class CalendarEditorTest
{
    private DashboardComponentContext context = null!;
    private readonly List<AddCalendarRequest> sent = [];

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
        sent.Clear();
        A.CallTo(() => context.Api.AddCalendar(TestData.SchedulerName, A<AddCalendarRequest>._, A<CancellationToken>._))
            .Invokes((string _, AddCalendarRequest request, CancellationToken _) => sent.Add(request))
            .Returns(ValueTask.CompletedTask);
        GivenCalendarNames("existing");
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void AHolidayCalendarIsCreatedWithItsDatesInTheZoneNamed()
    {
        TimeZoneInfo kathmandu = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "office-holidays", "Holiday");
        page.Find("#calendar-time-zone").Change(kathmandu.Id);
        page.Find("#calendar-description").Change("Office holidays");
        AddHoliday(page, "2026-12-25");
        AddHoliday(page, "2026-12-24");
        page.FindAll("[data-testid=calendar-editor-holiday-dates] li .qz-mono").Select(item => item.TextContent).Should().Equal(
            ["2026-12-24", "2026-12-25"], "the list is in date order, whatever order the dates were added in");
        Save(page);

        AddCalendarRequest request = SentOnce(page);
        request.CalendarName.Should().Be("office-holidays");
        request.Replace.Should().BeFalse("a name the scheduler does not hold is a create, which may not replace anything");
        request.UpdateTriggers.Should().BeFalse();
        HolidayCalendar calendar = request.Calendar.Should().BeOfType<HolidayCalendar>().Subject;
        calendar.DaysExcluded.Should().Equal([new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 25)]);
        calendar.TimeZone.Should().Be(kathmandu);
        calendar.Description.Should().Be("Office holidays");
    }

    [Test]
    public void AnAnnualCalendarIsCreatedFromTheDaysTicked()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "christmas", "Annual");
        page.Find("[data-testid=calendar-annual-grid] input[data-month-day='--12-25']").Change(true);
        page.Find("[data-testid=calendar-annual-grid] input[data-month-day='--02-29']").Change(true);
        Save(page);

        AnnualCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<AnnualCalendar>().Subject;
        calendar.DaysExcluded.Should().BeEquivalentTo([new MonthDay(2, 29), new MonthDay(12, 25)]);
        calendar.TimeZone.Should().Be(TimeZoneInfo.Utc, "a new calendar is in UTC until the form says otherwise");
    }

    [Test]
    public void AWeeklyCalendarIsCreatedFromTheDaysTicked()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "no-fridays", "Weekly");
        page.Find("[data-testid=calendar-editor-weekly-days] input[data-day=Saturday]").Change(false);
        page.Find("[data-testid=calendar-editor-weekly-days] input[data-day=Sunday]").Change(false);
        page.Find("[data-testid=calendar-editor-weekly-days] input[data-day=Friday]").Change(true);
        Save(page);

        WeeklyCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<WeeklyCalendar>().Subject;
        calendar.DaysExcluded.Should().BeEquivalentTo([DayOfWeek.Friday],
            "the weekend the form starts with was unticked, and a weekly calendar excludes it unless told not to");
    }

    [Test]
    public void AMonthlyCalendarIsCreatedFromTheDaysTicked()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "month-end", "Monthly");
        page.Find("[data-testid=calendar-editor-monthly-days] input[data-day='31']").Change(true);
        page.Find("[data-testid=calendar-editor-monthly-days] input[data-day='1']").Change(true);
        Save(page);

        MonthlyCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<MonthlyCalendar>().Subject;
        calendar.DaysExcluded.Should().BeEquivalentTo([1, 31]);
    }

    [Test]
    public void ADailyCalendarIsCreatedFromItsRangeAndInversion()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "business-hours", "Daily");
        page.Find("#calendar-daily-start").Change("09:00");
        page.Find("#calendar-daily-end").Change("17:30:00");
        page.Find("#calendar-daily-invert").Change(true);
        Save(page);

        DailyCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<DailyCalendar>().Subject;
        calendar.TimeRange.Should().Be(new TimeRange(new TimeOnly(9, 0), new TimeOnly(17, 30)));
        calendar.InvertTimeRange.Should().BeTrue();
    }

    /// <summary>
    /// 14:23 UTC is 20:08 in Kathmandu, so an expression excluding 02:00 to 04:00 there excludes next from
    /// 02:00 the next morning, which the editor previews as the expression is typed.
    /// </summary>
    [Test]
    public void ACronCalendarIsCreatedAndPreviewedAsItIsTyped()
    {
        TimeZoneInfo kathmandu = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "night", "Cron");
        page.Find("#calendar-time-zone").Change(kathmandu.Id);
        page.Find("#calendar-cron").Input("* * 2-3 ? * *");

        page.WaitForAssertion(() => Text(page.Find("[data-testid=calendar-cron-spans] li")).Should().Be(
            "2026-10-06 02:00:00 +05:45 until 2026-10-06 04:00:00 +05:45"));
        Save(page);

        CronCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<CronCalendar>().Subject;
        calendar.CronExpression.CronExpressionString.Should().Be("* * 2-3 ? * *");
        calendar.TimeZone.Should().Be(kathmandu);
    }

    [Test]
    public void AMistakeIsShownBesideTheFormAndNothingIsSent()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "", "Daily");
        page.Find("#calendar-daily-start").Change("17:00");
        page.Find("#calendar-daily-end").Change("09:00");
        Save(page);

        page.WaitForAssertion(() => page.Find("#calendar-name-error").TextContent.Should().Be("A calendar needs a name: triggers refer to it by that name."));
        page.Find("#calendar-dailyrange-error").TextContent.Should().Be("The range must start before it ends, and may not cross midnight.");
        page.FindAll("[data-testid=calendar-editor-errors]").Should().BeEmpty("the banner is for what the scheduler refused; a field's mistake is said beside it");
        sent.Should().BeEmpty();
    }

    /// <summary>
    /// A field the save found wrong is marked invalid and names its message, which is announced: a screen reader
    /// hears what is wrong and where, and the field's border says it to the eye.
    /// </summary>
    [Test]
    public void AFieldASaveFoundWrongIsMarkedInvalidAndNamesItsMessage()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "", "Daily");
        page.Find("#calendar-time-zone").Change("Mars/Olympus_Mons");
        page.Find("#calendar-daily-start").Change("17:00");
        page.Find("#calendar-daily-end").Change("09:00");
        Save(page);

        page.WaitForAssertion(() => page.Find("#calendar-name").GetAttribute("aria-invalid").Should().Be("true"));
        AssertDescribedBy(page, "#calendar-name", "calendar-name-error", "A calendar needs a name");
        AssertDescribedBy(page, "#calendar-time-zone", "calendar-timezone-error", "Time zone 'Mars/Olympus_Mons' is not one");
        AssertDescribedBy(page, "#calendar-daily-start", "calendar-dailyrange-error", "The range must start before it ends");
        AssertDescribedBy(page, "#calendar-daily-end", "calendar-dailyrange-error", "The range must start before it ends");
        page.Find("#calendar-description").HasAttribute("aria-invalid").Should().BeFalse("nothing is wrong with the description");

        page.Find("#calendar-kind").Change("Cron");
        page.Find("#calendar-cron").Input("not a cron");
        page.WaitForAssertion(() => AssertDescribedBy(page, "#calendar-cron", "calendar-cron-error", "Not a valid cron expression"));
    }

    /// <summary>
    /// What a save found wrong is about the form as it was: a change of type, or any edit, takes it away, so a
    /// holiday calendar does not say its daily range is missing.
    /// </summary>
    [Test]
    public void ASaveErrorGoesWhenTheTypeChangesOrTheFormIsEdited()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "business-hours", "Daily");
        Save(page);
        page.WaitForAssertion(() => page.FindAll(".qz-field-error").Select(error => error.TextContent).Should().Equal(
            "A daily calendar needs a range start.", "A daily calendar needs a range end."));

        page.Find("#calendar-kind").Change("Holiday");

        page.WaitForAssertion(() => page.FindAll(".qz-field-error").Should().BeEmpty("the daily range is not part of a holiday calendar"));

        page.Find("#calendar-kind").Change("Daily");
        Save(page);
        page.WaitForAssertion(() => page.FindAll(".qz-field-error").Should().NotBeEmpty());
        page.Find("#calendar-description").Change("Office hours");

        page.WaitForAssertion(() => page.FindAll(".qz-field-error").Should().BeEmpty("the form the save was about has been edited"));
        page.FindAll("[aria-invalid]").Should().BeEmpty();
    }

    [Test]
    public void SavingUnderANameTheSchedulerHoldsAsksWhetherToUpdateTheTriggersThatUseIt()
    {
        GivenUsers("existing", 3);
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "existing", "Weekly");
        Save(page);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-replace-used-by]").TextContent.Should().Be("3 triggers use it."));
        sent.Should().BeEmpty("a replace waits for the answer");
        A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>.That.Matches(query => query.CalendarName == "existing" && query.Take == 0), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        page.WaitForElement("[data-testid=calendar-replace-update]").Click();

        AddCalendarRequest request = SentOnce(page);
        request.Replace.Should().BeTrue();
        request.UpdateTriggers.Should().BeTrue("the reader asked for the triggers that use it to be recomputed");
        page.FindAll("[data-testid=calendar-replace-dialog]").Should().BeEmpty();
        DashboardActionLogEntry entry = context.ActionLog.GetLatest(1).Should().ContainSingle().Which;
        entry.Action.Should().Be("ReplaceCalendar");
        entry.Target.Should().Be("existing");
        entry.Succeeded.Should().BeTrue();
        entry.Message.Should().Be("Weekly calendar; updateTriggers=true");
    }

    [Test]
    public void AReplaceCanBeCancelled()
    {
        GivenUsers("existing", 0);
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "existing", "Monthly");
        Save(page);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-replace-used-by]").TextContent.Should().Be("No trigger uses it."));
        page.FindAll("[data-testid=calendar-replace-update]").Should().BeEmpty("with no trigger using it there is nothing to update");
        page.WaitForElement("[data-testid=calendar-replace-cancel]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-replace-dialog]").Should().BeEmpty());
        sent.Should().BeEmpty();
    }

    [Test]
    public void ACalendarIsEditedInPlaceKeepingItsZoneAndTheCalendarsUnderIt()
    {
        TimeZoneInfo kathmandu = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        WeeklyCalendar under = new() { TimeZone = TimeZoneInfo.Utc };
        HolidayCalendar holidays = new(under) { TimeZone = kathmandu, Description = "Office holidays" };
        holidays.AddExcludedDay(new DateOnly(2026, 12, 25));
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._)).Returns(holidays);
        GivenUsers("office", 2);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));
        page.WaitForAssertion(() => page.Find("[data-testid=calendar-edit]").Click());

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor-holiday-dates] li .qz-mono").Select(item => item.TextContent).Should().Equal(["2026-12-25"]));
        page.Find("#calendar-time-zone").GetAttribute("value").Should().Be(kathmandu.Id, "the editor starts in the zone the calendar reports");
        page.FindAll("#calendar-name").Should().BeEmpty("an edit keeps the name it is stored under");
        page.FindAll("#calendar-kind").Should().BeEmpty("an edit keeps the type");
        page.Find("[data-testid=calendar-editor-base-kept]").TextContent.Should().Be("The calendar under it is kept as it is.");

        AddHoliday(page, "2026-12-26");
        Save(page);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-replace-used-by]").TextContent.Should().Be("2 triggers use it.",
            "the count is the one the page read with the calendar"));
        Fake.ClearRecordedCalls(context.Api);
        page.WaitForElement("[data-testid=calendar-replace-only]").Click();

        AddCalendarRequest request = SentOnce(page);
        request.CalendarName.Should().Be("office");
        request.Replace.Should().BeTrue();
        request.UpdateTriggers.Should().BeFalse("the reader chose to replace only");
        HolidayCalendar replaced = request.Calendar.Should().BeOfType<HolidayCalendar>().Subject;
        replaced.DaysExcluded.Should().Equal([new DateOnly(2026, 12, 25), new DateOnly(2026, 12, 26)]);
        replaced.TimeZone.Should().Be(kathmandu);
        replaced.Description.Should().Be("Office holidays");
        replaced.CalendarBase.Should().Be(under);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty("the editor closes once the save is applied"));
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly(); // the page reads what is stored now
    }

    [Test]
    public void CalendarDetailSaysHowManyTriggersUseTheCalendarAndLinksToThem()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office days", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("office days", 4);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office days"));

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-used-by] a").TextContent.Should().Be("Used by 4 triggers"));
        page.Find("[data-testid=calendar-used-by] a").GetAttribute("href").Should().Be("quartz/triggers?calendar=office%20days",
            "the Triggers listing filters by calendar, so the count is a link to the triggers it counted");
        A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly(); // a page view counts once, with no trigger read
        A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>.That.Matches(query => query.CalendarName == "office days" && query.Take == 0), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        page.Find("[data-testid=refresh]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office days", A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly(); // Refresh reads the calendar and counts its triggers again, once each
    }

    [Test]
    public void ACountThatCannotBeReadLeavesTheLinkAndTheCalendar()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .ThrowsAsync(new InvalidOperationException("the listing is down"));

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-used-by]").TextContent.Should().Contain("the listing is down"));
        page.Find("[data-testid=calendar-weekly-summary]").TextContent.Should().Be("Excludes Saturday and Sunday, every week.",
            "the calendar is what the page is for, and a count it could not read does not take it away");
    }

    [Test]
    public void ACustomCalendarIsNotOfferedForEditing()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "zone", A<CancellationToken>._))
            .Returns(new BaseCalendar(TimeZoneInfo.Utc));
        GivenUsers("zone", 0);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "zone"));

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-not-editable]").TextContent.Should().Contain("edited in code"));
        page.HasButton("Edit calendar").Should().BeFalse();
        page.HasButton("Delete calendar").Should().BeTrue("deleting a calendar does not need its type understood");
    }

    /// <summary>
    /// A wrong expression is said once, beside it, as it is typed, and goes as soon as the expression parses; it is
    /// not also put in the form's error banner, where a save used to leave it after the expression was fixed.
    /// </summary>
    [Test]
    public void AWrongCronExpressionIsSaidOnceAndGoesWhenItParses()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "night", "Cron");
        page.Find("#calendar-cron").Input("not a cron");
        Save(page);

        page.WaitForAssertion(() => CountOf(page.Find("[data-testid=calendar-editor]").TextContent, "Not a valid cron expression").Should().Be(1,
            "the message is said beside the expression and nowhere else"));
        page.Find("[data-testid=calendar-cron-error]").TextContent.Should().StartWith("Not a valid cron expression: ");
        page.FindAll("[data-testid=calendar-editor-errors]").Should().BeEmpty();
        sent.Should().BeEmpty();

        page.Find("#calendar-cron").Input("* * 2-3 ? * *");

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-editor]").TextContent.Should().NotContain("Not a valid cron expression",
            "the expression parses now, so nothing is wrong with it"));
        page.FindAll("[data-testid=calendar-cron-spans] li").Should().NotBeEmpty("a valid expression is previewed");
    }

    [Test]
    public void AMissingCronExpressionIsSaidBesideItOnSaveAndGoesWhenOneIsTyped()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "night", "Cron");
        page.FindAll("[data-testid=calendar-cron-error]").Should().BeEmpty("a blank field is not wrong until it is saved");
        Save(page);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-cron-error]").TextContent.Should().StartWith("A cron calendar needs an expression"));
        page.Find("#calendar-cron").Input("* * 2");

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-cron-error]").TextContent.Should().StartWith("Not a valid cron expression"));
        page.Find("#calendar-cron").Input("* * 2-3 ? * *");
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-cron-error]").Should().BeEmpty());
    }

    [Test]
    public void AMonthlyCalendarWithNoDayTickedIsWarnedAboutBeforeItIsSaved()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "month-days", "Monthly");

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-editor-excludes-nothing]").TextContent.Should().Be(
            "No day of the month is ticked: saved like this, the calendar excludes nothing."));
        page.Find("[data-testid=calendar-editor-monthly-days] input[data-day='15']").Change(true);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor-excludes-nothing]").Should().BeEmpty());
    }

    [Test]
    public void TheDailyRangeIsTwoTimeFields()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "business-hours", "Daily");

        foreach (string id in new[] { "#calendar-daily-start", "#calendar-daily-end" })
        {
            page.Find(id).GetAttribute("type").Should().Be("time");
            page.Find(id).GetAttribute("step").Should().Be("1", "a range may start or end on a second");
        }
    }

    [Test]
    public void AHolidayIsTakenOffTheListAndSeveralArePastedAtOnce()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "office-holidays", "Holiday");
        page.Find("#calendar-holiday-paste").Change("2026-12-24\n2026-12-25\nBoxing Day\n2026-12-26");
        page.Find("[data-testid=calendar-holiday-paste-add]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor-holiday-dates] li .qz-mono").Select(item => item.TextContent).Should().Equal(
            ["2026-12-24", "2026-12-25", "2026-12-26"]));
        page.Find("[data-testid=calendar-holiday-rejected]").TextContent.Should().Contain("Boxing Day");
        page.Find("#calendar-holiday-paste").GetAttribute("value").Should().Be("Boxing Day", "the lines that were not added stay in the box to be fixed");

        page.Find("[data-testid=calendar-editor-holiday-dates] button[data-date='2026-12-25']").Click();
        Save(page);

        HolidayCalendar calendar = SentOnce(page).Calendar.Should().BeOfType<HolidayCalendar>().Subject;
        calendar.DaysExcluded.Should().Equal([new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26)]);
    }

    [Test]
    public void EscapeClosesTheReplaceQuestionAndSendsNothing()
    {
        GivenUsers("existing", 2);
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "existing", "Weekly");
        Save(page);
        page.WaitForElement("[data-testid=calendar-replace-dialog]");

        page.Find("[data-testid=modal-overlay]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-replace-dialog]").Should().BeEmpty());
        sent.Should().BeEmpty();
    }

    [Test]
    public void ACalendarNoTriggerUsesSaysSoWithoutALink()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "unused", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("unused", 0);

        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "unused"));

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-used-by]").TextContent.Trim().Should().Be("Not used by any trigger"));
        page.FindAll("[data-testid=calendar-used-by] a").Should().BeEmpty("a listing of no triggers is not worth a link");
    }

    [Test]
    public void WhileEditingTheCalendarIsNotAlsoShownBelowTheEditor()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("office", 0);
        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-facts]").Should().ContainSingle());

        page.Find("[data-testid=calendar-edit]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().ContainSingle());
        page.FindAll("[data-testid=calendar-facts]").Should().BeEmpty("the editor holds the type, the zone and the days");

        page.Find("[data-testid=calendar-cancel]").Click();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-facts]").Should().ContainSingle());
    }

    [Test]
    public void TheListingSaysEachCalendarsType()
    {
        GivenCalendarNames("bank", "weekends", "zone", "broken");
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "bank", A<CancellationToken>._)).Returns(new HolidayCalendar());
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "weekends", A<CancellationToken>._)).Returns(new WeeklyCalendar());
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "zone", A<CancellationToken>._)).Returns(new BaseCalendar());
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "broken", A<CancellationToken>._))
            .ThrowsAsync(new InvalidOperationException("no serializer for OfficeClosures"));

        IRenderedComponent<Calendars> page = context.Render<Calendars>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-type]").Select(cell => cell.TextContent).Should().Equal(
            ["Holiday", "Weekly", "Base", "unreadable"]));
        page.FindAll("[data-testid=calendar-type]")[3].GetAttribute("title").Should().Be("no serializer for OfficeClosures",
            "a calendar that cannot be read says why, and the others are still read");
        page.FindAll("thead th").Select(cell => cell.TextContent.Trim()).Take(2).Should().Equal("Name", "Type");
    }

    /// <summary>
    /// The listing comes first: the form to create a calendar opens on asking, closes once it has saved, and the new
    /// calendar's row is picked out and scrolled to, so a phone does not scroll three screens to find either.
    /// </summary>
    [Test]
    public void TheListingComesFirstAndTheFormOpensOnAskingAndClosesAfterASave()
    {
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.Find("[data-testid=calendar-new]").TextContent.Trim().Should().Be("New calendar"));
        page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty("the form is closed until asked for");

        page.Find("[data-testid=calendar-new]").Click();
        Fill(page, "office-holidays", "Holiday");
        AddHoliday(page, "2026-12-25");
        GivenCalendarNames("existing", "office-holidays");
        Save(page);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty("the form closes once it has saved"));
        IElement row = page.FindAll("[data-testid=calendar-row]").Single(candidate => candidate.TextContent.Contains("office-holidays", StringComparison.Ordinal));
        row.ClassList.Should().Contain("qz-row-new");
        page.WaitForAssertion(() => context.JSInterop.Invocations.Should().Contain(invocation =>
            invocation.Identifier == "quartzDashboardDom.revealById" && Equals(invocation.Arguments[0], row.Id)));
        context.Toasts.Messages.Should().Contain(toast => toast.Message == "Created calendar office-holidays.");
        page.Find("[data-testid=calendar-new]");
    }

    [Test]
    public void TheFormCanBeClosedWithoutSaving()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        page.Find("[data-testid=calendar-cancel]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty());
        sent.Should().BeEmpty();
    }

    /// <summary>
    /// The form opens in place of New calendar, which leaves the page with it, so focus goes to the form's first field,
    /// the name, rather than fall to the page's body.
    /// </summary>
    [Test]
    public void TheFormPutsFocusInTheNameAsItOpens()
    {
        IRenderedComponent<Calendars> page = context.Render<Calendars>();

        page.WaitForElement("[data-testid=calendar-new]").Click();

        string name = page.WaitForElement("#calendar-name").ReferenceOf();
        page.WaitForAssertion(() => context.LastFocused().Should().Be(name));
    }

    /// <summary>A form closed without a save gives focus back to New calendar, which comes back in its place.</summary>
    [Test]
    public void ClosingTheFormGivesFocusBackToNewCalendar()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        page.Find("[data-testid=calendar-cancel]").Click();

        string newCalendar = page.WaitForElement("[data-testid=calendar-new]").ReferenceOf();
        page.WaitForAssertion(() => context.LastFocused().Should().Be(newCalendar));
    }

    /// <summary>
    /// A save closes the form, and its Save with it: the saved calendar's row is scrolled to and its link takes focus,
    /// rather than focus fall to the page's body.
    /// </summary>
    [Test]
    public void ASaveGivesFocusToTheSavedCalendarsLink()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .ReturnsLazily(() => new List<string> { "existing" }.Concat(sent.Select(request => request.CalendarName)).ToList());
        IRenderedComponent<Calendars> page = RenderListing();
        Fill(page, "no-fridays", "Weekly");

        Save(page);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty());
        IElement link = page.FindAll("[data-testid=calendar-row] a").Single(anchor => anchor.TextContent.Trim() == "no-fridays");
        string saved = link.ReferenceOf();
        page.WaitForAssertion(() => context.LastFocused().Should().Be(saved));
    }

    /// <summary>
    /// A save whose read answers after the page has moved to another calendar moves no focus: the read is dropped, and
    /// the page it was for has gone, so Edit calendar on the page now shown is not the button the save was about.
    /// </summary>
    [Test]
    public void ASaveWhoseReadIsDroppedMovesNoFocus()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "weekends", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("office", 0);
        GivenUsers("weekends", 0);
        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));
        page.WaitForElement("[data-testid=calendar-edit]").Click();
        Save(page);
        page.WaitForElement("[data-testid=calendar-replace-only]");
        TaskCompletionSource<ICalendar> reread = new();
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new ValueTask<ICalendar>(reread.Task));
        page.WaitForElement("[data-testid=calendar-replace-only]").Click();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty("the save closed the editor"));

        page.Render(parameters => parameters.Add(x => x.CalendarName, "weekends"));
        page.WaitForAssertion(() => page.Find("[data-testid=detail-summary] .qz-key-badge-value").TextContent.Should().Be("weekends"));
        int focusedSoFar = context.Focused().Count;
        int rendersSoFar = page.RenderCount;
        reread.SetResult(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the save's read has answered"));
        context.Focused().Should().HaveCount(focusedSoFar, "the save's read was dropped, and the page it was for has gone");
    }

    /// <summary>
    /// On Calendar Detail the editor puts focus in its first field, the zone, as it opens in place of Edit calendar, and
    /// Edit calendar takes it back as the editor closes, whether it saved or not.
    /// </summary>
    [TestCase("cancel")]
    [TestCase("save")]
    public void CalendarDetailsEditCalendarTakesFocusBackAsTheEditorCloses(string close)
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("office", 0);
        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));

        page.WaitForElement("[data-testid=calendar-edit]").Click();

        string zone = page.WaitForElement("#calendar-time-zone").ReferenceOf();
        page.WaitForAssertion(() => context.LastFocused().Should().Be(zone));

        if (close == "cancel")
        {
            page.Find("[data-testid=calendar-cancel]").Click();
        }
        else
        {
            Save(page);
            page.WaitForElement("[data-testid=calendar-replace-only]").Click();
        }

        string edit = page.WaitForElement("[data-testid=calendar-edit]").ReferenceOf();
        page.WaitForAssertion(() => context.LastFocused().Should().Be(edit));
    }

    [Test]
    public void TheDeleteQuestionsButtonSaysWhatItDoes()
    {
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row] button").First(button => button.TextContent.Trim() == "Delete").Click());

        page.WaitForAssertion(() => page.Find(".qz-confirm-dialog button.qz-button-danger").TextContent.Trim().Should().Be("Delete",
            "the button says the action it takes, not Confirm"));
    }

    /// <summary>
    /// The Delete question is handed the row's Delete, which focus goes back to as it closes, and the listing, which
    /// focus goes to instead when that row has left the page by then. Without the button, focus goes back to whatever
    /// had it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is the page's
    /// heading or its body.
    /// </summary>
    [Test]
    public void TheDeleteQuestionIsHandedTheRowsDeleteAndTheListing()
    {
        GivenCalendarNames("existing", "holidays");
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().HaveCount(2));
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        string control = RowDelete(page, "holidays").ReferenceOf();

        RowDelete(page, "holidays").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, listing));
    }

    /// <summary>
    /// The read an action starts keeps the page on screen until it answers, as Refresh does: the row's Delete the reader
    /// pressed stays where it was, and nothing else takes focus. Behind the spinner, on a store or a host that answers
    /// after a delay, the page and the control with it would leave the screen while the read is out, and focus would fall
    /// to the page's body as the page shrank.
    /// </summary>
    [Test]
    public void AnActionsReadKeepsTheListingOnScreenUntilItAnswers()
    {
        GivenCalendarNames("existing", "holidays");
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().HaveCount(2));
        RowDelete(page, "holidays").Click();
        TaskCompletionSource<List<string>> reread = new();
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .Returns(new ValueTask<List<string>>(reread.Task));
        int focusedSoFar = context.Focused().Count;

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes as the read goes out");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.FindAll("[data-testid=calendar-row]").Should().HaveCount(2, "the listing stays until the new one arrives");
        RowDelete(page, "holidays").Should().NotBeNull();
        context.Focused().Should().HaveCount(focusedSoFar, "focus stays on the Delete the dialog gave it back to");

        reread.SetResult(["existing"]);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().ContainSingle());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// A save on Calendar Detail closes the editor and reads the calendar again behind the calendar on screen, so the
    /// page keeps its height and Edit calendar is back at once, rather than the spinner taking the page while it reads.
    /// </summary>
    [Test]
    public void CalendarDetailReadsTheCalendarAgainBehindTheOneOnScreenAfterASave()
    {
        WeeklyCalendar calendar = new() { TimeZone = TimeZoneInfo.Utc };
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._)).Returns(calendar);
        GivenUsers("office", 0);
        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));
        page.WaitForElement("[data-testid=calendar-edit]").Click();
        Save(page);
        page.WaitForElement("[data-testid=calendar-replace-only]");
        TaskCompletionSource<ICalendar> reread = new();
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new ValueTask<ICalendar>(reread.Task));

        page.WaitForElement("[data-testid=calendar-replace-only]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-editor]").Should().BeEmpty("a save closes the editor"));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.FindAll("[data-testid=calendar-edit]").Should().ContainSingle("Edit calendar is back while the calendar is read again");
        page.Find("[data-testid=detail-summary] .qz-key-badge-value").TextContent.Should().Be("office");

        reread.SetResult(calendar);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-edit]").Should().ContainSingle());
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// A row's Delete closes its dialog before the call, so focus goes back to the row's button, and the read after it
    /// takes the row away with the button: focus goes on to the listing rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingARowsDeleteMovesFocusToTheListingOnceItsRowHasGone()
    {
        List<string> names = ["existing", "holidays"];
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._)).ReturnsLazily(() => names.ToList());
        TaskCompletionSource<bool> deleted = new();
        A.CallTo(() => context.Api.DeleteCalendar(TestData.SchedulerName, "existing", A<CancellationToken>._))
            .Returns(new ValueTask<bool>(deleted.Task));
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().HaveCount(2));
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        RowDelete(page, "existing").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        names.Remove("existing");
        deleted.SetResult(true);

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().ContainSingle());
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// The replace question is handed Save calendar, which opened it and which focus goes back to as it closes, and the
    /// listing, which focus goes to instead when Save cannot take it: a confirmed replace closes the question while Save
    /// is disabled, and one that saves closes the editor with it.
    /// </summary>
    [Test]
    public void TheListingsReplaceQuestionIsHandedSaveCalendarAndTheListing()
    {
        GivenUsers("existing", 0);
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        string listing = page.Find("[data-testid=calendar-results]").ReferenceOf();
        page.WaitForElement("[data-testid=calendar-new]").Click();
        string save = page.WaitForElement("[data-testid=calendar-save]").ReferenceOf();
        Fill(page, "existing", "Monthly");

        Save(page);

        page.WaitForElement("[data-testid=calendar-replace-dialog]");
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(save, listing));
    }

    /// <summary>
    /// On Calendar Detail the replace question falls back to the page's heading, which stays as the editor closes.
    /// </summary>
    [Test]
    public void CalendarDetailsReplaceQuestionIsHandedSaveCalendarAndTheHeading()
    {
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, "office", A<CancellationToken>._))
            .Returns(new WeeklyCalendar { TimeZone = TimeZoneInfo.Utc });
        GivenUsers("office", 0);
        IRenderedComponent<CalendarDetail> page = context.Render<CalendarDetail>(parameters => parameters.Add(x => x.CalendarName, "office"));
        page.WaitForElement("[data-testid=calendar-edit]");
        string heading = page.Find("h1").ReferenceOf();
        page.Find("[data-testid=calendar-edit]").Click();
        string save = page.WaitForElement("[data-testid=calendar-save]").ReferenceOf();

        Save(page);

        page.WaitForElement("[data-testid=calendar-replace-dialog]");
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(save, heading));
    }

    /// <summary>
    /// A confirmed replace closes its question while Save calendar is disabled, which cannot take focus, so a replace
    /// the scheduler refuses gives Save focus once it has ended: the editor stays open, the reason beside Save.
    /// </summary>
    [Test]
    public void ARefusedReplaceGivesFocusBackToSaveCalendar()
    {
        GivenUsers("existing", 0);
        A.CallTo(() => context.Api.AddCalendar(TestData.SchedulerName, A<AddCalendarRequest>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("The store refused the calendar."));
        IRenderedComponent<Calendars> page = RenderListing();
        string save = page.Find("[data-testid=calendar-save]").ReferenceOf();
        Fill(page, "existing", "Monthly");
        Save(page);

        page.WaitForElement("[data-testid=calendar-replace-only]").Click();

        page.WaitForAssertion(() => context.LastFocused().Should().Be(save));
        page.FindAll("[data-testid=calendar-editor]").Should().ContainSingle("a refused replace leaves the editor open");
    }

    /// <summary>
    /// "Every day excluded" is about the days ticked as a whole: the group of day checks is the field that is marked
    /// invalid and names the message, as any other field the save found wrong is.
    /// </summary>
    [TestCase("Weekly", "[data-testid=calendar-editor-weekly-days] input", "A weekly calendar that excludes every day")]
    [TestCase("Monthly", "[data-testid=calendar-editor-monthly-days] input", "A monthly calendar that excludes every day")]
    public void TickingEveryDayMarksTheDayGroupInvalid(string kind, string checks, string message)
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "every-day", kind);
        foreach (AngleSharp.Dom.IElement check in page.FindAll(checks).Where(check => !check.HasAttribute("checked")).ToList())
        {
            page.Find(checks + "[data-day='" + check.GetAttribute("data-day") + "']").Change(true);
        }

        Save(page);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-editor-days]").GetAttribute("aria-invalid").Should().Be("true"));
        IElement group = page.Find("[data-testid=calendar-editor-days]");
        group.GetAttribute("role").Should().Be("group");
        group.GetAttribute("aria-describedby").Should().Be("calendar-rules-error");
        IElement said = page.Find("#calendar-rules-error");
        said.GetAttribute("role").Should().Be("alert");
        said.TextContent.Should().StartWith(message);
        sent.Should().BeEmpty();
    }

    [Test]
    public void AWeeklyCalendarWithNoDayTickedIsWarnedAboutBeforeItIsSaved()
    {
        IRenderedComponent<Calendars> page = RenderListing();

        Fill(page, "no-days", "Weekly");
        page.FindAll("[data-testid=calendar-editor-excludes-nothing]").Should().BeEmpty("a new weekly calendar starts with the weekend ticked");
        page.Find("[data-testid=calendar-editor-weekly-days] input[data-day=Saturday]").Change(false);
        page.Find("[data-testid=calendar-editor-weekly-days] input[data-day=Sunday]").Change(false);

        page.WaitForAssertion(() => page.Find("[data-testid=calendar-editor-excludes-nothing]").TextContent.Should().Be(
            "No day of the week is ticked: saved like this, the calendar excludes nothing."));
    }

    /// <summary>
    /// The listing reads each calendar once for its type, eight at a time and no more than 200 of them, as the
    /// dashboard page says: a scheduler with 250 calendars costs 200 reads, never 250 at once.
    /// </summary>
    [Test]
    public void TheTypesAreReadEightAtATimeAndNoMoreThanTwoHundred()
    {
        TaskCompletionSource<ICalendar> held = GivenTypeReadsHeld(250, out Func<int> reads);

        IRenderedComponent<Calendars> page = context.Render<Calendars>();

        page.WaitForAssertion(() => reads().Should().Be(8, "eight reads are out at once, and the rest wait for one to end"));
        held.SetResult(new WeeklyCalendar());

        page.WaitForAssertion(() => page.FindAll("[data-testid=calendar-row]").Should().HaveCount(250), TimeSpan.FromSeconds(5));
        reads().Should().Be(200, "no more than 200 calendars are read for their type");
        page.Find("[data-testid=calendar-types-capped]").TextContent.Should().Be("The type is read for the first 200 calendars only.");
        List<string> types = page.FindAll("[data-testid=calendar-type]").Select(cell => cell.TextContent).ToList();
        types.Take(200).Should().OnlyContain(type => type == "Weekly");
        types.Skip(200).Should().OnlyContain(type => type == "—", "a calendar past the limit is listed without its type");
    }

    /// <summary>
    /// Leaving the page stops the type reads: the reads already out finish, and none of those still waiting starts.
    /// </summary>
    /// <remarks>
    /// The race this holds: a cancelled wait for a slot can still be handed one, by a read that ends before the
    /// semaphore has taken the cancelled waiter off its queue. CI saw 12 and 16 reads here. Every read is therefore
    /// checked as it is made, for a page that had already gone, which no timing can hide; and the count is read once
    /// it has stopped moving.
    /// </remarks>
    [Test]
    public async Task LeavingThePageStopsTheTypeReads()
    {
        TaskCompletionSource<ICalendar> held = GivenTypeReadsHeld(250, out Func<int> reads, out Func<int> readsAfterLeaving);
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => reads().Should().Be(8));

        await context.DisposeComponentsAsync();
        held.SetResult(new WeeklyCalendar());

        (await Settled(reads)).Should().Be(8, "the reads still waiting when the page went are not made");
        readsAfterLeaving().Should().Be(0, "no read is made with the page's token already cancelled");
    }

    /// <summary>
    /// <paramref name="count" /> once it has not moved for 200 ms, or after two seconds: what is left to run after
    /// the reads are released is the reads' own continuations, which take far less.
    /// </summary>
    private static async Task<int> Settled(Func<int> count)
    {
        int last = count();
        System.Diagnostics.Stopwatch quiet = System.Diagnostics.Stopwatch.StartNew();
        System.Diagnostics.Stopwatch total = System.Diagnostics.Stopwatch.StartNew();
        while (quiet.ElapsedMilliseconds < 200 && total.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(10);
            int now = count();
            if (now != last)
            {
                last = now;
                quiet.Restart();
            }
        }

        return last;
    }

    /// <summary>
    /// The scheduler holds <paramref name="count" /> calendars, and every read of one waits on the source answered,
    /// so a case decides when the reads end. <paramref name="reads" /> says how many have been made.
    /// </summary>
    private TaskCompletionSource<ICalendar> GivenTypeReadsHeld(int count, out Func<int> reads)
    {
        return GivenTypeReadsHeld(count, out reads, out _);
    }

    /// <param name="readsAfterLeaving">How many reads were made with the page's token already cancelled.</param>
    private TaskCompletionSource<ICalendar> GivenTypeReadsHeld(int count, out Func<int> reads, out Func<int> readsAfterLeaving)
    {
        GivenCalendarNames(Enumerable.Range(1, count).Select(index => "calendar-" + index.ToString("000", System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        TaskCompletionSource<ICalendar> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int made = 0;
        int madeAfterLeaving = 0;
        A.CallTo(() => context.Api.GetCalendar(TestData.SchedulerName, A<string>._, A<CancellationToken>._))
            .ReturnsLazily((string _, string _, CancellationToken token) =>
            {
                Interlocked.Increment(ref made);
                if (token.IsCancellationRequested)
                {
                    Interlocked.Increment(ref madeAfterLeaving);
                }

                return new ValueTask<ICalendar>(held.Task);
            });
        reads = () => Volatile.Read(ref made);
        readsAfterLeaving = () => Volatile.Read(ref madeAfterLeaving);
        return held;
    }

    /// <summary>The Delete in the row of the calendar with that name.</summary>
    private static IElement RowDelete(IRenderedComponent<Calendars> page, string calendarName)
    {
        return page.FindAll("[data-testid=calendar-row]")
            .Single(row => row.QuerySelector("a")?.TextContent.Trim() == calendarName)
            .QuerySelectorAll("button")
            .Single(button => button.TextContent.Trim() == "Delete");
    }

    private IRenderedComponent<Calendars> RenderListing()
    {
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.Find("[data-testid=calendar-new]").Click());
        page.WaitForAssertion(() => page.Find("[data-testid=calendar-editor]"));
        return page;
    }

    private static void AssertDescribedBy(IRenderedComponent<Calendars> page, string input, string messageId, string message)
    {
        IElement field = page.Find(input);
        field.GetAttribute("aria-invalid").Should().Be("true", input + " is the field the message is about");
        field.GetAttribute("aria-describedby").Should().Be(messageId);
        IElement said = page.Find("#" + messageId);
        said.GetAttribute("role").Should().Be("alert", "the message is announced as it appears");
        said.TextContent.Should().StartWith(message);
    }

    private static void AddHoliday<T>(IRenderedComponent<T> page, string date) where T : IComponent
    {
        page.Find("#calendar-holiday-add").Change(date);
        page.Find("[data-testid=calendar-holiday-add]").Click();
    }

    private static void Fill(IRenderedComponent<Calendars> page, string name, string kind)
    {
        page.Find("#calendar-name").Change(name);
        page.Find("#calendar-kind").Change(kind);
    }

    private static void Save<T>(IRenderedComponent<T> page) where T : IComponent => page.Find("[data-testid=calendar-save]").Click();

    private AddCalendarRequest SentOnce<T>(IRenderedComponent<T> page) where T : IComponent
    {
        page.WaitForAssertion(() => sent.Should().ContainSingle());
        return sent[0];
    }

    private void GivenCalendarNames(params string[] names)
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._)).Returns(names.ToList());
    }

    private void GivenUsers(string calendarName, int count)
    {
        A.CallTo(() => context.Api.QueryTriggers(TestData.SchedulerName, A<DashboardTriggerQuery>.That.Matches(query => query.CalendarName == calendarName), A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: false, TotalCount: count));
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries));
}
