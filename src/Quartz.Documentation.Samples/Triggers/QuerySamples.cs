namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for docs/_content/docs/4.x/triggers/query.md.
/// </summary>
public static class QuerySamples
{
    #region sample_triggers_query_page

    public sealed class TriggerList(IScheduler scheduler)
    {
        public ValueTask<PagedResult<TriggerHeader>> GetPage(
            int page,
            string groupPrefix,
            CancellationToken cancellationToken)
        {
            TriggerQuery query = new()
            {
                Group = GroupMatcher<TriggerKey>.GroupStartsWith(groupPrefix),
                State = TriggerState.Normal,
                Skip = (page - 1) * 50,
                Take = 50,
                IncludeTotalCount = true
            };

            return scheduler.QueryTriggers(query, cancellationToken);
        }
    }

    #endregion

    public static async Task Count(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_query_count

        PagedResult<TriggerHeader> failed = await scheduler.QueryTriggers(
            new TriggerQuery
            {
                State = TriggerState.Error,
                Take = 0,
                IncludeTotalCount = true
            },
            cancellationToken);

        int? count = failed.TotalCount;

        #endregion

        _ = count;
    }

    public static async Task Details(
        IScheduler scheduler,
        PagedResult<JobHeader> page,
        CancellationToken cancellationToken)
    {
        #region sample_triggers_query_details

        List<JobKey> keys = page.Items.Select(job => job.Key).ToList();
        List<IJobDetail> details = await scheduler.GetJobDetails(keys, cancellationToken);

        #endregion

        _ = details;
    }

    public static async Task Running(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_query_running

        PagedResult<FireInstance> running = await scheduler.QueryFireInstances(
            new FireInstanceQuery { Job = new JobKey("sync-orders") },
            cancellationToken);

        foreach (FireInstance run in running.Items)
        {
            Console.WriteLine($"{run.TriggerKey} on {run.SchedulerInstanceId}");
        }

        #endregion
    }

    public static async Task PausedGroups(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_query_paused

        PagedResult<TriggerGroup> paused = await scheduler.QueryTriggerGroups(
            new TriggerGroupQuery { Paused = true },
            cancellationToken);

        #endregion

        _ = paused;
    }
}
