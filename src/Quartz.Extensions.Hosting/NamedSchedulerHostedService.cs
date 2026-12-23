using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

#if NETCOREAPP3_1_OR_GREATER
using Lifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;
#else
using Lifetime = Microsoft.Extensions.Hosting.IApplicationLifetime;
#endif

namespace Quartz;

/// <summary>
/// Hosted service that manages all named (non-default) Quartz schedulers registered via
/// <c>AddQuartz(string name, ...)</c>. If no named schedulers are registered, this service is a no-op.
/// </summary>
internal sealed class NamedSchedulerHostedService : IHostedService
{
    private readonly Lifetime applicationLifetime;
    private readonly IServiceProvider serviceProvider;
    private readonly IOptionsMonitor<QuartzOptions> optionsMonitor;
    private readonly IOptions<QuartzHostedServiceOptions> hostedServiceOptions;
    private readonly List<IScheduler> schedulers = new();

    /// <summary>
    /// Cancelled by <see cref="StopAsync" />, so a start still to come, or one waiting out its delay, ends
    /// rather than holding the stop up, also when the stop comes without <c>ApplicationStopping</c>.
    /// </summary>
    /// <remarks>
    /// Replaced at each <see cref="StartAsync" /> by <see cref="HostedSchedulerStart.RenewStopSignal" />, so
    /// a start after a stop starts the schedulers again.
    /// </remarks>
    private CancellationTokenSource stopRequested = new CancellationTokenSource();

    internal Task? startupTask;

    public NamedSchedulerHostedService(
        Lifetime applicationLifetime,
        IServiceProvider serviceProvider,
        IOptionsMonitor<QuartzOptions> optionsMonitor,
        IOptions<QuartzHostedServiceOptions> hostedServiceOptions)
    {
        this.applicationLifetime = applicationLifetime;
        this.serviceProvider = serviceProvider;
        this.optionsMonitor = optionsMonitor;
        this.hostedServiceOptions = hostedServiceOptions;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // This start's own stop signal: the one before it may have been cancelled by a stop.
        CancellationToken stop = HostedSchedulerStart.RenewStopSignal(ref stopRequested);

        SchedulerNameRegistry? registry = serviceProvider.GetService<SchedulerNameRegistry>();
        if (registry == null || registry.Names.Count == 0)
        {
            return;
        }

        // Read where the host can still hear about it, before any scheduler is built.
        HostedSchedulerStart.EnsureWaitable(hostedServiceOptions.Value.StartDelay);

        try
        {
            // Create all named schedulers (requires successful initialization for app startup)
            foreach (string name in registry.Names)
            {
                QuartzOptions quartzOptions = optionsMonitor.Get(name);
                NamedSchedulerFactory factory = new NamedSchedulerFactory(serviceProvider, name, quartzOptions);
                IScheduler scheduler = await factory.CreateAndInitializeScheduler(cancellationToken).ConfigureAwait(false);
                schedulers.Add(scheduler);
            }

            if (hostedServiceOptions.Value.AwaitApplicationStarted)
            {
                startupTask = AwaitStartupCompletionAndStartSchedulersAsync(schedulers.ToArray(), cancellationToken, stop);

                if (startupTask.IsCompleted)
                {
                    await startupTask.ConfigureAwait(false);
                }
            }
            else if (hostedServiceOptions.Value.StartDelay.HasValue)
            {
                // Not inline either: the host's start must not wait out the delay, which is counted from
                // now. The host's start token still cancels it, as it cancelled StartDelayed's.
                startupTask = StartSchedulersObservedAsync(schedulers.ToArray(), cancellationToken, stop);
            }
            else
            {
                // Inline: the first failure fails the host's start, leaves the rest unstarted, and the catch
                // below shuts every created scheduler down.
                startupTask = StartSchedulersAsync(cancellationToken);
                await startupTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Startup was canceled -- shut down any schedulers that were already created
            await ShutdownAllSchedulersAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // If creation fails partway through, shut down any schedulers that were already created
            await ShutdownAllSchedulersAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task AwaitStartupCompletionAndStartSchedulersAsync(IReadOnlyList<IScheduler> toStart, CancellationToken startupCancellationToken, CancellationToken stop)
    {
        // A stop before the application has started ends the wait too; the starts then start nothing.
        using CancellationTokenSource combinedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(startupCancellationToken, applicationLifetime.ApplicationStarted, stop);

        await Task.Delay(Timeout.InfiniteTimeSpan, combinedCancellationSource.Token)
            .ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnCanceled)
            .ConfigureAwait(false);

        if (!startupCancellationToken.IsCancellationRequested)
        {
            // Startup has finished, but ApplicationStopping may still interrupt starting of the schedulers
            await StartSchedulersObservedAsync(toStart, applicationLifetime.ApplicationStopping, stop).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the schedulers inline, inside <see cref="StartAsync" />, in registration order, so the first
    /// failure fails the host's start. A scheduler that the application shut down before its turn, as a listener of
    /// an earlier one can, or that its own listener or plugin shuts down inside its start, has not failed, and the
    /// others start.
    /// </summary>
    private async Task StartSchedulersAsync(CancellationToken cancellationToken)
    {
        if (applicationLifetime.ApplicationStopping.IsCancellationRequested)
        {
            return;
        }

        foreach (IScheduler scheduler in schedulers)
        {
            if (HostedSchedulerStart.IsShutDown(scheduler))
            {
                continue;
            }

            try
            {
                await scheduler.Start(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && HostedSchedulerStart.IsShutDown(scheduler) && HostedSchedulerStart.IsCancellation(e))
            {
                // Taken here: in StartAsync it means that the host's start was cancelled, which shuts them all down.
            }
        }
    }

    /// <summary>
    /// Starts the schedulers on a task the host does not wait for, each after the delay, if there is one,
    /// and logs each start that fails: see <see cref="HostedSchedulerStart.StartObserved" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each start is observed on its own, so one scheduler's failure does not keep the others from
    /// starting. They are separate schedulers, and the host is running either way. Before, the first
    /// failure without a delay faulted this task, unobserved, and left every later scheduler unstarted.
    /// </para>
    /// <para>
    /// Without a delay they start one after another, in registration order. With one, each waits it out on
    /// its own, as each <see cref="IScheduler.StartDelayed" /> did. <c>ApplicationStopping</c>,
    /// <paramref name="stop" /> and <paramref name="cancellationToken" /> each cancel the starts still under
    /// way.
    /// </para>
    /// </remarks>
    /// <param name="toStart">The schedulers, taken when <see cref="StartAsync" /> ran, which a stop clears.</param>
    /// <param name="cancellationToken">The host's start token, or <c>ApplicationStopping</c>.</param>
    /// <param name="stop">This start's stop signal, which a stop of this service cancels.</param>
    private async Task StartSchedulersObservedAsync(IReadOnlyList<IScheduler> toStart, CancellationToken cancellationToken, CancellationToken stop)
    {
        using CancellationTokenSource stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, applicationLifetime.ApplicationStopping, stop);
        CancellationToken stopping = stoppingSource.Token;

        TimeSpan? delay = hostedServiceOptions.Value.StartDelay;
        if (delay.HasValue)
        {
            List<Task> delayed = new List<Task>(toStart.Count);
            foreach (IScheduler scheduler in toStart)
            {
                delayed.Add(HostedSchedulerStart.StartObserved(scheduler, delay, stopping));
            }

            await Task.WhenAll(delayed).ConfigureAwait(false);
        }
        else
        {
            foreach (IScheduler scheduler in toStart)
            {
                await HostedSchedulerStart.StartObserved(scheduler, delay: null, stopping).ConfigureAwait(false);
            }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // A start still to come, or still waiting out its delay, ends now rather than when the delay is over.
        stopRequested.Cancel();

        if (schedulers.Count == 0)
        {
            return;
        }

        try
        {
            // Wait for any ongoing startup logic to finish (if it was started). A start that does not run
            // inline observes its own failure, so this task does not fault; an inline one that failed threw
            // from StartAsync already.
            if (startupTask is not null)
            {
                await Task.WhenAny(startupTask, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
            }
        }
        finally
        {
            await ShutdownAllSchedulersAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ShutdownAllSchedulersAsync(CancellationToken cancellationToken)
    {
        List<Exception>? exceptions = null;
        foreach (IScheduler scheduler in schedulers)
        {
            try
            {
                await scheduler.Shutdown(hostedServiceOptions.Value.WaitForJobsToComplete, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                exceptions ??= new List<Exception>();
                exceptions.Add(ex);
            }
        }

        schedulers.Clear();

        if (exceptions is { Count: > 0 })
        {
            throw new AggregateException("One or more named scheduler shutdowns failed.", exceptions);
        }
    }
}
