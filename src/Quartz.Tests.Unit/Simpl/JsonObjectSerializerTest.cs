using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;


using Microsoft.Extensions.Time.Testing;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using NUnit.Framework;

using Quartz.Impl.Calendar;
using Quartz.Impl.Triggers;
using Quartz.Logging.LogProviders;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Triggers;

using VerifyNUnit;

using StjJsonSerializerOptions = System.Text.Json.JsonSerializerOptions;

namespace Quartz.Tests.Unit.Simpl;

[NonParallelizable]
public class JsonObjectSerializerTest
{
    private JsonObjectSerializer newtonsoftSerializer;
    private SystemTextJsonObjectSerializer systemTextJsonSerializer;

    [SetUp]
    public void SetUp()
    {
        newtonsoftSerializer = new IndentingJsonObjectSerializer();
        newtonsoftSerializer.RegisterTriggerConverters = true;
        newtonsoftSerializer.Initialize();
        JsonObjectSerializer.AddCalendarSerializer<JsonSerializationTestCalendar>(new JsonSerializationTestCalendar.NewtonsoftSerializer());
        JsonObjectSerializer.AddTriggerSerializer<JsonSerializationTestTrigger>(new JsonSerializationTestTrigger.NewtonsoftSerializer());

        systemTextJsonSerializer = new IndentingSystemTextJsonObjectSerializer();
        systemTextJsonSerializer.Initialize();
        SystemTextJsonObjectSerializer.AddCalendarSerializer<JsonSerializationTestCalendar>(new JsonSerializationTestCalendar.SystemTextJsonSerializer());
        SystemTextJsonObjectSerializer.AddTriggerSerializer<JsonSerializationTestTrigger>(new JsonSerializationTestTrigger.SystemTextJsonSerializer());
    }

    /// <summary>
    /// Json.NET's reader quotes a value it cannot convert, and it does not fail with the exception of the serializer.
    /// A store passes the message on, so the value is in the inner exceptions alone, and the type stays what it was.
    /// </summary>
    [Test]
    public void AValueTheReaderCannotConvertIsQuotedInTheInnerExceptionsOnly()
    {
        Action read = () => newtonsoftSerializer.DeSerialize<ReaderFailureSettings>(Encoding.UTF8.GetBytes("""{"Retries":"hunter2"}"""));

        JsonReaderException failure = read.Should().Throw<JsonReaderException>().Which;
        failure.Message.Should().Be("The stored JSON could not be deserialized, and the inner exception quotes it");
        failure.Path.Should().Be("Retries");
        failure.InnerException.Message.Should().Contain("hunter2");
        failure.InnerException.InnerException.Should().BeOfType<JsonReaderException>().Which.Message.Should().Contain("hunter2");
    }

    private sealed class ReaderFailureSettings
    {
        public int Retries { get; set; }
    }

    [Test]
    public async Task SerializeAnnualCalendar()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);
        var calendar = new AnnualCalendar
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test AnnualCalendar",
            CalendarBase = new BaseCalendar
            {
                TimeZone = TimeZoneInfo.Utc
            }
        };

        calendar.SetDayExcluded(timeProvider.GetUtcNow().Date, true);

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeBaseCalendar()
    {
        var calendar = new BaseCalendar
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test BaseCalendar"
        };

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeCronCalendar()
    {
        var calendar = new CronCalendar("0/5 * * * * ?")
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test CronCalendar",
            CalendarBase = null
        };

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeDailyCalendar()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var start = timeProvider.GetUtcNow().Date.AddHours(1).AddMinutes(1).AddSeconds(1).AddMilliseconds(1);
        var calendar = new DailyCalendar(start, start.AddHours(1).AddMinutes(1).AddSeconds(1).AddMilliseconds(1))
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = null,
            CalendarBase = new BaseCalendar
            {
                TimeZone = TimeZoneInfo.Utc
            },
            InvertTimeRange = true
        };

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeHolidayCalendar()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var calendar = new HolidayCalendar
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test HolidayCalendar",
            CalendarBase = null
        };

        calendar.AddExcludedDate(timeProvider.GetUtcNow().Date);

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeMonthlyCalendar()
    {
        var calendar = new MonthlyCalendar
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test MonthlyCalendar",
            CalendarBase = new BaseCalendar
            {
                TimeZone = TimeZoneInfo.Utc
            }
        };

        calendar.SetDayExcluded(10, true);
        calendar.SetDayExcluded(20, true);
        calendar.SetDayExcluded(23, true);
        calendar.SetDayExcluded(30, true);

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeWeeklyCalendar()
    {
        var calendar = new WeeklyCalendar
        {
            TimeZone = TimeZoneInfo.Utc,
            Description = "Test WeeklyCalendar",
            CalendarBase = null
        };

        calendar.SetDayExcluded(DayOfWeek.Wednesday, true);
        calendar.SetDayExcluded(DayOfWeek.Thursday, true);
        calendar.SetDayExcluded(DayOfWeek.Friday, true);

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeNameValueCollection()
    {
        var collection = new NameValueCollection
        {
            { "key", "value" },
            { "key2", null },
            { "date", "2025-06-05T16:09:32.800" }
        };

        CompareSerialization(collection, (deserialized, original) =>
        {
            original.Count.Should().Be(3);
            deserialized.Count.Should().Be(3);
            deserialized["key"].Should().Be(original["key"]);
            deserialized["key2"].Should().Be(original["key2"]);
            deserialized["date"].Should().StartWith("2025-06-05T16:09:32.800");
        });

        await VerifyCreatedJson(collection);
    }

    [Test]
    public async Task SerializeJobDataMap()
    {
        var collection = new JobDataMap
        {
            { "key", "value" },
            { "key2", new DateTime(1982, 6, 28, 1, 1, 1, DateTimeKind.Unspecified) },
            { "key3", true },
            { "key4", 123 },
            { "key5", 12.34 },
            { "key6", new DateTimeOffset(1982, 6, 28, 1, 1, 1, TimeSpan.Zero) },
            { "key7", new DateTimeOffset(1982, 6, 28, 1, 1, 1, TimeSpan.FromHours(3)) }
        };

        CompareSerialization(
            collection,
            (deserialized, original) =>
            {
                original.Should().HaveCount(7);
                deserialized.Should().HaveCount(7);
                deserialized["key"].Should().Be(original["key"]);
                deserialized.GetDateTime("key2").Should().Be(original.GetDateTime("key2"));
                deserialized["key3"].Should().Be(original["key3"]);
                deserialized["key4"].Should().Be(original["key4"]);
                deserialized["key5"].Should().Be(original["key5"]);
                deserialized.GetDateTimeOffsetValue("key6").Should().Be(original.GetDateTimeOffsetValue("key6"));
                deserialized.GetDateTimeOffsetValue("key7").Should().Be(original.GetDateTimeOffsetValue("key7"));
            },
            skipDefaultEqualityCheck: true
        );

        await VerifyCreatedJson(collection);
    }

    [Test]
    public async Task SerializeChainedCalendars()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var annualCalendar = new AnnualCalendar();
        annualCalendar.Description = "description";
        annualCalendar.SetDayExcluded(timeProvider.GetUtcNow().Date, true);
        annualCalendar.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");

        var cronCalendar = new CronCalendar("0/5 * * * * ?");
        cronCalendar.CalendarBase = annualCalendar;
        cronCalendar.TimeZone = TimeZoneInfo.Utc;

        CompareSerialization(cronCalendar);
        await VerifyCreatedJson(cronCalendar);
    }

    [Test]
    public async Task SerializeCustomCalendars()
    {
        var calendar = new JsonSerializationTestCalendar
        {
            Description = "Custom calendar",
            CustomProperty = 42,
            TimeZone = TimeZoneInfo.Utc,
            CalendarBase = new BaseCalendar
            {
                TimeZone = TimeZoneInfo.Utc,
                Description = "Base calendar"
            }
        };

        CompareSerialization(calendar);
        await VerifyCreatedJson(calendar);
    }

    [Test]
    public async Task SerializeCronExpression()
    {
        var cronExpression = new CronExpression("0/5 * * * * ?")
        {
            TimeZone = TimeZoneInfo.Utc
        };

        CompareSerialization(cronExpression);
        await VerifyCreatedJson(cronExpression);
    }

    [Test]
    public async Task SerializeCalendarIntervalTrigger()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithCalendarIntervalSchedule(builder => builder
                .WithInterval(42, IntervalUnit.Second)
                .InTimeZone(TimeZoneInfo.Utc)
                .PreserveHourOfDayAcrossDaylightSavings(true)
                .SkipDayIfHourDoesNotExist(false)
                .WithMisfireHandlingInstructionFireAndProceed()
            )
            .WithIdentity("CalendarIntervalTriggerKey", "CalendarIntervalTriggerGroup")
            .ForJob("CalendarIntervalJobKey", "CalendarIntervalJobGroup")
            .WithDescription("CalendarIntervalTrigger description")
            .ModifiedByCalendar("SomeCalendar")
            .UsingJobData("TestKey", "TestValue")
            .StartAt(timeProvider.GetUtcNow())
            .EndAt(timeProvider.GetUtcNow().AddDays(1))
            .WithPriority(TriggerConstants.DefaultPriority + 10)
            .Build();

        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());

        CompareSerialization(
            trigger,
            (deserialized, original) =>
            {
                original.GetNextFireTimeUtc().Should().Be(deserialized.GetNextFireTimeUtc());
                original.GetPreviousFireTimeUtc().Should().Be(deserialized.GetPreviousFireTimeUtc());
            }
        );

        await VerifyCreatedJson(trigger);
    }

    [Test]
    public async Task SerializeCronTrigger()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithCronSchedule("0/5 * * * * ?", builder => builder
                .InTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"))
            )
            .WithIdentity("CronTriggerKey", "CronTriggerGroup")
            .ForJob("CronJobKey", "CronJobGroup")
            .WithDescription(null)
            .ModifiedByCalendar("SomeCalendar")
            .StartAt(timeProvider.GetUtcNow())
            .EndAt(timeProvider.GetUtcNow().AddDays(1))
            .WithPriority(1)
            .Build();

        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());

        CompareSerialization(
            trigger,
            (deserialized, original) =>
            {
                original.GetNextFireTimeUtc().Should().Be(deserialized.GetNextFireTimeUtc());
                original.GetPreviousFireTimeUtc().Should().Be(deserialized.GetPreviousFireTimeUtc());
            }
        );

        await VerifyCreatedJson(trigger);
    }

    [Test]
    public async Task SerializeDailyTimeIntervalTrigger()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithDailyTimeIntervalSchedule(builder => builder
                .WithRepeatCount(1_000)
                .WithInterval(42, IntervalUnit.Second)
                .StartingDailyAt(TimeOfDay.HourAndMinuteOfDay(3, 30))
                .EndingDailyAt(TimeOfDay.HourAndMinuteOfDay(4, 40))
                .OnDaysOfTheWeek(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday)
                .InTimeZone(TimeZoneInfo.Utc)
            )
            .WithIdentity("DailyTimeIntervalTriggerKey", "DailyTimeIntervalTriggerGroup")
            .WithDescription("DailyTimeIntervalTrigger description")
            .ModifiedByCalendar(null)
            .StartAt(timeProvider.GetUtcNow())
            .EndAt(timeProvider.GetUtcNow().AddDays(1))
            .Build();

        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());

        CompareSerialization(
            trigger,
            (deserialized, original) =>
            {
                original.GetNextFireTimeUtc().Should().Be(deserialized.GetNextFireTimeUtc());
                original.GetPreviousFireTimeUtc().Should().Be(deserialized.GetPreviousFireTimeUtc());
            }
        );

        await VerifyCreatedJson(trigger);
    }

    [Test]
    public async Task SerializeSimpleTrigger()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithSimpleSchedule(builder => builder
                .WithInterval(new TimeSpan(120, 2, 30, 59, 999))
                .WithRepeatCount(10)
            )
            .WithIdentity("SimpleTriggerKey", "SimpleTriggerGroup")
            .ForJob("SimpleJobKey", "SimpleJobGroup")
            .WithDescription("SimpleTrigger description")
            .ModifiedByCalendar("SomeOtherCalendar")
            .UsingJobData("TestKey", "150")
            .StartAt(timeProvider.GetUtcNow())
            .EndAt(timeProvider.GetUtcNow().AddYears(1_000))
            .WithPriority(150_000)
            .Build();

        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());

        CompareSerialization(
            trigger,
            (deserialized, original) =>
            {
                original.GetNextFireTimeUtc().Should().Be(deserialized.GetNextFireTimeUtc());
                original.GetPreviousFireTimeUtc().Should().Be(deserialized.GetPreviousFireTimeUtc());
            }
        );

        await VerifyCreatedJson(trigger);
    }

    [Test]
    public async Task SerializeCustomTriggers()
    {
        using var _ = MockSystemTimeUtcNow(out var timeProvider);

        var trigger = new JsonSerializationTestTrigger
        {
            RepeatInterval = TimeSpan.FromDays(1),
            RepeatCount = 10,
            Key = new TriggerKey("SimpleTriggerKey", "SimpleTriggerGroup"),
            JobKey = new JobKey("SimpleJobKey", "SimpleJobGroup"),
            Description = "Custom trigger description",
            CalendarName = "SomeRandomCalendar",
            StartTimeUtc = timeProvider.GetUtcNow(),
            EndTimeUtc = timeProvider.GetUtcNow().AddYears(1),
            Priority = 100,
            MisfireInstruction = MisfireInstruction.IgnoreMisfirePolicy,
            CustomProperty = 56
        };

        trigger.JobDataMap.Add("Key", "34");

        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());
        trigger.Triggered(new BaseCalendar());

        CompareSerialization(
            trigger,
            (deserialized, original) =>
            {
                original.GetNextFireTimeUtc().Should().Be(deserialized.GetNextFireTimeUtc());
                original.GetPreviousFireTimeUtc().Should().Be(deserialized.GetPreviousFireTimeUtc());
            }
        );

        await VerifyCreatedJson(trigger);
    }

    [Test(Description = "https://github.com/quartznet/quartznet/issues/3294")]
    public void DeserializeBlankCalendarNameAsNoCalendarAtAll()
    {
        // What the dashboard's reschedule wrote before #3294 was fixed, and what is therefore sitting
        // in BLOB_TRIGGERS today: text the trigger did not have arrived as an empty string, not null.
        const string json =
            """
            {
              "TriggerType": "CronTrigger",
              "Key": { "Name": "BlankTextTriggerKey", "Group": "BlankTextTriggerGroup" },
              "JobKey": { "Name": "BlankTextJob", "Group": "BlankTextJobGroup" },
              "Description": "",
              "CalendarName": "",
              "JobDataMap": {},
              "MisfireInstruction": 0,
              "StartTimeUtc": "2024-07-01T00:00:00+00:00",
              "EndTimeUtc": null,
              "Priority": 5,
              "NextFireTimeUtc": null,
              "PreviousFireTimeUtc": null,
              "ExecutionGroup": "",
              "PreferredNode": null,
              "PreferredNodeAuto": false,
              "CronExpressionString": "0 0/5 * * * ?",
              "TimeZone": "UTC"
            }
            """;

        byte[] bytes = Encoding.UTF8.GetBytes(json);

        foreach (IObjectSerializer serializer in new IObjectSerializer[] { newtonsoftSerializer, systemTextJsonSerializer })
        {
            AbstractTrigger trigger = (AbstractTrigger) serializer.DeSerialize<IOperableTrigger>(bytes);

            trigger.CalendarName.Should().BeNull(
                "every job store gates its calendar lookup on a non-null name, so a blank one would be looked up, not found, and the trigger would never fire again (#3294)");
            trigger.ExecutionGroup.Should().BeNull("the execution group setter has always normalized blanks");
        }
    }

    /// <summary>
    /// Newtonsoft populates a readable collection property by calling the getter and adding the
    /// payload's items to whatever comes back. <see cref="DailyTimeIntervalTriggerImpl.DaysOfWeek" />
    /// manufactures all seven days on a fresh instance, so a trigger stored for Monday and Wednesday
    /// read back as firing every day.
    /// </summary>
    /// <remarks>
    /// Driven from a payload rather than a full round trip because 3.x's <see cref="TimeOfDay" /> is
    /// a class with two constructors and no parameterless one, which the property-populating path
    /// cannot instantiate at all - so a complete converter-less round trip of this trigger type
    /// fails for that unrelated reason. Leaving the two time-of-day members out of the payload puts
    /// exactly the collection property under test.
    /// </remarks>
    [Test]
    public void DeserializeKeepsASubsetOfDaysOfWeek()
    {
        // RegisterTriggerConverters is left at its default of false, which is the configuration the
        // property-populating path runs under.
        JsonObjectSerializer serializer = new JsonObjectSerializer();
        serializer.Initialize();

        const string json =
            """
            {
              "$type": "Quartz.Impl.Triggers.DailyTimeIntervalTriggerImpl, Quartz",
              "Name": "SubsetDaysTriggerKey",
              "Group": "SubsetDaysTriggerGroup",
              "JobName": "SubsetDaysJobKey",
              "JobGroup": "SubsetDaysJobGroup",
              "StartTimeUtc": "2024-07-01T00:00:00+00:00",
              "RepeatInterval": 30,
              "RepeatIntervalUnit": 2,
              "DaysOfWeek": [1, 3]
            }
            """;

        var deserialized = (IDailyTimeIntervalTrigger) serializer.DeSerialize<IOperableTrigger>(Encoding.UTF8.GetBytes(json));

        deserialized.DaysOfWeek.Should().BeEquivalentTo(new[] { DayOfWeek.Monday, DayOfWeek.Wednesday },
            "a trigger stored for two days must not come back firing on all seven");
    }

    /// <summary>
    /// The same defect on the path any 3.x application can reach: a value in a job data map is
    /// written and read as a plain object graph, so a read-only collection property of it was
    /// appended to whatever its getter handed out instead of being replaced.
    /// </summary>
    [Test]
    public void RoundTripReplacesAReadOnlyCollectionPropertyRatherThanAppendingToIt()
    {
        JsonObjectSerializer serializer = new JsonObjectSerializer();
        serializer.Initialize();

        JobDataMap map = new JobDataMap
        {
            { "payload", new DefaultingCollectionHolder { Values = new List<string> { "kept" } } }
        };

        byte[] bytes = serializer.Serialize(map);
        JobDataMap deserialized = serializer.DeSerialize<JobDataMap>(bytes);

        ((DefaultingCollectionHolder) deserialized["payload"]).Values.Should().BeEquivalentTo(new[] { "kept" },
            "the stored collection replaces the getter's default rather than being added to it");
    }

    private void CompareSerialization<T>(
        T original,
        Action<T, T> asserter = null,
        bool skipDefaultEqualityCheck = false) where T : class
    {
        (IObjectSerializer, IObjectSerializer)[] comparisons =
        [
            (newtonsoftSerializer, newtonsoftSerializer),
            (newtonsoftSerializer, systemTextJsonSerializer),
            (systemTextJsonSerializer, newtonsoftSerializer),
            (systemTextJsonSerializer, systemTextJsonSerializer),
        ];

        foreach (var (serializer, deserializer) in comparisons)
        {
            byte[] bytes = serializer.Serialize(original);
            T deserialized = deserializer.DeSerialize<T>(bytes);

            asserter?.Invoke(deserialized, original);

            if (!skipDefaultEqualityCheck)
            {
                deserialized.Should().BeEquivalentTo(original);
            }
        }
    }

    private async Task VerifyCreatedJson(object toSerialize, [CallerMemberName] string testMethod = "")
    {
        foreach (var serializer in (IObjectSerializer[]) [systemTextJsonSerializer, newtonsoftSerializer])
        {
            var data = serializer.Serialize(toSerialize);
            using var reader = new StringReader(Encoding.UTF8.GetString(data));
            var json = await reader.ReadToEndAsync();

            var verifier = Verifier.Verify(json, extension: "txt")
                .UseDirectory("../Verify")
                .UseFileName($"JsonObjectSerializerTest_{testMethod}")
                .DisableRequireUniquePrefix();

            if (Debugger.IsAttached)
            {
                verifier = verifier.AutoVerify();
            }

            await verifier;
        }
    }

    private static IDisposable MockSystemTimeUtcNow(out FakeTimeProvider timeProvider)
    {
        var fakeTimeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 7, 1, 0, 0, 0, TimeSpan.Zero))
        {
            AutoAdvanceAmount = TimeSpan.FromMilliseconds(500)
        };

        var original = SystemTime.UtcNow;
        SystemTime.UtcNow = () => fakeTimeProvider.GetUtcNow();

        timeProvider = fakeTimeProvider;
        return new DisposableAction(() => SystemTime.UtcNow = original);
    }

    /// <summary>
    /// A value of the kind an application puts in a job data map: its collection property is typed
    /// as read-only and its getter defaults to a mutable instance, which is the combination that
    /// used to lose data - the payload's items were added to that default rather than replacing it.
    /// </summary>
    public class DefaultingCollectionHolder
    {
        private IReadOnlyCollection<string> values;

        public IReadOnlyCollection<string> Values
        {
            get => values ??= new List<string> { "default" };
            set => values = value;
        }
    }

    private class IndentingJsonObjectSerializer : JsonObjectSerializer
    {
        protected override JsonSerializerSettings CreateSerializerSettings()
        {
            var settings = base.CreateSerializerSettings();
            settings.Formatting = Formatting.Indented;
            return settings;
        }
    }

    private class IndentingSystemTextJsonObjectSerializer : SystemTextJsonObjectSerializer
    {
        protected override StjJsonSerializerOptions CreateSerializerOptions()
        {
            var options = base.CreateSerializerOptions();
            options.WriteIndented = true;
            return options;
        }
    }
}

public class JsonSerializationTestCalendar : BaseCalendar
{
    public int CustomProperty { get; set; }

    public sealed class NewtonsoftSerializer : CalendarSerializer<JsonSerializationTestCalendar>
    {
        protected override void SerializeFields(JsonWriter writer, JsonSerializationTestCalendar calendar)
        {
            writer.WritePropertyName("CustomProperty");
            writer.WriteValue(calendar.CustomProperty);
        }

        protected override void DeserializeFields(JsonSerializationTestCalendar calendar, JObject source)
        {
            calendar.CustomProperty = source["CustomProperty"]!.Value<int>()!;
        }

        protected override JsonSerializationTestCalendar Create(JObject source) => new();
    }

    public sealed class SystemTextJsonSerializer : Serialization.SystemTextJson.CalendarSerializer<JsonSerializationTestCalendar>
    {
        protected override JsonSerializationTestCalendar Create(JsonElement jsonElement, StjJsonSerializerOptions options) => new();

        protected override void SerializeFields(Utf8JsonWriter writer, JsonSerializationTestCalendar calendar, StjJsonSerializerOptions options)
        {
            writer.WriteNumber("CustomProperty", calendar.CustomProperty);
        }

        protected override void DeserializeFields(JsonSerializationTestCalendar calendar, JsonElement jsonElement, StjJsonSerializerOptions options)
        {
            calendar.CustomProperty = jsonElement.GetProperty("CustomProperty").GetInt32();
        }

        public override string CalendarTypeName => "TestCalendar";
    }
}

public class JsonSerializationTestTrigger : SimpleTriggerImpl
{
    public int CustomProperty { get; set; }

    public sealed class SystemTextJsonSerializer : TriggerSerializer<JsonSerializationTestTrigger>
    {
        public override string TriggerTypeForJson => "TestTrigger";

        public override IScheduleBuilder CreateScheduleBuilder(JsonElement jsonElement, StjJsonSerializerOptions options)
        {
            var repeatIntervalString = jsonElement.GetProperty("RepeatIntervalTimeSpan").GetString() ?? "";
            var repeatInterval = TimeSpan.ParseExact(repeatIntervalString, "c", CultureInfo.InvariantCulture);
            var repeatCount = jsonElement.GetProperty("RepeatCount").GetInt32();

            var trigger = new JsonSerializationTestTrigger
            {
                RepeatInterval = repeatInterval,
                RepeatCount = repeatCount
            };

            return new StaticScheduleBuilder(trigger);
        }

        protected override void SerializeFields(Utf8JsonWriter writer, JsonSerializationTestTrigger trigger, StjJsonSerializerOptions options)
        {
            writer.WriteNumber("RepeatCount", trigger.RepeatCount);
            writer.WriteString("RepeatIntervalTimeSpan", trigger.RepeatInterval.ToString("c"));
            writer.WriteNumber("TimesTriggered", trigger.TimesTriggered);
            writer.WriteNumber("CustomProperty", trigger.CustomProperty);
        }

        protected override void DeserializeFields(JsonSerializationTestTrigger trigger, JsonElement jsonElement, StjJsonSerializerOptions options)
        {
            trigger.TimesTriggered = jsonElement.GetProperty("TimesTriggered").GetInt32();
            trigger.CustomProperty = jsonElement.GetProperty("CustomProperty").GetInt32();
        }

        private sealed class StaticScheduleBuilder(IMutableTrigger trigger) : IScheduleBuilder
        {
            public IMutableTrigger Build() => trigger;
        }
    }

    public sealed class NewtonsoftSerializer : Serialization.Json.Triggers.TriggerSerializer<JsonSerializationTestTrigger>
    {
        public override string TriggerTypeForJson => "TestTrigger";

        public override IScheduleBuilder CreateScheduleBuilder(JObject jsonElement)
        {
            var repeatIntervalString = jsonElement.Value<string>("RepeatIntervalTimeSpan") ?? "";
            var repeatInterval = TimeSpan.ParseExact(repeatIntervalString, "c", CultureInfo.InvariantCulture);
            var repeatCount = jsonElement.Value<int>("RepeatCount");

            var trigger = new JsonSerializationTestTrigger
            {
                RepeatInterval = repeatInterval,
                RepeatCount = repeatCount
            };

            return new StaticScheduleBuilder(trigger);
        }

        protected override void SerializeFields(JsonWriter writer, JsonSerializationTestTrigger trigger)
        {
            writer.WritePropertyName("RepeatCount");
            writer.WriteValue(trigger.RepeatCount);

            writer.WritePropertyName("RepeatIntervalTimeSpan");
            writer.WriteValue(trigger.RepeatInterval.ToString("c"));

            writer.WritePropertyName("TimesTriggered");
            writer.WriteValue(trigger.TimesTriggered);

            writer.WritePropertyName("CustomProperty");
            writer.WriteValue(trigger.CustomProperty);
        }

        protected override void DeserializeFields(JsonSerializationTestTrigger trigger, JObject jsonElement)
        {
            trigger.TimesTriggered = jsonElement.Value<int>("TimesTriggered");
            trigger.CustomProperty = jsonElement.Value<int>("CustomProperty");
        }

        private sealed class StaticScheduleBuilder(IMutableTrigger trigger) : IScheduleBuilder
        {
            public IMutableTrigger Build() => trigger;
        }
    }
}