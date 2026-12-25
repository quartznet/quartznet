using System.Data.Common;
using System.Text.Json;

using Quartz.Extensibility;
using Quartz.Impl.Triggers;
using Quartz.Serialization.SystemTextJson.Triggers;

namespace Quartz.Documentation.Samples.Extend;

// The types the samples of docs/_content/docs/4.x/extend/ name in passing. None of them appears on a page;
// they are here only so that the samples that name them compile.

public sealed class ReportingJob : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public interface IMaintenanceWindow
{
    bool IsOpen { get; }
}

public sealed class AcmeOutboxOptions
{
    public TimeSpan DrainInterval { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class AcmeOutboxPlugin : ISchedulerPlugin
{
    public ValueTask Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default) => default;
}

public sealed class DrainOutboxJob : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public interface IOutboxContext
{
    IDisposable Begin(string fireInstanceId);
}

public interface IReminderSink
{
    ValueTask Send(string conversationId, string text, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stands for the application's own unit of work: a transaction bound to the current thread, and a
/// way to run something once it has completed.
/// </summary>
public sealed class UnitOfWork(DbTransaction transaction)
{
    [ThreadStatic]
    private static UnitOfWork? current;

    public static UnitOfWork? Current
    {
        get => current;
        set => current = value;
    }

    public DbTransaction Transaction { get; } = transaction;

    public IDisposable EndAfterCompletion(IDisposable enlistment) => enlistment;
}

/// <summary>
/// The trigger type the trigger-type page invents, made real enough to compile the delegate that stores it.
/// </summary>
public sealed class BusinessDayTriggerImpl : TriggerBase
{
    public int SkipCount { get; set; }

    public long TimesTriggered { get; set; }

    public string? CalendarSystem { get; set; }

    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;

    public override DateTimeOffset? FinalFireTimeUtc => null;

    public override DateTimeOffset? PreviousFireTimeUtc { get; set; }

    public override DateTimeOffset? NextFireTimeUtc { get; set; }

    public override bool MayFireAgain => false;

    protected override bool HasMillisecondPrecision => false;

    public override IScheduleBuilder GetScheduleBuilder() => BusinessDayScheduleBuilder.Create();

    public override DateTimeOffset? ComputeFirstFireTimeUtc(ICalendar? calendar) => null;

    public override DateTimeOffset? GetFireTimeAfter(DateTimeOffset? afterTime) => null;

    public override void Triggered(ICalendar? calendar)
    {
    }

    public override void UpdateAfterMisfire(ICalendar? calendar)
    {
    }

    public override void UpdateWithNewCalendar(ICalendar calendar, TimeSpan misfireThreshold)
    {
    }

    protected override bool ValidateMisfireInstruction(int misfireInstruction) => true;
}

public sealed class BusinessDayScheduleBuilder : IScheduleBuilder
{
    private BusinessDayScheduleBuilder()
    {
    }

    public static BusinessDayScheduleBuilder Create() => new();

    public BusinessDayScheduleBuilder SkippingDays(int days) => this;

    public BusinessDayScheduleBuilder InCalendarSystem(string calendarSystem) => this;

    public BusinessDayScheduleBuilder InTimeZone(TimeZoneInfo timeZone) => this;

    public IMutableTrigger Build() => new BusinessDayTriggerImpl();
}

public sealed class BusinessDayTriggerSerializer : TriggerSerializer<BusinessDayTriggerImpl>
{
    public override string TriggerTypeName => "BusinessDayTrigger";

    public override IScheduleBuilder CreateScheduleBuilder(JsonElement jsonElement, JsonSerializerOptions options)
        => BusinessDayScheduleBuilder.Create();

    protected override void SerializeFields(Utf8JsonWriter writer, BusinessDayTriggerImpl trigger, JsonSerializerOptions options)
    {
        writer.WriteNumber("SkipCount", trigger.SkipCount);
    }
}
