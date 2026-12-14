namespace Quartz;

/// <summary>
/// A context bundle containing handles to various environment information, that
/// is given to a <see cref="JobDetail" /> instance as it is
/// executed, and to a <see cref="ITrigger" /> instance after the
/// execution completes.
/// </summary>
public interface IJobExecutionContext
{
    /// <summary>
    /// Get a handle to the <see cref="IScheduler" /> instance that fired the
    /// <see cref="IJob" />.
    /// </summary>
    IScheduler Scheduler { get; }

    /// <summary>
    /// Get a handle to the <see cref="ITrigger" /> instance that fired the
    /// <see cref="IJob" />.
    /// </summary>
    ITrigger Trigger { get; }

    /// <summary>
    /// Get a handle to the <see cref="ICalendar" /> referenced by the <see cref="ITrigger" />
    /// instance that fired the <see cref="IJob" />.
    /// </summary>
    ICalendar? Calendar { get; }

    /// <summary>
    /// If the <see cref="IJob" /> is being re-executed because of a 'recovery'
    /// situation, this method will return <see langword="true" />.
    /// </summary>
    bool Recovering { get; }

    /// <summary>
    /// Returns the <see cref="TriggerKey" /> of the originally scheduled and now recovering job.
    /// </summary>
    /// <remarks>
    /// When recovering a previously failed job execution this property returns the identity
    /// of the originally firing trigger. This recovering job will have been scheduled for
    /// the same firing time as the original job, and so is available via the
    /// <see cref="ScheduledFireTimeUtc" /> property. The original firing time of the job can be
    /// accessed via the <see cref="SchedulerConstants.FailedJobOriginalTriggerFireTime" />
    /// element of this job's <see cref="JobDataMap" />.
    /// </remarks>
    TriggerKey? RecoveringTriggerKey { get; }

    /// <summary>
    /// Gets the refire count.
    /// </summary>
    /// <value>The refire count.</value>
    int RefireCount { get; }

    /// <summary>
    /// How many times this occurrence has already been retried under its <see cref="RetryPolicy" />:
    /// <c>0</c> on a regular fire, <c>n</c> on the <c>n</c>-th retry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Distinct from <see cref="RefireCount" />, which counts iterations of the in-process refire
    /// loop within a single firing — same context, same thread, nothing persisted. A retry is a
    /// fresh firing at a later instant, recorded in the job store, and it releases the execution
    /// slot while it waits.
    /// </para>
    /// <para>
    /// <c>0</c> for every firing with no retry policy, which is the default.
    /// </para>
    /// </remarks>
    /// <seealso cref="Quartz.RetryPolicy" />
    int RetryAttempt { get; }

    /// <summary>
    /// The policy a failure of this firing is retried under, or <see langword="null" /> when a failure
    /// is not retried.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a trigger derived from <c>TriggerBase</c>, which every built-in trigger is, the first of three,
    /// in order: the trigger's own <see cref="ITrigger.RetryPolicy" />, the job type's
    /// <see cref="RetryPolicyAttribute" />, and the scheduler's default. Whichever is found first decides,
    /// and <see cref="Quartz.RetryPolicy.None" /> found at any level means no retry, so this never answers
    /// <see cref="Quartz.RetryPolicy.None" />. It is looked up when it is read rather than stored on the
    /// trigger, so a trigger stored before a job type or a scheduler declared a policy is covered by it.
    /// </para>
    /// <para>
    /// The inherited policies are applied by <c>TriggerBase.ExecutionComplete</c>. Any other
    /// <see cref="Extensibility.IOperableTrigger" /> is answered with its own policy alone, and a
    /// <c>TriggerBase</c> subclass that overrides <c>ExecutionComplete</c> without calling the base is
    /// answered as though it applied them, though it does not.
    /// </para>
    /// <para>
    /// Its <see cref="Quartz.RetryPolicy.MaxAttempts" /> beside <see cref="RetryAttempt" /> says how many
    /// attempts an occurrence has left.
    /// </para>
    /// <para>
    /// A default interface member, so an <see cref="IJobExecutionContext" /> implemented outside this
    /// repository compiles unchanged. The default answers with the trigger's own policy only.
    /// </para>
    /// </remarks>
    /// <seealso cref="Quartz.RetryPolicy" />
    RetryPolicy? RetryPolicy => Trigger.RetryPolicy is { IsNone: false } own ? own : null;

    /// <summary>
    /// How this firing ended, as the scheduler classified it — the same value the job store is told on
    /// <see cref="Extensibility.TriggeredJobCompleteContext.Outcome" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written by the scheduler once the job has finished and before the completion notifications go
    /// out, so <see cref="IJobListener.JobWasExecuted" /> and
    /// <see cref="ITriggerListener.TriggerComplete" /> read what actually happened. A vetoed firing is
    /// settled before <see cref="IJobListener.JobExecutionVetoed" />, which reads
    /// <see cref="ExecutionOutcome.Vetoed" />. A listener asking earlier — or a context built by hand — is
    /// answered <see cref="ExecutionOutcome.Succeeded" />, because nothing has gone wrong yet.
    /// </para>
    /// <para>
    /// It says what the firing did and nothing about what the schedule makes of it: a job that ran and
    /// threw is <see cref="ExecutionOutcome.Failed" /> whether or not its <see cref="RetryPolicy" /> then
    /// asked for another attempt. <see cref="RetryScheduled" /> is what tells those two apart.
    /// </para>
    /// <para>
    /// The result the execution history records decides it, so a job that reported
    /// <see cref="JobRunReport.Failed" /> and returned is <see cref="ExecutionOutcome.Failed" /> too, and
    /// <see cref="IJobListener.JobWasExecuted" /> is handed an exception for it. Such a failure is never
    /// retried, so <see cref="RetryScheduled" /> is <see langword="false" />.
    /// </para>
    /// <para>
    /// A default interface member, so an <see cref="IJobExecutionContext" /> implemented outside
    /// this repository compiles unchanged.
    /// </para>
    /// </remarks>
    ExecutionOutcome Outcome => ExecutionOutcome.Succeeded;

    /// <summary>
    /// Whether the trigger answered this firing's failure with another attempt, so the occurrence is
    /// not finished.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="true" /> exactly when the scheduler decided
    /// <see cref="SchedulerInstruction.RetryTrigger" />: the job failed, a <see cref="RetryPolicy" />
    /// applies, it has attempts left, and there was room for the retry
    /// before the next scheduled occurrence. A failed firing with
    /// <see langword="false" /> here is the occurrence's last word — that is what
    /// <see cref="ITriggerListener.TriggerRetriesExhausted" /> announces.
    /// </para>
    /// <para>
    /// Set beside <see cref="Outcome" /> and read in the same places. Never <see langword="true" /> on
    /// a firing that succeeded.
    /// </para>
    /// <para>
    /// A default interface member, so an <see cref="IJobExecutionContext" /> implemented outside
    /// this repository compiles unchanged.
    /// </para>
    /// </remarks>
    bool RetryScheduled => false;

    /// <summary>
    /// Says how far the job has got, so that <see cref="IScheduler.QueryFireInstances" /> — and the
    /// dashboard's Currently Executing page, on every node of a cluster — can show it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call it as often as is convenient: it returns at once and never waits on the job store or a
    /// listener. The scheduler keeps the latest value and writes it to the store at most once a second
    /// per firing, only when it has changed, and off the job's own flow. While the job runs, the last
    /// value reported is always the one written, however quickly the reports came. A write that fails
    /// is logged, and the job carries on.
    /// </para>
    /// <para>
    /// Each write is announced to the job listeners through <see cref="IJobListener.JobProgressChanged" />,
    /// and a last report they have not heard is announced once the job returns, before
    /// <see cref="IJobListener.JobWasExecuted" />.
    /// </para>
    /// <para>
    /// A message longer than <see cref="Extensibility.FireInstanceProgress.MaxMessageLength" />
    /// characters is cut to that length. The value lives as long as the firing does: it is gone once
    /// the job completes, and a retry or a recovered firing starts with none.
    /// </para>
    /// <para>
    /// A default interface member, so an <see cref="IJobExecutionContext" /> implemented outside this
    /// repository compiles unchanged. The default does nothing.
    /// </para>
    /// </remarks>
    /// <param name="percent">How far the job has got, from <c>0</c> to <c>100</c>.</param>
    /// <param name="message">What to show beside it, or <see langword="null" /> for nothing.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="percent" /> is below <c>0</c> or above <c>100</c>.</exception>
    void ReportProgress(int percent, string? message = null)
    {
    }

    /// <summary>
    /// Get the convenience <see cref="JobDataMap" /> of this execution context.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The <see cref="JobDataMap" /> found on this object serves as a convenience -
    /// it is a merge of the <see cref="JobDataMap" /> found on the
    /// <see cref="JobDetail" /> and the one found on the <see cref="ITrigger" />, with
    /// the value in the latter overriding any same-named values in the former.
    /// <i>It is thus considered a 'best practice' that the Execute code of a Job
    /// retrieve data from the JobDataMap found on this object.</i>
    /// </para>
    /// <para>
    /// <strong>Writing to it is safe, and it is this firing's own channel.</strong> The map is built
    /// once per firing by copying the two it merges, so a value put into it is visible to the job, to
    /// the rest of the middleware pipeline and to the listeners for as long as the firing lasts, and is
    /// seen by nothing else. It is the only per-firing bag there is, and passing something from a
    /// middleware to a listener is what it is for.
    /// </para>
    /// <para>
    /// <strong>Nothing written here is persisted.</strong> It is a copy: neither the job's nor the
    /// trigger's stored data map is touched, and the next firing starts from the stored values again.
    /// Data that has to outlive the firing goes into <c>JobDetail.JobDataMap</c> on a job marked
    /// <see cref="PersistJobDataAfterExecutionAttribute" />, which is what a job store writes back.
    /// </para>
    /// </remarks>
    JobDataMap MergedJobDataMap { get; }

    /// <summary>
    /// Get the <see cref="JobDetail" /> associated with the <see cref="IJob" />.
    /// </summary>
    IJobDetail JobDetail { get; }

    /// <summary>
    /// Get the instance of the <see cref="IJob" /> that was created for this
    /// execution.
    /// <para>
    /// Note: The Job instance is not available through remote scheduler
    /// interfaces.
    /// </para>
    /// </summary>
    IJob JobInstance { get; }

    /// <summary>
    /// The actual time the trigger fired. For instance the scheduled time may
    /// have been 10:00:00 but the actual fire time may have been 10:00:03 if
    /// the scheduler was too busy.
    /// </summary>
    /// <returns> Returns the fireTimeUtc.</returns>
    /// <seealso cref="ScheduledFireTimeUtc" />
    DateTimeOffset FireTimeUtc { get; }

    /// <summary>
    /// The scheduled time the trigger fired for. For instance the scheduled
    /// time may have been 10:00:00 but the actual fire time may have been
    /// 10:00:03 if the scheduler was too busy.
    /// </summary>
    /// <returns> Returns the scheduledFireTimeUtc.</returns>
    /// <seealso cref="FireTimeUtc" />
    DateTimeOffset? ScheduledFireTimeUtc { get; }

    /// <summary>
    /// Gets the previous fire time.
    /// </summary>
    /// <value>The previous fire time.</value>
    DateTimeOffset? PreviousFireTimeUtc { get; }

    /// <summary>
    /// Gets the next fire time.
    /// </summary>
    /// <value>The next fire time.</value>
    DateTimeOffset? NextFireTimeUtc { get; }

    /// <summary>
    /// Get the unique Id that identifies this particular firing instance of the
    /// trigger that triggered this job execution.  It is unique to this
    /// JobExecutionContext instance as well.
    /// </summary>
    ///  <returns>the unique fire instance id</returns>
    /// <seealso cref="IScheduler.InterruptFireInstance(System.String, System.Threading.CancellationToken)" />
    string FireInstanceId { get; }

    /// <summary>
    /// Returns the result (if any) that the <see cref="IJob" /> set before its
    /// execution completed (the type of object set as the result is entirely up
    /// to the particular job).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result itself is meaningless to Quartz, but may be informative
    /// to <see cref="IJobListener" />s or
    /// <see cref="ITriggerListener" />s that are watching the job's
    /// execution.
    /// </para>
    ///
    /// Set the result (if any) of the <see cref="IJob" />'s execution (the type of
    /// object set as the result is entirely up to the particular job).
    ///
    /// <para>
    /// The result itself is meaningless to Quartz, but may be informative
    /// to <see cref="IJobListener" />s or
    /// <see cref="ITriggerListener" />s that are watching the job's
    /// execution.
    /// </para>
    /// <para>
    /// It stays <see cref="object" />: a job writes it and a listener reads it, and the two agree on
    /// the type between themselves. Quartz cannot name that type without making
    /// <see cref="IJobExecutionContext" /> generic, which would type the whole scheduling API for the
    /// sake of a value it never looks at.
    /// </para>
    /// </remarks>
    object? Result { get; set; }

    /// <summary>
    /// How long the job has run for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Once the job has completed — or thrown — this is what the scheduler measured, on its
    /// <see cref="TimeProvider" />, and it is the value <see cref="IJobListener" />s and
    /// <see cref="ITriggerListener" />s see. That is what the member is for.
    /// </para>
    /// <para>
    /// Read while the job is still running, it is the time since the run began, on the same clock and
    /// from the same start, so it grows into the final value: under a fake clock it advances by exactly
    /// what the clock was advanced. Before the job is first called — in
    /// <see cref="ITriggerListener.TriggerFired" /> or <see cref="IJobListener.JobToBeExecuted" /> — it is
    /// <see cref="TimeSpan.Zero" />. A refired job's run begins again with each attempt, and until it does
    /// the value is the previous attempt's measurement.
    /// </para>
    /// </remarks>
    TimeSpan JobRunTime { get; }

    /// <summary>
    /// Returns the cancellation token which will be cancelled when the job cancellation has been requested via
    /// <see cref="IScheduler.Interrupt(Quartz.JobKey, System.Threading.CancellationToken)"/>
    /// or <see cref="IScheduler.InterruptFireInstance(System.String, System.Threading.CancellationToken)"/>.
    /// </summary>
    /// <remarks>
    /// The scheduler's shutdown and a job timeout cancel the same token.
    /// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> says which of them did.
    /// </remarks>
    CancellationToken CancellationToken { get; }
}