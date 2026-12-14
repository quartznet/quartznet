using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Quartz.Impl;
using Quartz.Logging;
using Quartz.Util;

#if NETCOREAPP3_1_OR_GREATER
using Lifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;
#else
using Lifetime = Microsoft.Extensions.Hosting.IApplicationLifetime;
#endif

namespace Quartz;

public sealed class QuartzHostedService : IHostedService
{
    private readonly Lifetime applicationLifetime;
    private readonly ISchedulerFactory schedulerFactory;
    private readonly IOptions<QuartzHostedServiceOptions> options;

    /// <summary>
    /// Cancelled by <see cref="StopAsync" />, so a start still to come, or one waiting out its delay, ends
    /// rather than holding the stop up, also when the stop comes without <c>ApplicationStopping</c>.
    /// </summary>
    /// <remarks>
    /// Never disposed: a deferred start may still link to it after the stop, and it holds no timer, so the
    /// collector takes it with the service.
    /// </remarks>
    private readonly CancellationTokenSource stopRequested = new CancellationTokenSource();

    private IScheduler? scheduler;
    internal Task? startupTask;

    public QuartzHostedService(
        Lifetime applicationLifetime,
        ISchedulerFactory schedulerFactory,
        IOptions<QuartzHostedServiceOptions> options)
    {
        this.applicationLifetime = applicationLifetime;
        this.schedulerFactory = schedulerFactory;
        this.options = options;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Read where the host can still hear about it. The delay is waited out after StartAsync has
        // returned, where one no timer will take can only be logged; left to StartDelayed, it used to
        // leave a scheduler that was created, bound and reported healthy and simply never started.
        if (options.Value.StartDelay is TimeSpan startDelay)
        {
            TimerLimits.EnsureWaitable(startDelay, nameof(QuartzHostedServiceOptions) + "." + nameof(QuartzHostedServiceOptions.StartDelay),
                "The hosted service waits it out before starting the scheduler. Leave it unset and start "
                + "the scheduler yourself if it has to wait longer than that.");
        }

        try
        {
            // Require successful initialization for application startup to succeed
            scheduler = await schedulerFactory.GetScheduler(cancellationToken);

            if (options.Value.AwaitApplicationStarted) // Sensible mode: proceed with startup, and have jobs start after application startup
            {
                // Follow the pattern from BackgroundService.StartAsync: https://github.com/dotnet/runtime/blob/main/src/libraries/Microsoft.Extensions.Hosting.Abstractions/src/BackgroundService.cs

                startupTask = AwaitStartupCompletionAndStartSchedulerAsync(scheduler, cancellationToken);

                // If the task completed synchronously, await it in order to bubble potential cancellation to the caller
                // Otherwise, return, allowing application startup to complete
                if (startupTask.IsCompleted)
                {
                    await startupTask.ConfigureAwait(false);
                }
            }
            else if (options.Value.StartDelay.HasValue)
            {
                // Not inline either: the host's start must not wait out the delay, which is counted from
                // now. The host's start token still cancels it, as it cancelled StartDelayed's.
                startupTask = StartSchedulerObservedAsync(scheduler, cancellationToken);
            }
            else // Legacy mode: start jobs inline, where a failure fails the host's start
            {
                startupTask = StartSchedulerAsync(cancellationToken);
                await startupTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // if the operation was canceled, we should not start the scheduler
        }
    }

    private async Task AwaitStartupCompletionAndStartSchedulerAsync(IScheduler scheduler, CancellationToken startupCancellationToken)
    {
        // A stop before the application has started ends the wait too; the start then starts nothing.
        using var combinedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(startupCancellationToken, applicationLifetime.ApplicationStarted, stopRequested.Token);

        await Task.Delay(Timeout.InfiniteTimeSpan, combinedCancellationSource.Token) // Wait "indefinitely", until startup completes or is aborted
            .ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnCanceled) // Without an OperationCanceledException on cancellation
            .ConfigureAwait(false);

        if (!startupCancellationToken.IsCancellationRequested)
        {
            await StartSchedulerObservedAsync(scheduler, applicationLifetime.ApplicationStopping).ConfigureAwait(false); // Startup has finished, but ApplicationStopping may still interrupt starting of the scheduler
        }
    }

    /// <summary>
    /// Starts the <see cref="IScheduler"/> inline, inside <see cref="StartAsync" />, so a failure fails the
    /// host's start.
    /// </summary>
    private async Task StartSchedulerAsync(CancellationToken cancellationToken)
    {
        if (scheduler is null)
        {
            throw new InvalidOperationException("The scheduler should have been initialized first.");
        }

        // Avoid potential race conditions between ourselves and StopAsync, in case it has already made its attempt to stop the scheduler
        if (applicationLifetime.ApplicationStopping.IsCancellationRequested)
        {
            return;
        }

        await scheduler.Start(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the <see cref="IScheduler"/> after the delay configured in the <see cref="options"/>, if any,
    /// on a task the host does not wait for, and logs a start that fails rather than letting it fault that
    /// task unobserved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The delay is waited out here, on the same timer <see cref="IScheduler.StartDelayed" /> used, rather
    /// than by <c>StartDelayed</c>, whose start runs on a task nobody can observe. The scheduler stays in
    /// standby until the delay is over, as it did.
    /// </para>
    /// <para>
    /// A start that <c>ApplicationStopping</c>, a stop of this service or <paramref name="cancellationToken" />
    /// cancels is not a failure, even when a store wraps the cancellation, and nor is the start of a
    /// scheduler the application has shut down itself. A failure is logged once, at error level, and leaves
    /// the scheduler in standby while the application runs on: nothing starts it again.
    /// </para>
    /// </remarks>
    private async Task StartSchedulerObservedAsync(IScheduler scheduler, CancellationToken cancellationToken)
    {
        using CancellationTokenSource stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, applicationLifetime.ApplicationStopping, stopRequested.Token);
        CancellationToken stopping = stoppingSource.Token;

        // Avoid potential race conditions between ourselves and StopAsync, in case it has already made its attempt to stop the scheduler
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (options.Value.StartDelay is TimeSpan delay)
            {
                await Task.Delay(delay, stopping).ConfigureAwait(false);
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
            // a scheduler, after this service is constructed.
            LogProvider.GetLogger(typeof(QuartzHostedService)).ErrorException(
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

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // A start still to come, or still waiting out its delay, ends now rather than when the delay is over.
        stopRequested.Cancel();

        // Stopped without having been started
        if (scheduler is null || startupTask is null)
        {
            return;
        }

        try
        {
            // Wait until any ongoing startup logic has finished or the graceful shutdown period is over.
            // A start that does not run inline observes its own failure, so this task does not fault; an
            // inline one that failed threw from StartAsync already.
            await Task.WhenAny(startupTask, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            // we always need to call shutdown to ensure that we unbind the scheduler from global repository
            await scheduler.Shutdown(options.Value.WaitForJobsToComplete, cancellationToken).ConfigureAwait(false);
        }
    }
}
