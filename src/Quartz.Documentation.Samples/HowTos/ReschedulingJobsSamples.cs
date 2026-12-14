using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.HowTos;

/// <summary>
/// Samples for docs/documentation/quartz-4.x/how-tos/rescheduling-jobs.md.
/// </summary>
public static class ReschedulingJobsSamples
{
    public static async ValueTask ReplacingATrigger(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_rescheduling_replace_trigger

        ITrigger replacement = TriggerBuilder.Create()
            .WithIdentity("nightly", "reports")
            .ForJob(new JobKey("build-report", "reports"))
            .WithCronSchedule("0 30 2 * * ?")
            .Build();

        DateTimeOffset? firstFire = await scheduler.RescheduleJob(
            new TriggerKey("nightly", "reports"),
            replacement,
            cancellationToken);

        #endregion
    }

    public static async ValueTask WhenTheOldTriggerIsGone(
        IScheduler scheduler,
        TriggerKey key,
        ITrigger replacement,
        CancellationToken cancellationToken)
    {
        #region sample_rescheduling_missing_trigger

        DateTimeOffset? next = await scheduler.RescheduleJob(key, replacement, cancellationToken);
        if (next is null)
        {
            // the old trigger was gone; store the new one on its own terms
            await scheduler.ScheduleJob(replacement, cancellationToken: cancellationToken);
        }

        #endregion
    }

    public static async ValueTask KeepingAPause(IScheduler scheduler, ITrigger replacement, CancellationToken cancellationToken)
    {
        #region sample_rescheduling_keep_pause

        // A paused trigger stays paused, with its reason, who asked and when; one that is not paused is
        // rescheduled as RescheduleJob reschedules it.
        DateTimeOffset? firstFire = await scheduler.RescheduleJobWith(
            new TriggerKey("nightly", "reports"),
            replacement,
            RescheduleJobOptions.KeepingPause,
            cancellationToken);

        #endregion
    }

    public static async ValueTask StoringTheReplacementPaused(IScheduler scheduler, ITrigger replacement, CancellationToken cancellationToken)
    {
        #region sample_rescheduling_store_paused

        // Paused with a record of its own, whatever the trigger it replaces was.
        await scheduler.RescheduleJobWith(
            new TriggerKey("nightly", "reports"),
            replacement,
            new RescheduleJobOptions { PauseReason = "new schedule under review", PauseRequestedBy = "alice" },
            cancellationToken);

        #endregion
    }

    public static void KeepingAnOperatorsEdits(IServiceCollection services, string connectionString)
    {
        #region sample_rescheduling_keep_existing_triggers

        services.AddQuartz(q =>
        {
            q.UsePersistentStore(store => store.UseSqlServer(connectionString));

            q.AddJob<ImportJob>(job => job.WithIdentity("import", "imports"));

            // Created at the first start, the operator's from then on.
            q.AddTrigger(trigger => trigger
                .WithIdentity("import-hourly", "imports")
                .ForJob("import", "imports")
                .WithCronSchedule("0 0 * * * ?"));

            // Stored over at every start, whatever the scheduler says.
            q.AddTrigger(trigger => trigger
                .WithIdentity("import-audit", "imports")
                .ForJob("import", "imports")
                .WithCronSchedule("0 0 3 * * ?")
                .WithExistingTriggerHandling(ExistingTriggerHandling.Replace));
        });

        // Declared jobs are still replaced at every start; a declared trigger already stored is kept as it is.
        services.Configure<QuartzOptions>(options => options.Scheduling.ExistingTriggers = ExistingTriggerHandling.Keep);

        #endregion
    }

    public static void PruningWhatTheCodeNoLongerDeclares(IServiceCollection services, string connectionString)
    {
        #region sample_rescheduling_prune_undeclared

        services.AddQuartz(q =>
        {
            q.UsePersistentStore(store => store.UseSqlServer(connectionString));

            q.AddJob<ImportJob>(job => job.WithIdentity("import", "imports"));
            q.AddTrigger(trigger => trigger
                .WithIdentity("import-hourly", "imports")
                .ForJob("import", "imports")
                .WithCronSchedule("0 0 * * * ?"));
        });

        // "imports" is the declarations' own: at the first start, a stored job or trigger there that none
        // of them names is deleted.
        services.Configure<QuartzOptions>(options => options.Scheduling.PruneUndeclaredInGroups.Add("imports"));

        #endregion
    }

    public static async ValueTask WhatAPruneWouldDelete(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_rescheduling_prune_check

        // What "imports" holds now. A key here that no declaration names is deleted at the first start
        // with the option on, and so is a trigger in another group that fires a declared job of "imports".
        List<JobKey> jobs = await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("imports"), cancellationToken);
        List<TriggerKey> triggers = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.GroupEquals("imports"), cancellationToken);

        #endregion
    }

    public static async ValueTask UpdatingDetailsInPlace(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_rescheduling_update_details

        bool applied = await scheduler.UpdateTriggerDetails(
            new TriggerKey("nightly", "reports"),
            new TriggerDetailsUpdate()
                .WithPriority(10)
                .WithDescription("moved up ahead of the invoice run"),
            cancellationToken);

        #endregion
    }

    public static async ValueTask MisfireInstructionsAreTyped(IScheduler scheduler, TriggerKey cronKey)
    {
        #region sample_rescheduling_typed_misfire_instruction

        // fine — the key resolves to a cron trigger
        await scheduler.UpdateTriggerDetails(cronKey, new TriggerDetailsUpdate()
            .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing));

        // rejected — the key resolves to a cron trigger, not a simple one
        await scheduler.UpdateTriggerDetails(cronKey, new TriggerDetailsUpdate()
            .WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow));

        #endregion
    }

    public static void GivingUpOnAJob(string id)
    {
        #region sample_rescheduling_unschedule_all_triggers

        throw new JobExecutionException($"account {id} no longer exists")
        {
            UnscheduleAllTriggers = true,
        };

        #endregion
    }

    public static async ValueTask ResettingErroredTriggers(
        IScheduler scheduler,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        #region sample_rescheduling_reset_error_state

        TriggerQuery broken = new() { State = TriggerState.Error, Take = 250 };

        while (true)
        {
            PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(broken, cancellationToken);
            if (page.Items.Count == 0)
            {
                break;
            }

            List<TriggerKey> keys = page.Items.Select(h => h.Key).ToList();
            List<TriggerKey> reset = await scheduler.ResetTriggersFromErrorState(keys, cancellationToken);
            logger.LogInformation("Reset {Count} triggers", reset.Count);

            if (!page.HasMore)
            {
                break;
            }
        }

        #endregion
    }
}

#region sample_rescheduling_refire

public sealed class ImportJob(IImportService importer) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await importer.Run(cancellationToken);
        }
        catch (TransientImportException ex) when (context.RefireCount < 3)
        {
            throw new JobExecutionException(ex) { RefireImmediately = true };
        }
    }
}

#endregion

public sealed class RetryingImportJob(IImportService importer) : IJob
{
    #region sample_rescheduling_retry_trigger

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await importer.Run(cancellationToken);
        }
        catch (TransientImportException) when (context.RefireCount == 0)
        {
            ITrigger retry = TriggerBuilder.Create()
                .WithIdentity($"{context.Trigger.Key.Name}-retry-{context.FireInstanceId}", "retries")
                .ForJob(context.JobDetail.Key)
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(5))
                .Build();

            await context.Scheduler.ScheduleJob(retry, cancellationToken: cancellationToken);
        }
    }

    #endregion
}
