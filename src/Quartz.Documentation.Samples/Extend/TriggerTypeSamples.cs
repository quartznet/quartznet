using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/trigger-type.md.
/// </summary>
public static class TriggerTypeSamples
{
    #region sample_extend_trigger_type_delegate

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

    #endregion

    public static void Register(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_extend_trigger_type_register

        // Program.cs
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.UseTriggerPersistenceDelegate<BusinessDayDelegate>();
            store.UseSystemTextJsonSerializer(json => json
                .AddTriggerSerializer<BusinessDayTriggerImpl>(new BusinessDayTriggerSerializer()));
        }));

        #endregion
    }
}
