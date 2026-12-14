//--------------------------------------------------------------------------
//
//  Copyright (c) Microsoft Corporation.  All rights reserved.
//
//  File: QueuedTaskScheduler.cs
//
//--------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Diagnostics;

namespace Quartz.Util;
// ReSharper disable All
/// <summary>
/// Provides a TaskScheduler that provides control over the underlying threads utilized.
/// </summary>
[DebuggerTypeProxy(typeof(QueuedTaskSchedulerDebugView))]
[DebuggerDisplay("Id={Id}, ScheduledTasks = {DebugTaskCount}")]
internal sealed class QueuedTaskScheduler : TaskScheduler, IDisposable
{
    /// <summary>Debug view for the QueuedTaskScheduler.</summary>
    private sealed class QueuedTaskSchedulerDebugView
    {
        /// <summary>The scheduler.</summary>
        private readonly QueuedTaskScheduler _scheduler;

        /// <summary>Initializes the debug view.</summary>
        /// <param name="scheduler">The scheduler.</param>
        public QueuedTaskSchedulerDebugView(QueuedTaskScheduler scheduler)
        {
            if (scheduler is null)
            {
                Throw.ArgumentNullException(nameof(scheduler));
            }
            _scheduler = scheduler;
        }

        /// <summary>Gets all of the Tasks queued to the scheduler directly.</summary>
        public IEnumerable<Task> ScheduledTasks
        {
            get
            {
                return _scheduler._blockingTaskQueue.ToList();
            }
        }
    }

    /// <summary>Cancellation token used for disposal.</summary>
    private readonly CancellationTokenSource _disposeCancellation = new CancellationTokenSource();

    /// <summary>
    /// The dispatch loop's token, read off the source in the constructor rather than on the dispatch
    /// thread. Dispose releases the source, after which asking it for its token throws, and a scheduler
    /// disposed before its threads have got as far as their first statement is exactly the race the
    /// misfire handler and the cluster manager are built around.
    /// </summary>
    private readonly CancellationToken _disposeToken;

    /// <summary>Whether <see cref="Dispose"/> has already run, so that it runs exactly once.</summary>
    private int _disposed;

    /// <summary>Whether <see cref="Dispose" /> has run, so that its threads end.</summary>
    internal bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    /// <summary>
    /// The maximum allowed concurrency level of this scheduler.  If custom threads are
    /// used, this represents the number of created threads.
    /// </summary>
    private readonly int _concurrencyLevel;

    /// <summary>Whether we're processing tasks on the current thread.</summary>
    private static readonly ThreadLocal<bool> _taskProcessingThread = new ThreadLocal<bool>();

    /// <summary>The threads used by the scheduler to process work.</summary>
    private readonly Thread[] _threads;

    /// <summary>The collection of tasks to be executed on our custom threads.</summary>
    private readonly BlockingCollection<Task> _blockingTaskQueue;

    /// <summary>Initializes the scheduler.</summary>
    /// <param name="threadCount">The number of threads to create and use for processing work items.</param>
    public QueuedTaskScheduler(int threadCount)
        : this(
            threadCount,
            string.Empty,
            false,
            ThreadPriority.Normal)
    {
    }

    /// <summary>Initializes the scheduler.</summary>
    /// <param name="threadCount">The number of threads to create and use for processing work items.</param>
    /// <param name="threadName">The name to use for each of the created threads.</param>
    /// <param name="useForegroundThreads">A Boolean value that indicates whether to use foreground threads instead of background.</param>
    /// <param name="threadPriority">The priority to assign to each thread.</param>
    public QueuedTaskScheduler(
        int threadCount,
        string threadName = "",
        bool useForegroundThreads = false,
        ThreadPriority threadPriority = ThreadPriority.Normal)
    {
        // Validates arguments (some validation is left up to the Thread type itself).
        // If the thread count is 0, default to the number of logical processors.
        if (threadCount < 0)
        {
            Throw.ArgumentOutOfRangeException("concurrencyLevel");
        }
        else if (threadCount == 0)
        {
            _concurrencyLevel = Environment.ProcessorCount;
        }
        else
        {
            _concurrencyLevel = threadCount;
        }

        // Read before any thread exists to read it, for the reason on the field.
        _disposeToken = _disposeCancellation.Token;

        // Initialize the queue used for storing tasks
        _blockingTaskQueue = new BlockingCollection<Task>();

        // Create all of the threads
        // Zero requests the default CPU-based concurrency. Create that many workers,
        // not zero workers, or every queued task remains pending forever.
        _threads = new Thread[_concurrencyLevel];
        for (int i = 0; i < _threads.Length; i++)
        {
            _threads[i] = new Thread(() => ThreadBasedDispatchLoop())
            {
                Priority = threadPriority,
                IsBackground = !useForegroundThreads,
            };
            if (threadName is not null)
            {
                _threads[i].Name = $"{threadName} ({i})";
            }
        }

        // Start all of the threads
        foreach (var thread in _threads)
        {
            thread.Start();
        }
    }

    /// <summary>The dispatch loop run by all threads in this scheduler.</summary>
    private void ThreadBasedDispatchLoop()
    {
        _taskProcessingThread.Value = true;
        try
        {
            // If a thread abort occurs, we'll try to reset it and continue running.
            while (true)
            {
                try
                {
                    // For each task queued to the scheduler, try to execute it.
                    foreach (var task in _blockingTaskQueue.GetConsumingEnumerable(_disposeToken))
                    {
                        TryExecuteTask(task);
                    }
                }
                catch (ThreadAbortException)
                {
                    // If we received a thread abort, and that thread abort was due to shutting down
                    // or unloading, let it pass through.  Otherwise, reset the abort so we can
                    // continue processing work items.
                    if (!Environment.HasShutdownStarted && !AppDomain.CurrentDomain.IsFinalizingForUnload())
                    {
#pragma warning disable SYSLIB0006
                        Thread.ResetAbort();
#pragma warning restore SYSLIB0006
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // If the scheduler is disposed, the cancellation token will be set and
            // we'll receive an OperationCanceledException.  That OCE should not crash the process.
        }
        finally
        {
            _taskProcessingThread.Value = false;
        }
    }

    /// <summary>Gets the number of tasks currently scheduled.</summary>
    private int DebugTaskCount
    {
        get { return _blockingTaskQueue.Count; }
    }

    /// <summary>Queues a task to the scheduler.</summary>
    /// <param name="task">The task to be queued.</param>
    protected override void QueueTask(Task task)
    {
        // If we've been disposed, no one should be queueing
        if (_disposeToken.IsCancellationRequested)
        {
            Throw.ObjectDisposedException(GetType().Name);
        }

        // add the task to the blocking queue. CancellationToken.None deliberately: the queue is
        // unbounded, so this never waits, and QueueTask is an override with no token to forward -- a
        // scheduler that refused work on a token would be lying to the TPL about having taken it.
        _blockingTaskQueue.Add(task, CancellationToken.None);
    }

    /// <summary>Tries to execute a task synchronously on the current thread.</summary>
    /// <param name="task">The task to execute.</param>
    /// <param name="taskWasPreviouslyQueued">Whether the task was previously queued.</param>
    /// <returns>true if the task was executed; otherwise, false.</returns>
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
    {
        // If we're already running tasks on this threads, enable inlining
        return _taskProcessingThread.Value && TryExecuteTask(task);
    }

    /// <summary>Gets the tasks scheduled to this scheduler.</summary>
    /// <returns>An enumerable of all tasks queued to this scheduler.</returns>
    /// <remarks>This does not include the tasks on sub-schedulers.  Those will be retrieved by the debugger separately.</remarks>
    protected override IEnumerable<Task> GetScheduledTasks()
    {
        // Get the tasks from the blocking queue.
        return _blockingTaskQueue.ToList();
    }

    /// <summary>Gets the maximum concurrency level to use when processing tasks.</summary>
    public override int MaximumConcurrencyLevel
    {
        get { return _concurrencyLevel; }
    }

    /// <summary>Initiates shutdown of the scheduler.</summary>
    /// <remarks>
    /// One-shot, because both of the thread pool's teardown paths end here and a source that has been
    /// released answers Cancel with an ObjectDisposedException rather than doing nothing. The queue is
    /// deliberately not disposed with it: a dispatch thread still inside GetConsumingEnumerable would
    /// meet that disposal as an exception on a thread with nobody to catch it.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Cancel before releasing, which is the order that makes releasing safe: a linked source built
        // from an already-cancelled token runs its callback inline instead of registering, so nothing
        // reaches back into the source after this.
        _disposeCancellation.Cancel();
        _disposeCancellation.Dispose();
    }
}