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
using System.Globalization;
using Microsoft.Extensions.Logging;
using Quartz.Configuration;
using Quartz.Diagnostics;
using Quartz.Impl.Triggers;
using Quartz.Impl;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Core;

/// <summary>
/// This is the heart of Quartz, an indirect implementation of the <see cref="IScheduler" />
/// interface, containing methods to schedule <see cref="IJob" />s,
/// register <see cref="IJobListener" /> instances, etc.
/// </summary>
/// <seealso cref="IScheduler" />
/// <seealso cref="QuartzSchedulerThread" />
/// <seealso cref="IJobStore" />
/// <seealso cref="IThreadPool" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
internal sealed class QuartzScheduler
{
    private readonly ILogger<QuartzScheduler> logger;
    private static readonly Version version;

    internal readonly QuartzSchedulerResources resources = null!;
    private readonly TimeProvider timeProvider;

    internal readonly QuartzSchedulerThread schedThread = null!;
    private readonly List<ISchedulerListener> internalSchedulerListeners = new List<ISchedulerListener>(10);

    /// <summary>
    /// Guards <see cref="internalSchedulerListeners" />. A dedicated lock rather than the list itself, so
    /// that what is synchronized on is an object nothing outside this class can reach.
    /// </summary>
    private readonly Lock internalSchedulerListenersLock = new();

    /// <summary>
    /// <see cref="internalSchedulerListeners" /> as the notifications read it: rebuilt by every change,
    /// under <see cref="internalSchedulerListenersLock" />, and never written to afterwards (#3865).
    /// </summary>
    private ISchedulerListener[] internalSchedulerListenerSnapshot = [];

    /// <summary>
    /// The registered and the internal scheduler listeners in one array, with the two snapshots it was
    /// built from, so that it is built once per change rather than once per notification.
    /// </summary>
    private SchedulerListenerList? schedulerListenerList;

    private IJobFactory jobFactory = new PropertySettingJobFactory();
    private readonly ExecutingJobsManager jobMgr;
    private readonly List<object> holdToPreventGc = new List<object>(5);

    /// <summary>
    /// Where the scheduler is in its lifecycle - the whole of it, in one field, so that no two readers
    /// can combine flags into different answers.
    /// </summary>
    private volatile SchedulerStatus status = SchedulerStatus.Created;

    private int shutdownInitiated;

    // Whether this scheduler has said that a job timeout given as data reached it with no middleware to
    // enforce it; see ReportJobTimeoutNotEnforced.
    private int jobTimeoutNotEnforcedReported;

    /// <summary>
    /// When the first start completed and the scheduler first ran: what <see cref="RunningSince" /> answers.
    /// <see langword="null" /> until then, after a first start that failed included.
    /// </summary>
    private DateTimeOffset? initialStart;

    /// <summary>
    /// Lets one start at a time run, so that each continues from where the one before it stopped.
    /// <see cref="Shutdown" /> passes through it too, once the start in progress has ended.
    /// </summary>
    private readonly SemaphoreSlim startGate = new(1, 1);

    /// <summary>
    /// Cancelled by <see cref="Shutdown" /> before it waits on <see cref="startGate" />, so that a start in
    /// progress ends rather than holding the shutdown up. A start links it into the token its steps are
    /// handed. Read only under <see cref="startGate" />, and disposed by the shutdown once it holds the gate,
    /// when no start can read it any more.
    /// </summary>
    private readonly CancellationTokenSource shutdownSignal = new();

    /// <summary>
    /// The start running now, under <see cref="startGate" />, or <see langword="null" />. Compared with
    /// <see cref="currentStart" /> to tell a call made from inside that start from one made beside it.
    /// </summary>
    private volatile object? startInProgress;

    /// <summary>
    /// The start the calling flow is inside of: set by a start for everything it calls, the store, the
    /// plugins, the listeners. A call of <see cref="Start" /> or <see cref="Shutdown" /> from there must not
    /// wait on <see cref="startGate" />, which that start holds.
    /// </summary>
    /// <remarks>
    /// It flows, as any <see cref="AsyncLocal{T}" /> does, into work a step launches. The loops Quartz launches
    /// clear it as they begin (<see cref="ForgetStartInProgress" />), as they clear <see cref="Activity.Current" />:
    /// the firing loop, the misfire handler and the cluster check-in. Work a plugin or a store of somebody else's
    /// launches keeps it, so a call from there while the start that launched it is still running does not wait.
    /// That cannot deadlock, and that start stops at its next step if the call was a shutdown; once the start has
    /// ended, the marker no longer matches and the call waits like any other.
    /// </remarks>
    private static readonly AsyncLocal<object?> currentStart = new();

    /// <summary>
    /// Clears the marker of the start in progress for the calling flow: what a loop the start launched calls first,
    /// since nothing it does belongs to that start.
    /// </summary>
    internal static void ForgetStartInProgress()
    {
        currentStart.Value = null;
    }

    /// <summary>
    /// Makes a start's move to <see cref="SchedulerStatus.Running" /> and a shutdown's claim one decision, so
    /// that a start never goes Running once a shutdown has begun.
    /// </summary>
    private readonly Lock runningGate = new();

    /// <summary>
    /// Called by a start the moment it has made the scheduler Running, under <see cref="runningGate" />: a test holds a
    /// start there to race a <see cref="Standby" /> or a second start against it. Null outside tests.
    /// </summary>
    internal Action? RunningDecidedForTesting { get; set; }

    // The first start's steps that have completed, each once: the job store's SchedulerStarted, then the
    // plugins in order, then the declared content's record. Read and written only under startGate.
    private bool jobStoreStarted;
    private int pluginsStarted;
    private bool declaredContentSettled;

    private volatile ExecutionLimits? executionLimits;

    /// <summary>
    /// Initializes the <see cref="QuartzScheduler"/> class.
    /// </summary>
    static QuartzScheduler()
    {
        var asm = typeof(QuartzScheduler).Assembly;
        version = asm.GetName().Version!;
    }

    /// <summary>
    /// Gets the version of the Quartz Scheduler.
    /// </summary>
    /// <value>The version.</value>
#pragma warning disable CA1822 // Mark members as static
    public string Version => version.ToString();
#pragma warning restore CA1822

    /// <summary>
    /// Gets the version major.
    /// </summary>
    /// <value>The version major.</value>
    public static string VersionMajor => version.Major.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the version minor.
    /// </summary>
    /// <value>The version minor.</value>
    public static string VersionMinor => version.Minor.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the version iteration.
    /// </summary>
    /// <value>The version iteration.</value>
    public static string VersionIteration => version.Build.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the scheduler signaler.
    /// </summary>
    /// <value>The scheduler signaler.</value>
    public ISchedulerSignaler SchedulerSignaler { get; } = null!;

    /// <summary>
    /// <see cref="NotifyJobListenersProgressChanged" /> as the delegate each reporting firing's
    /// <see cref="FireProgressWriter" /> holds, made once here rather than once per firing that reports.
    /// </summary>
    internal Func<IJobExecutionContext, FireInstanceProgress, CancellationToken, ValueTask> JobProgressAnnouncer { get; }

    /// <summary>
    /// The <see cref="IScheduler" /> facade this scheduler is seen through — the one handed to every
    /// listener callback and to every <see cref="IJobExecutionContext" />.
    /// </summary>
    /// <remarks>
    /// Built once here rather than by whoever assembles the scheduler, so that there is exactly one
    /// facade per scheduler and it exists from the moment the scheduler does. A notification must
    /// never construct one: two facades over one scheduler would compare unequal, and a listener that
    /// remembers the scheduler it was told about would remember a different object each time.
    /// </remarks>
    public IScheduler Scheduler { get; }

    /// <summary>
    /// Returns the name of the <see cref="QuartzScheduler" />.
    /// </summary>
    public string SchedulerName => resources.Name;

    /// <summary>
    /// Returns the instance Id of the <see cref="QuartzScheduler" />.
    /// </summary>
    public string SchedulerInstanceId => resources.InstanceId;

    /// <summary>
    /// Returns the <see cref="SchedulerContext" /> of the <see cref="IScheduler" />.
    /// </summary>
    public SchedulerContext SchedulerContext { get; } = new SchedulerContext();

    /// <summary>
    /// Gets or sets a value indicating whether to signal on scheduling change.
    /// </summary>
    /// <value>
    /// 	<c>true</c> if scheduler should signal on scheduling change; otherwise, <c>false</c>.
    /// </value>
    public bool SignalOnSchedulingChange { get; set; } = true;

    /// <summary>
    /// Where the scheduler is in its lifecycle.
    /// </summary>
    public SchedulerStatus Status => status;

    /// <summary>
    /// Gets the job store class.
    /// </summary>
    /// <remarks>
    /// The store that keeps the data, not whatever is wrapped around it. Every store a container builds
    /// carries at least a tracing decorator, and this type name is what <see cref="SchedulerMetadata" />
    /// reports, what the dashboard shows and what the startup log line says — none of which is answered
    /// by naming a decorator.
    /// </remarks>
    /// <value>The job store class.</value>
    public Type JobStoreType => JobStores.Unwrap(resources.JobStore).GetType();

    /// <summary>
    /// Gets the thread pool class.
    /// </summary>
    /// <value>The thread pool class.</value>
    public Type ThreadPoolType => resources.ThreadPool.GetType();

    /// <summary>
    /// Gets the size of the thread pool.
    /// </summary>
    /// <value>The size of the thread pool.</value>
    public int ThreadPoolSize => resources.ThreadPool.PoolSize;

    /// <summary>
    /// Return a list of <see cref="IJobExecutionContext" /> objects that
    /// represent all currently executing Jobs in this Scheduler instance.
    /// <para>
    /// This method is not cluster aware.  That is, it will only return Jobs
    /// currently executing in this Scheduler instance, not across the entire
    /// cluster.
    /// </para>
    /// <para>
    /// Note that the list returned is an 'instantaneous' snap-shot, and that as
    /// soon as it's returned, the true list of executing jobs may be different.
    /// </para>
    /// </summary>
    public List<IJobExecutionContext> GetCurrentlyExecutingJobs() => jobMgr.GetExecutingJobs;

    /// <summary>
    /// Register the given <see cref="ISchedulerListener" /> with the
    /// <see cref="IScheduler" />'s list of internal listeners.
    /// </summary>
    public void AddInternalSchedulerListener(ISchedulerListener schedulerListener)
    {
        lock (internalSchedulerListenersLock)
        {
            internalSchedulerListeners.Add(schedulerListener);
            Volatile.Write(ref internalSchedulerListenerSnapshot, [.. internalSchedulerListeners]);
        }
    }

    /// <summary>
    /// Remove the given <see cref="ISchedulerListener" /> from the
    /// <see cref="IScheduler" />'s list of internal listeners.
    /// </summary>
    /// <returns>true if the identified listener was found in the list, and removed.</returns>
    public bool RemoveInternalSchedulerListener(ISchedulerListener schedulerListener)
    {
        lock (internalSchedulerListenersLock)
        {
            if (!internalSchedulerListeners.Remove(schedulerListener))
            {
                return false;
            }

            Volatile.Write(ref internalSchedulerListenerSnapshot, [.. internalSchedulerListeners]);
            return true;
        }
    }

    /// <summary>
    /// Get a List containing all of the <i>internal</i> <see cref="ISchedulerListener" />s
    /// registered with the <see cref="IScheduler" />.
    /// </summary>
    public List<ISchedulerListener> InternalSchedulerListeners
    {
        get
        {
            // A copy of the list itself, under its lock: nothing on a notification path reads this, so it
            // has no reason to go through the snapshot the notifications use.
            lock (internalSchedulerListenersLock)
            {
                return [.. internalSchedulerListeners];
            }
        }
    }

    /// <summary>
    /// Gets or sets the job factory.
    /// </summary>
    /// <value>The job factory.</value>
    public IJobFactory JobFactory
    {
        get => jobFactory;
        set
        {
            if (value is null)
            {
                Throw.ArgumentException("JobFactory cannot be set to null!");
            }

            logger.JobFactorySet(value);

            jobFactory = value;
        }
    }

    /// <summary>
    /// Create a <see cref="QuartzScheduler" /> with the given configuration
    /// properties.
    /// </summary>
    /// <seealso cref="QuartzSchedulerResources" />
    public QuartzScheduler(QuartzSchedulerResources resources) : this(resources, TimeProvider.System) { }

    /// <summary>
    /// Create a <see cref="QuartzScheduler" /> with the given configuration
    /// properties.
    /// </summary>
    /// <seealso cref="QuartzSchedulerResources" />
    public QuartzScheduler(QuartzSchedulerResources resources, TimeProvider timeProvider)
    {
        this.resources = resources;
        this.timeProvider = timeProvider;

        // Everything below is handed a logger from the same factory, which the container fills in when
        // it builds the resources. Nothing here reads the ambient LogProvider any more: an application
        // that configured logging and never heard of that static still sees the scheduler's own lines.
        ILoggerFactory loggerFactory = resources.LoggerFactory;
        logger = loggerFactory.CreateLogger<QuartzScheduler>();

        // The thread is created here but not started: constructing a scheduler must not have the side
        // effect of starting a thread, since the container constructs it. Start does that instead.
        schedThread = new QuartzSchedulerThread(this, resources);

        jobMgr = new ExecutingJobsManager();
        var errLogger = new ErrorLogger(loggerFactory.CreateLogger<ErrorLogger>());
        AddInternalSchedulerListener(errLogger);

        SchedulerSignaler = new SchedulerSignalerImpl(this, schedThread, loggerFactory.CreateLogger<SchedulerSignalerImpl>());
        Scheduler = new StdScheduler(this);
        JobProgressAnnouncer = NotifyJobListenersProgressChanged;

        logger.SchedulerCreated();
    }

    /// <summary>
    /// Adds an object that should be kept as reference to prevent
    /// it from being garbage collected.
    /// </summary>
    /// <param name="obj">The obj.</param>
    public void AddNoGCObject(object obj)
    {
        holdToPreventGc.Add(obj);
    }

    /// <summary>
    /// Removes the object from garbage collection protected list.
    /// </summary>
    /// <param name="obj">The obj.</param>
    public bool RemoveNoGCObject(object obj)
    {
        return holdToPreventGc.Remove(obj);
    }

    /// <summary>
    /// Starts the <see cref="QuartzScheduler" />'s threads that fire <see cref="ITrigger" />s.
    /// <para>
    /// All <see cref="ITrigger" />s that have misfired will
    /// be passed to the appropriate TriggerListener(s).
    /// </para>
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first start is a sequence of steps, each of which completes once: the job store's
    /// <see cref="IJobStore.SchedulerStarted" />, each plugin's <see cref="ISchedulerPlugin.Start" /> in
    /// order, and the declared content's record, closed or pruned (#4412, #4415). A start after one that
    /// failed continues from the step that failed, and runs none that completed; the scheduler is
    /// <see cref="SchedulerStatus.Running" /> only once every step has. A start after
    /// <see cref="Standby" /> runs none of them: it tells the store the scheduler resumed.
    /// </para>
    /// <para>
    /// Starts run one at a time. One that finds another in progress waits for it, then continues from
    /// where it stopped, or returns if it completed. <see cref="Shutdown" /> ends a start in progress
    /// through its token and waits for it. A call made from inside a start, by the store, a plugin or a
    /// listener, does not wait for that start: <see cref="Start" /> returns, and <see cref="Shutdown" />
    /// goes on, the start stopping at its next step.
    /// </para>
    /// </remarks>
    public async ValueTask Start(CancellationToken cancellationToken = default)
    {
        SchedulerStatus current = status;
        if (current is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
        {
            Throw.SchedulerException("The Scheduler cannot be restarted after Shutdown() has been called.");
        }

        // Nothing to start, so nothing to announce. Re-emitting Starting/Started and telling the job store
        // the scheduler resumed would report transitions that did not happen, and a listener counting
        // starts would count this one. And from inside a start, that start finishes the job.
        if (current == SchedulerStatus.Running || IsInsideStartInProgress())
        {
            return;
        }

        await startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StartHoldingGate(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            startGate.Release();
        }
    }

    /// <summary>
    /// Whether the calling flow is inside the start that holds <see cref="startGate" /> now.
    /// </summary>
    /// <remarks>
    /// Compared with the start in progress rather than read as a flag, because what a start calls can start
    /// work of its own that outlives it, the store's loops and a plugin's timers among them, and that work
    /// carries the value with it: once the start has ended, a call from there waits like any other.
    /// </remarks>
    internal bool IsInsideStartInProgress()
    {
        return currentStart.Value is { } start && ReferenceEquals(start, startInProgress);
    }

    private async ValueTask StartHoldingGate(CancellationToken cancellationToken)
    {
        // Again, now that this start is the only one: the start it waited for may have completed, or a
        // shutdown may have begun meanwhile.
        SchedulerStatus current = status;
        if (current is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
        {
            Throw.SchedulerException("The Scheduler cannot be restarted after Shutdown() has been called.");
        }

        if (current == SchedulerStatus.Running)
        {
            return;
        }

        object start = new();
        object? outer = currentStart.Value;
        currentStart.Value = start;
        startInProgress = start;
        try
        {
            // Every start announces itself, a start that continues a failed first start included, as a start
            // after a refusal always has. SchedulerStarted is announced once the start has completed.
            await NotifySchedulerListenersStarting(cancellationToken).ConfigureAwait(false);

            if (initialStart is null)
            {
                await ContinueFirstStartUntilShutdown(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // A SchedulerStarting listener may have shut the scheduler down, store included.
                ThrowIfShutDownWhileStarting();
                await resources.JobStore.SchedulerResumed(cancellationToken).ConfigureAwait(false);
            }

            // A shutdown that has begun, from inside this start or past its wait for it, may have torn down
            // what the steps set up: the scheduler must not run over it. Decided under the gate the
            // shutdown's claim takes, so that a start never goes Running once a shutdown has begun.
            //
            // The loop runs before the scheduler says it does. Standby takes no gate: one that reads Running
            // pauses a loop that is already unpaused, and a start that finds Running finds the loop firing.
            // Both calls are synchronous; starting the loop is idempotent, so a start after Standby is fine.
            lock (runningGate)
            {
                if (Volatile.Read(ref shutdownInitiated) != 0)
                {
                    throw ShutDownWhileStarting(innerException: null);
                }

                // Before the loop starts, so a job it fires reads when the scheduler started; set only here,
                // past the shutdown check, so a start that failed or was ended leaves it null.
                initialStart ??= resources.TimeProvider.GetUtcNow();

                schedThread.Start();
                schedThread.TogglePause(pause: false);

                status = SchedulerStatus.Running;
                RunningDecidedForTesting?.Invoke();
            }

            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.SchedulerStarted(resources.GetUniqueIdentifier());
            }

            WarnIfSubscribedToTheLegacyDiagnosticListener();

            // Still inside the start, so a listener that shuts the scheduler down from here does not wait on
            // the gate this start holds.
            await NotifySchedulerListenersStarted(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            startInProgress = null;
            currentStart.Value = outer;
        }
    }

    /// <summary>
    /// Runs the first start's remaining steps on a token a shutdown cancels too, and says so when it was the
    /// shutdown that ended them.
    /// </summary>
    /// <remarks>
    /// A step only sees its token cancelled, so a store's own message would call a start the shutdown ended a
    /// cancelled one; it stays the inner exception.
    /// </remarks>
    private async ValueTask ContinueFirstStartUntilShutdown(CancellationToken cancellationToken)
    {
        using CancellationTokenSource stepsCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdownSignal.Token);
        try
        {
            await ContinueFirstStart(stepsCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (shutdownSignal.IsCancellationRequested
                                                   && !cancellationToken.IsCancellationRequested
                                                   && e.CancellationToken != shutdownSignal.Token)
        {
            throw ShutDownWhileStarting(e);
        }
    }

    /// <summary>
    /// Runs the steps of the first start that have not completed, from the one a failed start stopped at.
    /// </summary>
    /// <remarks>
    /// A step is recorded as complete only once it has returned, so a step that throws is run again by
    /// the next start, and one that returned never is. Each step's own contract makes running it again safe:
    /// a job store's <see cref="IJobStore.SchedulerStarted" /> releases what it set up when it throws, and a
    /// plugin that threw from <see cref="ISchedulerPlugin.Start" /> is started again, the plugins before it
    /// not. The record of what the declarations name stays open until the last step, so a plugin started
    /// by a later start still declares into it.
    /// </remarks>
    private async ValueTask ContinueFirstStart(CancellationToken cancellationToken)
    {
        if (!jobStoreStarted)
        {
            // A SchedulerStarting listener may have shut the scheduler down: a store shut down is never started
            // after it, where a clustered one would write a check-in row nothing removes.
            ThrowIfShutDownWhileStarting();
            await resources.JobStore.SchedulerStarted(cancellationToken).ConfigureAwait(false);
            jobStoreStarted = true;
        }

        List<ISchedulerPlugin> plugins = resources.SchedulerPlugins;
        while (pluginsStarted < plugins.Count)
        {
            ThrowIfShutDownWhileStarting();
            await plugins[pluginsStarted].Start(cancellationToken).ConfigureAwait(false);
            pluginsStarted++;
        }

        if (!declaredContentSettled)
        {
            ThrowIfShutDownWhileStarting();
            await SettleDeclaredContent(cancellationToken).ConfigureAwait(false);
            declaredContentSettled = true;
        }
    }

    /// <summary>
    /// Closes the record of what the declarations name, pruning the owned groups against it first when the
    /// scheduler is set to.
    /// </summary>
    /// <remarks>
    /// After the plugins, whose scheduling files are declarations too, and before the loop is unpaused, so
    /// this node never fires what the prune deletes (#4415). The record is closed either way: what it holds
    /// from here on is what this start declared (#4412). Both are safe to reach again: closing a closed
    /// record does nothing, and a prune computes what is left to delete from what the store holds then, so
    /// one cancelled half-way deletes the rest when it runs again.
    /// </remarks>
    private async ValueTask SettleDeclaredContent(CancellationToken cancellationToken)
    {
        if (resources.DeclaredContent is { Prunes: true } declared)
        {
            UndeclaredContentPruner pruner = new(Scheduler, declared, resources.LoggerFactory.CreateLogger<UndeclaredContentPruner>());
            await pruner.Prune(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            resources.DeclaredContent?.Close();
        }
    }

    /// <summary>
    /// Ends a start at its next step once a shutdown has begun. A cancellation to the caller, as a start the
    /// store's wait ended for the shutdown is (#4582).
    /// </summary>
    /// <remarks>
    /// Read only under <see cref="startGate" />, where <see cref="shutdownSignal" /> is not yet disposed.
    /// </remarks>
    private void ThrowIfShutDownWhileStarting()
    {
        if (shutdownSignal.IsCancellationRequested)
        {
            throw ShutDownWhileStarting(innerException: null);
        }
    }

    private OperationCanceledException ShutDownWhileStarting(Exception? innerException)
    {
        return new OperationCanceledException(
            $"The scheduler '{resources.Name}' was shut down while it was starting.",
            innerException,
            shutdownSignal.Token);
    }

    /// <summary>
    /// The <see cref="DiagnosticListener" /> 3.x published its activities on, kept only so that a
    /// subscriber to it can be noticed.
    /// </summary>
    /// <remarks>
    /// Nothing is ever written to it. OpenTelemetry's community package subscribes to a
    /// listener of this name and to two legacy activity sources, all three of which 4.x stopped
    /// producing — so an upgraded application that kept <c>AddQuartzInstrumentation()</c> sees no spans,
    /// no exception and no warning, and has nothing to go on. A subscriber can only attach to a listener
    /// that exists, so publishing one is what makes the mistake visible; <c>AllListeners</c> replays to a
    /// subscriber that arrives later, so the order the two are created in does not matter.
    /// </remarks>
    private static readonly DiagnosticListener legacyDiagnosticListener = new(QuartzInstrumentation.ActivitySourceName);

    /// <summary>
    /// Says, once in this scheduler's life, that it is running a firing whose job or trigger carries a job
    /// timeout it has no middleware to enforce (#4560).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called by the run shell only for a scheduler without the timeout middleware, so a scheduler with it pays
    /// nothing, and one that has said it pays a flag read. Until then it reads the two maps where they are,
    /// creating neither (#3802). A budget of zero asks for no timeout, so there is nothing to say about it.
    /// </para>
    /// <para>
    /// A <see cref="JobTimeoutAttribute" /> is not looked for: the attribute has been inert without
    /// <c>AddJobTimeout</c> since 4.0 and is documented so, and finding it would add a lookup by job type to
    /// every firing of every scheduler without the middleware. A budget given as data can reach a scheduler from
    /// another node, a scheduling file or an operator, which is why it is said.
    /// </para>
    /// </remarks>
    internal void ReportJobTimeoutNotEnforced(ITrigger trigger, IJobDetail jobDetail)
    {
        if (Volatile.Read(ref jobTimeoutNotEnforcedReported) != 0)
        {
            return;
        }

        TimeSpan? budget = JobTimeoutExtensions.Read(JobDataMaps.OrNull(trigger), out _)
                           ?? JobTimeoutExtensions.Read(JobDataMaps.OrNull(jobDetail), out _);
        if (budget > TimeSpan.Zero && Interlocked.Exchange(ref jobTimeoutNotEnforcedReported, 1) == 0)
        {
            logger.JobTimeoutNotEnforced(jobDetail.Key, trigger.Key, budget.Value);
        }
    }

    /// <summary>
    /// Says so, once per start, when something is listening where 4.x no longer speaks.
    /// </summary>
    private void WarnIfSubscribedToTheLegacyDiagnosticListener()
    {
        if (legacyDiagnosticListener.IsEnabled())
        {
            logger.LegacyDiagnosticListenerSubscribed(
                QuartzInstrumentation.ActivitySourceName,
                QuartzInstrumentation.ActivitySourceName,
                QuartzInstrumentation.MeterName);
        }
    }

    public ValueTask StartDelayed(
        TimeSpan delay,
        CancellationToken cancellationToken = default)
    {
        if (status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
        {
            Throw.SchedulerException(
                "The Scheduler cannot be restarted after Shutdown() has been called.");
        }

        // Checked here rather than left to the timer below. The wait runs on a task nobody observes, so
        // a delay the timer refuses faults that task, is collected without a word, and leaves a
        // scheduler that never starts — no exception, no log line, nothing pointing at the delay.
        if (delay < TimeSpan.Zero || delay > TimerLimits.MaxDelay)
        {
            Throw.ArgumentOutOfRangeException(
                nameof(delay),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A start delay is between zero and {TimerLimits.MaxDelay.TotalMilliseconds}ms ({TimerLimits.MaxDelay.TotalDays:0.#} days), which is as long as a timer will wait; {delay.TotalMilliseconds}ms is not."));
        }
#pragma warning disable MA0134
        Task.Run(async () =>
        {
            await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);

            try
            {
                await Start(cancellationToken).ConfigureAwait(false);
            }
            catch (SchedulerException se)
            {
                logger.DelayedStartFailed(se);
            }
        }, cancellationToken);
#pragma warning restore MA0134

        return default;
    }

    /// <summary>
    /// Temporarily halts the <see cref="QuartzScheduler" />'s firing of <see cref="ITrigger" />s.
    /// <para>
    /// The scheduler is not destroyed, and can be re-started at any time.
    /// </para>
    /// </summary>
    public async ValueTask Standby(CancellationToken cancellationToken = default)
    {
        ValidateState();

        if (status != SchedulerStatus.Running)
        {
            // Nothing to stand down, so nothing to announce. A scheduler that has never started is born
            // with its thread paused and a job store that was never told it was running, and one already
            // in standby is in the state being asked for - telling the listeners either way would report
            // a transition that did not happen. A never-started scheduler also stays Created rather than
            // becoming Standby: "built but never run" is the more precise of the two answers.
            return;
        }

        await StopFiring(cancellationToken).ConfigureAwait(false);

        status = SchedulerStatus.Standby;

        await NotifySchedulerListenersInStandbyMode(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the scheduler firing triggers, without saying why.
    /// </summary>
    /// <remarks>
    /// Shared by <see cref="Standby" /> and <see cref="Shutdown" />, which differ in what they tell the
    /// world afterwards: standby announces itself and is reversible, a shutdown neither.
    /// </remarks>
    private async ValueTask StopFiring(CancellationToken cancellationToken)
    {
        await resources.JobStore.SchedulerPaused(cancellationToken).ConfigureAwait(false);
        schedThread.TogglePause(pause: true);

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.SchedulerPaused(resources.GetUniqueIdentifier());
        }
    }

    /// <summary>
    /// When the scheduler's first start completed and it first ran; <see langword="null" /> until then, after
    /// a first start that failed included. A start that continues a failed one sets it when it completes.
    /// </summary>
    public DateTimeOffset? RunningSince => initialStart;

    /// <summary>
    /// Gets the number of jobs executed.
    /// </summary>
    /// <value>The number of jobs executed.</value>
    public int NumberOfJobsExecuted => jobMgr.NumJobsFired;

    /// <summary>
    /// Gets the number of jobs running in this process right now.
    /// </summary>
    /// <value>
    /// The number of executions this scheduler instance is hosting. Node-local by construction: it counts
    /// the contexts this process holds, so a cluster-wide answer comes from
    /// <see cref="IScheduler.QueryFireInstances" /> instead.
    /// </value>
    public int NumberOfJobsExecutingHere => jobMgr.NumJobsCurrentlyExecuting;

    /// <summary>
    /// Gets a value indicating whether this scheduler supports persistence.
    /// </summary>
    /// <value><c>true</c> if supports persistence; otherwise, <c>false</c>.</value>
    public bool SupportsPersistence => resources.JobStore.SupportsPersistence;

    public bool Clustered => resources.JobStore.Clustered;

    /// <summary>
    /// Which execution groups this node serves, or <see langword="null" /> for every group.
    /// </summary>
    internal ExecutionGroupRouting? ExecutionGroupRouting => resources.ExecutionGroupRouting;

    /// <summary>
    /// Whether the work this scheduler was running had finished by the time <see cref="Shutdown" />
    /// stopped waiting for it, or <see langword="null" /> while no shutdown has run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Shutdown" /> always completes, whether or not the work it was waiting for did, because
    /// everything after the wait — the job store, the plugins, the listeners — has to be told the
    /// scheduler stopped regardless. The fact that the wait was abandoned is therefore recorded rather
    /// than thrown, and this is where it is recorded.
    /// </para>
    /// <para>
    /// It is not the same question as <see cref="NumberOfJobsExecutingHere" />: the barrier covers each
    /// job's job store update as well as the job itself, and a job leaves that count before its update
    /// is issued. Read by <c>SchedulerRuntime.Restart</c>, which must not build the next generation of a
    /// scheduler over a store the previous one is still writing to — the recovery sweep a new generation
    /// runs at start is unfiltered by instance id, so it would delete a still-running job's fired-trigger
    /// row. Internal because it says something about a shutdown that has already happened, which only
    /// whoever performed it is in a position to ask.
    /// </para>
    /// <para>
    /// A shutdown that did not wait answers from the same barrier, over the window it gives dispatched
    /// executions to settle — so a job that finished within it makes this <see langword="true" /> rather
    /// than the count of executing jobs deciding, which never covered the store update.
    /// </para>
    /// </remarks>
    internal bool? RunningWorkDrained { get; private set; }

    /// <summary>
    /// How long a shutdown that is not waiting for its jobs lets the executions it has already
    /// dispatched report their completions before the job store is torn down.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A store round trip's worth, and no more. The window exists because a completion issued to a store
    /// that has already closed is refused, and leaves a firing's bookkeeping for somebody else to do —
    /// see <see cref="Shutdown" /> — and it is short because anything longer would be waiting for the
    /// jobs themselves, which is what <c>waitForJobsToComplete: true</c> is. Deliberately not
    /// configurable: an application that needs its executions to finish asks for the wait, and one that
    /// needs out now is not made to wait on a job by this.
    /// </para>
    /// <para>
    /// Measured on the system clock, not the scheduler's <see cref="TimeProvider" />: what it bounds is
    /// a job running and a store round trip, and both happen in wall time whatever clock the scheduler
    /// keeps. See <see cref="SettleDispatchedExecutions" />.
    /// </para>
    /// </remarks>
    private static readonly TimeSpan DispatchedExecutionSettleWindow = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The executions this scheduler has handed to the thread pool and that have not finished.
    /// </summary>
    /// <remarks>
    /// "Finished" is the whole of a firing — the job, its listeners, and the job store update that
    /// completes the trigger — because what the pool is handed is the whole run shell. That is what
    /// makes this a different question from <see cref="NumberOfJobsExecutingHere" />, which a job leaves
    /// before its store update is issued. Kept here rather than read off the thread pool because
    /// <see cref="IThreadPool.Drain" />'s default implementation waits however long the jobs take, and
    /// an unwaited shutdown must not become a waiting one because of which pool is installed.
    /// </remarks>
    private int dispatchedExecutions;

    /// <summary>
    /// Completed when <see cref="dispatchedExecutions" /> next reaches zero. Only a shutdown that is
    /// waiting for that ever installs one.
    /// </summary>
    private TaskCompletionSource? dispatchedExecutionsSettled;

    /// <summary>
    /// Counts an execution the scheduler thread is about to hand to the thread pool.
    /// </summary>
    internal void ExecutionDispatched()
    {
        Interlocked.Increment(ref dispatchedExecutions);
    }

    /// <summary>
    /// Counts an execution out again, once everything it does — its job store update included — is done.
    /// </summary>
    internal void ExecutionSettled()
    {
        if (Interlocked.Decrement(ref dispatchedExecutions) == 0)
        {
            Volatile.Read(ref dispatchedExecutionsSettled)?.TrySetResult();
        }
    }

    /// <summary>
    /// Waits out <see cref="DispatchedExecutionSettleWindow" /> for the executions in flight, and says
    /// whether they finished.
    /// </summary>
    /// <remarks>
    /// Reports rather than throws, exactly as the waiting branch's drain does: the rest of the shutdown
    /// has to run whether or not the work it gave a moment to took it.
    /// </remarks>
    private async ValueTask<bool> SettleDispatchedExecutions(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref dispatchedExecutions) == 0)
        {
            return true;
        }

        TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref dispatchedExecutionsSettled, settled);

        // Read again now that there is something to complete: an execution that finished between the
        // check above and the assignment decremented against no source at all, and nothing else would
        // ever complete this one.
        if (Volatile.Read(ref dispatchedExecutions) == 0)
        {
            settled.TrySetResult();
        }

        try
        {
            // The system clock deliberately, not the scheduler's. This bounds a wait for jobs to finish
            // and for their completions to reach the store, and both happen in wall time whatever clock
            // the scheduler keeps. Measured on the scheduler's provider it was no bound at all for a
            // scheduler whose clock nobody advances — a test's FakeTimeProvider — and a shutdown that did
            // not wait for its jobs waited for ever on one that was still running, the same trap the
            // misfire handler's and cluster manager's shutdown guards fell into (#3892).
            await settled.Task
                .WaitAsync(DispatchedExecutionSettleWindow, TimeProvider.System, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Halts the <see cref="QuartzScheduler" />'s firing of <see cref="ITrigger" />s,
    /// and cleans up all resources associated with the QuartzScheduler.
    /// <para>
    /// The scheduler cannot be re-started.
    /// </para>
    /// </summary>
    /// <param name="waitForJobsToComplete">
    /// if <see langword="true" /> the scheduler will not allow this method
    /// to return until all currently executing jobs have completed. If <see langword="false" /> it waits
    /// for no job, but still gives the executions already in flight
    /// <see cref="DispatchedExecutionSettleWindow" /> to report their completions, so that a firing
    /// which ends on the way out is recorded rather than left for a peer to recover.
    /// </param>
    /// <param name="cancellationToken">
    /// Bounds the scheduler's two waits, and nothing else: for a start in progress (see
    /// <see cref="EndStartInProgress" />), and for running jobs, the window above included. Cancelling it
    /// stops the scheduler waiting; it does not cancel the jobs, and it does not abandon the shutdown,
    /// which always runs to the end so that the job store, the plugins and the listeners are all told
    /// the scheduler has stopped.
    /// </param>
    public async ValueTask Shutdown(
        bool waitForJobsToComplete = false,
        CancellationToken cancellationToken = default)
    {
        // Atomic claim: two concurrent callers (say a hosted service's StopAsync and user code)
        // must not both run the shutdown sequence — the steps below are not idempotent. Under the gate a
        // start goes Running under, so that one of the two decides: a start that has not gone Running by
        // now never does.
        lock (runningGate)
        {
            if (status == SchedulerStatus.Shutdown || Interlocked.Exchange(ref shutdownInitiated, 1) == 1)
            {
                return;
            }

            status = SchedulerStatus.ShuttingDown;
        }

        try
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.SchedulerShuttingDown(resources.GetUniqueIdentifier());
            }

            await EndStartInProgress(cancellationToken).ConfigureAwait(false);

            // Firing stops here, but the scheduler does not pass through standby on its way down and no
            // listener is told that it did: a scheduler being torn down is not one waiting to be started
            // again, and saying so was inherited from Java rather than true.
            //
            // Not the caller's token, for the same reason as the teardown below: the shutdown is claimed
            // atomically and cannot be retried, so a step that gave up here would leave the scheduler
            // neither running nor shut down. The token bounds the waits for a start in progress and for
            // running jobs, and nothing else.
            await StopFiring(CancellationToken.None).ConfigureAwait(false);

            await schedThread.Halt(wait: false).ConfigureAwait(false);

            // The firing loop is brought to a full stop here, before anything it depends on is torn
            // down, and not — as it used to be — after the thread pool has been closed to new work.
            // TriggersFired commits a firing to the job store and advances the trigger before the
            // execution is handed to the pool, so a dispatch the pool refuses in between is an
            // occurrence that never happens and that nothing afterwards recovers: the trigger has
            // moved past it, and only a job asking for recovery would ever get it back (#3746). The
            // wait itself is not new — the same await ran a few lines further down — and it cannot
            // stall on the pool, since the loop waits for a free thread on its own token, which Halt
            // has just cancelled. What is new is that a shutdown which does not wait for its jobs now
            // gets the same guarantee one that does always had through Halt(wait: true).
            await schedThread.Shutdown().ConfigureAwait(false);

            await NotifySchedulerListenersShuttingDown(CancellationToken.None).ConfigureAwait(false);

            bool interruptRunningJobs = resources.ShutdownJobInterruption switch
            {
                ShutdownJobInterruption.Always => true,
                ShutdownJobInterruption.WhenWaitingForJobs => waitForJobsToComplete,
                ShutdownJobInterruption.WhenNotWaitingForJobs => !waitForJobsToComplete,
                _ => false
            };

            if (interruptRunningJobs)
            {
                var jobs = GetCurrentlyExecutingJobs().OfType<IInterruptableJobExecutionContext>();
                foreach (var job in jobs)
                {
                    try
                    {
                        // Recorded as the shutdown's, which is what lets a job that requests recovery be
                        // handed back rather than completed, when the store is set to.
                        job.InterruptForShutdown();
                    }
                    catch (ObjectDisposedException)
                    {

                    }
                }
            }

            if (waitForJobsToComplete)
            {
                // The caller's token bounds this wait, as it bounded the one for a start in progress: Drain reports
                // that it gave up rather than throwing, so everything below still runs. The barrier
                // covers each job's job store update as well as the job itself, because the pool was
                // handed the whole of the execution, of which that update is the last act.
                bool drained = await resources.ThreadPool.Drain(cancellationToken).ConfigureAwait(false);
                RunningWorkDrained = drained;

                if (!drained)
                {
                    logger.GaveUpWaitingForRunningJobs(resources.GetUniqueIdentifier());
                }
            }
            else
            {
                // Not a wait for the jobs — that is what the other branch is for, and this returns the
                // instant nothing is in flight — but the executions already dispatched are given a short
                // window to report what they did. A completion issued after the job store has closed is
                // refused by it: the ADO store answers one that arrives after Shutdown with "JobStore is
                // shutdown", so a firing that ran to completion is left with its fired-trigger row in
                // place and, for a DisallowConcurrentExecution job, its trigger BLOCKED — which only a
                // peer's cluster recovery settles, a check-in timeout later, and which nothing settles at
                // all outside a cluster until this node next starts (#3746). A job that is genuinely
                // still working is abandoned exactly as before once the window closes; its residue is
                // then a peer's to recover, which is the same answer a crashed node gets.
                bool drained = await SettleDispatchedExecutions(cancellationToken).ConfigureAwait(false);
                RunningWorkDrained = drained;

                // Loud, because this is a shutdown that abandoned work. The default is 3.x's and stays,
                // but "the process stopped and four jobs were half-done" is not something to find out
                // from the absence of a completion. Counted after the window rather than before it, so
                // that it names what was actually abandoned rather than what was merely in flight.
                int stillExecuting = GetCurrentlyExecutingJobs().Count;
                if (stillExecuting > 0)
                {
                    logger.ShuttingDownWithJobsStillExecuting(
                        resources.GetUniqueIdentifier(), stillExecuting, resources.ShutdownJobInterruption);
                }

                await resources.ThreadPool.Shutdown(waitForJobsToComplete: false, CancellationToken.None).ConfigureAwait(false);
            }

            // A firing that completed inside the window above has answered its waits. Past it the plugins, the
            // history and the job store close, so nothing could answer the rest (#4414).
            FiringWatches.ShutDown();

            // Same reasoning as the pool shutdown above: in hosted shutdown the caller's token is
            // the graceful-deadline token, which by design may already have fired while waiting for
            // jobs. A plugin, job store or listener that honoured it would abort the remaining
            // teardown and leave the scheduler wedged with no listener ever told it shut down.
            await ShutdownPlugins(CancellationToken.None).ConfigureAwait(false);

            await resources.JobStore.Shutdown(CancellationToken.None).ConfigureAwait(false);

            // Here rather than only in the finally below, so that "shut down" is a fact rather than an
            // intention: everything the scheduler owns is down by the time anything can read it, and the
            // listener about to hear the news reads the same answer as everyone else.
            status = SchedulerStatus.Shutdown;

            await NotifySchedulerListenersShutdown(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // Whatever happened above, the scheduler is down: the claim is one-shot, so a plugin or job
            // store that threw during teardown would otherwise leave it ShuttingDown for the rest of the
            // process - refusing work, and never reaching the state that says why. The happy path assigns
            // this earlier, so the SchedulerShutdown listener still reads Shutdown.
            status = SchedulerStatus.Shutdown;

            // And whatever happened above, no wait for a firing outlives it: a shutdown that threw before its
            // window was over would otherwise leave one with no timeout waiting for ever. A second call
            // finds nothing left to fail.
            FiringWatches.ShutDown();

            resources.SchedulerRepository.Remove(resources.Name, resources.InstanceId);
            holdToPreventGc.Clear();
        }

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.SchedulerShutdownComplete(resources.GetUniqueIdentifier());
        }
    }

    /// <summary>
    /// Ends a start in progress and waits for it, so that nothing below tears down what one of its steps is
    /// setting up: a job store's <see cref="IJobStore.Shutdown" /> never runs beside its
    /// <see cref="IJobStore.SchedulerStarted" />, nor a plugin's <see cref="ISchedulerPlugin.Shutdown" />
    /// beside its <see cref="ISchedulerPlugin.Start" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The start's steps are handed a token linked to <see cref="shutdownSignal" />, so a step that honours
    /// it ends, a store waiting for a clustered node to check in among them (#4582), and the start stops at
    /// its next step either way. What a step that failed had set up, it released, as its contract says.
    /// </para>
    /// <para>
    /// Called from inside the start, by a plugin or a listener, it does not wait: the start is waiting for
    /// it. The start stops when control returns to it, before its next step and before the loop starts.
    /// </para>
    /// <para>
    /// The wait is bounded by the shutdown's token, as its wait for running jobs is, so a step that ignores its
    /// token cannot hold a host's stop past its budget; with no token it is not bounded. Past it the shutdown
    /// goes on beside the step, and the start stops once the step returns. The ADO store's start-up then finds
    /// the store shut down and stops what it started; its first cluster check-in runs on the cluster manager's
    /// own token, which the store's shutdown cancels and waits for. The source is left undisposed for that
    /// start, and holds no timer.
    /// </para>
    /// </remarks>
    private async ValueTask EndStartInProgress(CancellationToken cancellationToken)
    {
        await shutdownSignal.CancelAsync().ConfigureAwait(false);

        if (IsInsideStartInProgress())
        {
            return;
        }

        try
        {
            await startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            // No start reads the source from here on: one that takes the gate next finds the scheduler
            // shutting down before it reaches the source.
            shutdownSignal.Dispose();
        }
        finally
        {
            startGate.Release();
        }
    }

    /// <summary>
    /// Refuses work once the scheduler is on its way down.
    /// </summary>
    /// <remarks>
    /// <see cref="SchedulerStatus.ShuttingDown" /> counts as shut down here: the shutdown has been
    /// claimed and cannot be abandoned, so accepting work would be accepting it into a scheduler whose
    /// job store is about to close under it.
    /// </remarks>
    public void ValidateState()
    {
        if (status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
        {
            Throw.SchedulerException("The Scheduler has been Shutdown.");
        }

        // other conditions to check (?)
    }

    /// <summary>
    /// Add the <see cref="IJob" /> identified by the given
    /// <see cref="IJobDetail" /> to the Scheduler, and
    /// associate the given <see cref="ITrigger" /> with it.
    /// <para>
    /// If the given Trigger does not reference any <see cref="IJob" />, then it
    /// will be set to reference the Job passed with it into this method.
    /// </para>
    /// </summary>
    /// <remarks>
    /// The store operation is chosen by <see cref="ScheduleJobOptions.Replace" /> rather than by which
    /// overload was called: storing without replacing is <see cref="IJobStore.ScheduleJob" />, exactly
    /// as it always has been, so that member keeps its caller and the span and metric a store reports
    /// for the ordinary call keep their names. Replacing goes through
    /// <see cref="IJobStore.ScheduleJobs" /> instead, because over-writing a job and its trigger has to
    /// be one store operation under one lock. So does storing paused, for the same reason, when the
    /// store can; see <see cref="PausedOnStore" /> for one that cannot.
    /// </remarks>
    public async ValueTask<DateTimeOffset> ScheduleJob(
        IJobDetail jobDetail,
        ITrigger trigger,
        ScheduleJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobDetail);
        ArgumentNullException.ThrowIfNull(trigger);
        ValidateState();

        IOperableTrigger trig = AsOperableTrigger(trigger);

        if (trigger.JobKey is null)
        {
            trig.JobKey = jobDetail.Key;
        }
        else if (!trigger.JobKey.Equals(jobDetail.Key))
        {
            Throw.SchedulerException("Trigger does not reference given job!");
        }

        AdjustSimpleTriggerStartTimeIfInPast(trig);
        ApplyDefaultMisfireHandling(trig);
        ApplyDefaultTimeZone(trig);
        trig.Validate();
        RefusePausedContinuation(trig, options.Paused);
        RetryPolicyResolution.EnsureReadable(jobDetail);

        PrepareJobData(jobDetail.JobDataMap);
        PrepareTriggerData(trig);

        ICalendar? calendar = null;
        if (trigger.CalendarName is not null)
        {
            calendar = await resources.JobStore.GetCalendar(trigger.CalendarName, cancellationToken).ConfigureAwait(false);
            if (calendar is null)
            {
                Throw.SchedulerException($"Calendar not found: {trigger.CalendarName}");
            }
        }

        DateTimeOffset? ft = trig.ComputeFirstFireTimeUtc(calendar);

        if (!ft.HasValue)
        {
            var message = $"Based on configured schedule, the given trigger '{trigger.Key}' will never fire.";
            Throw.SchedulerException(message);
        }

        WarnOfWildcardSeconds(trig);

        ScheduleJobOptions storeOptions = ForStore(options);
        if (storeOptions.Replace || storeOptions.Paused)
        {
            // One store operation rather than an AddJob followed by an AddTrigger: the store takes its
            // lock once, so a caller replacing a job and its trigger together cannot be seen half
            // applied and cannot lose a race with another node doing the same thing.
            Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> one = new(1) { [jobDetail] = [trig] };
            await resources.JobStore.ScheduleJobs(one, storeOptions, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await resources.JobStore.ScheduleJob(jobDetail, trig, cancellationToken).ConfigureAwait(false);
        }

        List<TriggerKey> paused = await PausedOnStore(options, [trig.Key], cancellationToken).ConfigureAwait(false);

        await NotifySchedulerListenersJobAdded(jobDetail, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(trigger.NextFireTimeUtc);
        await NotifySchedulerListenersScheduled(trigger, cancellationToken).ConfigureAwait(false);
        await NotifySchedulerListenersStoredPaused(paused, cancellationToken).ConfigureAwait(false);

        return ft.Value;
    }

    /// <summary>
    /// What the store is handed of <paramref name="options" />: all of it for a store that says
    /// <see cref="IJobStore.SupportsStoringPaused" />, and for one that does not only what it understood
    /// before a trigger could be stored paused.
    /// </summary>
    private ScheduleJobOptions ForStore(ScheduleJobOptions options)
    {
        return options.Paused && !resources.JobStore.SupportsStoringPaused
            ? new ScheduleJobOptions { Replace = options.Replace }
            : options;
    }

    /// <summary>
    /// The triggers just stored that <paramref name="options" /> asked to be paused, and are.
    /// </summary>
    /// <remarks>
    /// A store that says <see cref="IJobStore.SupportsStoringPaused" /> stored them paused, in the operation
    /// that stored them. For one that does not, they are paused here, straight after the store call: the
    /// fallback, which leaves a window in which a trigger due at once can be acquired and fire. A trigger
    /// that fired and finished in that window is not paused, and is not in the answer.
    /// </remarks>
    private async ValueTask<List<TriggerKey>> PausedOnStore(
        ScheduleJobOptions options,
        List<TriggerKey> stored,
        CancellationToken cancellationToken)
    {
        if (!options.Paused || stored.Count == 0)
        {
            return [];
        }

        if (resources.JobStore.SupportsStoringPaused)
        {
            return stored;
        }

        PauseDetails? details = options.Pause;
        if (stored.Count == 1)
        {
            bool moved = PauseDetails.SaysNothing(details)
                ? await resources.JobStore.PauseTrigger(stored[0], cancellationToken).ConfigureAwait(false)
                : await resources.JobStore.PauseTriggerWith(stored[0], details, cancellationToken).ConfigureAwait(false);
            return moved ? stored : [];
        }

        return PauseDetails.SaysNothing(details)
            ? await resources.JobStore.PauseTriggers(stored, cancellationToken).ConfigureAwait(false)
            : await resources.JobStore.PauseTriggersWith(stored, details, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses a continuation asked to be stored paused: it waits for its parent's firing rather than for
    /// a resume, and is released by that firing whatever a pause would have said.
    /// </summary>
    private static void RefusePausedContinuation(IOperableTrigger trigger, bool paused)
    {
        if (paused && !trigger.Continuation.IsNone)
        {
            Throw.SchedulerException(
                $"Trigger '{trigger.Key}' is a continuation, which waits for its parent rather than for a resume, so it cannot be stored paused.");
        }
    }

    private async ValueTask NotifySchedulerListenersStoredPaused(List<TriggerKey> paused, CancellationToken cancellationToken)
    {
        foreach (TriggerKey key in paused)
        {
            await NotifySchedulerListenersPausedTrigger(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Schedule the given <see cref="ITrigger" /> with the
    /// <see cref="IJob" /> identified by the <see cref="ITrigger" />'s settings.
    /// </summary>
    public async ValueTask<DateTimeOffset> ScheduleJob(
        ITrigger trigger,
        ScheduleJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        (IOperableTrigger trig, DateTimeOffset firstFireTimeUtc) = await PrepareTriggerToStore(trigger, cancellationToken).ConfigureAwait(false);
        RefusePausedContinuation(trig, options.Paused);

        // Replacing is the store's own operation, taken under the store's lock, so an upsert is one
        // call rather than a CheckExists / UnscheduleJob / ScheduleJob a caller has to serialize itself.
        // Storing paused is too, when the store can.
        await resources.JobStore.AddTrigger(trig, AddTriggerOptions.From(ForStore(options)), cancellationToken).ConfigureAwait(false);
        List<TriggerKey> paused = await PausedOnStore(options, [trig.Key], cancellationToken).ConfigureAwait(false);

        NotifySchedulerThread(trigger.NextFireTimeUtc);
        await NotifySchedulerListenersScheduled(trigger, cancellationToken).ConfigureAwait(false);
        await NotifySchedulerListenersStoredPaused(paused, cancellationToken).ConfigureAwait(false);

        return firstFireTimeUtc;
    }

    /// <summary>
    /// Schedule the given trigger, letting the store decide under its lock what becomes of a trigger
    /// already stored under its key.
    /// </summary>
    /// <remarks>
    /// A kept trigger was not stored, so nothing is signalled: the scheduler thread's next fire time and
    /// the listeners' view of the schedule are what they were.
    /// </remarks>
    public async ValueTask<ScheduleTriggerResult> ScheduleTrigger(
        ITrigger trigger,
        TriggerConflict onConflict,
        CancellationToken cancellationToken = default)
    {
        TriggerConflictResolution.RequireDefined(onConflict, nameof(onConflict));
        (IOperableTrigger trig, DateTimeOffset firstFireTimeUtc) = await PrepareTriggerToStore(trigger, cancellationToken).ConfigureAwait(false);

        ScheduleTriggerResult result = await resources.JobStore.StoreTrigger(trig, onConflict, cancellationToken).ConfigureAwait(false);

        if (result.Outcome == ScheduleOutcome.Kept)
        {
            return result;
        }

        NotifySchedulerThread(trigger.NextFireTimeUtc);
        await NotifySchedulerListenersScheduled(trigger, cancellationToken).ConfigureAwait(false);

        // The time computed here, which a store that only echoes what it was handed cannot disagree with.
        return result with { NextFireTimeUtc = firstFireTimeUtc };
    }

    /// <summary>
    /// What storing a trigger on its own needs first: the scheduler running, the trigger valid, its
    /// calendar found and its first fire time computed.
    /// </summary>
    private async ValueTask<(IOperableTrigger Trigger, DateTimeOffset FirstFireTimeUtc)> PrepareTriggerToStore(
        ITrigger trigger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ValidateState();

        IOperableTrigger trig = AsOperableTrigger(trigger);
        AdjustSimpleTriggerStartTimeIfInPast(trig);
        ApplyDefaultMisfireHandling(trig);
        ApplyDefaultTimeZone(trig);
        trig.Validate();

        PrepareTriggerData(trig);

        ICalendar? calendar = null;
        if (trigger.CalendarName is not null)
        {
            calendar = await resources.JobStore.GetCalendar(trigger.CalendarName, cancellationToken).ConfigureAwait(false);
            if (calendar is null)
            {
                Throw.SchedulerException($"Calendar not found: {trigger.CalendarName}");
            }
        }

        DateTimeOffset? ft = trig.ComputeFirstFireTimeUtc(calendar);

        if (!ft.HasValue)
        {
            var message = $"Based on configured schedule, the given trigger '{trigger.Key}' will never fire.";
            Throw.SchedulerException(message);
        }

        WarnOfWildcardSeconds(trig);

        return (trig, ft.Value);
    }

    /// <summary>
    /// Add the given <see cref="IJob" /> to the Scheduler - with no associated
    /// <see cref="ITrigger" />. The <see cref="IJob" /> will be 'dormant' until
    /// it is scheduled with a <see cref="ITrigger" />, or <see cref="IScheduler.TriggerJob" />
    /// is called for it.
    /// <para>
    /// The <see cref="IJob" /> must by definition be 'durable' unless
    /// <see cref="AddJobOptions.StoreNonDurableWhileAwaitingScheduling" /> is set, otherwise
    /// SchedulerException will be thrown.
    /// </para>
    /// </summary>
    public async ValueTask AddJob(
        IJobDetail jobDetail,
        AddJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobDetail);
        ValidateState();

        if (!options.StoreNonDurableWhileAwaitingScheduling && !jobDetail.Durable)
        {
            Throw.SchedulerException(
                $"Job '{jobDetail.Key}' was added with no trigger, so it must be durable. Build it with StoreDurably(), "
                + "or pass AddJobOptions.StoreNonDurableWhileAwaitingScheduling to keep it until a trigger is scheduled for it.");
        }

        RetryPolicyResolution.EnsureReadable(jobDetail);
        PrepareJobData(jobDetail.JobDataMap);

        await resources.JobStore.AddJob(jobDetail, options, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await NotifySchedulerListenersJobAdded(jobDetail, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Delete the identified <see cref="IJob" /> from the Scheduler - and any
    /// associated <see cref="ITrigger" />s.
    /// </summary>
    /// <returns> true if the Job was found and deleted.</returns>
    public async ValueTask<bool> DeleteJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        bool result = false;

        // The keys of the job's triggers, which a listing reads without turning a row back into a trigger: a trigger
        // whose stored row cannot be read is deleted with its job, where reading the triggers failed the delete and
        // left the job stored (#4603).
        PagedResult<TriggerHeader> triggers = await resources.JobStore.QueryTriggers(
            new TriggerQuery { Job = jobKey, Take = PagedQuery.All },
            cancellationToken).ConfigureAwait(false);

        foreach (TriggerHeader trigger in triggers.Items)
        {
            // A trigger listed above can be gone by now: a one-shot trigger that finished its last firing removes
            // itself, and another caller or node can remove one. Gone is what the delete wants, so it goes on (#322).
            // Such a trigger is not one this call deleted, and neither is a non-durable job the store removed with its
            // last trigger: the answer is the one a call made a moment later would get.
            if (await UnscheduleJob(trigger.Key, cancellationToken).ConfigureAwait(false))
            {
                result = true;
            }
        }

        bool jobDeleted = await resources.JobStore.DeleteJob(jobKey, cancellationToken).ConfigureAwait(false);
        result = jobDeleted || result;
        if (result)
        {
            NotifySchedulerThread(null);
        }

        // Whoever removes the job announces it. A non-durable job goes with its last trigger above, as its orphan, and
        // the store announced that removal, as it does when the trigger finishes its last firing. So this call announces
        // only a job its own DeleteJob removed: announcing an orphaned one again told the listeners twice.
        if (jobDeleted)
        {
            await NotifySchedulerListenersJobDeleted(jobKey, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async ValueTask<List<JobKey>> DeleteJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);
        ValidateState();

        if (jobKeys.Count == 0)
        {
            return [];
        }

        List<JobKey> deleted = await resources.JobStore.DeleteJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        if (deleted.Count > 0)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            foreach (JobKey key in deleted)
            {
                await NotifySchedulerListenersJobDeleted(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return deleted;
    }

    /// <summary>
    /// Delete every job in the matching groups, signalling the change once and announcing each key.
    /// </summary>
    public async ValueTask<List<JobKey>> DeleteJobs(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        List<JobKey> deleted = await resources.JobStore.DeleteJobs(matcher, cancellationToken).ConfigureAwait(false);
        if (deleted.Count > 0)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            foreach (JobKey key in deleted)
            {
                await NotifySchedulerListenersJobDeleted(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return deleted;
    }

    public async ValueTask ScheduleJobs(
        IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>> triggersAndJobs,
        ScheduleJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggersAndJobs);
        ValidateState();

        // make sure all triggers refer to their associated job, materializing the operable
        // shape the store contract takes while validating each trigger
        Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> validated = new(triggersAndJobs.Count);

        // The batch's earliest first fire, which is what the scheduler thread is told: it wakes for the
        // batch only if that is before its next look at the store, as it does for one trigger (#3865).
        // A batch with no triggers says nothing about a time, and wakes it.
        DateTimeOffset? earliestFireTimeUtc = null;
        foreach (var pair in triggersAndJobs)
        {
            var job = pair.Key;
            var triggers = pair.Value;
            if (job is null) // there can be one of these (for adding a bulk set of triggers for pre-existing jobs)
            {
                continue;
            }

            RetryPolicyResolution.EnsureReadable(job);
            PrepareJobData(job.JobDataMap);

            if (triggers is null) // this is possible because the job may be durable, and not yet be having triggers
            {
                validated.Add(job, []);
                continue;
            }

            List<IOperableTrigger> operableTriggers = new(triggers.Count);
            foreach (var t in triggers)
            {
                var trigger = AsOperableTrigger(t);
                trigger.JobKey = job.Key;

                AdjustSimpleTriggerStartTimeIfInPast(trigger);
                ApplyDefaultMisfireHandling(trigger);
                ApplyDefaultTimeZone(trigger);
                trigger.Validate();
                RefusePausedContinuation(trigger, options.Paused);

                PrepareTriggerData(trigger);

                ICalendar? calendar = null;
                if (trigger.CalendarName is not null)
                {
                    calendar = await resources.JobStore.GetCalendar(trigger.CalendarName, cancellationToken).ConfigureAwait(false);
                    if (calendar is null)
                    {
                        var message = $"Calendar '{trigger.CalendarName}' not found for trigger: {trigger.Key}";
                        Throw.SchedulerException(message);
                    }
                }

                DateTimeOffset? ft = trigger.ComputeFirstFireTimeUtc(calendar);

                if (ft is null)
                {
                    var message = $"Based on configured schedule, the given trigger '{trigger.Key}' will never fire.";
                    Throw.SchedulerException(message);
                }

                if (earliestFireTimeUtc is null || ft.Value < earliestFireTimeUtc.Value)
                {
                    earliestFireTimeUtc = ft.Value;
                }

                WarnOfWildcardSeconds(trigger);
                operableTriggers.Add(trigger);
            }

            validated.Add(job, operableTriggers);
        }

        await resources.JobStore.ScheduleJobs(validated, ForStore(options), cancellationToken).ConfigureAwait(false);

        List<TriggerKey> paused = [];
        if (options.Paused)
        {
            List<TriggerKey> stored = [.. validated.Values.SelectMany(triggers => triggers).Select(trigger => trigger.Key)];
            paused = await PausedOnStore(options, stored, cancellationToken).ConfigureAwait(false);
        }

        NotifySchedulerThread(earliestFireTimeUtc);
        foreach (var pair in validated)
        {
            var job = pair.Key;
            var triggers = pair.Value;

            await NotifySchedulerListenersJobAdded(job, cancellationToken).ConfigureAwait(false);
            foreach (var trigger in triggers)
            {
                await NotifySchedulerListenersScheduled(trigger, cancellationToken).ConfigureAwait(false);
            }
        }

        await NotifySchedulerListenersStoredPaused(paused, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask ScheduleJob(
        IJobDetail jobDetail,
        IReadOnlyCollection<ITrigger> triggersForJob,
        ScheduleJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobDetail);
        ArgumentNullException.ThrowIfNull(triggersForJob);
        var triggersAndJobs = new Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>>();
        triggersAndJobs.Add(jobDetail, triggersForJob);
        return ScheduleJobs(triggersAndJobs, options, cancellationToken);
    }

    public async ValueTask<List<TriggerKey>> UnscheduleJobs(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        if (triggerKeys.Count == 0)
        {
            return [];
        }

        List<TriggerKey> unscheduled = await resources.JobStore.DeleteTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
        if (unscheduled.Count > 0)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            foreach (TriggerKey key in unscheduled)
            {
                await NotifySchedulerListenersUnscheduled(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return unscheduled;
    }

    /// <summary>
    /// Remove every trigger in the matching groups, signalling the change once and announcing each key.
    /// </summary>
    public async ValueTask<List<TriggerKey>> UnscheduleJobs(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        List<TriggerKey> unscheduled = await resources.JobStore.DeleteTriggers(matcher, cancellationToken).ConfigureAwait(false);
        if (unscheduled.Count > 0)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            foreach (TriggerKey key in unscheduled)
            {
                await NotifySchedulerListenersUnscheduled(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return unscheduled;
    }

    /// <summary>
    /// Remove the indicated <see cref="ITrigger" /> from the
    /// scheduler.
    /// </summary>
    public async ValueTask<bool> UnscheduleJob(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        if (await resources.JobStore.DeleteTrigger(triggerKey, cancellationToken).ConfigureAwait(false))
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersUnscheduled(triggerKey, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Remove (delete) the <see cref="ITrigger" /> with the
    /// given name, and store the new given one - which must be associated
    /// with the same job.
    /// </summary>
    /// <param name="triggerKey">the key of the trigger</param>
    /// <param name="newTrigger">The new <see cref="ITrigger" /> to be stored.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// 	<see langword="null" /> if a <see cref="ITrigger" /> with the given
    /// name and group was not found and removed from the store, otherwise
    /// the first fire time of the newly scheduled trigger.
    /// </returns>
    public ValueTask<DateTimeOffset?> RescheduleJob(
        TriggerKey triggerKey,
        ITrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
        return RescheduleJobWith(triggerKey, newTrigger, default, cancellationToken);
    }

    /// <summary>
    /// <see cref="RescheduleJob" />, with what the replacement does with the pause of the trigger it replaces.
    /// </summary>
    /// <remarks>
    /// The options go to the store with the replace, which decides the pause under its lock: options that ask
    /// for nothing go through <see cref="IJobStore.ReplaceTrigger" />, as a plain reschedule always has, and any
    /// others through <see cref="IJobStore.ReplaceTriggerWith" />. Nothing is read here first.
    /// </remarks>
    public async ValueTask<DateTimeOffset?> RescheduleJobWith(
        TriggerKey triggerKey,
        ITrigger newTrigger,
        RescheduleJobOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ArgumentNullException.ThrowIfNull(newTrigger);
        ValidateState();

        var trigger = AsOperableTrigger(newTrigger);
        RefusePausedContinuation(trigger, options.Paused);
        ITrigger? oldTrigger = await GetTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        if (oldTrigger is null)
        {
            return null;
        }

        trigger.JobKey = oldTrigger.JobKey;
        AdjustSimpleTriggerStartTimeIfInPast(trigger);
        ApplyDefaultMisfireHandling(trigger);
        bool rezoned = ApplyDefaultTimeZone(trigger);
        trigger.Validate();

        PrepareTriggerData(trigger);

        ICalendar? calendar = null;
        if (newTrigger.CalendarName is not null)
        {
            calendar = await resources.JobStore.GetCalendar(newTrigger.CalendarName, cancellationToken).ConfigureAwait(false);
            if (calendar is null)
            {
                // Rescheduling validates the calendar the same way scheduling does. Storing a
                // trigger whose calendar cannot be found leaves it in place but never fires it,
                // which is far harder to diagnose than a failed call.
                Throw.SchedulerException($"Calendar not found: {newTrigger.CalendarName}");
            }
        }

        DateTimeOffset? ft;
        if (!rezoned && trigger.NextFireTimeUtc is not null && trigger.NextFireTimeUtc >= trigger.StartTimeUtc)
        {
            // use a cloned trigger so that we don't lose possible forcefully set next fire time
            var clonedTrigger = (IOperableTrigger) trigger.Clone();
            ft = clonedTrigger.ComputeFirstFireTimeUtc(calendar);
        }
        else
        {
            // Either the trigger carries no fire times yet, or the ones it carries are behind the start
            // time it now has - which is what AdjustSimpleTriggerStartTimeIfInPast above leaves behind
            // when the caller passes an instance that was already scheduled once. A trigger stored that
            // way fires at the stale next fire time and then, because GetFireTimeAfter answers with the
            // start time for anything before it, immediately again at its own start; the job store keeps
            // whichever next fire time it is handed, so this is the only place that can say no to it.
            // Or the scheduler's default has just given the trigger its zone, and a next fire time it
            // carried was worked out in the zone it no longer has.
            ft = trigger.ComputeFirstFireTimeUtc(calendar);
        }

        if (!ft.HasValue)
        {
            var message = $"Based on configured schedule, the given trigger '{trigger.Key}' will never fire.";
            Throw.SchedulerException(message);
        }

        WarnOfWildcardSeconds(trigger);

        bool replaced = options.SaysNothing
            ? await resources.JobStore.ReplaceTrigger(triggerKey, trigger, cancellationToken).ConfigureAwait(false)
            : await resources.JobStore.ReplaceTriggerWith(triggerKey, trigger, options, cancellationToken).ConfigureAwait(false);

        if (replaced)
        {
            NotifySchedulerThread(newTrigger.NextFireTimeUtc);
            await NotifySchedulerListenersUnscheduled(triggerKey, cancellationToken).ConfigureAwait(false);
            await NotifySchedulerListenersScheduled(newTrigger, cancellationToken).ConfigureAwait(false);

            // A pause of the options' own is announced, as a trigger scheduled paused is. A kept pause is the
            // one already announced when it was made.
            if (options.Paused)
            {
                await NotifySchedulerListenersPausedTrigger(trigger.Key, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            return null;
        }

        return ft;
    }

    /// <summary>
    /// Updates trigger metadata and selected settings without rescheduling.
    /// Fire times and trigger state are preserved. Supported properties include
    /// Description, Priority, JobDataMap, CalendarName, and MisfireInstruction.
    /// </summary>
    /// <param name="triggerKey">The key identifying the trigger to update.</param>
    /// <param name="update">The details to update. See <see cref="TriggerDetailsUpdate"/> for available properties.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns><see langword="true"/> if the trigger was found and updated, <see langword="false"/> if not found.</returns>
    public async ValueTask<bool> UpdateTriggerDetails(
        TriggerKey triggerKey,
        TriggerDetailsUpdate update,
        CancellationToken cancellationToken = default)
    {
        ValidateState();

        ArgumentNullException.ThrowIfNull(triggerKey);
        ArgumentNullException.ThrowIfNull(update);

        // The input half only. A map that reaches a store has to have its typed input normalized
        // whichever call carried it there, so this is the same rule as everywhere else — but the trace
        // context is deliberately not written here, because this is not a scheduling call. It updates
        // metadata on a trigger that is already scheduled and keeps its fire times, so the trace that
        // asked for the firing is the one that scheduled it, not the one that later edited its
        // description. Re-pointing the link at whoever ran an edit would make it say something false.
        PrepareJobData(update.JobDataMap);

        return await resources.JobStore.UpdateTriggerDetails(triggerKey, update, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the execution group limits for this scheduler node.
    /// </summary>
    internal void SetExecutionLimits(ExecutionLimits? limits)
    {
        executionLimits = limits;
    }

    /// <summary>
    /// Gets the currently configured execution group limits, or <see langword="null"/> if none are configured.
    /// </summary>
    internal ExecutionLimits? GetExecutionLimits() => executionLimits;

    /// <summary>
    /// Makes a job's data map ready to be stored.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Today that is one thing: turning a job input that is not yet a string into the string a store can
    /// hold. This is the write half of a typed job's round trip, and it lives here because here is the
    /// only place the value's <em>runtime</em> type is known — which is what has to be serialized. The
    /// read half is the default implementation of <see cref="IJob{TInput}" />, where the <em>static</em>
    /// type is known instead. Neither can do the other's job, which is why they are apart.
    /// </para>
    /// <para>
    /// Every entry point that takes a <see cref="JobDataMap" /> to be stored passes through here or
    /// through <see cref="PrepareTriggerData" />, so an input reaches a store as a string whichever way
    /// it was scheduled.
    /// </para>
    /// </remarks>
    private void PrepareJobData(JobDataMap? map)
    {
        JobInput.Normalize(map, resources.JobInputSerializer);
    }

    /// <summary>
    /// The execution group a manual firing of <paramref name="jobKey" /> counts against, so that it waits
    /// for its group's limit and runs only on a node that serves the group.
    /// </summary>
    /// <remarks>
    /// The order is <see cref="ManualFiringExecutionGroup" />'s. The HTTP API, the dashboard, the agents
    /// and job chaining all fire through <c>TriggerJob</c>, so they all arrive here.
    /// </remarks>
    private ValueTask<string?> ResolveManualExecutionGroup(JobKey jobKey, JobDataMap? firingData, CancellationToken cancellationToken)
    {
        return ManualFiringExecutionGroup.Resolve(resources.JobStore, jobKey, firingData, cancellationToken);
    }

    /// <summary>
    /// The one execution group every stored trigger of <paramref name="jobKey" /> carries, as the store
    /// answers it, for the extensions and plugins that resolve a manual firing's group through
    /// <see cref="StdScheduler" /> rather than through <c>TriggerJob</c>.
    /// </summary>
    /// <exception cref="SchedulerException">The scheduler has been shut down.</exception>
    internal ValueTask<string?> GetSharedExecutionGroup(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        return ManualFiringExecutionGroup.SharedGroupOf(resources.JobStore, jobKey, cancellationToken);
    }

    /// <summary>
    /// Makes a trigger's data map ready to be stored: everything <see cref="PrepareJobData" /> does, plus
    /// the trace context of whoever is scheduling it.
    /// </summary>
    /// <remarks>
    /// The trigger's map and not the job's, because a firing is what the trace is about and a job is
    /// fired by many triggers. It also keeps the two writes from ever meeting:
    /// <see cref="PersistJobDataAfterExecutionAttribute" /> writes back the job's map alone, so a
    /// persisted job can never carry a <c>traceparent</c> forward from the firing that wrote it.
    /// </remarks>
    private void PrepareTriggerData(IMutableTrigger trigger)
    {
        JobDataMap map = trigger.JobDataMap;
        JobInput.Normalize(map, resources.JobInputSerializer);
        WriteTraceContext(map);
    }

    /// <summary>
    /// Records the W3C trace context of the activity this trigger is being scheduled from, so that the
    /// firing — minutes, hours or days later, quite possibly on another node — can link back to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Write-<em>or-remove</em>: the scheduler stores the trigger object it was handed rather than a copy
    /// of it, so a trigger re-scheduled outside an activity would otherwise keep pointing at the trace
    /// that scheduled it the first time — the worst of the three answers, because a stale link is read
    /// as a true one.
    /// </para>
    /// <para>
    /// An activity whose id is not in the W3C format has no <c>traceparent</c> to record and is treated
    /// as no activity at all. Opting out with
    /// <see cref="QuartzSchedulerOptions.PropagateTraceContext" /> leaves the two keys entirely alone,
    /// including one an application wrote itself.
    /// </para>
    /// </remarks>
    private void WriteTraceContext(JobDataMap map)
    {
        if (!resources.PropagateTraceContext)
        {
            return;
        }

        // Read once: Activity.Current is an AsyncLocal, and the traceparent and the tracestate written
        // below have to come from the same activity.
        Activity? scheduledFrom = Activity.Current;

        if (scheduledFrom is not { IdFormat: ActivityIdFormat.W3C, Id: { } traceParent })
        {
            map.Remove(SchedulerConstants.TraceParent);
            map.Remove(SchedulerConstants.TraceState);
            return;
        }

        map[SchedulerConstants.TraceParent] = traceParent;

        if (scheduledFrom.TraceStateString is { Length: > 0 } traceState)
        {
            map[SchedulerConstants.TraceState] = traceState;
        }
        else
        {
            map.Remove(SchedulerConstants.TraceState);
        }
    }

    /// <summary>
    /// The scheduler and the job stores operate on <see cref="IOperableTrigger" />, and Quartz owns
    /// the implementations of <see cref="ITrigger" /> — so a trigger that implements only the read
    /// model is rejected with a clear error rather than an invalid-cast exception.
    /// </summary>
    private static IOperableTrigger AsOperableTrigger(ITrigger trigger)
    {
        if (trigger is not IOperableTrigger operableTrigger)
        {
            Throw.SchedulerException(
                $"Trigger '{trigger.Key}' of type {trigger.GetType().FullName} cannot be scheduled: " +
                "Quartz owns the implementations of ITrigger. Build triggers with TriggerBuilder, and " +
                "derive custom trigger types from TriggerBase; an object implementing only ITrigger is a read model.");
            return null!;
        }

        return operableTrigger;
    }

    /// <summary>
    /// Gives a trigger whose misfire instruction nobody stated the mapping of the scheduler's
    /// <see cref="QuartzSchedulerOptions.DefaultMisfireHandling" />, before it is validated and stored.
    /// </summary>
    /// <remarks>
    /// Here, as the trigger is stored, rather than as it misfires: the stored instruction is then always
    /// one somebody chose, every node follows the same number, and a node older than 4.6 reads it as it
    /// reads any other. The four store paths a caller schedules through all call it.
    /// </remarks>
    private void ApplyDefaultMisfireHandling(IOperableTrigger trigger)
    {
        MisfireDefaults.Apply(trigger, resources.DefaultMisfireHandling);
    }

    /// <summary>
    /// Gives a trigger whose time zone nobody stated the scheduler's
    /// <see cref="QuartzSchedulerOptions.DefaultTimeZone" />, before its first fire time is computed.
    /// </summary>
    /// <remarks>
    /// Before, because a zoned trigger's fire times are read in its zone. Here, as the trigger is stored,
    /// for the reason <see cref="ApplyDefaultMisfireHandling" /> gives: the stored zone is then always one
    /// somebody chose, and every node, an older one included, reads the same zone.
    /// </remarks>
    /// <returns>Whether the zone the trigger reads as changed.</returns>
    private bool ApplyDefaultTimeZone(IOperableTrigger trigger)
    {
        return TimeZoneDefaults.Apply(trigger, resources.DefaultTimeZone);
    }

    /// <summary>
    /// For a SimpleTrigger whose StartTimeUtc is in the past and has never fired,
    /// advance the start time to the current time so that ComputeFirstFireTimeUtc
    /// will produce a future fire time. This handles the case where a trigger is
    /// created well before it is actually scheduled.
    /// </summary>
    private void AdjustSimpleTriggerStartTimeIfInPast(IOperableTrigger trigger)
    {
        AdjustSimpleTriggerStartTimeIfInPast(trigger, timeProvider);
    }

    /// <inheritdoc cref="AdjustSimpleTriggerStartTimeIfInPast(IOperableTrigger)" />
    /// <remarks>
    /// Also called by the scheduling-data processor before it gives a re-applied trigger the previous fire
    /// time it had, which would otherwise skip this and leave the next fire time where it was not before.
    /// </remarks>
    internal static void AdjustSimpleTriggerStartTimeIfInPast(IOperableTrigger trigger, TimeProvider timeProvider)
    {
        if (trigger is ISimpleTrigger simpleTrigger
            && trigger.PreviousFireTimeUtc is null
            && simpleTrigger.RepeatCount != 0
            && simpleTrigger.RepeatInterval > TimeSpan.Zero)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (trigger.StartTimeUtc < now)
            {
                // Advance start time to the current time. ComputeFirstFireTimeUtc
                // will then correctly compute the first fire time from now, and
                // RepeatCount still controls how many times the trigger fires from
                // this new start.
                trigger.StartTimeUtc = now;
            }
        }
    }

    /// <summary>
    /// Warns of a cron trigger whose seconds field is <c>*</c> under a restricted minute or hour, which
    /// fires every second of each minute it matches.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Analyzer QZ0007 says this at build time for a literal; this is for an expression from
    /// configuration, a scheduling file or a database. Every call that stores a trigger of the caller's
    /// passes through here once per trigger, after the trigger has proven it will fire.
    /// </para>
    /// <para>
    /// Never on acquisition: a stored trigger would repeat it on every firing, sixty times a minute.
    /// </para>
    /// </remarks>
    private void WarnOfWildcardSeconds(IOperableTrigger trigger)
    {
        if (trigger is CronTriggerImpl { CronExpression: { HasWildcardSecondsUnderRestrictedMinuteOrHour: true } expression })
        {
            logger.CronWildcardSecondsUnderRestrictedMinuteOrHour(
                trigger.Key,
                expression.CronExpressionString,
                CronExpression.WithSecondsAtZero(expression.CronExpressionString));
        }
    }

    /// <summary>
    /// Trigger the identified <see cref="IJob" /> (Execute it now) - with a non-volatile trigger.
    /// </summary>
    public async ValueTask TriggerJob(
        JobKey jobKey,
        JobDataMap? data = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        // Before the map is marked and prepared: a template reads the data as the caller gave it.
        string? executionGroup = await ResolveManualExecutionGroup(jobKey, data, cancellationToken).ConfigureAwait(false);

        // The trigger SchedulerJobExtensions.TriggerJob<TInput> builds too, so the two firings are one shape.
        SimpleTriggerImpl trig = ManualFiring.CreateTrigger(jobKey, data, executionGroup, resources.TimeProvider);

        // After the map has been attached, and unconditionally: a fire-now with no data of its own is
        // still a firing worth linking back to whoever asked for it.
        PrepareTriggerData(trig);

        bool collision = true;
        while (collision)
        {
            try
            {
                await resources.JobStore.AddTrigger(trig, cancellationToken: cancellationToken).ConfigureAwait(false);
                collision = false;
            }
            catch (ObjectAlreadyExistsException)
            {
                trig.Key = ManualFiring.NewTriggerKey();
            }
        }

        NotifySchedulerThread(trig.NextFireTimeUtc);
        await NotifySchedulerListenersScheduled(trig, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Store and schedule the identified <see cref="IOperableTrigger"/>
    /// </summary>
    public async ValueTask TriggerJob(
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        ValidateState();

        trigger.ComputeFirstFireTimeUtc(null);

        // A group the caller named is kept; only a trigger without one is given its job's.
        if (trigger.ExecutionGroup is null && trigger.JobKey is { } jobKey)
        {
            trigger.ExecutionGroup = await ResolveManualExecutionGroup(jobKey, trigger.JobDataMap, cancellationToken).ConfigureAwait(false);
        }

        ManualFiring.Mark(trigger);
        PrepareTriggerData(trigger);

        bool collision = true;
        while (collision)
        {
            try
            {
                await resources.JobStore.AddTrigger(trigger, cancellationToken: cancellationToken).ConfigureAwait(false);
                collision = false;
            }
            catch (ObjectAlreadyExistsException)
            {
                trigger.Key = ManualFiring.NewTriggerKey();
            }
        }

        NotifySchedulerThread(trigger.NextFireTimeUtc);
        await NotifySchedulerListenersScheduled(trigger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" /> with the given name.
    /// </summary>
    public async ValueTask<bool> PauseTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        bool paused = await resources.JobStore.PauseTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        if (paused)
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersPausedTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        }

        return paused;
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" />s with the given keys, signalling the change once.
    /// </summary>
    public async ValueTask<List<TriggerKey>> PauseTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        if (triggerKeys.Count == 0)
        {
            return [];
        }

        List<TriggerKey> paused = await resources.JobStore.PauseTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
        await AnnouncePausedTriggers(paused, cancellationToken).ConfigureAwait(false);
        return paused;
    }

    /// <summary>
    /// Signals the scheduling change once for a key-set trigger pause, and raises
    /// <see cref="ISchedulerListener.TriggerPaused" /> for each key it applied to.
    /// </summary>
    private async ValueTask AnnouncePausedTriggers(List<TriggerKey> paused, CancellationToken cancellationToken)
    {
        if (paused.Count == 0)
        {
            return;
        }

        // One signal for the whole set: the scheduler thread reads a scheduling change as a
        // level, not an edge, so the recomputation it triggers covers every key at once.
        NotifySchedulerThread(null);
        foreach (TriggerKey triggerKey in paused)
        {
            await NotifySchedulerListenersPausedTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the given group.
    /// </summary>
    public async ValueTask<List<string>> PauseTriggerGroups(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var pausedGroups = await resources.JobStore.PauseTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(pausedGroups.Select(x => NotifySchedulerListenersPausedTriggers(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return pausedGroups;
    }

    /// <summary>
    /// Pause the <see cref="IJobDetail" /> with the given
    /// name - by pausing all of its current <see cref="ITrigger" />s.
    /// </summary>
    public async ValueTask<bool> PauseJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        bool found = await resources.JobStore.PauseJob(jobKey, cancellationToken).ConfigureAwait(false);
        if (found)
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersPausedJob(jobKey, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>
    /// Pause the <see cref="IJobDetail" />s with the given keys, signalling the change once.
    /// </summary>
    public async ValueTask<List<JobKey>> PauseJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);
        ValidateState();

        if (jobKeys.Count == 0)
        {
            return [];
        }

        List<JobKey> paused = await resources.JobStore.PauseJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        await AnnouncePausedJobs(paused, cancellationToken).ConfigureAwait(false);
        return paused;
    }

    /// <summary>
    /// Signals the scheduling change once for a key-set job pause, and raises
    /// <see cref="ISchedulerListener.JobPaused" /> for each key it applied to.
    /// </summary>
    private async ValueTask AnnouncePausedJobs(List<JobKey> paused, CancellationToken cancellationToken)
    {
        if (paused.Count == 0)
        {
            return;
        }

        NotifySchedulerThread(null);
        foreach (JobKey jobKey in paused)
        {
            await NotifySchedulerListenersPausedJob(jobKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pause all of the <see cref="IJobDetail" />s in the
    /// given group - by pausing all of their <see cref="ITrigger" />s.
    /// </summary>
    public async ValueTask<List<string>> PauseJobGroups(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var pausedGroups = await resources.JobStore.PauseJobGroups(matcher, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(pausedGroups.Select(x => NotifySchedulerListenersPausedJobs(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return pausedGroups;
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="ITrigger" /> with the given
    /// name.
    /// <para>
    /// If the <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    public async ValueTask<bool> ResumeTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        bool resumed = await resources.JobStore.ResumeTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        if (resumed)
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersResumedTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        }

        return resumed;
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="ITrigger" />s with the given keys, signalling the change
    /// once.
    /// </summary>
    public async ValueTask<List<TriggerKey>> ResumeTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        if (triggerKeys.Count == 0)
        {
            return [];
        }

        var resumed = await resources.JobStore.ResumeTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
        if (resumed.Count > 0)
        {
            NotifySchedulerThread(null);
            foreach (TriggerKey triggerKey in resumed)
            {
                await NotifySchedulerListenersResumedTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
            }
        }

        return resumed;
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="ITrigger" />s in the
    /// matching groups.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    public async ValueTask<List<string>> ResumeTriggerGroups(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var resumedGroups = await resources.JobStore.ResumeTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(resumedGroups.Select(x => NotifySchedulerListenersResumedTriggers(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return resumedGroups;
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="IJobDetail" /> with
    /// the given name.
    /// <para>
    /// If any of the <see cref="IJob" />'s<see cref="ITrigger" /> s missed one
    /// or more fire-times, then the <see cref="ITrigger" />'s misfire
    /// instruction will be applied.
    /// </para>
    /// </summary>
    public async ValueTask<bool> ResumeJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        bool found = await resources.JobStore.ResumeJob(jobKey, cancellationToken).ConfigureAwait(false);
        if (found)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            await NotifySchedulerListenersResumedJob(jobKey, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="IJobDetail" />s with the given keys, signalling the change
    /// once.
    /// </summary>
    public async ValueTask<List<JobKey>> ResumeJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);
        ValidateState();

        if (jobKeys.Count == 0)
        {
            return [];
        }

        var resumed = await resources.JobStore.ResumeJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        if (resumed.Count > 0)
        {
            NotifySchedulerThread(candidateNewNextFireTimeUtc: null);
            foreach (JobKey jobKey in resumed)
            {
                await NotifySchedulerListenersResumedJob(jobKey, cancellationToken).ConfigureAwait(false);
            }
        }

        return resumed;
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="IJobDetail" />s
    /// in the matching groups.
    /// <para>
    /// If any of the <see cref="IJob" /> s had <see cref="ITrigger" /> s that
    /// missed one or more fire-times, then the <see cref="ITrigger" />'s
    /// misfire instruction will be applied.
    /// </para>
    /// </summary>
    public async ValueTask<List<string>> ResumeJobGroups(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var resumedGroups = await resources.JobStore.ResumeJobGroups(matcher, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(resumedGroups.Select(x => NotifySchedulerListenersResumedJobs(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return resumedGroups;
    }

    /// <summary>
    /// Pause all triggers - equivalent of calling <see cref="PauseTriggerGroups" />
    /// with a matcher matching all known groups.
    /// <para>
    /// When <see cref="ResumeAll" /> is called (to un-pause), trigger misfire
    /// instructions WILL be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="ResumeAll" />
    /// <seealso cref="PauseJob" />
    public async ValueTask PauseAll(CancellationToken cancellationToken = default)
    {
        ValidateState();

        await resources.JobStore.PauseAll(cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await NotifySchedulerListenersPausedTriggers(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resume (un-pause) all triggers - equivalent of calling <see cref="ResumeTriggerGroups" />
    /// on every group.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="PauseAll" />
    public async ValueTask ResumeAll(CancellationToken cancellationToken = default)
    {
        ValidateState();

        await resources.JobStore.ResumeAll(cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await NotifySchedulerListenersResumedTriggers(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="PauseTrigger" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that <see cref="PauseDetails.SaysNothing">say nothing</see> are the reasonless pause, and
    /// the store is asked for exactly that: its <see cref="IJobStore.PauseTrigger" />.
    /// </remarks>
    public async ValueTask<bool> PauseTriggerWith(
        TriggerKey triggerKey,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        bool paused = await resources.JobStore.PauseTriggerWith(triggerKey, details, cancellationToken).ConfigureAwait(false);
        if (paused)
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersPausedTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        }

        return paused;
    }

    /// <summary>
    /// <see cref="PauseJob" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseJob" />.
    /// </remarks>
    public async ValueTask<bool> PauseJobWith(
        JobKey jobKey,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseJob(jobKey, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        bool found = await resources.JobStore.PauseJobWith(jobKey, details, cancellationToken).ConfigureAwait(false);
        if (found)
        {
            NotifySchedulerThread(null);
            await NotifySchedulerListenersPausedJob(jobKey, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>
    /// <see cref="PauseTriggerGroups" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseTriggerGroups" />.
    /// </remarks>
    public async ValueTask<List<string>> PauseTriggerGroupsWith(
        GroupMatcher<TriggerKey> matcher,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var pausedGroups = await resources.JobStore.PauseTriggerGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(pausedGroups.Select(x => NotifySchedulerListenersPausedTriggers(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return pausedGroups;
    }

    /// <summary>
    /// <see cref="PauseJobGroups" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseJobGroups" />.
    /// </remarks>
    public async ValueTask<List<string>> PauseJobGroupsWith(
        GroupMatcher<JobKey> matcher,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseJobGroups(matcher, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(matcher);
        ValidateState();

        var pausedGroups = await resources.JobStore.PauseJobGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await Task.WhenAll(pausedGroups.Select(x => NotifySchedulerListenersPausedJobs(x, cancellationToken).AsTask())).ConfigureAwait(false);
        return pausedGroups;
    }

    /// <summary>
    /// <see cref="PauseAll" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseAll" />.
    /// </remarks>
    public async ValueTask PauseAllWith(PauseDetails? details, CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            await PauseAll(cancellationToken).ConfigureAwait(false);
            return;
        }

        ValidateState();

        await resources.JobStore.PauseAllWith(details, cancellationToken).ConfigureAwait(false);
        NotifySchedulerThread(null);
        await NotifySchedulerListenersPausedTriggers(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="PauseTriggers" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseTriggers" />. Otherwise the store is asked once for the
    /// whole set, and the change is signalled once.
    /// </remarks>
    public async ValueTask<List<TriggerKey>> PauseTriggersWith(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        if (triggerKeys.Count == 0)
        {
            return [];
        }

        List<TriggerKey> paused = await resources.JobStore.PauseTriggersWith(triggerKeys, details, cancellationToken).ConfigureAwait(false);
        await AnnouncePausedTriggers(paused, cancellationToken).ConfigureAwait(false);
        return paused;
    }

    /// <summary>
    /// <see cref="PauseJobs" />, with the details handed to the store to record.
    /// </summary>
    /// <remarks>
    /// Details that say nothing are <see cref="PauseJobs" />.
    /// </remarks>
    public async ValueTask<List<JobKey>> PauseJobsWith(
        IReadOnlyCollection<JobKey> jobKeys,
        PauseDetails? details,
        CancellationToken cancellationToken = default)
    {
        if (PauseDetails.SaysNothing(details))
        {
            return await PauseJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(jobKeys);
        ValidateState();

        if (jobKeys.Count == 0)
        {
            return [];
        }

        List<JobKey> paused = await resources.JobStore.PauseJobsWith(jobKeys, details, cancellationToken).ConfigureAwait(false);
        await AnnouncePausedJobs(paused, cancellationToken).ConfigureAwait(false);
        return paused;
    }

    /// <summary>
    /// The pause the store recorded for the trigger.
    /// </summary>
    public ValueTask<PauseInfo?> GetTriggerPause(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        return resources.JobStore.GetTriggerPause(triggerKey, cancellationToken);
    }

    /// <summary>
    /// The pause the store recorded for the trigger group.
    /// </summary>
    public ValueTask<PauseInfo?> GetTriggerGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        ValidateState();

        return resources.JobStore.GetTriggerGroupPause(groupName, cancellationToken);
    }

    /// <summary>
    /// The pause the store recorded for the job group.
    /// </summary>
    public ValueTask<PauseInfo?> GetJobGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        ValidateState();

        return resources.JobStore.GetJobGroupPause(groupName, cancellationToken);
    }

    /// <summary>
    /// Get all <see cref="ITrigger" /> s that are associated with the
    /// identified <see cref="IJobDetail" />.
    /// </summary>
    public async ValueTask<List<ITrigger>> GetTriggersOfJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        var triggersForJob = await resources.JobStore.GetTriggersForJob(jobKey, cancellationToken).ConfigureAwait(false);

        var retValue = new List<ITrigger>(triggersForJob.Count);
        foreach (var trigger in triggersForJob)
        {
            retValue.Add(trigger);
        }
        return retValue;
    }

    /// <summary>
    /// Lists jobs matching the query, as <see cref="JobHeader" />s.
    /// </summary>
    public ValueTask<PagedResult<JobHeader>> QueryJobs(JobQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryJobs(query, cancellationToken);
    }

    /// <summary>
    /// Lists triggers matching the query, as <see cref="TriggerHeader" />s.
    /// </summary>
    public ValueTask<PagedResult<TriggerHeader>> QueryTriggers(TriggerQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryTriggers(query, cancellationToken);
    }

    /// <summary>
    /// Lists job groups matching the query.
    /// </summary>
    public ValueTask<PagedResult<JobGroup>> QueryJobGroups(JobGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryJobGroups(query, cancellationToken);
    }

    /// <summary>
    /// Lists trigger groups matching the query.
    /// </summary>
    public ValueTask<PagedResult<TriggerGroup>> QueryTriggerGroups(TriggerGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryTriggerGroups(query, cancellationToken);
    }

    /// <summary>
    /// Lists calendar names matching the query.
    /// </summary>
    public ValueTask<PagedResult<string>> QueryCalendarNames(CalendarQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryCalendarNames(query, cancellationToken);
    }

    /// <summary>
    /// Lists firings matching the query, from the job store — so with a persistent store, from the whole
    /// cluster rather than only this node.
    /// </summary>
    public ValueTask<PagedResult<FireInstance>> QueryFireInstances(FireInstanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateState();

        return resources.JobStore.QueryFireInstances(query, cancellationToken);
    }

    /// <summary>
    /// Lists the scheduler nodes the job store knows about, this node first.
    /// </summary>
    public ValueTask<List<ClusterNode>> QueryClusterNodes(CancellationToken cancellationToken = default)
    {
        ValidateState();

        return resources.JobStore.QueryClusterNodes(cancellationToken);
    }

    /// <summary>
    /// Retrieves the given jobs in one round trip.
    /// </summary>
    public ValueTask<List<IJobDetail>> GetJobDetails(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);
        ValidateState();

        return resources.JobStore.GetJobs(jobKeys, cancellationToken);
    }

    /// <summary>
    /// Retrieves the given triggers in one round trip.
    /// </summary>
    public async ValueTask<List<ITrigger>> GetTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        var triggers = await resources.JobStore.GetTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);

        var retValue = new List<ITrigger>(triggers.Count);
        foreach (var trigger in triggers)
        {
            retValue.Add(trigger);
        }
        return retValue;
    }

    /// <summary>
    /// Get the <see cref="IJobDetail" /> for the <see cref="IJob" />
    /// instance with the given name and group.
    /// </summary>
    public ValueTask<IJobDetail?> GetJobDetail(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        return resources.JobStore.GetJob(jobKey, cancellationToken);
    }

#pragma warning disable AsyncFixer01 // Unnecessary async/await usage
    /// <summary>
    /// Get the <see cref="ITrigger" /> instance with the given name and
    /// group.
    /// </summary>
    public async ValueTask<ITrigger?> GetTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        return await resources.JobStore.GetTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
    }
#pragma warning restore AsyncFixer01 // Unnecessary async/await usage

    /// <summary>
    /// Determine whether a <see cref="IJob"/> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="jobKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Job exists with the given identifier</returns>
    public ValueTask<bool> Exists(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ValidateState();

        return resources.JobStore.Exists(jobKey, cancellationToken);
    }

    /// <summary>
    /// Determine whether a <see cref="ITrigger" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <param name="triggerKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Trigger exists with the given identifier</returns>
    public ValueTask<bool> Exists(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        return resources.JobStore.Exists(triggerKey, cancellationToken);
    }

    /// <summary>
    /// Determine whether an <see cref="ICalendar" /> with the given name already exists within the
    /// scheduler.
    /// </summary>
    /// <param name="calendarName">the name to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a calendar is registered under the given name</returns>
    public ValueTask<bool> Exists(
        string calendarName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendarName);
        ValidateState();

        // A name nobody registered answers false, and a blank name is one of those — the same shape
        // GetCalendar and DeleteCalendar have, which is what "a blank calendar name is no calendar
        // name" means on this side of the store.
        return resources.JobStore.Exists(calendarName, cancellationToken);
    }

    /// <summary>
    /// Clears (deletes!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar" />s.
    /// </summary>
    public async ValueTask Clear(CancellationToken cancellationToken = default)
    {
        ValidateState();

        await resources.JobStore.Clear(cancellationToken).ConfigureAwait(false);
        await NotifySchedulerListenersUnscheduled(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Get the current state of the identified <see cref="ITrigger" />.
    /// </summary>
    /// <seealso cref="TriggerState" />
    public ValueTask<TriggerState> GetTriggerState(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        return resources.JobStore.GetTriggerState(triggerKey, cancellationToken);
    }

    public ValueTask<bool> ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        return resources.JobStore.ResetTriggerFromErrorState(triggerKey, cancellationToken);
    }

    /// <summary>
    /// Reset the <see cref="ITrigger" />s with the given keys from the error state, in one pass.
    /// </summary>
    /// <remarks>
    /// Resetting raises no listener event and signals no scheduling change, here as in the
    /// single-key form: the triggers it returns to the waiting state are picked up by the next
    /// acquisition cycle.
    /// </remarks>
    public ValueTask<List<TriggerKey>> ResetTriggersFromErrorState(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);
        ValidateState();

        if (triggerKeys.Count == 0)
        {
            return new ValueTask<List<TriggerKey>>([]);
        }

        return resources.JobStore.ResetTriggersFromErrorState(triggerKeys, cancellationToken);
    }

    /// <summary>
    /// Add (register) the given <see cref="ICalendar" /> to the Scheduler.
    /// </summary>
    public ValueTask AddCalendar(
        string calendarName,
        ICalendar calendar,
        AddCalendarOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendarName);
        ArgumentNullException.ThrowIfNull(calendar);
        ValidateState();
        return resources.JobStore.AddCalendar(calendarName, calendar, options, cancellationToken);
    }

    /// <summary>
    /// Delete the identified <see cref="ICalendar" /> from the Scheduler.
    /// </summary>
    /// <returns> true if the Calendar was found and deleted.</returns>
    public ValueTask<bool> DeleteCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendarName);
        ValidateState();
        return resources.JobStore.DeleteCalendar(calendarName, cancellationToken);
    }

    /// <summary>
    /// Get the <see cref="ICalendar" /> instance with the given name.
    /// </summary>
    public ValueTask<ICalendar?> GetCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendarName);
        ValidateState();
        return resources.JobStore.GetCalendar(calendarName, cancellationToken);
    }

    /// <summary>
    /// The listeners this scheduler notifies, and the matchers each of them was registered with.
    /// </summary>
    /// <remarks>
    /// Held as the implementation rather than as <see cref="IListenerManager" /> because the
    /// notification path asks it for listeners and matchers together, which is not something an
    /// application has any use for.
    /// </remarks>
    private readonly ListenerManagerImpl listenerManager = new();

    public IListenerManager ListenerManager => listenerManager;

    /// <summary>
    /// The waits for firings this scheduler's own completions answer (#4414).
    /// </summary>
    internal FiringWatches FiringWatches { get; } = new();

    /// <summary>
    /// Starts a wait for the next final completion of <paramref name="triggerKey" />.
    /// </summary>
    /// <param name="triggerKey">The trigger whose firing to wait for.</param>
    /// <param name="facade">The scheduler the wait reads the trigger's state through.</param>
    /// <exception cref="SchedulerException">The scheduler has been shut down.</exception>
    /// <exception cref="NotSupportedException">
    /// The scheduler is clustered and its recorder writes no history the other nodes share.
    /// </exception>
    internal FiringWatch Watch(TriggerKey triggerKey, IScheduler facade)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        ValidateState();

        IExecutionHistoryStore? history = resources.ExecutionHistory?.Invoke();
        bool clustered = Clustered;

        // A wait that works only when this node happens to run the firing is worse than none: another node's
        // completion reaches no signal here, so it is read from the history every node writes.
        if (clustered && history is null or Impl.InMemoryExecutionHistoryStore)
        {
            throw new NotSupportedException(
                $"The scheduler '{SchedulerName}' is clustered, so the firing may run on another node, and its execution history "
                + "is not one the other nodes write: a wait could not hear how such a firing ended. Call "
                + "UsePersistentStore(store => store.UseExecutionHistory()) on every node, and run "
                + "database/migrations/4.2/add_execution_history_<dialect>.sql.");
        }

        FiringSignal signal = FiringWatches.Watch(triggerKey);
        return new FiringWatch(triggerKey, facade, SchedulerName, history, pollsHistory: clustered, signal);
    }

    /// <summary>
    /// Notifies the job store that a vetoed firing is over.
    /// </summary>
    /// <remarks>
    /// The same store call as <see cref="NotifyJobStoreJobComplete" />, kept apart because the two
    /// say different things about the firing: this one ran no job at all.
    /// </remarks>
    public ValueTask NotifyJobStoreJobVetoed(
        TriggeredJobCompleteContext context,
        CancellationToken cancellationToken = default)
    {
        return resources.JobStore.FiringComplete(context, cancellationToken);
    }

    /// <summary>
    /// Notifies the job store job complete.
    /// </summary>
    public ValueTask NotifyJobStoreJobComplete(
        TriggeredJobCompleteContext context,
        CancellationToken cancellationToken = default)
    {
        return resources.JobStore.FiringComplete(context, cancellationToken);
    }

    /// <summary>
    /// Notifies the scheduler thread.
    /// </summary>
    private void NotifySchedulerThread(DateTimeOffset? candidateNewNextFireTimeUtc)
    {
        if (SignalOnSchedulingChange)
        {
            schedThread.SignalSchedulingChange(candidateNewNextFireTimeUtc);
        }
    }

    /// <summary>
    /// Every scheduler listener a notification goes to: the registered ones, then the internal ones.
    /// </summary>
    /// <remarks>
    /// An array, so a notification's <c>foreach</c> allocates no enumerator, and one built when the
    /// listeners change rather than for every notification (#3865). With no registered listeners it is
    /// the internal snapshot itself, which always holds the error logger.
    /// </remarks>
    private ISchedulerListener[] BuildSchedulerListenerList()
    {
        ISchedulerListener[] registered = listenerManager.GetSchedulerListenerArray();
        ISchedulerListener[] internals = Volatile.Read(ref internalSchedulerListenerSnapshot);
        if (registered.Length == 0)
        {
            return internals;
        }

        SchedulerListenerList? list = Volatile.Read(ref schedulerListenerList);
        if (list is null || !ReferenceEquals(list.Registered, registered) || !ReferenceEquals(list.Internal, internals))
        {
            // Notifications racing a change may each build one, and any of them may be the one kept;
            // one built from snapshots that are no longer current is rebuilt by the next notification.
            list = new SchedulerListenerList(registered, internals);
            Volatile.Write(ref schedulerListenerList, list);
        }

        return list.All;
    }

    /// <summary>
    /// The registered and the internal scheduler listeners in one array, and the two snapshots it was
    /// built from, which say when it is out of date.
    /// </summary>
    private sealed class SchedulerListenerList(ISchedulerListener[] registered, ISchedulerListener[] internals)
    {
        public ISchedulerListener[] Registered { get; } = registered;

        public ISchedulerListener[] Internal { get; } = internals;

        public ISchedulerListener[] All { get; } = [.. registered, .. internals];
    }

    /// <summary>
    /// Notifies the trigger listeners about fired trigger.
    /// </summary>
    /// <param name="context">The job execution context.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// <see langword="true"/> to vetoe the execution of the triggers; otherwise, <see langword="false"/>.
    /// </returns>
    public ValueTask<bool> NotifyTriggerListenersFired(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        AttachedListener<ITriggerListener, TriggerKey>[] listeners = listenerManager.GetAttachedTriggerListeners();

        return listeners.Length == 0 ? new ValueTask<bool>(false)
            : NotifyAwaited(listeners, context, cancellationToken);

        static async ValueTask<bool> NotifyAwaited(
            AttachedListener<ITriggerListener, TriggerKey>[] listeners,
            IJobExecutionContext context,
            CancellationToken cancellationToken)
        {
            bool vetoedExecution = false;
            foreach (AttachedListener<ITriggerListener, TriggerKey> attached in listeners)
            {
                if (!attached.Matches(context.Trigger.Key))
                {
                    continue;
                }

                ITriggerListener tl = attached.Listener;

                try
                {
                    await tl.TriggerFired(context.Trigger, context, cancellationToken).ConfigureAwait(false);

                    if (await tl.VetoJobExecution(context.Trigger, context, cancellationToken).ConfigureAwait(false))
                    {
                        vetoedExecution = true;
                    }
                }
                catch (Exception e)
                {
                    throw new JobExecutionProcessException(tl, context, e);
                }
            }

            return vetoedExecution;
        }
    }

    /// <summary>
    /// Notifies the trigger listeners about misfired trigger.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyTriggerListenersMisfired(
        ITrigger trigger,
        CancellationToken cancellationToken = default)
    {
        // Counted here rather than in a store, because this is the one place every store's misfire
        // handling arrives at: the in-memory store's own scan and the database store's misfire handler
        // both signal through here. Before the listeners, and outside the "are there any" check below,
        // so the count is of misfires rather than of misfires somebody was listening for.
        resources.Meters.TriggerMisfired(resources.Name, resources.InstanceId, trigger);

        AttachedListener<ITriggerListener, TriggerKey>[] listeners = listenerManager.GetAttachedTriggerListeners();

        return listeners.Length == 0 ? default
            : NotifyAwaited(Scheduler, listeners, trigger, cancellationToken);

        static async ValueTask NotifyAwaited(
            IScheduler scheduler,
            AttachedListener<ITriggerListener, TriggerKey>[] listeners,
            ITrigger trigger,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<ITriggerListener, TriggerKey> attached in listeners)
            {
                if (!attached.Matches(trigger.Key))
                {
                    continue;
                }

                ITriggerListener tl = attached.Listener;

                try
                {
                    await tl.TriggerMisfired(trigger, scheduler, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new SchedulerException($"TriggerListener '{tl.Name}' threw exception: {e.Message}", e);
                }
            }
        }
    }

    /// <summary>
    /// Notifies the trigger listeners that a firing was dropped by its trigger's
    /// <see cref="OverlapPolicy.Skip" />.
    /// </summary>
    /// <remarks>
    /// Not counted as a misfire, which it is not.
    /// </remarks>
    /// <param name="trigger">The trigger, with the dropped firing still its next fire time.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyTriggerListenersSkipped(
        ITrigger trigger,
        CancellationToken cancellationToken = default)
    {
        AttachedListener<ITriggerListener, TriggerKey>[] listeners = listenerManager.GetAttachedTriggerListeners();

        return listeners.Length == 0 ? default
            : NotifyAwaited(Scheduler, listeners, trigger, cancellationToken);

        static async ValueTask NotifyAwaited(
            IScheduler scheduler,
            AttachedListener<ITriggerListener, TriggerKey>[] listeners,
            ITrigger trigger,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<ITriggerListener, TriggerKey> attached in listeners)
            {
                if (!attached.Matches(trigger.Key))
                {
                    continue;
                }

                ITriggerListener tl = attached.Listener;

                try
                {
                    await tl.TriggerSkipped(trigger, scheduler, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new SchedulerException($"TriggerListener '{tl.Name}' threw exception: {e.Message}", e);
                }
            }
        }
    }

    /// <summary>
    /// Notifies the trigger listeners of completion.
    /// </summary>
    /// <param name="context">The job execution context.</param>
    /// <param name="instructionCode">The instruction code to report to triggers.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyTriggerListenersComplete(
        IJobExecutionContext context,
        SchedulerInstruction instructionCode,
        CancellationToken cancellationToken = default)
    {
        AttachedListener<ITriggerListener, TriggerKey>[] listeners = listenerManager.GetAttachedTriggerListeners();

        return listeners.Length == 0 ? default
            : NotifyAwaited(listeners, context, instructionCode, cancellationToken);

        static async ValueTask NotifyAwaited(
            AttachedListener<ITriggerListener, TriggerKey>[] listeners,
            IJobExecutionContext context,
            SchedulerInstruction instructionCode,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<ITriggerListener, TriggerKey> attached in listeners)
            {
                if (!attached.Matches(context.Trigger.Key))
                {
                    continue;
                }

                ITriggerListener tl = attached.Listener;

                try
                {
                    await tl.TriggerComplete(context.Trigger, context, instructionCode, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new JobExecutionProcessException(tl, context, e);
                }
            }
        }
    }

    /// <summary>
    /// Notifies the trigger listeners that a failed occurrence has run out of retries, and counts it.
    /// </summary>
    /// <param name="context">The job execution context of the attempt that gave up.</param>
    /// <param name="exception">What that attempt threw.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <remarks>
    /// The counter is incremented outside the "is anyone listening" check below, as the misfire counter
    /// is: what it counts is occurrences that gave up, not occurrences somebody had a listener for.
    /// </remarks>
    public ValueTask NotifyTriggerListenersRetriesExhausted(
        IJobExecutionContext context,
        JobExecutionException exception,
        CancellationToken cancellationToken = default)
    {
        resources.Meters.TriggerRetriesExhausted(resources.Name, resources.InstanceId, context.Trigger);

        AttachedListener<ITriggerListener, TriggerKey>[] listeners = listenerManager.GetAttachedTriggerListeners();

        return listeners.Length == 0 ? default
            : NotifyAwaited(listeners, context, exception, cancellationToken);

        static async ValueTask NotifyAwaited(
            AttachedListener<ITriggerListener, TriggerKey>[] listeners,
            IJobExecutionContext context,
            JobExecutionException exception,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<ITriggerListener, TriggerKey> attached in listeners)
            {
                if (!attached.Matches(context.Trigger.Key))
                {
                    continue;
                }

                ITriggerListener tl = attached.Listener;

                try
                {
                    await tl.TriggerRetriesExhausted(context.Trigger, context, exception, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new JobExecutionProcessException(tl, context, e);
                }
            }
        }
    }

    /// <summary>
    /// Notifies the job listeners about job to be executed.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyJobListenersToBeExecuted(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        // The scheduler's own record of the firing is kept outside the listener loop below, because a
        // listener that throws abandons that loop. JobRunShell then completes the firing without the
        // job having run and without anyone being told it was executed, so a record kept inside the
        // loop would list the firing as executing for as long as the process lived (#3502).
        jobMgr.FiringStarted(context);

        ValueTask notification = NotifyJobListeners(
            static (jl, context, jobExecutionException, cancellationToken) => jl.JobToBeExecuted(context, cancellationToken),
            context,
            null,
            cancellationToken);

        return notification.IsCompletedSuccessfully
            ? default
            : EndFiringIfNotificationFails(notification, jobMgr, context);

        static async ValueTask EndFiringIfNotificationFails(
            ValueTask notification,
            ExecutingJobsManager jobMgr,
            IJobExecutionContext context)
        {
            try
            {
                await notification.ConfigureAwait(false);
            }
            catch
            {
                // Nothing further will be notified for this firing, so this is the only place the
                // record of it can be taken back out.
                jobMgr.FiringEnded(context);
                throw;
            }
        }
    }

    /// <summary>
    /// Notifies the job listeners that job execution was vetoed.
    /// </summary>
    /// <param name="context">The job execution context.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyJobListenersWasVetoed(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return NotifyJobListeners(static (jl, context, jobExecutionException, cancellationToken) => jl.JobExecutionVetoed(context, cancellationToken),
            context,
            null,
            cancellationToken);
    }

    /// <summary>
    /// Notifies the job listeners that job was executed.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="jobExecutionException">The jobExecutionException.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifyJobListenersWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobExecutionException,
        CancellationToken cancellationToken = default)
    {
        // Taken out of the record before the listeners are told, and not by one of them: a listener
        // that throws here must not leave the firing showing as executing (#3502). It is also what
        // ShutdownDrainTest pins — the count drops before the job store update the firing ends with.
        jobMgr.FiringEnded(context);

        return NotifyJobListeners(static (jl, context, jobExecutionException, cancellationToken) => jl.JobWasExecuted(context, jobExecutionException, cancellationToken),
            context,
            jobExecutionException,
            cancellationToken);
    }

    /// <summary>
    /// Tells the job listeners whose matchers match the job what a running firing has reported.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="FireProgressWriter" />'s to call, through <see cref="JobProgressAnnouncer" />, at the
    /// cadence it writes the job store. Unlike the other job-listener notifications this one cannot
    /// cost the firing anything, so a listener that throws — or whose matcher does — is logged and the
    /// next listener is told regardless, rather than the loop being abandoned.
    /// </para>
    /// </remarks>
    internal ValueTask NotifyJobListenersProgressChanged(
        IJobExecutionContext context,
        FireInstanceProgress progress,
        CancellationToken cancellationToken = default)
    {
        AttachedListener<IJobListener, JobKey>[] listeners = listenerManager.GetAttachedJobListeners();
        return listeners.Length == 0 ? default : NotifyAwaited(listeners, context, progress, logger, cancellationToken);

        static async ValueTask NotifyAwaited(
            AttachedListener<IJobListener, JobKey>[] listeners,
            IJobExecutionContext context,
            FireInstanceProgress progress,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<IJobListener, JobKey> attached in listeners)
            {
                try
                {
                    if (attached.Matches(context.JobDetail.Key))
                    {
                        await attached.Listener.JobProgressChanged(context, progress, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception e)
                {
                    logger.JobProgressListenerFailed(attached.Name, context.FireInstanceId, context.JobDetail.Key, e);
                }
            }
        }
    }

    // optimized version to reduce state machine creations
    private ValueTask NotifyJobListeners(
        Func<IJobListener, IJobExecutionContext, JobExecutionException?, CancellationToken, ValueTask> notifyAction,
        IJobExecutionContext context,
        JobExecutionException? jobExecutionException,
        CancellationToken cancellationToken)
    {
        AttachedListener<IJobListener, JobKey>[] listeners = listenerManager.GetAttachedJobListeners();
        if (listeners.Length == 0)
        {
            return default;
        }

        return NotifyAwaited(listeners, notifyAction, context, jobExecutionException, cancellationToken);

        static async ValueTask NotifyAwaited(
            AttachedListener<IJobListener, JobKey>[] listeners,
            Func<IJobListener, IJobExecutionContext, JobExecutionException?, CancellationToken, ValueTask> notifyAction,
            IJobExecutionContext context,
            JobExecutionException? jobExecutionException,
            CancellationToken cancellationToken)
        {
            foreach (AttachedListener<IJobListener, JobKey> attached in listeners)
            {
                if (!attached.Matches(context.JobDetail.Key))
                {
                    continue;
                }

                IJobListener jl = attached.Listener;

                // The call to the listener is inside the guard, not an argument to it, so a listener
                // that throws before it hands anything back — a guard clause in a method that is not
                // async — is wrapped in the same exception as one that hands back a faulted task.
                // JobRunShell catches SchedulerException, and a raw exception escaping it left the
                // firing stranded and the job's other triggers blocked behind it (#3502).
                try
                {
                    await notifyAction(jl, context, jobExecutionException, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    throw new JobExecutionProcessException(jl, context, e);
                }
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about scheduler error.
    /// </summary>
    /// <param name="error">What went wrong, and what it went wrong for.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask NotifySchedulerListenersError(
        SchedulerErrorContext error,
        CancellationToken cancellationToken = default)
    {
        // build a list of all scheduler listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.SchedulerError(Scheduler, error, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfErrorFailed(e);
                logger.OriginalErrorForNotification(error.Message, error.Exception);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about job that was scheduled.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifySchedulerListenersScheduled(
        ITrigger trigger,
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners(trigger, static (l, s, t, ct) => l.JobScheduled(s, t, ct), static t => $"scheduled job. Trigger={t.Key}", cancellationToken);
    }

    /// <summary>
    /// Notifies the scheduler listeners about job that was unscheduled.
    /// </summary>
    public async ValueTask NotifySchedulerListenersUnscheduled(
        TriggerKey? triggerKey,
        CancellationToken cancellationToken = default)
    {
        // build a list of all scheduler listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                if (triggerKey is null)
                {
                    await sl.SchedulingDataCleared(Scheduler, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await sl.JobUnscheduled(Scheduler, triggerKey, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfUnscheduledJobFailed(triggerKey?.ToString() ?? "ALL DATA", e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about finalized trigger.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifySchedulerListenersFinalized(
        ITrigger trigger,
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners(trigger, static (l, s, t, ct) => l.TriggerFinalized(s, t, ct), static t => $"finalized trigger. Trigger={t.Key}", cancellationToken);
    }

    /// <summary>
    /// Notifies the scheduler listeners about paused trigger.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask NotifySchedulerListenersPausedTriggers(
        string? group,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.TriggersPaused(Scheduler, @group, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfPausedGroupFailed(group, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners that a trigger has been parked in the error state.
    /// </summary>
    public async ValueTask NotifySchedulerListenersTriggerInError(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        var schedListeners = BuildSchedulerListenerList();

        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.TriggerInError(Scheduler, triggerKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfTriggerInErrorFailed(triggerKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners that every trigger of a job has been parked in the error state.
    /// </summary>
    public async ValueTask NotifySchedulerListenersTriggersInError(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        var schedListeners = BuildSchedulerListenerList();

        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.TriggersInError(Scheduler, jobKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfJobTriggersInErrorFailed(jobKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about paused trigger.
    /// </summary>
    public async ValueTask NotifySchedulerListenersPausedTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.TriggerPaused(Scheduler, triggerKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfPausedTriggerFailed(triggerKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners resumed trigger.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask NotifySchedulerListenersResumedTriggers(
        string? group,
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners(group, static (l, s, g, ct) => l.TriggersResumed(s, g, ct), static g => $"resumed group: {g}", cancellationToken);
    }

    /// <summary>
    /// Notifies the scheduler listeners resumed trigger.
    /// </summary>
    public async ValueTask NotifySchedulerListenersResumedTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.TriggerResumed(Scheduler, triggerKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfResumedTriggerFailed(triggerKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about paused job.
    /// </summary>
    public async ValueTask NotifySchedulerListenersPausedJob(JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.JobPaused(Scheduler, jobKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfPausedJobFailed(jobKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about paused job.
    /// </summary>
    public async ValueTask NotifySchedulerListenersPausedJobs(
        string group,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.JobsPaused(Scheduler, @group, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfPausedGroupFailed(group, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about resumed job.
    /// </summary>
    public async ValueTask NotifySchedulerListenersResumedJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.JobResumed(Scheduler, jobKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfResumedJobFailed(jobKey, e);
            }
        }
    }

    /// <summary>
    /// Notifies the scheduler listeners about resumed job.
    /// </summary>
    public async ValueTask NotifySchedulerListenersResumedJobs(
        string group,
        CancellationToken cancellationToken = default)
    {
        // build a list of all job listeners that are to be notified...
        var schedListeners = BuildSchedulerListenerList();

        // notify all scheduler listeners
        foreach (var sl in schedListeners)
        {
            try
            {
                await sl.JobsResumed(Scheduler, @group, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationOfResumedGroupFailed(group, e);
            }
        }
    }

    public ValueTask NotifySchedulerListenersInStandbyMode(
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners<object?>(null, static (l, s, _, ct) => l.SchedulerInStandbyMode(s, ct), static _ => "inStandByMode", cancellationToken);
    }

    public ValueTask NotifySchedulerListenersStarted(
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners<object?>(null, static (l, s, _, ct) => l.SchedulerStarted(s, ct), static _ => "startup", cancellationToken);
    }

    public ValueTask NotifySchedulerListenersStarting(
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners<object?>(null, static (l, s, _, ct) => l.SchedulerStarting(s, ct), static _ => "scheduler starting", cancellationToken);
    }

    /// <summary>
    /// Notifies the scheduler listeners about scheduler shutdown.
    /// </summary>
    public ValueTask NotifySchedulerListenersShutdown(
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners<object?>(null, static (l, s, _, ct) => l.SchedulerShutdown(s, ct), static _ => "shutdown", cancellationToken);
    }

    public ValueTask NotifySchedulerListenersShuttingDown(
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners<object?>(null, static (l, s, _, ct) => l.SchedulerShuttingDown(s, ct), static _ => "shutting down", cancellationToken);
    }

    public ValueTask NotifySchedulerListenersJobAdded(
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners(jobDetail, static (l, s, job, ct) => l.JobAdded(s, job, ct), static _ => "job addition", cancellationToken);
    }

    public ValueTask NotifySchedulerListenersJobDeleted(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return NotifySchedulerListeners(jobKey, static (l, s, key, ct) => l.JobDeleted(s, key, ct), static _ => "job deletion", cancellationToken);
    }

    /// <summary>
    /// Tells every scheduler listener one thing, logging and carrying on past any listener that throws.
    /// </summary>
    /// <remarks>
    /// The call and the description a failure is logged under both take the notification's state rather
    /// than closing over it, and are static at every call site, so a notification allocates neither a
    /// closure nor its description: the description is only written for a listener that throws. A
    /// schedule sends two of these (#3865).
    /// </remarks>
    private async ValueTask NotifySchedulerListeners<TState>(
        TState state,
        Func<ISchedulerListener, IScheduler, TState, CancellationToken, ValueTask> notify,
        Func<TState, string> describe,
        CancellationToken cancellationToken)
    {
        foreach (ISchedulerListener listener in BuildSchedulerListenerList())
        {
            try
            {
                await notify(listener, Scheduler, state, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.ListenerNotificationFailed(describe(state), e);
            }
        }
    }

    /// <summary>
    /// Cancels the token of every executing firing of the identified job on this node, and, on a
    /// clustered store, asks the node running each of the others to do the same.
    /// </summary>
    public async ValueTask<bool> Interrupt(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        var interruptableJobs = GetCurrentlyExecutingJobs().OfType<IInterruptableJobExecutionContext>();

        // The firings that were cancelled, so that the notification can name each of them. A job without
        // [DisallowConcurrentExecution] can have several in flight, and one notification carrying only
        // the key cannot say which — or how many.
        List<string> interruptedFirings = [];

        foreach (var interruptableContext in interruptableJobs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var jobDetail = interruptableContext.JobDetail;
            if (jobKey.Equals(jobDetail.Key))
            {
                interruptableContext.Interrupt();
                interruptedFirings.Add(interruptableContext.FireInstanceId);
            }
        }

        foreach (string fireInstanceId in interruptedFirings)
        {
            await NotifyJobInterrupted(jobKey, fireInstanceId, cancellationToken).ConfigureAwait(false);
        }

        int requested = await RequestInterruptsElsewhere(jobKey, interruptedFirings, cancellationToken).ConfigureAwait(false);

        return interruptedFirings.Count > 0 || requested > 0;
    }

    /// <summary>
    /// Records an interrupt request against every executing firing of the job that this node did not
    /// interrupt itself, for the node running it to act on after its next check-in (#4071).
    /// </summary>
    /// <remarks>
    /// Only on a store that records requests, whose firings may run on another node. The listing is the
    /// store's, so it names every node's firings; the requests are recorded one at a time, and a firing that
    /// completed in between records nothing.
    /// </remarks>
    /// <returns>How many requests were recorded.</returns>
    private async ValueTask<int> RequestInterruptsElsewhere(
        JobKey jobKey,
        List<string> interruptedHere,
        CancellationToken cancellationToken)
    {
        IJobStore store = resources.JobStore;
        if (!RecordsInterruptRequests(store))
        {
            return 0;
        }

        PagedResult<FireInstance> executing = await store.QueryFireInstances(
            new FireInstanceQuery { Job = jobKey, Take = PagedQuery.All },
            cancellationToken).ConfigureAwait(false);

        int requested = 0;
        foreach (FireInstance firing in executing.Items)
        {
            if (interruptedHere.Contains(firing.FireInstanceId, StringComparer.Ordinal))
            {
                continue;
            }

            if (await store.RequestInterrupt(firing.FireInstanceId, cancellationToken).ConfigureAwait(false))
            {
                requested++;
            }
        }

        return requested;
    }

    /// <summary>
    /// Whether <paramref name="store" /> records interrupt requests for firings on other nodes: a clustered
    /// store, and a cluster observer — a dashboard's store-attached window (#4141) or an admin process's
    /// <c>UseClusterObserver()</c> (#4519) — which is no node of the cluster it reads.
    /// </summary>
    /// <remarks>
    /// Asked before listing the firings, so a store shared with nobody pays nothing for an interrupt that has
    /// no other node to reach.
    /// </remarks>
    private static bool RecordsInterruptRequests(IJobStore store)
    {
        return store.Clustered || JobStores.Unwrap(store) is Impl.AdoJobStore.AdoJobStoreBase { ClusterObserver: true };
    }

    /// <summary>
    /// Cancels the token of the one firing with the given fire instance id, when it runs on this node, and
    /// otherwise, on a clustered store, asks the node running it to.
    /// </summary>
    /// <param name="fireInstanceId">The firing to interrupt.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// <see langword="true" /> if the firing was found and interrupted here, or a request was recorded for
    /// it.
    /// </returns>
    public async ValueTask<bool> InterruptFireInstance(
        string fireInstanceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fireInstanceId);
        cancellationToken.ThrowIfCancellationRequested();

        // Looked up rather than scanned: the running executions are already keyed by fire instance id,
        // which is what this method is given.
        if (!jobMgr.TryGetExecutingJob(fireInstanceId, out var context)
            || context is not IInterruptableJobExecutionContext interruptableContext)
        {
            IJobStore store = resources.JobStore;
            return RecordsInterruptRequests(store)
                   && await store.RequestInterrupt(fireInstanceId, cancellationToken).ConfigureAwait(false);
        }

        interruptableContext.Interrupt();
        await NotifyJobInterrupted(interruptableContext.JobDetail.Key, fireInstanceId, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The entries a firing running on this node has logged after the reader's cursor (#4437).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Looked up as <see cref="InterruptFireInstance" /> looks a firing up, by its fire instance id, and read
    /// from the capture buffer beside its context, which exists only in this process. A firing this node does
    /// not run is <see cref="Impl.FireInstanceLogState.NotRunning" /> under this node's id, whatever node the
    /// request names: the caller tells a firing that ended from one that runs elsewhere by the node that
    /// answered.
    /// </para>
    /// <para>
    /// A scheduler that does not capture answers <see cref="Impl.FireInstanceLogState.NotCaptured" />, said from
    /// its middleware rather than from the firing: one that has not reached the capture middleware yet has no
    /// buffer either, and is <see cref="Impl.FireInstanceLogState.Running" /> with nothing logged.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The request's cursor or page size is out of range.</exception>
    internal Impl.FireInstanceLog ReadFireInstanceLog(Impl.FireInstanceLogRequest request)
    {
        Impl.FireInstanceLogs.Check(request);

        if (!jobMgr.TryGetExecutingJob(request.FireInstanceId, out IJobExecutionContext? context))
        {
            return Impl.FireInstanceLogs.NotRunning(SchedulerInstanceId, request.After);
        }

        if (!resources.CapturesExecutionLog)
        {
            return new Impl.FireInstanceLog(Impl.FireInstanceLogState.NotCaptured, SchedulerInstanceId, [], request.After, Missed: 0, HasMore: false);
        }

        Diagnostics.ExecutionLogBuffer? buffer = Diagnostics.ExecutionLogCapture.Find(context);
        if (buffer is null)
        {
            return new Impl.FireInstanceLog(Impl.FireInstanceLogState.Running, SchedulerInstanceId, [], request.After, Missed: 0, HasMore: false);
        }

        Diagnostics.ExecutionLogPage page = buffer.Read(request.After, request.Take, Impl.FireInstanceLogs.MaxAnswerBytes);
        return new Impl.FireInstanceLog(Impl.FireInstanceLogState.Running, SchedulerInstanceId, page.Entries, page.Next, page.Missed, page.HasMore);
    }

    /// <summary>
    /// Whether a read of this node's interrupt requests is queued or running, so that a check-in arriving
    /// while one is slow does not start a second beside it.
    /// </summary>
    private int interruptRequestPollRunning;

    /// <summary>
    /// Starts reading this node's interrupt requests from the store, and interrupting the firings they
    /// name, on the thread pool; what the store asks for after each check-in (#4071).
    /// </summary>
    /// <remarks>
    /// Returns at once. The read and the cancellations run off the caller's thread, which is the store's
    /// check-in loop: a job's cancellation callbacks run synchronously on whoever cancels its token, and one
    /// that blocked there would delay the check-in until the peers judged this node dead. The work item
    /// carries no execution context, so nothing ambient the check-in had reaches it.
    /// </remarks>
    internal void PollInterruptRequests()
    {
        if (status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref interruptRequestPollRunning, 1, 0) != 0)
        {
            return;
        }

        ThreadPool.UnsafeQueueUserWorkItem(
            static state => _ = state.RunInterruptRequestPoll(),
            this,
            preferLocal: false);
    }

    private async Task RunInterruptRequestPoll()
    {
        try
        {
            await DeliverInterruptRequests(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.InterruptRequestPollFailed(e);
        }
        finally
        {
            Volatile.Write(ref interruptRequestPollRunning, 0);
        }
    }

    /// <summary>
    /// Interrupts every firing on this node that the store holds an interrupt request for, as a local
    /// <see cref="InterruptFireInstance" /> does: the same token, and the same
    /// <see cref="ISchedulerListener.JobInterrupted(IScheduler, JobKey, string, CancellationToken)" /> notification.
    /// </summary>
    /// <remarks>
    /// A request stays on its firing's row until the firing completes, so the same one is read after every
    /// check-in. A firing whose token is already cancelled has been interrupted, by this or anything else,
    /// and is passed over, so it is interrupted and announced once. A request for a firing this node is not
    /// running yet — its fire committed, its job not started — is acted on by a later read.
    /// <para>
    /// A node running no firing does not read: every request it could answer names a firing it runs, so the
    /// read could deliver nothing (#4410). A firing that starts after this check is read for at the next
    /// check-in, as one that has not started yet is.
    /// </para>
    /// </remarks>
    /// <returns>How many firings were interrupted.</returns>
    internal async ValueTask<int> DeliverInterruptRequests(CancellationToken cancellationToken = default)
    {
        if (jobMgr.NumJobsCurrentlyExecuting == 0)
        {
            return 0;
        }

        List<string> requested = await resources.JobStore.GetInterruptRequests(cancellationToken).ConfigureAwait(false);

        int delivered = 0;
        foreach (string fireInstanceId in requested)
        {
            if (!jobMgr.TryGetExecutingJob(fireInstanceId, out IJobExecutionContext? context)
                || context is not IInterruptableJobExecutionContext interruptableContext
                || context.CancellationToken.IsCancellationRequested)
            {
                continue;
            }

            logger.InterruptRequestDelivered(fireInstanceId, context.JobDetail.Key);
            interruptableContext.Interrupt();
            await NotifyJobInterrupted(context.JobDetail.Key, fireInstanceId, cancellationToken).ConfigureAwait(false);
            delivered++;
        }

        return delivered;
    }

    private ValueTask NotifyJobInterrupted(JobKey jobKey, string fireInstanceId, CancellationToken cancellationToken)
    {
        return NotifySchedulerListeners(
            (JobKey: jobKey, FireInstanceId: fireInstanceId),
            static (l, s, firing, ct) => l.JobInterrupted(s, firing.JobKey, firing.FireInstanceId, ct),
            static _ => "job interruption",
            cancellationToken);
    }

    /// <summary>
    /// Tells every plugin the scheduler is shutting down, whether or not its <see cref="ISchedulerPlugin.Start" />
    /// ran: each was initialized as the scheduler was built, and a start that failed, or never came, leaves
    /// what that set up as much as a start that completed does.
    /// </summary>
    private async Task ShutdownPlugins(
        CancellationToken cancellationToken = default)
    {
        foreach (ISchedulerPlugin plugin in resources.SchedulerPlugins)
        {
            await plugin.Shutdown(cancellationToken).ConfigureAwait(false);
        }
    }
}