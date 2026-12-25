using System.Diagnostics;

using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for reschedule.md, pause.md and backfill.md in docs/_content/docs/4.x/triggers/.
/// </summary>
public static class ChangeSamples
{
    public static async Task Reschedule(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_replace

        TriggerKey key = new("send-digest");
        ITrigger? current = await scheduler.GetTrigger(key, cancellationToken);

        if (current is not null)
        {
            ITrigger changed = current.GetTriggerBuilder()
                .StartNow()
                .WithCronSchedule("0 30 8 ? * MON-FRI")
                .Build();

            await scheduler.RescheduleJobWith(
                key,
                changed,
                RescheduleJobOptions.KeepingPause,
                cancellationToken);
        }

        #endregion
    }

    public static async Task ReschedulePaused(
        IScheduler scheduler,
        TriggerKey key,
        ITrigger changed,
        CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_paused

        RescheduleJobOptions underReview = new()
        {
            PauseReason = "Under review",
            PauseRequestedBy = "alice"
        };

        await scheduler.RescheduleJobWith(key, changed, underReview, cancellationToken);

        #endregion
    }

    public static async Task Update(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_update

        bool found = await scheduler.UpdateTriggerDetails(
            new TriggerKey("send-digest"),
            new TriggerDetailsUpdate()
                .WithPriority(10)
                .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing),
            cancellationToken);

        #endregion

        _ = found;
    }

    public static async Task Upsert(
        IScheduler scheduler,
        ITrigger trigger,
        CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_upsert

        await scheduler.ScheduleJob(trigger, ScheduleJobOptions.Replacing, cancellationToken);

        #endregion
    }

    public static async Task Remove(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_remove

        bool removed = await scheduler.UnscheduleJob(
            new TriggerKey("send-digest"),
            cancellationToken);

        #endregion

        _ = removed;
    }

    public static async Task Reset(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_reschedule_reset

        PagedResult<TriggerHeader> failed = await scheduler.QueryTriggersInError(cancellationToken);

        List<TriggerKey> reset = await scheduler.ResetTriggersFromErrorState(
            failed.Items.Select(trigger => trigger.Key).ToList(),
            cancellationToken);

        #endregion

        _ = reset;
    }

    public static async Task Pause(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_pause_trigger

        TriggerKey key = new("export-orders");

        await scheduler.PauseTriggerWith(
            key,
            new PauseDetails { Reason = "Vendor API is down", RequestedBy = "alice" },
            cancellationToken);

        // later
        await scheduler.ResumeTrigger(key, cancellationToken);

        #endregion
    }

    public static async Task ReadPause(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_pause_read

        PauseInfo? pause = await scheduler.GetTriggerPause(
            new TriggerKey("export-orders"),
            cancellationToken);

        if (pause is not null)
        {
            Console.WriteLine($"{pause.PausedAtUtc:u} {pause.RequestedBy}: {pause.Reason}");
        }

        #endregion
    }

    public static async Task SchedulePaused(
        IScheduler scheduler,
        ITrigger trigger,
        CancellationToken cancellationToken)
    {
        #region sample_triggers_pause_schedule

        await scheduler.ScheduleJob(
            trigger,
            new ScheduleJobOptions
            {
                PauseReason = "Waiting for sign-off",
                PauseRequestedBy = "alice"
            },
            cancellationToken);

        #endregion
    }

    public static void PauseWhenExhausted(IHostApplicationBuilder builder)
    {
        #region sample_triggers_pause_retries

        builder.AddQuartz(q =>
        {
            q.PauseTriggerWhenRetriesExhausted();

            q.ScheduleJob<SyncOrders>(trigger => trigger
                .WithIdentity("sync-orders")
                .WithCronSchedule("0 0 2 * * ?")
                .WithRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(5))));
        });

        #endregion
    }

    public static async Task Backfill(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_triggers_backfill_range

        // The export did not run on September 1, 2 and 3
        BackfillResult result = await scheduler.Backfill(
            new TriggerKey("export-orders"),
            from: new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
            to: new DateTimeOffset(2026, 9, 4, 0, 0, 0, TimeSpan.Zero),
            new BackfillOptions { Spacing = TimeSpan.FromMinutes(5), RequestedBy = "alice" },
            cancellationToken);

        Console.WriteLine($"{result.Scheduled} runs scheduled");

        #endregion
    }

    #region sample_triggers_backfill_job

    public sealed class ExportOrders(IOrderExport export) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            DateTimeOffset night = context.GetOccurrence().OccurrenceUtc;
            return export.Run(night, cancellationToken);
        }
    }

    #endregion

    public static string DeduplicationKey(IJobExecutionContext context)
    {
        #region sample_triggers_backfill_key

        FiringOccurrence occurrence = context.GetOccurrence();
        TriggerKey trigger = context.RecoveringTriggerKey ?? context.Trigger.Key;

        string key = occurrence.Origin switch
        {
            FiringOrigin.Schedule => $"{trigger}:{occurrence.OccurrenceUtc:O}",
            FiringOrigin.Manual => $"{trigger}:manual:{occurrence.OccurrenceUtc:O}",
            FiringOrigin.Backfill => $"{trigger}:{context.ScheduledFireTimeUtc:O}",
            _ => throw new UnreachableException()
        };

        #endregion

        return key;
    }
}

public interface IOrderExport
{
    ValueTask Run(DateTimeOffset night, CancellationToken cancellationToken);
}
