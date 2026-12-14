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

using Microsoft.Extensions.Logging;

using Quartz.Diagnostics;
using Quartz.Impl;
using Quartz.Util;

namespace Quartz.Core;

/// <summary>
/// Bounds how long a firing may run: when the budget is spent the firing is interrupted, and the
/// overrun is reported as the job's own failure.
/// </summary>
/// <remarks>
/// <para>
/// <strong>It interrupts the firing rather than cancelling a token of its own.</strong> A middleware
/// that made a linked <see cref="CancellationTokenSource" /> and handed <em>that</em> token to
/// <c>next</c> would break the rule <see cref="IJobExecutionMiddleware" /> states: the job's
/// <c>Execute</c> parameter would stop being
/// <see cref="IJobExecutionContext.CancellationToken" />, so a job reading the context would watch the
/// wrong one — and the run shell classifies a cancellation by asking whether the <em>context's</em>
/// token was signalled, so the resulting <see cref="OperationCanceledException" /> would be reported as
/// an unhandled failure with a <c>SchedulerError</c> behind it. Going through the public
/// <see cref="IScheduler.InterruptFireInstance" /> cancels the context's own source, which is the same
/// thing an operator's interrupt does, so everything downstream — the token the job holds, the
/// <see cref="ISchedulerListener.JobInterrupted(IScheduler, JobKey, string, CancellationToken)" /> notification, the log — behaves as it always has.
/// Just before it, the context Quartz built is told the timeout is what asks, so
/// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> answers
/// <see cref="FiringCancellationCause.Timeout" /> from the moment the token is signalled, rather than the
/// <see cref="FiringCancellationCause.Interrupt" /> that interrupt would record (#4587).
/// </para>
/// <para>
/// <strong>It then rethrows, because an interrupt on its own is success-shaped.</strong> The run shell
/// treats an <see cref="OperationCanceledException" /> whose context token was signalled as a
/// cancellation rather than a failure: no <see cref="JobExecutionException" /> reaches
/// <see cref="IJobListener.JobWasExecuted" />, the trigger advances as though the job had finished, and
/// a retry policy is never consulted. That is right for an operator who asked a job to stop, and wrong
/// for a job that ran out of time. So the middleware raises a <see cref="JobExecutionException" /> of
/// its own naming the budget, which makes a timeout a failure like any other: listeners see it, the
/// trigger's <c>RetryPolicy</c> decides what happens next, and the log says which job overran. Its cause
/// is a <see cref="JobTimeoutException" /> carrying the budget, over the job's own
/// <see cref="OperationCanceledException" /> when it threw one, so a timeout is recognisable by type, and
/// what names a failure (<c>error.type</c>, the history) names the timeout. The same shape is raised
/// whether the job stopped or swallowed its cancellation and returned.
/// </para>
/// <para>
/// An exception the job threw that is <em>not</em> a cancellation is left alone even when the budget
/// had expired, because it says more about what went wrong than the timeout does; the overrun is
/// logged either way.
/// </para>
/// <para>
/// A budget longer than a timer can be armed for — <see cref="TimerLimits.MaxDelay" />, a little under
/// 50 days — is timed in legs, the timer re-armed for what is left each time it fires, so a budget kept
/// as data can be as long as its owner wrote it rather than failing the firing it was meant to bound.
/// </para>
/// <para>
/// Internal because nothing needs to name it: <c>AddJobTimeout</c> registers it, and every knob it has
/// is that call's argument, a budget given with <see cref="JobTimeoutExtensions" /> or the job's
/// <see cref="JobTimeoutAttribute" />. Registered like any other middleware, so it takes its place in
/// the chain where the call was written.
/// </para>
/// </remarks>
internal sealed class JobTimeoutMiddleware : IJobExecutionMiddleware
{
    private readonly ILogger<JobTimeoutMiddleware> logger;
    private readonly TimeSpan defaultTimeout;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Builds the middleware with the scheduler-wide budget <c>AddJobTimeout</c> was given.
    /// </summary>
    /// <param name="defaultTimeout">
    /// The budget for a firing whose trigger and job have none of their own and whose job type does not carry
    /// <see cref="JobTimeoutAttribute" />, or <see cref="TimeSpan.Zero" /> when only the triggers and jobs
    /// that declare one are bounded.
    /// </param>
    /// <param name="timeProvider">The scheduler's clock, which is also what times the budget.</param>
    /// <param name="loggerFactory">
    /// The scheduler's logger factory — the container's — so an overrun is logged where the
    /// application's own logging goes without <see cref="LogProvider.SetLogProvider" />.
    /// </param>
    public JobTimeoutMiddleware(TimeSpan defaultTimeout, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        this.defaultTimeout = defaultTimeout;
        this.timeProvider = timeProvider;
        logger = loggerFactory.CreateLogger<JobTimeoutMiddleware>();
    }

    public async ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
    {
        TimeSpan budget = ResolveTimeout(context);
        if (budget <= TimeSpan.Zero)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Per firing, because the outcome is per firing: one instance of this middleware serves every
        // execution the scheduler performs, and several of them are in flight at once.
        Budget spend = new(context, budget, timeProvider, logger);

        // The token is not linked and not replaced - it is passed on exactly as it arrived. What the
        // timer does is interrupt the firing, which cancels the token the context already carries.
        // Created unarmed and armed once the budget holds it, so a leg that ends always finds the timer to
        // re-arm for the next one.
        using ITimer timer = timeProvider.CreateTimer(static state => ((Budget) state!).Elapse(), spend, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        spend.Timer = timer;
        timer.Change(Budget.Leg(budget), Timeout.InfiniteTimeSpan);

        try
        {
            await next(context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (spend.Expired)
        {
            throw TimedOut(context, budget, e);
        }
        finally
        {
            // Closes the window: a job that finishes as the timer is about to fire is not interrupted
            // afterwards, and the two outcomes cannot both be claimed.
            spend.Complete();
        }

        if (spend.Expired)
        {
            // The job outlived its budget and returned anyway - it swallowed the cancellation, or never
            // looked. Reported as a timeout all the same, because the alternative is a firing that ran
            // over and said nothing. The same type as a job that stopped, so one test finds both.
            throw TimedOut(context, budget, jobCancellation: null);
        }
    }

    /// <summary>
    /// The budget this firing gets: its trigger's, else its job's, else what the job type declares, else the
    /// scheduler's default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A budget given with <c>WithJobTimeout</c> is data — the trigger's overriding the job's, as a job input
    /// is — and wins over <see cref="JobTimeoutAttribute" />: it is what an application said about this job or
    /// this schedule, often from data the job type cannot know. Any of them declaring <see cref="TimeSpan.Zero" />
    /// means no timeout: what says it has none is exempt from what comes after it rather than overruled by it.
    /// </para>
    /// <para>
    /// The two maps are read where they are rather than merged, so a firing whose job never reads
    /// <see cref="IJobExecutionContext.MergedJobDataMap" /> does not build one here (#3802). A budget that does not
    /// parse is said in the log, every firing it is read on, and passed over.
    /// </para>
    /// <para>
    /// A job type that cannot be resolved gets the default; the firing would not be running at all if the
    /// type were truly unreachable, and refusing to time out on a technicality is the wrong way round.
    /// </para>
    /// </remarks>
    private TimeSpan ResolveTimeout(IJobExecutionContext context)
    {
        if (ReadBudget(context, JobDataMaps.OrNull(context.Trigger)) is { } triggers)
        {
            return triggers;
        }

        IJobDetail jobDetail = context.JobDetail;
        if (ReadBudget(context, JobDataMaps.OrNull(jobDetail)) is { } jobs)
        {
            return jobs;
        }

        if (jobDetail.JobType.TryResolve(out Type? jobType))
        {
            return JobTypeInformation.GetOrCreate(jobType).Timeout ?? defaultTimeout;
        }

        return defaultTimeout;
    }

    private TimeSpan? ReadBudget(IJobExecutionContext context, JobDataMap? map)
    {
        TimeSpan? budget = JobTimeoutExtensions.Read(map, out object? unreadable);
        if (unreadable is not null)
        {
            logger.JobTimeoutUnreadable(context.JobDetail.Key, context.Trigger.Key, unreadable);
        }

        return budget;
    }

    /// <summary>
    /// What a timeout raises: a <see cref="JobExecutionException" />, sealed and read by the run shell as any
    /// failure is, whose cause is the <see cref="JobTimeoutException" /> naming the budget, with the same message.
    /// </summary>
    /// <param name="context">The firing that ran out of time.</param>
    /// <param name="budget">The budget it was allowed.</param>
    /// <param name="jobCancellation">
    /// The cancellation the job threw, kept for its stack trace, or <see langword="null" /> when the job returned.
    /// </param>
    private static JobExecutionException TimedOut(IJobExecutionContext context, TimeSpan budget, OperationCanceledException? jobCancellation)
    {
        string message = $"Job {context.JobDetail.Key} timed out: fire instance {context.FireInstanceId} was allowed {budget} and was interrupted when it ran longer.";
        return new JobExecutionException(message, new JobTimeoutException(message, budget, jobCancellation));
    }

    /// <summary>
    /// One firing's budget, and which of the two ends of it got there first.
    /// </summary>
    /// <remarks>
    /// The state is a single word so the timer callback and the awaiting middleware settle the race
    /// between them with one compare-and-swap rather than with a lock either of them could be holding
    /// while the other runs.
    /// </remarks>
    private sealed class Budget
    {
        private const int StateRunning = 0;
        private const int StateExpired = 1;
        private const int StateCompleted = 2;

        private readonly IJobExecutionContext context;
        private readonly TimeSpan budget;
        private readonly TimeProvider timeProvider;
        private readonly long started;
        private readonly ILogger logger;

        private int state;

        public Budget(IJobExecutionContext context, TimeSpan budget, TimeProvider timeProvider, ILogger logger)
        {
            this.context = context;
            this.budget = budget;
            this.timeProvider = timeProvider;
            this.logger = logger;
            started = timeProvider.GetTimestamp();
        }

        /// <summary>
        /// The timer timing this budget, for a budget longer than one leg to re-arm. Set before the timer is
        /// armed, so it is there whenever a leg ends.
        /// </summary>
        public ITimer? Timer { get; set; }

        /// <summary>
        /// How long to arm the timer for when <paramref name="remaining" /> of the budget is left: all of it,
        /// or as much of it as a timer can be armed for.
        /// </summary>
        public static TimeSpan Leg(TimeSpan remaining) => remaining < TimerLimits.MaxDelay ? remaining : TimerLimits.MaxDelay;

        /// <summary>
        /// Whether the budget ran out before the job finished.
        /// </summary>
        public bool Expired => Volatile.Read(ref state) == StateExpired;

        /// <summary>
        /// Records that the job finished, so a timer that has not fired yet no longer can.
        /// </summary>
        public void Complete() => Interlocked.CompareExchange(ref state, StateCompleted, StateRunning);

        /// <summary>
        /// The timer callback: expires the budget, or arms the timer for the next leg of a budget longer
        /// than one.
        /// </summary>
        public void Elapse()
        {
            if (budget > TimerLimits.MaxDelay && Volatile.Read(ref state) == StateRunning)
            {
                TimeSpan remaining = budget - timeProvider.GetElapsedTime(started);
                if (remaining > TimeSpan.Zero && Timer is { } timer)
                {
                    try
                    {
                        timer.Change(Leg(remaining), System.Threading.Timeout.InfiniteTimeSpan);
                        return;
                    }
                    catch (ObjectDisposedException)
                    {
                        // The job finished and the middleware let go of the timer while this leg was
                        // ending: there is nothing left to time.
                        return;
                    }
                }
            }

            Expire();
        }

        /// <summary>
        /// Claims the firing, then interrupts it through the scheduler.
        /// </summary>
        private void Expire()
        {
            if (Interlocked.CompareExchange(ref state, StateExpired, StateRunning) != StateRunning)
            {
                // The job finished first. Nothing to interrupt, and nothing to report.
                return;
            }

            logger.JobTimedOut(context.JobDetail.Key, budget, context.FireInstanceId);

            // Before the interrupt, which records a caller's: whoever reads the token as it is signalled then
            // reads the timeout. A context Quartz did not build has no record to make.
            (context as JobExecutionContextImpl)?.RecordTimeout();

            // Fire and forget from a timer callback, which cannot await: the interrupt is a dictionary
            // lookup and a listener notification, and what it produces is observed through the token the
            // job is holding rather than through this task.
            _ = Interrupt();
        }

        private async Task Interrupt()
        {
            try
            {
                // Not the firing's own token. InterruptFireInstance throws when the token it is given is
                // already cancelled, and the firing's token is the one this call exists to cancel - so
                // passing it would let the interrupt refuse to run because it had already run.
                bool interrupted = await context.Scheduler.InterruptFireInstance(context.FireInstanceId, CancellationToken.None).ConfigureAwait(false);
                if (!interrupted)
                {
                    logger.JobTimeoutFoundNothingToInterrupt(context.JobDetail.Key, context.FireInstanceId);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException)
            {
                logger.JobTimeoutInterruptFailed(context.JobDetail.Key, context.FireInstanceId, e);
            }
        }
    }
}
