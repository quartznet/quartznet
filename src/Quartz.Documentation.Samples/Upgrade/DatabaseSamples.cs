namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/database.md.
/// </summary>
public static class DatabaseSamples
{
    public static async Task PauseGroup(IScheduler scheduler)
    {
        #region sample_upgrade_database_pause_group

        await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("nightly"));

        #endregion
    }
}
