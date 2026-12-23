using System.Diagnostics;

using Microsoft.Extensions.Logging;

using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

internal sealed class ClusterManager
{
    private readonly ILogger<ClusterManager> logger;

    // keep constant lock requestor id for manager's lifetime
    private readonly Guid requestorId = Guid.NewGuid();

    private readonly AdoJobStoreBase jobStoreSupport;

    /// <summary>
    /// The loop's thread, created by <see cref="Initialize" /> once the first check-in has run; <see langword="null" />
    /// until then, and for good when a start failed before it got there.
    /// </summary>
    private QueuedTaskScheduler? taskScheduler;
    private readonly CancellationTokenSource cancellationTokenSource;

    /// <summary>
    /// The loop's token, read once here rather than off the source each time it is wanted: the source
    /// is released at shutdown, after which asking it for its token throws, while the token itself
    /// stays readable.
    /// </summary>
    private readonly CancellationToken cancellationToken;

    /// <summary>Whether <see cref="Shutdown" /> has already run, so that it runs exactly once.</summary>
    private int shutdownEntered;

    /// <summary>The loop, once <see cref="Initialize" /> has started it.</summary>
    private Task? task;

    /// <summary>The loop's start on its thread, which <see cref="task" /> unwraps.</summary>
    private Task<Task>? dispatch;

    /// <summary>The first check-in, which <see cref="Initialize" /> runs and <see cref="Shutdown" /> waits for.</summary>
    private Task<bool>? initialCheckIn;

    // Timeout for waiting for the cluster manager task during shutdown.
    // This prevents hanging if the scheduler was disposed before it could schedule the task.
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The least the loop sleeps: what an overdue check-in waits before it is attempted, and the floor
    /// under a retry that has almost no window left to land in.
    /// </summary>
    private static readonly TimeSpan ShortPause = TimeSpan.FromMilliseconds(100);

    /// <summary>The name of the unrecorded stand-in a check-in runs under. Nothing exports it.</summary>
    private const string CheckInPassName = "Quartz.ClusterManager.CheckIn";

    private int numFails;

    /// <summary>What the last check-in failed with, if it did, for <see cref="Initialize" /> to report.</summary>
    private Exception? lastFailure;

    /// <summary>
    /// When this node last wrote a check-in that reached the database — the timestamp its peers read.
    /// </summary>
    /// <remarks>
    /// Kept here rather than read off <see cref="AdoJobStoreBase.LastCheckin" />, which has a second
    /// writer: a check-in that fails to <em>read</em> the state table stamps it too, so that
    /// <c>CalcFailedIfAfter</c> does not count this node's own outage against its peers. The scan runs
    /// before the write, so that is the stamp a database blip leaves, and a retry timed from it would
    /// believe it had a whole window left when the peers' clock says otherwise (#3777). Starts at
    /// construction, as the store's own does.
    /// </remarks>
    private DateTimeOffset lastSuccessfulCheckIn;

    /// <remarks>
    /// The logger is handed over rather than created here, because it is the store's - and therefore the
    /// container's. Cluster recovery and check-in failures are among the log lines an application most
    /// wants and least expects to have to opt into.
    /// </remarks>
    internal ClusterManager(AdoJobStoreBase jobStoreSupport, ILogger<ClusterManager> logger)
    {
        this.jobStoreSupport = jobStoreSupport;
        this.logger = logger;
        cancellationTokenSource = new CancellationTokenSource();
        cancellationToken = cancellationTokenSource.Token;
        lastSuccessfulCheckIn = jobStoreSupport.timeProvider.GetUtcNow();
    }

    /// <summary>
    /// Runs the first check-in, then starts the loop on a thread of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first check-in runs on the loop's token, unlike the loop's own: a <see cref="Shutdown" /> during it is
    /// the node leaving before it ever ran, so abandoning the check-in leaves nothing a peer must recover, and its
    /// transaction rolls back. <see cref="Shutdown" /> waits for it as it waits for the loop, a second, so the
    /// store leaves the cluster knowing whether the check-in wrote this node's row, within that wait. A check-in
    /// still running when it ends, on a provider that ignores the cancellation with its commit under way, may
    /// still write the row: <see cref="CheckInsEnded" /> says so, the store keeps the row and logs event 3524,
    /// and a peer recovers the node as a failed one (event 3503) once the row lapses, as before 4.10.1.
    /// </para>
    /// <para>
    /// A shutdown that found no thread to stop, because it came during the check-in, is seen here: the thread
    /// is published and the shutdown read again, each behind a full fence that pairs with the claim in
    /// <see cref="Shutdown" />, so one of the two always stops the thread, and both stopping it is harmless.
    /// The thread is a foreground one unless the store says otherwise, and one left here keeps the process
    /// alive after its host has stopped.
    /// </para>
    /// <para>
    /// The scheduler listeners hear of a first check-in that failed once the loop runs, so one that takes its time
    /// does not hold up the check-in that lets the node fire.
    /// </para>
    /// </remarks>
    /// <param name="startToken">
    /// The token of the start this is a step of, which a shutdown cancels before it waits for the start. The
    /// listeners are handed it, since this manager's own is cancelled only once that wait is over.
    /// </param>
    public async Task Initialize(CancellationToken startToken = default)
    {
        Task<bool> checkIn = Manage(cancellationToken).AsTask();
        Volatile.Write(ref initialCheckIn, checkIn);
        await checkIn.ConfigureAwait(false);

        if (Volatile.Read(ref shutdownEntered) == 1)
        {
            return;
        }

        // Read before the loop runs, which clears it with the check-in that succeeds.
        Exception? failure = jobStoreSupport.AwaitsFirstCheckIn ? lastFailure : null;
        if (failure is not null)
        {
            logger.FiringAwaitsFirstCheckIn(jobStoreSupport.InstanceId);
        }

        string threadName = $"QuartzScheduler_{jobStoreSupport.InstanceName}-{jobStoreSupport.InstanceId}_ClusterManager";
        QueuedTaskScheduler thread = new(threadCount: 1, threadPriority: ThreadPriority.AboveNormal, threadName: threadName, useForegroundThreads: !jobStoreSupport.UseBackgroundThreads);
        Interlocked.Exchange(ref taskScheduler, thread);
        if (Volatile.Read(ref shutdownEntered) == 1)
        {
            thread.Dispose();
            return;
        }

        try
        {
            dispatch = Task.Factory.StartNew(() => Run(cancellationToken), cancellationToken, TaskCreationOptions.HideScheduler, thread);
            task = dispatch.Unwrap();
        }
        catch (TaskSchedulerException) when (Volatile.Read(ref shutdownEntered) == 1)
        {
            // A shutdown disposed the thread between the read above and the queueing: it has stopped it.
        }

        if (failure is not null)
        {
            await NotifyFirstCheckInFailed(failure, startToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether the check-in loop has ended, so that no check-in of this node's runs any more.
    /// </summary>
    /// <remarks>
    /// Asked once <see cref="Shutdown" /> has returned. It waits a second for the loop and then gives up
    /// on it, and a check-in that outlived the wait still writes this node's row. A loop its thread had not
    /// picked up when the thread was disposed never runs, as <see cref="MisfireHandler.ScansEnded" /> says. The
    /// first check-in, which <see cref="Initialize" /> runs before the loop, counts too.
    /// </remarks>
    public bool CheckInsEnded =>
        Volatile.Read(ref initialCheckIn) is not { IsCompleted: false }
        && (task is null || task.IsCompleted || MisfireHandler.NeverRuns(dispatch, cancellationToken));

    /// <summary>Whether no thread of this manager is left: none was made, or the one made was released.</summary>
    internal bool ThreadReleased => Volatile.Read(ref taskScheduler) is not { } thread || thread.IsDisposed;

    /// <remarks>
    /// One-shot: the token source is released at the end, and a source that has been released answers
    /// Cancel with an ObjectDisposedException rather than doing nothing. Safe on a manager whose
    /// <see cref="Initialize" /> threw, or never ran: there is no thread or loop to stop then.
    /// </remarks>
    public async Task Shutdown()
    {
        if (Interlocked.Exchange(ref shutdownEntered, 1) == 1)
        {
            return;
        }

        try
        {
            cancellationTokenSource.Cancel();

            // A first check-in still running ends on the cancelled token: wait for it, within the same bound as
            // the loop, so the store leaves the cluster knowing whether it wrote this node's row.
            if (Volatile.Read(ref initialCheckIn) is { } checkIn)
            {
                await WaitBriefly(checkIn).ConfigureAwait(false);
            }

            // Read after the claim at the top, a full fence: an Initialize that publishes its thread later sees
            // the claim, and stops the thread itself.
            Interlocked.Exchange(ref taskScheduler, value: null)?.Dispose();

            if (task is null)
            {
                return;
            }

            // Wait for the task to complete, but with a timeout to handle the race condition where
            // the scheduler was disposed before it could schedule the task.
            // In that scenario, the task will remain in WaitingForActivation indefinitely.
            // We use a short timeout because:
            // 1. If the task was already running, it will complete quickly due to the cancellation
            // 2. If the task was never scheduled, no amount of waiting will help
            await WaitBriefly(task).ConfigureAwait(false);
        }
        finally
        {
            // Cancelled first, which is what makes this safe: the loop reads a token it captured at
            // construction, and everything it hands the token to sees a cancellation that has already
            // happened rather than one it has to register for.
            cancellationTokenSource.Dispose();
        }
    }

    /// <remarks>
    /// The pass is wrapped here, in the method that runs it, rather than around the loop's iteration: the
    /// stand-in is started and stopped in this method's own execution context, so it never stays current
    /// for the loop (#3797), and the first check-in that <see cref="Initialize" /> runs is covered too.
    /// </remarks>
    /// <param name="checkInToken">
    /// <see cref="CancellationToken.None" /> for the loop's check-ins: a check-in abandoned halfway leaves this
    /// node's row unwritten, and the peers that read it decide a node that stops arriving has failed and recover
    /// work it is still doing. The round trip is short and finishes. The loop's token for the first one, which
    /// <see cref="Initialize" /> says why.
    /// </param>
    private async ValueTask<bool> Manage(CancellationToken checkInToken)
    {
        using Activity? pass = jobStoreSupport.StartUnrecordedPass(CheckInPassName);

        bool res = false;
        try
        {
            res = await jobStoreSupport.CheckIn(requestorId, checkInToken).ConfigureAwait(false);

            // The write's own timestamp, not the clock: a check-in that recovered a peer returns later
            // than it wrote, and the peers measure from what it wrote.
            lastSuccessfulCheckIn = jobStoreSupport.LastCheckin;
            numFails = 0;
            lastFailure = null;
            logger.CheckInComplete();
        }
        catch (Exception) when (checkInToken.IsCancellationRequested)
        {
            // A first check-in the shutdown ended: the node is leaving, and nothing failed.
        }
        catch (Exception e)
        {
            if (numFails % jobStoreSupport.RetryableActionErrorLogThreshold == 0)
            {
                logger.ClusterManagementFailed(e.Message, e);
            }
            numFails++;
            lastFailure = e;
        }
        return res;
    }

    /// <summary>
    /// Tells the scheduler listeners that this node fires nothing until it has checked in. They otherwise learn
    /// that a database is down from the acquisition that fails, and the store attempts none yet.
    /// </summary>
    private async ValueTask NotifyFirstCheckInFailed(Exception failure, CancellationToken startToken)
    {
        const string message = "The first check-in to the cluster failed, so this scheduler fires nothing until one succeeds.";
        SchedulerErrorContext error = new()
        {
            Message = message,
            Exception = failure as SchedulerException ?? new JobPersistenceException(message, failure),
        };
        await jobStoreSupport.NotifySchedulerListenersError(error, startToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for a task of this manager, within <see cref="ShutdownTimeout" />.
    /// </summary>
    /// <remarks>
    /// CancellationToken.None deliberately: the loop's own token is already cancelled when this is asked, and
    /// passing it would abort the graceful wait. The system clock deliberately too, not the store's, for the reason
    /// MisfireHandler gives: this bounds a thread-scheduling race and a store call that will not come back, both of
    /// which happen in wall time, and on a store whose clock nobody advances a bound measured by that clock never
    /// expires (#3860).
    /// </remarks>
    private static async Task WaitBriefly(Task work)
    {
        try
        {
            await work.WaitAsync(ShutdownTimeout, TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Still running: a database that does not answer, or a loop never scheduled.
        }
        catch (OperationCanceledException)
        {
            // Expected when the task is cancelled
        }
    }

    /// <summary>
    /// Checks in for as long as the scheduler is up.
    /// </summary>
    /// <remarks>
    /// The token is the loop's only way out and is tested on both sides of the wait, so a shutdown
    /// during a check-in ends the loop at the top of the next pass rather than starting another one.
    /// Written as a condition rather than as <c>while (true)</c> with a throw: the exit is then
    /// something a reader — and an analyzer — can see, and a shutdown that arrives between two passes
    /// ends the loop instead of the task.
    /// </remarks>
    private async Task Run(CancellationToken token)
    {
        // Nothing this loop does belongs to the call that started the scheduler, but the task it runs
        // on captured that call's execution context and Activity.Current travels in it — so a loop
        // that lives as long as the process would file every span below under one trace, forever
        // (#3797). Cleared rather than flow-suppressed, which would take every other AsyncLocal with it.
        Activity.Current = null;

        // Nor is this loop inside that start: a Start or Shutdown it reaches waits for it like any other.
        Core.QuartzScheduler.ForgetStartInProgress();

        while (!token.IsCancellationRequested)
        {
            TimeSpan timeToSleep = ComputeTimeToSleep(
                jobStoreSupport.ClusterCheckinInterval,
                jobStoreSupport.timeProvider.GetUtcNow() - lastSuccessfulCheckIn,
                jobStoreSupport.DbRetryInterval,
                numFails,
                jobStoreSupport.ClusterCheckinMisfireThreshold);

            await Task.Delay(timeToSleep, jobStoreSupport.timeProvider, token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
            {
                break;
            }

            bool awaitedFirstCheckIn = jobStoreSupport.AwaitsFirstCheckIn;
            bool recovered = await Manage(CancellationToken.None).ConfigureAwait(false);

            // Read off the store rather than off numFails: a check-in that committed and then failed to
            // clean up has registered the node, and the scheduling loop acquires from then on.
            bool firstCheckInSucceeded = awaitedFirstCheckIn && !jobStoreSupport.AwaitsFirstCheckIn;
            if (firstCheckInSucceeded)
            {
                logger.FirstCheckInSucceeded(jobStoreSupport.InstanceId);
            }

            // A recovery put triggers back for any node to take, and a first check-in lets this one take any:
            // its scheduling loop is in an idle wait after acquiring nothing.
            if (recovered || firstCheckInSucceeded)
            {
                await jobStoreSupport.SignalSchedulingChangeImmediately(SchedulerConstants.SchedulingSignalDateTime, token).ConfigureAwait(false);
            }

            // A check-in that reached the database is when this node reads the interrupts other nodes asked
            // of its firings (#4071): one indexed read per check-in while the node runs a firing, none while
            // it runs nothing (#4410), so a request lands within one interval. Not after a failed one, whose
            // read would fail the same way. The read runs off this thread, so a job's cancellation callbacks
            // never delay the next check-in.
            if (numFails == 0)
            {
                jobStoreSupport.SignalInterruptRequestPoll();
            }
        }
    }

    /// <summary>
    /// Determines how long to sleep before the next cluster check-in.
    /// </summary>
    /// <param name="clusterCheckinInterval">The configured check-in interval.</param>
    /// <param name="transpiredTime">Wall clock time elapsed since the last check-in that reached the database.</param>
    /// <param name="dbRetryInterval">The configured retry interval used when the last check-ins have failed.</param>
    /// <param name="numFails">Number of consecutive failed check-ins.</param>
    /// <param name="clusterCheckinMisfireThreshold">
    /// The slack the peers add to the interval before they write this node off. Together with the
    /// interval it is the window a failed check-in has to be retried in.
    /// </param>
    internal static TimeSpan ComputeTimeToSleep(
        TimeSpan clusterCheckinInterval,
        TimeSpan transpiredTime,
        TimeSpan dbRetryInterval,
        int numFails,
        TimeSpan clusterCheckinMisfireThreshold)
    {
        TimeSpan timeToSleep = clusterCheckinInterval - transpiredTime;
        if (timeToSleep <= TimeSpan.Zero)
        {
            timeToSleep = ShortPause;
        }
        else if (timeToSleep > clusterCheckinInterval)
        {
            // Backward clock jump: 'transpiredTime' went negative. Clamp so check-in resumes
            // within one interval instead of stalling for the length of the jump, which would
            // make peer nodes consider this instance failed.
            timeToSleep = clusterCheckinInterval;
        }

        if (numFails > 0)
        {
            // The peers write this node off once interval + threshold has passed since the row it
            // last wrote. A retry that lands after that arrives convicted, so while the window is
            // still open the retry is spent inside it — half of what is left each time, never longer
            // than DbRetryInterval, never shorter than the short pause — and only once it has closed
            // does the ordinary back-off apply. Java's ClusterManager sleeps
            // max(dbRetryInterval, timeToSleep) here; with the defaults that is a retry 22.5 s after
            // a row the peers stop trusting at 15 s, which is what #3777 reports, and this branch
            // departs from it on purpose.
            TimeSpan elapsed = transpiredTime < TimeSpan.Zero ? TimeSpan.Zero : transpiredTime; // a backward jump must not widen the window
            TimeSpan windowLeft = clusterCheckinInterval + clusterCheckinMisfireThreshold - elapsed;
            if (windowLeft > TimeSpan.Zero)
            {
                TimeSpan retry = TimeSpan.FromTicks(windowLeft.Ticks / 2); // TimeSpan / int does not exist on net462/net472/netstandard2.0
                if (retry > dbRetryInterval)
                {
                    retry = dbRetryInterval;
                }

                if (retry < ShortPause)
                {
                    retry = ShortPause;
                }

                timeToSleep = retry;
            }
            else if (dbRetryInterval > timeToSleep)
            {
                timeToSleep = dbRetryInterval;
            }
        }

        return timeToSleep;
    }
}
