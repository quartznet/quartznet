using System;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl;
using Quartz.Logging;
using Quartz.Util;

namespace Quartz;

/// <summary>
/// How <see cref="QuartzHostedService" /> and <see cref="NamedSchedulerHostedService" /> start a scheduler:
/// inside the host's start, or where the host does not wait for it, once the application has started or after a
/// <see cref="QuartzHostedServiceOptions.StartDelay" />.
/// </summary>
internal static class HostedSchedulerStart
{
    /// <summary>
    /// Refuses a start delay no timer will wait out, where the host can still hear about it.
    /// </summary>
    /// <remarks>
    /// The delay is waited out after <c>StartAsync</c> has returned, where one no timer will take can only
    /// be logged. Left to <see cref="IScheduler.StartDelayed" />, it used to leave a scheduler that was
    /// created, bound and reported healthy and simply never started.
    /// </remarks>
    internal static void EnsureWaitable(TimeSpan? startDelay)
    {
        if (startDelay is TimeSpan delay)
        {
            TimerLimits.EnsureWaitable(delay, nameof(QuartzHostedServiceOptions) + "." + nameof(QuartzHostedServiceOptions.StartDelay),
                "The hosted service waits it out before starting the scheduler. Leave it unset and start "
                + "the scheduler yourself if it has to wait longer than that.");
        }
    }

    /// <summary>
    /// Puts a new stop signal in place for a start, as <c>BackgroundService</c> does, and answers its token.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called first thing in <c>StartAsync</c>. A stop cancels the signal of the start before it, so a start
    /// after a stop needs one of its own, or every start it defers would find it cancelled and start nothing:
    /// a stop and a start of the same service, which <c>ServiceCollectionSchedulerFactory</c> supports by
    /// building the scheduler anew, would leave the new scheduler unstarted.
    /// </para>
    /// <para>
    /// A start takes the token here, once, and hands it down, so a start it defers never reads a later signal,
    /// nor a disposed one. The previous signal is disposed when a stop has cancelled it: nothing cancels it
    /// again, and the starts that used it hold only its token, whose cancellation outlives the disposal. One
    /// that no stop cancelled may still be what a start under way listens to, so it is left to the collector,
    /// which is safe as it holds no timer.
    /// </para>
    /// </remarks>
    internal static CancellationToken RenewStopSignal(ref CancellationTokenSource stopRequested)
    {
        CancellationTokenSource previous = stopRequested;
        stopRequested = new CancellationTokenSource();

        if (previous.IsCancellationRequested)
        {
            previous.Dispose();
        }

        return stopRequested.Token;
    }

    /// <summary>
    /// Starts a scheduler inside the host's start, which a failure fails. A scheduler that the application shut
    /// down before its turn, or that its own listener or plugin shuts down inside its start, has not failed.
    /// </summary>
    internal static async Task StartInline(IScheduler scheduler, CancellationToken cancellationToken)
    {
        if (IsShutDown(scheduler))
        {
            return;
        }

        try
        {
            await scheduler.Start(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsShutDown(scheduler) && IsCancellation(e))
        {
            // Taken here: to the hosted services a cancellation means that the host's start was cancelled.
        }
    }

    /// <summary>
    /// Starts a scheduler after <paramref name="delay" />, if there is one, and logs a start that fails
    /// rather than letting it fault a task nobody observes. Never throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The delay is waited out here, on the same timer <see cref="IScheduler.StartDelayed" /> uses, rather
    /// than by <c>StartDelayed</c>, whose start runs on a task nobody can observe. The scheduler stays in
    /// standby until the delay is over, as it did.
    /// </para>
    /// <para>
    /// A start that <paramref name="stopping" /> cancels is not a failure, even when a store wraps the
    /// cancellation, and nor is the start of a scheduler the application has shut down itself. A failure is
    /// logged once, at error level, and leaves the scheduler in standby while the application runs on:
    /// nothing starts it again. Both hosted services log it under the category of the public
    /// <see cref="QuartzHostedService" />; the message names the scheduler.
    /// </para>
    /// </remarks>
    /// <param name="scheduler">The scheduler to start.</param>
    /// <param name="delay">How long to wait before starting it, or <see langword="null" />.</param>
    /// <param name="stopping">Signalled when the host is stopping, or the hosted service is.</param>
    internal static async Task StartObserved(IScheduler scheduler, TimeSpan? delay, CancellationToken stopping)
    {
        // Avoid potential race conditions between ourselves and StopAsync, in case it has already made its attempt to stop the scheduler
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (delay is TimeSpan wait)
            {
                await Task.Delay(wait, stopping).ConfigureAwait(false);
            }

            // Shut down by the application while it waited for the application to start or for its delay:
            // there is nothing left to start, and nothing failed.
            if (IsShutDown(scheduler))
            {
                return;
            }

            await scheduler.Start(stopping).ConfigureAwait(false);
        }
        catch (Exception e) when (stopping.IsCancellationRequested && IsCancellation(e))
        {
            // The host is stopping, and cancelled the start on the way: nothing failed.
        }
        catch (Exception) when (IsShutDown(scheduler))
        {
            // Shut down by the application while it was starting, which the start then refused.
        }
        catch (Exception e)
        {
            // Taken here rather than kept: the log provider is set when the scheduler factory first builds
            // a scheduler, after the hosted service is constructed.
            LogProvider.GetLogger(typeof(QuartzHostedService)).ErrorException(
                $"Scheduler '{NameOf(scheduler)}' failed to start after the host had started, and nothing will start it again",
                e);
        }
    }

    /// <summary>
    /// The scheduler's name for the log, or a stand-in when it cannot be read: a <c>RemoteScheduler</c> reads
    /// it from the server, which may be what failed, and the log must not throw in place of the failure it
    /// reports.
    /// </summary>
    private static string NameOf(IScheduler scheduler)
    {
        try
        {
            return scheduler.SchedulerName;
        }
        catch (Exception)
        {
            return "(its name could not be read)";
        }
    }

    /// <summary>
    /// Whether the scheduler is shut down, or shutting down: the application stopped it, and no start of it
    /// can succeed.
    /// </summary>
    private static bool IsShutDown(IScheduler scheduler)
    {
        return scheduler.IsShutdown || scheduler is StdScheduler { sched.IsShuttingDown: true };
    }

    /// <summary>
    /// Whether an exception is, or wraps, a cancellation: a store wraps what its database call threw.
    /// </summary>
    private static bool IsCancellation(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException)
            {
                return true;
            }
        }

        return false;
    }
}
