namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/cluster-limits.md.
/// </summary>
public static class ClusterLimitsSamples
{
    public static void Limit(IQuartzBuilder q)
    {
        #region sample_operations_cluster_limits_group

        q.UseExecutionLimits(limits => limits
            .ForGroup("invoicing-api", 8, ExecutionLimitScope.Cluster));

        q.ScheduleJob<SyncInvoices>(trigger => trigger
            .WithIdentity("sync-invoices")
            .WithExecutionGroup("invoicing-api")
            .WithCronSchedule("0 0/5 * * * ?"));

        #endregion
    }

    public static void MixedScopes(IQuartzBuilder q)
    {
        #region sample_operations_cluster_limits_mixed

        q.UseExecutionLimits(limits =>
        {
            // each group that starts with "tenant:" gets two of its own
            limits.ForGroupsWithPrefix("tenant:", 2, ExecutionLimitScope.Cluster);

            // what one machine can take: counted on each node
            limits.ForGroup("video", 1, ExecutionLimitScope.Node);
        });

        #endregion
    }

    public sealed class SyncInvoices : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
