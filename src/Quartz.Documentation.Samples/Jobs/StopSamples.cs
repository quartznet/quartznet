using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/stop.md.
/// </summary>
public static class StopSamples
{
    public static async ValueTask Stop(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_stop

        // every run of the job
        bool found = await scheduler.Interrupt(new JobKey("import-feed"), cancellationToken);

        // one run
        PagedResult<FireInstance> running = await scheduler.QueryFireInstances(
            new FireInstanceQuery(),
            cancellationToken);
        await scheduler.InterruptFireInstance(
            running.Items[0].FireInstanceId,
            cancellationToken);

        #endregion
    }
}
