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

using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz.Diagnostics;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// Contains base functionality for ADO.NET-based JobStore implementations.
/// </summary>
/// <author><a href="mailto:jeff@binaryfeed.org">Jeffrey Wescott</a></author>
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
internal abstract partial class AdoJobStoreBase : IJobStore, ISharedExecutionGroupSource
{
    private readonly bool useProperties;
    private readonly Dictionary<string, ICalendar?> calendarCache = [];
    private readonly IDriverDelegate driverDelegate;
    private readonly Func<Exception, bool>? configuredIsTransient;
    private readonly FireFailureLedger fireFailures = new();
    private TimeSpan misfireThreshold = TimeSpan.FromMinutes(1); // one minute
    private readonly TimeSpan? misfirehandlerFrequence;

    private ClusterManager? clusterManager;
    private MisfireHandler? misfireHandler;
    private readonly ITypeLoader typeLoader;
    private readonly ISchedulerSignaler signaler;
    internal readonly TimeProvider timeProvider;

    /// <summary>
    /// Which execution groups this node serves, as the scheduler's options configured it, or
    /// <see langword="null" /> for every group. Handed to the delegate for the misfire sweep; acquisition
    /// reads the same thing off each request.
    /// </summary>
    private readonly ExecutionGroupRouting? routing;

    private volatile bool schedulerRunning;
    private volatile bool shutdown;
    private readonly ITriggerPersistenceDelegate[] triggerPersistenceDelegates;

    /// <summary>
    /// The instruments this store's cluster check-in and recovery publish on.
    /// </summary>
    /// <remarks>
    /// Assigned by the registration that resolves the store into a scheduler's resources, so that these
    /// measurements land on the same container-scoped meter the execution instruments do. It cannot be a
    /// constructor argument: <see cref="Diagnostics.Meters"/> is internal and this constructor is public,
    /// and the store is built by five different registrations. A store constructed by hand keeps the
    /// process-wide instruments, which is what a hand-built scheduler's execution metrics use too.
    /// </remarks>
    internal Meters Meters { get; set; } = Meters.Shared;

    /// <summary>
    /// Whether a misfire or check-in pass made outside any activity leaves the driver's spans as roots, or
    /// runs under the stand-in a store call does. See <see cref="QuartzSchedulerOptions.TraceRootStoreOperations" />.
    /// </summary>
    /// <remarks>
    /// Assigned by the same registration as <see cref="Meters" />, for the same reason. A store
    /// constructed by hand keeps the default, which leaves its passes as they were.
    /// </remarks>
    internal bool TraceRootStoreOperations { get; set; } = true;

    /// <summary>
    /// Starts the stand-in a misfire or check-in pass runs under when root work is not traced, or returns
    /// <see langword="null" /> when the pass should run as it is. Stopped by the method that runs the pass.
    /// </summary>
    /// <remarks>
    /// The rule <c>TracingJobStore</c> applies to a store call: only when the option is off, nothing is
    /// current, and the Quartz source has a listener. The first check-in runs from the call that starts
    /// the scheduler, and inside that caller's activity it stays in the caller's trace.
    /// </remarks>
    internal System.Diagnostics.Activity? StartUnrecordedPass(string operationName)
    {
        if (TraceRootStoreOperations || System.Diagnostics.Activity.Current is not null || !QuartzActivitySource.Instance.HasListeners())
        {
            return null;
        }

        return QuartzActivitySource.Unrecorded(operationName).Start();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AdoJobStoreBase"/> class.
    /// </summary>
    /// <param name="dependencies">
    /// Everything this store is built from. A derived store takes the same argument and chains it, so
    /// that a dependency added to <see cref="AdoJobStoreDependencies" /> reaches every store without
    /// any of them changing shape.
    /// </param>
    protected AdoJobStoreBase(AdoJobStoreDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);

        signaler = dependencies.SchedulerSignaler;
        ObjectSerializer = dependencies.ObjectSerializer;
        typeLoader = dependencies.TypeLoader;
        timeProvider = dependencies.TimeProvider;
        InstanceName = dependencies.SchedulerOptions.Value.InstanceName;
        InstanceId = dependencies.SchedulerOptions.Value.InstanceId;
        routing = ExecutionGroupRouting.From(dependencies.SchedulerOptions.Value);

        // The container has a logger factory and fills this in, which is what makes the store, its
        // cluster manager, its misfire handler, its delegate and its lock handler log in an application
        // that never touched LogProvider. A store built by hand is handed nothing and keeps reading the
        // ambient factory, which is what it did before there was anything to inject.
        LoggerFactory = dependencies.LoggerFactory ?? LogProviderLoggerFactory.Instance;

        // Created from the runtime type, so LocalTransactionJobStore and ExternalTransactionJobStore log
        // under their own names rather than everything arriving as AdoJobStoreBase.
        Logger = LoggerFactory.CreateLogger(GetType().FullName!);

        // One logger for every unit of work this store opens rather than one each: a holder is created
        // per operation, and CreateLogger<T> allocates.
        ConnectionLogger = LoggerFactory.CreateLogger<ConnectionAndTransactionHolder>();

        var options = dependencies.StoreOptions.Value;
        DataSource = options.DataSource;
        TablePrefix = options.TablePrefix ?? "";
        useProperties = options.StoreJobDataAsStrings;
        MisfireThreshold = options.MisfireThreshold;
        misfirehandlerFrequence = options.MisfireHandlerFrequency;
        MaxMisfiresToHandleAtATime = options.MaxMisfiresToHandleAtATime;

        var clustering = dependencies.ClusteringOptions.Value;
        Clustered = clustering.Enabled;
        ClusterCheckinInterval = clustering.CheckinInterval;
        ClusterCheckinMisfireThreshold = clustering.CheckinMisfireThreshold;

        DbRetryInterval = options.DbRetryInterval;
        MaxTransientRetries = options.MaxTransientRetries;
        TransientRetryInterval = options.TransientRetryInterval;
        RetryableActionErrorLogThreshold = options.RetryableActionErrorLogThreshold;
        configuredIsTransient = options.IsTransient;
        MaxConsecutiveFireFailures = options.MaxConsecutiveFireFailures;
        RecoverFiringsCancelledByShutdown = options.RecoverFiringsCancelledByShutdown;
        UseDbLocks = options.UseDbLocks;
        LockOnInsert = options.LockOnInsert;
        AcquireTriggersWithinLock = options.AcquireTriggersWithinLock;
        LockFreeFiringRounds = options.LockFreeFiringRounds;
        TransactionIsolationLevel = options.TransactionIsolationLevel;
        AcceptEnlistedTransactions = options.AcceptEnlistedTransactions;
        EnlistmentSource = options.EnlistmentSource;
        DoubleCheckLockMisfireHandler = options.DoubleCheckLockMisfireHandler;
        UseBackgroundThreads = options.UseBackgroundThreads;
        SchemaProvisioning = options.SchemaProvisioning;
        ExecutionHistory = options.ExecutionHistory;
        ClusterObserver = options.ClusterObserver;
        SelectWithLockSql = options.SelectWithLockSql;
        CommandTimeout = options.CommandTimeout;
        LockWaitWarningThreshold = options.LockWaitWarningThreshold;

        // Registered through UseTriggerPersistenceDelegate<T>() (or translated from the legacy
        // quartz.jobStore.driverDelegateInitString key by the property bridge) and handed to the driver
        // delegate when it is initialized.
        triggerPersistenceDelegates = dependencies.TriggerPersistenceDelegates?.ToArray() ?? [];

        // The store uses the provider it was given, and nothing else needs to be told about it: the
        // container is the registry, keyed by scheduler name, so two schedulers whose data sources
        // happen to share a name cannot end up talking to each other's database.
        DbProvider = dependencies.DbProvider;

        // The delegate and lock handler are chosen by configuration and built by the container, rather
        // than loaded from a type name here.
        driverDelegate = dependencies.DriverDelegate;

        // A lock handler is only injected when one was chosen explicitly. Left null, Initialize picks
        // between database row locks and an in-process monitor once the delegate and clustering settings
        // are known — a decision that cannot be made at registration time, because it depends on which
        // database this store turns out to be talking to.
        LockHandler = dependencies.LockHandler!;
    }

    /// <summary>
    /// The name of the data source this store reads and writes through.
    /// </summary>
    internal string DataSource { get; } = "";

    /// <summary>
    /// Gets the log.
    /// </summary>
    /// <value>The log.</value>
    internal ILogger Logger { get; }

    /// <summary>
    /// The factory everything this store owns creates its loggers from — the cluster manager, the
    /// misfire handler, the units of work, and through the two initialization contexts the driver
    /// delegate and the lock handler.
    /// </summary>
    internal ILoggerFactory LoggerFactory { get; }

    /// <summary>
    /// The logger every unit of work this store opens reports its connection and transaction failures
    /// through, created once because a unit of work is created per operation.
    /// </summary>
    internal ILogger<ConnectionAndTransactionHolder> ConnectionLogger { get; }

    /// <summary>
    /// The prefix pre-pended to all table names.
    /// </summary>
    internal string TablePrefix { get; }

    /// <summary>
    /// The instance id of the scheduler (unique within a cluster).
    /// </summary>
    /// <remarks>
    /// Read from configuration at construction and settled in <see cref="Initialize" />, which is the
    /// first point at which a generated id exists — the store is built before the generator has run, and
    /// its rows are keyed by the value.
    /// </remarks>
    internal string InstanceId { get; private set; } = "";

    /// <summary>
    /// The name of the scheduler, shared by every node of a cluster.
    /// </summary>
    /// <inheritdoc cref="InstanceId" path="/remarks" />
    internal string InstanceName { get; private set; } = "";

    /// <summary>
    /// The number of retries before an error is logged for recovery operations.
    /// </summary>
    internal int RetryableActionErrorLogThreshold { get; }

    /// <summary>
    /// The serializer that turns job data and calendars into what the database stores.
    /// </summary>
    internal IObjectSerializer? ObjectSerializer { get; }

    public TimeSpan EstimatedTimeToReleaseAndAcquireTrigger { get; } = TimeSpan.FromMilliseconds(70);

    /// <summary>
    /// Whether this instance is part of a cluster.
    /// </summary>
    /// <remarks>
    /// Derived state rather than a setting of the store: it reports what
    /// <see cref="ClusteringOptions.Enabled" /> says. The internal setter is for tests that drive two
    /// stores on one SQLite file as nodes of a cluster, which a SQLite store refuses to be configured as.
    /// </remarks>
    public bool Clustered { get; internal set; }

    /// <summary>
    /// The frequency at which this instance "checks-in"
    /// with the other instances of the cluster. -- Affects the rate of
    /// detecting failed instances.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="ClusteringOptions.CheckinInterval" />.
    /// </remarks>
    internal TimeSpan ClusterCheckinInterval { get; }

    /// <summary>
    /// The time span by which a check-in must have missed its
    /// next-fire-time, in order for it to be considered "misfired" and thus
    /// other scheduler instances in a cluster can consider a "misfired" scheduler
    /// instance as failed or dead.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="ClusteringOptions.CheckinMisfireThreshold" />.
    /// </remarks>
    internal TimeSpan ClusterCheckinMisfireThreshold { get; }

    /// <summary>
    /// The maximum number of misfired triggers that the misfire handling
    /// thread will try to recover at one time (within one transaction).  The
    /// default is 20.
    /// </summary>
    internal int MaxMisfiresToHandleAtATime { get; }

    /// <summary>
    /// The database retry interval.
    /// </summary>
    /// <value>The db retry interval.</value>
    internal TimeSpan DbRetryInterval { get; }

    /// <summary>
    /// The maximum number of retries for transient database exceptions
    /// (such as deadlocks) before giving up and propagating the exception.
    /// </summary>
    /// <remarks>
    /// Defaults to 3. A value of 0 disables transient retries. Each retry is
    /// delayed by <see cref="TransientRetryInterval"/>.
    /// </remarks>
    internal int MaxTransientRetries { get; }

    /// <summary>
    /// The delay between automatic retries for transient database
    /// exceptions (such as deadlocks).
    /// </summary>
    /// <remarks>
    /// Defaults to 1 second. This is intentionally shorter than <see cref="DbRetryInterval"/>
    /// because transient errors like deadlocks resolve quickly and the retry should be
    /// near-immediate. <see cref="TimeSpan.Zero"/> means no delay between retries.
    /// </remarks>
    internal TimeSpan TransientRetryInterval { get; }

    /// <summary>
    /// How many fires of one trigger in a row may fail before it is stored <c>ERROR</c>; <c>0</c> never
    /// stores it <c>ERROR</c> for this.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.MaxConsecutiveFireFailures" />, and counted in a
    /// <see cref="FireFailureLedger" /> of this store's own.
    /// </remarks>
    internal int MaxConsecutiveFireFailures { get; }

    /// <summary>
    /// Whether a firing a shutdown interrupted is handed back for recovery when its job requests it.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.RecoverFiringsCancelledByShutdown" />. The
    /// scheduler reads it once, as it is built, and marks the completions it applies to; see
    /// <see cref="TriggeredJobCompleteContext.HandBackForRecovery" />.
    /// </remarks>
    internal bool RecoverFiringsCancelledByShutdown { get; }

    /// <summary>
    /// Whether this instance uses database-based thread synchronization.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.UseDbLocks" />, and turned on by
    /// <see cref="Initialize" /> for a configuration that cannot work without it - clustering,
    /// enlisted transactions, container-managed transactions, and a cluster observer.
    /// </remarks>
    internal bool UseDbLocks { get; set; }

    /// <summary>
    /// Whether this instance may take part in a transaction the application owns, rather than always
    /// managing an ADO.NET transaction of its own. Defaults to <see langword="false" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When enabled, the job store uses the connection the application enlisted with
    /// <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" /> or
    /// <see cref="SchedulerEnlistmentExtensions.EnlistConnection" /> for operations on that
    /// asynchronous flow. The application owns the commit, so the job store neither commits nor rolls
    /// back, and scheduling either happens together with the rest of the work or not at all.
    /// </para>
    /// <para>
    /// Taking part always means handing over a connection. Operations with nothing enlisted keep using
    /// a connection of the job store own, and for <see cref="LocalTransactionJobStore" /> that
    /// connection is deliberately kept out of any ambient
    /// <see cref="System.Transactions.Transaction" />: joining a scope whose outcome the job store does
    /// not control would also put a second connection in that transaction, which needs a distributed
    /// transaction and is not available on every provider.
    /// <see cref="ExternalTransactionJobStore" /> is the exception - running inside a transaction its
    /// container manages is that store contract, so its connections enlist as they always have.
    /// </para>
    /// <para>
    /// Because locks taken during an application-owned transaction are only released when that
    /// transaction completes, enabling this switches locking to database locks
    /// (<see cref="UseDbLocks" />) unless an explicit lock handler was configured.
    /// </para>
    /// </remarks>
    internal bool AcceptEnlistedTransactions { get; }

    /// <summary>
    /// What decides, as a scheduler call begins, whether it runs in a transaction the application owns,
    /// or <see langword="null" /> when nothing does.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.EnlistmentSource" />. The store never calls it: the
    /// scheduler reads it once, as it is built, and consults it from <see cref="StdScheduler" /> - the one
    /// place every caller's scheduler call passes through and the scheduler's own work does not.
    /// </remarks>
    internal Func<EnlistmentSourceContext, IDisposable?>? EnlistmentSource { get; }

    /// <summary>
    /// Whether or not to obtain locks when inserting new jobs/triggers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Defaults to <see langword="true" />, which is safest - some db's (such as
    /// MS SQLServer) seem to require this to avoid deadlocks under high load,
    /// while others seem to do fine without.  Settings this to false means
    /// isolation guarantees between job scheduling and trigger acquisition are
    /// entirely enforced by the database.  Depending on the database and it's
    /// configuration this may cause unusual scheduling behaviors.
    /// </para>
    /// <para>
    /// Setting this property to <see langword="false" /> will provide a
    /// significant performance increase during the addition of new jobs
    /// and triggers.
    /// </para>
    /// </remarks>
    internal bool LockOnInsert { get; } = true;

    /// <summary>
    /// The time span by which a trigger must have missed its
    /// next-fire-time, in order for it to be considered "misfired" and thus
    /// have its misfire instruction applied.
    /// </summary>
    /// <remarks>
    /// The one configuration value that stays settable on both stores: it is read on every misfire
    /// pass rather than only at startup, and a test or an operator tool changes it on a live store.
    /// </remarks>
    public TimeSpan MisfireThreshold
    {
        get => misfireThreshold;
        internal set
        {
            if (value.TotalMilliseconds < 1)
            {
                Throw.ArgumentException("MisfireThreshold must be larger than 0");
            }
            misfireThreshold = value;
        }
    }

    /// <summary>
    /// How often the misfire handler checks for misfires. Defaults to
    /// <see cref="MisfireThreshold"/>.
    /// </summary>
    internal TimeSpan MisfireHandlerFrequency => misfirehandlerFrequence.GetValueOrDefault(MisfireThreshold);

    /// <summary>
    /// The isolation level the transactions this store begins for itself run at, or
    /// <see langword="null" /> for Quartz's default of <see cref="IsolationLevel.ReadCommitted" />.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.TransactionIsolationLevel" />, and forced to
    /// <see cref="IsolationLevel.Serializable" /> by <see cref="Initialize" /> for SQLite, which needs
    /// it.
    /// </remarks>
    internal IsolationLevel? TransactionIsolationLevel { get; set; }

    /// <summary>
    /// Whether or not the query and update to acquire a Trigger for firing
    /// should be performed after obtaining an explicit DB lock (to avoid
    /// possible race conditions on the trigger's db row).  This is
    /// is considered unnecessary for most databases (due to the nature of
    ///  the SQL update that is performed), and therefore a superfluous performance hit.
    /// </summary>
    /// <remarks>
    /// However, if batch acquisition is used, it is important for this behavior
    /// to be used for all dbs.
    /// </remarks>
    internal bool AcquireTriggersWithinLock { get; set; }

    /// <summary>
    /// Whether a firing round whose every trigger may run beside itself takes no
    /// <see cref="SchedulerLock.TriggerAccess" /> (#4067). Configured through
    /// <see cref="AdoJobStoreOptions.LockFreeFiringRounds" />; what still locks is
    /// <see cref="StaticRoundLockReason" />'s and the round's own to say.
    /// </summary>
    internal bool LockFreeFiringRounds { get; set; }

    /// <summary>
    /// When true, all operations (including reads) acquire a lock before
    /// accessing the database. Required for SQLite to prevent concurrent
    /// serializable transactions from causing "database is locked" errors.
    /// </summary>
    internal bool LockAllOperations { get; set; }

    /// <summary>
    /// Why every firing round of this store takes <see cref="SchedulerLock.TriggerAccess" />, or
    /// <see langword="null" /> when a round decides for itself (#4067). A property of the store's
    /// configuration and its database, in the order the rule asks: SQLite, the option,
    /// <see cref="AcquireTriggersWithinLock" />, an isolation level above read committed — where a lost claim
    /// is a serialization failure that costs a retry interval rather than a zero-row update — a delegate that
    /// takes no part in fire-on-acquire rounds, whose overridden claim or fire the round's members would
    /// bypass, a SQL Server store that is not clustered, and a SQL Server database that does not read committed
    /// snapshots (#4117).
    /// </summary>
    internal RoundLockReason? StaticRoundLockReason
    {
        get
        {
            if (ConfiguredRoundLockReason is { } configured)
            {
                return configured;
            }

            // Until the startup probe has said otherwise, which is also what a failed probe leaves.
            if (Delegate is StdAdoDelegate { LockFreeRoundsNeedReadCommittedSnapshot: true } && readsCommittedSnapshot != true)
            {
                return RoundLockReason.ReadCommittedSnapshotOff;
            }

            return null;
        }
    }

    /// <summary>
    /// The part of <see cref="StaticRoundLockReason" /> the store's options and its delegate decide, with no
    /// database to ask.
    /// </summary>
    private RoundLockReason? ConfiguredRoundLockReason
    {
        get
        {
            if (LockAllOperations)
            {
                return RoundLockReason.LockAllOperations;
            }

            if (!LockFreeFiringRounds)
            {
                return RoundLockReason.OptionOff;
            }

            if (AcquireTriggersWithinLock)
            {
                return RoundLockReason.AcquireTriggersWithinLock;
            }

            if (TransactionIsolationLevel is { } level && level != IsolationLevel.ReadCommitted)
            {
                return RoundLockReason.IsolationLevel;
            }

            if (!Delegate.SupportsFireOnAcquire)
            {
                return RoundLockReason.Delegate;
            }

            // A store that is not clustered has no peer, and never will (#4117).
            if (!Clustered && NeedsLivePeerForLockFreeRounds)
            {
                return RoundLockReason.NoLivePeer;
            }

            return null;
        }
    }

    /// <summary>
    /// Whether the dialect's rounds take no lock only beside another live node
    /// (<see cref="StdAdoDelegate.LockFreeRoundsNeedLivePeer" />): SQL Server (#4117).
    /// </summary>
    private bool NeedsLivePeerForLockFreeRounds => Delegate is StdAdoDelegate { LockFreeRoundsNeedLivePeer: true };

    /// <summary>
    /// What the startup probe found the database's <c>READ_COMMITTED_SNAPSHOT</c> to be, for a dialect that
    /// asks (<see cref="StdAdoDelegate.LockFreeRoundsNeedReadCommittedSnapshot" />); <see langword="null" />
    /// before it has asked, and <see langword="false" /> when the asking failed (#4117).
    /// </summary>
    private bool? readsCommittedSnapshot;

    /// <summary>Why the probe failed, for the startup line; <see langword="null" /> when it did not.</summary>
    private string? readCommittedSnapshotProbeFailure;

    /// <summary>
    /// Asks the database once whether it reads committed snapshots, for a dialect whose firing rounds may
    /// take no lock only then (#4117): SQL Server's read committed otherwise takes shared locks, and a
    /// round's read waits on — and deadlocks with — another node's claim.
    /// </summary>
    /// <remarks>
    /// Not asked when the options or the delegate lock every round anyway, nor of a dialect that does not
    /// need it. A failure — a database not reachable yet, a login refused the catalog view — is an answer
    /// of no: the rounds keep the lock, which is always correct. Asked once: a database switched over while
    /// the scheduler runs keeps the answer it had at startup until the scheduler restarts.
    /// </remarks>
    internal async ValueTask ProbeReadCommittedSnapshot(CancellationToken cancellationToken = default)
    {
        if (ConfiguredRoundLockReason is not null || Delegate is not StdAdoDelegate { LockFreeRoundsNeedReadCommittedSnapshot: true } dialect)
        {
            return;
        }

        try
        {
            readsCommittedSnapshot = await ExecuteWithoutLock(conn => dialect.SelectReadsCommittedSnapshot(conn, cancellationToken), cancellationToken).ConfigureAwait(false);
            readCommittedSnapshotProbeFailure = null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            readsCommittedSnapshot = false;
            readCommittedSnapshotProbeFailure = e.Message;
        }
    }

    /// <summary>
    /// Says once, at startup, whether a firing round may take no lock, and if not, why and what to change.
    /// </summary>
    /// <remarks>
    /// After the schema check and the probe, with everything the static rule reads settled: SQLite's
    /// forcing, the delegate, the isolation level, the database. What a round decides for itself is its
    /// own to log.
    /// </remarks>
    internal void LogLockFreeFiringRounds()
    {
        if (StaticRoundLockReason is { } roundsLockedBy)
        {
            string detail = roundsLockedBy.Describe();
            if (roundsLockedBy == RoundLockReason.ReadCommittedSnapshotOff && readCommittedSnapshotProbeFailure is { } failure)
            {
                detail += " (the setting could not be read: " + failure + ")";
            }

            Logger.LockFreeFiringRounds("off", detail);
            return;
        }

        string locked = "a round with a serial job, an overlap policy or a cluster-scoped limit still takes TRIGGER_ACCESS";
        if (Clustered)
        {
            locked += string.Create(CultureInfo.InvariantCulture, $", as does every round while a live node is older than {LockFreeRoundsPeerVersion.ToString(2)}");
            if (NeedsLivePeerForLockFreeRounds)
            {
                locked += " or no other live node is in the cluster";
            }
        }

        if (Delegate is StdAdoDelegate { FiresLockFreeRoundsApart: true })
        {
            locked += "; a round without it claims in one transaction and fires in a second";
        }

        Logger.LockFreeFiringRounds("on", locked);
    }

    /// <summary>
    /// The SQL statement used to select and lock a row in the "locks" table.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.SelectWithLockSql" />, and defaulted by
    /// <see cref="Initialize" /> to the SQL Server specific statement when that is the database in use.
    /// Read only when this store builds a database-locking handler for itself: a handler supplied
    /// through <c>UseLockHandler</c> was given its statement by whoever built it, and
    /// <see cref="Initialize" /> warns when both are configured.
    /// </remarks>
    /// <seealso cref="SelectForUpdateLockHandler" />
    internal string? SelectWithLockSql { get; set; }

    /// <summary>
    /// How long a statement this store issues may run before the provider cancels it, or
    /// <see langword="null" /> to leave each provider's own default in place.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.CommandTimeout" />, and handed on to both the
    /// driver delegate and the lock handler so that every statement — including the one that takes the
    /// row lock — is bounded by the same value.
    /// </remarks>
    internal TimeSpan? CommandTimeout { get; }

    /// <summary>
    /// How long one attempt to take a lock may go on before the lock handler reports it as slow, or
    /// <see langword="null" /> to report nothing.
    /// </summary>
    /// <remarks>
    /// Configured through <see cref="AdoJobStoreOptions.LockWaitWarningThreshold" />, and handed to the
    /// lock handler, which is where the wait actually happens.
    /// </remarks>
    internal TimeSpan? LockWaitWarningThreshold { get; }

    protected ITypeLoader TypeLoader => typeLoader;

    /// <summary>
    /// Whether the threads spawned by this JobStore are
    /// marked as daemon.  Possible threads include the <see cref="MisfireHandler" />
    /// and the <see cref="ClusterManager"/>.
    /// </summary>
    internal bool UseBackgroundThreads { get; }

    /// <summary>
    /// Whether to check to see if there are Triggers that have misfired
    /// before actually acquiring the lock to recover them.  This should be
    /// set to false if the majority of the time, there are misfired
    /// Triggers.
    /// </summary>
    internal bool DoubleCheckLockMisfireHandler { get; }

    /// <summary>
    /// What this store does about its schema when it starts: nothing, verify it, or create what is
    /// missing and then verify it. Defaults to <see cref="Quartz.SchemaProvisioning.Validate" />.
    /// </summary>
    internal SchemaProvisioning SchemaProvisioning { get; } = SchemaProvisioning.Validate;

    /// <summary>
    /// Whether this store's schema has to carry the two execution-history tables, which only
    /// <c>UseExecutionHistory()</c> puts to use.
    /// </summary>
    internal bool ExecutionHistory { get; }

    /// <summary>
    /// Whether this store watches a cluster it is not a member of, which is what an admin process's
    /// <c>UseClusterObserver()</c> and a dashboard's store-attached window are. Such a store refuses
    /// <see cref="SchedulerStarted" />. See <see cref="AdoJobStoreOptions.ClusterObserver" />.
    /// </summary>
    internal bool ClusterObserver { get; }

    public TimeSpan GetAcquireRetryDelay(int failureCount) => DbRetryInterval;

    protected DbMetadata DbMetadata => DbProvider.Metadata;

    /// <summary>
    /// Hands the container-supplied delegate the settings it needs, which are only complete once the
    /// store has been configured.
    /// </summary>
    private void InitializeDelegate()
    {
        driverDelegate.Initialize(new DriverDelegateContext
        {
            UseProperties = CanUseProperties,
            TablePrefix = TablePrefix,
            SchedulerName = InstanceName,
            InstanceId = InstanceId,
            DbProvider = DbProvider,
            TypeLoader = typeLoader,
            ObjectSerializer = ObjectSerializer,
            TriggerPersistenceDelegates = triggerPersistenceDelegates,
            TimeProvider = timeProvider,
            CommandTimeout = CommandTimeout,
            LoggerFactory = LoggerFactory,
            ServedExecutionGroups = routing?.Served,
            RefusedExecutionGroups = routing?.Refused,
        });
    }

    /// <summary>
    /// The driver delegate this store speaks to its database through.
    /// </summary>
#pragma warning disable CA1716
    protected IDriverDelegate Delegate => driverDelegate;
#pragma warning restore CA1716

    /// <summary>
    /// The database provider this store was built with.
    /// </summary>
    internal IDbProvider DbProvider { get; }

    internal ILockHandler LockHandler { get; set; } = null!;

    /// <summary>
    /// Get whether String-only properties will be handled in JobDataMaps.
    /// </summary>
    internal bool CanUseProperties => useProperties;

    /// <summary>
    /// Called by the QuartzScheduler before the <see cref="IJobStore" /> is
    /// used, in order to give it a chance to Initialize.
    /// </summary>
    public virtual async ValueTask Initialize(SchedulerIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (string.IsNullOrWhiteSpace(DataSource))
        {
            Throw.SchedulerConfigException("DataSource name not set.");
        }

        // The constructor read the configured identity, which is all there was at the time; this is the
        // settled one, and the only place it differs is a generated instance id, which does not exist
        // until the generator has run. Applied before InitializeDelegate, because the delegate and the
        // lock handler are both built with it below and every row this store writes is keyed by it.
        InstanceName = identity.SchedulerName;
        InstanceId = identity.InstanceId;

        LastCheckin = timeProvider.GetUtcNow();
        InitializeDelegate();

        if (Delegate is SQLiteDelegate && LockHandler is not SqliteLockHandler)
        {
            Logger.SqliteLockHandlerSubstituted();
            LockHandler = new SqliteLockHandler();
        }

        if (Delegate is SQLiteDelegate)
        {
            if (Clustered)
            {
                Throw.InvalidConfigurationException("SQLite cannot be used as clustered mode due to locking problems");
            }
            if (!AcquireTriggersWithinLock)
            {
                Logger.SqliteAcquireTriggersWithinLockForced();
                AcquireTriggersWithinLock = true;
            }
            if (TransactionIsolationLevel != IsolationLevel.Serializable)
            {
                // Not a default but a requirement: concurrent SQLite transactions at a lower level fail
                // with "database is locked", so an explicit lower level is overridden rather than kept.
                Logger.SqliteSerializableIsolationForced();
                TransactionIsolationLevel = IsolationLevel.Serializable;
            }
            if (!LockAllOperations)
            {
                Logger.SqliteLockAllOperationsForced();
                LockAllOperations = true;
            }
        }

        // The job store own connections still honour this; a connection the application enlisted was
        // begun at whatever level the application chose, and cannot be changed after the fact.
        if (AcceptEnlistedTransactions && TransactionIsolationLevel is not null && Delegate is not SQLiteDelegate)
        {
            Logger.IsolationLevelIgnoredForEnlistedTransactions();
        }

        // If the user hasn't specified an explicit lock handler, then
        // choose one based on CMT/Clustered/UseDbLocks.
        if (LockHandler is null)
        {
            // If the user hasn't specified an explicit lock handler,
            // then we *must* use DB locks with clustering
            if (Clustered)
            {
                UseDbLocks = true;
            }

            // The same applies when the application owns the transaction: InProcessLockHandler releases its
            // in-process lock as soon as our work is done, which is before the application has
            // committed, so another caller could act on scheduling data that is not visible yet.
            if (AcceptEnlistedTransactions)
            {
                UseDbLocks = true;
            }

            // And for a cluster observer, clustered or not (#4582): its writes are to a schedule other
            // processes run, and an in-process lock excludes none of them. Beside clustered nodes the row
            // lock is theirs, so an admin process that left clustering off is serialized with them all the
            // same; beside nodes that are not clustered it takes a lock nobody else does, as it costs
            // nothing to.
            if (ClusterObserver)
            {
                UseDbLocks = true;
            }

            if (UseDbLocks)
            {
                if (Delegate is SqlServerDelegate)
                {
                    if (SelectWithLockSql is null)
                    {
                        const string DefaultLockSql = "SELECT * FROM {0}LOCKS WITH (UPDLOCK,ROWLOCK) WHERE " + AdoConstants.ColumnSchedulerName + " = @schedulerName AND LOCK_NAME = @lockName";
                        Logger.SqlServerLockSqlDefaulted(DefaultLockSql);
                        SelectWithLockSql = DefaultLockSql;
                    }
                }

                if (Delegate is PostgreSQLDelegate)
                {
                    LockHandler = new PostgreSqlSelectForUpdateLockHandler(TablePrefix, InstanceName, SelectWithLockSql, DbProvider);
                }
                else
                {
                    LockHandler = new SelectForUpdateLockHandler(TablePrefix, InstanceName, SelectWithLockSql, DbProvider);
                }

                Logger.UsingDatabaseLocking(LockHandler.GetType().Name);
            }
            else
            {
                LockHandler = new InProcessLockHandler();
                Logger.UsingMonitorLocking(LockHandler.GetType().Name);
            }
        }
        else
        {
            // The branch above names the handler this store built for itself; this names the one it was
            // handed, so "which handler locks?" has an answer in the log whichever way the handler
            // arrived. SQLite's substitution announced itself already.
            if (LockHandler is not SqliteLockHandler)
            {
                Logger.UsingConfiguredLockHandler(LockHandler.GetType().Name);
            }

            // A lock handler that was chosen explicitly carries its own statement, through its
            // constructor. SelectWithLockSql only ever reached a handler this store built for itself, so
            // configuring both leaves the statement doing nothing and the drift is invisible.
            if (SelectWithLockSql is not null)
            {
                if (LockHandler is SqliteLockHandler)
                {
                    // SQLite arrives here with a handler the store installed rather than one the caller
                    // chose, so this is a property of the database rather than a configuration to undo.
                    Logger.RowLockStatementIgnoredBySqlite();
                }
                else
                {
                    Logger.RowLockStatementIgnoredBySuppliedHandler(LockHandler.GetType().Name);
                }
            }

            // be ready to give a friendly warning if locks would be released before the application commits
            if (AcceptEnlistedTransactions && !LockHandler.RequiresConnection)
            {
                if (LockHandler is SqliteLockHandler)
                {
                    // SQLite gets this handler unconditionally, before the upgrade to database locks
                    // can be applied, and it cannot be swapped for one - so this is a property of the
                    // combination rather than something to reconfigure away.
                    Logger.EnlistedTransactionsWithSqlite();
                }
                else
                {
                    Logger.EnlistedTransactionsWithInProcessLocking(LockHandler.GetType().Name);
                }
            }

            // be ready to give a friendly warning if SQL Server is used and sub-optimal locking
            if (LockHandler is UpdateRowLockHandler and not SqlServerMemoryOptimizedUpdateRowLockHandler && Delegate is SqlServerDelegate)
            {
                Logger.SqlServerCouldUseRowLocking();
            }
            // be ready to give a friendly warning if SQL Server provider and wrong delegate
            Type? connectionType = DbProvider.ExpectedConnectionType();
            if (connectionType?.Namespace is not null
                && connectionType.Namespace.Contains("SqlClient")
                && connectionType.Name == "SqlConnection"
                && !(Delegate is SqlServerDelegate))
            {
                Logger.SqlServerProviderWithoutSqlServerDelegate();
            }
        }

        // The lock handler learns which scheduler it locks for from the store, on both construction
        // paths: a handler the store built itself is told the same identity its constructor arguments
        // carried, and a handler the container or configuration supplied would otherwise query
        // QRTZ_LOCKS with a null scheduler name, whatever the store is actually configured with.
        LockHandler.Initialize(new LockHandlerContext
        {
            SchedulerName = InstanceName,
            InstanceId = InstanceId,
            TablePrefix = TablePrefix,
            TimeProvider = timeProvider,
            CommandTimeout = CommandTimeout,
            LockWaitWarningThreshold = LockWaitWarningThreshold,
            LoggerFactory = LoggerFactory,
        });

        if (SchemaProvisioning == SchemaProvisioning.CreateIfMissing)
        {
            await CreateSchema(cancellationToken).ConfigureAwait(false);
        }

        if (SchemaProvisioning != SchemaProvisioning.None)
        {
            try
            {
                var objectCount = await ExecuteWithoutLock<int>(conn => ValidateSchemaWithOptionalTables(conn, cancellationToken), cancellationToken).ConfigureAwait(false);
                Logger.SchemaValidated(objectCount);
            }
            catch (Exception ex) when (SaysNothingAboutTheSchema(ex))
            {
                string error = "Database schema validation"
                               + (string.IsNullOrEmpty(TablePrefix) ? "" : $" under table prefix '{TablePrefix}'")
                               + " did not complete: the database timed out or failed before it answered,"
                               + " so nothing is known to be missing and no migration is needed."
                               + " See the inner exception for the failed statement."
                               + " Check that the database is reachable and that nothing holds locks on the Quartz tables,"
                               + " or raise AdoJobStoreOptions.CommandTimeout (legacy key quartz.jobStore.commandTimeout)."
                               + " Setting SchemaProvisioning to None skips this check.";

                throw new SchedulerException(error, ex);
            }
            catch (Exception ex)
            {
                // Every answer named, in the order a reader wants them: upgrade a 3.x schema, have
                // Quartz create one, create it yourself, or say you have taken responsibility for it.
                // The migration comes first because upgrading from 3.x is what most readers of this
                // message are doing, and because the other two answers make their schema worse: one
                // creates the missing table and leaves the missing columns, the other drops what is
                // there. The typed option is spelled before the flat key because that is what a 4.x
                // application configures; the flat key still works and is what one migrating has.
                string error = "Database schema validation failed"
                               + (string.IsNullOrEmpty(TablePrefix) ? "." : $" under table prefix '{TablePrefix}'.")
                               + " " + UpgradeAdvice()
                               + " If this is a database with no Quartz schema at all, let Quartz create the objects"
                               + " it needs — UsePersistentStore(store => store.ProvisionSchema()), which sets"
                               + " AdoJobStoreOptions.SchemaProvisioning to CreateIfMissing — or create them yourself"
                               + " from " + FreshInstallAdvice()
                               + " Setting SchemaProvisioning to None turns this check off, which says the schema is"
                               + " your responsibility rather than that it is present."
                               + " The legacy flat key for the same setting is quartz.jobStore.schemaProvisioning.";

                throw new SchedulerException(error, ex);
            }
        }

        // Once, with everything the static rule reads settled: SQLite's forcing above, the delegate, the
        // isolation level, and — on SQL Server — the database's READ_COMMITTED_SNAPSHOT, asked once the schema
        // is known to be there (#4117).
        await ProbeReadCommittedSnapshot(cancellationToken).ConfigureAwait(false);
        LogLockFreeFiringRounds();

        // An observer never starts, so this is the one moment it can say that its scheduler name finds
        // nothing in a database that holds other names (#4582).
        if (ClusterObserver)
        {
            await WarnIfObservedNameIsAbsent(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>How many times the schema is created before the failure is reported as one.</summary>
    /// <remarks>
    /// More than one because a create that failed is usually a race, and a retry is not passive
    /// waiting: the script is guarded throughout, so re-running it skips whatever the other node
    /// finished and makes whatever it has not reached yet. Two nodes converge in a round or two, and
    /// ten of them are a few seconds of tolerance for a database that creates a table slowly.
    /// </remarks>
    private const int SchemaCreationAttempts = 10;

    private static readonly TimeSpan SchemaCreationRetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Creates whatever the schema is missing, and treats a failure as a lost race until the schema
    /// itself says otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Several nodes of a cluster start at once, and only one of them can be the node that creates a
    /// given object — the rest see whatever their database says about that, which every dialect spells
    /// differently and some spell the same way as a permission failure. Firebird does not even spell it
    /// consistently with itself: it serializes DDL through its own catalog and answers the loser with a
    /// primary-key violation on <c>RDB$RELATIONS</c> or with a deadlock, depending on timing. So the
    /// outcome is decided by asking the schema rather than by reading the exception.
    /// </para>
    /// <para>
    /// And asked more than once, because "the winner has finished" and "the winner is halfway through"
    /// look identical from here: the first thing the loser sees is a table it could not create, and the
    /// next thing is a table the winner has not created yet. Both are transient. Each attempt runs the
    /// whole guarded script again, so the two nodes are not waiting for each other so much as filling
    /// in each other's gaps, and they converge in a round or two.
    /// </para>
    /// <para>
    /// What it will not do is build on top of a schema 4.x did not create. Creating is not migrating:
    /// against a 3.x database the script would make the one table 3.x never had, leave the columns 3.x
    /// never had missing, and hand back a scheduler that starts, reports itself provisioned and then
    /// fails every acquisition for ever. The question "is this schema mine?" is answered by the
    /// columns rather than by the tables — a table 4.x created has every column 4.x needs, because a
    /// table arrives whole, so a table that is present and short of one was made by something else.
    /// The count of tables cannot answer it: a cluster whose winner died half-way through the script
    /// leaves exactly the same count as a 3.x database does, and that one is a schema this may and
    /// must finish.
    /// </para>
    /// <para>
    /// Under the same <c>ExecuteWithoutLock</c> as validation, which takes no lock on any dialect but
    /// SQLite. It cannot take one: <c>QRTZ_LOCKS</c> is one of the tables this is here to create.
    /// </para>
    /// </remarks>
    private async ValueTask CreateSchema(CancellationToken cancellationToken)
    {
        Exception? creationFailure = null;
        Exception? validationFailure = null;

        // Asked before anything is made, because the common case by far is that there is nothing to
        // make: a restart, or a node joining a cluster whose schema is already there. The script is
        // guarded throughout, so running it would be a no-op — but it would still be announced, and
        // "Created the schema objects missing" at every start of every node is not what happened.
        try
        {
            int existingObjectCount = await ExecuteWithoutLock<int>(
                conn => ValidateSchemaWithOptionalTables(conn, cancellationToken), cancellationToken).ConfigureAwait(false);
            Logger.SchemaAlreadyComplete(TablePrefix, existingObjectCount);
            return;
        }
        catch (Exception failure)
        {
            // Something is missing, or the schema cannot be read at all. Either way, make it — and if
            // making it fails, this is the failure that says why the schema was not usable to begin with.
            validationFailure = failure;
        }

        // Whose schema is this? A table that is here and short of a column 4.x needs was made by
        // something that is not 4.x — a 3.x deployment, in every case that matters — and creating the
        // tables it has not got would leave a scheduler that starts, says it is provisioned and fires
        // nothing. Asked once and not retried: a table arrives with its columns, so this answer does
        // not change while a peer finishes the script.
        List<string> foreignColumns = await MissingMigratedColumns(cancellationToken).ConfigureAwait(false);

        if (foreignColumns.Count > 0)
        {
            throw new SchedulerException(
                "The schema"
                + (string.IsNullOrEmpty(TablePrefix) ? "" : $" under table prefix '{TablePrefix}'")
                + " was not created by Quartz 4.x: it already holds tables Quartz uses, and"
                + $" {string.Join(", ", foreignColumns)} {(foreignColumns.Count == 1 ? "is" : "are")} not"
                + " there. Nothing was created — SchemaProvisioning.CreateIfMissing creates a schema and"
                + " never upgrades one, so making the tables this one is missing would leave a scheduler"
                + " that starts, reports itself provisioned and then fails every acquisition for ever."
                + " " + UpgradeAdvice()
                + " If this is not a Quartz schema at all, point the store at one that is — the table"
                + " prefix is AdoJobStoreOptions.TablePrefix.",
                validationFailure);
        }

        for (int attempt = 1; attempt <= SchemaCreationAttempts; attempt++)
        {
            try
            {
                await ExecuteWithoutLock<object?>(async conn =>
                {
                    await Delegate.CreateSchema(conn, cancellationToken).ConfigureAwait(false);
                    return null;
                }, cancellationToken).ConfigureAwait(false);

                Logger.SchemaCreated(TablePrefix);
                return;
            }
            catch (Exception failure)
            {
                creationFailure = failure;
            }

            try
            {
                await ExecuteWithoutLock<int>(conn => ValidateSchemaWithOptionalTables(conn, cancellationToken), cancellationToken).ConfigureAwait(false);
                Logger.SchemaCreatedByAnotherNode(TablePrefix, creationFailure);
                return;
            }
            catch (Exception failure)
            {
                validationFailure = failure;
            }

            if (attempt < SchemaCreationAttempts)
            {
                Logger.SchemaCreationRetrying(TablePrefix, attempt, SchemaCreationAttempts, creationFailure);
                await Task.Delay(SchemaCreationRetryDelay, timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new SchedulerException(
            $"Could not create the database schema in {SchemaCreationAttempts} attempts, and the schema is"
            + " not there to be used either."
            + " Either grant the account Quartz connects with permission to create tables and indexes,"
            + $" or run {FreshInstallAdvice()} by hand and drop back to SchemaProvisioning.Validate."
            + " Why the creation failed is this exception's inner exception; why the schema is still"
            + $" unusable is: {validationFailure?.Message}",
            creationFailure);
    }

    /// <summary>
    /// For each table and each column only an opt-in feature reads: the probe that asks whether it is
    /// there, beside the migration that makes it and the call that turns that feature on. A table's
    /// entry has no column.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written the way <see cref="MigratedColumnProbes" /> is, and for the same two reasons. The
    /// statement is a constant carrying the table-prefix placeholder, built once from
    /// <see cref="AdoConstants.OptionalTableNames" /> and <see cref="AdoConstants.OptionalColumnNames" />
    /// and substituted at the command site, so no command text here is composed from anything but
    /// constants. And <c>WHERE 1 = 0</c> because what is being asked is whether the name resolves, not
    /// what is under it.
    /// </para>
    /// <para>
    /// In release order, each migration's tables before its columns, so the first refusal names the
    /// oldest script the database is missing. A history table 4.2 created lacks 4.3's columns as well
    /// as 4.4's table, and a reader sent to 4.4 first would be refused for 4.3 on the next start.
    /// </para>
    /// </remarks>
    private static readonly (string Table, string? Column, string Migration, string Feature, string Probe)[] OptionalProbes =
    [
        .. AdoConstants.OptionalTableNames
            .Select(t =>
            (
                Table: t.Table,
                Column: (string?) null,
                Migration: t.Migration,
                Feature: t.Feature,
                Probe: $"SELECT 1 FROM {StdAdoConstants.TablePrefixSubst}{t.Table} WHERE 1 = 0"
            ))
            .Concat(AdoConstants.OptionalColumnNames.Select(c =>
            (
                Table: c.Table,
                Column: (string?) c.Column,
                Migration: c.Migration,
                Feature: c.Feature,
                Probe: $"SELECT {c.Column} FROM {StdAdoConstants.TablePrefixSubst}{c.Table} WHERE 1 = 0"
            )))
            .OrderBy(p => AdoConstants.MigrationVersion(p.Migration))
    ];

    /// <summary>
    /// The schema check, plus the tables and columns a feature that is off by default needs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IDriverDelegate.ValidateSchema" /> probes <see cref="AdoConstants.AllTableNames" />,
    /// which every scheduler reads whatever it is configured to do. The execution-history tables are
    /// not among them and must not be: a database created by 4.0 or 4.1, or later with the history
    /// off, has never had them, and probing for them unconditionally would turn an optional migration
    /// into a required one.
    /// </para>
    /// <para>
    /// Deliberately here rather than on the delegate, for the reason
    /// <see cref="MissingMigratedColumns" /> is: which optional features this store was configured
    /// with is the store's own knowledge, and the probe takes nothing a delegate has to supply beyond
    /// the connection and the statement.
    /// </para>
    /// </remarks>
    private async ValueTask<int> ValidateSchemaWithOptionalTables(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken)
    {
        int objectCount = await Delegate.ValidateSchema(conn, cancellationToken).ConfigureAwait(false);

        if (!ExecutionHistory)
        {
            return objectCount;
        }

        foreach ((string table, string? column, string migration, string feature, string probe) in OptionalProbes)
        {
            try
            {
                await ProbeOptional(conn, probe, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (column is null)
            {
                // A table that is missing is missing its later columns too, and so is every other table
                // the same migration creates, so every script that builds them up is named here at once
                // rather than one refusal per restart.
                string scripts = string.Join(", then ", AdoConstants.OptionalColumnNames
                    .Where(c => AdoConstants.OptionalTableNames.Any(t => t.Table == c.Table && t.Migration == migration))
                    .Select(c => c.Migration)
                    .Prepend(migration)
                    .Distinct()
                    .OrderBy(AdoConstants.MigrationVersion)
                    .Select(MigrationScriptName));

                throw new JobPersistenceException(
                    $"Unable to query table {TablePrefix}{table}, which {feature} reads and writes and which the"
                    + $" schema migrations {scripts} create."
                    + " Run them, or leave the execution history where it was — the migrations are"
                    + $" needed by nothing else. {ex.Message}", ex);
            }
            catch (Exception ex)
            {
                throw new JobPersistenceException(
                    $"Unable to query column {column} of table {TablePrefix}{table}, which {feature} writes and"
                    + $" which the schema migration {MigrationScriptName(migration)} adds."
                    + " Run that script, or leave the execution history where it was — the migration is"
                    + $" needed by nothing else. {ex.Message}", ex);
            }

            objectCount++;
        }

        return objectCount;
    }

    /// <summary>
    /// Runs one optional-schema probe on the unit of work's own connection, the way
    /// <see cref="MissingMigratedColumns" /> probes: the statement takes no parameters, so it needs
    /// nothing the delegate does to a command.
    /// </summary>
    private async ValueTask ProbeOptional(ConnectionAndTransactionHolder conn, string probe, CancellationToken cancellationToken)
    {
        using DbCommand cmd = conn.Connection.CreateCommand();
        conn.Attach(cmd);
        cmd.CommandText = AdoJobStoreUtil.ReplaceTablePrefixCached(probe, TablePrefix);

        if (CommandTimeout.HasValue)
        {
            cmd.CommandTimeout = (int) CommandTimeout.Value.TotalSeconds;
        }

        await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// For each column 4.x added to a table 3.x already had: a probe for the table, and a probe for
    /// the column. Written the way every statement in this store is written — a constant carrying the
    /// table-prefix placeholder, substituted once and remembered.
    /// </summary>
    /// <remarks>
    /// <c>WHERE 1 = 0</c> because what is being asked is whether the name resolves, not what is under
    /// it, and no engine plans a scan to answer that.
    /// </remarks>
    private static readonly (string Table, string Column, string TableProbe, string ColumnProbe)[] MigratedColumnProbes =
    [
        .. AdoConstants.MigratedColumnNames.Select(c =>
        (
            c.Table,
            c.Column,
            $"SELECT 1 FROM {StdAdoConstants.TablePrefixSubst}{c.Table} WHERE 1 = 0",
            $"SELECT {c.Column} FROM {StdAdoConstants.TablePrefixSubst}{c.Table} WHERE 1 = 0"
        ))
    ];

    /// <summary>
    /// Every migration whose columns are probed, once each, oldest folder first.
    /// </summary>
    private static readonly string[] MigrationTemplates =
        [.. AdoConstants.MigratedColumnNames.Select(c => c.Migration).Distinct().OrderBy(AdoConstants.MigrationVersion)];

    /// <summary>
    /// Which columns 4.x needs are missing from a table that is already there, as
    /// <c>TABLE.COLUMN</c> pairs. Empty for a database with no Quartz tables at all, and for one whose
    /// tables 4.x created.
    /// </summary>
    /// <remarks>
    /// A table that is not there is not an answer to this question — that is the ordinary state of a
    /// database waiting to be provisioned — so a table whose own probe says it is not there is skipped
    /// rather than counted. A probe the database did not answer says neither, and ends the question
    /// with that failure (<see cref="SaysNothingAboutTheSchema" />): read as "not there", a timeout on
    /// a column of a complete 4.x schema refused it as one 3.x made (#4609). Deliberately not on the
    /// delegate: a delegate that owns tables of its own validates them, and nothing about this
    /// decision improves for knowing about those. The statements take no parameters, so they need
    /// nothing the delegate does to a command beyond the connection this unit of work is on.
    /// </remarks>
    private async ValueTask<List<string>> MissingMigratedColumns(CancellationToken cancellationToken)
    {
        return await ExecuteWithoutLock(async conn =>
        {
            List<string> missing = [];

            foreach ((string table, string column, string tableProbe, string columnProbe) in MigratedColumnProbes)
            {
                if (!await Resolves(conn, tableProbe, $"{TablePrefix}{table}").ConfigureAwait(false))
                {
                    continue;
                }

                if (!await Resolves(conn, columnProbe, $"{TablePrefix}{table}.{column}").ConfigureAwait(false))
                {
                    missing.Add($"{TablePrefix}{table}.{column}");
                }
            }

            return missing;

            async Task<bool> Resolves(ConnectionAndTransactionHolder holder, string probe, string name)
            {
                try
                {
                    using DbCommand command = holder.Connection.CreateCommand();
                    holder.Attach(command);
                    command.CommandText = AdoJobStoreUtil.ReplaceTablePrefixCached(probe, TablePrefix);

                    if (CommandTimeout.HasValue)
                    {
                        command.CommandTimeout = (int) CommandTimeout.Value.TotalSeconds;
                    }

                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return true;
                }
                catch (Exception failure) when (SaysNothingAboutTheSchema(failure))
                {
                    // As a JobPersistenceException, so a transient failure is retried as any other
                    // store call's is; a timeout fails the start with itself.
                    throw new JobPersistenceException($"Unable to tell whether {name} exists: {failure.Message}", failure);
                }
                catch (Exception failure) when (!IsCallerCancellation(failure, cancellationToken))
                {
                    return false;
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a statement that asked whether a schema object exists failed without answering: the
    /// database timed out, dropped the connection or was too busy, rather than saying the name does
    /// not resolve.
    /// </summary>
    /// <remarks>
    /// The store's own verdict on a transient failure, the application's included, and SQL Server's
    /// command timeout besides, which that verdict leaves out because a write that timed out may have
    /// committed. A probe writes nothing.
    /// </remarks>
    private bool SaysNothingAboutTheSchema(Exception failure)
        => IsTransient(failure) || TransientErrorDetector.IsSqlServerCommandTimeout(failure);

    /// <summary>
    /// The sentence a database that came from 3.x needs, which is most of the databases that reach
    /// either failure above.
    /// </summary>
    /// <remarks>
    /// Built from the migration lists rather than written out, so a release that adds a migration adds
    /// it here too, in its place: the scripts are named oldest first, and a schema needs those in the
    /// folders after the release that created it.
    /// </remarks>
    private string UpgradeAdvice()
    {
        string advice = "If this schema was created by an earlier Quartz.NET, run the migrations it has not had —"
                        + " each script below from the folders after the release that created it, oldest first:"
                        + $" {string.Join(", then ", MigrationTemplates.Select(MigrationScriptName))} —"
                        + " because ProvisionSchema() creates missing tables and never adds a column to a table"
                        + " that exists.";

        if (ExecutionHistory)
        {
            // Named only when they are needed. They are the migrations nothing else asks for, so a
            // reader who never turned the history on must not be sent to run them.
            advice += " This store keeps its execution history in the database, so it also needs the history's"
                      + " own migrations from those folders, which no other configuration requires:"
                      + $" {string.Join(", then ", AdoConstants.OptionalMigrations.Select(MigrationScriptName))}.";
        }

        return advice;
    }

    /// <summary>
    /// Where a fresh install comes from, and the two things about those scripts that cost a reader a
    /// database if nobody says them.
    /// </summary>
    private string FreshInstallAdvice()
    {
        string advice = $"{SchemaScriptName()}, which is for fresh installs only: those scripts drop an"
                        + " existing schema.";

        if (Delegate is SqlServerDelegate)
        {
            advice += " It begins USE [enter_db_name_here];, so put your database name there first.";
        }

        return advice;
    }

    /// <summary>
    /// The fresh-install script for the database this store is talking to, named so that a reader who
    /// cannot grant DDL knows exactly which file to run.
    /// </summary>
    /// <remarks>
    /// Off the delegate rather than the provider, because the delegate is what the dialect was chosen
    /// as. A delegate outside this list is somebody else's, and Quartz does not know which file its
    /// database wants.
    /// </remarks>
    private string SchemaScriptName()
    {
        return Delegate switch
        {
            SqlServerDelegate => "database/tables/tables_sqlServer.sql",
            PostgreSQLDelegate => "database/tables/tables_postgres.sql",
            MySQLDelegate => "database/tables/tables_mysql_innodb.sql",
            OracleDelegate => "database/tables/tables_oracle.sql",
            SQLiteDelegate => "database/tables/tables_sqlite.sql",
            FirebirdDelegate => "database/tables/tables_firebird.sql",
            _ => "the script for your database under database/tables/",
        };
    }

    /// <summary>
    /// One migration's script for the database this store is talking to, chosen the same way and for
    /// the same reason as <see cref="SchemaScriptName" />.
    /// </summary>
    /// <remarks>
    /// Named in the two failures an out-of-date schema reaches, because nothing else Quartz says at
    /// run time points at <c>database/migrations/</c> at all — which is how a reader who met the
    /// validation failure without the migration guide ended up running the two things that make it
    /// worse.
    /// </remarks>
    /// <param name="migration">
    /// A file-name template from <see cref="AdoConstants.MigratedColumnNames" /> or the optional lists,
    /// whose one placeholder is the dialect token. The answer starts <c>database/migrations/</c>, so a
    /// caller names it as it is.
    /// </param>
    private string MigrationScriptName(string migration) => MigrationScriptName(Delegate, migration);

    /// <inheritdoc cref="MigrationScriptName(string)" />
    /// <param name="driverDelegate">The delegate whose dialect names the file.</param>
    /// <param name="migration">The file-name template, as <see cref="MigrationScriptName(string)" /> takes it.</param>
    internal static string MigrationScriptName(IDriverDelegate driverDelegate, string migration)
    {
        string dialect = driverDelegate switch
        {
            SqlServerDelegate => "sqlServer",
            PostgreSQLDelegate => "postgres",
            MySQLDelegate => "mysql_innodb",
            OracleDelegate => "oracle",
            SQLiteDelegate => "sqlite",
            FirebirdDelegate => "firebird",
            _ => "<the file for your database>",
        };

        return "database/migrations/" + string.Format(System.Globalization.CultureInfo.InvariantCulture, migration, dialect);
    }

    /// <seealso cref="IJobStore.SchedulerStarted(CancellationToken)" />
    public async ValueTask SchedulerStarted(
        CancellationToken cancellationToken = default)
    {
        // First, before anything else: an observer — an admin process's UseClusterObserver(), or a
        // dashboard's window — is a scheduler built over a database other processes run, and everything
        // below is a node's start-up. Recovery would put the cluster's ACQUIRED and BLOCKED triggers back
        // to WAITING and delete this scheduler name's fired-trigger rows — a live node's in-flight firing
        // among them, which can then run twice — and a clustered recipe would check in as a member and
        // could convict the nodes it is watching. The observer is in the repository like any other
        // scheduler, so the HTTP API, a hosted service, an application's own code or anything else
        // holding it can reach Start(); the store is the one place every path passes. Clustered or not:
        // a store that is not clustered recovers the same rows. Nothing has been created yet, so
        // QuartzScheduler.Start leaves the scheduler Created.
        if (ClusterObserver)
        {
            throw new Core.SchedulerStartRefusedException(
                $"The scheduler '{InstanceName}' is a cluster observer (UseClusterObserver(), or a dashboard's "
                + "store-attached window) of a database other processes run, so "
                + "it cannot be started here: starting it would run that cluster's start-up in this process, "
                + "recovering in-flight firings its nodes are running. It is started by the processes that run it; "
                + "this one only reads and writes its schedule. A hosted service over it needs AutoStart = false.");
        }

        // Recovery below competes for the same TRIGGER_ACCESS lock that a scheduling call made earlier
        // in this scope is still holding on the caller uncommitted transaction, and the caller cannot
        // commit while awaiting Start(). That deadlock has no diagnostic of its own, so refuse the call
        // instead of hanging. Nothing has been created yet, so the scheduler stays startable.
        if (AcceptEnlistedTransactions && AmbientConnection.Get(InstanceName) is not null)
        {
            throw new Core.SchedulerStartRefusedException(
                $"The scheduler '{InstanceName}' cannot be started from inside an enlistment scope: startup work waits for "
                + "locks the enlisted transaction holds until the application commits, which it cannot do while starting. "
                + "Start the scheduler outside the scope.");
        }

        // Everything below belongs to the scheduler, not to whoever called Start(). Suppressing here
        // keeps job recovery and the first cluster check-in off an enlisted connection, and - because
        // the misfire handler and cluster manager loops capture the execution context when they are
        // started - keeps those loops from ever seeing an enlistment either.
        using var suppression = AmbientConnection.Suppress();

        try
        {
            if (Clustered)
            {
                await StartClusterManager().ConfigureAwait(false);
            }
            else
            {
                await RecoverOnce(cancellationToken).ConfigureAwait(false);
            }

            StartDueTriggerBacklog();
            StartMisfireHandler();
            ThrowIfShutDownWhileStarting();
            schedulerRunning = true;
        }
        catch
        {
            // The scheduler runs this again on its next start (QuartzScheduler.Start), so nothing of this
            // attempt may be left running for that one to duplicate or orphan.
            await StopWhatTheStartStarted().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Fails a start-up that the store was shut down beside, once it has started its loops, so that the catch
    /// in <see cref="SchedulerStarted" /> stops them.
    /// </summary>
    /// <remarks>
    /// The scheduler waits for its store's start-up before it shuts the store down, but only within the
    /// shutdown's token. A start-up that returns past that wait, its recovery or first check-in having ignored
    /// or outlasted the cancellation, would otherwise leave a loop running over a closed store. The loops are assigned before this fence, and
    /// <see cref="Shutdown" /> reads them after its own, so one of the two always sees the other; a loop both
    /// stop is stopped once.
    /// </remarks>
    private void ThrowIfShutDownWhileStarting()
    {
        Interlocked.MemoryBarrier();
        if (shutdown)
        {
            throw new Core.SchedulerStartCancelledException(
                $"The scheduler '{InstanceName}' was shut down while its store was starting.",
                innerException: null,
                new CancellationToken(canceled: true));
        }
    }

    /// <summary>
    /// Whether the start-up recovery of a store that is not clustered has committed, so that a start that
    /// failed after it does not run it again.
    /// </summary>
    private bool recoveredAtStart;

    /// <summary>
    /// The start-up recovery of a store that is not clustered, once: the check for a clustered node under
    /// this name, then <see cref="RecoverJobs(CancellationToken)" />.
    /// </summary>
    /// <remarks>
    /// A start that failed later, at the misfire handler, has already recovered, in a transaction that
    /// committed, and this scheduler has fired nothing since: its loop starts only once the whole start has
    /// completed. The check guards that recovery, so it is passed over with it; a clustered node that starts
    /// under this name meanwhile is reported by the misfire handler once it runs, as event 3529. A failed
    /// recovery rolled back, and runs in full again.
    /// </remarks>
    private async ValueTask RecoverOnce(CancellationToken cancellationToken)
    {
        if (recoveredAtStart)
        {
            return;
        }

        // Before recovery, which would reset a live clustered node's acquired triggers and delete its
        // in-flight firings: a store that is not clustered writes no check-in row, so a row advancing
        // under this name is a clustered node's (#4582). Refused, the scheduler stays startable.
        await RefuseStartBesideClusteredNode(cancellationToken).ConfigureAwait(false);

        try
        {
            await RecoverJobs(cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException se)
        {
            Logger.JobRecoveryFailed(se.Message, se);
            Throw.SchedulerConfigException("Failure occurred during job recovery.", se);
        }

        recoveredAtStart = true;
    }

    /// <summary>
    /// Creates the check-in loop of a clustered store, and runs its first check-in.
    /// </summary>
    /// <remarks>
    /// Internal and virtual so that a test can fail a start once the loop has started, a failure no
    /// database fault reaches: the first check-in reports its own failures and goes on.
    /// </remarks>
    internal virtual async ValueTask StartClusterManager()
    {
        clusterManager = new ClusterManager(this, LoggerFactory.CreateLogger<ClusterManager>());
        await clusterManager.Initialize().ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the misfire handler and starts its loop.
    /// </summary>
    /// <remarks>Internal and virtual for the same reason as <see cref="StartClusterManager" />.</remarks>
    internal virtual void StartMisfireHandler()
    {
        misfireHandler = new MisfireHandler(this, LoggerFactory.CreateLogger<MisfireHandler>());
        misfireHandler.Initialize();
    }

    /// <summary>The misfire handler a start created and nothing has stopped, if any.</summary>
    internal MisfireHandler? RunningMisfireHandler => misfireHandler;

    /// <summary>The cluster manager a start created and nothing has stopped, if any.</summary>
    internal ClusterManager? RunningClusterManager => clusterManager;

    /// <summary>
    /// Stops what a <see cref="SchedulerStarted" /> that threw had started, so that the next one starts from
    /// nothing: the misfire handler, the due-trigger backlog and the cluster manager, each whether it started
    /// in full or part-way.
    /// </summary>
    /// <remarks>
    /// A node that checked in leaves the cluster, as a shutdown does, so that its peers do not count a node
    /// that is not running and later recover it as failed. The next start's check-in is then a first
    /// check-in again, as a node joining makes. One whose check-in may still be writing keeps its row, as a
    /// shutdown does, and checks in as the node it was.
    /// </remarks>
    private async ValueTask StopWhatTheStartStarted()
    {
        if (misfireHandler is { } handler)
        {
            misfireHandler = null;
            await handler.Shutdown().ConfigureAwait(false);
        }

        if (dueTriggerBacklog is { } backlog)
        {
            dueTriggerBacklog = null;
            Meters.UnregisterDueTriggers(backlog);
        }

        if (clusterManager is not { } manager)
        {
            return;
        }

        clusterManager = null;
        await manager.Shutdown().ConfigureAwait(false);

        // A store shut down beside its start-up leaves the cluster in its own shutdown, which has closed the
        // connections leaving needs.
        if (shutdown)
        {
            return;
        }

        bool checkInsEnded = manager.CheckInsEnded;
        await LeaveCluster(checkInsEnded, CancellationToken.None).ConfigureAwait(false);
        if (checkInsEnded)
        {
            firstCheckIn = true;
        }
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has been paused.
    /// </summary>
    public ValueTask SchedulerPaused(CancellationToken cancellationToken = default)
    {
        schedulerRunning = false;
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has resumed after being paused.
    /// </summary>
    public ValueTask SchedulerResumed(CancellationToken cancellationToken = default)
    {
        schedulerRunning = true;
        return default;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// it should free up all of it's resources because the scheduler is
    /// shutting down.
    /// </summary>
    public virtual async ValueTask Shutdown(CancellationToken cancellationToken = default)
    {
        shutdown = true;

        // Pairs with the fence in ThrowIfShutDownWhileStarting: a start-up running beside this either finds the
        // flag, or left its loops where the reads below find them.
        Interlocked.MemoryBarrier();

        // Ends a start that is still waiting to see whether a clustered node checks in (#4582).
        await CancelStartWaits().ConfigureAwait(false);

        if (misfireHandler is not null)
        {
            await misfireHandler.Shutdown().ConfigureAwait(false);
        }

        if (dueTriggerBacklog is not null)
        {
            Meters.UnregisterDueTriggers(dueTriggerBacklog);
        }

        bool checkInsEnded = true;
        if (clusterManager is not null)
        {
            await clusterManager.Shutdown().ConfigureAwait(false);
            checkInsEnded = clusterManager.CheckInsEnded;
        }

        // After the check-in loop, the row's other writer, and while the provider is still open.
        await LeaveCluster(checkInsEnded, cancellationToken).ConfigureAwait(false);

        try
        {
            DbProvider.Shutdown();
        }
        catch (Exception sqle)
        {
            Logger.DatabaseShutdownFailed(sqle);
        }

        // Last, after the store's own work: a handler is entitled to assume the store has stopped
        // asking for locks by the time it is told to close, and whatever it opened - a Redis
        // multiplexer, a semaphore - outlives the scheduler until it is. A handler that throws on the
        // way down is logged rather than allowed to abandon the rest of the shutdown, which is the
        // same treatment the provider above gets.
        await ShutdownLockHandler(cancellationToken).ConfigureAwait(false);

        // Last, after CancelStartWaits above: a start that comes now is told the store has shut down.
        DisposeStartWaitCancellation();
    }

    /// <summary>
    /// Tells the lock handler to release what it opened, and reports rather than propagates a failure.
    /// </summary>
    /// <remarks>
    /// The handler is null only for a store that was never initialized, which a host that failed
    /// during startup can still shut down.
    /// </remarks>
    private async ValueTask ShutdownLockHandler(CancellationToken cancellationToken)
    {
        if (LockHandler is null)
        {
            return;
        }

        try
        {
            await LockHandler.Shutdown(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Logger.LockHandlerShutdownFailed(LockHandler.GetType().Name, e);
        }
    }

    /// <summary>
    /// Indicates whether this job store supports persistence.
    /// </summary>
    public bool SupportsPersistence => true;

    /// <inheritdoc />
    /// <remarks>
    /// <see langword="true" />: <see cref="AddTrigger(IOperableTrigger, AddTriggerOptions, CancellationToken)" />
    /// and <see cref="ScheduleJobs" /> insert a trigger asked to be stored paused with the paused state,
    /// and write its record in the same transaction.
    /// </remarks>
    public bool SupportsStoringPaused => true;
}
