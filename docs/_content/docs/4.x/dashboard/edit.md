---
title: Change triggers and calendars
description: Reschedule, edit, add and backfill triggers in the dashboard, edit calendars, and know which changes last.
---

Open a trigger to change it. What this page describes needs the *administer* [role](../operations/security.md), except a backfill, which needs *operate*. The [Action Log](history.md#action-log) records who made it.

| You want to change | Use | Next run and state |
|---|---|---|
| When it runs | [**Edit schedule**](#change-the-schedule) | Computed anew |
| Anything else about it | [**Edit details**](#edit-the-details) | Kept |
| Nothing, but have one more | [**Add trigger** or **Duplicate…**](#add-a-trigger) | New trigger |
| Past times it missed | [**Backfill…**](#backfill-missed-times) | Kept |

:::caution[Some changes last only until the next start]
If your code or a schedule file declares the trigger, the app overwrites your change when it starts. The editor says so: *Declared at start-up: this change lasts until the next start.*

Change the declaration instead, or tell Quartz to [keep what is stored](../configuration/restarts.md).
:::

## Change the schedule

**Edit schedule** works for all five kinds of trigger (4.9 and later; before that, only cron):

| Kind | You set |
|---|---|
| Cron | Expression, time zone |
| Simple | Interval, number of repeats, whether to count from the end of the last run |
| Calendar interval | Interval from seconds to years, time zone, what to do about daylight saving |
| Daily time interval | Hours, days, interval, repeats per day, time zone |
| Recurrence | `RRULE`, time zone |

The editor shows the schedule in words and its next five runs before you save.

- **Common schedules**, under the cron expression, writes a usual one for you, such as every 15 minutes or Monday to Friday at 08:00 (4.11 and later).
- If the clock changes between two of the listed runs, as for daylight saving, a line under them gives both offsets and dates (4.11 and later).

- Only the schedule changes. Priority, calendar, job data and other settings stay.
- The trigger's previous run, its number of runs and a waiting retry are reset.
- A paused trigger stays paused.
- The first run is the first time after now. Saving never causes a misfire.

You cannot edit the schedule of a trigger type of your own.

## Edit the details

**Edit details** changes a trigger in place, without touching its next run:

| Field | Format |
|---|---|
| Description, execution group | Text. Empty removes it |
| Priority | A whole number |
| Calendar | The name of a calendar in this scheduler. Empty removes it |
| Misfire instruction | From a list. See [Misfires](../triggers/misfires.md) |
| Misfire threshold | `00:15:00`. Empty uses the store's (4.6 and later) |
| Retry policy | `fixed;3;00:05:00`, `exp;5;00:00:10;2` or `list;00:00:05;00:01:00`. `none` never retries. Empty uses the job's or the scheduler's |
| Preferred node | Any, the first one to run it, or a name. See [Preferred nodes](../operations/node-affinity.md) |
| Overlap policy | From a list. See [Overlap policies](../triggers/overlap.md) |
| Job timeout | `00:10:00`. `00:00:00` is no timeout. Empty uses the job's or the scheduler's (4.10 and later) |
| Interval measured from completion | Simple triggers only. See [Wait between runs](../triggers/simple.md#wait-between-runs) (4.7 and later) |
| Job data | Add, change and remove entries |

Only what you change is saved. When the scheduler refuses a value, the form stays open and says why.

The value of a [masked key](index.md#before-production) is hidden, and its key cannot be renamed (4.11 and later):

- **Replace** opens an empty input for a new value. The stored value and its type stay until you type.
- **Keep current** drops what you typed and keeps the stored value.
- **Remove** removes the entry, as for any other.

The Action Log records the old and new values, but not those of job data.

## Add a trigger

- **Add trigger**, on a job's page, gives the job another trigger of any kind.
- **Duplicate…**, on a trigger's page, starts with a copy of that trigger: schedule, calendar, priority, job data and all.

Give the trigger a name. Its group is that of the job unless you type another. Without a start time, it starts now. A start in the past sets the rhythm only: *every other day from the 1st* keeps its days, and missed times do not run.

Both need 4.9.

You cannot create a job here. Declare it in code with `StoreDurably()`, so that it exists without a trigger, and add triggers in the dashboard.

## Backfill missed times

**Backfill…** runs the trigger's schedule over a past range, once for each time in it.

| Field | Meaning |
|---|---|
| From, To | The range, in the time zone of the header. *To* is excluded and cannot be in the future. The default is the last day |
| Spacing | Time between two starts, `hh:mm:ss`. Zero starts them all together |
| Max slots | The backfill is refused if the range holds more. The default is 1000 |

The dialog counts the runs before you start. Each run has a trigger of its own, so the original trigger does not change. The history marks these runs *Backfill*.

[Backfill past fire times](../triggers/backfill.md) explains how the job learns which time it is filling.

## Calendars

A calendar excludes times from the triggers that use it. The dashboard shows and edits all six built-in types (4.9 and later):

| Type | You set |
|---|---|
| `HolidayCalendar` | Dates. Paste several at once, one per line, as `2026-12-24` |
| `AnnualCalendar` | Days that are excluded every year |
| `WeeklyCalendar` | Days of the week |
| `MonthlyCalendar` | Days of the month |
| `DailyCalendar` | A range of hours, or everything outside it |
| `CronCalendar` | A cron expression |

- Set the time zone. A new calendar starts in UTC.
- *Used by N triggers* leads to the triggers it affects.
- A calendar on top of another one contains a copy of it. Changing the other calendar later does not change the copy.
- You must edit a calendar type of your own in code.

When you save a calendar that exists, choose what happens to its triggers:

| Button | Effect |
|---|---|
| **Replace and update triggers** | Each trigger gets a new next run that respects the calendar. Usually what you want |
| **Replace only** | Each trigger keeps its next run, even if the calendar now excludes it |

## Next

- [Reschedule and edit triggers](../triggers/reschedule.md) in code
- [What a restart changes](../configuration/restarts.md)
- [Exclude dates with calendars](../triggers/calendars.md)
- [Find out what is wrong](triage.md)
