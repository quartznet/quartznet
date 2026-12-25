namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/cron.md.
/// </summary>
public static class CronSamples
{
    public static ITrigger Unix()
    {
        #region sample_upgrade_cron_unix

        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity("send-digest")
            .WithCronSchedule(CronExpression.Parse("30 4 * * 1", CronFormat.Unix))
            .Build();

        #endregion

        return trigger;
    }
}
