using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for docs/_content/docs/4.x/triggers/simple.md.
/// </summary>
public static class SimpleSamples
{
    public static void Fluent(IHostApplicationBuilder builder)
    {
        #region sample_triggers_simple_fluent

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
            .WithIdentity("sync-orders")
            .WithSimpleSchedule(TimeSpan.FromMinutes(5))));

        #endregion
    }

    public static void Lambda(IHostApplicationBuilder builder)
    {
        #region sample_triggers_simple_lambda

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob(
            "sync-orders",
            static (IOrderApi orders, CancellationToken cancellationToken) =>
                orders.Sync(cancellationToken),
            trigger => trigger.WithSimpleSchedule(TimeSpan.FromMinutes(5))));

        #endregion
    }

    public static ITrigger Counted(DateTimeOffset opening)
    {
        #region sample_triggers_simple_counted

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("sync-orders-at-opening")
            .ForJob("sync-orders")
            .StartAt(opening)
            .WithSimpleSchedule(TimeSpan.FromSeconds(10), repeatCount: 5) // six runs
            .Build();

        #endregion

        return trigger;
    }

    public static ITrigger Until(DateTimeOffset closing)
    {
        #region sample_triggers_simple_until

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("sync-orders-until-closing")
            .ForJob("sync-orders")
            .WithSimpleSchedule(TimeSpan.FromMinutes(5))
            .EndAt(closing)
            .Build();

        #endregion

        return trigger;
    }

    public static void FromCompletion(IHostApplicationBuilder builder)
    {
        #region sample_triggers_simple_from_completion

        builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
            .WithIdentity("sync-orders")
            .WithSimpleSchedule(schedule => schedule
                .WithInterval(TimeSpan.FromSeconds(30))
                .RepeatForever()
                .MeasureIntervalFromCompletion())));

        #endregion
    }

    /// <summary>The attribute form, nested so that its name does not meet the fluent job's.</summary>
    public static class Declared
    {
        #region sample_triggers_simple_attributes

        // SyncOrders.cs
        [QuartzJob(Name = "sync-orders")]
        [SimpleTrigger("00:05:00")]
        public sealed class SyncOrders(IOrderApi orders) : IJob
        {
            public ValueTask Execute(
                IJobExecutionContext context,
                CancellationToken cancellationToken = default)
            {
                return orders.Sync(cancellationToken);
            }
        }

        #endregion
    }
}
