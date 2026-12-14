using System;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl;
using Quartz.Logging;
using Quartz.Util;

namespace Quartz;

/// <summary>
/// What <see cref="QuartzHostedService" /> and <see cref="NamedSchedulerHostedService" /> share about the
/// starts the host does not wait for: those made once the application has started, and those made after a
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
    /// logged once, at error level, under <paramref name="logCategory" />, and leaves the scheduler in
    /// standby while the application runs on: nothing starts it again.
    /// </para>
    /// </remarks>
    /// <param name="scheduler">The scheduler to start.</param>
    /// <param name="delay">How long to wait before starting it, or <see langword="null" />.</param>
    /// <param name="logCategory">The hosted service that makes the start, whose logger reports a failure.</param>
    /// <param name="stopping">Signalled when the host is stopping, or the hosted service is.</param>
    internal static async Task StartObserved(IScheduler scheduler, TimeSpan? delay, Type logCategory, CancellationToken stopping)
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
            LogProvider.GetLogger(logCategory).ErrorException(
                $"Scheduler '{scheduler.SchedulerName}' failed to start after the host had started, and nothing will start it again",
                e);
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
