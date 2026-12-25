---
title: Triggers, schedules and time
description: How triggers, schedule builders, calendars, time zones and the clock change from 3.x to 4.x.
---

Most changes here are renames that the compiler finds. Three things compile and need your attention:

- **Sorting a list of triggers** throws when it runs. See [Read a trigger](#read-a-trigger).
- **Repeat counts** are easy to get wrong by one when you replace `RepeatMinutelyForTotalCount`. See [Intervals](#intervals).
- **End times and daylight saving time** have new rules. See [Behavior](behavior.md#when-a-trigger-ends) and [Cron](cron.md).

Stored triggers and calendars need no change. 4.x reads what 3.x wrote.

## Read a trigger

The methods became properties:

| 3.x | 4.x |
|---|---|
| `GetNextFireTimeUtc()`, `GetPreviousFireTimeUtc()` | `NextFireTimeUtc`, `PreviousFireTimeUtc` |
| `SetNextFireTimeUtc(value)`, `SetPreviousFireTimeUtc(value)` | Assign the property |
| `GetMayFireAgain()` | `MayFireAgain` |
| `trigger.MisfireInstruction`, a number | `trigger.MisfireInstructionCode`, or `((ICronTrigger) trigger).MisfireInstruction`, an enum |
| `trigger.PreferredNode`, a string | `trigger.PreferredNode.Node` |
| `trigger.IsPreferredNodeAuto` | `trigger.PreferredNode.IsAutomatic` |
| `trigger.HasMillisecondPrecision` | Protected. Look at `StartTimeUtc.Millisecond` |

**A trigger that you read is a copy.** Setting its cron expression, interval or priority compiled on 3.x and changed nothing in the store. These properties are read-only now. To change a stored trigger, build a new one:

<!-- snippet: sample_upgrade_schedules_change -->
```csharp
TriggerKey key = new("send-digest");
ITrigger? stored = await scheduler.GetTrigger(key);

if (stored is not null)
{
    ITrigger changed = stored.GetTriggerBuilder()
        .WithCronSchedule("0 0 12 * * ?")
        .Build();

    await scheduler.RescheduleJob(key, changed);
}
```
<!-- endSnippet -->

**Triggers cannot be compared.** `ITrigger` no longer implements `IComparable`, so `triggers.Sort()` and `OrderBy(t => t)` compile and throw. Sort by a property:

```diff lang=csharp
- triggers.Sort();
+ triggers.Sort((x, y) => x.Key.CompareTo(y.Key));
```

## Trigger builders

| 3.x | 4.x |
|---|---|
| `ModifiedByCalendar("holidays")` | `WithCalendarName("holidays")` |
| `WithPreferredNode("node-1")` | `WithPreferredNode(PreferredNode.For("node-1"))` |
| `WithPreferredNode("*")`, `WithPreferredNode(null)` | `PreferredNode.Auto`, `PreferredNode.None` |
| `WithCronSchedule(expression, hashKey)` | `WithCronSchedule(CronExpression.ParseWithHash(expression, hashKey))` |
| `WithDailyTimeIntervalSchedule(10, IntervalUnit.Second)` | `WithDailyTimeIntervalSchedule(x => x.WithInterval(10, IntervalUnit.Second))` |
| `CronScheduleBuilder.CronSchedule(…)` | `CronScheduleBuilder.Create(…)` |
| `DateBuilder.NewDate()`, `NewDateInTimeZone(zone)` | `DateBuilder.Create()`, `CreateInTimeZone(zone)` |
| `TriggerBuilder` as a type | `TriggerBuilder<IJob>`. See [Job builders](jobs.md#job-builders) |

- The other `With…Schedule` calls stay as they are. If you called the extension classes by name, use `TriggerConfiguratorExtensions`.
- `InTimeZone` takes `null` everywhere, which means the local time zone.
- `PreferredNode.For` refuses an empty name, `*`, `_` and `null`.

## Intervals

`WithInterval` replaces the methods for each unit:

| Schedule | 3.x | 4.x |
|---|---|---|
| Simple | `WithIntervalInMinutes(5)` | `WithInterval(TimeSpan.FromMinutes(5))` |
| Calendar interval | `WithIntervalInMonths(1)` | `WithInterval(1, IntervalUnit.Month)` |
| Daily time interval | `WithIntervalInMinutes(5)` | `WithInterval(5, IntervalUnit.Minute)` |

The `Repeat…` factories of `SimpleScheduleBuilder` are gone:

| 3.x | 4.x |
|---|---|
| `RepeatMinutelyForever(5)` | `.WithSimpleSchedule(TimeSpan.FromMinutes(5))` |
| `RepeatMinutelyForTotalCount(3)` | `.WithSimpleSchedule(TimeSpan.FromMinutes(1), 2)` |
| `RepeatHourlyForTotalCount(3, 6)` | `.WithSimpleSchedule(TimeSpan.FromHours(6), 2)` |

:::caution[Subtract one from a total count]
The repeat count does not include the first run. Three runs in total are a repeat count of **2**.
:::

## Cron schedules

The factories that took hours and minutes are gone. A cron expression says the same:

| 3.x, on `CronScheduleBuilder` | 4.x |
|---|---|
| `DailyAtHourAndMinute(9, 30)` | `.WithCronSchedule("0 30 9 ? * *")` |
| `WeeklyOnDayAndHourAndMinute(DayOfWeek.Monday, 9, 30)` | `.WithCronSchedule("0 30 9 ? * MON")` |
| `AtHourAndMinuteOnGivenDaysOfWeek(9, 30, days)` | `CronExpressionBuilder`, see below |
| `MonthlyOnDayAndHourAndMinute(1, 9, 30)` | `.WithCronSchedule("0 30 9 1 * ?")` |
| `CronScheduleWithHash(expression, key)` | `Create(CronExpression.ParseWithHash(expression, key))` |

If the values come from variables, use the builder:

<!-- snippet: sample_upgrade_schedules_cron_builder -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("send-digest")
    .WithCronSchedule(CronExpressionBuilder.Create()
        .AtTime(new TimeOnly(hour, minute))
        .WithDaysOfWeek(days))
    .Build();
```
<!-- endSnippet -->

Three of its methods have new names: `OnDaysOfWeek`, `OnDayOfWeekRange` and `OnDayOfWeekIncrements` start with `With` now.

## Misfire instructions

Each schedule builder has one method that takes an enum:

```diff lang=csharp
  .WithCronSchedule("0 0 6 * * ?", x => x
-     .WithMisfireHandlingInstructionDoNothing())
+     .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))
```

The value has the same name as the end of the old method:

| Schedule | Enum | Values |
|---|---|---|
| Simple | `SimpleTriggerMisfireInstruction` | `FireNow`, `NowWithExistingCount`, `NowWithRemainingCount`, `NextWithExistingCount`, `NextWithRemainingCount` |
| Cron | `CronTriggerMisfireInstruction` | `FireAndProceed`, `DoNothing` |
| Calendar interval | `CalendarIntervalTriggerMisfireInstruction` | `FireAndProceed`, `DoNothing` |
| Daily time interval | `DailyTimeIntervalTriggerMisfireInstruction` | `FireAndProceed`, `DoNothing` |
| Recurrence | `RecurrenceTriggerMisfireInstruction` | `FireAndProceed`, `DoNothing` |

- Each enum also has `IgnoreMisfires` and `SmartPolicy`. `SmartPolicy` is still the default.
- The constants of the class `MisfireInstruction` are gone. `RescheduleNowWithExistingRepeatCount` is `NowWithExistingCount`, and the other long names follow the same pattern.
- In an XML or JSON schedule file, the old names still work. A name that does not fit the kind of trigger is refused, or logged as a warning if its number is valid there.

[Misfires](../triggers/misfires.md) explains what each one does.

## Times of day

`TimeOnly` replaces `TimeOfDay`:

| 3.x | 4.x |
|---|---|
| `TimeOfDay.HourAndMinuteOfDay(8, 0)`, `new TimeOfDay(8, 0)` | `new TimeOnly(8, 0)` |
| `TimeOfDay.HourMinuteAndSecondOfDay(8, 0, 30)` | `new TimeOnly(8, 0, 30)` |
| `a.Before(b)` | `a < b` |
| `time.GetTimeOfDayForDate(date)` | `new DateTimeOffset(date.Date, date.Offset).Add(time.ToTimeSpan())` |

- `StartingDailyAt` and `EndingDailyAt` throw for a fraction of a second. `TimeOnly.FromDateTime(…)` often has one.
- `StartTimeOfDay` and `EndTimeOfDay` are never `null`.
- `EndingDailyAfterCount` is computed when the trigger is built. A count that does not fit into the day fails there.
- `OnDaysOfTheWeek(DailyTimeIntervalScheduleBuilder.MondayThroughFriday)` is `OnMondayThroughFriday()`. The other two sets are `OnEveryDay()` and `OnSaturdayAndSunday()`.

## Dates

The fluent `DateBuilder` stays. Its static methods are gone:

| 3.x, on `DateBuilder` | 4.x |
|---|---|
| `TodayAt(h, m, s)`, `DateOf(h, m, s)` | `DateBuilder.Create().AtHourMinuteAndSecond(h, m, s).Build()` |
| `TomorrowAt(h, m, s)` | The same, then `.AddDays(1)` |
| `DateOf(h, m, s, day, month)` | Add `.InMonthOnDay(month, day)`. **The month comes first** |
| `DateOf(h, m, s, day, month, year)` | Add `.InYear(year)` as well |
| `FutureDate(5, IntervalUnit.Minute)` | `clock.GetUtcNow().AddMinutes(5)` |
| `EvenMinuteDate…`, `EvenHourDate…`, `EvenSecondDate…`, `NextGiven…Date` | Round the `DateTimeOffset` yourself. A start time rarely needs it |

## Calendars

Each calendar that excludes days has `AddExcludedDay`, `RemoveExcludedDay` and a read-only set `DaysExcluded`:

| Calendar | 3.x | 4.x |
|---|---|---|
| `HolidayCalendar` | `AddExcludedDate(new DateTime(2027, 12, 24))` | `AddExcludedDay(new DateOnly(2027, 12, 24))` |
| `HolidayCalendar` | `ExcludedDates` | `DaysExcluded` |
| `AnnualCalendar` | `SetDayExcluded(new DateTime(2027, 12, 24), true)` | `AddExcludedDay(new MonthDay(12, 24))` |
| `MonthlyCalendar` | `SetDayExcluded(15, true)` | `AddExcludedDay(15)` |
| `WeeklyCalendar` | `SetDayExcluded(DayOfWeek.Friday, true)` | `AddExcludedDay(DayOfWeek.Friday)` |
| `CronCalendar` | `SetCronExpressionString(text)` | `CronExpression = new CronExpression(text)` |
| `DailyCalendar` | `new DailyCalendar(baseCalendar, "08:00", "17:00")` | `new DailyCalendar(new TimeOnly(8, 0), new TimeOnly(17, 0), baseCalendar)` |
| `DailyCalendar` | `SetTimeRange(…)`, `RangeStartingTime` | `TimeRange = (start, end)`, `TimeRange.Start` |

- `SetDayExcluded(day, false)` is `RemoveExcludedDay(day)`.
- `DaysExcluded` was an array of `bool` on two calendars. It now holds the excluded days, from 1 to 31 for a month.
- `DailyCalendar` takes no text and no `TimeProvider`, and refuses parts of a millisecond.

## Time zones

| 3.x | 4.x |
|---|---|
| `TimeZoneUtil.FindTimeZoneById(id)` | `TimeZones.FindById(id)` |
| `TimeZoneUtil.CustomResolver = …` | `TimeZones.AddResolver(…)`. Dispose the result to remove it |
| `TimeZoneUtil.ConvertTime(…)` | `TimeZoneInfo.ConvertTime(…)` |
| The plugin type `TimeZoneConverterPlugin`, also as a key | `q.UseTimeZoneConverter()` |

`UseTimeZoneConverter()` works from the moment it is called, for the whole process. Nothing removes it, which matters in tests.

## The clock

`SystemTime` was one clock for the process. Now each scheduler has a `TimeProvider`:

```diff lang=csharp
- SystemTime.UtcNow = () => new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
+ services.AddQuartz(q => q.UseTimeProvider(clock));
```

- **You set it when you build the scheduler**, and cannot replace it later. Without `UseTimeProvider`, a scheduler takes the `TimeProvider` from the container, then the system clock.
- **A trigger has a clock too.** `TriggerBuilder.Create()` uses the system clock. With another clock, write `TriggerBuilder.Create(scheduler.TimeProvider)`.
- **Triggers from `AddTrigger` and `ScheduleJob`** in `AddQuartz` use the clock of their scheduler.
- **`FakeTimeProvider` stands still** until you advance it, and the scheduler waits with it. See [Test your jobs](../jobs/testing.md).

If you shifted `SystemTime` by an offset, you need a clock that keeps running:

<!-- snippet: sample_migration_offset_time_provider -->
```csharp
/// <summary>
/// A clock that runs at the system's speed, shifted by an offset that can be moved at will —
/// forwards or backwards — without stopping.
/// </summary>
public sealed class OffsetTimeProvider(TimeProvider inner) : TimeProvider
{
    private long offsetTicks;

    public TimeSpan Offset
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref offsetTicks));
        set => Interlocked.Exchange(ref offsetTicks, value.Ticks);
    }

    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow() + Offset;

    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    public override long GetTimestamp() => inner.GetTimestamp();

    public override long TimestampFrequency => inner.TimestampFrequency;

    // Left to the real clock deliberately: a timer that only fires when something advances the
    // offset would deadlock every wait inside the scheduler.
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => inner.CreateTimer(callback, state, dueTime, period);
}
```
<!-- endSnippet -->

[Time provider](../configuration/time-provider.md) has the details.

## Fire times without a scheduler

`TriggerUtils` is `TriggerFireTimes`, in `Quartz.Extensibility`. The cast to `IOperableTrigger` is no longer needed.

| 3.x | 4.x |
|---|---|
| `ComputeFireTimes(…)` | `Compute(…)` |
| `ComputeFireTimesBetween(…)` | `ComputeBetween(…)` |
| `ComputeEndTimeToAllowParticularNumberOfFirings(…)` | `ComputeEndTimeForCount(…)` |

## Trigger classes and triggers of your own

Skip this unless you create a `…TriggerImpl` or derive from a Quartz class.

- **Constructors.** Set `Key`, `JobKey` and the other values as properties. Few constructors with arguments are left. Set `StartTimeUtc` before `EndTimeUtc`.
- **The start time.** `new SimpleTriggerImpl(name)` started now. With properties, set `StartTimeUtc` yourself.
- **`where T : new()` and `Activator.CreateInstance`** do not work with these classes, because the constructor has an optional argument.
- **`AbstractTrigger` is `TriggerBase`.** `Name`, `Group`, `JobName` and `JobGroup` are `Key.Name`, `Key.Group`, `JobKey.Name` and `JobKey.Group`. `FullName` is `Key.ToString()`.
- **Override the property `MayFireAgain`**, and make `HasMillisecondPrecision` `protected override`.
- **`FireInstanceId` can be `null`** until the trigger fires.
- **`SimpleTriggerImpl.ComputeNumTimesFiredBetween`** is `ComputeNumberOfTimesFiredBetween`. `GetFireTimeBefore` takes no `null`.
- **`ScheduleBuilder<T>` is gone.** Implement `IScheduleBuilder`, and drop `override`.
- **A `TriggerPropertyBundle`** takes a function that restores the state, not two arrays of names and values. Register the delegate with `store.UseTriggerPersistenceDelegate<T>()`. The key `quartz.jobStore.driverDelegateInitString` still works.
- **A JSON serializer** that derives from a shipped one names the class: `TriggerSerializer<SimpleTriggerImpl>`. See [Serialization](serialization.md).

[A trigger type of your own](../extend/trigger-type.md) shows the whole class.

## Next

- [Cron and daylight saving time](cron.md)
- [Scheduler calls and queries](scheduler.md)
- [Triggers](../triggers/index.md)
