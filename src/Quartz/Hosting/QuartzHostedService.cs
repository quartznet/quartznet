using System.Runtime.ExceptionServices;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Diagnostics;
using Quartz.Impl;
using Quartz.Util;

using Lifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;

namespace Quartz;

/// <summary>
/// Runs the schedulers registered in the container for as long as the application runs.
/// </summary>
/// <remarks>
/// <para>
/// Every scheduler in the container is started, the default one and each named one, and each is
/// configured by <see cref="QuartzHostedServiceOptions"/> under its own name — so one scheduler can
/// wait for application startup while another starts immediately, and one whose
/// <see cref="QuartzHostedServiceOptions.AutoStart"/> is <see langword="false"/> is created and bound
/// but left for the application to start.
/// </para>
/// <para>
/// The schedulers are resolved when the host starts rather than when the service is registered, so
/// <c>AddQuartzHostedService</c> and <c>AddQuartz</c> can be called in either order. Registering the
/// hosted service first used to leave the default scheduler unstarted and say nothing about it.
/// </para>
/// <para>
/// Deriving from this and registering the derived type with <c>AddQuartzHostedService&lt;T&gt;</c> is a
/// supported extension point, but only through the four lifecycle hooks —
/// <see cref="StartingAsync"/>, <see cref="StartedAsync"/>, <see cref="StoppingAsync"/> and
/// <see cref="StoppedAsync"/> — which exist for nothing else.
/// <see cref="StartAsync"/> and <see cref="StopAsync"/> are not overridable: they maintain state a
/// subclass cannot see, and an override that did not call base left the schedulers bound to the
/// repository with nothing left to shut them down. What a subclass would have overridden them for is
/// reading the running schedulers, and that is <see cref="Schedulers"/>.
/// </para>
/// </remarks>
public class QuartzHostedService : IHostedLifecycleService
{
    private readonly Lifetime applicationLifetime;
    private readonly IServiceProvider serviceProvider;
    private readonly IOptionsMonitor<QuartzHostedServiceOptions> options;
    private readonly ILogger logger;
    private List<HostedScheduler> schedulers = [];
    private readonly Lock stopGate = new();
    private Task? stopTask;

    /// <summary>
    /// The stop's signal to every start: <see cref="StartAsync" /> and each deferred start run under a token
    /// linked to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Cancelled first thing in the stop, so a start still under way ends rather than holding the stop up,
    /// also when <see cref="StopAsync" /> is called without <c>ApplicationStopping</c>, as a test or an
    /// application driving the service does. Disposed last thing in the stop, once nothing waits on it.
    /// </para>
    /// <para>
    /// A start links the token into a source of its own, which it disposes; one still running when the stop
    /// disposes this source sees its own cancelled, and ends. The token is read through
    /// <see cref="StopToken" />, under <see cref="stopGate" />, so nothing reads it once it is disposed: a
    /// start after a stop starts nothing. The service has no disposal of its own; one that is never stopped
    /// leaves the source to the collector, which holds no timer.
    /// </para>
    /// </remarks>
    private readonly CancellationTokenSource stopRequested = new();

    /// <summary>Whether the stop has disposed <see cref="stopRequested" />. Guarded by <see cref="stopGate" />.</summary>
    private bool stopRequestedDisposed;

    /// <summary>
    /// Completed when <see cref="StartAsync" /> has finished, however it ended, so the stop shuts down only
    /// once nothing more is being created. <see langword="null" /> until a start begins. Guarded by
    /// <see cref="stopGate" />.
    /// </summary>
    private TaskCompletionSource? startCompletion;

    // The starts that failed under StopHost, rethrown by the stop once every scheduler is shut down, so the
    // host's stop fails and the process exits non-zero. Guarded by stopGate.
    private List<Exception>? stopHostFailures;

    internal Task? startupTask;

    /// <summary>
    /// Constructed by the container; an application registers this service with
    /// <c>AddQuartzHostedService</c> rather than building one.
    /// </summary>
    /// <param name="applicationLifetime">The host's lifetime, which <c>AwaitApplicationStarted</c> waits on.</param>
    /// <param name="serviceProvider">The container the schedulers are resolved from.</param>
    /// <param name="options">One <see cref="QuartzHostedServiceOptions" /> per scheduler name.</param>
    public QuartzHostedService(
        Lifetime applicationLifetime,
        IServiceProvider serviceProvider,
        IOptionsMonitor<QuartzHostedServiceOptions> options)
    {
        this.applicationLifetime = applicationLifetime;
        this.serviceProvider = serviceProvider;
        this.options = options;

        // From the container rather than the constructor, so a subclass's constructor, which passes the
        // three above to base, keeps compiling.
        logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger<QuartzHostedService>() ?? LogProvider.CreateLogger<QuartzHostedService>();
    }

    /// <summary>
    /// The schedulers this service is running, from the moment they are resolved until they are shut
    /// down.
    /// </summary>
    /// <remarks>
    /// A snapshot rather than a live view, so a hook cannot be handed a list that empties underneath it.
    /// Empty before <see cref="StartAsync"/> has resolved them and after <see cref="StopAsync"/> has shut
    /// them down, which makes <see cref="StartedAsync"/> and <see cref="StoppingAsync"/> the two hooks it
    /// is worth reading from.
    /// </remarks>
    protected IReadOnlyList<IScheduler> Schedulers => Volatile.Read(ref schedulers).ConvertAll(static hosted => hosted.Scheduler);

    /// <summary>
    /// Runs before any scheduler has been resolved. Does nothing; override it to do something.
    /// </summary>
    /// <param name="cancellationToken">The host's start token.</param>
    public virtual Task StartingAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Resolves every scheduler the container holds, binds it to the repository and starts it as its
    /// options say.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not overridable: it maintains state a subclass cannot see, and an override that did not call
    /// base left the schedulers bound with nothing to shut them down. The four hooks are the extension
    /// point.
    /// </para>
    /// <para>
    /// A <see cref="StopAsync" /> that comes while this runs cancels it, waits for it to end and then shuts
    /// down what it created; the start ends without throwing. One that came before it makes it start
    /// nothing, since nothing would shut down what it created.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">The host's start token.</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource started;
        lock (stopGate)
        {
            if (stopTask is not null)
            {
                return;
            }

            started = startCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            await StartCore(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            started.TrySetResult();
        }
    }

    /// <summary>
    /// The start itself, under the host's start token linked to the stop's.
    /// </summary>
    private async Task StartCore(CancellationToken cancellationToken)
    {
        if (StopToken() is not { } stop)
        {
            return;
        }

        using CancellationTokenSource startSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop);
        CancellationToken starting = startSource.Token;
        try
        {
            // Require successful initialization for application startup to succeed
            await CreateSchedulers(starting).ConfigureAwait(false);

            // Inline: started here, in order, so a failure fails the host's start. The first one to throw
            // leaves the rest unstarted; the catch below shuts every created scheduler down.
            foreach (HostedScheduler hosted in schedulers)
            {
                // One the application has shut down by now, as a listener of an earlier one can, has nothing to start.
                if (StartsInline(hosted.Options)
                    && !applicationLifetime.ApplicationStopping.IsCancellationRequested
                    && !IsShutDown(hosted.Scheduler))
                {
                    try
                    {
                        await hosted.Scheduler.Start(starting).ConfigureAwait(false);
                    }
                    catch (Exception e) when (!starting.IsCancellationRequested && IsShutDown(hosted.Scheduler) && IsCancellation(e))
                    {
                        // Shut down by its own listener or plugin while it was starting: nothing failed, and the
                        // schedulers after it start. Below, the exception means that the host's start was cancelled.
                    }
                }
            }

            // Deferred: started once the application has started, or once its delay is over, on a task
            // the host does not wait for, which follows the pattern of BackgroundService.StartAsync. That
            // task observes every start it makes, so a failure is logged rather than lost. A scheduler the
            // application starts itself is neither: nothing here starts it, so it must not be what keeps a
            // startup task alive.
            List<HostedScheduler> deferred = schedulers.FindAll(static hosted => hosted.Options.AutoStart && !StartsInline(hosted.Options));
            if (deferred.Count > 0)
            {
                startupTask = StartDeferredSchedulers(deferred, cancellationToken, stop);
            }
        }
        catch (OperationCanceledException)
        {
            // if the operation was canceled, we should not start the scheduler
        }
        catch (Exception e) when (stop.IsCancellationRequested && IsCancellation(e))
        {
            // Stopped while starting, and the stop cancelled the start on the way, through a store that wraps
            // the cancellation: the stop shuts down what was created.
        }
        catch (Exception)
        {
            // A scheduler created before the failure is already bound to the repository, so it has to be
            // shut down rather than left behind by a host that will never call StopAsync.
            await ShutdownSchedulers(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs once <see cref="StartAsync" /> has returned. Does nothing; override it to do something —
    /// <see cref="Schedulers" /> is what it is for.
    /// </summary>
    /// <remarks>
    /// The host calls it after every hosted service's <c>StartAsync</c> and before
    /// <c>ApplicationStarted</c>. So a scheduler started inline has started, and one with
    /// <see cref="QuartzHostedServiceOptions.AwaitApplicationStarted" />, the default, or with a
    /// <see cref="QuartzHostedServiceOptions.StartDelay" /> has not: it starts later, and whether that start
    /// succeeds is not known here. A failed inline start fails <c>StartAsync</c>, and the host then calls
    /// no hook after it.
    /// </remarks>
    /// <param name="cancellationToken">The host's start token.</param>
    public virtual Task StartedAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Resolves every scheduler the container holds: the default one, and one per named registration.
    /// </summary>
    /// <remarks>
    /// A container with no scheduler at all is a mistake worth reporting — the hosted service was asked
    /// for, so something was meant to run.
    /// </remarks>
    private async ValueTask CreateSchedulers(CancellationToken cancellationToken)
    {
        var factory = serviceProvider.GetService<ISchedulerFactory>();
        if (factory is not null)
        {
            var scheduler = await factory.GetScheduler(cancellationToken).ConfigureAwait(false);
            schedulers.Add(new HostedScheduler(scheduler, options.Get(Options.DefaultName)));
        }

        var registry = serviceProvider.GetService<SchedulerNameRegistry>();
        foreach (var name in registry?.Names ?? [])
        {
            // Each named scheduler's factory is registered under the scheduler's name as the service key.
            var named = serviceProvider.GetRequiredKeyedService<ISchedulerFactory>(name);
            var scheduler = await named.GetScheduler(cancellationToken).ConfigureAwait(false);
            schedulers.Add(new HostedScheduler(scheduler, options.Get(name)));
        }

        if (schedulers.Count == 0)
        {
            Throw.SchedulerConfigException(
                "AddQuartzHostedService() was called but no scheduler is registered in the container, so "
                + "there is nothing to start. Call AddQuartz(...) to register one.");
        }
    }

    /// <summary>
    /// Whether a scheduler is started inside <see cref="StartAsync" />, where a failure fails the host's
    /// start, rather than on the task the host does not wait for.
    /// </summary>
    /// <remarks>
    /// <see cref="QuartzHostedServiceOptions.AutoStart" /> is tested first, because it says whether to
    /// start at all: the scheduler was created and bound by <see cref="CreateSchedulers" />, and that is
    /// all this service does for it. A scheduler with a delay is never inline, even when it does not wait
    /// for the application: the host's start must not wait out the delay.
    /// </remarks>
    private static bool StartsInline(QuartzHostedServiceOptions options)
    {
        return options is { AutoStart: true, AwaitApplicationStarted: false, StartDelay: null };
    }

    /// <summary>
    /// Starts the schedulers the host does not wait for: those with a delay that do not wait for the
    /// application count it from now, and the rest start once the application has started.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each start is observed by <see cref="StartObserved" />, which never throws, so one scheduler's
    /// failure does not keep the others from starting. They are separate schedulers, the host is
    /// running either way, and stopping at the first, as 4.10.0 did, left every later one unstarted and
    /// said nothing about any of them. The schedulers without a delay start in turn, in the order they
    /// were registered; each delayed one waits on its own, as <c>StartDelayed</c> did.
    /// </para>
    /// <para>
    /// The delay is waited out here rather than by <see cref="IScheduler.StartDelayed" />, whose start
    /// runs on a task nobody can observe.
    /// </para>
    /// </remarks>
    private async Task StartDeferredSchedulers(List<HostedScheduler> deferred, CancellationToken startupCancellationToken, CancellationToken stop)
    {
        // Startup has finished by the time these start, so the host's start token no longer applies;
        // ApplicationStopping, or a stop, still interrupts them.
        using CancellationTokenSource stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(applicationLifetime.ApplicationStopping, stop);
        CancellationToken stopping = stoppingSource.Token;

        List<Task> delayed = [];
        foreach (HostedScheduler hosted in deferred)
        {
            if (!hosted.Options.AwaitApplicationStarted)
            {
                delayed.Add(StartObserved(hosted, stopping));
            }
        }

        List<HostedScheduler> afterApplicationStarted = deferred.FindAll(static hosted => hosted.Options.AwaitApplicationStarted);
        if (afterApplicationStarted.Count > 0 && await WaitForApplicationStarted(startupCancellationToken, stopping).ConfigureAwait(false))
        {
            foreach (HostedScheduler hosted in afterApplicationStarted)
            {
                Task start = StartObserved(hosted, stopping);
                if (hosted.Options.StartDelay.HasValue)
                {
                    delayed.Add(start);
                }
                else
                {
                    await start.ConfigureAwait(false);
                }
            }
        }

        await Task.WhenAll(delayed).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until the application has started, and answers whether it did rather than having its
    /// startup aborted.
    /// </summary>
    /// <remarks>
    /// A stop before the application started ends the wait too; <see cref="StartObserved" /> then starts
    /// nothing.
    /// </remarks>
    private async Task<bool> WaitForApplicationStarted(CancellationToken startupCancellationToken, CancellationToken stopping)
    {
        using CancellationTokenSource combinedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(startupCancellationToken, applicationLifetime.ApplicationStarted, stopping);

        await Task.Delay(Timeout.InfiniteTimeSpan, combinedCancellationSource.Token) // Wait "indefinitely", until startup completes or is aborted
            .ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.OnlyOnCanceled, TaskScheduler.Default) // Without an OperationCanceledException on cancellation
            .ConfigureAwait(false);

        return !startupCancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// Starts one scheduler after its delay, if it has one, and logs a start that fails rather than
    /// letting it fault a task nobody observes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="stopping" /> is <c>ApplicationStopping</c> or a stop of this service, and a start it
    /// cancels is not a failure, nor is the start of a scheduler the application has shut down itself. A
    /// start that fails is logged as <c>4038</c> and leaves the scheduler as it is, usually in
    /// <see cref="SchedulerStatus.Created" />. With <see cref="SchedulerStartFailureBehavior.StopHost" /> the
    /// failure is kept and the host is asked to stop, which reaches <see cref="StopAsync" />: it shuts every
    /// scheduler down as any other stop does, then throws the failure.
    /// </para>
    /// <para>
    /// The delay runs on the scheduler's own clock, the <see cref="TimeProvider" /> it was built with, as
    /// <c>StartDelayed</c>'s did; a scheduler of another kind waits on the system clock.
    /// </para>
    /// </remarks>
    private async Task StartObserved(HostedScheduler hosted, CancellationToken stopping)
    {
        // Avoid potential race conditions between ourselves and StopAsync, in case it has already made its attempt to stop the scheduler
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (hosted.Options.StartDelay is { } delay)
            {
                TimeProvider clock = hosted.Scheduler is StdScheduler std ? std.scheduler.resources.TimeProvider : TimeProvider.System;
                await Task.Delay(delay, clock, stopping).ConfigureAwait(false);
            }

            // Shut down by the application while it waited for the delay or for the application to start:
            // there is nothing left to start, and nothing failed.
            if (IsShutDown(hosted.Scheduler))
            {
                return;
            }

            await hosted.Scheduler.Start(stopping).ConfigureAwait(false);
        }
        catch (Exception e) when (stopping.IsCancellationRequested && IsCancellation(e))
        {
            // The host is stopping, and cancelled the start on the way: nothing failed.
        }
        catch (Exception) when (IsShutDown(hosted.Scheduler))
        {
            // Shut down by the application while it was starting, which the start then refused.
        }
        catch (Exception e)
        {
            logger.DeferredSchedulerStartFailed(hosted.Scheduler.SchedulerName, e);

            if (hosted.Options.StartFailureBehavior == SchedulerStartFailureBehavior.StopHost)
            {
                lock (stopGate)
                {
                    (stopHostFailures ??= []).Add(e);
                }

                if (!stopping.IsCancellationRequested)
                {
                    logger.StoppingHostAfterSchedulerStartFailure(hosted.Scheduler.SchedulerName);
                    applicationLifetime.StopApplication();
                }
            }
        }
    }

    /// <summary>
    /// Whether the scheduler is shut down, or shutting down: the application stopped it, and no start of it
    /// can succeed.
    /// </summary>
    private static bool IsShutDown(IScheduler scheduler)
    {
        return scheduler.Status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown;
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

    /// <summary>
    /// Runs before the schedulers are shut down, while <see cref="Schedulers" /> still lists them.
    /// Does nothing; override it to do something.
    /// </summary>
    /// <param name="cancellationToken">The host's shutdown token.</param>
    public virtual Task StoppingAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits for whatever start-up is still running and shuts every scheduler down, unbinding it from
    /// the repository.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not overridable, for the reason <see cref="StartAsync" /> is not.
    /// </para>
    /// <para>
    /// Safe to call more than once, and safe to call concurrently, because the generic host does both:
    /// <c>StopAsync</c> while <c>RunAsync</c> is pending raises <c>ApplicationStopping</c>,
    /// <c>WaitForShutdownAsync</c> wakes on it and stops the host again, and the two stops reach every
    /// hosted service at once. Every call after the first joins the stop already under way and observes
    /// its outcome — the same completion, and the same failure if a shutdown threw.
    /// </para>
    /// <para>
    /// When a scheduler whose <see cref="QuartzHostedServiceOptions.StartFailureBehavior" /> is
    /// <see cref="SchedulerStartFailureBehavior.StopHost" /> failed its start, the stop shuts every scheduler
    /// down and then throws that failure, so the host's own stop fails and <c>RunAsync</c> throws: a host
    /// stopped because its scheduler could not start does not look like a clean stop.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">The host's shutdown token.</param>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Task stop;
        lock (stopGate)
        {
            // The second caller's token is deliberately ignored: there is one stop, it runs under the
            // token of whichever call started it, and a later call waits for that rather than starting
            // a second shutdown of schedulers the first one is already tearing down.
            stop = stopTask ??= StopCore(cancellationToken);
        }

        return stop;
    }

    /// <summary>
    /// The stop itself, run exactly once however many callers ask for it.
    /// </summary>
    private async Task StopCore(CancellationToken cancellationToken)
    {
        // First: every start still under way, StartAsync's and the deferred ones, sees its token cancelled.
        await CancelStarts().ConfigureAwait(false);

        try
        {
            if (await WaitForStartsToEnd(cancellationToken).ConfigureAwait(false))
            {
                // we always need to call shutdown to ensure that we unbind the scheduler from global repository
                await ShutdownSchedulersThenThrowStartFailures(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Last: nothing waits on the signal any more, and a start that comes now finds none.
            DisposeStopSignal();
        }
    }

    /// <summary>
    /// Waits, within the stop's budget, for <see cref="StartAsync" /> and then the deferred starts to end,
    /// and answers whether there is anything to shut down.
    /// </summary>
    /// <remarks>
    /// Both were cancelled before this is called, so a start that honours its token ends at once. Waiting
    /// for <see cref="StartAsync" /> first means a stop that came while it was resolving schedulers shuts
    /// down every one it resolved, not only those resolved so far.
    /// </remarks>
    private async Task<bool> WaitForStartsToEnd(CancellationToken cancellationToken)
    {
        TaskCompletionSource? started;
        lock (stopGate)
        {
            started = startCompletion;
        }

        // Stopped without having been started
        if (started is null)
        {
            return false;
        }

        await Task.WhenAny(started.Task, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);

        if (startupTask is { } deferred)
        {
            await Task.WhenAny(deferred, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        }

        return Volatile.Read(ref schedulers).Count > 0;
    }

    /// <summary>
    /// The token every start links in, or <see langword="null" /> once the stop has disposed its source.
    /// </summary>
    private CancellationToken? StopToken()
    {
        lock (stopGate)
        {
            return stopRequestedDisposed ? null : stopRequested.Token;
        }
    }

    /// <summary>
    /// Cancels the token every start links in: the first thing the stop does. A start still running sees its
    /// own source cancelled, and ends.
    /// </summary>
    /// <remarks>
    /// The source is read under the lock this method takes, and cancelled after that lock is released. The
    /// stop runs this while <see cref="StopAsync" /> still holds the same lock, since <see cref="StopCore" />
    /// starts inside it. That is safe: the lock is reentrant, and <c>CancelAsync</c> runs the cancellation's
    /// callbacks, a start's among them, on the thread pool rather than here. A callback that takes the lock
    /// waits only until <see cref="StopAsync" /> releases it, which it does when the stop first yields, at the
    /// latest at the await of this cancellation.
    /// Only <see cref="DisposeStopSignal" /> disposes the source, after this has returned.
    /// </remarks>
    private async ValueTask CancelStarts()
    {
        CancellationTokenSource? source;
        lock (stopGate)
        {
            source = stopRequestedDisposed ? null : stopRequested;
        }

        if (source is not null)
        {
            await source.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Disposes the source <see cref="CancelStarts" /> cancelled: the last thing the stop does.
    /// </summary>
    private void DisposeStopSignal()
    {
        lock (stopGate)
        {
            if (!stopRequestedDisposed)
            {
                stopRequestedDisposed = true;
                stopRequested.Dispose();
            }
        }
    }

    /// <summary>
    /// Shuts every scheduler down, then throws the start failures kept under
    /// <see cref="SchedulerStartFailureBehavior.StopHost" />, together with any failed shutdown.
    /// </summary>
    private async ValueTask ShutdownSchedulersThenThrowStartFailures(CancellationToken cancellationToken)
    {
        try
        {
            await ShutdownSchedulers(cancellationToken).ConfigureAwait(false);
        }
        catch (AggregateException shutdownFailures) when (TakeStopHostFailures() is { } startFailures)
        {
            // Both are reported, the start failures first: they say why the host stopped.
            List<Exception> failures = [.. startFailures, .. shutdownFailures.InnerExceptions];
            throw new AggregateException("One or more schedulers failed to start, and one or more scheduler shutdowns failed.", failures);
        }

        ThrowStopHostFailures();
    }

    /// <summary>
    /// Takes the start failures kept under <see cref="SchedulerStartFailureBehavior.StopHost" />, or
    /// <see langword="null" /> when there are none.
    /// </summary>
    private List<Exception>? TakeStopHostFailures()
    {
        lock (stopGate)
        {
            List<Exception>? taken = stopHostFailures;
            stopHostFailures = null;
            return taken;
        }
    }

    /// <summary>
    /// Rethrows the start failures kept under <see cref="SchedulerStartFailureBehavior.StopHost" />.
    /// </summary>
    /// <remarks>
    /// One failure is rethrown as it was thrown, so the host's report leads with the cause. Several, from
    /// delayed starts that failed before the stop reached them, are all thrown in an
    /// <see cref="AggregateException" />, as <see cref="ShutdownSchedulers" /> reports every failed
    /// shutdown: each names a different scheduler, and an operator needs every one.
    /// </remarks>
    private void ThrowStopHostFailures()
    {
        List<Exception>? failures = TakeStopHostFailures();
        if (failures is null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Throw(failures[0]);
        }

        throw new AggregateException("One or more schedulers failed to start, and their StartFailureBehavior is StopHost.", failures);
    }

    /// <summary>
    /// Runs once every scheduler has been shut down. Does nothing; override it to do something.
    /// </summary>
    /// <param name="cancellationToken">The host's shutdown token.</param>
    public virtual Task StoppedAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shuts every scheduler down, reporting all the failures rather than the first one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The shutdowns run concurrently, because the host's shutdown budget is one deadline for all of
    /// them rather than one each: shutting down in turn made the host's stop time the sum of the waits
    /// for running jobs, which is what overran <c>HostOptions.ShutdownTimeout</c> with more than
    /// one scheduler registered. Each scheduler owns its own thread pool, job store and scheduler
    /// thread, so there is nothing for them to serialize behind.
    /// </para>
    /// <para>
    /// The list is taken rather than walked in place: emptying it afterwards meant a caller was
    /// enumerating a list somebody else was clearing, which is the
    /// <see cref="InvalidOperationException" /> #3701 reported out of <c>RunAsync</c>.
    /// </para>
    /// <para>
    /// The schedulers added while the host was running are drained here too. They are not this
    /// service's — nothing here created them, and it learns of them only now — but the alternative is
    /// leaving them to container disposal, which happens after the graceful shutdown window has closed,
    /// so a tenant's running jobs would be abandoned rather than waited for. There is no second hosted
    /// service and nothing is resolved at start; a container with no runtime tenants asks a question
    /// that answers nothing.
    /// </para>
    /// </remarks>
    private async ValueTask ShutdownSchedulers(CancellationToken cancellationToken)
    {
        List<HostedScheduler> toShutDown = Interlocked.Exchange(ref schedulers, []);

        // Each under its own name, so AddQuartzHostedService("acme", o => o.WaitForJobsToComplete = true)
        // configures a tenant that did not exist when that line was written.
        foreach (IScheduler tenant in serviceProvider.GetService<SchedulerRuntime>()?.TakeLiveSchedulers() ?? [])
        {
            toShutDown.Add(new HostedScheduler(tenant, options.Get(tenant.SchedulerName)));
        }

        // Every shutdown is started before any of them is awaited, so that the waits for running jobs
        // overlap. A scheduler that throws before it yields is captured rather than left to abandon the
        // schedulers after it in the list.
        List<Task> shutdowns = new List<Task>(toShutDown.Count);
        foreach (HostedScheduler hosted in toShutDown)
        {
            try
            {
                shutdowns.Add(hosted.Scheduler.Shutdown(hosted.Options.WaitForJobsToComplete, cancellationToken).AsTask());
            }
            catch (Exception e)
            {
                shutdowns.Add(Task.FromException(e));
            }
        }

        List<Exception>? exceptions = null;
        foreach (Task shutdown in shutdowns)
        {
            try
            {
                await shutdown.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                exceptions ??= [];
                exceptions.Add(e);
            }
        }

        if (exceptions is { Count: > 0 })
        {
            throw new AggregateException("One or more scheduler shutdowns failed.", exceptions);
        }
    }

    /// <summary>
    /// A scheduler this service runs, together with the options registered under its name.
    /// </summary>
    private readonly record struct HostedScheduler(IScheduler Scheduler, QuartzHostedServiceOptions Options);
}
