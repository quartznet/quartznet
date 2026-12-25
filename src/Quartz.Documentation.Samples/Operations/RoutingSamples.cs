namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/routing.md.
/// </summary>
public static class RoutingSamples
{
    public static void Tag(IQuartzBuilder q)
    {
        #region sample_operations_routing_tag

        q.ScheduleJob<RenderVideos>(trigger => trigger
            .WithIdentity("render-videos")
            .WithExecutionGroup("gpu")
            .WithCronSchedule("0 0 2 * * ?"));

        #endregion
    }

    public static void Serve(IQuartzBuilder q)
    {
        #region sample_operations_routing_serve

        // runs "gpu" triggers and nothing else
        q.ServeExecutionGroups("gpu");

        #endregion
    }

    public static void Refuse(IQuartzBuilder q)
    {
        #region sample_operations_routing_refuse

        // runs everything except "gpu" triggers
        q.RefuseExecutionGroups("gpu");

        #endregion
    }

    public sealed class RenderVideos : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
