---
title: Recurrence rules (RRULE)
description: Schedules that cron cannot say, such as every other Monday, written as iCalendar rules.
moved_from: [/tutorial/recurrencetrigger/]
---

A recurrence trigger takes a rule in the format calendar apps use, [RFC 5545](https://www.rfc-editor.org/rfc/rfc5545#section-3.3.10):

<!-- snippet: sample_triggers_recurrence_biweekly -->
```csharp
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
```
<!-- endSnippet -->

The start time matters. It sets the time of day, and `INTERVAL` counts from it. With `StartNow()`, the job runs at the time of day you deployed it. You can also put the time into the rule: `BYHOUR=9;BYMINUTE=0;BYSECOND=0`.

Once the start time is past, a newly scheduled trigger [runs once at once](misfires.md#a-start-time-in-the-past), unless its misfire instruction is `DoNothing`.

## Examples

| Rule | Runs |
|---|---|
| `FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE,FR` | Monday, Wednesday and Friday of every other week |
| `FREQ=DAILY;INTERVAL=3` | Every three days, across month ends |
| `FREQ=MONTHLY;BYDAY=2TU` | The second Tuesday of the month |
| `FREQ=MONTHLY;BYDAY=-2FR` | The second-to-last Friday of the month |
| `FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=1,15` | The 1st and the 15th of every third month |
| `FREQ=YEARLY;BYMONTH=3;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1` | The last weekday of March |

## Parts of a rule

Only `FREQ` is required. Parts are separated by semicolons.

| Part | Values | What it does |
|---|---|---|
| `FREQ` | `SECONDLY` to `YEARLY` | The base unit |
| `INTERVAL` | 1 or more | Every nth unit |
| `COUNT` | 1 or more | Stops after this many runs |
| `UNTIL` | `20271231T235959Z` | Stops at this time |
| `BYDAY` | `MO`, `2MO`, `-1FR` | Days of the week, with an optional position |
| `BYMONTHDAY` | 1 to 31, -1 to -31 | Days of the month. `-1` is the last |
| `BYMONTH` | 1 to 12 | Months |
| `BYHOUR`, `BYMINUTE`, `BYSECOND` | `9,17` | Times of day |
| `BYSETPOS` | 1, -1 | Picks one from the set the other parts give |
| `BYWEEKNO`, `BYYEARDAY` | 1, -1 | Weeks and days of the year |
| `WKST` | `MO` (default) | The first day of the week |

- A rule has `COUNT` or `UNTIL`, not both.
- `COUNT` counts runs that happened. A missed run that is skipped does not count.
- A rule can be 512 characters long in a database.
- The compiler does not check rules. A mistake throws `FormatException` when the trigger is built.

:::caution[Daylight saving differs from cron]
A run at 2:30 on the night the clocks go forward happens at 3:30, where a cron trigger runs at 3:00. An hourly rule runs once in the hour that is repeated in autumn. See [Time zones](time-zones.md#what-each-kind-of-trigger-does).
:::

## Next

- [Cron triggers](cron.md): simpler, when an expression can say it
- [Calendar-interval and daily triggers](intervals.md)
- [Misfires](misfires.md)
