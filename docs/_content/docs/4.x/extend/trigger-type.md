---
title: Store a custom trigger type
description: Give a trigger class of your own its columns in the database.
moved_from: [/how-tos/trigger-persistence-delegate/]
---

Before you write a trigger class, look at [calendars](../triggers/calendars.md) and [recurrence rules](../triggers/recurrence.md). They cover most unusual schedules.

A database store can keep any trigger. Without help, it saves yours as one block of data, which you cannot query and which depends on the shape of your class. A delegate writes its schedule into columns instead:

<!-- snippet: sample_extend_trigger_type_delegate -->
```csharp
public sealed class BusinessDayDelegate : SimplePropertiesTriggerPersistenceDelegateBase
{
    // stored in the column TRIGGER_TYPE: at most 8 characters
    public override string GetHandledTriggerTypeDiscriminator() => "BUSDAY";

    public override bool CanHandleTriggerType(IOperableTrigger trigger)
    {
        return trigger is BusinessDayTriggerImpl { HasAdditionalProperties: false };
    }

    protected override SimplePropertiesTriggerProperties GetTriggerProperties(
        IOperableTrigger trigger)
    {
        BusinessDayTriggerImpl businessDay = (BusinessDayTriggerImpl) trigger;
        return new SimplePropertiesTriggerProperties
        {
            Int1 = businessDay.SkipCount,
            Long1 = businessDay.TimesTriggered,
            String1 = businessDay.CalendarSystem,
            TimeZoneId = businessDay.TimeZone.Id
        };
    }

    protected override TriggerPropertyBundle GetTriggerPropertyBundle(
        SimplePropertiesTriggerProperties properties)
    {
        BusinessDayScheduleBuilder schedule = BusinessDayScheduleBuilder.Create()
            .SkippingDays(properties.Int1)
            .InCalendarSystem(properties.String1!)
            .InTimeZone(TimeZones.FindById(properties.TimeZoneId!));

        // what the schedule does not know, set after the trigger is built
        return new TriggerPropertyBundle(schedule, trigger =>
            ((BusinessDayTriggerImpl) trigger).TimesTriggered = properties.Long1);
    }
}
```
<!-- endSnippet -->

Register it, together with a serializer for the class:

<!-- snippet: sample_extend_trigger_type_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.UseTriggerPersistenceDelegate<BusinessDayDelegate>();
    store.UseSystemTextJsonSerializer(json => json
        .AddTriggerSerializer<BusinessDayTriggerImpl>(new BusinessDayTriggerSerializer()));
}));
```
<!-- endSnippet -->

## The columns {#columns}

The base class uses the table `QRTZ_SIMPROP_TRIGGERS`. These are all the columns it has:

| Properties | Type |
|---|---|
| `String1`, `String2`, `String3` | Text |
| `Int1`, `Int2` | `int` |
| `Long1`, `Long2` | `long` |
| `Decimal1`, `Decimal2` | `decimal` |
| `Boolean1`, `Boolean2` | `bool` |
| `TimeZoneId` | The id of a time zone |

If your schedule needs more, use [a table of your own](#own-table).

## The parts you write {#parts}

| Part | What it does |
|---|---|
| The trigger, derived from `TriggerBase` | Computes the run times. `GetScheduleBuilder` returns its schedule |
| The schedule, an `IScheduleBuilder` | Creates the trigger. The store uses it when it reads the row |
| The delegate | Writes and reads the columns |
| A [serializer](../stores/serialization.md) | Writes the trigger as JSON, for the HTTP API and for triggers without a delegate |

- **The short name** from `GetHandledTriggerTypeDiscriminator` finds the delegate again. It has at most 8 characters. Do not use `SIMPLE`, `CRON`, `CAL_INT`, `DAILY_I`, `RECUR` or `BLOB`. Never change it once rows are stored.
- **Counters** are not part of the schedule. Restore them in the second argument of `TriggerPropertyBundle`, as the sample does with `TimesTriggered`.

:::caution[A serializer registered here serves only this store]
The HTTP API and the dashboard do not see it. For them, [register it in the container](../stores/serialization.md).
:::

## Extend a built-in trigger {#derive}

To add something to a cron trigger, derive from `CronTriggerImpl`, and return `true` from `HasAdditionalProperties`. The delegates of Quartz are asked first, and this makes them leave your trigger alone. Otherwise your extra properties are not stored.

Derive its serializer from the built-in one, and call the base methods. The same works for the other trigger classes in `Quartz.Impl.Triggers`, for `RecurrenceTriggerImpl` from 4.11.

## Use a table of your own {#own-table}

Implement `ITriggerPersistenceDelegate` directly. Then you also have to:

- create the table in every database you support, and ship the scripts
- keep the `DbAccessor`, `SchedulerName` and `TablePrefix` that `Initialize` gives you
- filter every statement by the scheduler's name, and put the prefix before the table's name
- write the methods that insert, update, delete and load a row

Two members have a default that works one trigger at a time. For speed, override `LoadExtendedTriggerProperties` for many keys, and `TryDescribeUpdateExtendedTriggerProperties`, which lets the store send your update together with its own.

## Limits

- Test with a database. The store in memory keeps the object itself, so a mistake in the delegate does not show there.
- [Schedule files](../configuration/schedule-files.md) cannot describe a trigger class of your own. Schedule it in code.

## Next

- [Job data serialization](../stores/serialization.md)
- [Support another database](database.md)
- [Extension points](index.md)
