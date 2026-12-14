using System.Diagnostics;

using Microsoft.Extensions.Logging;

using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

internal sealed class MisfireHandler
{
    private readonly ILogger<MisfireHandler> logger;
    // keep constant lock requestor id for handler's lifetime
    private readonly Guid requestorId = Guid.NewGuid();

    private readonly AdoJobStoreBase jobStoreSupport;
    private int numFails;

    private readonly CancellationTokenSource cancellationTokenSource;

    /// <summary>
    /// The loop's token, read once here rather than off the source each time it is wanted: the source
    /// is released at shutdown, after which asking it for its token throws, while the token itself
    /// stays readable.
    /// </summary>
    private readonly CancellationToken cancellationToken;

    /// <summary>Whether <see cref="Shutdown" /> has already run, so that it runs exactly once.</summary>
    private int shutdownEntered;

    private readonly QueuedTaskScheduler taskScheduler;

    /// <summary>The loop, once <see cref="Initialize" /> has started it.</summary>
    private Task? task;

    /// <summary>
    /// The loop's start on its thread, which <see cref="task" /> unwraps: still waiting to run once
    /// <see cref="Shutdown" /> has disposed the thread, it never runs.
    /// </summary>
    private Task<Task>? dispatch;

    // Timeout for waiting for the misfire handler task during shutdown.
    // This prevents hanging if the scheduler was disposed before it could schedule the task.
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The name of the unrecorded stand-in a misfire scan runs under. Nothing exports it.</summary>
    private const string ScanPassName = "Quartz.MisfireHandler.Scan";

    /// <remarks>
    /// The logger is handed over rather than created here, for the same reason
    /// <see cref="ClusterManager" />'s is: it belongs to the store, and through it to the container.
    /// </remarks>
    internal MisfireHandler(AdoJobStoreBase jobStoreSupport, ILogger<MisfireHandler> logger)
    {
        this.jobStoreSupport = jobStoreSupport;
        this.logger = logger;

        string threadName = $"QuartzScheduler_{jobStoreSupport.InstanceName}-{jobStoreSupport.InstanceId}_MisfireHandler";
        taskScheduler = new QueuedTaskScheduler(threadCount: 1, threadName: threadName, useForegroundThreads: !jobStoreSupport.UseBackgroundThreads);
        cancellationTokenSource = new CancellationTokenSource();
        cancellationToken = cancellationTokenSource.Token;
    }

    /// <remarks>
    /// The thread was made with the handler, and <see cref="Shutdown" /> releases it whenever it comes, so a
    /// handler shut down before this, or while it queues the loop, has nothing left running; it only must not
    /// queue the loop on a thread already released, which throws.
    /// </remarks>
    public void Initialize()
    {
        if (Volatile.Read(ref shutdownEntered) == 1)
        {
            return;
        }

        try
        {
            dispatch = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.HideScheduler, taskScheduler);
            task = dispatch.Unwrap();
        }
        catch (TaskSchedulerException) when (Volatile.Read(ref shutdownEntered) == 1)
        {
            // A shutdown released the thread between the read above and the queueing.
        }
    }

    /// <summary>
    /// Whether the scan loop has ended, or never started, so that no scan of this handler runs any more.
    /// </summary>
    /// <remarks>
    /// Asked once <see cref="Shutdown" /> has returned, as <see cref="ClusterManager.CheckInsEnded" /> is. A
    /// loop its thread had not picked up when <see cref="Shutdown" /> disposed the thread never runs, and is
    /// never completed either; one picked up in that moment finds its token cancelled and scans nothing.
    /// </remarks>
    public bool ScansEnded => task is null || task.IsCompleted || NeverRuns(dispatch, cancellationToken);

    /// <summary>
    /// Whether a loop cancelled before its thread started it: it will scan or check in nothing.
    /// </summary>
    internal static bool NeverRuns(Task<Task>? dispatch, CancellationToken loopToken)
    {
        return loopToken.IsCancellationRequested && dispatch?.Status is TaskStatus.Created or TaskStatus.WaitingToRun;
    }

    private async Task Run()
    {
        // Nothing this loop does belongs to the call that started the scheduler, but the task it runs
        // on captured that call's execution context and Activity.Current travels in it — so a loop
        // that lives as long as the process would file every span below under one trace, forever
        // (#3797). Cleared rather than flow-suppressed, which would take every other AsyncLocal with it.
        Activity.Current = null;

        // Nor is this loop inside that start: a Start or Shutdown it reaches waits for it like any other.
        Core.QuartzScheduler.ForgetStartInProgress();

        CancellationToken token = cancellationToken;
        while (!token.IsCancellationRequested)
        {
            DateTimeOffset sTime = jobStoreSupport.timeProvider.GetUtcNow();

            RecoverMisfiredJobsResult recoverMisfiredJobsResult = await Manage().ConfigureAwait(false);

            if (recoverMisfiredJobsResult.ProcessedMisfiredTriggerCount > 0)
            {
                await jobStoreSupport.SignalSchedulingChangeImmediately(recoverMisfiredJobsResult.EarliestNewTimeUtc, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            TimeSpan timeToSleep = ComputeTimeToSleep(
                recoverMisfiredJobsResult.HasMoreMisfiredTriggers,
                jobStoreSupport.MisfireHandlerFrequency,
                jobStoreSupport.timeProvider.GetUtcNow() - sTime,
                jobStoreSupport.DbRetryInterval,
                numFails);

            await Task.Delay(timeToSleep, jobStoreSupport.timeProvider, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Determines how long to sleep before the next misfire scan.
    /// </summary>
    /// <param name="hasMoreMisfiredTriggers">Whether the last scan left misfired triggers unprocessed.</param>
    /// <param name="misfireHandlerFrequency">The configured scan frequency.</param>
    /// <param name="elapsed">Wall clock time consumed by the last scan.</param>
    /// <param name="dbRetryInterval">The configured retry interval used when the last scans have failed.</param>
    /// <param name="numFails">Number of consecutive failed scans.</param>
    internal static TimeSpan ComputeTimeToSleep(
        bool hasMoreMisfiredTriggers,
        TimeSpan misfireHandlerFrequency,
        TimeSpan elapsed,
        TimeSpan dbRetryInterval,
        int numFails)
    {
        // At least a short pause to help balance threads
        TimeSpan minimumSleep = TimeSpan.FromMilliseconds(50);

        if (hasMoreMisfiredTriggers)
        {
            return minimumSleep;
        }

        TimeSpan timeToSleep = misfireHandlerFrequency - elapsed;
        if (timeToSleep <= TimeSpan.Zero)
        {
            timeToSleep = minimumSleep;
        }
        else if (timeToSleep > misfireHandlerFrequency)
        {
            // A negative 'elapsed' means the system clock jumped backward (NTP correction,
            // manual change, VM migration). Never sleep longer than one full cycle, otherwise
            // misfire handling stops for the entire duration of the jump.
            timeToSleep = misfireHandlerFrequency;
        }

        if (numFails > 0 && dbRetryInterval > timeToSleep)
        {
            timeToSleep = dbRetryInterval;
        }

        return timeToSleep;
    }

    /// <remarks>
    /// One-shot: the token source is released at the end, and a source that has been released answers
    /// Cancel with an ObjectDisposedException rather than doing nothing. Safe on a handler whose
    /// <see cref="Initialize" /> threw, or never ran: its thread is released, and there is no loop to wait for.
    /// </remarks>
    public async ValueTask Shutdown()
    {
        if (Interlocked.Exchange(ref shutdownEntered, 1) == 1)
        {
            return;
        }

        try
        {
            cancellationTokenSource.Cancel();

            taskScheduler.Dispose();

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
            try
            {
                // CancellationToken.None deliberately: the loop's own token is already cancelled at this
                // point, and passing it would abort the graceful wait we are here for.
                //
                // The system clock deliberately too, not the store's. This bounds a wait for a thread to
                // get round to a task, or for a store call that ignores its cancellation to come back,
                // and both happen in wall time whatever clock the scheduler keeps. Measured on the
                // store's provider it was no bound at all for a store whose clock nobody advances — a
                // test's FakeTimeProvider — and a shutdown that raced the loop's first dispatch waited
                // for ever (#3860).
                await task.WaitAsync(ShutdownTimeout, TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The task didn't complete within the timeout, it was likely never scheduled
            }
            catch (OperationCanceledException)
            {
                // Expected when the task is cancelled
            }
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
    /// The pass is wrapped here, in the method that runs it, and not around the sleep: the stand-in is
    /// started and stopped in this method's own execution context, so it never stays current for the loop
    /// (#3797).
    /// </remarks>
    private async ValueTask<RecoverMisfiredJobsResult> Manage()
    {
        using Activity? pass = jobStoreSupport.StartUnrecordedPass(ScanPassName);

        RecoverMisfiredJobsResult result = RecoverMisfiredJobsResult.NoOp;
        try
        {
            logger.ScanningForMisfires();

            result = await jobStoreSupport.RecoverMisfires(requestorId, CancellationToken.None).ConfigureAwait(false);
            numFails = 0;
        }
        catch (Exception e)
        {
            if (numFails % jobStoreSupport.RetryableActionErrorLogThreshold == 0)
            {
                logger.MisfireHandlingFailed(e.Message, e);
            }
            numFails++;
        }

        // The one loop a store that is not clustered runs for as long as it runs: each pass reads the check-in
        // rows under its name for a clustered node that started beside it (#4582). It handles its own failure.
        await jobStoreSupport.WatchForClusteredNodes(CancellationToken.None).ConfigureAwait(false);

        return result;
    }
}