using Microsoft.Extensions.Hosting;

using Quartz.Listeners;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for misfires.md, overlap.md and continuations.md in docs/_content/docs/4.x/triggers/.
/// </summary>
public static class BehaviorSamples
{
    public static void Misfire(IHostApplicationBuilder builder)
    {
        #region sample_triggers_misfires_instruction

        builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
            .WithIdentity("sync-orders")
            .WithCronSchedule("0 0 * * * ?", schedule => schedule
                .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))));

        #endregion
    }

    public static void MisfireDefault(IHostApplicationBuilder builder)
    {
        #region sample_triggers_misfires_default

        builder.AddQuartz(q => q.ConfigureScheduler(options =>
            options.DefaultMisfireHandling = DefaultMisfireHandling.DoNothing));

        #endregion
    }

    public static void MisfireThreshold(IHostApplicationBuilder builder)
    {
        #region sample_triggers_misfires_threshold

        builder.AddQuartz(q => q.ScheduleJob<RunPayroll>(trigger => trigger
            .WithIdentity("run-payroll")
            .WithCronSchedule("0 0 2 * * ?")
            .WithMisfireThreshold(TimeSpan.FromMinutes(15))));

        #endregion
    }

    public static void Overlap(IHostApplicationBuilder builder)
    {
        #region sample_triggers_overlap_skip

        builder.AddQuartz(q => q.ScheduleJob<SyncOrders>(trigger => trigger
            .WithIdentity("sync-orders")
            .WithCronSchedule("0 0/5 * * * ?")
            .WithOverlapPolicy(OverlapPolicy.Skip)));

        #endregion
    }

    public static async Task ChangeOverlap(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_overlap_change

        await scheduler.UpdateTriggerDetails(
            new TriggerKey("sync-orders"),
            new TriggerDetailsUpdate().WithOverlapPolicy(OverlapPolicy.BufferOne),
            cancellationToken);

        #endregion
    }

    #region sample_triggers_overlap_job

    public sealed class RenderReport(IReportRenderer renderer) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            for (int page = 1; page <= 40; page++)
            {
                await renderer.Render(page, cancellationToken);
            }
        }
    }

    #endregion

    public static async Task ContinueOnce(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_continuations_once

        ImportRequest input = new("eu-west");

        ScheduledOneOffJob import = await scheduler.ScheduleJob<ImportOrders, ImportRequest>(
            input,
            TimeSpan.FromHours(6),
            cancellationToken: cancellationToken);

        await scheduler.ScheduleJob<ReconcileOrders, ImportRequest>(
            input,
            Continuation.After(import.TriggerKey),
            cancellationToken: cancellationToken);

        #endregion
    }

    public static async Task ContinueStored(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_continuations_trigger

        ITrigger alert = TriggerBuilder.Create()
            .WithIdentity("alert-operations", "nightly")
            .ForJob("alert-operations", "nightly")
            .StartAfter(
                new TriggerKey("import-orders", "nightly"),
                ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation)
            .Build();

        await scheduler.ScheduleJob(alert, cancellationToken: cancellationToken);

        #endregion
    }

    public static async Task ListWaiting(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_continuations_list

        PagedResult<TriggerHeader> waiting = await scheduler.QueryTriggers(
            new TriggerQuery { State = TriggerState.Awaiting },
            cancellationToken);

        foreach (TriggerHeader trigger in waiting.Items)
        {
            Console.WriteLine($"{trigger.Key} waits for {trigger.ContinuesAfter}");
        }

        #endregion
    }

    public static void Chain(IHostApplicationBuilder builder)
    {
        #region sample_triggers_continuations_chain

        JobChainingJobListener chain = new("nightly-chain");
        chain.AddJobChainLink(
            new JobKey("import-orders", "nightly"),
            new JobKey("alert-operations", "nightly"),
            ContinuationCondition.OnFailure);

        builder.AddQuartz(q => q.AddJobListener(chain));

        #endregion
    }
}

public interface IReportRenderer
{
    ValueTask Render(int page, CancellationToken cancellationToken);
}
