using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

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
    /// Replaced at each <see cref="StartAsync" /> by <see cref="HostedSchedulerStart.RenewStopSignal" />, so
    /// a start after a stop starts the scheduler again.
    /// </remarks>
    private CancellationTokenSource stopRequested = new CancellationTokenSource();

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
        // This start's own stop signal: the one before it may have been cancelled by a stop.
        CancellationToken stop = HostedSchedulerStart.RenewStopSignal(ref stopRequested);

        // Read where the host can still hear about it, before the scheduler is built.
        HostedSchedulerStart.EnsureWaitable(options.Value.StartDelay);

        try
        {
            // Require successful initialization for application startup to succeed
            scheduler = await schedulerFactory.GetScheduler(cancellationToken);

            if (options.Value.AwaitApplicationStarted) // Sensible mode: proceed with startup, and have jobs start after application startup
            {
                // Follow the pattern from BackgroundService.StartAsync: https://github.com/dotnet/runtime/blob/main/src/libraries/Microsoft.Extensions.Hosting.Abstractions/src/BackgroundService.cs

                startupTask = AwaitStartupCompletionAndStartSchedulerAsync(scheduler, cancellationToken, stop);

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
                startupTask = StartSchedulerObservedAsync(scheduler, cancellationToken, stop);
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

    private async Task AwaitStartupCompletionAndStartSchedulerAsync(IScheduler scheduler, CancellationToken startupCancellationToken, CancellationToken stop)
    {
        // A stop before the application has started ends the wait too; the start then starts nothing.
        using var combinedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(startupCancellationToken, applicationLifetime.ApplicationStarted, stop);

        await Task.Delay(Timeout.InfiniteTimeSpan, combinedCancellationSource.Token) // Wait "indefinitely", until startup completes or is aborted
            .ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnCanceled) // Without an OperationCanceledException on cancellation
            .ConfigureAwait(false);

        if (!startupCancellationToken.IsCancellationRequested)
        {
            await StartSchedulerObservedAsync(scheduler, applicationLifetime.ApplicationStopping, stop).ConfigureAwait(false); // Startup has finished, but ApplicationStopping may still interrupt starting of the scheduler
        }
    }

    /// <summary>
    /// Starts the <see cref="IScheduler"/> inline, inside <see cref="StartAsync" />, so a failure fails the
    /// host's start: see <see cref="HostedSchedulerStart.StartInline" />.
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

        await HostedSchedulerStart.StartInline(scheduler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the <see cref="IScheduler"/> after the delay configured in the <see cref="options"/>, if any,
    /// on a task the host does not wait for, and logs a start that fails rather than letting it fault that
    /// task unobserved: see <see cref="HostedSchedulerStart.StartObserved" />.
    /// </summary>
    /// <remarks>
    /// <c>ApplicationStopping</c>, <paramref name="stop" /> (a stop of this service) and
    /// <paramref name="cancellationToken" /> each cancel the start, which is then not a failure.
    /// </remarks>
    private async Task StartSchedulerObservedAsync(IScheduler scheduler, CancellationToken cancellationToken, CancellationToken stop)
    {
        using CancellationTokenSource stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, applicationLifetime.ApplicationStopping, stop);

        await HostedSchedulerStart.StartObserved(scheduler, options.Value.StartDelay, stoppingSource.Token).ConfigureAwait(false);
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
