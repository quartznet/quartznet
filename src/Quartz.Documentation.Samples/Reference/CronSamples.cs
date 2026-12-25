namespace Quartz.Documentation.Samples.Reference;

/// <summary>
/// Samples for docs/_content/docs/4.x/reference/cron.md and cron-dialects.md.
/// </summary>
public static class CronSamples
{
    public static void Preview(string text)
    {
        #region sample_reference_cron_preview

        if (!CronExpression.TryParse(text, out CronExpression? expression))
        {
            Console.WriteLine("Quartz.NET cannot read that expression");
            return;
        }

        DateTimeOffset? next = expression.GetNextValidTimeAfter(DateTimeOffset.UtcNow);
        for (int i = 0; i < 5 && next is not null; i++)
        {
            Console.WriteLine(TimeZoneInfo.ConvertTime(next.Value, expression.TimeZone));
            next = expression.GetNextValidTimeAfter(next.Value);
        }

        #endregion
    }

    public static void Builder()
    {
        #region sample_reference_cron_builder

        CronExpression weekdays = CronExpressionBuilder.Create()
            .Every(TimeSpan.FromMinutes(15))
            .WithHourRange(8, 17)
            .OnWeekdays()
            .Build(); // 0 0/15 8-17 ? * MON-FRI

        CronExpression twiceAWeek = CronExpressionBuilder.Create()
            .AtTime(new TimeOnly(9, 30))
            .WithDaysOfWeek(DayOfWeek.Monday, DayOfWeek.Thursday)
            .Build(); // 0 30 9 ? * MON,THU

        #endregion

        _ = weekdays;
        _ = twiceAWeek;
    }

    public static void Hash()
    {
        #region sample_reference_cron_hash

        CronExpression nightly = CronExpression.ParseWithHash(
            "0 H H(0-5) * * ?",
            hashKey: "clean-up");

        #endregion

        _ = nightly;
    }

    public static ITrigger Unix()
    {
        #region sample_reference_cron_dialects_unix

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("send-digest")
            .ForJob("send-digest")
            .WithSchedule(CronScheduleBuilder.Create("15 10 * * 1-5", CronFormat.Unix))
            .Build(); // stored as 0 15 10 ? * MON-FRI

        #endregion

        return trigger;
    }

    public static void UnixTimeZone(TimeZoneInfo zone)
    {
        #region sample_reference_cron_dialects_parse

        CronExpression expression = CronExpression
            .Parse("30 4 * * 1", CronFormat.Unix)
            .WithTimeZone(zone);

        #endregion

        _ = expression;
    }
}
