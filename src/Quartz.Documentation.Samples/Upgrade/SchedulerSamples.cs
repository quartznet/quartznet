using System.Collections.Concurrent;

namespace Quartz.Documentation.Samples.Upgrade;

/// <summary>
/// Samples for docs/_content/docs/4.x/upgrade/scheduler.md.
/// </summary>
public static class SchedulerSamples
{
    public static async Task Query(IScheduler scheduler)
    {
        #region sample_upgrade_scheduler_query

        PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(new TriggerQuery
        {
            Group = GroupMatcher<TriggerKey>.GroupEquals("reports"),
            Take = 50,
        });

        foreach (TriggerHeader trigger in page.Items)
        {
            Console.WriteLine($"{trigger.Key}: {trigger.State}, {trigger.NextFireTimeUtc}");
        }

        #endregion
    }

    public static async Task Running(IScheduler scheduler)
    {
        #region sample_upgrade_scheduler_running

        PagedResult<FireInstance> running =
            await scheduler.QueryFireInstances(new FireInstanceQuery());

        foreach (FireInstance run in running.Items)
        {
            Console.WriteLine($"{run.JobKey} on {run.SchedulerInstanceId}");
        }

        #endregion
    }

    #region sample_upgrade_scheduler_running_jobs_listener

    public sealed class RunningJobs : IJobListener
    {
        private readonly ConcurrentDictionary<string, IJobExecutionContext> running = new();

        public ICollection<IJobExecutionContext> Current => running.Values;

        public ValueTask JobToBeExecuted(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            running[context.FireInstanceId] = context;
            return default;
        }

        public ValueTask JobWasExecuted(
            IJobExecutionContext context,
            JobExecutionException? jobException,
            CancellationToken cancellationToken = default)
        {
            running.TryRemove(context.FireInstanceId, out _);
            return default;
        }
    }

    #endregion
}
