using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for docs/_content/docs/4.x/triggers/index.md.
/// </summary>
public static class IndexSamples
{
    public static void Trigger(IHostApplicationBuilder builder)
    {
        #region sample_triggers_index_trigger

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0 0 7 ? * MON-FRI")
            .EndAt(new DateTimeOffset(2027, 12, 31, 23, 59, 59, TimeSpan.Zero))));

        #endregion
    }

    public static void SeveralTriggers(IHostApplicationBuilder builder)
    {
        #region sample_triggers_index_several

        builder.AddQuartz(q =>
        {
            q.AddJob<SyncOrders>(job => job
                .WithIdentity("sync-orders")
                .StoreDurably()
                .UsingJobData("batch-size", 50));

            q.AddTrigger<SyncOrders>(trigger => trigger
                .ForJob("sync-orders")
                .WithIdentity("sync-orders-hourly")
                .WithCronSchedule("0 0 * * * ?"));

            q.AddTrigger<SyncOrders>(trigger => trigger
                .ForJob("sync-orders")
                .WithIdentity("sync-orders-nightly")
                .WithCronSchedule("0 30 2 * * ?")
                .UsingJobData("batch-size", 500)); // wins over the job's value
        });

        #endregion
    }

    public static async Task Preview(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_index_preview

        TriggerKey key = new("send-digest");

        List<DateTimeOffset>? next = await scheduler.GetUpcomingFireTimes(
            key,
            count: 10,
            cancellationToken);

        ITrigger? trigger = await scheduler.GetTrigger(key, cancellationToken);
        string? text = trigger?.DescribeSchedule(); // "Every weekday at 07:00 (Europe/Helsinki)"

        #endregion

        _ = next;
        _ = text;
    }
}
