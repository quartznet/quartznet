namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/failover.md.
/// </summary>
public static class FailoverSamples
{
    public static void WidenTheWindow(IPersistentStoreBuilder store)
    {
        #region sample_operations_failover_window

        store.UseClustering(cluster =>
        {
            cluster.CheckinInterval = TimeSpan.FromSeconds(10);
            cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(50);
        });

        #endregion
    }
}
