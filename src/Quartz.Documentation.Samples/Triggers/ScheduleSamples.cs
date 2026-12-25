using Microsoft.Extensions.Hosting;

using Quartz.Impl.Calendar;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for intervals.md, recurrence.md, calendars.md and time-zones.md in
/// docs/_content/docs/4.x/triggers/.
/// </summary>
public static class ScheduleSamples
{
    public static void CalendarInterval(IHostApplicationBuilder builder)
    {
        #region sample_triggers_intervals_calendar

        TimeZoneInfo helsinki = TimeZones.FindById("Europe/Helsinki");

        builder.AddQuartz(q => q.ScheduleJob<CleanUp>(trigger => trigger
            .WithIdentity("clean-up")
            .StartAt(DateBuilder.CreateInTimeZone(helsinki)
                .InYear(2027).InMonthOnDay(1, 4)
                .AtHourMinuteAndSecond(3, 0, 0)
                .Build())
            .WithCalendarIntervalSchedule(schedule => schedule
                .WithInterval(10, IntervalUnit.Day)
                .InTimeZone(helsinki)
                .PreserveHourOfDayAcrossDaylightSavings())));

        #endregion
    }

    public static void Daily(IHostApplicationBuilder builder)
    {
        #region sample_triggers_intervals_daily

        builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
            .WithIdentity("sync-orders")
            .WithDailyTimeIntervalSchedule(schedule => schedule
                .WithInterval(72, IntervalUnit.Minute)
                .OnMondayThroughFriday()
                .StartingDailyAt(new TimeOnly(8, 0))
                .EndingDailyAt(new TimeOnly(17, 0))
                .InTimeZone(TimeZones.FindById("Europe/Helsinki")))));

        #endregion
    }

    public static void Recurrence(IHostApplicationBuilder builder)
    {
        #region sample_triggers_recurrence_biweekly

        // Every other Monday at 9:00, counted from the week of the start time
        TimeZoneInfo helsinki = TimeZones.FindById("Europe/Helsinki");

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .StartAt(DateBuilder.CreateInTimeZone(helsinki)
                .InYear(2027).InMonthOnDay(1, 4)
                .AtHourMinuteAndSecond(9, 0, 0)
                .Build())
            .WithRecurrenceSchedule(
                "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO",
                schedule => schedule.InTimeZone(helsinki))));

        #endregion
    }

    public static void Holidays(IHostApplicationBuilder builder)
    {
        #region sample_triggers_calendars_holidays

        builder.AddQuartz(q =>
        {
            q.AddCalendar<HolidayCalendar>(
                "holidays",
                AddCalendarOptions.ReplacingAndUpdatingTriggers,
                calendar =>
                {
                    calendar.TimeZone = TimeZones.FindById("Europe/Helsinki");
                    calendar.AddExcludedDay(new DateOnly(2027, 1, 1));
                    calendar.AddExcludedDay(new DateOnly(2027, 1, 6));
                });

            q.ScheduleJob<SendDigest>(trigger => trigger
                .WithIdentity("send-digest")
                .WithCronSchedule("0 0 7 ? * MON-FRI", schedule => schedule
                    .InTimeZone(TimeZones.FindById("Europe/Helsinki")))
                .WithCalendarName("holidays"));
        });

        #endregion
    }

    public static async Task ReplaceHolidays(
        IScheduler scheduler,
        HolidayCalendar holidays,
        CancellationToken cancellationToken)
    {
        #region sample_triggers_calendars_replace

        holidays.AddExcludedDay(new DateOnly(2027, 5, 1));

        await scheduler.AddCalendar(
            "holidays",
            holidays,
            AddCalendarOptions.ReplacingAndUpdatingTriggers,
            cancellationToken);

        #endregion
    }

    public static void DefaultTimeZone(IHostApplicationBuilder builder)
    {
        #region sample_triggers_time_zones_default

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.UseDefaultTimeZone(TimeZones.FindById("Europe/Helsinki"));

            q.ScheduleJob<SendDigest>(trigger => trigger
                .WithIdentity("send-digest")
                .WithCronSchedule("0 0 7 * * ?")); // 7:00 in Helsinki
        });

        #endregion
    }

    public static void TriggerTimeZone(IHostApplicationBuilder builder)
    {
        #region sample_triggers_time_zones_trigger

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest-new-york")
            .WithCronSchedule("0 0 7 * * ?", schedule => schedule
                .InTimeZone(TimeZones.FindById("America/New_York")))));

        #endregion
    }

    public static void Converter(IHostApplicationBuilder builder)
    {
        #region sample_triggers_time_zones_converter

        builder.AddQuartz(q => q.UseTimeZoneConverter());

        #endregion
    }
}
