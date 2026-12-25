---
title: Unix, Spring and other cron dialects
description: Use a cron expression from a crontab, Kubernetes, Spring, Cronos or NCrontab in Quartz.NET.
---

**Write weekdays as names.** `MON` is Monday in every dialect. The number 1 is Sunday in Quartz and Monday in the others.

| From | Fields | What to do |
|---|---|---|
| Unix crontab, Kubernetes `CronJob` | 5 | Pass `CronFormat.Unix` |
| Spring `@Scheduled` | 6 | Replace weekday numbers with names |
| Cronos, NCrontab | 5 | Pass `CronFormat.Unix` |
| Cronos, NCrontab with seconds | 6 | Replace weekday numbers with names |
| Java Quartz | 6 or 7 | Check `H`, both day fields and `MON/2` |

After that, [print the next few times](cron.md#check-an-expression) and compare them with what you expect.

## Unix: five fields

A crontab line has no seconds, and numbers the weekdays 0–7, where 0 and 7 are Sunday. Tell Quartz that it is one:

<!-- snippet: sample_reference_cron_dialects_unix -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("send-digest")
    .ForJob("send-digest")
    .WithSchedule(CronScheduleBuilder.Create("15 10 * * 1-5", CronFormat.Unix))
    .Build(); // stored as 0 15 10 ? * MON-FRI
```
<!-- endSnippet -->

To add a time zone or a misfire instruction, parse first and pass the result to `WithCronSchedule`:

<!-- snippet: sample_reference_cron_dialects_parse -->
```csharp
CronExpression expression = CronExpression
    .Parse("30 4 * * 1", CronFormat.Unix)
    .WithTimeZone(zone);
```
<!-- endSnippet -->

| Crontab | Quartz | Runs |
|---|---|---|
| `* * * * *` | `0 * * * * ?` | Every minute |
| `*/5 * * * *` | `0 */5 * * * ?` | Every 5 minutes |
| `30 4 * * 1` | `0 30 4 ? * MON` | Mondays at 4:30 |
| `15 10 * * 1-5` | `0 15 10 ? * MON-FRI` | Weekdays at 10:15 |
| `0 12 1 * *` | `0 0 12 1 * ?` | Noon on the 1st |
| `0 0 * * 7` | `0 0 0 ? * SUN` | Midnight on Sunday |
| `0 0 13 * 5` | `0 0 0 13 * FRI` | The 13th, and every Friday |

:::caution[Do not just add a field]
`*` in front of a crontab line makes a job run every second. `0` in front is right for the seconds, but the weekday numbers are then one day off.
:::

- The Quartz form is what gets stored. The dashboard and the HTTP API show it too.
- Only C# takes a format. In configuration files, the dashboard and the HTTP API, write the Quartz form.
- Without `CronFormat.Unix`, five fields are an error. Quartz does not guess, because a six-field expression that lost a field would then run at a wrong time.
- `L`, `W`, `#` and [`H`](cron.md#spread-the-load-with-h) work in five fields too. For `H` without a trigger, call `CronExpression.ParseWithHash` with the format.
- Macros such as `@daily` need no format. `@reboot` is refused.

## Spring: six fields

A Spring expression looks like a Quartz one, so it is accepted. But Spring counts weekdays from 0, and **each number means the day before**:

| `@Scheduled(cron = …)` | In Spring | In Quartz |
|---|---|---|
| `0 0 9 * * 1` | Monday | **Sunday** |
| `0 0 9 * * 1-5` | Monday to Friday | **Sunday to Thursday** |
| `0 0 9 * * MON-FRI` | Monday to Friday | Monday to Friday |

There is no error and no warning. Look for digits in the last field before you copy an expression.

## Cronos and NCrontab

Most expressions run at the same times. Two things differ:

- **Weekday numbers** start at 0 there. In a six-field expression, use names.
- **Both day fields.** `0 0 2 5 * MON` is the 5th and every Monday in Quartz. In Cronos, it is the 5th only when that is a Monday. Put `?` in the field you do not need.

With `CronFormat.Unix`, the weekday numbers of a five-field expression are right. The two day fields are still combined the Quartz way.

## Java Quartz

The fields and the weekday numbers are the same. Three things differ:

- `H` and the macros are not part of Java Quartz.
- In Java, one of the two day fields has to be `?`. Here, you can fill in both.
- `MON/2` is Monday, Wednesday and Friday here. For every second Monday, use a [recurrence rule](../triggers/recurrence.md).

## Next

- [Cron expressions](cron.md): the full grammar
- [Cron triggers](../triggers/cron.md): common schedules
- [Coming from Hangfire](../from-hangfire.md)
