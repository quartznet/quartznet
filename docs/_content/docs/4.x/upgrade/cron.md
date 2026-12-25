---
title: Cron and daylight saving time
description: Cron expressions that 4.x refuses or reads differently, the query that finds them, and the new behavior when clocks change.
---

Check your expressions **before** the upgrade. 4.x parses an expression when it loads the trigger, so a trigger with a refused expression cannot be loaded. An expression with a new meaning just runs at other times.

## Expressions with a new meaning

Nothing is logged for these, because they are valid:

| Expression | 3.x | 4.x |
|---|---|---|
| `MON/2` in day-of-week | Every second Monday | Monday, Wednesday and Friday (`2/2`) |
| `MON-FRI/2` | Monday to Friday | Monday, Wednesday and Friday |
| `JAN/2` in month | January | Every second month from January |
| `JAN-JUN/2` | January to June | January, March and May |

:::caution[MON/2 runs three times a week]
Nothing fails: a trigger with 26 runs a year now has 156. For every second Monday, use a [recurrence rule](../triggers/recurrence.md): `FREQ=WEEKLY;INTERVAL=2;BYDAY=MO`. It counts the weeks from the trigger's start time, so a restart does not shift them.
:::

## Expressions that are refused

3.x ignored a part of each of these. 4.x throws a `FormatException` that says what to write:

| Expression | 3.x read it as | Write |
|---|---|---|
| `1-5W` | `1-5` | `1W,2W,3W,4W,5W`, or drop the `W` |
| `? * L-3`, `? * LW` | Saturday | The same form in day-of-month |
| `MON,FRI#3` | The third Monday | Two triggers |
| `5C` | `5` | A [calendar](../triggers/calendars.md) |
| `*/0`, `5/0`, `0-10/0` | No step | A step of 1 or more |
| `0-10/120` | A step that never matches again | A step inside the field's range |
| `JANUARY`, `SEPT`, `JANUARY-JUNE`, `MON-FRIDAY` | The first three letters, or part of the range | `JAN`, `SEP`, `JAN-JUN`, `MON-FRI` |
| `JAN#2`, `MON-FRI#2`, `0/15X` | Without the last part | Without the last part, or what you meant |

## Check your expressions

Run this on the 3.x database. Replace `QRTZ_` if you use another prefix:

```sql
SELECT SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP, CRON_EXPRESSION
FROM   QRTZ_CRON_TRIGGERS
WHERE  CRON_EXPRESSION LIKE '%C%'   -- also matches DEC and OCT
   OR  CRON_EXPRESSION LIKE '%/%'   -- a step: look for names before it, and for /0
   OR  CRON_EXPRESSION LIKE '%#%'   -- a problem only beside a comma or a range
   OR  CRON_EXPRESSION LIKE '%W%'   -- a problem only after a range
   OR  CRON_EXPRESSION LIKE '%L%';  -- a problem only as L-3 or LW in day-of-week
```

Most matches are fine. Read them with the two tables above.

The query does not find everything:

- **Long names** such as `JANUARY`. `CronExpression.TryParse` of 4.x refuses them, so run your list through it.
- **Expressions in a `CronCalendar`.** They are inside the stored calendar in `QRTZ_CALENDARS`.
- **Expressions in code, configuration and schedule files.**

`TryParse` cannot find the expressions with a new meaning. Read those yourself.

## Expressions from another cron library

3.x refused `* *` in the two day fields, so expressions written for other libraries failed at once. 4.x accepts them, and two forms run on other days than you expect:

- **Numbers for days.** Quartz counts 1 to 7 from Sunday. Most other libraries count 0 to 6. `0 0 2 * * 1` is Sunday in Quartz. Write `MON`.
- **Both day fields set.** `0 0 2 5 * MON` runs on the 5th **and** on every Monday. Cronos runs it only when the 5th is a Monday.

[Cron dialects](../reference/cron-dialects.md) compares them. A five-field crontab line can be read as it is, with `CronFormat.Unix`:

<!-- snippet: sample_upgrade_cron_unix -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("send-digest")
    .WithCronSchedule(CronExpression.Parse("30 4 * * 1", CronFormat.Unix))
    .Build();
```
<!-- endSnippet -->

## When clocks change

No code changes here. Look at each schedule that runs during the hour of a change:

| Schedule | 3.x | 4.x |
|---|---|---|
| Repeats within the hour, such as `0 0/30 * * * ?`, when the hour occurs twice | Runs in one of the two hours | **Runs in both** |
| Fixed time, such as `0 30 2 * * ?`, when the hour occurs twice | Runs once | Runs once |
| Fixed time in the hour that is skipped | Runs at 03:30 | **Runs at 03:00**, when the gap ends |
| Hourly, `0 30 * * * ?`, when an hour is skipped | One run at 03:30 | Runs at 03:00 and 03:30 |
| Calendar interval with `PreserveHourOfDayAcrossDaylightSavings` | Could run at times outside the schedule | Always at the same local time |

A `CronCalendar` that covers the skipped hour now excludes the run at 03:00.

To avoid all of this, give the trigger the time zone UTC. See [Time zones](../triggers/time-zones.md).

## Changes in the API

`CronExpression` is sealed and cannot change after it is created:

| 3.x | 4.x |
|---|---|
| `expression.TimeZone = zone` | `expression = expression.WithTimeZone(zone)` |
| `new CronExpression(s) { TimeZone = zone }` | `new CronExpression(s, zone)` |
| `CronExpression.IsValidExpression(s)` | `CronExpression.TryParse(s, out _)` |
| `CronExpression.ValidateExpression(s)` | `CronExpression.Parse(s)` |
| Both of these with a hash key | `TryParseWithHash`, `ParseWithHash` |
| `new CronExpression(s, hashKey)`, or a seed | `CronExpression.ParseWithHash(s, hashKey)` |
| `GetTimeAfter(date)` | `GetNextValidTimeAfter(date)` |
| `Clone()` | Use the same instance |
| `GetFinalFireTime()`, `MaxYear`, `OnDeserialization` | Removed |

- **A subclass is no longer possible.** Build the text with `CronExpressionBuilder`, or write a [trigger type](../extend/trigger-type.md).
- **`new CronExpression(null)`** throws `ArgumentNullException`, not `ArgumentException`.
- **A `CronScheduleBuilder`** that you use twice no longer changes the triggers it built before.
- **`new CronCalendar(base, expression, timeZone)`** now uses the time zone. 3.x used the local one until you set the property.

New are the macros `@hourly`, `@daily`, `@weekly`, `@monthly` and `@yearly`. See [Cron syntax](../reference/cron.md).

## Next

- [Cron triggers](../triggers/cron.md)
- [Triggers, schedules and time](schedules.md)
- [Behavior that changes silently](behavior.md)
