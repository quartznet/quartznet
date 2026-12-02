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

using Microsoft.Extensions.Logging;

using Quartz.Configuration;
using Quartz.Diagnostics;
using Quartz.Extensibility;

namespace Quartz.Impl;

/// <summary>
/// This is class is a simple implementation of a zero size thread pool, based on the
/// <see cref="IThreadPool" /> interface.
/// </summary>
/// <remarks>
/// <para>
/// The pool has zero <see cref="Thread" />s and does not grow or shrink based on demand.
/// Which means it is obviously not useful for most scenarios.  When it may be useful
/// is to prevent creating any worker threads at all - which may be desirable for
/// the sole purpose of preserving system resources in the case where the scheduler
/// instance only exists in order to schedule jobs, but which will never execute
/// jobs (e.g. will never have Start() called on it).
/// </para>
/// <para>
/// It does not stop a start. <c>Start()</c> runs the job store's start-up before it asks the pool
/// for anything. A persistent store that is not clustered puts its scheduler name's <c>ACQUIRED</c>
/// and <c>BLOCKED</c> triggers back to <c>WAITING</c> and deletes its fired-trigger rows; a clustered
/// one recovers at its first check-in instead, as a node: the firings of its own instance id, of any
/// node past its failure threshold, and of fired-trigger rows no check-in row owns. Only then does the
/// scheduling loop fail, at its first call to the pool. An admin
/// process sharing a cluster's store and scheduler name also calls
/// <c>UsePersistentStore(store =&gt; store.UseClusterObserver())</c>, which refuses <c>Start()</c>
/// before any of that and keeps the process out of the node listing.
/// </para>
/// </remarks>
/// <remarks>
/// It stays public because <c>UseThreadPool&lt;ZeroSizeThreadPool&gt;()</c> is how an application
/// selects it, and a type argument has to be reachable from the call. The <c>UseZeroSizeThreadPool()</c>
/// shorthand 3.x had is what went, not the type — so making the type internal would leave the pool
/// selectable only by naming it in a <c>quartz.threadPool.type</c> string, which is the direction 4.0
/// has been moving away from.
/// </remarks>
/// <author>Wayne Fay</author>
/// <author>Marko Lahma (.NET)</author>
public sealed class ZeroSizeThreadPool : IThreadPool
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ZeroSizeThreadPool"/> class.
    /// </summary>
    /// <param name="logger">
    /// Where the pool reports the calls it refuses. Filled in by the container when it builds the pool;
    /// a pool constructed by hand is handed nothing and reads <see cref="LogProvider" />, as before.
    /// </param>
    public ZeroSizeThreadPool(ILogger<ZeroSizeThreadPool>? logger = null)
    {
        this.logger = logger ?? LogProvider.CreateLogger<ZeroSizeThreadPool>();
    }

    /// <summary>
    /// Gets the log.
    /// </summary>
    /// <value>The log.</value>
    private ILogger<ZeroSizeThreadPool> logger { get; }

    /// <summary>
    /// Gets the size of the pool.
    /// </summary>
    /// <value>The size of the pool.</value>
    public int PoolSize => 0;

    /// <summary>
    /// Called by the QuartzScheduler before the thread pool is
    /// used, in order to give the it a chance to Initialize.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask Initialize(CancellationToken cancellationToken = default)
    {
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the thread pool
    /// that it should free up all of it's resources because the scheduler is
    /// shutting down.
    /// </summary>
    /// <param name="waitForJobsToComplete">Ignored: this pool runs nothing, so there is never anything to wait for.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask Shutdown(bool waitForJobsToComplete = true, CancellationToken cancellationToken = default)
    {
        logger.ZeroSizeThreadPoolShutdownComplete();
        return default;
    }

    /// <summary>
    /// Execute the given <see cref="Task" /> in the next
    /// available <see cref="Thread" />.
    /// </summary>
    /// <remarks>
    /// The implementation of this interface should not throw exceptions unless
    /// there is a serious problem (i.e. a serious misconfiguration). If there
    /// are no available threads, rather it should either queue the action, or
    /// wait until a thread is available, depending on the desired strategy.
    /// </remarks>
    /// <param name="action">The work to run.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask<bool> TryRun(Func<ValueTask> action, CancellationToken cancellationToken = default)
    {
        Throw.NotSupportedException("This ThreadPool should not be used on Scheduler instances that are started.");
        return default;
    }

    /// <summary>
    /// Determines the number of threads that are currently available in
    /// the pool.  Useful for determining the number of times
    /// <see cref="TryRun"/>  can be called before returning
    /// false.
    /// </summary>
    /// <returns>
    /// the number of currently available threads
    /// </returns>
    /// <remarks>
    /// The implementation of this method should wait until there is at
    /// least one available thread.
    /// </remarks>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public ValueTask<int> WaitForAvailableThreads(CancellationToken cancellationToken = default)
    {
        Throw.NotSupportedException("This ThreadPool should not be used on Scheduler instances that are started.");
        return default;
    }
}