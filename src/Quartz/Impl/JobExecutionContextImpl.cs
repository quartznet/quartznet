#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Impl;

/// <summary>
/// A context bundle containing handles to various environment information, that
/// is given to a <see cref="JobDetail" /> instance as it is
/// executed, and to a <see cref="ITrigger" /> instance after the
/// execution completes.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="JobDataMap" /> found on this object (via the
/// <see cref="MergedJobDataMap" /> method) serves as a convenience -
/// it is a merge of the <see cref="JobDataMap" /> found on the
/// <see cref="JobDetail" /> and the one found on the <see cref="ITrigger" />, with
/// the value in the latter overriding any same-named values in the former.
/// <i>It is thus considered a 'best practice' that the Execute code of a Job
/// retrieve data from the JobDataMap found on this object</i>
/// </para>
/// <para>
/// That map is this firing's own copy: writing to it is safe and reaches the job, the middleware and
/// the listeners, and none of it is written back to what the job or the trigger has stored.
/// </para>
///
/// <para>
/// A context exists only inside the process running the job, and only for as long as it runs. The
/// scheduler does not hand it out: <see cref="IScheduler.QueryFireInstances" /> lists firings across the
/// cluster as <see cref="FireInstance" /> projections, which carry keys, times and the owning node but
/// none of the live state below. Code that needs the live state — the job instance, the merged job data,
/// the result, the cancellation handle — gets it from an <see cref="IJobListener" /> of its own, which is
/// handed the context and can keep it for the duration of the execution.
/// </para>
/// </remarks>
/// <seealso cref="JobDetail" />
/// <seealso cref="IScheduler" />
/// <seealso cref="IJob" />
/// <seealso cref="ITrigger" />
/// <seealso cref="JobDataMap" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
#pragma warning disable CA1708
public sealed class JobExecutionContextImpl : IInterruptableJobExecutionContext, IJobInputSource, IDisposable
#pragma warning restore CA1708
{
    private readonly IJobInputSerializer? inputSerializer;

    private readonly ITrigger trigger;
    private readonly IJobDetail jobDetail;

    /// <summary>
    /// The merged map, published only once it is fully populated, and published with an interlocked
    /// compare-and-exchange so that the first writer wins and every reader sees that one map.
    /// </summary>
    /// <remarks>
    /// Not <c>volatile</c>, because a volatile field cannot be passed to
    /// <see cref="Interlocked.CompareExchange{T}(ref T, T, T)" /> as volatile; the reads below go
    /// through <see cref="Volatile" />.<c>Read</c> instead, which is the same barrier. The lock the
    /// two lazies used to share was an object per firing that the #3802 profile could see, for two
    /// fields written at most once each.
    /// </remarks>
    private JobDataMap? jobDataMap;

    private readonly IScheduler scheduler;

    /// <summary>
    /// The clock <see cref="JobRunTime" /> is measured on: the scheduler's, or the one a context built by
    /// hand was given.
    /// </summary>
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// The <see cref="TimeProvider.GetTimestamp" /> the current run of the job began at, which
    /// <see cref="StartRunClock" /> writes.
    /// </summary>
    private long runStartTimestamp;

    private int numRefires;

    /// <summary>
    /// What <see cref="JobRunTime" /> answers without consulting the clock: <see cref="TimeSpan.Zero" />
    /// before the run has begun, <see langword="null" /> while it runs, and the measurement once it has
    /// ended. A state of its own would cost the context a field.
    /// </summary>
    private TimeSpan? jobRunTime;

    private const int NotInterrupted = 0;
    private const int InterruptedByCaller = 1;
    private const int InterruptedByShutdown = 2;
    private const int HandedBackForRecovery = 3;
    private const int InterruptedByTimeout = 4;

    /// <summary>
    /// Who first asked for this firing to stop, and whether it was then handed back for recovery: one of
    /// the five constants above. An <see langword="int" /> beside <see cref="numRefires" /> rather than
    /// several flags, so the context is no larger for it.
    /// </summary>
    private int interruption;

    /// <summary>
    /// Published the same way as <see cref="jobDataMap" />, and for the same reason.
    /// </summary>
    private CancellationTokenSource? cancellationTokenSource;

    internal readonly IJob jobInstance;

    /// <summary>
    /// Create a JobExecutionContext with the given context data.
    /// </summary>
    /// <param name="scheduler">The scheduler this firing belongs to.</param>
    /// <param name="firedBundle">What the job store handed back when the trigger fired.</param>
    /// <param name="job">The job instance the factory built for this firing.</param>
    /// <param name="inputSerializer">
    /// What <see cref="JobExecutionContextInputExtensions.GetInput{TInput}" /> and an
    /// <see cref="IJob{TInput}" /> read a stored input with. Quartz hands the scheduler's own; a context
    /// built by hand without one reports a <see cref="SchedulerException" /> if a job asks it for a
    /// stored input, rather than reflecting its way to an answer.
    /// </param>
    /// <remarks>
    /// <see cref="JobRunTime" /> counts from here, on <see cref="TimeProvider.System" />: a context built
    /// by hand is built to be handed to the job straight away.
    /// </remarks>
    public JobExecutionContextImpl(
        IScheduler scheduler,
        TriggerFiredBundle firedBundle,
        IJob job,
        IJobInputSerializer? inputSerializer = null)
        : this(scheduler, firedBundle, job, inputSerializer, TimeProvider.System)
    {
        StartRunClock();
    }

    /// <summary>
    /// Create a JobExecutionContext whose <see cref="JobRunTime" /> is measured on
    /// <paramref name="timeProvider" />, and whose run has not begun.
    /// </summary>
    /// <remarks>
    /// Internal rather than another public overload, so the public surface keeps the one constructor. The
    /// run shell calls <c>StartRunClock</c> just before it calls the job, which keeps the trigger listeners
    /// and the job factory out of the measurement; <see cref="Extensibility.JobExecutionContextBuilder" />
    /// calls it as it builds.
    /// </remarks>
    internal JobExecutionContextImpl(
        IScheduler scheduler,
        TriggerFiredBundle firedBundle,
        IJob job,
        IJobInputSerializer? inputSerializer,
        TimeProvider timeProvider)
    {
        this.scheduler = scheduler;
        this.inputSerializer = inputSerializer;
        this.timeProvider = timeProvider;
        jobRunTime = TimeSpan.Zero;
        trigger = firedBundle.Trigger;
        Calendar = firedBundle.Calendar;
        jobDetail = firedBundle.JobDetail;
        jobInstance = job;
        Recovering = firedBundle.Recovering;
        RetryAttempt = trigger.RetryAttempt;
        FireTimeUtc = firedBundle.FireTimeUtc;
        ScheduledFireTimeUtc = firedBundle.ScheduledFireTimeUtc;
        PreviousFireTimeUtc = firedBundle.PreviousFireTimeUtc;
        NextFireTimeUtc = firedBundle.NextFireTimeUtc;
    }

    /// <summary>
    /// Get a handle to the <see cref="IScheduler" /> instance that fired the
    /// <see cref="IJob" />.
    /// </summary>
    public IScheduler Scheduler => scheduler;

    /// <inheritdoc />
    IJobInputSerializer? IJobInputSource.JobInputSerializer => inputSerializer;

    /// <summary>
    /// Get a handle to the <see cref="ITrigger" /> instance that fired the
    /// <see cref="IJob" />.
    /// </summary>
    public ITrigger Trigger => trigger;

    /// <summary>
    /// Get a handle to the <see cref="ICalendar" /> referenced by the <see cref="ITrigger" />
    /// instance that fired the <see cref="IJob" />.
    /// </summary>
    public ICalendar? Calendar { get; }

    /// <summary>
    /// If the <see cref="IJob" /> is being re-executed because of a 'recovery'
    /// situation, this method will return <see langword="true" />.
    /// </summary>
    public bool Recovering { get; }

    /// <inheritdoc />
    public TriggerKey? RecoveringTriggerKey
    {
        get
        {
            if (Recovering)
            {
                var map = MergedJobDataMap;
                var triggerName = map.GetString(SchedulerConstants.FailedJobOriginalTriggerName)!;
                var triggerGroup = map.GetString(SchedulerConstants.FailedJobOriginalTriggerGroup)!;
                return new TriggerKey(triggerName, triggerGroup);
            }

            return null;
        }
    }

    /// <summary>
    /// Gets the refire count.
    /// </summary>
    /// <value>The refire count.</value>
    /// <remarks>
    /// Written by the run shell as it refires the job, and by
    /// <see cref="Extensibility.JobExecutionContextBuilder.WithRefireCount" /> for a context built by hand.
    /// </remarks>
    public int RefireCount
    {
        get => numRefires;
        internal init => numRefires = value;
    }

    /// <summary>
    /// How many times this occurrence has already been retried under its <see cref="RetryPolicy" />.
    /// </summary>
    /// <remarks>
    /// Taken from the trigger this firing was handed, which is the copy the job store fired: the store
    /// wrote the attempt when it scheduled the retry and read it back when it acquired the trigger, so
    /// this is the count as the store has it and not something the run shell keeps.
    /// <para>
    /// Copied when the context is built rather than read through the trigger, because
    /// <c>ExecutionComplete</c> writes that field on its way out — advancing it on a firing that is
    /// being retried and zeroing it on one that has settled — and it runs before the listeners are
    /// told. Reading it live left <see cref="IJobListener.JobWasExecuted" /> and
    /// <see cref="ITriggerListener.TriggerComplete" /> with the attempt that is about to be made, or
    /// with nothing at all, rather than with the attempt the job just made.
    /// </para>
    /// </remarks>
    public int RetryAttempt { get; }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// For a trigger derived from <see cref="Triggers.TriggerBase" />: its own policy, else its job type's
    /// <see cref="RetryPolicyAttribute" />, else the default of the scheduler that fired it. For any other
    /// trigger, its own policy alone, because only <c>TriggerBase.ExecutionComplete</c> applies an inherited
    /// one. Looked up on each read rather than when the context is built, because only a failed firing
    /// asks: a firing that succeeds pays nothing for it.
    /// </para>
    /// <para>
    /// A context built by hand has no scheduler default, which the run shell hands over as it builds the
    /// context, so it sees the trigger's policy and the job type's.
    /// </para>
    /// </remarks>
    public RetryPolicy? RetryPolicy => trigger is Triggers.TriggerBase
        ? RetryPolicyResolution.Effective(trigger.RetryPolicy, jobDetail, SchedulerDefaultRetryPolicy)
        : trigger.RetryPolicy is { IsNone: false } own ? own : null;

    /// <summary>
    /// The default retry policy of the scheduler running this firing, which the run shell hands over as it
    /// builds the context.
    /// </summary>
    internal RetryPolicy? SchedulerDefaultRetryPolicy { get; init; }

    /// <inheritdoc />
    /// <remarks>
    /// Written once by the run shell, on the thread that ran the job and before any completion
    /// notification goes out, and read by the listeners those notifications reach. An ordinary field
    /// rather than an interlocked one: the write happens-before every read through the awaits the
    /// notifications go through.
    /// </remarks>
    public ExecutionOutcome Outcome { get; private set; } = ExecutionOutcome.Succeeded;

    /// <inheritdoc />
    public bool RetryScheduled { get; private set; }

    /// <summary>
    /// Records how the firing ended, and whether the trigger answered it with another attempt.
    /// </summary>
    /// <remarks>
    /// <see cref="Core.JobRunShell" />'s to call, as <see cref="IncrementRefireCount" /> is: a job or a
    /// listener writing either would be reporting an ending the scheduler did not observe.
    /// </remarks>
    internal void Settle(ExecutionOutcome outcome, bool retryScheduled)
    {
        Outcome = outcome;
        RetryScheduled = retryScheduled;
    }

    /// <summary>
    /// The row the execution history recorded for this firing: an execution, or the misfire row of a veto.
    /// </summary>
    /// <remarks>
    /// One field for the two, since a firing that ran was not vetoed, so a context is eight bytes larger rather
    /// than sixteen. Written by the recorder, before the store hears of the completion, and read by the run
    /// shell to answer a wait for the firing with the row the history holds (#4414).
    /// </remarks>
    private object? recordedRow;

    /// <summary>
    /// The execution row the history recorded for this firing, or <see langword="null" /> when none was.
    /// </summary>
    internal ExecutionHistoryEntry? RecordedExecution
    {
        get => recordedRow as ExecutionHistoryEntry;
        set => recordedRow = value;
    }

    /// <summary>
    /// The misfire row the history recorded for this firing's veto, or <see langword="null" /> when none was.
    /// </summary>
    internal MisfireHistoryEntry? RecordedMisfire
    {
        get => recordedRow as MisfireHistoryEntry;
        set => recordedRow = value;
    }

    /// <summary>
    /// How late the firing's job started, as the run shell measured it: from when this attempt was due
    /// until the job was called, never below zero; or <see langword="null" /> when the firing never ran
    /// through the run shell.
    /// </summary>
    /// <remarks>
    /// The same number <c>quartz.job.execution.start_delay</c> records, measured at the same point and
    /// from the same due time, so the history and the histogram agree. Measured on the first run only: a
    /// refire runs the same firing again at once, and measured from the same due time it would report the
    /// run before it as lateness.
    /// </remarks>
    internal TimeSpan? StartDelay { get; private set; }

    /// <summary>
    /// Records how late the firing's job started, as <see cref="StartDelay" />.
    /// </summary>
    /// <remarks>
    /// <see cref="Core.JobRunShell" />'s to call, as <see cref="Settle" /> is: a job or a listener writing
    /// it would be reporting a lateness the scheduler did not measure.
    /// </remarks>
    internal void RecordStartDelay(TimeSpan startDelay)
    {
        StartDelay = startDelay;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// The latest value is kept by a writer made the first time a firing reports, beside this context
    /// rather than in a field of it: a field would make every firing's context eight bytes larger for
    /// the sake of the jobs that report, and a firing that never reports costs nothing here. The writer
    /// reaches the scheduler's job store through <see cref="Scheduler" />, so a context built by hand,
    /// over a scheduler Quartz did not build, keeps the value and writes it nowhere.
    /// </para>
    /// <para>
    /// Returns at once. The store is written at most once a second, only on a change, off this flow;
    /// the last value reported is always the one written.
    /// </para>
    /// </remarks>
    public void ReportProgress(int percent, string? message = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);

        FireProgressWriter.For(this).Report(percent, message);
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
    /// Data that has to outlive the firing goes into <see cref="IJobDetail.JobDataMap" /> on a job
    /// marked <see cref="PersistJobDataAfterExecutionAttribute" />, which is what a job store writes
    /// back.
    /// </para>
    /// </remarks>
    public JobDataMap MergedJobDataMap
    {
        get
        {
            JobDataMap? current = Volatile.Read(ref jobDataMap);
            if (current is not null)
            {
                return current;
            }

            // Merge into a local and publish the reference only once it is fully populated: the fast
            // path above reads the field without synchronising, so a reference stored first and filled
            // afterwards would let a racing reader see a half-built map.
            // Read without creating either source map: both belong to copies made for this firing,
            // and a map created to be found empty is three objects nobody reads (#3802).
            JobDataMap? jobMap = JobDataMaps.OrNull(jobDetail);
            JobDataMap? triggerMap = JobDataMaps.OrNull(trigger);

            JobDataMap merged = new JobDataMap((jobMap?.Count ?? 0) + (triggerMap?.Count ?? 0));
            if (jobMap is not null)
            {
                foreach (var pair in jobMap)
                {
                    merged[pair.Key] = pair.Value;
                }
            }

            if (triggerMap is not null)
            {
                foreach (var pair in triggerMap)
                {
                    merged[pair.Key] = pair.Value;
                }
            }

            // The first writer wins and a loser drops the copy it built rather than publishing a
            // second one, so every reader of this context still sees one map - which is what makes a
            // value a middleware puts into it visible to the job and to the listeners.
            return Interlocked.CompareExchange(ref jobDataMap, merged, null) ?? merged;
        }
    }

    /// <summary>
    /// Get the <see cref="JobDetail" /> associated with the <see cref="IJob" />.
    /// </summary>
    public IJobDetail JobDetail => jobDetail;

    /// <summary>
    /// Get the instance of the <see cref="IJob" /> that was created for this
    /// execution.
    /// <para>
    /// Note: The Job instance is not available through remote scheduler
    /// interfaces.
    /// </para>
    /// </summary>
    public IJob JobInstance => jobInstance;

    /// <summary>
    /// The actual time the trigger fired. For instance the scheduled time may
    /// have been 10:00:00 but the actual fire time may have been 10:00:03 if
    /// the scheduler was too busy.
    /// </summary>
    /// <returns> Returns the fireTimeUtc.</returns>
    /// <seealso cref="ScheduledFireTimeUtc" />
    public DateTimeOffset FireTimeUtc { get; }

    /// <summary>
    /// The scheduled time the trigger fired for. For instance the scheduled
    /// time may have been 10:00:00 but the actual fire time may have been
    /// 10:00:03 if the scheduler was too busy.
    /// </summary>
    /// <returns> Returns the scheduledFireTimeUtc.</returns>
    /// <seealso cref="FireTimeUtc" />
    public DateTimeOffset? ScheduledFireTimeUtc { get; }

    /// <summary>
    /// Gets the previous fire time.
    /// </summary>
    /// <value>The previous fire time.</value>
    public DateTimeOffset? PreviousFireTimeUtc { get; }

    /// <summary>
    /// Gets the next fire time.
    /// </summary>
    /// <value>The next fire time.</value>
    public DateTimeOffset? NextFireTimeUtc { get; }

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
    /// </remarks>
    public object? Result { get; set; }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Measured on the scheduler's <see cref="TimeProvider" />, from one start timestamp. The run shell
    /// takes it just before it calls the job, through the middleware, and measures to the moment the job
    /// returned or threw, so a read while the job runs and the final value count from the same start on
    /// the same clock.
    /// </para>
    /// <para>
    /// A context built by hand, by <see cref="Extensibility.JobExecutionContextBuilder" /> or the public
    /// constructor, starts its run as it is built, on <see cref="TimeProvider.System" /> unless the builder
    /// was given a clock.
    /// </para>
    /// </remarks>
    public TimeSpan JobRunTime => jobRunTime ?? timeProvider.GetElapsedTime(runStartTimestamp);

    /// <summary>
    /// Begins a run of the job: <see cref="JobRunTime" /> counts from now until <see cref="StopRunClock" />.
    /// </summary>
    /// <remarks>
    /// Called again for each refire, so a refired job's run time is that attempt's alone, as its final
    /// value always was. The start is written before the old measurement is cleared, so a reader on
    /// another thread sees one or the other and never a start that is not this run's.
    /// </remarks>
    internal void StartRunClock()
    {
        runStartTimestamp = timeProvider.GetTimestamp();
        jobRunTime = null;
    }

    /// <summary>
    /// Ends the run <see cref="StartRunClock" /> began, and fixes <see cref="JobRunTime" /> at its length.
    /// </summary>
    internal void StopRunClock()
    {
        jobRunTime = timeProvider.GetElapsedTime(runStartTimestamp);
    }

    /// <summary>
    /// Makes <see cref="CancellationToken" /> cancel when <paramref name="cancellationToken" /> does, as
    /// well as when the firing is interrupted.
    /// </summary>
    /// <remarks>
    /// The context's source is linked to the token rather than replaced by it, because
    /// <see cref="IInterruptableJobExecutionContext.Interrupt" /> has to be able to cancel it.
    /// <see cref="Extensibility.JobExecutionContextBuilder" /> calls this on the context it has just built,
    /// before anybody can have read the token.
    /// </remarks>
    internal void LinkCancellation(CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled)
        {
            cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }
    }

    /// <summary>
    /// Increments the refire count.
    /// </summary>
    /// <remarks>
    /// This and <see cref="StopRunClock" /> record what the scheduler observed while running the job.
    /// <see cref="Core.JobRunShell" /> is the only caller, and a job or listener calling either would be
    /// reporting a fire that never happened.
    /// </remarks>
    internal void IncrementRefireCount()
    {
        Interlocked.Increment(ref numRefires);
    }

    /// <summary>
    /// Returns a <see cref="System.String"/> that represents the current <see cref="System.Object"/>.
    /// </summary>
    /// <returns>
    /// A <see cref="System.String"/> that represents the current <see cref="System.Object"/>.
    /// </returns>
    public override string ToString()
    {
        return
            $"JobExecutionContext: trigger: '{Trigger.Key}' job: '{JobDetail.Key}' fireTimeUtc: '{FireTimeUtc:r}' scheduledFireTimeUtc: '{ScheduledFireTimeUtc:r}' previousFireTimeUtc: '{PreviousFireTimeUtc:r}' nextFireTimeUtc: '{NextFireTimeUtc:r}' recovering: {Recovering} refireCount: {RefireCount}";
    }

    void IInterruptableJobExecutionContext.Interrupt()
    {
        Interrupt(InterruptedByCaller);
    }

    void IInterruptableJobExecutionContext.InterruptForShutdown()
    {
        Interrupt(InterruptedByShutdown);
    }

    /// <summary>
    /// Records who asked first, then cancels: the record is there for the token's callbacks to read. A later
    /// request of any kind changes nothing.
    /// </summary>
    private void Interrupt(int requestedBy)
    {
        Claim(requestedBy);
        CancellationTokenSource.Cancel();
    }

    /// <summary>
    /// Records <paramref name="requestedBy" /> as who asked this firing to stop, unless somebody already has
    /// or the token is already signalled.
    /// </summary>
    /// <remarks>
    /// A token already signalled with nothing recorded was signalled by the token
    /// <see cref="LinkCancellation" /> linked, which was first and stays the answer. A request that races that
    /// token's cancellation may still be recorded: the two arrived together, and either answer is true.
    /// </remarks>
    private void Claim(int requestedBy)
    {
        if (Volatile.Read(ref cancellationTokenSource) is { IsCancellationRequested: true })
        {
            return;
        }

        Interlocked.CompareExchange(ref interruption, requestedBy, NotInterrupted);
    }

    /// <summary>
    /// Whether the first request to cancel this firing came from the scheduler's shutdown rather than
    /// from <see cref="IScheduler.Interrupt(JobKey, CancellationToken)" />, its fire-instance form or a
    /// job timeout.
    /// </summary>
    internal bool CancelledByShutdown => Volatile.Read(ref interruption) is InterruptedByShutdown or HandedBackForRecovery;

    /// <summary>
    /// Whether the run shell handed this firing back for recovery: a shutdown cancelled it, its job
    /// requests recovery, and the store recovers such firings. Read by the execution history, which
    /// records the firing as cancelled with a summary saying so.
    /// </summary>
    internal bool HandedBack => Volatile.Read(ref interruption) == HandedBackForRecovery;

    /// <summary>
    /// Records that the job timeout is what asks this firing to stop, unless something asked first, and
    /// leaves the token alone.
    /// </summary>
    /// <remarks>
    /// The timeout middleware calls this, then interrupts through <see cref="IScheduler.InterruptFireInstance" />
    /// as an operator's interrupt does, so that the job's token, the
    /// <see cref="ISchedulerListener.JobInterrupted(IScheduler, JobKey, string, CancellationToken)" /> notification
    /// and the log stay what they were. That interrupt is a caller's, and this record, made first, outranks it.
    /// Until the token is signalled <see cref="CancellationCause" /> still answers
    /// <see cref="FiringCancellationCause.None" />.
    /// </remarks>
    internal void RecordTimeout() => Claim(InterruptedByTimeout);

    /// <summary>
    /// Why the token was signalled, as <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" />
    /// answers it.
    /// </summary>
    /// <remarks>
    /// The source is read where it is, not through <see cref="CancellationTokenSource" />, so asking does not
    /// build one nobody has cancelled. The token is read before the record: whoever cancels it records first.
    /// </remarks>
    internal FiringCancellationCause CancellationCause
    {
        get
        {
            if (Volatile.Read(ref cancellationTokenSource) is not { IsCancellationRequested: true })
            {
                return FiringCancellationCause.None;
            }

            return Volatile.Read(ref interruption) switch
            {
                InterruptedByCaller => FiringCancellationCause.Interrupt,
                InterruptedByShutdown or HandedBackForRecovery => FiringCancellationCause.Shutdown,
                InterruptedByTimeout => FiringCancellationCause.Timeout,
                _ => FiringCancellationCause.External
            };
        }
    }

    /// <summary>
    /// Records that the run shell is handing this firing back for recovery. Only a firing a shutdown
    /// cancelled can be.
    /// </summary>
    internal void HandBack()
    {
        Interlocked.CompareExchange(ref interruption, HandedBackForRecovery, InterruptedByShutdown);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Never null here, although <see cref="IOperableTrigger.FireInstanceId" /> is: a context exists
    /// only for a firing, and a store writes the id as it hands the trigger over.
    /// </remarks>
    public string FireInstanceId => ((IOperableTrigger) trigger).FireInstanceId!;

    /// <inheritdoc />
    public CancellationToken CancellationToken => CancellationTokenSource.Token;

    /// <summary>
    /// Lazily initializes the <see cref="CancellationTokenSource"/>.
    /// </summary>
    private CancellationTokenSource CancellationTokenSource
    {
        get
        {
            CancellationTokenSource? current = Volatile.Read(ref cancellationTokenSource);
            if (current is not null)
            {
                return current;
            }

            CancellationTokenSource created = new();
            CancellationTokenSource? published = Interlocked.CompareExchange(ref cancellationTokenSource, created, null);
            if (published is null)
            {
                return created;
            }

            // A loser of the race built a source nobody was handed a token from. Released here rather
            // than left to the garbage collector, so that exactly one source per context is ever live
            // - which is what Dispose below assumes.
            created.Dispose();
            return published;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        cancellationTokenSource?.Dispose();
    }
}