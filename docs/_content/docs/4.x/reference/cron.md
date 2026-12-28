---
title: Cron expressions
description: Every field, character and rule of a Quartz.NET cron expression.
moved_from: [/cron-expressions/]
---

For the common schedules and how to use one in a trigger, start with [Cron triggers](../triggers/cron.md).

## Fields

An expression has six fields, and a seventh for the year if you want it. Spaces separate them:

| Field | Values | Special characters |
|---|---|---|
| Second | 0–59 | `,` `-` `*` `/` `H` |
| Minute | 0–59 | `,` `-` `*` `/` `H` |
| Hour | 0–23 | `,` `-` `*` `/` `H` |
| Day of month | 1–31 | `,` `-` `*` `/` `?` `L` `W` `H` |
| Month | 1–12 or `JAN`–`DEC` | `,` `-` `*` `/` `H` |
| Day of week | 1–7 or `SUN`–`SAT` | `,` `-` `*` `/` `?` `L` `#` `H` |
| Year, optional | 1970 to 100 years from now | `,` `-` `*` `/` |

- **In the day of week, 1 is Sunday.** Write names, and nobody has to remember it.
- Upper and lower case are the same.
- Names have three letters: `JAN`, not `JANUARY`.

## Special characters

| Character | Meaning | Example |
|---|---|---|
| `*` | Every value | `*` in the minute field: every minute |
| `?` | Any day. Only in the two day fields | `0 0 9 10 * ?`: 9:00 on the 10th |
| `,` | A list | `MON,WED,FRI` |
| `-` | A range. It can wrap | `22-2`: 22, 23, 0, 1, 2 |
| `/` | From a value, in steps | `5/15`: 5, 20, 35, 50 |
| `L` | The last one | See [Last day](#last-day-l) |
| `W` | The nearest weekday | See [Nearest weekday](#nearest-weekday-w) |
| `#` | The nth weekday of the month | See [Nth weekday](#nth-weekday) |
| `H` | A value chosen from the trigger's name | See [Spread the load](#spread-the-load-with-h) |

### Steps: `/` {#steps}

- `*/15` is the same as `0/15`.
- Steps start again in each larger unit. `0 0/45 * * * ?` runs at :00 and :45 of every hour, so the gaps are 45 and 15 minutes. For an even interval, use a [simple trigger](../triggers/simple.md).
- `1/3` in the day of month is the 1st, 4th, 7th and so on, and starts again next month.
- A range can have steps: `8-18/2` is 8, 10, 12, 14, 16 and 18.
- A name can have steps: `JAN/2` is every other month from January. Before 4.10, the step after a month was ignored.
- `MON/2` (4.1 and later) is Monday, Wednesday and Friday. **It is not every second Monday.** Use a [recurrence rule](../triggers/recurrence.md) for that.

### Last day: `L`

| Field | Expression | Runs on |
|---|---|---|
| Day of month | `L` | The last day of the month |
| | `L-3` | Three days before the last day |
| | `LW` | The last weekday of the month |
| | `LW-2` | Two days before the last weekday |
| | `1,15,L` | The 1st, the 15th and the last day |
| Day of week | `FRIL` or `6L` | The last Friday of the month |
| | `L` | Saturday |

The offset after `L-` or `LW-` can be up to 30.

### Nearest weekday: `W`

`15W` is the weekday, Monday to Friday, closest to the 15th. If the 15th is a Saturday, it is Friday the 14th. If it is a Sunday, it is Monday the 16th.

It stays in the month: `1W` is Monday the 3rd when the 1st is a Saturday. It takes one day, not a range.

### Nth weekday: `#` {#nth-weekday}

`FRI#3` or `6#3` is the third Friday. A month without a fifth Friday has no run for `FRI#5`. It takes one weekday, not a list.

## The two day fields

| Day of month | Day of week | Runs on |
|---|---|---|
| `15` | `?` | The 15th |
| `?` | `MON` | Every Monday |
| `15` | `MON` | The 15th, **and** every Monday |
| `*` | `?` | Every day |

A day field that is exactly `*` or `?` restricts nothing. When both name days, the job runs on either. To run only when the 13th is a Friday, combine the expression with a [calendar](../triggers/calendars.md).

## Macros

| Macro | Same as | Runs |
|---|---|---|
| `@hourly` | `0 0 * * * ?` | Every hour |
| `@daily`, `@midnight` | `0 0 0 * * ?` | At midnight |
| `@weekly` | `0 0 0 ? * SUN` | At midnight on Sunday |
| `@monthly` | `0 0 0 1 * ?` | At midnight on the 1st |
| `@yearly`, `@annually` | `0 0 0 1 1 ?` | At midnight on January 1 |

They work wherever you can write an expression, and the long form is stored. There is no `@reboot`. To run a job when the app starts, see [Run a job once](../jobs/run-once.md).

## Spread the load with `H`

`H` stands for one value that Quartz computes from the trigger's name and group. It is always the same for the same name:

| Expression | Runs |
|---|---|
| `0 H H * * ?` | Once a day, at some hour and minute |
| `0 H H(0-7) * * ?` | Once a day between 0:00 and 7:59 |
| `0 H/15 * * * ?` | Every 15 minutes, from some minute on |
| `0 H(0-29)/10 * * * ?` | Every 10 minutes, starting in the first half hour |

- The trigger stores the computed expression, such as `0 23 3 * * ?`.
- `H` can be in a list: `H,30,45`.
- `H` does not work in the year, or together with `L`, `W` or `#`.
- Give the trigger a name with `WithIdentity`. Without one, the name is random and so is the time.

Without a trigger there is no name, so pass a key:

<!-- snippet: sample_reference_cron_hash -->
```csharp
CronExpression nightly = CronExpression.ParseWithHash(
    "0 H H(0-5) * * ?",
    hashKey: "clean-up");
```
<!-- endSnippet -->

`TryParseWithHash` does the same for text a user typed, and returns `false` instead of throwing.

## Check an expression

[Try a schedule](../triggers/try.md) shows what an expression means and its next runs. In code, ask the parser and print the next times. A wrong day is easy to see in a list of dates:

<!-- snippet: sample_reference_cron_preview -->
```csharp
if (!CronExpression.TryParse(text, out CronExpression? expression))
{
    Console.WriteLine("Quartz.NET cannot read that expression");
    return;
}

DateTimeOffset? next = expression.GetNextValidTimeAfter(DateTimeOffset.UtcNow);
for (int i = 0; i < 5 && next is not null; i++)
{
    Console.WriteLine(TimeZoneInfo.ConvertTime(next.Value, expression.TimeZone));
    next = expression.GetNextValidTimeAfter(next.Value);
}
```
<!-- endSnippet -->

- [](api:Quartz.CronExpression.Parse) throws a `FormatException` that says what is wrong.
- `GetNextValidTimeAfter` returns `null` when there are no more times.
- The compiler checks expressions that are written as text in your code. See [QZ0001](diagnostics.md#qz0001-invalidcronexpression).

Websites that explain cron are made for other dialects. They do not agree with Quartz.NET on everything.

## Build an expression in code

<!-- snippet: sample_reference_cron_builder -->
```csharp
CronExpression weekdays = CronExpressionBuilder.Create()
    .Every(TimeSpan.FromMinutes(15))
    .WithHourRange(8, 17)
    .OnWeekdays()
    .Build(); // 0 0/15 8-17 ? * MON-FRI

CronExpression twiceAWeek = CronExpressionBuilder.Create()
    .AtTime(new TimeOnly(9, 30))
    .WithDaysOfWeek(DayOfWeek.Monday, DayOfWeek.Thursday)
    .Build(); // 0 30 9 ? * MON,THU
```
<!-- endSnippet -->

Pass it to a trigger with `WithCronSchedule`, which also takes a lambda (4.3 and later).

| To set | Use |
|---|---|
| A time of day | `AtTime` |
| An interval (4.3) | `Every` |
| Values in one field | `WithHour`, `WithHours`, `WithHourRange`, `WithHourIncrements`, and the same for the other fields |
| Weekdays | `OnWeekdays`, `WithDaysOfWeek` |
| Special days | `OnLastDayOfMonth`, `OnNearestWeekdayOfMonth`, `OnNthDayOfWeekOfMonth`, `OnLastDayOfWeekOfMonth` |

- **Say the minute and the hour.** What you leave out is "every", except the second, which is 0 (`*` before 4.7).
- `Every` takes intervals that divide a minute, an hour or a day evenly, such as 15 minutes or 6 hours. Others throw.
- `Every` and `AtTime` exclude each other.
- You can set a field once, and only one of the two day fields.

## What is refused

These look right but have no meaning in Quartz. The parser refuses them and says what to write:

| Written | Write instead |
|---|---|
| `0 12 * * *` (five fields) | `0 0 12 * * ?`, or read it [as Unix cron](cron-dialects.md) |
| `1-5W` | `1W,2W,3W,4W,5W` |
| `L-3` or `LW` in the day of week | The same in the day of month |
| `MON,FRI#3` | Two triggers |
| `*/0` | `*` |
| `0-10/120` | A step that fits in the field |
| `JANUARY`, `MON-FRIDAY` | `JAN`, `MON-FRI` |
| `MON-FRI#2` | One day: `MON#2` |

## When the clocks change

A run is not lost when a clock change removes its time. [Time zones and daylight saving](../triggers/time-zones.md#when-the-clocks-change) shows what happens.

## Next

- [Cron triggers](../triggers/cron.md): common schedules
- [Unix, Spring and other cron dialects](cron-dialects.md)
- [Triggers](../triggers/index.md): when cron is not enough
