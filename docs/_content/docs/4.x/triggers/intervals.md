---
title: Calendar-interval and daily triggers
description: Run a job every few days, weeks or months, or at an interval inside a daily window.
---

A cron step such as `1/10` starts again on the 1st of each month. A calendar-interval trigger keeps counting. This job runs at 3:00 every ten days:

<!-- snippet: sample_triggers_intervals_calendar -->
```csharp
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
```
<!-- endSnippet -->

`DateBuilder` makes the start time, and the start time sets the time of day. Once that date is past, a newly scheduled trigger [runs once at once](misfires.md#a-start-time-in-the-past), unless its misfire instruction is `DoNothing`.

| Method | Default | What it does |
|---|---|---|
| `WithInterval` | 1 day | A number and a unit, from `IntervalUnit.Second` to `IntervalUnit.Year` |
| `InTimeZone` | [The scheduler's](time-zones.md) | The zone whose calendar counts |
| `PreserveHourOfDayAcrossDaylightSavings` | Off | Keeps the time of day when the clocks change |
| `SkipDayIfHourDoesNotExist` | Off | With the setting above: skips the run when the clocks jump over its time |

:::caution[Keep the time of day]
Without `PreserveHourOfDayAcrossDaylightSavings()`, a job at 3:00 runs at 4:00 after the clocks go forward, and stays there until they go back.
:::

A monthly trigger that starts on the 31st moves to the 28th in February and then stays on the 28th. For the last day of every month, use the [cron expression](cron.md) `0 0 3 L * ?`.

## An interval inside a daily window

This job runs at 8:00, 9:12, 10:24 and so on until 17:00, on weekdays. The next day it starts again at 8:00:

<!-- snippet: sample_triggers_intervals_daily -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
    .WithIdentity("sync-orders")
    .WithDailyTimeIntervalSchedule(schedule => schedule
        .WithInterval(72, IntervalUnit.Minute)
        .OnMondayThroughFriday()
        .StartingDailyAt(new TimeOnly(8, 0))
        .EndingDailyAt(new TimeOnly(17, 0))
        .InTimeZone(TimeZones.FindById("Europe/Helsinki")))));
```
<!-- endSnippet -->

| Method | Default | What it does |
|---|---|---|
| `WithInterval` | 1 minute | Seconds, minutes or hours, 24 hours at most |
| `StartingDailyAt`, `EndingDailyAt` | 00:00:00, 23:59:59 | The window |
| `EndingDailyAfterCount` | | Ends the window after this many runs |
| `OnDaysOfTheWeek`, `OnMondayThroughFriday`, `OnSaturdayAndSunday` | Every day | The days |
| `WithRepeatCount` | No limit | Runs per day after the first one |
| `InTimeZone` | [The scheduler's](time-zones.md) | The zone of the window |

A window cannot cross midnight. For 22:00 to 4:00, use two triggers or the cron expression `0 0 22-4 * * ?`.

If the interval divides the hour, cron is simpler: `0 0/15 8-16 ? * MON-FRI`.

## Next

- [Recurrence rules](recurrence.md): every other Monday, the second-to-last Friday
- [Misfires](misfires.md)
- [Time zones and daylight saving](time-zones.md)
