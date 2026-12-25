namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/diagnose.md.
/// </summary>
public static class DiagnoseSamples
{
    public static async Task Fired(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_diagnose_fired

        // State = null also lists triggers that are reserved but have not fired yet
        PagedResult<FireInstance> firings = await scheduler.QueryFireInstances(
            new FireInstanceQuery { State = null, Take = 500 },
            cancellationToken);

        foreach (FireInstance firing in firings.Items.OrderBy(item => item.FireTimeUtc))
        {
            Console.WriteLine(
                $"{firing.FireTimeUtc:u} {firing.State} {firing.TriggerKey} "
                + $"on {firing.SchedulerInstanceId}");
        }

        #endregion
    }

    public static async Task Reset(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_operations_diagnose_reset

        await scheduler.ResetTriggerFromErrorState(
            new TriggerKey("send-digest"), cancellationToken);

        #endregion
    }
}
