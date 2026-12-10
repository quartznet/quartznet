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
using Microsoft.Extensions.Logging.Abstractions;

using Quartz.Diagnostics;
using Quartz.Extensibility;

namespace Quartz.Core;

/// <summary>
/// Contains all the resources (<see cref="IJobStore" />,<see cref="IThreadPool" />,
/// etc.) necessary to create a <see cref="QuartzScheduler" /> instance.
/// </summary>
/// <seealso cref="QuartzScheduler" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
internal sealed class QuartzSchedulerResources
{
    internal static readonly TimeSpan DefaultIdleWaitTime = TimeSpan.FromSeconds(30);
    internal const int DefaultMaxBatchSize = 1;
    internal static readonly TimeSpan DefaultBatchTimeWindow = TimeSpan.Zero;

    private string name = null!;
    private string instanceId = null!;
    private IThreadPool threadPool = null!;
    private IJobStore jobStore = null!;
    private IJobRunShellFactory jobRunShellFactory = null!;
    private int _maxBatchSize;
    private TimeSpan _idleWaitTime;
    private TimeSpan _batchTimeWindow;
    private SchedulerLogScope? logScope;

    public QuartzSchedulerResources()
    {
        _maxBatchSize = DefaultMaxBatchSize;
        _idleWaitTime = DefaultIdleWaitTime;
        _batchTimeWindow = DefaultBatchTimeWindow;
        TimeProvider = TimeProvider.System;

        // A private repository, so a hand-built scheduler still has somewhere to unbind itself from on
        // shutdown. The container path replaces this with the one its schedulers share.
        SchedulerRepository = new Impl.SchedulerRepository();
    }

    /// <summary>
    /// Get or set the name for the <see cref="QuartzScheduler" />.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if name is null or empty.
    /// </exception>
    public string Name
    {
        get => name;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Throw.ArgumentException("Scheduler name cannot be empty.");
            }

            name = value;
            logScope = null;
        }
    }

    /// <summary>
    /// Get or set the instance Id for the <see cref="QuartzScheduler" />.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if name is null or empty.
    /// </exception>
    public string InstanceId
    {
        get => instanceId;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Throw.ArgumentException("Scheduler instanceId cannot be empty.");
            }

            instanceId = value;
            logScope = null;
        }
    }

    /// <summary>
    /// The logging scope that names this scheduler, built once and shared by everything that opens it.
    /// </summary>
    /// <remarks>
    /// Cached rather than built per use, so every opener pushes the same object and none of them pays to
    /// build it. The cache is dropped when the name or the instance id is set, which happens while the
    /// scheduler is being created and not afterwards: a generated instance id is assigned once the
    /// generator has run, and a scope built before that would name the scheduler by the placeholder it
    /// is about to stop having.
    /// </remarks>
    public SchedulerLogScope LogScope => logScope ??= new SchedulerLogScope(name, instanceId);

    /// <summary>
    /// The factory the scheduler's own parts create their loggers from.
    /// </summary>
    /// <remarks>
    /// The container path replaces this with the factory the application configured, which is what makes
    /// the scheduling loop, the signaler and the error listener log in an application that never touched
    /// <see cref="LogProvider" />. A scheduler assembled by hand — in a test, in a benchmark — keeps the
    /// null factory, so constructing one still logs nowhere until it is given somewhere to log.
    /// </remarks>
    public ILoggerFactory LoggerFactory { get; set; } = NullLoggerFactory.Instance;

    /// <summary>
    /// Get or set the <see cref="ThreadPool" /> for the <see cref="QuartzScheduler" />
    /// to use.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if threadPool is null.
    /// </exception>
    public IThreadPool ThreadPool
    {
        get => threadPool;
        set
        {
            if (value is null)
            {
                Throw.ArgumentException("ThreadPool cannot be null.");
            }
            threadPool = value;
        }
    }

    /// <summary>
    /// Get or set the <see cref="IJobStore" /> for the <see cref="QuartzScheduler" />
    /// to use.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if jobStore is null.
    /// </exception>
    public IJobStore JobStore
    {
        get => jobStore;
        set
        {
            if (value is null)
            {
                Throw.ArgumentException("JobStore cannot be null.");
            }
            jobStore = value;
        }
    }

    /// <summary>
    /// Get or set the <see cref="JobRunShellFactory" /> for the <see cref="QuartzScheduler" />
    /// to use.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// if jobRunShellFactory is null.
    /// </exception>
    internal IJobRunShellFactory JobRunShellFactory
    {
        get => jobRunShellFactory;
        set
        {
            if (value is null)
            {
                Throw.ArgumentException("JobRunShellFactory cannot be null.");
            }
            jobRunShellFactory = value;
        }
    }

    /// <summary>
    /// Gets the unique identifier.
    /// </summary>
    /// <param name="schedulerName">Name of the scheduler.</param>
    /// <param name="schedulerInstanceId">The scheduler instance id.</param>
    public static string GetUniqueIdentifier(string schedulerName, string schedulerInstanceId)
    {
        return $"{schedulerName}_$_{schedulerInstanceId}";
    }

    /// <summary>
    /// Gets the unique identifier.
    /// </summary>
    public string GetUniqueIdentifier()
    {
        return GetUniqueIdentifier(name, instanceId);
    }

    /// <summary>
    /// Add the given <see cref="ISchedulerPlugin" /> for the
    /// <see cref="QuartzScheduler" /> to use. This method expects the plugin's
    /// "initialize" method to be invoked externally (either before or after
    /// this method is called).
    /// </summary>
    public void AddSchedulerPlugin(ISchedulerPlugin plugin)
    {
        SchedulerPlugins.Add(plugin);
    }

    /// <summary>
    /// Get the <see cref="IList&lt;ISchedulerPlugin&gt;" /> of all  <see cref="ISchedulerPlugin" />s for the
    /// <see cref="QuartzScheduler" /> to use.
    /// </summary>
    public List<ISchedulerPlugin> SchedulerPlugins { get; } = new List<ISchedulerPlugin>(10);

    /// <summary>
    /// Gets or sets a value that determines how long the scheduler should wait before checking again
    /// when there is no current trigger to fire.
    /// </summary>
    /// <value>
    /// A value that determines how long the scheduler should wait before checking again when there
    /// is no current trigger to fire. The default value is <c>30</c> seconds.
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan IdleWaitTime
    {
        get => _idleWaitTime;
        set
        {
            if (value < TimeSpan.Zero)
            {
                Throw.ArgumentOutOfRangeException(nameof(value), $"Cannot be less than {nameof(TimeSpan)}.{nameof(TimeSpan.Zero)}.");
            }

            _idleWaitTime = value;
        }
    }

    /// <summary>
    /// Gets or sets the time window for which it is allowed to "pre-acquire" triggers to fire.
    /// </summary>
    /// <value>
    /// The time window for which it is allowed to "pre-acquire" triggers to fire. The default value is
    /// <see cref="TimeSpan.Zero"/>.
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan BatchTimeWindow
    {
        get => _batchTimeWindow;
        set
        {
            if (value < TimeSpan.Zero)
            {
                Throw.ArgumentOutOfRangeException(nameof(value), $"Cannot be less than {nameof(TimeSpan)}.{nameof(TimeSpan.Zero)}.");
            }

            _batchTimeWindow = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of triggers to acquire in an iteration of <see cref="QuartzSchedulerThread"/>.
    /// </summary>
    /// <value>
    /// The maximum number of triggers to acquire in an iteration of <see cref="QuartzSchedulerThread"/>. The default
    /// value is <c>1</c>.
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public int MaxBatchSize
    {
        get => _maxBatchSize;
        set
        {
            if (value < 1)
            {
                Throw.ArgumentOutOfRangeException(nameof(value), $"Cannot be less than 1.");
            }

            _maxBatchSize = value;
        }
    }

    /// <summary>
    /// What a <see cref="QuartzSchedulerOptions.MaxBatchSize" /> of zero resolves to for this store and
    /// pool.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The pool on a persistent store, clustered or not: there a round is round trips and a commit, and
    /// one round for every trigger already due is cheaper per firing than one round each (#3824). On a
    /// cluster the batched round also takes the cluster-wide <c>TRIGGER_ACCESS</c> row lock, even when it
    /// acquires nothing, and it pays anyway: with completions off that lock (#3863), the drain gate in
    /// <c>ClusteredOneOffDrainPostgresTest</c> measured two nodes 1.8 times as fast batched and four
    /// nodes 1.5 times (#3900). One in memory, where a round is a monitor rather than a round trip:
    /// #3862 measured a batch there faster for triggers that repeat and slower for a burst of one-offs,
    /// so the default that cannot make an in-memory scheduler slower stays.
    /// </para>
    /// <para>
    /// Never more than the pool, which is the bound the options validator holds an explicit value to,
    /// and never less than one, for a pool that reports no threads at all.
    /// </para>
    /// </remarks>
    internal static int AutomaticMaxBatchSize(IJobStore jobStore, IThreadPool threadPool)
    {
        if (jobStore.SupportsPersistence)
        {
            return Math.Max(1, threadPool.PoolSize);
        }

        return DefaultMaxBatchSize;
    }

    public ShutdownJobInterruption ShutdownJobInterruption { get; set; }

    /// <summary>
    /// Whether a firing of a job that requests recovery, cancelled by this scheduler's shutdown, is
    /// handed back for recovery rather than completed as cancelled.
    /// </summary>
    /// <remarks>
    /// The job store's own <see cref="AdoJobStoreOptions.RecoverFiringsCancelledByShutdown" />, read once
    /// when the scheduler is built, because the run shell decides before the store is told and the store
    /// it holds may be wrapped. <see langword="false" /> for any other store: the in-memory store has no
    /// recovery to hand a firing back to.
    /// </remarks>
    public bool RecoverFiringsCancelledByShutdown { get; set; }

    /// <summary>
    /// Whether a trigger carries the trace context of the call that scheduled it. Mirrors
    /// <see cref="QuartzSchedulerOptions.PropagateTraceContext" />, and defaults to the same value, so a
    /// scheduler assembled without the container behaves the way one assembled with it does.
    /// </summary>
    public bool PropagateTraceContext { get; set; } = true;

    /// <summary>
    /// Whether a failed execution span records its exception as a span event: the resolved
    /// <see cref="QuartzSchedulerOptions.RecordExceptionSpanEvents" />. A scheduler assembled without the
    /// container follows the environment, as one assembled with it does when the option is unset.
    /// </summary>
    public bool RecordExceptionSpanEvents { get; set; } = ExceptionSignal.RecordsSpanEvents(configured: null);

    /// <summary>
    /// The policy a failed firing is retried under when neither its trigger nor its job type names one,
    /// as <c>UseDefaultRetryPolicy</c> set it; <see langword="null" /> when the scheduler has none.
    /// </summary>
    public RetryPolicy? DefaultRetryPolicy { get; set; }

    /// <summary>
    /// The misfire instruction a trigger whose own instruction nobody stated is given when it is
    /// scheduled, as <see cref="QuartzSchedulerOptions.DefaultMisfireHandling" /> set it.
    /// </summary>
    public DefaultMisfireHandling DefaultMisfireHandling { get; set; }

    /// <summary>
    /// The time zone a trigger whose own zone nobody stated is given when it is scheduled, as
    /// <see cref="QuartzSchedulerOptions.DefaultTimeZone" /> set it; <see langword="null" /> leaves such a
    /// trigger reading as <see cref="TimeZoneInfo.Local" />.
    /// </summary>
    public TimeZoneInfo? DefaultTimeZone { get; set; }

    /// <summary>
    /// Which execution groups this node serves, as <see cref="QuartzSchedulerOptions.ServedExecutionGroups" />
    /// or <see cref="QuartzSchedulerOptions.RefusedExecutionGroups" /> configured it;
    /// <see langword="null" /> for a node that serves every group.
    /// </summary>
    /// <remarks>
    /// Read once, here, and put on every acquisition request the scheduler thread makes: the same
    /// instance every round, which is what lets a store tell a changed filter from the one it saw last.
    /// </remarks>
    public ExecutionGroupRouting? ExecutionGroupRouting { get; set; }

    public TimeProvider TimeProvider { get; set; }

    /// <summary>
    /// The instruments job executions are reported on. The container path replaces this with the
    /// instance built from its <c>IMeterFactory</c>.
    /// </summary>
    internal Diagnostics.Meters Meters { get; set; } = Diagnostics.Meters.Shared;

    /// <summary>
    /// What an <see cref="IJob{TInput}" />'s input is written and read with. The container path replaces
    /// this with the one built from this scheduler's own serializer registry.
    /// </summary>
    /// <remarks>
    /// Scheduler-level rather than store-level, because a typed input is carried by every store — the
    /// in-memory one has no serializer of its own and still round-trips one.
    /// </remarks>
    internal IJobInputSerializer JobInputSerializer { get; set; } = new Impl.SystemTextJsonJobInputSerializer();

    /// <summary>
    /// The <see cref="IJobExecutionMiddleware" /> chain wrapped around this scheduler's job executions,
    /// or <see langword="null" /> when it has none.
    /// </summary>
    /// <remarks>
    /// Composed once here rather than per firing, because the chain is the same for every firing a
    /// scheduler performs — see <see cref="Core.JobExecutionPipeline.Compose" />. Null rather than a
    /// chain that is only the job, so a scheduler with no middleware runs the job through exactly the
    /// call it always did.
    /// </remarks>
    internal JobExecutionDelegate? JobExecutionPipeline { get; set; }

    /// <summary>
    /// Whether <see cref="JobExecutionPipeline" /> begins a capture buffer for every firing: whether the
    /// scheduler calls <c>UseExecutionLogCapture()</c> (#4437).
    /// </summary>
    /// <remarks>
    /// Kept beside the composed chain because the chain alone cannot say it, and a firing's missing buffer
    /// cannot either: a firing that has not reached the capture middleware yet has none, as a firing of a
    /// scheduler that captures nothing has none. A running firing's log is read as "not captured" from this.
    /// </remarks>
    internal bool CapturesExecutionLog { get; set; }

    /// <summary>
    /// Whether <see cref="JobExecutionPipeline" /> holds the timeout middleware: whether the scheduler calls
    /// <c>AddJobTimeout</c> (#4560).
    /// </summary>
    /// <remarks>
    /// Kept beside the composed chain for the reason <see cref="CapturesExecutionLog" /> is. A firing whose
    /// trigger carries a job timeout of its own on a scheduler without the middleware is said once in the
    /// log, rather than run unbounded in silence: a trigger's budget is data that any node, a scheduling
    /// file or an operator may have written, so the scheduler firing it is the first to see it has nothing
    /// to enforce it with.
    /// </remarks>
    internal bool EnforcesJobTimeouts { get; set; }

    /// <summary>
    /// The execution history this scheduler's recorder writes, or <see langword="null" /> when it has no
    /// recorder.
    /// </summary>
    /// <remarks>
    /// Set by the recorder to its own store lookup, so a wait for a firing reads exactly the history the
    /// recorder writes, and reads none while <see cref="ExecutionHistoryOptions.MaxEntriesPerScheduler" /> is
    /// <c>0</c> (#4414).
    /// </remarks>
    internal Func<IExecutionHistoryStore?>? ExecutionHistory { get; set; }

    /// <summary>
    /// How this scheduler judges which of its jobs need attention: its container's evaluator for its name, and the
    /// health check's requirements for it (#4502).
    /// </summary>
    /// <remarks>
    /// Set where the container builds the scheduler. A scheduler built without one judges with an evaluator of its
    /// own and no configured requirements.
    /// </remarks>
    internal Diagnostics.JobHealthSource JobHealth { get; set; } = new(new Diagnostics.JobHealthEvaluator(), static () => []);

    internal ISchedulerRepository SchedulerRepository { get; set; }

    /// <summary>
    /// The keys this scheduler's declarations name, which its first start prunes the owned groups against
    /// when <see cref="SchedulingOptions.PruneUndeclaredInGroups" /> lists any, and which say whether the next
    /// start stores a trigger again; <see langword="null" /> for a scheduler the container did not build.
    /// </summary>
    internal Configuration.DeclaredContent? DeclaredContent { get; set; }
}