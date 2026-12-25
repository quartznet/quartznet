namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/schedules.md.
/// </summary>
public static class SchedulesSamples
{
    public static async Task Change(IScheduler scheduler)
    {
        #region sample_upgrade_schedules_change

        TriggerKey key = new("send-digest");
        ITrigger? stored = await scheduler.GetTrigger(key);

        if (stored is not null)
        {
            ITrigger changed = stored.GetTriggerBuilder()
                .WithCronSchedule("0 0 12 * * ?")
                .Build();

            await scheduler.RescheduleJob(key, changed);
        }

        #endregion
    }

    public static ITrigger CronBuilder(int hour, int minute, DayOfWeek[] days)
    {
        #region sample_upgrade_schedules_cron_builder

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("send-digest")
            .WithCronSchedule(CronExpressionBuilder.Create()
                .AtTime(new TimeOnly(hour, minute))
                .WithDaysOfWeek(days))
            .Build();

        #endregion

        return trigger;
    }

    #region sample_migration_offset_time_provider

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

    #endregion
}
