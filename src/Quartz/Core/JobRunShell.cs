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

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Quartz.Diagnostics;
using Quartz.Impl;
using Quartz.Impl.Triggers;
using Quartz.Extensibility;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Quartz.Core;

/// <summary>
/// JobRunShell instances are responsible for providing the 'safe' environment
/// for <see cref="IJob" /> s to run in, and for performing all of the work of
/// executing the <see cref="IJob" />, catching ANY thrown exceptions, updating
/// the <see cref="ITrigger" /> with the <see cref="IJob" />'s completion code,
/// etc.
/// <para>
/// A <see cref="JobRunShell" /> instance is created by a <see cref="IJobRunShellFactory" />
/// on behalf of the <see cref="QuartzSchedulerThread" /> which then runs the
/// shell in a thread from the configured thread pool when the
/// scheduler determines that a <see cref="IJob" /> has been triggered.
/// </para>
/// </summary>
/// <seealso cref="IJobRunShellFactory" />
/// <seealso cref="QuartzSchedulerThread" />
/// <seealso cref="IJob" />
/// <seealso cref="ITrigger" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
internal sealed class JobRunShell
{
    private readonly ILogger<JobRunShell> logger;

    private JobExecutionContextImpl? context;
    private QuartzScheduler? qs;
    private readonly IScheduler scheduler;
    private readonly TriggerFiredBundle firedTriggerBundle;

    /// <summary>
    /// The loop that dispatched this firing, and the execution group it counted the firing against, so
    /// that both are given back when the shell is done with it.
    /// </summary>
    /// <remarks>
    /// The loop used to wrap the call to <see cref="Run" /> in a lambda whose finally did this, which
    /// cost a closure, a delegate and a state machine on every firing (#3802). The shell's own outermost
    /// finally is the same point in the same order, and costs none of them. Null when the shell was not
    /// dispatched by a scheduler loop, which is how the tests run one.
    /// </remarks>
    private QuartzSchedulerThread? dispatcher;

    private string? executionGroup;

    /// <summary>
    /// Create a JobRunShell instance with the given settings.
    /// </summary>
    /// <param name="scheduler">The <see cref="IScheduler" /> instance that should be made
    /// available within the <see cref="IJobExecutionContext" />.</param>
    /// <param name="bundle">The firing this shell is to run: its trigger, its job and the times it fired at.</param>
    /// <param name="logger">Logger for this shell, supplied by the factory that creates it.</param>
    public JobRunShell(IScheduler scheduler, TriggerFiredBundle bundle, ILogger<JobRunShell> logger)
    {
        this.scheduler = scheduler;
        firedTriggerBundle = bundle;
        this.logger = logger;
    }

    /// <summary>
    /// Initializes the job execution context with given scheduler and bundle.
    /// </summary>
    /// <remarks>
    /// Job creation via <see cref="IJobFactory.CreateJob"/> is deferred to <see cref="Run"/>
    /// so that AsyncLocal values set during job factory creation flow correctly to <see cref="IJob.Execute"/>.
    /// </remarks>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask Initialize(
        QuartzScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        qs = scheduler;
        return default;
    }

    /// <summary>
    /// Records the loop that dispatched this firing and the execution group it was counted against, so
    /// that <see cref="Run" /> hands both back when it ends however it ends.
    /// </summary>
    internal void DispatchedBy(QuartzSchedulerThread thread, string executionGroup)
    {
        dispatcher = thread;
        this.executionGroup = executionGroup;
    }

    /// <summary>
    /// This method has to be implemented in order that starting of the thread causes the object's
    /// run method to be called in that separately executing thread.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask Run(CancellationToken cancellationToken = default)
    {
        // The firing's identity, announced before anything it does can reach a job store: every lock
        // this firing takes is taken under it, which is what lets a nested acquisition be recognised as
        // the same caller's. The context it runs under is published on this same holder further down,
        // once the job exists — one execution context copy for the firing rather than two (#3802).
        AmbientJobExecution.Holder ambientHolder = AmbientJobExecution.Begin(Guid.NewGuid());

        // No scheduler logging scope is opened here, though this is where one would have to go for a
        // job's own log lines to name the scheduler that fired it. It was written, measured and taken
        // back out: ILogger.BeginScope pushes onto an AsyncLocal, and an AsyncLocal write copies the
        // execution context, so one scope per firing cost 240 bytes and about 130ns of the roughly 960ns
        // a no-op firing takes — 14%, for a firing that does no work at all. The scheduler thread opens
        // the scope once for the lifetime of its loop instead, and the thread pools Quartz ships dispatch
        // through a Task that captures the execution context, so a job inherits it from there at no
        // per-firing cost. What that does not cover is an IThreadPool of somebody else's that does not
        // flow the context.

        // Create the job here (moved from Initialize) so that AsyncLocal values
        // set during IJobFactory.CreateJob flow correctly to IJob.Execute (#1528)
        IJobDetail jobDetail = firedTriggerBundle.JobDetail;

        try
        {
            // Read the factory once: the scope handed out by CreateJob must be returned to the same
            // factory, even if QuartzScheduler.JobFactory is swapped while this job is in flight.
            IJobFactory jobFactory = qs!.JobFactory;
            JobScope jobScope;
            try
            {
                jobScope = await jobFactory.CreateJob(firedTriggerBundle, scheduler, cancellationToken).ConfigureAwait(false);

                if (jobScope.Job is null)
                {
                    Throw.SchedulerException(
                        $"Job factory {jobFactory.GetType().FullName} returned an empty JobScope for job '{jobDetail.Key}'. "
                        + "A factory must build its result with the JobScope constructor rather than returning default.");
                }
            }
            catch (SchedulerException se)
            {
                // The factory said what went wrong; the exception handed to listeners adds which trigger
                // and which firing it went wrong for, which the message text alone never carried.
                JobInstantiationException failure = new JobInstantiationException(se.Message, firedTriggerBundle, se);
                await qs!.NotifySchedulerListenersError(
                    ErrorFor(firedTriggerBundle, $"An error occurred instantiating job to be executed. job='{jobDetail.Key}'", failure),
                    cancellationToken).ConfigureAwait(false);

                IOperableTrigger errorTrigger = (IOperableTrigger) firedTriggerBundle.Trigger;
                SchedulerInstruction instruction = se.InnerException is ObjectDisposedException or OperationCanceledException
                    ? SchedulerInstruction.NoInstruction
                    : SchedulerInstruction.SetAllJobTriggersError;

                // NotExecuted: the occurrence never happened, so no continuation waiting on this trigger is
                // settled by it. It keeps waiting for a firing that does. A wait for the firing ends here,
                // told why the job never ran.
                await CompleteFiring(
                    CompletionContext(errorTrigger, jobDetail, instruction, ExecutionOutcome.NotExecuted, failure),
                    firing: null,
                    jobException: null,
                    notExecutedBecause: failure.Message,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception e)
            {
                await NotifyInstantiationFailed(e).ConfigureAwait(false);
                return;
            }

            // Everything past this point runs inside the try/finally, so that a job the factory has
            // already handed us is returned to it even if we never get as far as executing it.
            IDisposable? ambient = null;
            try
            {
                try
                {
                    context = new JobExecutionContextImpl(scheduler, firedTriggerBundle, jobScope.Job, qs.resources.JobInputSerializer, qs.resources.TimeProvider)
                    {
                        SchedulerDefaultRetryPolicy = qs.resources.DefaultRetryPolicy
                    };
                }
                catch (Exception e)
                {
                    await NotifyInstantiationFailed(e).ConfigureAwait(false);
                    return;
                }

                // The firing becomes ambient here, which is the earliest it can: the execution context
                // takes the job instance, so it does not exist while the job is being built. Set in this
                // method rather than in a called one, because an async method restores the caller's
                // execution context when it returns and would take the value with it (#1528). Everything
                // from the listener notifications below to the job factory being handed the job back
                // therefore reads it, and nothing outside this firing can.
                ambient = ambientHolder.Enter(context);

                IOperableTrigger trigger = (IOperableTrigger) context!.Trigger;
                do
                {
                    // What the job, or a middleware, threw: the one thing the trigger's directives and its
                    // retry policy answer.
                    JobExecutionException? thrown = null;

                    // Whether the job stopped because its firing was interrupted rather than because it
                    // finished. Without it an interrupted job is indistinguishable from one that returned:
                    // the OperationCanceledException is swallowed, so ExecutionComplete, the listeners and
                    // the store would all be told the occurrence succeeded.
                    bool cancelled = false;

                    // notify job & trigger listeners...
                    SchedulerInstruction instructionCode;
                    try
                    {
                        if (!await NotifyListenersBeginning(context, cancellationToken).ConfigureAwait(false))
                        {
                            await NotifyFinalizedIfDone(qs, context, cancellationToken).ConfigureAwait(false);

                            // NotExecuted: a listener abandoned the firing before the job ran, so the
                            // occurrence did not happen and settles no continuation waiting on this trigger.
                            await CompleteFiring(
                                CompletionContext(trigger, jobDetail, SchedulerInstruction.NoInstruction, ExecutionOutcome.NotExecuted, exception: null),
                                context,
                                jobException: null,
                                notExecutedBecause: ListenerAbandonedTheFiring,
                                cancellationToken).ConfigureAwait(false);
                            break;
                        }
                    }
                    catch (VetoedException)
                    {
                        try
                        {
                            instructionCode = trigger.ExecutionComplete(context, result: null);
                            await CompleteFiring(
                                CompletionContext(trigger, jobDetail, instructionCode, ExecutionOutcome.Vetoed, exception: null),
                                context,
                                jobException: null,
                                notExecutedBecause: null,
                                cancellationToken).ConfigureAwait(false);

                            // Even if trigger got vetoed, we still needs to check to see if it's the trigger's finalized run or not.
                            if (!trigger.MayFireAgain)
                            {
                                await qs.NotifySchedulerListenersFinalized(context.Trigger, cancellationToken).ConfigureAwait(false);
                            }
                        }
                        catch (SchedulerException se)
                        {
                            string msg = $"Error during veto of Job {context.JobDetail.Key}: couldn't finalize execution.";
                            await qs.NotifySchedulerListenersError(ErrorFor(context, msg, se), cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    }

                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.JobExecuting(jobDetail.Key);
                    }

                    // The run begins here, on the context, so that JobRunTime read by the job while it runs
                    // counts from the same timestamp, on the same clock, as the value it ends with. It ends
                    // as the job returns or throws, before an error is reported to anybody.
                    TimeProvider timeProvider = qs.resources.TimeProvider;
                    context.StartRunClock();

                    StartedActivity activity = QuartzActivitySource.StartJobExecute(context, timeProvider);

                    // How late the firing's job started: from when the store says this attempt was due until the
                    // middleware, or the job, is called, so everything that held the firing back is in it. Read
                    // from the clock once, and that one reading is both the histogram's sample and the history
                    // row's delay. The first run only: a refire runs the same firing again at once, and measured
                    // from the same due time it would report the run before it as lateness, so the firing's
                    // one row keeps its first run's delay.
                    TimeSpan? startDelay = null;
                    if (context.RefireCount == 0)
                    {
                        startDelay = Meters.MeasureStartDelay(firedTriggerBundle.DueTimeUtc, context, timeProvider);
                        context.RecordStartDelay(startDelay.Value);
                    }

                    // The execution's instruments start here, the start delay among them.
                    Instrumentation instrumentation = qs.resources.Meters.StartJobExecute(context, startDelay);

                    // A job timeout given as data is the timeout middleware's to enforce, and it can reach a
                    // scheduler that never registered it: said once, not ignored (#4560).
                    if (!qs.resources.EnforcesJobTimeouts)
                    {
                        qs.ReportJobTimeoutNotEnforced(context.Trigger, context.JobDetail);
                    }

                    // Execute the job, through this scheduler's middleware when it has any. Inside the
                    // activity and the instrumentation above, so what a middleware costs is part of what the
                    // firing cost, and outside the classification below, so an exception a middleware throws
                    // is treated exactly as one the job threw.
                    try
                    {
                        JobExecutionDelegate? pipeline = qs.resources.JobExecutionPipeline;
                        ValueTask execution = pipeline is null
                            ? jobScope.Job.Execute(context, context.CancellationToken)
                            : pipeline(context, context.CancellationToken);

                        await execution.ConfigureAwait(false);
                        context.StopRunClock();
                    }
                    catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                    {
                        context.StopRunClock();
                        cancelled = true;
                        logger.JobCancelled(jobDetail.Key);
                    }
                    catch (JobExecutionException jee)
                    {
                        context.StopRunClock();
                        jee.JobDetail = jobDetail;
                        jee.ThrownByJob = true;
                        thrown = jee;
                        logger.JobThrewJobExecutionException(jobDetail.Key, jee);
                    }
                    catch (Exception e)
                    {
                        context.StopRunClock();
                        logger.JobThrewUnhandledException(jobDetail.Key, e);
                        SchedulerException se = new JobExecutionProcessException(context, e);
                        await qs.NotifySchedulerListenersError(
                            ErrorFor(context, $"Job {context.JobDetail.Key} threw an exception.", se),
                            cancellationToken).ConfigureAwait(false);
                        thrown = new JobExecutionException(se);
                        thrown.JobDetail = jobDetail;
                    }

                    // How the firing ended, worked out once and used by every exit below: the result its
                    // history row records decides it, so the listeners, the store's continuations, a wait,
                    // the span and the duration histogram all say what the history says (#4503). A job that
                    // reported a failure without throwing failed, as one that threw did. It says what
                    // happened and nothing else: a job that ran and threw failed, whether or not the
                    // trigger then asked for another attempt. Whether that failure is the occurrence's
                    // last word is the instruction's to say, and SchedulerInstruction.RetryTrigger is
                    // what says it is not — which is why every store skips settling continuations on
                    // that instruction rather than on the outcome.
                    IJobRunReport? report = context.Result as IJobRunReport;
                    JobRunResult result = JobRunClassifier.ResultOf(cancelled, report, thrown);
                    ExecutionOutcome outcome = JobRunClassifier.OutcomeOf(result);

                    // What the listeners, the span, the histogram and the store are handed: what was thrown,
                    // or, for a failure the job reported, a JobExecutionException with the summary as its
                    // message around a JobReportedFailureException that was never thrown. A listener that
                    // tests the exception it is handed sees the failure. Built only for a reported failure,
                    // so a run that succeeded allocates nothing here.
                    JobExecutionException? jobExEx = thrown
                        ?? (result == JobRunResult.Failed ? JobExecutionException.FromReport(report!, jobDetail) : null);

                    // A firing the shutdown cancelled, of a job that asked to be recovered, on a store set to
                    // recover such firings: the store stores a recovery trigger for it rather than completing
                    // it, and moves what awaits it onto that trigger (#4014). Decided here, before any
                    // listener hears of the firing, so that the execution history can say so. Still a
                    // cancellation in every other respect: the outcome, the span and the instruction are the
                    // ones it always had.
                    bool handBack = cancelled
                                    && context.CancelledByShutdown
                                    && jobDetail.RequestsRecovery
                                    && qs.resources.RecoverFiringsCancelledByShutdown;
                    if (handBack)
                    {
                        context.HandBack();
                    }

                    activity.Stop(timeProvider, outcome, context.Result, jobExEx, qs.resources.RecordExceptionSpanEvents);
                    instrumentation.EndJobExecute(context.JobRunTime, outcome, context.Result, jobExEx);

                    instructionCode = SchedulerInstruction.NoInstruction;

                    // update the trigger — must happen before listener notifications
                    // so we know whether to refire (and skip notifications) or complete. It is handed what
                    // was thrown and nothing else: the directives and the retry policy answer a throw, and a
                    // failure the job reported is a verdict it reached, which no policy retries.
                    try
                    {
                        instructionCode = trigger.ExecutionComplete(context, thrown);
                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.TriggerInstructionDecided(instructionCode);
                        }

                        if (instructionCode == SchedulerInstruction.RetryTrigger)
                        {
                            // Reported at Information, unlike the instruction itself: a job that keeps
                            // failing and retrying is the thing an operator wants in the log without
                            // turning Debug on, and the retry instant is what tells them when to look.
                            // The policy the firing was retried under, which is the trigger's own only
                            // when it has one: a job type's or the scheduler's is never on the trigger.
                            if (logger.IsEnabled(LogLevel.Information))
                            {
                                logger.TriggerRetryScheduled(
                                    trigger.Key,
                                    trigger.RetryAttempt,
                                    AppliedRetryPolicy(trigger)?.MaxAttempts ?? 0,
                                    trigger.NextFireTimeUtc.GetValueOrDefault());
                            }

                            qs.resources.Meters.TriggerRetryScheduled(qs.resources.Name, qs.resources.InstanceId, trigger);
                        }
                    }
                    catch (Exception e)
                    {
                        // If this happens, there's a bug in the trigger...
                        SchedulerException se = new SchedulerException("Trigger threw an unhandled exception.", e);
                        await qs.NotifySchedulerListenersError(
                            ErrorFor(context, "Please report this error to the Quartz developers.", se),
                            cancellationToken).ConfigureAwait(false);
                    }

                    // re-Execute job — skip listener notifications so that listeners like
                    // JobChainingJobListener don't see intermediate refire attempts as completions (#663)
                    if (instructionCode == SchedulerInstruction.ReExecuteJob)
                    {
                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.TriggerRefiring();
                        }
                        context.IncrementRefireCount();
                        continue;
                    }

                    // Published on the context before any completion notification goes out, so that a
                    // job listener's JobWasExecuted and a trigger listener's TriggerComplete can read
                    // how the firing ended and whether the occurrence is finished - which until now
                    // only the trigger listener could work out, by comparing the instruction it was
                    // handed against RetryTrigger.
                    context.Settle(outcome, instructionCode == SchedulerInstruction.RetryTrigger);

                    // A firing that reported progress stops writing it here, and the job listeners hear
                    // the last report now if they have not yet: every JobProgressChanged of the firing is
                    // over before its JobWasExecuted begins. A firing that never reported has no writer,
                    // and costs one table lookup.
                    FireProgressWriter? progressWriter = FireProgressWriter.Find(context);
                    if (progressWriter is not null)
                    {
                        await progressWriter.Complete().ConfigureAwait(false);
                    }

                    // notify all job listeners
                    if (!await NotifyJobListenersComplete(qs, context, jobExEx, cancellationToken).ConfigureAwait(false))
                    {
                        await NotifyFinalizedIfDone(qs, context, cancellationToken).ConfigureAwait(false);
                        await CompleteFiring(
                            CompletionContext(trigger, jobDetail, instructionCode, outcome, jobExEx, handBack),
                            context,
                            jobExEx,
                            notExecutedBecause: null,
                            cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    // The occurrence failed for the last time: the trigger applied a policy — its own,
                    // its job type's or the scheduler's — the job threw, and the trigger is not trying
                    // again. Between the two completion notifications, so a listener hearing it has
                    // already had JobWasExecuted for the same firing and has not yet had TriggerComplete.
                    // A failure the job reported applied no policy, so it exhausts none, whatever a
                    // trigger of somebody else's says it would have applied.
                    if (thrown is not null
                        && instructionCode != SchedulerInstruction.RetryTrigger
                        && ExhaustedRetryPolicy(trigger, context) is { } spentPolicy)
                    {
                        await NotifyRetriesExhausted(qs, context, thrown, spentPolicy, cancellationToken).ConfigureAwait(false);
                    }

                    // notify all trigger listeners
                    if (!await NotifyTriggerListenersComplete(qs, context, instructionCode, cancellationToken).ConfigureAwait(false))
                    {
                        await NotifyFinalizedIfDone(qs, context, cancellationToken).ConfigureAwait(false);
                        await CompleteFiring(
                            CompletionContext(trigger, jobDetail, instructionCode, outcome, jobExEx, handBack),
                            context,
                            jobExEx,
                            notExecutedBecause: null,
                            cancellationToken).ConfigureAwait(false);
                        break;
                    }

                    await CompleteFiring(
                        CompletionContext(trigger, jobDetail, instructionCode, outcome, jobExEx, handBack),
                        context,
                        jobExEx,
                        notExecutedBecause: null,
                        cancellationToken).ConfigureAwait(false);

                    break;
                } while (true);
            }
            finally
            {
                try
                {
                    await jobFactory.ReturnJob(jobScope, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // Run is handed to the thread pool and nobody awaits it, so letting this escape would
                    // lose it entirely. Report it and carry on to the context disposal below.
                    await qs.NotifySchedulerListenersError(
                        ErrorFor(
                            firedTriggerBundle,
                            $"An error occurred returning job to the job factory. job='{jobDetail.Key}'",
                            new SchedulerException($"Problem returning job '{jobDetail.Key}' to the job factory: {e.Message}", e)),
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    // Cleared before the context is disposed, and cleared for every flow that captured it
                    // rather than only this one — so work a job left running reads nothing rather than a
                    // context whose scope has gone and whose cancellation handle is about to.
                    ambient?.Dispose();
                    context?.Dispose();
                }
            }
        }
        finally
        {
            // The firing stops being in flight here, whichever way the shell ended - including the
            // paths above that give up before the job is ever built. The loop that dispatched it
            // counted it against its execution group and against the scheduler's in-flight tally
            // before handing it over, and this is where both are given back.
            dispatcher?.ExecutionFinished(executionGroup!);
        }

        async ValueTask NotifyInstantiationFailed(Exception e)
        {
            SchedulerException se = new JobInstantiationException($"Problem instantiating type '{jobDetail.JobType.FullName}': {e.Message}", firedTriggerBundle, e);
            await qs!.NotifySchedulerListenersError(
                ErrorFor(firedTriggerBundle, $"An error occurred instantiating job to be executed. job='{jobDetail.Key}', message='{e.Message}'", se),
                cancellationToken).ConfigureAwait(false);

            IOperableTrigger errorTrigger = (IOperableTrigger) firedTriggerBundle.Trigger;
            SchedulerInstruction instruction = e is ObjectDisposedException or OperationCanceledException
                ? SchedulerInstruction.NoInstruction
                : SchedulerInstruction.SetAllJobTriggersError;

            // NotExecuted, as in the factory failure above: there was no occurrence to settle anything.
            await CompleteFiring(
                CompletionContext(errorTrigger, jobDetail, instruction, ExecutionOutcome.NotExecuted, se),
                firing: null,
                jobException: null,
                notExecutedBecause: se.Message,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a wait is told of a firing a listener abandoned before its job ran.
    /// </summary>
    private const string ListenerAbandonedTheFiring =
        "A trigger or job listener failed as the firing began, so the firing was abandoned before the job ran.";

    /// <summary>
    /// Hands the store a firing's completion, and answers whoever waits for the firing once the store has it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every exit of a firing that completes it in the store comes through here. The waits on the trigger are
    /// settled just before the store call and released just after it, in a <c>finally</c>: see
    /// <see cref="FiringWatches" />. An attempt the trigger answers with another one, and a firing handed back
    /// for recovery, settle nothing, because the occurrence goes on.
    /// </para>
    /// <para>
    /// With nobody waiting it costs one volatile read and allocates nothing: the answer is only built for a
    /// key somebody waits on.
    /// </para>
    /// </remarks>
    /// <param name="completion">What the store is told.</param>
    /// <param name="firing">The firing's context, or <see langword="null" /> when the job was never built.</param>
    /// <param name="jobException">
    /// What the job listeners were handed: what the job threw, the account of a failure it reported, or
    /// <see langword="null" />.
    /// </param>
    /// <param name="notExecutedBecause">Why the job never ran, for a firing that did not run.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private ValueTask CompleteFiring(
        TriggeredJobCompleteContext completion,
        JobExecutionContextImpl? firing,
        JobExecutionException? jobException,
        string? notExecutedBecause,
        CancellationToken cancellationToken)
    {
        FiringWatches watches = qs!.FiringWatches;
        if (!watches.Any
            || completion.Instruction == SchedulerInstruction.RetryTrigger
            || completion.HandBackForRecovery)
        {
            return Store(qs, completion, cancellationToken);
        }

        return CompleteWatched(watches, completion, firing, jobException, notExecutedBecause, cancellationToken);
    }

    private async ValueTask CompleteWatched(
        FiringWatches watches,
        TriggeredJobCompleteContext completion,
        JobExecutionContextImpl? firing,
        JobExecutionException? jobException,
        string? notExecutedBecause,
        CancellationToken cancellationToken)
    {
        FiringWatches.Settling? settling = watches.Settle(completion.Trigger.Key);
        if (settling is null)
        {
            await Store(qs!, completion, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            try
            {
                settling.Result = Answer(completion, firing, jobException, notExecutedBecause);
            }
            catch (Exception e)
            {
                // Building the answer must never cost the firing its completion: the wait is told how the firing
                // ended without the row, and the error is reported as any other of the firing's is.
                settling.Result = new FiringResult
                {
                    TriggerKey = completion.Trigger.Key,
                    Status = FiringWaitStatus.Ended,
                    Outcome = completion.Outcome
                };

                await qs!.NotifySchedulerListenersError(
                    ErrorFor(
                        firedTriggerBundle,
                        $"Could not build the answer to a wait for the firing of trigger '{completion.Trigger.Key}'; it is answered without its history row.",
                        new SchedulerException("Building the answer to a wait for a firing failed.", e)),
                    cancellationToken).ConfigureAwait(false);
            }

            await Store(qs!, completion, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            watches.Release(settling);
        }
    }

    /// <summary>
    /// The store call for a firing that is over: the veto's and the completion's are one call, told apart.
    /// </summary>
    private static ValueTask Store(QuartzScheduler qs, TriggeredJobCompleteContext completion, CancellationToken cancellationToken)
    {
        return completion.Outcome == ExecutionOutcome.Vetoed
            ? qs.NotifyJobStoreJobVetoed(completion, cancellationToken)
            : qs.NotifyJobStoreJobComplete(completion, cancellationToken);
    }

    /// <summary>
    /// What a wait for the firing is answered with: the row the history recorded, or the one it would record.
    /// </summary>
    private FiringResult Answer(
        TriggeredJobCompleteContext completion,
        JobExecutionContextImpl? firing,
        JobExecutionException? jobException,
        string? notExecutedBecause)
    {
        ExecutionOutcome outcome = completion.Outcome;
        return outcome switch
        {
            ExecutionOutcome.NotExecuted => new FiringResult
            {
                TriggerKey = completion.Trigger.Key,
                Status = FiringWaitStatus.Ended,
                Outcome = outcome,
                Message = notExecutedBecause
            },
            ExecutionOutcome.Vetoed => new FiringResult
            {
                TriggerKey = completion.Trigger.Key,
                Status = FiringWaitStatus.Ended,
                Outcome = outcome,
                Misfire = firing is null
                    ? null
                    : firing.RecordedMisfire ?? ExecutionHistoryEntries.Vetoed(firing, qs!.resources.TimeProvider.GetUtcNow())
            },
            _ => new FiringResult
            {
                TriggerKey = completion.Trigger.Key,
                Status = FiringWaitStatus.Ended,
                Outcome = outcome,
                Execution = firing is null
                    ? null
                    : firing.RecordedExecution ?? ExecutionHistoryEntries.Execution(firing, jobException, logger, entryId: null)
            }
        };
    }

    /// <summary>
    /// What the job store is told about a firing that is over.
    /// </summary>
    private static TriggeredJobCompleteContext CompletionContext(
        IOperableTrigger trigger,
        IJobDetail jobDetail,
        SchedulerInstruction instruction,
        ExecutionOutcome outcome,
        Exception? exception,
        bool handBack = false)
    {
        return new TriggeredJobCompleteContext
        {
            Trigger = trigger,
            JobDetail = jobDetail,
            Instruction = instruction,
            Outcome = outcome,
            Exception = exception,
            HandBackForRecovery = handBack
        };
    }

    private async ValueTask<bool> NotifyListenersBeginning(
        JobExecutionContextImpl ctx,
        CancellationToken cancellationToken = default)
    {
        bool vetoed;

        // notify all trigger listeners
        try
        {
            vetoed = await qs!.NotifyTriggerListenersFired(ctx, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException se)
        {
            var msg = $"Unable to notify TriggerListener(s) while firing trigger (Trigger and Job will NOT be fired!). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
            await qs!.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (vetoed)
        {
            // Settled before the job listeners hear of the veto, as a completion is settled before they
            // hear of it, so JobExecutionVetoed reads Vetoed rather than the Succeeded nothing has
            // replaced yet.
            ctx.Settle(ExecutionOutcome.Vetoed, retryScheduled: false);

            try
            {
                StartedActivity activity = QuartzActivitySource.StartJobVeto(ctx);
                try
                {
                    await qs.NotifyJobListenersWasVetoed(ctx, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    activity.Stop();
                }
            }
            catch (SchedulerException se)
            {
                var msg = $"Unable to notify JobListener(s) of vetoed execution while firing trigger (Trigger and Job will NOT be fired!). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
                await qs.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);
            }
            throw new VetoedException(this);
        }

        // notify all job listeners
        try
        {
            await qs.NotifyJobListenersToBeExecuted(ctx, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException se)
        {
            string msg = $"Unable to notify JobListener(s) of Job to be executed: (Job will NOT be executed!). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
            await qs.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);

            return false;
        }

        return true;
    }

    private static async ValueTask<bool> NotifyJobListenersComplete(QuartzScheduler qs,
        JobExecutionContextImpl ctx,
        JobExecutionException? jobExEx,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await qs.NotifyJobListenersWasExecuted(ctx, jobExEx, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException se)
        {
            string msg = $"Unable to notify JobListener(s) of Job that was executed: (error will be ignored). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
            await qs.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);

            return false;
        }

        return true;
    }

    /// <summary>
    /// The policy the trigger applied to the failure it has just been told about, or
    /// <see langword="null" /> when none applied.
    /// </summary>
    /// <remarks>
    /// Read from the trigger rather than from <see cref="IJobExecutionContext.RetryPolicy" />, which says
    /// what <em>would</em> apply: only <see cref="TriggerBase.ExecutionComplete" /> applies a job type's or
    /// the scheduler's policy, so a trigger that decides its completions some other way — one of somebody
    /// else's, or a subclass that overrides it without calling the base — applied its own policy at most.
    /// </remarks>
    internal static RetryPolicy? AppliedRetryPolicy(IOperableTrigger trigger)
    {
        if (trigger is TriggerBase { RetryPolicyDecided: true } decided)
        {
            return decided.AppliedRetryPolicy;
        }

        return trigger.RetryPolicy is { IsNone: false } own ? own : null;
    }

    /// <summary>
    /// The policy an occurrence that failed for the last time gave up under, or <see langword="null" />
    /// when there is nothing to announce.
    /// </summary>
    /// <remarks>
    /// An inherited policy whose retry found no room before the next occurrence or the end time has not
    /// run out of anything: the job type or the scheduler supplied a policy without knowing the trigger's
    /// schedule, so the occurrence settles quietly — logged at Debug, with no notification, no counter and
    /// nothing for <c>PauseTriggerWhenRetriesExhausted</c> to pause. A trigger's own policy was chosen for
    /// its schedule, and keeps announcing it.
    /// </remarks>
    private RetryPolicy? ExhaustedRetryPolicy(IOperableTrigger trigger, JobExecutionContextImpl ctx)
    {
        RetryPolicy? applied = AppliedRetryPolicy(trigger);
        if (applied is not null && trigger is TriggerBase { AppliedRetryPolicyInherited: true, RetryDeclinedForRoom: true })
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.InheritedRetryHadNoRoom(trigger.Key, ctx.RetryAttempt, applied.MaxAttempts);
            }

            return null;
        }

        return applied;
    }

    /// <summary>
    /// Announces, once, that a failed occurrence has run out of retries.
    /// </summary>
    /// <remarks>
    /// A supplementary signal rather than a gate, so a listener that throws here is reported the way
    /// every other listener failure is and the firing carries on to its completion notifications: the
    /// occurrence is over either way, and skipping <see cref="ITriggerListener.TriggerComplete" />
    /// because an extra notification failed would lose the one every listener already relies on.
    /// </remarks>
    private async ValueTask NotifyRetriesExhausted(
        QuartzScheduler qs,
        JobExecutionContextImpl ctx,
        JobExecutionException exception,
        RetryPolicy policy,
        CancellationToken cancellationToken)
    {
        // Information, as the scheduling of a retry is: an operator watching a job limp along on its
        // retries wants to see the moment it stopped limping without turning Debug on.
        logger.TriggerRetriesExhausted(ctx.Trigger.Key, ctx.RetryAttempt, policy.MaxAttempts, exception);

        try
        {
            await qs.NotifyTriggerListenersRetriesExhausted(ctx, exception, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException se)
        {
            string msg = $"Unable to notify TriggerListener(s) that the retries of an occurrence were exhausted: (error will be ignored). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
            await qs.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);
        }
    }

    private static ValueTask<bool> NotifyTriggerListenersComplete(QuartzScheduler qs,
        JobExecutionContextImpl ctx,
        SchedulerInstruction instructionCode,
        CancellationToken cancellationToken = default)
    {
        // check if we can do quick path
        if (ctx.Trigger.MayFireAgain)
        {
            try
            {
                var task = qs.NotifyTriggerListenersComplete(ctx, instructionCode, cancellationToken);
                return task.IsCompletedSuccessfully ? new ValueTask<bool>(true) : DoNotify(task, qs, ctx, cancellationToken);
            }
            catch (SchedulerException se)
            {
                return NotifyError(se, qs, ctx, cancellationToken);
            }
        }

        return NotifyAwaited(qs, ctx, instructionCode, cancellationToken);

        static async ValueTask<bool> NotifyAwaited(QuartzScheduler qs,
            JobExecutionContextImpl ctx,
            SchedulerInstruction instructionCode,
            CancellationToken cancellationToken)
        {
            await DoNotify(qs.NotifyTriggerListenersComplete(ctx, instructionCode, cancellationToken), qs, ctx, cancellationToken).ConfigureAwait(false);
            await qs.NotifySchedulerListenersFinalized(ctx.Trigger, cancellationToken).ConfigureAwait(false);

            return true;
        }

        static async ValueTask<bool> DoNotify(ValueTask t,
            QuartzScheduler qs,
            JobExecutionContextImpl ctx,
            CancellationToken cancellationToken)
        {
            try
            {
                await t.ConfigureAwait(false);
                return true;
            }
            catch (SchedulerException se)
            {
                return await NotifyError(se, qs, ctx, cancellationToken).ConfigureAwait(false);
            }
        }

        static async ValueTask<bool> NotifyError(SchedulerException se,
            QuartzScheduler qs,
            JobExecutionContextImpl ctx,
            CancellationToken cancellationToken)
        {
            string msg = $"Unable to notify TriggerListener(s) of Job that was executed: (error will be ignored). trigger= {ctx.Trigger.Key} job= {ctx.JobDetail.Key}";
            await qs.NotifySchedulerListenersError(ErrorFor(ctx, msg, se), cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>
    /// Announces that the trigger has fired for the last time, when it has.
    /// </summary>
    /// <remarks>
    /// Every way out of a firing has to do this, the ones a failed listener cut short included: a
    /// trigger whose last firing was abandoned is as finished as one whose last firing ran, and a
    /// scheduler listener told only about the tidy paths would go on believing the trigger is still
    /// there. The veto path says it in its own words, because the message it reports a failure with
    /// names the veto.
    /// </remarks>
    private static async ValueTask NotifyFinalizedIfDone(
        QuartzScheduler qs,
        JobExecutionContextImpl ctx,
        CancellationToken cancellationToken)
    {
        if (ctx.Trigger.MayFireAgain)
        {
            return;
        }

        try
        {
            await qs.NotifySchedulerListenersFinalized(ctx.Trigger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            SchedulerException se = new SchedulerException("Error notifying scheduler listeners of finalized trigger.", e);
            await qs.NotifySchedulerListenersError(
                ErrorFor(ctx, "Error notifying scheduler listeners of finalized trigger.", se),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The error context for a failure inside this firing, taken from the bundle the store fired.
    /// </summary>
    /// <remarks>
    /// Used before the execution context exists — a job that could not be built has no context, but the
    /// trigger, the job and the fire instance are all known regardless.
    /// </remarks>
    private static SchedulerErrorContext ErrorFor(TriggerFiredBundle bundle, string message, SchedulerException exception)
    {
        return new SchedulerErrorContext
        {
            Message = message,
            Exception = exception,
            TriggerKey = bundle.Trigger.Key,
            JobKey = bundle.JobDetail.Key,
            FireInstanceId = bundle.Trigger.FireInstanceId,
        };
    }

    /// <summary>
    /// The error context for a failure inside this firing, taken from the execution context.
    /// </summary>
    private static SchedulerErrorContext ErrorFor(JobExecutionContextImpl context, string message, SchedulerException exception)
    {
        return new SchedulerErrorContext
        {
            Message = message,
            Exception = exception,
            TriggerKey = context.Trigger.Key,
            JobKey = context.JobDetail.Key,
            FireInstanceId = context.FireInstanceId,
        };
    }

    internal sealed class VetoedException : Exception
    {
        public VetoedException(JobRunShell shell)
        {
            EnclosingInstance = shell;
        }

        public JobRunShell EnclosingInstance { get; }
    }
}