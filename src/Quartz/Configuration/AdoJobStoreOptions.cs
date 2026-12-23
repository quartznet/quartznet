using System.Data;
using System.Data.Common;

using Quartz.Impl.AdoJobStore;

namespace Quartz;

/// <summary>
/// Strongly typed configuration for the ADO.NET (persistent) job store.
/// </summary>
/// <remarks>
/// Binds from the <c>JobStore</c> section of the Quartz configuration, and is the typed
/// replacement for the <c>quartz.jobStore.*</c> property keys. Scheduler identity is not repeated
/// here — components that need it inject <see cref="QuartzSchedulerOptions"/> as well, and neither
/// are the clustering settings, which live once on <see cref="ClusteringOptions"/>.
/// </remarks>
public sealed class AdoJobStoreOptions
{
    /// <summary>
    /// The name of the data source this job store reads and writes through.
    /// </summary>
    /// <remarks>Resolves the matching named <see cref="DataSourceOptions"/>.</remarks>
    public string DataSource { get; set; } = "";

    /// <summary>
    /// The prefix applied to every Quartz table name. Defaults to
    /// <see cref="AdoConstants.DefaultTablePrefix"/>.
    /// </summary>
    public string TablePrefix { get; set; } = AdoConstants.DefaultTablePrefix;

    /// <summary>
    /// When <see langword="true"/>, job data maps are persisted as name/value string pairs rather than
    /// serialized objects, which keeps stored data readable and version tolerant.
    /// </summary>
    /// <remarks>
    /// This was <c>UseProperties</c>, which read as a verb and collided with
    /// <c>QuartzSchedulerBuilder.UseProperties</c> and <c>AddQuartz(properties)</c> — an unrelated thing
    /// about flat <c>quartz.*</c> configuration keys. The flat key that sets it is still
    /// <c>quartz.jobStore.useProperties</c>.
    /// </remarks>
    public bool StoreJobDataAsStrings { get; set; }

    /// <summary>
    /// How far past its scheduled fire time a trigger may be before it is considered misfired.
    /// </summary>
    public TimeSpan MisfireThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How often the misfire handler runs. Defaults to <see cref="MisfireThreshold"/> when unset.
    /// </summary>
    public TimeSpan? MisfireHandlerFrequency { get; set; }

    /// <summary>
    /// The maximum number of misfired triggers handled in a single pass.
    /// </summary>
    public int MaxMisfiresToHandleAtATime { get; set; } = 20;

    /// <summary>
    /// How long a statement the job store issues may run before the provider cancels it. Left unset,
    /// each statement keeps whatever default the ADO.NET provider gives a new command — 30 seconds for
    /// most of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This covers every statement the store issues, including the ones the lock handler takes its row
    /// lock with, which is where a timeout matters most: a node blocked on <c>QRTZ_LOCKS</c> behind a
    /// peer that has stopped without releasing it waits for the provider's default before it can fail
    /// and retry, and the scheduling loop is stalled for all of it.
    /// </para>
    /// <para>
    /// There is deliberately no per-statement override. A timeout that varies by statement is a way of
    /// saying some of the store's work is more expendable than the rest, and none of it is: every
    /// statement runs inside a lock the rest of the cluster is waiting on.
    /// </para>
    /// <para>
    /// ADO.NET's <see cref="System.Data.Common.DbCommand.CommandTimeout" /> counts whole seconds, so a
    /// value is rounded <em>up</em> to the next second — a configured 1500ms is applied as 2 seconds.
    /// Rounding up rather than down keeps a sub-second value from becoming zero, which every provider
    /// reads as "wait forever".
    /// </para>
    /// </remarks>
    public TimeSpan? CommandTimeout { get; set; }

    /// <summary>
    /// How long one attempt to take a job store lock may go on before it is reported as slow, or
    /// <see langword="null" /> to report nothing however long a lock takes. Defaults to 30 seconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A lock statement that is blocked throws nothing and returns nothing, so a node waiting behind a
    /// peer that stopped without releasing <c>QRTZ_LOCKS</c> — or behind a database session whose client
    /// is gone and which the server has not yet cleaned up — stops scheduling in complete silence: no
    /// retry runs, no failure is counted, and no listener is told. This is what breaks the silence. One
    /// warning is logged per acquisition, under event id 3716, and it names the lock, how long the wait
    /// has lasted and which requestor is waiting.
    /// </para>
    /// <para>
    /// It reports and nothing more: the wait is still the database's to end, and
    /// <see cref="CommandTimeout" /> — or a wait timeout written into the lock statement itself, through
    /// <see cref="SelectWithLockSql" /> — is what bounds it. Both are worth setting; this one only makes
    /// sure the operator finds out.
    /// </para>
    /// <para>
    /// Zero is refused rather than read as "warn immediately". Every acquisition takes some time, so a
    /// zero threshold is a warning per lock taken, which is the same as no signal at all; "report
    /// nothing" is spelled <see langword="null" />.
    /// </para>
    /// </remarks>
    public TimeSpan? LockWaitWarningThreshold { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long to wait before retrying after a database failure.
    /// </summary>
    /// <remarks>
    /// The back-off after a failure that was not transient — a database that is down rather than busy.
    /// The misfire handler sleeps for it between failing passes. The cluster check-in loop does so only
    /// once a failed check-in has spent the window its peers give it
    /// (<see cref="ClusteringOptions.CheckinInterval" /> plus
    /// <see cref="ClusteringOptions.CheckinMisfireThreshold" />); inside that window it retries sooner,
    /// and this value caps how long it may wait between those retries.
    /// </remarks>
    public TimeSpan DbRetryInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The number of times a transient database failure is retried.
    /// </summary>
    public int MaxTransientRetries { get; set; } = 3;

    /// <summary>
    /// How long to wait between transient database failure retries.
    /// </summary>
    public TimeSpan TransientRetryInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often an action the store repeats until it succeeds is reported as an error while it keeps
    /// failing: the first failure, and then every n-th, where n is this value. At least 1, which reports
    /// every failure.
    /// </summary>
    public int RetryableActionErrorLogThreshold { get; set; } = 4;

    /// <summary>
    /// An extra answer to "is this failure worth retrying", for a driver that reports a retryable
    /// condition Quartz does not recognise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Consulted first, and only additive: returning <see langword="false"/> — which is also what
    /// leaving this unset means — falls through to the built-in classification, so a predicate cannot
    /// make Quartz stop retrying something it already retries. That is deliberate. The built-in list is
    /// <see cref="DbException.IsTransient"/>, a SQLSTATE in class <c>40</c>, SQL Server's transient
    /// error numbers, SQLite's busy, locked and disk I/O error codes and <see cref="TimeoutException"/>,
    /// over the whole chain of inner exceptions; a driver that misreports one of those is a bug to fix in
    /// <c>TransientErrorDetector</c> rather than to work around here.
    /// </para>
    /// <para>
    /// The exception handed over is the store's own, so the driver's exception is usually its
    /// <see cref="Exception.InnerException"/> — <see cref="Exception.GetBaseException"/> is the short
    /// way to the one your driver threw.
    /// </para>
    /// <para>
    /// It is called on the failure path of a store operation, while a lock may be held, so it must be
    /// quick and must not throw: a predicate that throws would replace the database failure the store
    /// was about to report with one from the classification of it.
    /// </para>
    /// </remarks>
    public Func<Exception, bool>? IsTransient { get; set; }

    /// <summary>
    /// How many fires of one trigger in a row may fail before the trigger is stored <c>ERROR</c>, or
    /// <c>0</c> to never store it <c>ERROR</c> for this. Defaults to 5.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A fire that fails for a reason a retry will not cure — a constraint violation, a column the
    /// database no longer has — is rolled back alone, and the trigger is released and acquired again.
    /// One that fails every time was acquired again forever: each round cost a rolled-back transaction,
    /// and a <see cref="DisallowConcurrentExecutionAttribute" /> job's other triggers never fired behind
    /// it. After this many failures in a row the trigger is stored <c>ERROR</c>, the scheduler listeners
    /// hear <see cref="ISchedulerListener.TriggerInError" />, and event 3050 is logged.
    /// <see cref="IScheduler.ResetTriggerFromErrorState" /> brings it back once the cause is fixed.
    /// </para>
    /// <para>
    /// A misfire whose <see cref="ICalendar" />, or a trigger type of your own, throws counts as a failed
    /// fire too, at most once per <see cref="MisfireThreshold" />, and logs event 3603 each time. It is not
    /// counted inside a transaction the application owns. A misfire handled ends the run.
    /// </para>
    /// <para>
    /// Only such failures count. A transient one is retried, a failure of the whole batch fails every
    /// trigger in it alike, and a database that is down fails acquisition before any fire — none of those
    /// is counted, so an outage parks nothing. A fire that commits, on this node or another, starts the
    /// count again. The count is each node's own, so in a cluster a trigger may fail this many times on
    /// every node before one of them stores it <c>ERROR</c>.
    /// </para>
    /// <para>
    /// A failure your driver reports that is really transient belongs in <see cref="IsTransient" />, which
    /// retries it instead of counting it.
    /// </para>
    /// </remarks>
    public int MaxConsecutiveFireFailures { get; set; } = 5;

    /// <summary>
    /// Whether a firing that a shutdown interrupts is handed back for recovery, rather than completed as
    /// cancelled, when its job <see cref="IJobDetail.RequestsRecovery" />. Defaults to
    /// <see langword="false" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A job interrupted by <see cref="QuartzSchedulerOptions.ShutdownJobInterruption" /> that stops by
    /// throwing <see cref="OperationCanceledException" /> is completed by storing a recovery trigger, in
    /// the same transaction, as cluster recovery would after a crash. Another node fires it on its next
    /// acquisition, or this node does when it starts again; the job sees
    /// <see cref="IJobExecutionContext.Recovering" />.
    /// </para>
    /// <para>
    /// Nothing else changes. A job that is not asked to stop, or that returns when it is, has finished. An
    /// <see cref="IScheduler.Interrupt(JobKey, CancellationToken)" /> is still a cancellation. The firing is
    /// not a retry attempt and writes no job data, the triggers awaiting it wait on the recovery trigger
    /// instead, and its execution history row is <see cref="JobRunResult.Cancelled" /> with a summary
    /// saying it was handed back.
    /// </para>
    /// </remarks>
    public bool RecoverFiringsCancelledByShutdown { get; set; }

    /// <summary>
    /// Whether database row locks are used for synchronization. Required for clustering.
    /// </summary>
    /// <remarks>
    /// Turned on whatever it says, unless a lock handler was supplied, for a clustered store, for one that
    /// accepts enlisted transactions, and for a <see cref="ClusterObserver" />.
    /// </remarks>
    public bool UseDbLocks { get; set; }

    /// <summary>
    /// Whether a lock is taken when inserting new job or trigger rows.
    /// </summary>
    public bool LockOnInsert { get; set; } = true;

    /// <summary>
    /// Whether trigger acquisition happens inside the database lock.
    /// </summary>
    public bool AcquireTriggersWithinLock { get; set; }

    /// <summary>
    /// Whether a firing round whose every trigger may run beside itself takes no <c>TRIGGER_ACCESS</c>
    /// lock. Defaults to <see langword="true" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A round decides from its first read. It takes the lock when a candidate's job disallows concurrent
    /// execution, when a candidate's overlap policy is <c>Skip</c>, <c>BufferOne</c> or
    /// <c>CancelPrevious</c>, when the request counts against a cluster-scoped execution limit, when the
    /// store's transactions run above read committed, when <see cref="AcquireTriggersWithinLock" /> is on,
    /// on SQLite, and — on a cluster — while any live node is older than 4.6 or no check-in has read the
    /// state table yet. Otherwise the claim is a compare-and-swap on each row's fire time, and the fire
    /// writes rows this transaction holds. A round of one trigger that takes the lock takes it as 4.5 did.
    /// Under contention, rounds take the lock until the backlog clears: a round that lost a claim to another
    /// node makes the rounds after it locked, reason <c>contention</c>, until a locked round comes back short
    /// or two seconds pass.
    /// </para>
    /// <para>
    /// On SQL Server since 4.7, only in a cluster of two or more live 4.7 nodes, and only while the database
    /// has <c>READ_COMMITTED_SNAPSHOT</c> on, which the store reads once at startup. Otherwise firing rounds
    /// work as with this option off, reason <c>no_live_peer</c> or <c>read_committed_snapshot_off</c>: a single
    /// node has no contention for a round without the lock to save. A SQL Server round that takes no lock
    /// claims in one transaction and fires in a second
    /// (<see href="https://github.com/quartznet/quartznet/issues/4117">#4117</see>).
    /// </para>
    /// <para>
    /// <see langword="false" /> restores 4.5: a round of one acquires without the lock and the scheduler
    /// fires it under the lock in a second transaction, and every other round is locked throughout.
    /// </para>
    /// </remarks>
    public bool LockFreeFiringRounds { get; set; } = true;

    /// <summary>
    /// The isolation level the job store begins its own transactions at. Left unset, they are
    /// <see cref="IsolationLevel.ReadCommitted"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This replaced a <c>TxIsolationLevelSerializable</c> flag, which could say only "serializable" or
    /// "the default" and so could not express <see cref="IsolationLevel.Snapshot"/>,
    /// <see cref="IsolationLevel.RepeatableRead"/> or a deliberate
    /// <see cref="IsolationLevel.ReadUncommitted"/>. <see langword="null"/> means Quartz's default rather
    /// than the provider's, because those differ — MySQL's is repeatable read — and inheriting the
    /// provider's would silently change how the store behaves depending on which database it is talking
    /// to.
    /// </para>
    /// <para>
    /// SQLite is the exception: the store forces serializable there whatever this says, because
    /// concurrent SQLite transactions at a lower level fail with "database is locked".
    /// </para>
    /// <para>
    /// This applies only to connections the job store opens itself. An operation running on a connection
    /// the application enlisted uses whatever isolation level that transaction was begun at.
    /// </para>
    /// </remarks>
    public IsolationLevel? TransactionIsolationLevel { get; set; }

    /// <summary>
    /// Whether the job store may take part in a transaction the application owns, rather than
    /// always managing an ADO.NET transaction of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When enabled, the job store uses the connection the application enlisted with
    /// <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" /> or
    /// <see cref="SchedulerEnlistmentExtensions.EnlistConnection" /> for operations on that
    /// asynchronous flow, so scheduling either commits with the rest of the application's work or
    /// not at all.
    /// </para>
    /// <para>
    /// Taking part always means handing over a connection. Operations with nothing enlisted keep
    /// using a connection of the job store's own, and on the default store —
    /// <see cref="IQuartzBuilder.UsePersistentStore(System.Action{IPersistentStoreBuilder})" /> without
    /// more — that connection is deliberately kept out of any ambient
    /// <see cref="System.Transactions.Transaction" />. The store
    /// <see cref="IPersistentStoreBuilder.UseAmbientTransactions" /> selects is the exception, since
    /// running inside a container-managed transaction is that store's contract.
    /// </para>
    /// </remarks>
    public bool AcceptEnlistedTransactions { get; set; }

    /// <summary>
    /// Decides, as each scheduler call that reads or writes the job store begins, whether that call runs
    /// inside a transaction the application owns, so that no caller has to enlist it. Code only; left
    /// unset, every call keeps using the store's own transaction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The delegate is handed an <see cref="EnlistmentSourceContext" />, which carries the scheduler. To take
    /// part it calls <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" /> or
    /// <see cref="SchedulerEnlistmentExtensions.EnlistConnection" /> on that scheduler, and returns the
    /// <see cref="IDisposable" /> that ends the enlistment. It returns <see langword="null" /> when there
    /// is nothing to enlist, and the call then uses the store's own transaction. The scheduler disposes
    /// what is returned when the call completes, including when it fails or is cancelled.
    /// </para>
    /// <para>
    /// It runs synchronously, on the caller's thread, before the call's first <c>await</c>. That is the
    /// point of it: state an embedding framework keeps in a thread-static, such as the transaction it
    /// bound to the current thread, is still readable there, and is not after a <c>ConfigureAwait(false)</c>
    /// continuation. It is therefore synchronous by design, and quick: it must not block or call the
    /// scheduler.
    /// </para>
    /// <para>
    /// Through the container's <see cref="IScheduler" /> that holds once the scheduler is built: until then
    /// each call first awaits the build, and the source runs on whichever thread that await resumes on, where
    /// a thread-static is not to be found. The hosted service builds every scheduler when the host starts;
    /// otherwise await <see cref="ISchedulerFactory.GetScheduler" /> at startup. A source that reads an
    /// <see cref="AsyncLocal{T}" /> or <see cref="System.Transactions.Transaction.Current" /> is not affected.
    /// </para>
    /// <para>
    /// It is consulted by every <see cref="IScheduler" /> member that reads or writes the store - scheduling,
    /// unscheduling, rescheduling, adding, deleting and triggering jobs, pausing and resuming, every get,
    /// query and exists, the calendar members and <see cref="IScheduler.Clear" /> - and by none of
    /// <see cref="IScheduler.Start" />, <see cref="IScheduler.StartDelayed" />, <see cref="IScheduler.Standby" />,
    /// <see cref="IScheduler.Shutdown" />, the status and metadata members, <see cref="IScheduler.Context" />,
    /// <see cref="IScheduler.ListenerManager" />, the execution-limit members and the two interrupts. Every
    /// caller is consulted alike: the application, a job through <see cref="IJobExecutionContext.Scheduler" />,
    /// a listener, the HTTP API and the dashboard.
    /// </para>
    /// <para>
    /// <see cref="IScheduler.Interrupt" /> and <see cref="IScheduler.InterruptFireInstance" /> are exempt
    /// although on a clustered or observer store they do write: an interrupt request is recorded for a firing
    /// on another node. It is the scheduler's own signal to a running job, and it must not roll back with the
    /// application's transaction.
    /// </para>
    /// <para>
    /// It is not consulted when the flow already holds an enlistment for this scheduler: an explicit
    /// <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" /> wins. Nor is it ever offered the
    /// scheduler's own work - acquiring, firing and completing triggers, misfire handling, cluster
    /// check-in and recovery - which keeps using connections of the store's own.
    /// </para>
    /// <para>
    /// An enlistment made here is the same enlistment, and meets the same refusals: a provider other than
    /// the store's, SQLite with an ambient transaction, and a store that is not a persistent ADO.NET store.
    /// They throw from inside the delegate, and the exception reaches the caller unchanged before any store
    /// work. An exception from disposing what it returned reaches the caller after a call that succeeded,
    /// and never replaces the exception of one that failed.
    /// </para>
    /// <para>
    /// Disposing an enlistment of a <see cref="DbTransaction" /> raises the scheduling signal the call
    /// deferred, so a scope disposed as the call ends signals before the application has committed, and a
    /// trigger due soon may wait up to <see cref="QuartzSchedulerOptions.IdleWaitTime" /> to be seen. To
    /// signal after the commit, return a disposable that disposes the enlistment when the transaction
    /// completes instead. Calls inside one transaction have to be awaited one at a time.
    /// </para>
    /// <para>
    /// Start the scheduler outside the application's unit of work. The refusal of a start inside an enlistment
    /// cannot see an enlistment a source made, because that ends with each call, so a
    /// <see cref="IScheduler.Start" /> inside a unit of work that has already written through the source waits
    /// on the <c>TRIGGER_ACCESS</c> lock the application holds, and the application cannot commit while it waits.
    /// </para>
    /// <para>
    /// Requires <see cref="AcceptEnlistedTransactions" />: a store configured with this and without that
    /// fails when the scheduler is built. It is an object, so it has no <c>quartz.*</c> key.
    /// </para>
    /// </remarks>
    public Func<EnlistmentSourceContext, IDisposable?>? EnlistmentSource { get; set; }

    /// <summary>
    /// Whether the misfire handler double-checks the lock before doing work.
    /// </summary>
    public bool DoubleCheckLockMisfireHandler { get; set; } = true;

    /// <summary>
    /// Whether the misfire handler and cluster manager run on background threads, which do not keep
    /// the process alive on their own.
    /// </summary>
    /// <remarks>
    /// These two are the only real threads Quartz creates — the scheduling loop is a
    /// <see cref="System.Threading.Tasks.Task"/> — so this is the whole of the "do Quartz's threads
    /// hold my console application open" question. <c>UseBackgroundThreads</c> rather than
    /// <c>MakeThreadsDaemons</c>: "daemon" is the Java word for what .NET calls
    /// <see cref="System.Threading.Thread.IsBackground"/>.
    /// </remarks>
    public bool UseBackgroundThreads { get; set; }

    /// <summary>
    /// What the store does about its schema at startup: nothing, verify it, or create what is
    /// missing and then verify it.
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="Quartz.SchemaProvisioning.Validate"/>, which is what
    /// <c>PerformSchemaValidation = true</c> meant. <see cref="Quartz.SchemaProvisioning.None"/> is
    /// the old <see langword="false"/>.
    /// </remarks>
    public SchemaProvisioning SchemaProvisioning { get; set; } = SchemaProvisioning.Validate;

    /// <summary>
    /// Whether this scheduler keeps its execution history in the database rather than in the process
    /// that ran each job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set by <c>UsePersistentStore(store =&gt; store.UseExecutionHistory())</c>, which also registers
    /// the store that reads and writes it. Setting it here alone changes only what the schema check
    /// covers, which is why the builder method is the way to ask for this.
    /// </para>
    /// <para>
    /// It is on this options type because it is a statement about the <em>schema</em>: the history's three
    /// tables and their columns — from <c>database/migrations/4.2/add_execution_history_&lt;dialect&gt;.sql</c>,
    /// <c>4.3/add_execution_log</c> and <c>add_misfire_reason</c>, and <c>4.4/add_execution_outcome</c> — are
    /// optional, so startup probes for them only when this says they are in use, and names the oldest
    /// script missing. A database without them goes on working untouched while the history is off.
    /// </para>
    /// </remarks>
    public bool ExecutionHistory { get; set; }

    /// <summary>
    /// Whether this scheduler watches a cluster it is not a member of: it reads and writes the
    /// cluster's schedule, but never starts, never checks in, and never lists itself among the nodes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For an admin process: one that shares the cluster's store and scheduler name to read and edit
    /// the schedule, and never runs it. <c>UsePersistentStore(store =&gt; store.UseClusterObserver())</c>
    /// sets it, as do <c>quartz.jobStore.clusterObserver</c> and <c>Quartz:JobStore:ClusterObserver</c>.
    /// A dashboard's store-attached window is one.
    /// </para>
    /// <para>
    /// <strong>It refuses <see cref="IScheduler.Start" />.</strong> The call throws a
    /// <see cref="SchedulerException" /> before recovery, the check-in or the misfire handler has run,
    /// and the scheduler stays <see cref="SchedulerStatus.Created" />. Each of those is a node's
    /// start-up. A store that is not clustered puts the cluster's <c>ACQUIRED</c> and <c>BLOCKED</c>
    /// triggers back to <c>WAITING</c> and deletes this scheduler name's fired-trigger rows, a live
    /// node's in-flight firing among them; a clustered one checks in as a member and recovers at its
    /// first check-in, convicting any node it judges failed. A
    /// <see cref="Impl.ZeroSizeThreadPool" /> prevents none of it, because a start reaches the store
    /// before it asks the pool for anything. The refusal holds whether or not the store is clustered.
    /// A hosted service that starts the scheduler fails with it, so an admin process leaves
    /// <c>AutoStart</c> off.
    /// </para>
    /// <para>
    /// <strong>It changes the node listing.</strong> <see cref="IScheduler.QueryClusterNodes" />
    /// answers with the rows of <c>QRTZ_SCHEDULER_STATE</c> under this scheduler's name, judged by the
    /// row alone, and nothing else, clustered or not. The observer is never listed, whatever its
    /// instance id, and no node is <see cref="ClusterNode.IsCurrentNode" />. Without it, the asking
    /// scheduler is listed first, checked in or not. A scheduler that is not clustered writes no row,
    /// so observing one lists nothing.
    /// </para>
    /// <para>
    /// It changes no writes to the schedule: scheduling, pausing, triggering and deleting work as they do
    /// on any scheduler that has not started. An interrupt is recorded for a firing on another node whose
    /// check-in row is live and stamped 4.6 or later, clustered or not, and refused for any other,
    /// since no other node reads a request.
    /// </para>
    /// <para>
    /// <strong>It locks with the database</strong>, clustered or not, as <see cref="UseDbLocks" /> does,
    /// unless a lock handler was supplied. Its writes are then serialized with those of clustered nodes,
    /// which take the same row lock; nodes that are not clustered lock in process, and nothing serializes
    /// with them. Before 4.11 an observer that was not clustered locked in process. Over SQL Server's
    /// memory-optimized tables it needs the nodes' handler,
    /// <c>UseLockHandler&lt;SqlServerMemoryOptimizedUpdateRowLockHandler&gt;()</c>: the one the store builds
    /// fails its first lock there.
    /// </para>
    /// <para>
    /// <strong>With <c>UseExecutionHistory()</c>, its history only reads</strong> (4.11). It shows every row
    /// the nodes keep, bounded only by an age this process stated in <see cref="ExecutionHistoryOptions" />,
    /// and its store refuses <c>AddExecution</c> and <c>AddMisfire</c> with <see cref="NotSupportedException" />:
    /// a write would start this process sweeping the nodes' rows by its own bounds.
    /// </para>
    /// <para>
    /// When nothing is stored under its scheduler name, no check-in row, trigger or job, while the
    /// database holds other names, it logs event 3531 naming them as it is built: it would read an
    /// empty schedule, and what it scheduled would run nowhere.
    /// </para>
    /// </remarks>
    public bool ClusterObserver { get; set; }

    /// <summary>
    /// Overrides the SQL statement used to acquire the row lock. Defaulted for SQL Server to its
    /// <c>WITH (UPDLOCK,ROWLOCK)</c> form.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Read only when the job store builds a database-locking handler for itself, which is what it does
    /// when <see cref="UseDbLocks"/> is on — through clustering, enlisted transactions, a
    /// <see cref="ClusterObserver" />, or the setting itself — and no lock handler was supplied. A handler chosen with <c>UseLockHandler</c> takes its
    /// statement through its own constructor, and the store logs a warning at startup if this is set as
    /// well, since the value would silently do nothing.
    /// </para>
    /// <para>
    /// The statement must select the row in <c>{0}LOCKS</c> matching the <c>@schedulerName</c> and
    /// <c>@lockName</c> parameters, taking whatever lock the database needs to serialize the callers;
    /// <c>{0}</c> is the table prefix.
    /// </para>
    /// </remarks>
    public string? SelectWithLockSql { get; set; }

    /// <summary>
    /// Whether the ambient-transaction store opens the connections it creates before handing them to
    /// an operation. Defaults to <see langword="false" />, leaving the opening to the externally
    /// managed transaction.
    /// </summary>
    /// <remarks>
    /// Read only by that store, which is the one
    /// <see cref="IPersistentStoreBuilder.UseAmbientTransactions" /> selects — or
    /// <c>quartz.jobStore.type = Quartz.Impl.AdoJobStore.ExternalTransactionJobStore, Quartz</c>. It
    /// says nothing on the default local-transaction store.
    /// </remarks>
    public bool OpenConnection { get; set; }
}
