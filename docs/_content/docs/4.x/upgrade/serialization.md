---
title: Serialization and trimming
description: How the JSON serializers, custom serializers and trimming support changed from 3.x to 4.x.
---

4.x reads the JSON that 3.x stored, so there is nothing to convert. Usually you change one line of configuration. The exception is data from the binary serializer: [convert it](binary-job-data.md) before you upgrade.

## Choose the serializer

| 3.x | 4.x |
|---|---|
| `UseJsonSerializer()` | `UseNewtonsoftJsonSerializer()` |
| `UseSystemTextJsonSerializer()` | The default. You can leave it out |
| `UseBinarySerializer()` | Gone |
| Package `Quartz.Serialization.Json` | `Quartz.Serialization.Newtonsoft` |
| Package `Quartz.Serialization.SystemTextJson` | Remove it. It is part of `Quartz` |
| `quartz.serializer.type = json` | Means System.Text.Json now. For Newtonsoft.Json, write `newtonsoft` |

The two serializers read each other's data. We recommend System.Text.Json, unless you have converters for Newtonsoft.Json.

## Values that are refused

Both serializers now refuse a job data value they could not read back. In 3.x, you got the error only when the job ran. Allowed are:

- strings, numbers, `bool`, `char`, enums, `Guid`, and the date and time types
- `Dictionary<string, string>`, if no entry is called `$type`
- types you declare, with `AddJsonTypeInfoResolver` for System.Text.Json or `AddJobDataValueType<T>()` for Newtonsoft.Json

With Newtonsoft.Json, this includes values that worked in 3.x: your own classes, collections, and a `JobKey` or `TriggerKey`. Declare them. A `TimeZoneInfo` or a nested `JobDataMap` cannot be declared. Store the ID of the time zone, or a string.

See [Job data serialization](../stores/serialization.md).

## Your own serializers

Serializers for calendars and triggers belong to one scheduler now. They are not static:

```diff lang=csharp
- SystemTextJsonObjectSerializer.AddCalendarSerializer<CustomCalendar>(
-     new CustomCalendarSerializer());
+ store.UseSystemTextJsonSerializer(json =>
+     json.AddCalendarSerializer<CustomCalendar>(
+         new CustomCalendarSerializer()));
```

The HTTP API and its client belong to no scheduler. For them, register a `SystemTextJsonSerializerRegistry` with your serializers as a singleton.

| 3.x | 4.x |
|---|---|
| `SystemTextJsonSerializerOptions` | `SystemTextJsonSerializerRegistry` |
| `NewtonsoftJsonSerializerOptions`, `JsonSerializerOptions` | `NewtonsoftJsonSerializerRegistry` |
| `RegisterTriggerConverters = true` | `UseNewtonsoftJsonSerializer(…, registerTriggerConverters: true)` |
| `JsonObjectSerializer` | `NewtonsoftJsonObjectSerializer` |
| `AddCalendarSerializer(ICalendarSerializer)` | Takes a `CalendarSerializer<TCalendar>` for the same calendar type |
| `ITriggerSerializer.TriggerTypeForJson` | `TriggerTypeName` |

These namespaces changed:

| 3.x | 4.x |
|---|---|
| `Quartz.Triggers` | `Quartz.Serialization.SystemTextJson.Triggers` |
| `Quartz.Serialization.SystemTextJson`, for calendars | `Quartz.Serialization.SystemTextJson.Calendars` |
| `Quartz.Serialization.Json.Triggers` | `Quartz.Serialization.Newtonsoft.Triggers` |
| `Quartz.CalendarSerializer<T>`, `Quartz.ICalendarSerializer` | `Quartz.Serialization.Newtonsoft.Calendars` |

## Errors when reading

A value that cannot be read throws `Quartz.JsonSerializationException` with both serializers. With Newtonsoft.Json, 3.x could throw the exceptions of that library. Change the type in your `catch`.

## [Serializable]

Only types that can be in an old binary value keep `[Serializable]`: `JobDataMap`, the keys, the calendars, `CronExpression`, and most trigger classes. Exceptions, matchers, `JobType` and `SchedulerContext` lost it.

If you derive from a Quartz exception, delete your constructor with `SerializationInfo`. The constructor it calls is gone.

## Trimming and native AOT

3.x does not support them. 4.x works in a trimmed or native AOT app, with these conditions:

- `Quartz.Serialization.Newtonsoft` and `Quartz.Dashboard` cannot be trimmed.
- Declare your own types in job data with `AddJsonTypeInfoResolver`.
- A generic method of yours that passes a job type on needs an attribute, or the build warns:

```diff lang=csharp
- public static void Register<TJob>(IQuartzBuilder q)
+ public static void Register<
+     [DynamicallyAccessedMembers(
+         DynamicallyAccessedMemberTypes.PublicConstructors
+         | DynamicallyAccessedMemberTypes.PublicMethods)] TJob>(IQuartzBuilder q)
      where TJob : IJob
      => q.ScheduleJob<TJob>(trigger => trigger.StartNow());
```

For the rest, see [Publish trimmed or native AOT](../configuration/native-aot.md).

## Next

- [Job data serialization](../stores/serialization.md)
- [Convert binary job data](binary-job-data.md)
- [Jobs, job data and job factories](jobs.md)
