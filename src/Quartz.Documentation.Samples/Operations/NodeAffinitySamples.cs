namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/node-affinity.md.
/// </summary>
public static class NodeAffinitySamples
{
    public static void Automatic(IQuartzBuilder q)
    {
        #region sample_operations_node_affinity_auto

        q.ScheduleJob<RefreshPrices>(trigger => trigger
            .WithIdentity("refresh-prices")
            .WithPreferredNode(PreferredNode.Auto)
            .WithCronSchedule("0 0/5 * * * ?"));

        #endregion
    }

    public static void Named(IQuartzBuilder q)
    {
        #region sample_operations_node_affinity_named

        q.ScheduleJob<RefreshPrices>(trigger => trigger
            .WithIdentity("refresh-prices")
            .WithPreferredNode(PreferredNode.For("orders-0"))
            .WithCronSchedule("0 0/5 * * * ?"));

        #endregion
    }

    public static async Task Move(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_node_affinity_move

        await scheduler.UpdateTriggerDetails(
            new TriggerKey("refresh-prices"),
            new TriggerDetailsUpdate().WithPreferredNode(PreferredNode.For("orders-1")),
            cancellationToken);

        #endregion
    }

    public static async Task Read(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_node_affinity_read

        ITrigger? trigger = await scheduler.GetTrigger(
            new TriggerKey("refresh-prices"),
            cancellationToken);

        string? node = trigger?.PreferredNode.Node; // null until a node has claimed it

        #endregion

        _ = node;
    }

    public sealed class RefreshPrices : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
