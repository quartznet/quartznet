using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/listeners.md.
/// </summary>
public static class ListenersSamples
{
    #region sample_jobs_listeners_job

    public sealed class FailureAlert(ILogger<FailureAlert> logger) : IJobListener
    {
        public ValueTask JobWasExecuted(
            IJobExecutionContext context,
            JobExecutionException? jobException,
            CancellationToken cancellationToken = default)
        {
            if (jobException is not null && !context.RetryScheduled)
            {
                logger.LogError(jobException, "{Job} failed", context.JobDetail.Key);
            }

            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_jobs_listeners_register

        // Program.cs
        builder.AddQuartz(q =>
        {
            // every job
            q.AddJobListener<FailureAlert>();

            // the triggers of one group
            q.AddTriggerListener<SkipDuringFreeze>(
                GroupMatcher<TriggerKey>.GroupEquals("deployments"));

            q.AddSchedulerListener<SchedulerAlert>();
        });

        #endregion
    }

    public interface IChangeFreeze
    {
        bool IsActive { get; }
    }

    #region sample_jobs_listeners_veto

    public sealed class SkipDuringFreeze(IChangeFreeze freeze) : ITriggerListener
    {
        public ValueTask<bool> VetoJobExecution(
            ITrigger trigger,
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(freeze.IsActive); // true: the job does not run
        }
    }

    #endregion

    #region sample_jobs_listeners_scheduler

    public sealed class SchedulerAlert(ILogger<SchedulerAlert> logger) : ISchedulerListener
    {
        public ValueTask SchedulerError(
            IScheduler scheduler,
            SchedulerErrorContext errorContext,
            CancellationToken cancellationToken = default)
        {
            logger.LogError(
                errorContext.Exception,
                "{Scheduler}, trigger {Trigger}: {Message}",
                scheduler.SchedulerName,
                errorContext.TriggerKey,
                errorContext.Message);
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static void AtRunTime(IScheduler scheduler, FailureAlert listener)
    {
        #region sample_jobs_listeners_runtime

        scheduler.ListenerManager.AddJobListener(
            listener,
            GroupMatcher<JobKey>.GroupEquals("imports")
                .Or(GroupMatcher<JobKey>.GroupEquals("exports")));

        #endregion
    }
}
