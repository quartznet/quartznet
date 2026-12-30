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

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.AdoJobStore.Common;
using Quartz.Impl.Matchers;
using Quartz.Impl.Triggers;
using Quartz.Logging;
using Quartz.Spi;
using Quartz.Util;

// aliased to keep System.Data.IsolationLevel unambiguous in this file
using Transaction = System.Transactions.Transaction;
using TransactionStatus = System.Transactions.TransactionStatus;
using TransactionScope = System.Transactions.TransactionScope;
using TransactionScopeOption = System.Transactions.TransactionScopeOption;
using TransactionScopeAsyncFlowOption = System.Transactions.TransactionScopeAsyncFlowOption;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// Contains base functionality for ADO.NET-based JobStore implementations.
/// </summary>
/// <author><a href="mailto:jeff@binaryfeed.org">Jeffrey Wescott</a></author>
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
public abstract class JobStoreSupport : AdoConstants, IJobStore, INextVersionJobStore
{
    protected internal const string LockTriggerAccess = "TRIGGER_ACCESS";
    protected internal const string LockStateAccess = "STATE_ACCESS";

    private string tablePrefix = DefaultTablePrefix;
    private bool useProperties;
    protected Type delegateType;
    protected readonly Dictionary<string, ICalendar?> calendarCache = new Dictionary<string, ICalendar?>();
    private IDriverDelegate driverDelegate = null!;
    private INextVersionDelegate? nextVersionDelegate;
    private TimeSpan misfireThreshold = TimeSpan.FromMinutes(1); // one minute
    private TimeSpan? misfirehandlerFrequence;
    private TimeSpan clusterCheckinInterval;
    private TimeSpan dbRetryInterval;
    private TimeSpan transientRetryInterval;
    private TimeSpan commandTimeout;
    private int retryableActionErrorLogThreshold;

    private ClusterManager? clusterManager;
    private MisfireHandler? misfireHandler;
    private ITypeLoadHelper typeLoadHelper = null!;
    private ISchedulerSignaler schedSignaler = null!;
    private volatile bool schedulerRunning;
    private volatile bool shutdown;
    private readonly FireFailureLedger fireFailures = new();

#if DIAGNOSTICS_SOURCE
    private readonly JobStoreDiagnosticsWriter jobStoreDiagnostics = new();
#endif

    /// <summary>
    /// Initializes a new instance of the <see cref="JobStoreSupport"/> class.
    /// </summary>
    protected JobStoreSupport()
    {
        RetryableActionErrorLogThreshold = 4;
        DoubleCheckLockMisfireHandler = true;
        ClusterCheckinInterval = TimeSpan.FromMilliseconds(7500);
        ClusterCheckinMisfireThreshold = TimeSpan.FromMilliseconds(7500);
        MaxMisfiresToHandleAtATime = 20;
        DbRetryInterval = TimeSpan.FromSeconds(15);
        MaxTransientRetries = 3;
        TransientRetryInterval = TimeSpan.FromSeconds(1);
        Log = LogProvider.GetLogger(GetType());
        delegateType = typeof (StdAdoDelegate);
        ConnectionManager = DBConnectionManager.Instance;
    }

    /// <summary>
    /// Get or set the datasource name.
    /// </summary>
    public string DataSource { get; set; } = "";

    /// <summary>
    /// Get or set the database connection manager.
    /// </summary>
    public IDbConnectionManager ConnectionManager { get; set; }

    /// <summary>
    /// Gets the log.
    /// </summary>
    /// <value>The log.</value>
    internal ILog Log { get; }

    /// <summary>
    /// Get or sets the prefix that should be pre-pended to all table names.
    /// </summary>
    public string TablePrefix
    {
        get => tablePrefix;
        set
        {
            if (value == null)
            {
                value = "";
            }

            tablePrefix = value;
        }
    }

    /// <summary>
    /// Set whether string-only properties will be handled in JobDataMaps.
    /// </summary>
    public string UseProperties
    {
        set
        {
            if (value == null)
            {
                value = "false";
            }

            useProperties = bool.Parse(value);
        }
    }

    /// <summary>
    /// Get or set the instance Id of the Scheduler (must be unique within a cluster).
    /// </summary>
    public virtual string InstanceId { get; set; } = "";

    /// <summary>
    /// Get or set the instance Id of the Scheduler (must be unique within this server instance).
    /// </summary>
    public virtual string InstanceName { get; set; } = "";

    public int ThreadPoolSize
    {
        set { }
    }

    /// <summary>
    /// Gets or sets how often an action the store repeats until it succeeds is reported as an error while it
    /// keeps failing: the first failure, and then every n-th, where n is this value. A value below 1 counts
    /// as 1, which reports every failure.
    /// </summary>
    public int RetryableActionErrorLogThreshold
    {
        get => retryableActionErrorLogThreshold;
        // The loops that count failures divide by it, so zero would end the check-in loop, the misfire loop
        // or a completion's retries at the first failure.
        set => retryableActionErrorLogThreshold = Math.Max(1, value);
    }

    public IObjectSerializer? ObjectSerializer { get; set; }

    public virtual long EstimatedTimeToReleaseAndAcquireTrigger { get; } = 70;

    /// <summary>
    /// Get or set whether this instance is part of a cluster.
    /// </summary>
    public bool Clustered { get; set; }

    /// <summary>
    /// Get or set the frequency at which this instance "checks-in"
    /// with the other instances of the cluster. -- Affects the rate of
    /// detecting failed instances.
    /// </summary>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan ClusterCheckinInterval
    {
        get => clusterCheckinInterval;
        set
        {
            TimerLimits.EnsureWaitable(value, nameof(ClusterCheckinInterval),
                "The cluster manager sleeps for it between check-ins.");
            clusterCheckinInterval = value;
        }
    }

    /// <summary>
    /// The time span by which a check-in must have missed its
    /// next-fire-time, in order for it to be considered "misfired" and thus
    /// other scheduler instances in a cluster can consider a "misfired" scheduler
    /// instance as failed or dead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is also the window this instance's own check-in loop retries a failed check-in inside: a
    /// check-in that fails is attempted again with half of what is left of the interval plus this
    /// threshold, never later than <see cref="DbRetryInterval" />, so a database blip shorter than the
    /// threshold does not get the instance written off. Only once the window has closed does the loop
    /// back off <see cref="DbRetryInterval" /> between attempts.
    /// </para>
    /// <para>
    /// Raise it past the environment's worst <em>pause</em> — a garbage collection, a virtual machine
    /// migration, a database failover — rather than its worst clock error: a genuinely dead instance's
    /// work waits interval plus threshold to be taken over, and a live instance that misses that window
    /// is recovered while it is still working.
    /// </para>
    /// </remarks>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan ClusterCheckinMisfireThreshold { get; set; }

    /// <summary>
    /// Get or set the maximum number of misfired triggers that the misfire handling
    /// thread will try to recover at one time (within one transaction).  The
    /// default is 20.
    /// </summary>
    public int MaxMisfiresToHandleAtATime { get; set; }

    /// <summary>
    /// Gets or sets the database retry interval.
    /// </summary>
    /// <value>The db retry interval.</value>
    /// <remarks>
    /// The back-off after a failure that was not transient — a database that is down rather than busy.
    /// The misfire handler sleeps for it between failing passes. The cluster check-in loop does so only
    /// once a failed check-in has spent the window its peers give it (<see cref="ClusterCheckinInterval" />
    /// plus <see cref="ClusterCheckinMisfireThreshold" />); inside that window it retries sooner, and this
    /// value caps how long it may wait between those retries.
    /// </remarks>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan DbRetryInterval
    {
        get => dbRetryInterval;
        set
        {
            TimerLimits.EnsureWaitable(value, nameof(DbRetryInterval),
                "The store waits it out after a database failure, the misfire handler sleeps for it while "
                + "its last pass is failing, and the cluster manager does once a failing check-in has spent "
                + "its window.");
            dbRetryInterval = value;
        }
    }

    /// <summary>
    /// Gets or sets how long a statement the job store issues may run before the provider cancels it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Defaults to <see cref="TimeSpan.Zero" />, which leaves each statement with whatever default the
    /// ADO.NET provider gives a new command - 30 seconds for most of them. Configured as
    /// <c>quartz.jobStore.commandTimeout</c>, in milliseconds.
    /// </para>
    /// <para>
    /// This covers every statement the store issues, including the ones the lock handler takes its row
    /// lock with, which is where a timeout matters most: a node blocked on the lock row behind a peer
    /// that stopped without releasing it - or behind a session whose client is gone, which the database
    /// has not yet cleaned up - waits there with the whole scheduling loop stalled, and nothing else
    /// ends that wait. Once a statement does fail, the store retries it after
    /// <see cref="DbRetryInterval" /> and recovers by itself.
    /// </para>
    /// <para>
    /// <see cref="System.Data.IDbCommand.CommandTimeout" /> counts whole seconds, so a value is rounded
    /// <em>up</em> to the next second - a configured 1500ms is applied as 2 seconds. Rounding up rather
    /// than down keeps a sub-second value from becoming zero, which every provider reads as "wait
    /// forever".
    /// </para>
    /// </remarks>
    /// <value>The command timeout, or <see cref="TimeSpan.Zero" /> for the provider's own default.</value>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan CommandTimeout
    {
        get => commandTimeout;
        set
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(CommandTimeout), value,
                    $"{nameof(CommandTimeout)} cannot be negative. Leave it at TimeSpan.Zero to keep the provider's own default.");
            }

            if (value.TotalSeconds > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(CommandTimeout), value,
                    $"{nameof(CommandTimeout)} must be at most {int.MaxValue} seconds, which is the longest wait ADO.NET's whole-second command timeout can express.");
            }

            commandTimeout = value;
        }
    }

    /// <summary>
    /// What <see cref="CommandTimeout" /> means to the parts that apply it: the configured duration, or
    /// <see langword="null" /> when it is unset and the provider's own default stands.
    /// </summary>
    private TimeSpan? ConfiguredCommandTimeout => commandTimeout == TimeSpan.Zero ? null : commandTimeout;

    /// <summary>
    /// Gets or sets the maximum number of retries for transient database exceptions
    /// (such as deadlocks) before giving up and propagating the exception.
    /// </summary>
    /// <remarks>
    /// Defaults to 3. A value of 0 disables transient retries. Each retry is
    /// delayed by <see cref="TransientRetryInterval"/>.
    /// </remarks>
    public int MaxTransientRetries { get; set; }

    /// <summary>
    /// Gets or sets the delay between automatic retries for transient database
    /// exceptions (such as deadlocks).
    /// </summary>
    /// <remarks>
    /// Defaults to 1 second. This is intentionally shorter than <see cref="DbRetryInterval"/>
    /// because transient errors like deadlocks resolve quickly and the retry should be
    /// near-immediate. Set to <see cref="TimeSpan.Zero"/> for no delay between retries.
    /// </remarks>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public TimeSpan TransientRetryInterval
    {
        get => transientRetryInterval;
        set
        {
            TimerLimits.EnsureWaitable(value, nameof(TransientRetryInterval),
                "It is waited out between the retries of a transiently failed statement.");
            transientRetryInterval = value;
        }
    }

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
    /// it. A misfire whose <see cref="ICalendar" />, or a trigger type of your own, throws counts as a
    /// failed fire too. After this many failures in a row the trigger is stored <c>ERROR</c> and an error
    /// is logged. <see cref="IScheduler.ResetTriggerFromErrorState" /> brings it back once the cause is
    /// fixed.
    /// </para>
    /// <para>
    /// Only such failures count. A transient one is retried, a failure of the whole batch fails every
    /// trigger in it alike, and a database that is down fails acquisition before any fire — none of those
    /// is counted, so an outage parks nothing. A fire that commits, on this node or another, starts the
    /// count again. The count is each node's own, so in a cluster a trigger may fail this many times on
    /// every node before one of them stores it <c>ERROR</c>. Set through
    /// <c>quartz.jobStore.maxConsecutiveFireFailures</c>.
    /// </para>
    /// </remarks>
    public int MaxConsecutiveFireFailures { get; set; } = 5;

    /// <summary>
    /// Get or set whether this instance should use database-based thread
    /// synchronization.
    /// </summary>
    public bool UseDBLocks { get; set; }

    /// <summary>
    /// Get or set whether this instance should take part in a transaction the application already
    /// owns, rather than always managing an ADO.NET transaction of its own. Defaults to
    /// <see langword="false" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When enabled, the job store uses the connection the application enlisted with
    /// <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" /> or
    /// <see cref="SchedulerEnlistmentExtensions.EnlistConnection" /> for operations on that
    /// asynchronous flow. The application owns the commit, so the job store neither commits nor
    /// rolls back, and scheduling either happens together with the rest of the application's work or
    /// not at all.
    /// </para>
    /// <para>
    /// Taking part always means handing over a connection. Operations with nothing enlisted keep
    /// using a connection of the job store's own, and that connection is deliberately kept out of any
    /// ambient <see cref="System.Transactions.Transaction" />: joining a scope whose outcome the job
    /// store does not control would also put a second connection in that transaction, which needs a
    /// distributed transaction and is not available on every provider.
    /// </para>
    /// <para>
    /// Because locks taken during an application-owned transaction are only released when that
    /// transaction completes, enabling this switches locking to database locks
    /// (<see cref="UseDBLocks" />) unless an explicit lock handler was configured.
    /// </para>
    /// </remarks>
    public bool AcceptEnlistedTransactions { get; set; }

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
    public virtual bool LockOnInsert { get; set; } = true;

    /// <summary>
    /// The time span by which a trigger must have missed its
    /// next-fire-time, in order for it to be considered "misfired" and thus
    /// have its misfire instruction applied.
    /// </summary>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public virtual TimeSpan MisfireThreshold
    {
        get => misfireThreshold;
        set
        {
            if (value.TotalMilliseconds < 1)
            {
                throw new ArgumentException("MisfireThreshold must be larger than 0");
            }
            misfireThreshold = value;
        }
    }

    /// <summary>
    /// How often should the misfire handler check for misfires. Defaults to
    /// <see cref="MisfireThreshold"/>.
    /// </summary>
    [TimeSpanParseRule(TimeSpanParseRule.Milliseconds)]
    public virtual TimeSpan MisfireHandlerFrequency
    {
        get { return misfirehandlerFrequence.GetValueOrDefault(MisfireThreshold); }
        set
        {
            if (value.TotalMilliseconds < 1)
            {
                throw new ArgumentException("MisfireHandlerFrequency must be larger than 0");
            }

            TimerLimits.EnsureWaitable(value, nameof(MisfireHandlerFrequency),
                "The misfire handler sleeps for it between passes, and a delay longer than this is "
                + "refused by the timer rather than by the store — which is why an unbounded value used "
                + "to be reported out of Shutdown.");

            misfirehandlerFrequence = value;
        }
    }

    /// <summary>
    /// Don't call set autocommit(false) on connections obtained from the
    /// DataSource. This can be helpful in a few situations, such as if you
    /// have a driver that complains if it is called when it is already off.
    /// </summary>
    public virtual bool DontSetAutoCommitFalse { get; set; }

    /// <summary>
    /// Set the transaction isolation level of DB connections to sequential.
    /// </summary>
    public virtual bool TxIsolationLevelSerializable { get; set; }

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
    public bool AcquireTriggersWithinLock { get; set; }

    /// <summary>
    /// When true, all operations (including reads) acquire a lock before
    /// accessing the database. Required for SQLite to prevent concurrent
    /// serializable transactions from causing "database is locked" errors.
    /// </summary>
    internal bool LockAllOperations { get; set; }

    /// <summary>
    /// Get or set the ADO.NET driver delegate class name.
    /// </summary>
    public virtual string DriverDelegateType { get; set; } = null!;

    /// <summary>
    /// The driver delegate's initialization string.
    /// </summary>
    public string? DriverDelegateInitString { get; set; }

    /// <summary>
    /// set the SQL statement to use to select and lock a row in the "locks"
    /// table.
    /// </summary>
    /// <seealso cref="StdRowLockSemaphore" />
    public virtual string? SelectWithLockSQL { get; set; }

    protected virtual ITypeLoadHelper TypeLoadHelper => typeLoadHelper;

    /// <summary>
    /// Get whether the threads spawned by this JobStore should be
    /// marked as daemon.  Possible threads include the <see cref="MisfireHandler" />
    /// and the <see cref="ClusterManager"/>.
    /// </summary>
    /// <returns></returns>
    public bool MakeThreadsDaemons { get; set; }

    /// <summary>
    /// Get whether to check to see if there are Triggers that have misfired
    /// before actually acquiring the lock to recover them.  This should be
    /// set to false if the majority of the time, there are misfired
    /// Triggers.
    /// </summary>
    /// <returns></returns>
    public bool DoubleCheckLockMisfireHandler { get; set; }

    /// <summary>
    /// Whether to perform a schema check on scheduler startup and try to determine if correct tables are in place.
    /// Defaults to true.
    /// </summary>
    public bool PerformSchemaValidation { get; set; } = true;

    public virtual TimeSpan GetAcquireRetryDelay(int failureCount) => DbRetryInterval;

    protected DbMetadata DbMetadata => ConnectionManager.GetDbMetadata(DataSource);

    protected abstract ConnectionAndTransactionHolder GetNonManagedTXConnection();

    /// <summary>
    /// Returns the connection the application enlisted for this scheduler on the current
    /// asynchronous flow, or <see langword="null" /> when ambient transactions are disabled or
    /// nothing is enlisted. The returned holder does not own the connection or the transaction.
    /// </summary>
    private protected ConnectionAndTransactionHolder? GetEnlistedConnection()
    {
        if (!AcceptEnlistedTransactions)
        {
            return null;
        }

        EnlistedConnection? enlisted = AmbientConnection.Get(InstanceName);
        if (enlisted == null)
        {
            return null;
        }

        // The enlisted transaction may have finished while its scope was still open - the application
        // committed or rolled back, or its TransactionScope ended. Carrying on would run this
        // operation in autocommit, where a half-finished write can no longer be rolled back, so refuse
        // rather than quietly drop the transactional guarantee the caller asked for. A transaction the
        // application or the driver has disposed is one of those too.
        if (enlisted.Transaction != null && enlisted.Transaction.ConnectionUnlessDisposed() == null)
        {
            throw new JobPersistenceException(
                $"The transaction enlisted for scheduler '{InstanceName}' has already been committed, rolled back or disposed, "
                + "so this operation would run with no transaction at all. Dispose the enlistment scope once the "
                + "transaction completes, and enlist a new one for any further scheduling.");
        }

        // Compared with == rather than by reference: a dependent clone is a different object standing
        // for the same transaction, and refusing those would break legitimate fan-out.
        if (enlisted.Ambient != null && enlisted.Ambient != Transaction.Current)
        {
            throw new JobPersistenceException(
                $"The transaction the connection enlisted for scheduler '{InstanceName}' belongs to is no longer the "
                + "current one, so this operation would run with no transaction at all. Keep the enlistment scope inside "
                + "the transaction scope it was created in, and dispose it before that scope ends.");
        }

        if (!enlisted.TryClaim())
        {
            throw new JobPersistenceException(
                $"The connection enlisted for scheduler '{InstanceName}' is already serving another job store operation. "
                + "An enlisted connection carries a single transaction and cannot be used concurrently, so scheduler calls "
                + "made inside an enlistment scope must be awaited one at a time.");
        }

        try
        {
            if (enlisted.Connection.State == ConnectionState.Closed)
            {
                enlisted.Connection.Open();
            }
        }
        catch (Exception e)
        {
            enlisted.Release();
            throw new JobPersistenceException($"Failed to open the connection enlisted for scheduler '{InstanceName}': {e}", e);
        }

        return new ConnectionAndTransactionHolder(enlisted.Connection, enlisted.Transaction, ownsResources: false, borrowedFrom: enlisted);
    }

    /// <summary>
    /// Whether the current operation runs inside a transaction the application owns. That is the
    /// case only when the application enlisted a connection: a connection the job store opens for
    /// itself deliberately stays outside whatever the caller has in flight.
    /// </summary>
    private bool InApplicationOwnedTransaction =>
        AcceptEnlistedTransactions && AmbientConnection.Get(InstanceName) != null;

    /// <summary>
    /// Whether the current operation is serialized by the application's transaction instead of by
    /// <see cref="LockHandler" />, which is so for a transaction enlisted on SQLite.
    /// </summary>
    /// <remarks>
    /// <see cref="SQLiteSemaphore" /> has a store's operation wait before it opens a transaction. The
    /// application's is open already, and has SQLite's write lock as a rule: waiting for the semaphore in it
    /// is waiting for an operation that itself waits for that transaction, until the command timeout fails
    /// one of them. That lock keeps every other writer out until the application completes its transaction. It
    /// does not wait for an operation of <see cref="JobStoreCMT" /> that is halfway: outside an ambient
    /// transaction those commit statement by statement, and the application's can run between two of them.
    /// </remarks>
    private protected bool LocksWithApplicationTransaction =>
        InApplicationOwnedTransaction && Delegate is SQLiteDelegate;

    /// <summary>
    /// Takes the lock for an operation that may run in the application's transaction.
    /// </summary>
    /// <returns>Whether this caller is the one that has to release the lock.</returns>
    private protected async Task<bool> ObtainLock(
        Guid requestorId,
        ConnectionAndTransactionHolder? conn,
        string lockName,
        CancellationToken cancellationToken)
    {
        if (conn != null && LocksWithApplicationTransaction)
        {
            await ((SQLiteDelegate) Delegate).TakeWriteLock(conn, cancellationToken).ConfigureAwait(false);
            return false;
        }

        return await LockHandler.ObtainLock(requestorId, conn, lockName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a connection that belongs to the job store.
    /// </summary>
    /// <remarks>
    /// While <see cref="AcceptEnlistedTransactions" /> is on, such a connection is kept out of any ambient
    /// <see cref="System.Transactions.Transaction" />. The application takes part by enlisting a
    /// connection, not by the job store quietly joining a scope whose outcome it does not control;
    /// letting it enlist would also put a second connection in that transaction, which needs a
    /// distributed transaction and is not available on every provider.
    /// </remarks>
    private DbConnection OpenOwnConnection()
    {
        using TransactionScope? ambientSuppression = AcceptEnlistedTransactions && Transaction.Current != null
            ? new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled)
            : null;

        DbConnection conn = ConnectionManager.GetConnection(DataSource);
        conn.Open();
        return conn;
    }

    /// <summary>
    /// Gets the connection and starts a new transaction.
    /// </summary>
    /// <returns></returns>
    protected virtual ConnectionAndTransactionHolder GetConnection()
    {
        ConnectionAndTransactionHolder? enlisted = GetEnlistedConnection();
        if (enlisted != null)
        {
            return enlisted;
        }

        DbConnection conn;
        DbTransaction tx;
        try
        {
            conn = OpenOwnConnection();
        }
        catch (Exception e)
        {
            throw new JobPersistenceException($"Failed to obtain DB connection from data source '{DataSource}': {e}", e);
        }
        if (conn == null)
        {
            throw new JobPersistenceException($"Could not get connection from DataSource '{DataSource}'");
        }

        try
        {
            if (TxIsolationLevelSerializable)
            {
                tx = conn.BeginTransaction(IsolationLevel.Serializable);
            }
            else
            {
                // default
                tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            }
        }
        catch (Exception e)
        {
            conn.Close();
            throw new JobPersistenceException("Failure setting up connection.", e);
        }

        return new ConnectionAndTransactionHolder(conn, tx);
    }

    protected virtual DateTimeOffset MisfireTime
    {
        get
        {
            DateTimeOffset misfireTime = SystemTime.UtcNow();
            if (MisfireThreshold > TimeSpan.Zero)
            {
                misfireTime = misfireTime.AddMilliseconds(-1*MisfireThreshold.TotalMilliseconds);
            }

            return misfireTime;
        }
    }

    /// <summary>
    /// Gets the threshold for considering a fired trigger record in ACQUIRED state as stale.
    /// Uses 2x <see cref="MisfireThreshold"/> with a floor of 2 minutes, which is
    /// generous enough to never interfere with normal acquisition (which takes at
    /// most idleWaitTime ~30s plus processing time).
    /// </summary>
    protected virtual TimeSpan StaleAcquiredTriggerThreshold
    {
        get
        {
            TimeSpan threshold = MisfireThreshold + MisfireThreshold;
            return threshold < TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : threshold;
        }
    }

    protected virtual string GetFiredTriggerRecordId()
    {
        Interlocked.Increment(ref ftrCtr);
        return InstanceId + ftrCtr;
    }

    /// <summary>
    /// Get the driver delegate for DB operations.
    /// </summary>
    protected virtual IDriverDelegate Delegate
    {
        get
        {
            lock (this)
            {
                if (driverDelegate == null)
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(DriverDelegateType))
                        {
                            delegateType = TypeLoadHelper.LoadType(DriverDelegateType)!;
                        }

                        IDbProvider dbProvider = ConnectionManager.GetDbProvider(DataSource);
                        var args = new DelegateInitializationArgs();
                        args.UseProperties = CanUseProperties;
                        args.TablePrefix = tablePrefix;
                        args.InstanceName = InstanceName;
                        args.InstanceId = InstanceId;
                        args.DbProvider = dbProvider;
                        args.TypeLoadHelper = typeLoadHelper;
                        args.ObjectSerializer = ObjectSerializer;
                        args.InitString = DriverDelegateInitString;
                        args.CommandTimeout = ConfiguredCommandTimeout;

                        var ctor = delegateType.GetConstructor(Type.EmptyTypes);
                        if (ctor == null)
                        {
                            throw new InvalidConfigurationException("Configured delegate does not have public constructor that takes no arguments");
                        }

                        driverDelegate = (IDriverDelegate) ctor.Invoke(null);
                        driverDelegate.Initialize(args);
                    }
                    catch (Exception e)
                    {
                        throw new NoSuchDelegateException("Couldn't instantiate delegate: " + e.Message, e);
                    }
                }

                return driverDelegate;
            }
        }
    }

    private IDbProvider DbProvider => ConnectionManager.GetDbProvider(DataSource);

    /// <summary>
    /// The connection type this store's configured provider produces, or <see langword="null" /> when
    /// the provider does not report one.
    /// </summary>
    internal Type? ConnectionType
    {
        get
        {
            try
            {
                return DbProvider.Metadata.ConnectionType;
            }
            catch (Exception)
            {
                // No data source configured yet; nothing to check against.
                return null;
            }
        }
    }

    protected internal virtual ISemaphore LockHandler { get; set; } = null!;

    /// <summary>
    /// Get whether String-only properties will be handled in JobDataMaps.
    /// </summary>
    public virtual bool CanUseProperties => useProperties;

    /// <summary>
    /// Called by the QuartzScheduler before the <see cref="IJobStore" /> is
    /// used, in order to give it a chance to Initialize.
    /// </summary>
    public virtual async Task Initialize(
        ITypeLoadHelper loadHelper,
        ISchedulerSignaler signaler,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(DataSource))
        {
            throw new SchedulerConfigException("DataSource name not set.");
        }

        // The misfire threshold is also how long the misfire handler sleeps between passes when no
        // frequency of its own is set, so it reaches the same Task.Delay and the same ceiling. It is
        // checked here rather than on its setter because the two properties can be written in either
        // order, and a threshold longer than a timer will wait out is only a mistake when nothing
        // overrides it.
        if (misfirehandlerFrequence is null && MisfireThreshold > TimerLimits.MaxDelay)
        {
            throw new SchedulerConfigException(TimerLimits.TooLong(
                nameof(MisfireThreshold),
                MisfireThreshold,
                TimerLimits.MaxDelay,
                nameof(MisfireHandlerFrequency) + " is unset, so this is also how long the misfire handler "
                + "sleeps between passes. Set " + nameof(MisfireHandlerFrequency) + " to keep a threshold "
                + "this long."));
        }

        typeLoadHelper = loadHelper;
        schedSignaler = signaler;

        if (shutdown)
        {
            // A container that holds the store as a singleton gives it to the scheduler it builds after a shutdown.
            // Only what would mislead that scheduler is reset; the rest of the store is as the last run left it.
            // The last run's cluster manager has checked in, and would hold no acquisition back.
            await StopWhatTheStartStarted().ConfigureAwait(false);

            // The delegate writes fired triggers under the instance id it was created with, which can be another now.
            // The probe follows it, as the delegate holds what the probe found.
            lock (this)
            {
                driverDelegate = null!;
            }
            optionalColumnsProbed = false;

            // Left set, it would refuse the start and the completions.
            shutdown = false;
        }

        if (Delegate is SQLiteDelegate && LockHandler is not SQLiteSemaphore)
        {
            Log.Info("Detected SQLite usage, changing to use SQLiteSemaphore for in-memory locking");
            LockHandler = new SQLiteSemaphore();
        }

        if (Delegate is SQLiteDelegate)
        {
            if (Clustered)
            {
                throw new InvalidConfigurationException("SQLite cannot be used as clustered mode due to locking problems");
            }
            if (!AcquireTriggersWithinLock)
            {
                Log.Info("With SQLite we need to set AcquireTriggersWithinLock to true, changing");
                AcquireTriggersWithinLock = true;
            }
            if (!TxIsolationLevelSerializable)
            {
                Log.Info("Detected usage of SQLiteDelegate - defaulting 'txIsolationLevelSerializable' to 'true'");
                TxIsolationLevelSerializable = true;
            }
            if (!LockAllOperations)
            {
                Log.Info("With SQLite all operations must be serialized, setting LockAllOperations to true");
                LockAllOperations = true;
            }
        }

        // The job store's own connections still honour this; a connection the application enlisted
        // was begun at whatever level the application chose, and cannot be changed after the fact.
        if (AcceptEnlistedTransactions && TxIsolationLevelSerializable && Delegate is not SQLiteDelegate)
        {
            Log.Warn("'quartz.jobStore.txIsolationLevelSerializable' applies only to connections the job store opens itself: an operation running on a connection enlisted by the application uses that transaction's isolation level instead.");
        }

        // If the user hasn't specified an explicit lock handler, then
        // choose one based on CMT/Clustered/UseDBLocks.
        if (LockHandler == null)
        {
            // If the user hasn't specified an explicit lock handler,
            // then we *must* use DB locks with clustering
            if (Clustered)
            {
                UseDBLocks = true;
            }

            // The same applies when the application owns the transaction: SimpleSemaphore releases
            // its in-process lock as soon as our work is done, which is before the application has
            // committed, so another caller could act on scheduling data that is not visible yet.
            if (AcceptEnlistedTransactions)
            {
                UseDBLocks = true;
            }

            if (UseDBLocks)
            {
                if (Delegate is SqlServerDelegate)
                {
                    if (SelectWithLockSQL == null)
                    {
                        const string DefaultLockSql = "SELECT * FROM {0}LOCKS WITH (UPDLOCK,ROWLOCK) WHERE " + ColumnSchedulerName + " = @schedulerName AND LOCK_NAME = @lockName";
                        Log.InfoFormat("Detected usage of SqlServerDelegate - defaulting 'selectWithLockSQL' to '" + DefaultLockSql + "'.", TablePrefix);
                        SelectWithLockSQL = DefaultLockSql;
                    }
                }

                if (Delegate is PostgreSQLDelegate)
                {
                    LockHandler = new PostgreSQLRowLockSemaphore(TablePrefix, InstanceName, SelectWithLockSQL, DbProvider);
                }
                else
                {
                    LockHandler = new StdRowLockSemaphore(TablePrefix, InstanceName, SelectWithLockSQL, DbProvider);
                }

                Log.InfoFormat("Using db table-based data access locking (synchronization) via {0}.", LockHandler.GetType().Name);
            }
            else
            {
                LockHandler = new SimpleSemaphore();
                Log.InfoFormat("Using thread monitor-based data access locking (synchronization) via {0}.", LockHandler.GetType().Name);
            }
        }
        else
        {
            // be ready to give a friendly warning if an enlisted transaction would hold up every other
            // operation, or if locks would be released before the application commits
            if (AcceptEnlistedTransactions && !LockHandler.RequiresConnection)
            {
                if (LockHandler is SQLiteSemaphore)
                {
                    // An enlisted transaction locks with the database here too, but SQLite has only one
                    // lock to give - so this is a property of the combination rather than something to
                    // reconfigure away.
                    Log.Warn("'quartz.jobStore.acceptEnlistedTransactions' with SQLite, which has one write lock for the whole database: a transaction the application enlists holds it until the application completes that transaction. Every other scheduler operation waits for it, and an attempt that waits longer than the driver allows fails with 'database is locked'. Keep enlisted transactions short, or use a database that supports row locking.");
                }
                else
                {
                    Log.Warn($"Detected usage of 'quartz.jobStore.acceptEnlistedTransactions' with lock handler {LockHandler.GetType().Name}, which does not lock in the database. Its locks are released before the application commits its transaction, so concurrent callers can act on scheduling data that is not visible to them yet.");
                }
            }

            // be ready to give a friendly warning if SQL Server is used and sub-optimal locking
            if (LockHandler is UpdateLockRowSemaphore && Delegate is SqlServerDelegate)
            {
                Log.Warn("Detected usage of SqlServerDelegate and UpdateLockRowSemaphore, removing 'quartz.jobStore.lockHandler.type' would allow more efficient SQL Server specific (UPDLOCK,ROWLOCK) row access");
            }
            // be ready to give a friendly warning if SQL Server provider and wrong delegate
            if (DbProvider.Metadata.ConnectionType?.Namespace != null
                && DbProvider.Metadata.ConnectionType.Namespace.Contains("SqlClient")
                && DbProvider.Metadata.ConnectionType.Name == "SqlConnection"
                && !(Delegate is SqlServerDelegate))
            {
                Log.Warn("Detected usage of SQL Server provider without SqlServerDelegate, SqlServerDelegate would provide better performance");
            }
        }

        // Whether the handler was chosen here or handed to us by quartz.jobStore.lockHandler.type, the
        // statements it locks with are the store's statements and are bounded by the store's timeout.
        // A handler that does not talk to a database has nothing to bound, and an unset timeout leaves
        // a handler that was given one of its own alone.
        if (ConfiguredCommandTimeout is { } lockHandlerCommandTimeout && LockHandler is DBSemaphore dbSemaphore)
        {
            dbSemaphore.CommandTimeout = lockHandlerCommandTimeout;
        }

#if DIAGNOSTICS_SOURCE
        jobStoreDiagnostics.SetSchedulerContext(InstanceName, InstanceId);
#endif

        if (PerformSchemaValidation && driverDelegate is StdAdoDelegate adoDelegate)
        {
            try
            {
                var tableCount = await ExecuteWithoutLock(conn => adoDelegate.ValidateSchema(conn, cancellationToken), cancellationToken).ConfigureAwait(false);
                Log.Info($"Successfully validated presence of {tableCount} schema objects");
            }
            catch (Exception ex) when (SaysNothingAboutTheSchema(ex))
            {
                string error = $"Database schema validation under table prefix '{TablePrefix}' did not complete:"
                               + " the database timed out or failed before it answered,"
                               + " so nothing is known to be missing."
                               + " See the inner exception for the failed statement."
                               + " Check that the database is reachable and that nothing holds locks on the Quartz tables,"
                               + " or raise quartz.jobStore.commandTimeout."
                               + " You can disable this check by setting quartz.jobStore.performSchemaValidation to false";

                throw new SchedulerException(error, ex);
            }
            catch (Exception ex)
            {
                const string error = "Database schema validation failed."
                                     + " Make sure you have created the database tables that Quartz requires using the database schema scripts."
                                     + " You can disable this check by setting quartz.jobStore.performSchemaValidation to false";

                throw new SchedulerException(error, ex);
            }
        }

        // Cache the cast for hot-path use (avoids repeated pattern matching in AcquireNextTrigger/TriggerFired)
        if (Delegate is INextVersionDelegate nvd)
        {
            nextVersionDelegate = nvd;
        }

        initializeInvoked = true;

        // Probe for optional columns early so triggers scheduled before Start() are persisted
        // correctly. EnsureOptionalColumnsProbed already swallows and defers connectivity/transient
        // failures (so scheduler construction still succeeds while the database is starting, and the
        // absence is never latched as "column missing"); the probe is retried on the first database
        // operation and at Start(). It surfaces only a genuine SchedulerConfigException, which should
        // fail construction fast. Routed through the shared gate so it cannot race a concurrent lazy retry.
        await EnsureOptionalColumnsProbed(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that the scheduler has started:
    /// recovers what the last run left, and starts the misfire handler and, clustered, the check-in.
    /// </summary>
    /// <remarks>
    /// May be called again, by the scheduler's next start, when it throws, an override's own failure included. It
    /// leaves nothing running when it throws, and stops what an earlier call left running before it starts anything.
    /// A <see cref="Shutdown" /> does not wait for it. One that comes before both loops run ends it with an
    /// <see cref="OperationCanceledException" />, and a later one finds the loops and stops them.
    /// </remarks>
    /// <seealso cref="IJobStore.SchedulerStarted(CancellationToken)" />
    public virtual async Task SchedulerStarted(
        CancellationToken cancellationToken = default)
    {
        // Recovery below competes for the same TRIGGER_ACCESS lock that a scheduling call made
        // earlier in this scope is still holding on the caller's uncommitted transaction, and the
        // caller cannot commit while awaiting Start(). That deadlock has no diagnostic of its own,
        // so refuse the call instead of hanging.
        if (AcceptEnlistedTransactions && AmbientConnection.Get(InstanceName) != null)
        {
            // Nothing has been created yet, so this refusal leaves the scheduler startable again once
            // the caller moves the call outside the scope.
            throw new Core.SchedulerStartRefusedException(
                $"The scheduler '{InstanceName}' cannot be started from inside an enlistment scope: startup work waits for "
                + "locks the enlisted transaction holds until the application commits, which it cannot do while starting. "
                + "Start the scheduler outside the scope.");
        }

        // Everything below belongs to the scheduler, not to whoever called Start(). Suppressing here
        // keeps job recovery and the first cluster check-in off an enlisted connection, and - because
        // the misfire handler and cluster manager loops capture the execution context when they are
        // started - keeps those loops from ever seeing an enlistment either.
        using IDisposable suppression = AmbientConnection.Suppress();

        // An override that called this and then threw left everything below running: this call completed, and the
        // failure was not its own to clean up after.
        await StopWhatTheStartStarted().ConfigureAwait(false);

        Exception? checkInFailure = null;
        try
        {
            // Before anything waits: a start that overlaps this one sets the scheduling loop going meanwhile, and
            // the cluster manager is what holds it back until the node has checked in.
            ClusterManager? starting = Clustered ? new ClusterManager(this) : null;
            clusterManager = starting;

            await EnsureOptionalColumnsProbed(cancellationToken).ConfigureAwait(false);

            // Before the first check-in, which would write the row of a node that has left, and the recovery.
            ThrowIfShutDownWhileStarting();
            if (starting is not null)
            {
                checkInFailure = await starting.Initialize().ConfigureAwait(false);
            }
            else
            {
                try
                {
                    // Safe to run again when a start fails after it: it has committed by then, and a start is
                    // continued only if no other has set the loop going, so there is nothing new for it to undo.
                    await RecoverJobs(cancellationToken).ConfigureAwait(false);
                }
                catch (SchedulerException se)
                {
                    Log.ErrorException("Failure occurred during job recovery: " + se.Message, se);
                    throw new SchedulerConfigException("Failure occurred during job recovery.", se);
                }
            }

            // Before the misfire handler, whose first pass would run over a closed store, and again once it can be
            // found by a shutdown that comes in between.
            ThrowIfShutDownWhileStarting();
            misfireHandler = new MisfireHandler(this);
            misfireHandler.Initialize();
            ThrowIfShutDownWhileStarting();
            schedulerRunning = true;
        }
        catch
        {
            // The scheduler's next start calls this again, and would orphan a loop left running here: each owns a
            // thread, a foreground one by default, that nothing would stop.
            await StopWhatTheStartStarted().ConfigureAwait(false);
            throw;
        }

        if (checkInFailure is not null)
        {
            // Listeners otherwise learn that a database is down from the acquisition that fails, and none is
            // attempted yet. Last, so that a slow listener holds up no check-in and one that shuts the scheduler
            // down stops both loops: a shutdown does not wait for this start.
            const string message = "The first check-in to the cluster failed, so this scheduler fires nothing until one succeeds.";
            SchedulerException error = checkInFailure as SchedulerException ?? new JobPersistenceException(message, checkInFailure);
            await schedSignaler.NotifySchedulerListenersError(message, error, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether this node has started and not checked in to the cluster yet, and so acquires nothing. A store that was
    /// never started has no check-in to wait for.
    /// </summary>
    private bool AwaitsFirstCheckIn => clusterManager is { HasCheckedIn: false };

    /// <summary>
    /// Stops the misfire handler and the cluster manager an earlier <see cref="SchedulerStarted" /> left, each
    /// whether it started in full or part-way.
    /// </summary>
    /// <remarks>
    /// The node's check-in row stays, as it does when a node shuts down. Its peers recover it once the row lapses,
    /// which finds nothing to recover, as the scheduler has fired nothing. Unless a start that overlapped the failed
    /// one has set the loop going: the peers then recover the firings it has in flight, and jobs can run twice.
    /// That start has also told the store the scheduler is running, which this leaves as it is.
    /// </remarks>
    private async Task StopWhatTheStartStarted()
    {
        if (misfireHandler is { } handler)
        {
            misfireHandler = null;
            await handler.Shutdown().ConfigureAwait(false);
        }

        if (clusterManager is { } manager)
        {
            clusterManager = null;
            await manager.Shutdown().ConfigureAwait(false);

            // The node stopped checking in, so the next start joins the cluster as any starting node does, under
            // the state lock. As a later check-in it would find its row gone, once a peer had recovered it, and warn
            // that a node still active had been recovered. A check-in that outlived the wait may yet be under way,
            // and must not turn into a first one, which recovers this node's own firings.
            if (manager.CheckInsEnded)
            {
                firstCheckIn = true;
            }
        }
    }

    /// <summary>
    /// Ends a start-up whose store has been shut down, so that <see cref="SchedulerStarted" /> stops what it started.
    /// </summary>
    /// <remarks>
    /// The scheduler looks for a shutdown between the steps of its start, and this whole start-up is one of them.
    /// The start-up assigns each loop before the fence here and reads the flag after it; <see cref="Shutdown" /> sets
    /// the flag before its own fence and reads the loops after it. One of the two always sees the other, and a loop
    /// that both stop is stopped once.
    /// </remarks>
    private void ThrowIfShutDownWhileStarting()
    {
        Interlocked.MemoryBarrier();
        if (shutdown)
        {
            throw new OperationCanceledException(Core.QuartzScheduler.ShutDownWhileStarting);
        }
    }

    // Set once ProbeForOptionalColumns has run to completion; until then the probe is
    // retried lazily (first database operation, SchedulerStarted) so a transient
    // connectivity failure at initialization is not latched as "column missing".
    private volatile bool optionalColumnsProbed;

    // Set by Initialize; the lazy probe must not run before the job store is configured
    private volatile bool initializeInvoked;

    // Serializes concurrent lazy probe attempts so two early operations do not both probe
    private readonly SemaphoreSlim optionalColumnProbeLock = new(1, 1);

    private protected async Task EnsureOptionalColumnsProbed(CancellationToken cancellationToken)
    {
        if (optionalColumnsProbed || !initializeInvoked)
        {
            return;
        }

        await optionalColumnProbeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (optionalColumnsProbed)
            {
                return;
            }

            try
            {
                await ProbeForOptionalColumns(cancellationToken).ConfigureAwait(false);
            }
            catch (SchedulerConfigException)
            {
                // Genuine misconfiguration (e.g. reserved instance id) — fail fast.
                throw;
            }
            catch (OperationCanceledException oce) when (oce.CancellationToken == cancellationToken)
            {
                // Cooperative cancellation from the caller's own token must surface as cancellation.
                // Provider-originated cancellations (e.g. an ADO.NET command timeout surfaced as
                // TaskCanceledException with a different/None token) are NOT caller cancellation —
                // they fall through to the transient-failure handler below and defer the probe.
                throw;
            }
            catch (Exception ex)
            {
                // Connectivity/transient failure while probing: do NOT latch and do NOT propagate.
                // Callers (Initialize, SchedulerStarted, per-operation) must not abort or surface a
                // raw provider exception for this — the probe is retried on the next call, and any
                // operation running against an actually-down database fails and retries on its own.
                Log.DebugException("Optional-column probing deferred due to a database access failure; it will be retried on the next operation.", ex);
            }
        }
        finally
        {
            optionalColumnProbeLock.Release();
        }
    }

    private async Task ProbeForOptionalColumns(CancellationToken cancellationToken)
    {
        if (Delegate is not INextVersionDelegate misfireDelegate)
        {
            optionalColumnsProbed = true;
            return;
        }

        // nextVersionDelegate is already cached in Initialize (which runs, and sets
        // initializeInvoked, before this probe is ever reachable) — no need to re-assign it here.

        // Canary: confirm the triggers table is reachable using a column that always exists.
        // If this throws, the failure is connectivity/transient (NOT a missing optional column),
        // so it propagates WITHOUT latching optionalColumnsProbed — the probe is retried later.
        // Without this, a transient error would be swallowed by the Supports*Column probes below
        // (which cannot tell "column missing" from "connection failed") and the feature would be
        // permanently, silently disabled for the process lifetime.
        await ProbeColumn(
            conn => misfireDelegate.VerifyTriggersTableReachable(conn, cancellationToken),
            rethrowOnFailure: true,
            cancellationToken).ConfigureAwait(false);

        // Each probe runs on its own connection because on PostgreSQL a failed probe
        // (missing column) aborts the transaction, causing subsequent probes on the
        // same connection to fail even if the column exists.
        await ProbeColumn(
            conn => misfireDelegate.SupportsMisfireOriginalFireTimeColumn(conn, cancellationToken),
            rethrowOnFailure: false,
            cancellationToken).ConfigureAwait(false);

        await ProbeColumn(
            conn => misfireDelegate.SupportsExecutionGroupColumn(conn, cancellationToken),
            rethrowOnFailure: false,
            cancellationToken).ConfigureAwait(false);

        await ProbeColumn(
            conn => misfireDelegate.SupportsPreferredNodeColumn(conn, cancellationToken),
            rethrowOnFailure: false,
            cancellationToken).ConfigureAwait(false);

        // Re-run the canary ONLY if at least one optional column probed as absent. A missing
        // column makes its probe fail and default Has*Column to false — indistinguishable, on that
        // single probe, from a transient connectivity failure. If connectivity dropped mid-probe
        // this trailing canary throws too, deferring the whole probe (no latch) so it retries later
        // rather than latching a column that actually exists as "missing". When every column is
        // present there is nothing that could have been mis-latched, so a healthy fully-migrated
        // schema skips this extra round-trip.
        bool anyOptionalColumnAbsent = !misfireDelegate.HasMisfireOriginalFireTimeColumn
            || !misfireDelegate.HasExecutionGroupColumn
            || !misfireDelegate.HasPreferredNodeColumn;
        if (anyOptionalColumnAbsent)
        {
            await ProbeColumn(
                conn => misfireDelegate.VerifyTriggersTableReachable(conn, cancellationToken),
                rethrowOnFailure: true,
                cancellationToken).ConfigureAwait(false);
        }

        if (!misfireDelegate.HasMisfireOriginalFireTimeColumn)
        {
            Log.Warn("Column MISFIRE_ORIG_FIRE_TIME not found in triggers table. " +
                "ScheduledFireTimeUtc will not be corrected for misfired triggers with AdoJobStore. " +
                "Run the schema migration to add this column.");
        }

        if (!misfireDelegate.HasExecutionGroupColumn)
        {
            Log.Debug("Column EXECUTION_GROUP not found in triggers table. " +
                "Execution group persistence is not available. " +
                "Run the schema migration to add this column for full support.");
        }

        if (!misfireDelegate.HasPreferredNodeColumn)
        {
            Log.Warn("Columns PREFERRED_NODE / PREFERRED_NODE_AUTO not found in triggers table. " +
                "Preferred node (node affinity) is not available. " +
                "Run the schema migration to add these columns for full support.");
        }
        else if (InstanceId != null)
        {
            // Warn about auto-generated instance IDs that change on every restart,
            // which break preferred node affinity (stored pin references a stale ID).
            // No instance-id value is reserved: the auto-claim flag lives in its own column,
            // so node names are stored verbatim and can never collide with an internal marker.
            if (LooksLikeAutoGeneratedInstanceId(InstanceId))
            {
                Log.Warn("Scheduler instance id appears to be auto-generated ('" + InstanceId + "'). " +
                    "Preferred node (node affinity) requires a stable instance id. " +
                    "Set quartz.scheduler.instanceId to a fixed value.");
            }
        }

        if (misfireDelegate.HasPreferredNodeColumn)
        {
            suppressPreferredNodeAcquisition = DetectBypassedCustomAcquisitionOverride();
        }

        optionalColumnsProbed = true;
    }

    // SimpleInstanceIdGenerator (the default when quartz.scheduler.instanceId=AUTO) produces
    // "<hostName><ticks>", where ticks is DateTime.UtcNow.Ticks — an ~18-digit number that
    // changes on every start. Detect that trailing digit run rather than matching the machine
    // name as a substring, which false-positives on deliberately stable ids that merely embed
    // the host name (e.g. "PROD01-scheduler" on host "PROD01").
    private static bool LooksLikeAutoGeneratedInstanceId(string instanceId)
    {
        int trailingDigits = 0;
        for (int i = instanceId.Length - 1; i >= 0 && char.IsDigit(instanceId[i]); i--)
        {
            trailingDigits++;
        }

        // A Ticks value is 18 digits for any date this millennium; require a generous run so a
        // hand-chosen id ending in a few digits (e.g. "node-1", "server-2024") is not flagged.
        return trailingDigits >= 15;
    }

    // When true, a custom delegate overrides the legacy acquisition SQL but not the
    // preferred-node-aware overload; acquisition stays on the legacy path so the override
    // keeps running, at the cost of not applying SQL-level preferred-node filtering.
    private volatile bool suppressPreferredNodeAcquisition;

    /// <summary>
    /// Returns whether SQL-level preferred-node (node affinity) acquisition must be suppressed for a
    /// custom delegate, keeping it on the legacy acquisition path. Two cases trigger suppression:
    /// (1) the delegate overrides only the legacy <c>SelectTriggerToAcquire</c> overload, so routing
    /// through the preferred-node overload would bypass its customization (e.g. tenant isolation);
    /// (2) the delegate overrides the date/time or time-span storage format, which the preferred-node
    /// liveness SQL cannot account for. In both cases the caller keeps the delegate on the legacy
    /// path and a warning explains that node-affinity filtering is not applied for it.
    /// </summary>
    private bool DetectBypassedCustomAcquisitionOverride()
    {
        try
        {
            Type delegateType = Delegate.GetType();
            if (delegateType.Assembly == typeof(StdAdoDelegate).Assembly)
            {
                return false;
            }

            // The preferred-node liveness filter (PreferredNodeWhereClause) does its SCHEDULER_STATE
            // freshness arithmetic in SQL against the raw stored LAST_CHECKIN_TIME / CHECKIN_INTERVAL,
            // assuming the default tick / millisecond storage format. A delegate that overrides how
            // those values are written may store a different format, which would make that comparison
            // meaningless (a wrong liveness verdict could strand a pinned trigger or let a live node be
            // treated as dead). Keep such delegates on the legacy acquisition path (no SQL-level node
            // affinity) rather than risk it.
            Type[] dbDateTimeArgs = [typeof(DateTimeOffset?)];
            Type[] dbTimeSpanArgs = [typeof(TimeSpan?)];
            if (IsMethodOverridden(delegateType, nameof(StdAdoDelegate.GetDbDateTimeValue), dbDateTimeArgs, nonPublic: false)
                || IsMethodOverridden(delegateType, nameof(StdAdoDelegate.GetDbTimeSpanValue), dbTimeSpanArgs, nonPublic: false))
            {
                Log.Warn($"Delegate type '{delegateType.FullName}' overrides the database date/time or time-span storage format. The preferred-node (node affinity) liveness check compares raw checkin values in SQL assuming the default tick storage, so SQL-level node affinity is disabled for this delegate. Keep the default storage format, or override the preferred-node acquisition SQL to match your format, to combine a custom storage format with node affinity.");
                return true;
            }

            // A custom delegate can customize acquisition two ways: by overriding a public
            // SelectTriggerToAcquire overload, or — the conventional vendor pattern used by every
            // built-in delegate — by overriding the protected GetSelectNextTriggerToAcquire*Sql
            // builders (row-limit syntax, extra WHERE filters). If it customizes the legacy /
            // execution-group path but NOT the preferred-node path, the preferred-node overload
            // would route around its customization once the PREFERRED_NODE column exists.
            Type[] legacyArgs = [typeof(ConnectionAndTransactionHolder), typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(int), typeof(CancellationToken)];
            Type[] executionLimitsArgs = [typeof(ConnectionAndTransactionHolder), typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(int), typeof(Dictionary<string, int?>), typeof(CancellationToken)];
            Type[] preferredNodeArgs = [typeof(ConnectionAndTransactionHolder), typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(int), typeof(Dictionary<string, int?>), typeof(string), typeof(long), typeof(CancellationToken)];
            Type[] sqlBuilderArgs = [typeof(int)];

            // Protected SQL-builder method names on StdAdoDelegate (not accessible via nameof from
            // here, so referenced as literals); kept in sync with StdAdoDelegate.Triggers.cs.
            bool customLegacyAcquisition =
                IsMethodOverridden(delegateType, nameof(IDriverDelegate.SelectTriggerToAcquire), legacyArgs, nonPublic: false)
                || IsMethodOverridden(delegateType, nameof(IDriverDelegate.SelectTriggerToAcquire), executionLimitsArgs, nonPublic: false)
                || IsMethodOverridden(delegateType, "GetSelectNextTriggerToAcquireSql", sqlBuilderArgs, nonPublic: true)
                || IsMethodOverridden(delegateType, "GetSelectNextTriggerToAcquireWithExecutionGroupSql", sqlBuilderArgs, nonPublic: true);

            bool customPreferredNodeAcquisition =
                IsMethodOverridden(delegateType, nameof(IDriverDelegate.SelectTriggerToAcquire), preferredNodeArgs, nonPublic: false)
                || IsMethodOverridden(delegateType, "GetSelectNextTriggerToAcquireWithPreferredNodeSql", sqlBuilderArgs, nonPublic: true)
                || IsMethodOverridden(delegateType, "GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql", sqlBuilderArgs, nonPublic: true);

            if (customLegacyAcquisition && !customPreferredNodeAcquisition)
            {
                Log.Warn($"Delegate type '{delegateType.FullName}' customizes trigger acquisition but not the preferred-node acquisition path. Keeping acquisition on the overridable path so the custom SQL still applies; SQL-level preferred node (node affinity) filtering is disabled for this delegate. Override the preferred-node acquisition method(s) to combine custom acquisition with node affinity.");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.DebugException("Could not inspect delegate for custom trigger-acquisition overrides.", ex);
        }

        return false;
    }

    private static bool IsMethodOverridden(Type delegateType, string name, Type[] parameterTypes, bool nonPublic)
    {
        System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
            | (nonPublic ? System.Reflection.BindingFlags.NonPublic : System.Reflection.BindingFlags.Public);
        System.Reflection.MethodInfo? method = delegateType.GetMethod(name, flags, binder: null, parameterTypes, modifiers: null);
        return method is not null
            && method.DeclaringType is not null
            && method.DeclaringType.Assembly != typeof(StdAdoDelegate).Assembly;
    }

    // Runs a single optional-column probe on its own connection. When rethrowOnFailure is true
    // (the connectivity canary) a failure propagates so the whole probe can defer without latching;
    // when false (an optional-column probe) a failure is absorbed and the column defaults to absent.
    private async Task ProbeColumn(
        Func<ConnectionAndTransactionHolder, Task> probe,
        bool rethrowOnFailure,
        CancellationToken cancellationToken)
    {
        // A probe is expected to fail when the column is absent, and on PostgreSQL a failed statement
        // aborts the whole transaction. It must never run on anything the application owns: not on a
        // connection it enlisted, and not inside its ambient transaction either - JobStoreCMT opens
        // its connections without suppressing that, so the probe has to do it here.
        using IDisposable suppression = AmbientConnection.Suppress();
        using TransactionScope? ambientSuppression = Transaction.Current != null
            ? new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled)
            : null;

        ConnectionAndTransactionHolder conn = GetNonManagedTXConnection();
        try
        {
            await probe(conn).ConfigureAwait(false);
            CommitConnection(conn, false);
        }
        catch (Exception e)
        {
            RollbackConnection(conn, e);
            if (rethrowOnFailure)
            {
                throw;
            }
        }
        finally
        {
            CleanupConnection(conn);
        }
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has been paused.
    /// </summary>
    public Task SchedulerPaused(CancellationToken cancellationToken = default)
    {
        schedulerRunning = false;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the JobStore that
    /// the scheduler has resumed after being paused.
    /// </summary>
    public Task SchedulerResumed(CancellationToken cancellationToken = default)
    {
        schedulerRunning = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Called by the QuartzScheduler to inform the <see cref="IJobStore" /> that
    /// it should free up all of it's resources because the scheduler is
    /// shutting down.
    /// </summary>
    public virtual async Task Shutdown(CancellationToken cancellationToken = default)
    {
        shutdown = true;

        // Pairs with the fence in ThrowIfShutDownWhileStarting: a start-up beside this finds the flag, or has left its
        // loops where the reads below find them.
        Interlocked.MemoryBarrier();

        // Each read once: a start failing beside this clears the fields as it stops them, and both stopping one
        // is harmless.
        if (misfireHandler is { } handler)
        {
            await handler.Shutdown().ConfigureAwait(false);
        }

        if (clusterManager is { } manager)
        {
            await manager.Shutdown().ConfigureAwait(false);
        }

        try
        {
            ConnectionManager.Shutdown(DataSource);
        }
        catch (Exception sqle)
        {
            Log.WarnException("Database connection Shutdown unsuccessful.", sqle);
        }

        // Last, after the store's own work: a lock handler is entitled to assume the store has stopped
        // asking for locks by the time it is told to close, and whatever it opened - a Redis multiplexer,
        // for instance - outlives the scheduler until it is.
        await ShutdownLockHandler().ConfigureAwait(false);
    }

    /// <summary>
    /// Releases whatever the lock handler opened, and reports rather than propagates a failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ISemaphore" /> says how to take a lock and how to give it back and nothing about
    /// closing, and it cannot gain a member on this branch: <c>netstandard2.0</c> and <c>net462</c> have
    /// no default interface members, so anything added here would break every implementation outside
    /// this repository. A handler that holds something therefore says so the ordinary way, by
    /// implementing <see cref="IDisposable" /> or <c>IAsyncDisposable</c>, and this is where the store
    /// honours it.
    /// </para>
    /// <para>
    /// A handler that throws on the way down is logged rather than allowed to abandon the rest of the
    /// shutdown, which is the same treatment the connection manager above gets: a scheduler stuck
    /// half-down is worse than a connection that outlives it.
    /// </para>
    /// </remarks>
    private async Task ShutdownLockHandler()
    {
        // Null for a store that was never initialized, which a host that failed during startup can
        // still shut down.
        ISemaphore lockHandler = LockHandler;
        if (lockHandler is null)
        {
            return;
        }

        try
        {
            await CloseLockHandler(lockHandler).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.WarnException($"Lock handler {lockHandler.GetType().Name} failed to shut down, so whatever it opened is still open.", e);
        }
    }

#if NET6_0_OR_GREATER
    /// <summary>
    /// Closes the handler the way it asked to be closed, preferring the asynchronous form.
    /// </summary>
    private static async Task CloseLockHandler(ISemaphore lockHandler)
    {
        if (lockHandler is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            return;
        }

        (lockHandler as IDisposable)?.Dispose();
    }
#else
    /// <summary>
    /// Closes the handler. <c>IAsyncDisposable</c> is not in the <c>netstandard2.0</c> or <c>net462</c>
    /// surface this assembly compiles against, so downlevel there is only the synchronous form — which
    /// is why <c>RedisSemaphore</c> implements both.
    /// </summary>
    private static Task CloseLockHandler(ISemaphore lockHandler)
    {
        (lockHandler as IDisposable)?.Dispose();
        return Task.CompletedTask;
    }
#endif

    /// <summary>
    /// Indicates whether this job store supports persistence.
    /// </summary>
    /// <value></value>
    /// <returns></returns>
    public virtual bool SupportsPersistence => true;

    protected virtual async Task ReleaseLock(
        Guid requestorId,
        string lockName,
        bool doIt,
        CancellationToken cancellationToken)
    {
        if (doIt)
        {
            try
            {
                await LockHandler.ReleaseLock(requestorId, lockName, cancellationToken).ConfigureAwait(false);
            }
            catch (LockException le)
            {
                Log.ErrorException("Error returning lock: " + le.Message, le);
            }
        }
    }

    /// <summary>
    /// Will recover any failed or misfired jobs and clean up the data store as
    /// appropriate.
    /// </summary>
    protected virtual Task RecoverJobs(CancellationToken cancellationToken)
    {
        return ExecuteInNonManagedTXLock(
            LockTriggerAccess,
            conn => RecoverJobs(conn, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Will recover any failed or misfired jobs and clean up the data store as
    /// appropriate.
    /// </summary>
    protected virtual async Task RecoverJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // update inconsistent job states
            int rows = await Delegate.UpdateTriggerStatesFromOtherStates(conn, StateWaiting, StateAcquired, StateBlocked, cancellationToken).ConfigureAwait(false);

            rows += await Delegate.UpdateTriggerStatesFromOtherStates(conn, StatePaused,
                StatePausedBlocked,
                StatePausedBlocked, cancellationToken).ConfigureAwait(false);

            Log.Info("Freed " + rows + " triggers from 'acquired' / 'blocked' state.");

            // clean up misfired jobs
            await RecoverMisfiredJobs(conn, true, cancellationToken).ConfigureAwait(false);

            // recover jobs marked for recovery that were not fully executed
            var recoveringJobTriggers = await Delegate.SelectTriggersForRecoveringJobs(conn, cancellationToken).ConfigureAwait(false);
            Log.Info("Recovering " + recoveringJobTriggers.Count +
                     " jobs that were in-progress at the time of the last shut-down.");

            foreach (IOperableTrigger trigger in recoveringJobTriggers)
            {
                if (await JobExists(conn, trigger.JobKey, cancellationToken).ConfigureAwait(false))
                {
                    trigger.ComputeFirstFireTimeUtc(null);
                    await StoreTrigger(conn, trigger, null, false, StateWaiting, false, true, cancellationToken).ConfigureAwait(false);
                }
            }
            Log.Info("Recovery complete.");

            // remove lingering 'complete' triggers...
            var triggersInState = await Delegate.SelectTriggersInState(conn, StateComplete, cancellationToken).ConfigureAwait(false);
            foreach (var trigger in triggersInState)
            {
                await RemoveTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
            }
            Log.Info($"Removed {triggersInState.Count} 'complete' triggers.");

            // clean up any fired trigger entries
            int n = await Delegate.DeleteFiredTriggers(conn, cancellationToken).ConfigureAwait(false);
            Log.Info("Removed " + n + " stale fired job entries.");
        }
        catch (JobPersistenceException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't recover jobs: " + e.Message, e);
        }
    }

    //private int lastRecoverCount = 0;

    public virtual async Task<RecoverMisfiredJobsResult> RecoverMisfiredJobs(
        ConnectionAndTransactionHolder conn,
        bool recovering,
        CancellationToken cancellationToken = default)
    {
        // If recovering, we want to handle all of the misfired
        // triggers right away.
        int maxMisfiresToHandleAtATime = recovering ? -1 : MaxMisfiresToHandleAtATime;

        List<TriggerKey> misfiredTriggers = new List<TriggerKey>();
        DateTimeOffset earliestNewTime = DateTimeOffset.MaxValue;

        // We must still look for the MISFIRED state in case triggers were left
        // in this state when upgrading to this version that does not support it.
        bool hasMoreMisfiredTriggers =
            await Delegate.HasMisfiredTriggersInState(conn, StateWaiting, MisfireTime, maxMisfiresToHandleAtATime, misfiredTriggers, cancellationToken).ConfigureAwait(false);

        if (hasMoreMisfiredTriggers)
        {
            Log.Info(
                "Handling the first " + misfiredTriggers.Count +
                " triggers that missed their scheduled fire-time.  " +
                "More misfired triggers remain to be processed.");
        }
        else if (misfiredTriggers.Count > 0)
        {
            Log.Info(
                "Handling " + misfiredTriggers.Count +
                " trigger(s) that missed their scheduled fire-time.");
        }
        else
        {
            Log.Debug(
                "Found 0 triggers that missed their scheduled fire-time.");
            return RecoverMisfiredJobsResult.NoOp;
        }

        // Cache calendars across the batch to avoid redundant DB round-trips
        // when multiple triggers reference the same calendar.
        bool useOptimizedPath = Delegate is INextVersionDelegate;
        Dictionary<string, ICalendar?>? batchCalendarCache = useOptimizedPath ? new Dictionary<string, ICalendar?>() : null;

        foreach (TriggerKey triggerKey in misfiredTriggers)
        {
            IOperableTrigger? trig;
            try
            {
                trig = await RetrieveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // A row that cannot be turned back into a trigger is stored ERROR, where it was logged here on
                // every pass and kept its place among the misfires each pass handles.
                if (!IsUnreadableRow(e) || !await TryParkUnreadableTrigger(conn, triggerKey, StateWaiting, e, cancellationToken).ConfigureAwait(false))
                {
                    Log.ErrorException($"Error retrieving the misfired trigger: '{triggerKey}'", e);
                }

                continue;
            }

            if (trig == null)
            {
                continue;
            }

            try
            {
                MisfireOutcome outcome = useOptimizedPath
                    ? await DoUpdateOfMisfiredTriggerOptimized(conn, trig, StateWaiting, batchCalendarCache!, cancellationToken).ConfigureAwait(false)
                    : await DoUpdateOfMisfiredTrigger(conn, trig, false, StateWaiting, recovering, cancellationToken).ConfigureAwait(false);

                // A policy that throws has been settled as that trigger's failure: it stays WAITING for the
                // next scan, or is stored ERROR at the limit, rather than lead every batch for good (#4006).
                if (outcome != MisfireOutcome.Applied)
                {
                    continue;
                }
            }
            catch (Exception e)
            {
                Log.ErrorException($"Error updating misfired trigger: '{trig.Key}'", e);
                continue;
            }

            DateTimeOffset? nextTime = trig.GetNextFireTimeUtc();
            if (nextTime.HasValue && nextTime.Value < earliestNewTime)
            {
                earliestNewTime = nextTime.Value;
            }
        }

        return new RecoverMisfiredJobsResult(hasMoreMisfiredTriggers, misfiredTriggers.Count, earliestNewTime);
    }

    /// <summary>
    /// Recover triggers that have been stuck in the ACQUIRED state for longer than
    /// expected. This can happen when <see cref="Spi.IJobStore.ReleaseAcquiredTrigger"/>
    /// fails after <see cref="Spi.IJobStore.TriggersFired"/> fails, leaving the trigger
    /// in ACQUIRED state with no one to fire or release it.
    /// </summary>
    protected virtual async Task<int> RecoverStaleAcquiredTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        TimeSpan staleThreshold = StaleAcquiredTriggerThreshold;
        DateTimeOffset staleCutoff = SystemTime.UtcNow() - staleThreshold;

        IReadOnlyCollection<FiredTriggerRecord> firedTriggers = await Delegate.SelectInstancesFiredTriggerRecords(conn, InstanceId, cancellationToken).ConfigureAwait(false);

        int recoveredCount = 0;
        foreach (FiredTriggerRecord rec in firedTriggers)
        {
            // Use the later of scheduled fire time and acquisition time to avoid
            // premature recovery when IdleWaitTime is large (triggers are legitimately
            // ACQUIRED until their scheduled fire time arrives).
            DateTimeOffset effectiveTimestamp = rec.ScheduleTimestamp > rec.FireTimestamp
                ? rec.ScheduleTimestamp
                : rec.FireTimestamp;

            if (rec.FireInstanceState == StateAcquired && effectiveTimestamp < staleCutoff)
            {
                if (rec.TriggerKey is null || rec.FireInstanceId is null)
                {
                    Log.Warn($"Skipping stale acquired trigger recovery: invalid fired trigger record (TriggerKey: '{rec.TriggerKey}', FireInstanceId: '{rec.FireInstanceId}').");
                    continue;
                }

                try
                {
                    // The same release the scheduler thread would have made, had it not lost track of the
                    // reservation - including where the trigger goes back to. A reservation's fired row
                    // names no job, so the trigger's own row is asked for the key; a row that is gone is a
                    // trigger that was deleted, and the reservation is all that is left to clean up.
                    TriggerStatus? status = await Delegate.SelectTriggerStatus(conn, rec.TriggerKey, cancellationToken).ConfigureAwait(false);
                    if (status is null)
                    {
                        await Delegate.DeleteFiredTrigger(conn, rec.FireInstanceId, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // The reservation's scheduled time is the fire time it acquired, so the release moves
                        // the trigger only while that is still the stored one (#4349).
                        DateTimeOffset? nextFireTimeUtc = rec.ScheduleTimestamp > DateTimeOffset.MinValue
                            ? rec.ScheduleTimestamp
                            : null;
                        await ReleaseAcquiredTrigger(conn, rec.TriggerKey, status.JobKey, rec.FireInstanceId, nextFireTimeUtc, cancellationToken).ConfigureAwait(false);
                    }

                    recoveredCount++;
                }
                catch (Exception e)
                {
                    Log.ErrorException($"Error recovering stale acquired trigger '{rec.TriggerKey}'.", e);
                }
            }
        }

        if (recoveredCount > 0)
        {
            Log.Info($"Recovered {recoveredCount} trigger(s) stuck in ACQUIRED state (stale threshold: {staleThreshold}).");
        }

        return recoveredCount;
    }

    /// <summary>
    /// Pre-check (no lock required) to see if there are any fired trigger records in
    /// ACQUIRED state that have exceeded the stale threshold. Queries the same data as
    /// <see cref="RecoverStaleAcquiredTriggers"/> but only to decide whether to acquire
    /// the lock; the actual recovery re-queries under lock for correctness.
    /// </summary>
    private async Task<bool> HasStaleAcquiredTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset staleCutoff = SystemTime.UtcNow() - StaleAcquiredTriggerThreshold;

        IReadOnlyCollection<FiredTriggerRecord> firedTriggers = await Delegate.SelectInstancesFiredTriggerRecords(conn, InstanceId, cancellationToken).ConfigureAwait(false);

        foreach (FiredTriggerRecord rec in firedTriggers)
        {
            DateTimeOffset effectiveTimestamp = rec.ScheduleTimestamp > rec.FireTimestamp
                ? rec.ScheduleTimestamp
                : rec.FireTimestamp;

            if (rec.FireInstanceState == StateAcquired && effectiveTimestamp < staleCutoff)
            {
                return true;
            }
        }

        return false;
    }

    protected virtual async Task<bool> UpdateMisfiredTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newStateIfNotComplete,
        bool forceState,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var trig = (await RetrieveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false))!;

            DateTimeOffset misfireTime = SystemTime.UtcNow();
            if (MisfireThreshold > TimeSpan.Zero)
            {
                misfireTime = misfireTime.AddMilliseconds(-1*MisfireThreshold.TotalMilliseconds);
            }

            if (trig.GetNextFireTimeUtc().GetValueOrDefault() > misfireTime)
            {
                return false;
            }

            MisfireOutcome outcome = Delegate is INextVersionDelegate
                ? await DoUpdateOfMisfiredTriggerOptimized(conn, trig, newStateIfNotComplete, batchCalendarCache: null, cancellationToken).ConfigureAwait(false)
                : await DoUpdateOfMisfiredTrigger(conn, trig, forceState, newStateIfNotComplete, false, cancellationToken).ConfigureAwait(false);

            // Whether the row was written. A policy that threw short of the limit wrote nothing, and the
            // caller goes on as if the trigger had not misfired: a resume resumes it as it was, and a
            // completion lets go of it. One that reached the limit stored it ERROR (#4006).
            return outcome != MisfireOutcome.Failed;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException($"Couldn't update misfired trigger '{triggerKey}': {e.Message}", e);
        }
    }

    private async Task<MisfireOutcome> DoUpdateOfMisfiredTrigger(ConnectionAndTransactionHolder conn, IOperableTrigger trig,
        bool forceState, string newStateIfNotComplete, bool recovering, CancellationToken cancellationToken)
    {
        ICalendar? cal = null;
        if (trig.CalendarName != null)
        {
            cal = await RetrieveCalendar(conn, trig.CalendarName).ConfigureAwait(false);
        }

        await schedSignaler.NotifyTriggerListenersMisfired(trig).ConfigureAwait(false);

        MisfireOutcome? failed = await TryUpdateAfterMisfire(conn, trig, cal, cancellationToken).ConfigureAwait(false);
        if (failed.HasValue)
        {
            return failed.Value;
        }

        if (!trig.GetNextFireTimeUtc().HasValue)
        {
            await StoreTrigger(conn, trig, null, true, StateComplete, forceState, recovering).ConfigureAwait(false);
            await schedSignaler.NotifySchedulerListenersFinalized(trig).ConfigureAwait(false);
        }
        else
        {
            await StoreTrigger(conn, trig, null, true, newStateIfNotComplete, forceState, recovering).ConfigureAwait(false);
        }

        return MisfireOutcome.Applied;
    }

    /// <summary>
    /// Optimized misfire update path that bypasses the StoreTrigger method's unnecessary
    /// queries (existence check, pause-group checks, job retrieval, blocked-state check,
    /// trigger-type lookup). Safe when the caller already holds <c>LockTriggerAccess</c>
    /// and has determined the trigger's persisted state and corresponding
    /// <paramref name="newStateIfNotComplete"/> to use across the misfire update.
    /// This covers triggers found in WAITING state during batch recovery as well as
    /// single-trigger misfire handling in the acquisition and resume paths.
    /// </summary>
    private async Task<MisfireOutcome> DoUpdateOfMisfiredTriggerOptimized(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trig,
        string newStateIfNotComplete,
        Dictionary<string, ICalendar?>? batchCalendarCache,
        CancellationToken cancellationToken)
    {
        INextVersionDelegate nvd = (INextVersionDelegate) Delegate;

        // Calendar lookup with batch-local cache (when available).
        ICalendar? cal = null;
        if (trig.CalendarName != null)
        {
            if (batchCalendarCache == null || !batchCalendarCache.TryGetValue(trig.CalendarName, out cal))
            {
                cal = await RetrieveCalendar(conn, trig.CalendarName, cancellationToken).ConfigureAwait(false);
                if (batchCalendarCache != null)
                {
                    batchCalendarCache[trig.CalendarName] = cal;
                }
            }
        }

        await schedSignaler.NotifyTriggerListenersMisfired(trig).ConfigureAwait(false);

        DateTimeOffset? originalFireTime = trig.GetNextFireTimeUtc();
        DateTimeOffset policyStarted = SystemTime.UtcNow();

        MisfireOutcome? failed = await TryUpdateAfterMisfire(conn, trig, cal, cancellationToken).ConfigureAwait(false);
        if (failed.HasValue)
        {
            return failed.Value;
        }

        // Determine new state.
        string newState = trig.GetNextFireTimeUtc().HasValue ? newStateIfNotComplete : StateComplete;

        // Compute misfire-original-fire-time for "fire now" policies (folded into the single UPDATE).
        DateTimeOffset? misfireOrigFireTime = null;
        if (nvd.HasMisfireOriginalFireTimeColumn)
        {
            DateTimeOffset? newFireTime = trig.GetNextFireTimeUtc();
            if (originalFireTime.HasValue && newFireTime.HasValue
                && originalFireTime.Value != newFireTime.Value
                && AbstractTrigger.MisfirePolicyFiresNow(newFireTime.Value, policyStarted, SystemTime.UtcNow()))
            {
                misfireOrigFireTime = originalFireTime;
            }
        }

        // Single targeted UPDATE (1-2 DB round-trips) instead of StoreTrigger's 7-12.
        await nvd.UpdateMisfiredTrigger(conn, trig, newState, misfireOrigFireTime, cancellationToken).ConfigureAwait(false);

        if (!trig.GetNextFireTimeUtc().HasValue)
        {
            await schedSignaler.NotifySchedulerListenersFinalized(trig).ConfigureAwait(false);
        }

        return MisfireOutcome.Applied;
    }

    /// <summary>
    /// What handling one trigger's misfire came to (#4006).
    /// </summary>
    private enum MisfireOutcome
    {
        /// <summary>The misfire policy was applied and written.</summary>
        Applied,

        /// <summary>The policy threw short of the limit; nothing was written.</summary>
        Failed,

        /// <summary>The policy threw for the last time allowed, and the trigger was stored <c>ERROR</c>.</summary>
        StoredError
    }

    /// <summary>
    /// Applies the trigger's misfire policy, and settles a throw out of it — the trigger's calendar, or a
    /// trigger type Quartz did not write — as a failure of that trigger alone (#4006).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the policy is guarded: a database failure, reading the calendar included, propagates, so the
    /// caller's transaction rolls back and is retried as before.
    /// </para>
    /// <para>
    /// Nothing of a failed misfire is written: the row keeps its state and fire time, for the misfire
    /// handler to try again. The failure counts toward <see cref="MaxConsecutiveFireFailures" /> in the
    /// ledger a failed fire counts in, and the one that reaches it stores the trigger <c>ERROR</c> in the
    /// caller's transaction, which holds <c>TRIGGER_ACCESS</c>. As for a failed fire, nothing is raised to
    /// the listeners.
    /// </para>
    /// <para>
    /// The ledger moves only once that transaction has committed, because one that rolls back is retried
    /// and would meet the same throw again. It counts a misfire failure at most once per
    /// <see cref="MisfireThreshold" />: a backlog of misfires has the misfire handler pass every few
    /// milliseconds with this trigger first, and counted each time, a calendar that is briefly unreachable
    /// would park its trigger in a fraction of a second. A misfire applied ends the run.
    /// </para>
    /// <para>
    /// Nothing is counted when the transaction is the application's - an enlisted connection, or
    /// <see cref="JobStoreCMT" /> inside an ambient transaction - because what runs "after the commit"
    /// there runs when the store's part is done, before the application commits or rolls back. The
    /// failure is logged all the same.
    /// </para>
    /// </remarks>
    /// <returns><see langword="null" /> when the policy was applied; otherwise what the failure came to.</returns>
    private async Task<MisfireOutcome?> TryUpdateAfterMisfire(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trig,
        ICalendar? cal,
        CancellationToken cancellationToken)
    {
        TriggerKey triggerKey = trig.Key;
        DateTimeOffset? previousFireTime = trig.GetPreviousFireTimeUtc();
        try
        {
            trig.UpdateAfterMisfire(cal);

            if (!fireFailures.IsEmpty && DecidesOwnOutcome(conn))
            {
                conn.AfterCommit(() => fireFailures.Clear(triggerKey));
            }

            return null;
        }
        catch (Exception e)
        {
            Log.ErrorException($"Misfire handling of trigger {triggerKey} failed; the trigger is left as it was, to be handled again, and the rest goes on without it", e);
        }

        if (MaxConsecutiveFireFailures <= 0 || !DecidesOwnOutcome(conn))
        {
            return MisfireOutcome.Failed;
        }

        DateTimeOffset now = SystemTime.UtcNow();
        int? failures = fireFailures.MisfireFailuresWithOneMore(triggerKey, previousFireTime, now, MisfireThreshold);
        if (failures == null)
        {
            // Counted less than a misfire threshold ago.
            return MisfireOutcome.Failed;
        }

        if (failures.Value < MaxConsecutiveFireFailures)
        {
            conn.AfterCommit(() => fireFailures.RecordMisfireFailure(triggerKey, previousFireTime, now));
            return MisfireOutcome.Failed;
        }

        int parkedAfter = failures.Value;
        await Delegate.UpdateTriggerState(conn, triggerKey, StateError, cancellationToken).ConfigureAwait(false);
        conn.AfterCommit(() => fireFailures.Clear(triggerKey));
        conn.AfterCommit(() => Log.Error($"Trigger {triggerKey} failed to fire {parkedAfter} times in a row and is stored ERROR; ResetTriggerFromErrorState returns it once the cause is fixed"));

        return MisfireOutcome.StoredError;
    }

    /// <summary>
    /// Whether this unit of work's outcome is the store's to decide: it began the transaction itself, or
    /// has none and runs outside an ambient one, so each statement stands on its own.
    /// </summary>
    private static bool DecidesOwnOutcome(ConnectionAndTransactionHolder conn)
    {
        return conn.OwnsResources && (conn.Transaction != null || Transaction.Current == null);
    }

    /// <summary>
    /// Store the given <see cref="IJobDetail" /> and <see cref="IOperableTrigger" />.
    /// </summary>
    /// <param name="newJob">Job to be stored.</param>
    /// <param name="newTrigger">Trigger to be stored.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public Task StoreJobAndTrigger(
        IJobDetail newJob,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
        Task DoStore() => ExecuteInLock<object?>(LockOnInsert ? LockTriggerAccess : null, async conn =>
        {
            await StoreJob(conn, newJob, false, cancellationToken).ConfigureAwait(false);
            await StoreTrigger(conn, newTrigger, newJob, false, StateWaiting, false, false, cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.StoreJobAndTrigger,
            DoStore,
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.JobGroup, newJob.Key.Group);
                activity.AddTag(DiagnosticHeaders.JobName, newJob.Key.Name);
                activity.AddTag(DiagnosticHeaders.TriggerGroup, newTrigger.Key.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, newTrigger.Key.Name);
            });
#else
        return DoStore();
#endif
    }

    /// <summary>
    /// Returns true if the given JobGroup is paused.
    /// </summary>
    /// <param name="groupName"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    public Task<bool> IsJobGroupPaused(
        string groupName,
        CancellationToken cancellationToken = default)
    {
        // The ADO.NET store does not persist paused job group state.
        // PauseJobs() only pauses individual triggers of jobs in the group
        // without recording the job group itself as paused.
        return Task.FromResult(false);
    }

    /// <summary>
    /// Returns true if the given TriggerGroup is paused.
    /// </summary>
    /// <param name="groupName"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    public Task<bool> IsTriggerGroupPaused(
        string groupName,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => IsTriggerGroupPaused(conn, groupName, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Returns true if the given TriggerGroup is paused.
    /// </summary>
    public virtual async Task<bool> IsTriggerGroupPaused(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.IsTriggerGroupPaused(conn, groupName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't determine if trigger group '" + groupName + "' is paused: " + e.Message, e);
        }
    }

    /// <summary>
    /// Stores the given <see cref="IJobDetail" />.
    /// </summary>
    /// <param name="newJob">The <see cref="IJobDetail" /> to be stored.</param>
    /// <param name="replaceExisting">
    /// If <see langword="true" />, any <see cref="IJob" /> existing in the
    /// <see cref="IJobStore" /> with the same name &amp; group should be over-written.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public Task StoreJob(
        IJobDetail newJob,
        bool replaceExisting,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.StoreJob,
            () => ExecuteInLock(
                LockOnInsert || replaceExisting ? LockTriggerAccess : null,
                conn => StoreJob(conn, newJob, replaceExisting, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.JobGroup, newJob.Key.Group);
                activity.AddTag(DiagnosticHeaders.JobName, newJob.Key.Name);
            });
#else
        return ExecuteInLock(
            LockOnInsert || replaceExisting ? LockTriggerAccess : null,
            conn => StoreJob(conn, newJob, replaceExisting, cancellationToken),
            cancellationToken);
#endif
    }

    /// <summary> <para>
    /// Insert or update a job.
    /// </para>
    /// </summary>
    protected virtual async Task StoreJob(
        ConnectionAndTransactionHolder conn,
        IJobDetail newJob,
        bool replaceExisting,
        CancellationToken cancellationToken = default)
    {
        bool existingJob = await JobExists(conn, newJob.Key, cancellationToken).ConfigureAwait(false);
        try
        {
            if (existingJob)
            {
                if (!replaceExisting)
                {
                    throw new ObjectAlreadyExistsException(newJob);
                }
                if (await Delegate.UpdateJobDetail(conn, newJob, cancellationToken).ConfigureAwait(false) > 0)
                {
                    return;
                }
            }
            if (await Delegate.InsertJobDetail(conn, newJob, cancellationToken).ConfigureAwait(false) < 1)
            {
                throw new JobPersistenceException("Couldn't store job. Insert failed.");
            }
        }
        catch (IOException e)
        {
            throw new JobPersistenceException("Couldn't store job: " + e.Message, e);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't store job: " + e.Message, e);
        }
    }

    /// <summary>
    /// Check existence of a given job.
    /// </summary>
    protected virtual async Task<bool> JobExists(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.JobExists(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't determine job existence (" + jobKey + "): " + e.Message, e);
        }
    }

    /// <summary>
    /// Store the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="newTrigger">The <see cref="ITrigger" /> to be stored.</param>
    /// <param name="replaceExisting">
    /// If <see langword="true" />, any <see cref="ITrigger" /> existing in
    /// the <see cref="IJobStore" /> with the same name &amp; group should
    /// be over-written.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ObjectAlreadyExistsException">
    /// if a <see cref="ITrigger" /> with the same name/group already
    /// exists, and replaceExisting is set to false.
    /// </exception>
    public Task StoreTrigger(
        IOperableTrigger newTrigger,
        bool replaceExisting,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.StoreTrigger,
            () => ExecuteInLock(
                LockOnInsert || replaceExisting ? LockTriggerAccess : null,
                conn => StoreTriggerForCaller(conn, newTrigger, null, replaceExisting, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, newTrigger.Key.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, newTrigger.Key.Name);
            });
#else
        return ExecuteInLock(
            LockOnInsert || replaceExisting ? LockTriggerAccess : null,
            conn => StoreTriggerForCaller(conn, newTrigger, null, replaceExisting, cancellationToken),
            cancellationToken);
#endif
    }

    /// <summary>
    /// Stores a trigger a caller of the store hands it and, when the caller lets it replace one stored under
    /// the same key, cancels the reservations of the trigger it writes over (#4323).
    /// </summary>
    /// <remarks>
    /// A replace by key that writes the row over rather than deleting it — a schedule call told to replace
    /// what is stored — is a replace all the same: a node holding an acquisition of the trigger as it was
    /// does not fire it, and its release leaves the row alone; see <see cref="CancelReservations" />. Only
    /// the callers' writes come through here. The store's own writes of a trigger it holds — a fire, a
    /// misfire, a calendar's new fire times — keep the trigger's reservations: a fire whose stored next fire
    /// time moved under it answers "not fired" in <see cref="TriggerFired" />, and the trigger is acquired
    /// again for its new time.
    /// </remarks>
    private async Task StoreTriggerForCaller(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger newTrigger,
        IJobDetail? job,
        bool replaceExisting,
        CancellationToken cancellationToken)
    {
        await StoreTrigger(conn, newTrigger, job, replaceExisting, StateWaiting, false, false, cancellationToken).ConfigureAwait(false);

        if (replaceExisting)
        {
            // After the row's write, as in ReplaceTrigger.
            await CancelReservations(conn, newTrigger.Key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Insert or update a trigger.
    /// </summary>
    protected virtual async Task StoreTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger newTrigger,
        IJobDetail? job,
        bool replaceExisting,
        string state,
        bool forceState,
        bool recovering,
        CancellationToken cancellationToken = default)
    {
        bool existingTrigger = await TriggerExists(conn, newTrigger.Key, cancellationToken).ConfigureAwait(false);

        if (existingTrigger && !replaceExisting)
        {
            throw new ObjectAlreadyExistsException(newTrigger);
        }

        try
        {
            if (!forceState)
            {
                bool shouldBepaused = await Delegate.IsTriggerGroupPaused(conn, newTrigger.Key.Group, cancellationToken).ConfigureAwait(false);

                if (!shouldBepaused)
                {
                    shouldBepaused = await Delegate.IsTriggerGroupPaused(conn, AllGroupsPaused, cancellationToken).ConfigureAwait(false);

                    if (shouldBepaused)
                    {
                        await Delegate.InsertPausedTriggerGroup(conn, newTrigger.Key.Group, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (shouldBepaused &&
                    (state.Equals(StateWaiting) || state.Equals(StateAcquired)))
                {
                    state = StatePaused;
                }
            }

            if (job == null)
            {
                job = await RetrieveJob(conn, newTrigger.JobKey, cancellationToken).ConfigureAwait(false);
            }
            if (job == null)
            {
                throw new JobPersistenceException($"The job ({newTrigger.JobKey}) referenced by the trigger does not exist.");
            }
            if (job.ConcurrentExecutionDisallowed && !recovering)
            {
                state = await CheckBlockedState(conn, job.Key, state, cancellationToken).ConfigureAwait(false);
            }
            if (existingTrigger)
            {
                // Preserve PreviousFireTimeUtc from the existing trigger when replacing,
                // so that context.PreviousFireTimeUtc is not lost on application restart (#1834)
                if (newTrigger.GetPreviousFireTimeUtc() is null)
                {
                    IOperableTrigger? existingTrig = await Delegate.SelectTrigger(conn, newTrigger.Key, cancellationToken).ConfigureAwait(false);
                    var prevFireTime = existingTrig?.GetPreviousFireTimeUtc();
                    if (prevFireTime is not null)
                    {
                        newTrigger.SetPreviousFireTimeUtc(prevFireTime);
                    }
                }

                await Delegate.UpdateTrigger(conn, newTrigger, state, job, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Delegate.InsertTrigger(conn, newTrigger, state, job, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            string message = $"Couldn't store trigger '{newTrigger.Key}' for '{newTrigger.JobKey}' job: {e.Message}";
            throw new JobPersistenceException(message, e);
        }
    }

    /// <summary>
    /// Check existence of a given trigger.
    /// </summary>
    protected virtual async Task<bool> TriggerExists(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.TriggerExists(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't determine trigger existence (" + triggerKey + "): " + e.Message, e);
        }
    }

    /// <summary>
    /// Remove (delete) the <see cref="IJob" /> with the given
    /// name, and any <see cref="ITrigger" /> s that reference
    /// it.
    /// </summary>
    ///
    /// <remarks>
    /// If removal of the <see cref="IJob" /> results in an empty group, the
    /// group should be removed from the <see cref="IJobStore" />'s list of
    /// known group names.
    /// </remarks>
    /// <returns>
    /// <see langword="true" /> if a <see cref="IJob" /> with the given name &amp;
    /// group was found and removed from the store.
    /// </returns>
    public Task<bool> RemoveJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.RemoveJob,
            () => ExecuteInLock(LockTriggerAccess, conn => RemoveJob(conn, jobKey, true, cancellationToken), cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.JobGroup, jobKey.Group);
                activity.AddTag(DiagnosticHeaders.JobName, jobKey.Name);
            });
#else
        return ExecuteInLock(LockTriggerAccess, conn => RemoveJob(conn, jobKey, true, cancellationToken), cancellationToken);
#endif
    }

    protected virtual async Task<bool> RemoveJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        bool activeDeleteSafe,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var jobTriggers = await Delegate.SelectTriggerNamesForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);

            foreach (TriggerKey jobTrigger in jobTriggers)
            {
                await DeleteTriggerAndChildren(conn, jobTrigger, cancellationToken).ConfigureAwait(false);
            }

            return await DeleteJobAndChildren(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't remove job: " + e.Message, e);
        }
    }

    public Task<bool> RemoveJobs(
        IReadOnlyCollection<JobKey> jobKeys,
        CancellationToken cancellationToken = default)
    {
        Task<bool> DoRemoveJobs() => ExecuteInLock(
            LockTriggerAccess, async conn =>
            {
                bool allFound = true;

                // TODO: make this more efficient with a true bulk operation...
                foreach (JobKey jobKey in jobKeys)
                {
                    allFound = await RemoveJob(conn, jobKey, true, cancellationToken).ConfigureAwait(false) && allFound;
                }

                return allFound;
            }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(OperationName.JobStore.RemoveJobs, DoRemoveJobs);
#else
        return DoRemoveJobs();
#endif
    }

    public Task<bool> RemoveTriggers(
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        Task<bool> DoRemoveTriggers() => ExecuteInLock(
            LockTriggerAccess,
            async conn =>
            {
                bool allFound = true;

                // TODO: make this more efficient with a true bulk operation...
                foreach (TriggerKey triggerKey in triggerKeys)
                {
                    allFound = await RemoveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false) && allFound;
                }

                return allFound;
            }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(OperationName.JobStore.RemoveTriggers, DoRemoveTriggers);
#else
        return DoRemoveTriggers();
#endif
    }

    public Task StoreJobsAndTriggers(
        IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>> triggersAndJobs,
        bool replace,
        CancellationToken cancellationToken = default)
    {
        Task DoStoreJobsAndTriggers() => ExecuteInLock(
            LockOnInsert || replace ? LockTriggerAccess : null, async conn =>
            {
                // TODO: make this more efficient with a true bulk operation...
                foreach (var pair in triggersAndJobs)
                {
                    var job = pair.Key;
                    var triggers = pair.Value;
                    await StoreJob(conn, job, replace, cancellationToken).ConfigureAwait(false);
                    foreach (var trigger in triggers)
                    {
                        await StoreTriggerForCaller(conn, (IOperableTrigger) trigger, job, replace, cancellationToken).ConfigureAwait(false);
                    }
                }
            }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(OperationName.JobStore.StoreJobsAndTriggers, DoStoreJobsAndTriggers);
#else
        return DoStoreJobsAndTriggers();
#endif
    }

    /// <summary>
    /// Delete a job and its listeners.
    /// </summary>
    /// <seealso cref="JobStoreSupport.RemoveJob(ConnectionAndTransactionHolder, JobKey, bool, CancellationToken)" />
    /// <seealso cref="RemoveTrigger(ConnectionAndTransactionHolder, TriggerKey, IJobDetail, CancellationToken)" />
    private async Task<bool> DeleteJobAndChildren(
        ConnectionAndTransactionHolder conn,
        JobKey key,
        CancellationToken cancellationToken)
    {
        // Clean up any fired trigger records referencing this job to prevent
        // orphaned EXECUTING rows that block re-creation of the same job (#1696)
        if (Delegate is INextVersionDelegate nextVersionDelegate)
        {
            await nextVersionDelegate.DeleteFiredTriggers(conn, key, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            IReadOnlyCollection<FiredTriggerRecord> firedTriggers = await Delegate.SelectFiredTriggerRecordsByJob(conn, key.Name, key.Group, cancellationToken).ConfigureAwait(false);
            foreach (FiredTriggerRecord rec in firedTriggers)
            {
                await Delegate.DeleteFiredTrigger(conn, rec.FireInstanceId!, cancellationToken).ConfigureAwait(false);
            }
        }

        return await Delegate.DeleteJobDetail(conn, key, cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// Delete a trigger, its listeners, its Simple/Cron/BLOB sub-table entry, and the fired-trigger rows
    /// of its executions.
    /// </summary>
    /// <remarks>
    /// The fired rows go because this is a removal: an execution whose trigger was deliberately
    /// unscheduled is not one to bring back as a recovery run (#744), and a recovery trigger built from a
    /// row whose trigger is gone would have no job data to copy (#2083). A <em>replacement</em> is the
    /// other case and does not come through here — see
    /// <see cref="ReplaceTrigger(ConnectionAndTransactionHolder, TriggerKey, IOperableTrigger, CancellationToken)" />.
    /// </remarks>
    /// <seealso cref="RemoveJob(ConnectionAndTransactionHolder, JobKey, bool, CancellationToken)" />
    /// <seealso cref="RemoveTrigger(ConnectionAndTransactionHolder, TriggerKey, IJobDetail, CancellationToken)" />
    private async Task<bool> DeleteTriggerAndChildren(
        ConnectionAndTransactionHolder conn,
        TriggerKey key,
        CancellationToken cancellationToken)
    {
        if (Delegate is INextVersionDelegate nextVersionDelegate)
        {
            await nextVersionDelegate.DeleteFiredTriggers(conn, key, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var firedTriggers = await Delegate.SelectFiredTriggerRecords(conn, key.Name, key.Group, cancellationToken).ConfigureAwait(false);
            foreach (FiredTriggerRecord rec in firedTriggers)
            {
                await Delegate.DeleteFiredTrigger(conn, rec.FireInstanceId!, cancellationToken).ConfigureAwait(false);
            }
        }

        return await Delegate.DeleteTrigger(conn, key, cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// Retrieve the <see cref="IJobDetail" /> for the given
    /// <see cref="IJob" />.
    /// </summary>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The desired <see cref="IJob" />, or null if there is no match.</returns>
    public Task<IJobDetail?> RetrieveJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => RetrieveJob(conn, jobKey, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IJobDetail?> RetrieveJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var job = await Delegate.SelectJobDetail(conn, jobKey, TypeLoadHelper, cancellationToken).ConfigureAwait(false);
            return job;
        }
        catch (TypeLoadException e)
        {
            throw new JobPersistenceException("Couldn't retrieve job because a required type was not found: " + e.Message, e);
        }
        catch (IOException e)
        {
            throw new JobPersistenceException("Couldn't retrieve job because the BLOB couldn't be deserialized: " + e.Message, e);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't retrieve job: " + e.Message, e);
        }
    }

    /// <summary>
    /// Remove (delete) the <see cref="ITrigger" /> with the
    /// given name.
    /// </summary>
    ///
    /// <remarks>
    /// <para>
    /// If removal of the <see cref="ITrigger" /> results in an empty group, the
    /// group should be removed from the <see cref="IJobStore" />'s list of
    /// known group names.
    /// </para>
    ///
    /// <para>
    /// If removal of the <see cref="ITrigger" /> results in an 'orphaned' <see cref="IJob" />
    /// that is not 'durable', then the <see cref="IJob" /> should be deleted
    /// also.
    /// </para>
    /// </remarks>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// <see langword="true" /> if a <see cref="ITrigger" /> with the given
    /// name &amp; group was found and removed from the store.
    ///</returns>
    public Task<bool> RemoveTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.RemoveTrigger,
            () => ExecuteInLock(
                LockTriggerAccess,
                conn => RemoveTrigger(conn, triggerKey, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(
            LockTriggerAccess,
            conn => RemoveTrigger(conn, triggerKey, cancellationToken),
            cancellationToken);
#endif
    }

    protected virtual Task<bool> RemoveTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        return RemoveTrigger(conn, triggerKey, null, cancellationToken);
    }

    protected virtual async Task<bool> RemoveTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        IJobDetail? job,
        CancellationToken cancellationToken = default)
    {
        bool removedTrigger;
        try
        {
            // this must be called before we delete the trigger, obviously
            // we use fault tolerant type loading as we only want to delete things
            if (job == null)
            {
                job = await Delegate.SelectJobForTrigger(conn, triggerKey, new NullJobTypeLoader(), false, cancellationToken).ConfigureAwait(false);
            }

            removedTrigger = await DeleteTriggerAndChildren(conn, triggerKey, cancellationToken).ConfigureAwait(false);

            if (null != job && !job.Durable)
            {
                int numTriggers = await Delegate.SelectNumTriggersForJob(conn, job.Key, cancellationToken).ConfigureAwait(false);
                if (numTriggers == 0)
                {
                    // Don't call RemoveJob() because we don't want to check for
                    // triggers again.
                    if (await DeleteJobAndChildren(conn, job.Key, cancellationToken).ConfigureAwait(false))
                    {
                        await schedSignaler.NotifySchedulerListenersJobDeleted(job.Key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't remove trigger: " + e.Message, e);
        }

        return removedTrigger;
    }

    private sealed class NullJobTypeLoader : ITypeLoadHelper
    {
        public void Initialize()
        {
        }

        public Type? LoadType(string? name)
        {
            return null;
        }
    }

    /// <see cref="IJobStore.ReplaceTrigger(TriggerKey, IOperableTrigger, CancellationToken)" />
    public Task<bool> ReplaceTrigger(
        TriggerKey triggerKey,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ReplaceTrigger,
            () => ExecuteInLock(LockTriggerAccess,
                conn => ReplaceTrigger(conn, triggerKey, newTrigger, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(LockTriggerAccess,
            conn => ReplaceTrigger(conn, triggerKey, newTrigger, cancellationToken),
            cancellationToken);
#endif
    }

    /// <summary>
    /// Deletes the trigger row and stores the replacement, leaving the fired-trigger rows of the old
    /// trigger's executions alone and cancelling its reservations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reservation is an acquisition of the trigger as it was, held by a node until its fire time, and
    /// is deleted: the node holding it does not fire it, and its release moves nothing (#4323). See
    /// <see cref="CancelReservations" />.
    /// </para>
    /// <para>
    /// A replacement is not a removal. The trigger keeps its identity and its job, so an execution the
    /// row records is still one to finish — its completion deletes the row by fire instance id — or, if
    /// the node running it died, one to recover. Deleting the rows here is what #3759 was: an application
    /// that declares its triggers through <c>AddTrigger</c> has them re-applied as a reschedule every time
    /// it starts, before recovery has read a row of the run the kill interrupted, so a job that asked to
    /// be recovered never was. Only <see cref="DeleteTriggerAndChildren" /> deletes them.
    /// </para>
    /// <para>
    /// The kept row is a row the store reads: the replacement of a trigger whose job disallows concurrent
    /// execution is stored <c>BLOCKED</c> behind an execution still in flight, as any trigger of that job
    /// is, and is released by the execution's completion or by recovery — where deleting the row would
    /// have let it fire alongside the execution it could not see.
    /// </para>
    /// </remarks>
    protected virtual async Task<bool> ReplaceTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // this must be called before we delete the trigger, obviously
            //
            // The class is not resolved: rescheduling is an editing operation, and an administration
            // node that cannot load the job's assembly must be able to do it (#3705). What the
            // replacement needs from the job is its key, its durability and its two attribute flags,
            // and all four come from the row.
            var job = await Delegate.SelectJobForTrigger(conn, triggerKey, TypeLoadHelper, loadJobType: false, cancellationToken).ConfigureAwait(false);

            if (job == null)
            {
                return false;
            }

            if (!newTrigger.JobKey.Equals(job.Key))
            {
                throw new JobPersistenceException("New trigger is not related to the same job as the old trigger.");
            }

            // Read before the row goes: a declared trigger re-applied at a start keeps the pause the row has
            // (#4128), stored paused rather than waiting and paused-blocked if its job is running, is held to
            // the row it was worked out from, and leaves a row it describes exactly as it is (#4324). Any other
            // replace decides the state afresh.
            ReapplyOutcome reapply = await DecideReapply(conn, triggerKey, newTrigger, cancellationToken).ConfigureAwait(false);
            if (reapply == ReapplyOutcome.KeepRow)
            {
                return true;
            }

            if (reapply == ReapplyOutcome.RowMoved)
            {
                return false;
            }

            string state = reapply == ReapplyOutcome.ReplaceKeepingPause ? StatePaused : StateWaiting;

            bool removedTrigger = await Delegate.DeleteTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false) > 0;

            // The acquisitions of the trigger being replaced are of a trigger that is no longer stored: a node
            // holding one does not fire it, and its release leaves alone the row it no longer holds (#4323).
            // The rows of its executions stay, for their completions and for recovery.
            await CancelReservations(conn, triggerKey, cancellationToken).ConfigureAwait(false);

            await StoreTrigger(conn, newTrigger, job, false, state, false, false, cancellationToken).ConfigureAwait(false);

            return removedTrigger;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't replace trigger: " + e.Message, e);
        }
    }

    /// <summary>
    /// What a replace does with the row it replaces: replace it, keeping its pause or not, leave it as it
    /// is, or leave it because it moved since the replacement was worked out from it.
    /// </summary>
    private enum ReapplyOutcome
    {
        /// <summary>The row is replaced, and the replacement's state decided afresh.</summary>
        Replace,

        /// <summary>The row is replaced, and the replacement stored paused, as the row is (#4128).</summary>
        ReplaceKeepingPause,

        /// <summary>The row is the replacement already, and is left as it is.</summary>
        KeepRow,

        /// <summary>The row moved since the replacement was worked out from it, and nothing is replaced.</summary>
        RowMoved,
    }

    /// <summary>
    /// Decides, in the replace's own transaction and under <c>TRIGGER_ACCESS</c>, what a declared trigger
    /// the scheduling-data processor re-applies at a start does with the row it replaces.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The pause</b> (#4128): a redeploy does not resume a trigger an operator paused. The replacement is
    /// stored paused.
    /// </para>
    /// <para>
    /// <b>The row as read</b> (#4324): the processor read the trigger outside the lock and worked the
    /// replacement's fire times and count out from that read. A row that has fired since, on another node,
    /// is left as that firing left it and the replace answers that it replaced nothing; the processor reads
    /// the trigger again. Without that, the replace put back the fire time that had just run, and it ran a
    /// second time. The row's lock is taken before it is read, so an acquisition made without
    /// <c>TRIGGER_ACCESS</c> cannot move it between this read and the write that follows.
    /// </para>
    /// <para>
    /// <b>The same trigger again</b> (#4324): a replacement that would be stored as exactly the row it
    /// replaces — the same definition, fire times and count, which re-applying an unchanged declaration
    /// with relative scheduling works out — leaves the row as it is, its state included, so that an
    /// acquisition of it stays valid. A row in <c>ERROR</c> or <c>COMPLETE</c> is stored afresh all the same.
    /// </para>
    /// <para>
    /// Any other replace decides the state afresh, and overwrites whatever the row holds.
    /// </para>
    /// </remarks>
    private async Task<ReapplyOutcome> DecideReapply(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        IOperableTrigger newTrigger,
        CancellationToken cancellationToken)
    {
        if (newTrigger is not AbstractTrigger { KeepsPauseOnReplace: true } reapplied)
        {
            return ReapplyOutcome.Replace;
        }

        if (Delegate is StdAdoDelegate std)
        {
            // The statement the commit check writes the row with: it changes nothing and takes the row's lock.
            await std.SettleTriggerRow(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }

        string state = await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        bool keepsState = AbstractTrigger.KeepsStateWhenReappliedUnchanged(state);
        if (reapplied.ReplacesRunStateAsRead is not null || keepsState)
        {
            IOperableTrigger? stored = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                // Gone since the job was read: there is no trigger to replace.
                return ReapplyOutcome.RowMoved;
            }

            if (reapplied.ReplacesRunStateAsRead is { } asRead && !asRead.StillDescribes(stored))
            {
                return ReapplyOutcome.RowMoved;
            }

            if (keepsState && stored is AbstractTrigger storedTrigger && reapplied.DescribesSameTriggerAs(storedTrigger))
            {
                return ReapplyOutcome.KeepRow;
            }
        }

        return state == StatePaused || state == StatePausedBlocked ? ReapplyOutcome.ReplaceKeepingPause : ReapplyOutcome.Replace;
    }

    /// <summary>
    /// Deletes the <c>ACQUIRED</c> fired-trigger rows of a trigger whose definition is being replaced: the
    /// reservations of acquisitions made of the trigger as it was (#4323).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A node acquires a trigger ahead of its fire time and holds a copy of it until then. Replaced in the
    /// meantime, the trigger is not the one that copy describes, and another node may acquire the
    /// replacement for its own fire time. A fire of the copy checks its reservation, which is gone, and
    /// answers that it did not fire; its release finds no row of its own and moves nothing.
    /// </para>
    /// <para>
    /// An <c>ACQUIRED</c> row is a reservation, not an execution. Recovery reads the rows of executions,
    /// which a replace keeps (#3759); of a reservation it would only have moved the trigger back to
    /// <c>WAITING</c>, which a replace stores it in anyway. A read and a delete per reservation, through
    /// members any delegate has. Called once the trigger's row is written, so that a replace takes the row
    /// before its reservations, the order 4.x keeps for its rounds that fire without <c>TRIGGER_ACCESS</c>.
    /// </para>
    /// </remarks>
    private async Task CancelReservations(ConnectionAndTransactionHolder conn, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        IReadOnlyCollection<FiredTriggerRecord> rows = await Delegate.SelectFiredTriggerRecords(conn, triggerKey.Name, triggerKey.Group, cancellationToken).ConfigureAwait(false);
        foreach (FiredTriggerRecord row in rows)
        {
            if (StateAcquired.Equals(row.FireInstanceState))
            {
                await Delegate.DeleteFiredTrigger(conn, row.FireInstanceId!, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Task<bool> UpdateTriggerDetails(
        TriggerKey triggerKey,
        TriggerDetailsUpdate update,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.UpdateTriggerDetails,
            () => ExecuteInLock(
                LockTriggerAccess,
                conn => UpdateTriggerDetails(conn, triggerKey, update, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(
            LockTriggerAccess,
            conn => UpdateTriggerDetails(conn, triggerKey, update, cancellationToken),
            cancellationToken);
#endif
    }

    protected virtual async Task<bool> UpdateTriggerDetails(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        TriggerDetailsUpdate update,
        CancellationToken cancellationToken = default)
    {
        try
        {
            IOperableTrigger? existing = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                return false;
            }

            if (!update.HasDescription && !update.HasPriority && !update.HasJobDataMap
                && !update.HasCalendarName && !update.HasMisfireInstruction && !update.HasPreferredNode)
            {
                return true;
            }

            if (update.HasCalendarName && update.CalendarName is not null)
            {
                bool calExists = await CalendarExists(conn, update.CalendarName, cancellationToken).ConfigureAwait(false);
                if (!calExists)
                {
                    throw new JobPersistenceException($"Calendar '{update.CalendarName}' does not exist.");
                }
            }

            if (update.HasDescription)
            {
                existing.Description = update.Description;
            }

            if (update.HasPriority)
            {
                existing.Priority = update.Priority;
            }

            if (update.HasJobDataMap)
            {
                JobDataMap newMap = new JobDataMap();
                if (update.JobDataMap is { Count: > 0 })
                {
                    newMap.PutAll(update.JobDataMap);
                }

                // Force dirty flag so Delegate.UpdateTrigger writes the BLOB
                newMap.Put(SchedulerConstants.ForceJobDataMapDirty, true);
                newMap.Remove(SchedulerConstants.ForceJobDataMapDirty);

                existing.JobDataMap = newMap;
            }

            if (update.HasCalendarName)
            {
                existing.CalendarName = update.CalendarName;
            }

            if (update.HasMisfireInstruction)
            {
                existing.MisfireInstruction = update.MisfireInstruction;
            }

            if (update.HasPreferredNode && existing is INextVersionTrigger nvtUpdate)
            {
                if (nextVersionDelegate is not { HasPreferredNodeColumn: true })
                {
                    // Degrade gracefully (consistent with EXECUTION_GROUP and RAMJobStore): apply
                    // the other requested changes rather than throwing and losing them. The pin
                    // change cannot be persisted without the column, so warn and skip only it.
                    Log.Warn($"Preferred node change for trigger '{triggerKey}' was not persisted because the PREFERRED_NODE column does not exist in the triggers table. Run the schema migration to enable node affinity. Other requested changes were still applied.");
                }
                else
                {
                    nvtUpdate.PreferredNode = update.PreferredNode;
                }
            }

            string state = await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            // Not resolved, for the reason ReplaceTrigger does not resolve it: editing a trigger is
            // something a process without the job's assembly is entitled to do, and the flags the
            // write needs are columns rather than attributes.
            IJobDetail? job = await Delegate.SelectJobForTrigger(conn, triggerKey, TypeLoadHelper, loadJobType: false, cancellationToken).ConfigureAwait(false);

            if (job is null)
            {
                throw new JobPersistenceException($"The job referenced by trigger '{triggerKey}' does not exist.");
            }

            await Delegate.UpdateTrigger(conn, existing, state, job, cancellationToken).ConfigureAwait(false);

            return true;
        }
        catch (Exception e) when (e is not JobPersistenceException)
        {
            throw new JobPersistenceException($"Couldn't update trigger details for '{triggerKey}': {e.Message}", e);
        }
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The desired <see cref="ITrigger" />, or null if there is no match.</returns>
    public Task<IOperableTrigger?> RetrieveTrigger(TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => RetrieveTrigger(conn, triggerKey, cancellationToken),
            cancellationToken);
    }

    protected virtual async Task<IOperableTrigger?> RetrieveTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var trigger = await Delegate.SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            return trigger;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't retrieve trigger: " + e.Message, e);
        }
    }

    /// <summary>
    /// Whether a failure to read a stored trigger is its row's own, which reading that row again meets again,
    /// rather than the database's.
    /// </summary>
    /// <remarks>
    /// A row that cannot be turned back into a trigger fails on this side of the connection: a cron
    /// expression the parser refuses, a job data map that does not deserialize, a type with no persistence
    /// delegate. A failure that carries a <see cref="DbException" /> anywhere in its chain, a transient one
    /// and a cancellation are the database's or the caller's, and are left to fail the operation as before.
    /// </remarks>
    private bool IsUnreadableRow(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return false;
        }

        for (Exception? cause = exception; cause != null; cause = cause.InnerException)
        {
            if (cause is DbException)
            {
                return false;
            }
        }

        return !IsTransient(exception);
    }

    /// <summary>
    /// Stores <c>ERROR</c> a trigger whose row cannot be turned back into a trigger, from the state its reader
    /// holds it in, so that it stops failing every read that meets it.
    /// </summary>
    /// <remarks>
    /// One such row failed every acquisition round once it was due, since it is first in fire-time order on
    /// every round, and so no trigger fired at all; a serial job's completion that met it was retried for
    /// ever. Parked, it costs its own trigger, which <see cref="IScheduler.ResetTriggerFromErrorState" />
    /// returns once its row is fixed. A row that has left <paramref name="heldIn" /> meanwhile is left as it
    /// is: another node moved it.
    /// </remarks>
    /// <returns>
    /// Whether the read may go on without the trigger: <see langword="false" /> when the park itself failed,
    /// and the caller's failure stands as it did before.
    /// </returns>
    private async Task<bool> TryParkUnreadableTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string heldIn,
        Exception reason,
        CancellationToken cancellationToken)
    {
        int updated;
        try
        {
            updated = await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, StateError, heldIn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.ErrorException("Unable to set trigger state to ERROR.", e);
            return false;
        }

        if (updated > 0)
        {
            Log.ErrorException($"The stored row of trigger '{triggerKey}' cannot be read back into a trigger and is stored ERROR, so the other triggers go on firing; ResetTriggerFromErrorState returns it once its row is fixed.", reason);
        }

        return true;
    }

    /// <summary>
    /// Get the current state of the identified <see cref="ITrigger" />.
    /// </summary>
    /// <seealso cref="TriggerState.Normal" />
    /// <seealso cref="TriggerState.Paused" />
    /// <seealso cref="TriggerState.Complete" />
    /// <seealso cref="TriggerState.Error" />
    /// <seealso cref="TriggerState.None" />
    public Task<TriggerState> GetTriggerState(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetTriggerState(conn, triggerKey, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Gets the state of the trigger.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    protected virtual async Task<TriggerState> GetTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string ts = await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false);

            if (ts == null)
            {
                return TriggerState.None;
            }

            if (ts.Equals(StateDeleted))
            {
                return TriggerState.None;
            }

            if (ts.Equals(StateComplete))
            {
                if (await IsTriggerCurrentlyExecuting(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                {
                    return TriggerState.Blocked;
                }
                return TriggerState.Complete;
            }

            if (ts.Equals(StatePaused))
            {
                return TriggerState.Paused;
            }

            if (ts.Equals(StatePausedBlocked))
            {
                return TriggerState.Paused;
            }

            if (ts.Equals(StateError))
            {
                return TriggerState.Error;
            }

            if (ts.Equals(StateBlocked))
            {
                return TriggerState.Blocked;
            }

            return TriggerState.Normal;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't determine state of trigger (" + triggerKey + "): " + e.Message, e);
        }
    }

    public Task ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ResetTriggerFromErrorState,
            () => ExecuteInLock(
                LockTriggerAccess,
                conn => ResetTriggerFromErrorState(conn, triggerKey, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(
            LockTriggerAccess,
            conn => ResetTriggerFromErrorState(conn, triggerKey, cancellationToken),
            cancellationToken);
#endif
    }

    private async Task ResetTriggerFromErrorState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var newState = StateWaiting;

            if (await Delegate.IsTriggerGroupPaused(conn, triggerKey.Group, cancellationToken).ConfigureAwait(false))
            {
                newState = StatePaused;
            }

            await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, newState, StateError, cancellationToken).ConfigureAwait(false);

            Log.Info($"Trigger {triggerKey} reset from ERROR state to: {newState}");
        }
        catch (Exception e)
        {
            throw new JobPersistenceException($"Couldn't reset from error state of trigger ({triggerKey}): {e.Message}", e);
        }
    }

    /// <summary>
    /// Store the given <see cref="ICalendar" />.
    /// </summary>
    /// <param name="calName">The name of the calendar.</param>
    /// <param name="calendar">The <see cref="ICalendar" /> to be stored.</param>
    /// <param name="replaceExisting">
    /// If <see langword="true" />, any <see cref="ICalendar" /> existing
    /// in the <see cref="IJobStore" /> with the same name &amp; group
    /// should be over-written.
    /// </param>
    /// <param name="updateTriggers"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ObjectAlreadyExistsException">
    ///           if a <see cref="ICalendar" /> with the same name already
    ///           exists, and replaceExisting is set to false.
    /// </exception>
    public Task StoreCalendar(
        string calName,
        ICalendar calendar,
        bool replaceExisting,
        bool updateTriggers,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.StoreCalendar,
            () => ExecuteInLock(
                LockOnInsert || updateTriggers ? LockTriggerAccess : null,
                conn => StoreCalendar(conn, calName, calendar, replaceExisting, updateTriggers, cancellationToken),
                cancellationToken));
#else
        return ExecuteInLock(
            LockOnInsert || updateTriggers ? LockTriggerAccess : null,
            conn => StoreCalendar(conn, calName, calendar, replaceExisting, updateTriggers, cancellationToken),
            cancellationToken);
#endif
    }

    protected virtual async Task StoreCalendar(
        ConnectionAndTransactionHolder conn,
        string calName,
        ICalendar calendar,
        bool replaceExisting,
        bool updateTriggers,
        CancellationToken cancellationToken = default)
    {
        try
        {
            bool existingCal = await CalendarExists(conn, calName, cancellationToken).ConfigureAwait(false);
            if (existingCal && !replaceExisting)
            {
                throw new ObjectAlreadyExistsException("Calendar with name '" + calName + "' already exists.");
            }

            if (existingCal)
            {
                if (await Delegate.UpdateCalendar(conn, calName, calendar, cancellationToken).ConfigureAwait(false) < 1)
                {
                    throw new JobPersistenceException("Couldn't store calendar.  Update failed.");
                }

                if (updateTriggers)
                {
                    var triggers = await Delegate.SelectTriggersForCalendar(conn, calName, cancellationToken).ConfigureAwait(false);

                    foreach (IOperableTrigger trigger in triggers)
                    {
                        trigger.UpdateWithNewCalendar(calendar, MisfireThreshold);
                        string triggerState = await Delegate.SelectTriggerState(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                        if (triggerState.Equals(StateDeleted))
                        {
                            continue;
                        }
                        await StoreTrigger(conn, trigger, null, true, triggerState, true, false, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                if (await Delegate.InsertCalendar(conn, calName, calendar, cancellationToken).ConfigureAwait(false) < 1)
                {
                    throw new JobPersistenceException("Couldn't store calendar.  Insert failed.");
                }
            }

            if (!Clustered)
            {
                calendarCache[calName] = calendar; // lazy-cache
            }
        }
        catch (IOException e)
        {
            throw new JobPersistenceException(
                "Couldn't store calendar because the BLOB couldn't be serialized: " + e.Message, e);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't store calendar: " + e.Message, e);
        }
    }

    protected virtual async Task<bool> CalendarExists(
        ConnectionAndTransactionHolder conn,
        string calName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.CalendarExists(conn, calName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't determine calendar existence (" + calName + "): " + e.Message, e);
        }
    }

    /// <summary>
    /// Remove (delete) the <see cref="ICalendar" /> with the given name.
    /// </summary>
    /// <remarks>
    /// If removal of the <see cref="ICalendar" /> would result in
    /// <see cref="ITrigger" />s pointing to non-existent calendars, then a
    /// <see cref="JobPersistenceException" /> will be thrown.
    /// </remarks>
    /// <param name="calName">The name of the <see cref="ICalendar" /> to be removed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// <see langword="true" /> if a <see cref="ICalendar" /> with the given name
    /// was found and removed from the store.
    ///</returns>
    public Task<bool> RemoveCalendar(
        string calName,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.RemoveCalendar,
            () => ExecuteInLock(LockTriggerAccess, conn => RemoveCalendar(conn, calName, cancellationToken), cancellationToken));
#else
        return ExecuteInLock(LockTriggerAccess, conn => RemoveCalendar(conn, calName, cancellationToken), cancellationToken);
#endif
    }

    protected virtual async Task<bool> RemoveCalendar(
        ConnectionAndTransactionHolder conn,
        string calName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (await Delegate.CalendarIsReferenced(conn, calName, cancellationToken).ConfigureAwait(false))
            {
                throw new JobPersistenceException("Calender cannot be removed if it referenced by a trigger!");
            }

            if (!Clustered)
            {
                calendarCache.Remove(calName);
            }

            return await Delegate.DeleteCalendar(conn, calName, cancellationToken).ConfigureAwait(false) > 0;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't remove calendar: " + e.Message, e);
        }
    }

    /// <summary>
    /// Retrieve the given <see cref="ITrigger" />.
    /// </summary>
    /// <param name="calName">The name of the <see cref="ICalendar" /> to be retrieved.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The desired <see cref="ICalendar" />, or null if there is no match.</returns>
    public Task<ICalendar?> RetrieveCalendar(string calName, CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => RetrieveCalendar(conn, calName, cancellationToken),
            cancellationToken);
    }

    protected virtual async Task<ICalendar?> RetrieveCalendar(
        ConnectionAndTransactionHolder conn,
        string calName,
        CancellationToken cancellationToken = default)
    {
        // all calendars are persistent, but we lazy-cache them during run
        // time as long as we aren't running clustered.
        ICalendar? cal = null;
        if (!Clustered)
        {
            calendarCache.TryGetValue(calName, out cal);
        }
        if (cal != null)
        {
            return cal;
        }

        try
        {
            cal = await Delegate.SelectCalendar(conn, calName, cancellationToken).ConfigureAwait(false);
            if (!Clustered)
            {
                calendarCache[calName] = cal; // lazy-cache...
            }
            return cal;
        }
        catch (IOException e)
        {
            throw new JobPersistenceException(
                "Couldn't retrieve calendar because the BLOB couldn't be deserialized: " + e.Message, e);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't retrieve calendar: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the number of <see cref="IJob" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public Task<int> GetNumberOfJobs(CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetNumberOfJobs(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<int> GetNumberOfJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectNumJobs(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain number of jobs: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the number of <see cref="ITrigger" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public Task<int> GetNumberOfTriggers(CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => GetNumberOfTriggers(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<int> GetNumberOfTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectNumTriggers(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain number of triggers: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the number of <see cref="ICalendar" /> s that are
    /// stored in the <see cref="IJobStore" />.
    /// </summary>
    public Task<int> GetNumberOfCalendars(CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetNumberOfCalendars(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<int> GetNumberOfCalendars(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectNumCalendars(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain number of calendars: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="IJob" /> s that
    /// have the given group name.
    /// </summary>
    /// <remarks>
    /// If there are no jobs in the given group name, the result should be a
    /// zero-length array (not <see langword="null" />).
    /// </remarks>
    public Task<IReadOnlyCollection<JobKey>> GetJobKeys(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetJobNames(conn, matcher, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<JobKey>> GetJobNames(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectJobsInGroup(conn, matcher, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain job names: " + e.Message, e);
        }
    }

    /// <summary>
    /// Determine whether a <see cref="ICalendar" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <remarks>
    /// </remarks>
    /// <param name="calName">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a calendar exists with the given identifier</returns>
    public Task<bool> CalendarExists(
        string calName,
        CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => CheckExists(conn, calName, cancellationToken),
            cancellationToken);
    }

    protected async Task<bool> CheckExists(
        ConnectionAndTransactionHolder conn,
        string calName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.CalendarExists(conn, calName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't check for existence of job: " + e.Message, e);
        }
    }

    /// <summary>
    /// Determine whether a <see cref="IJob"/> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <remarks>
    /// </remarks>
    /// <param name="jobKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Job exists with the given identifier</returns>
    public Task<bool> CheckExists(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => CheckExists(conn, jobKey, cancellationToken), cancellationToken);
    }

    protected async Task<bool> CheckExists(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.JobExists(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't check for existence of job: " + e.Message, e);
        }
    }

    /// <summary>
    /// Determine whether a <see cref="ITrigger" /> with the given identifier already
    /// exists within the scheduler.
    /// </summary>
    /// <remarks>
    /// </remarks>
    /// <param name="triggerKey">the identifier to check for</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if a Trigger exists with the given identifier</returns>
    public Task<bool> CheckExists(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteWithoutLock( // no locks necessary for read...
            conn => CheckExists(conn, triggerKey, cancellationToken), cancellationToken);
    }

    protected async Task<bool> CheckExists(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.TriggerExists(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't check for existence of job: " + e.Message, e);
        }
    }

    /// <summary>
    /// Clear (delete!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar" />s.
    /// </summary>
    /// <remarks>
    /// </remarks>
    public Task ClearAllSchedulingData(CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ClearAllSchedulingData,
            () => ExecuteInLock(LockTriggerAccess, conn => ClearAllSchedulingData(conn, cancellationToken), cancellationToken));
#else
        return ExecuteInLock(LockTriggerAccess, conn => ClearAllSchedulingData(conn, cancellationToken), cancellationToken);
#endif
    }

    protected async Task ClearAllSchedulingData(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await Delegate.ClearData(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Error clearing scheduling data: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="ITrigger" /> s
    /// that have the given group name.
    /// </summary>
    /// <remarks>
    /// If there are no triggers in the given group name, the result should be a
    /// zero-length array (not <see langword="null" />).
    /// </remarks>
    public Task<IReadOnlyCollection<TriggerKey>> GetTriggerKeys(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetTriggerNames(conn, matcher, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<TriggerKey>> GetTriggerNames(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectTriggersInGroup(conn, matcher, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain trigger names: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="IJob" />
    /// groups.
    /// </summary>
    ///
    /// <remarks>
    /// If there are no known group names, the result should be a zero-length
    /// array (not <see langword="null" />).
    /// </remarks>
    public Task<IReadOnlyCollection<string>> GetJobGroupNames(
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetJobGroupNames(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<string>> GetJobGroupNames(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectJobGroups(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain job groups: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="ITrigger" />
    /// groups.
    /// </summary>
    ///
    /// <remarks>
    /// If there are no known group names, the result should be a zero-length
    /// array (not <see langword="null" />).
    /// </remarks>
    public Task<IReadOnlyCollection<string>> GetTriggerGroupNames(
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetTriggerGroupNames(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<string>> GetTriggerGroupNames(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectTriggerGroups(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain trigger groups: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get the names of all of the <see cref="ICalendar" /> s
    /// in the <see cref="IJobStore" />.
    /// </summary>
    /// <remarks>
    /// If there are no Calendars in the given group name, the result should be
    /// a zero-length array (not <see langword="null" />).
    /// </remarks>
    public Task<IReadOnlyCollection<string>> GetCalendarNames(
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetCalendarNames(conn, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<string>> GetCalendarNames(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectCalendars(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain trigger groups: " + e.Message, e);
        }
    }

    /// <summary>
    /// Get all of the Triggers that are associated to the given Job.
    /// </summary>
    /// <remarks>
    /// If there are no matches, a zero-length array should be returned.
    /// </remarks>
    public Task<IReadOnlyCollection<IOperableTrigger>> GetTriggersForJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetTriggersForJob(conn, jobKey, cancellationToken), cancellationToken);
    }

    protected virtual async Task<IReadOnlyCollection<IOperableTrigger>> GetTriggersForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain triggers for job: " + e.Message, e);
        }
    }

    /// <inheritdoc />
    Task<IReadOnlyCollection<TriggerKey>> INextVersionJobStore.GetTriggerKeysForJob(
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        // no locks necessary for read, as GetTriggersForJob takes none
        return ExecuteWithoutLock(conn => GetTriggerKeysForJob(conn, jobKey, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// The keys of the job's triggers, one statement on every delegate, which reads no trigger's type row (#4603).
    /// </summary>
    private async Task<IReadOnlyCollection<TriggerKey>> GetTriggerKeysForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Delegate.SelectTriggerNamesForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't obtain triggers for job: " + e.Message, e);
        }
    }

    /// <inheritdoc />
    Task<string?> INextVersionJobStore.GetSharedExecutionGroup(
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        // no locks necessary for read, as GetTriggersForJob takes none
        return ExecuteWithoutLock(conn => GetSharedExecutionGroup(conn, jobKey, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// The one execution group every trigger of the job carries: one statement on a shipped delegate,
    /// and every trigger of the job loaded on a delegate of another make.
    /// </summary>
    internal async Task<string?> GetSharedExecutionGroup(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        if (Delegate is INextVersionDelegate nextVersion)
        {
            try
            {
                return await nextVersion.SelectSharedExecutionGroup(conn, jobKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw new JobPersistenceException("Couldn't obtain the execution group of the triggers for job: " + e.Message, e);
            }
        }

        // What every trigger of the job carries once loaded, as the shipped delegates answered it before
        // they could say it in one statement.
        IReadOnlyCollection<IOperableTrigger> triggers = await GetTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
        return Core.ManualFiringExecutionGroup.SharedBy(triggers);
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" /> with the given name.
    /// </summary>
    public Task PauseTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.PauseTrigger,
            () => ExecuteInLock(LockTriggerAccess, conn => PauseTrigger(conn, triggerKey, cancellationToken), cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(LockTriggerAccess, conn => PauseTrigger(conn, triggerKey, cancellationToken), cancellationToken);
#endif
    }

    /// <summary>
    /// Pause the <see cref="ITrigger" /> with the given name.
    /// </summary>
    public virtual async Task PauseTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string oldState = await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false);

            if (oldState.Equals(StateWaiting) || oldState.Equals(StateAcquired))
            {
                await Delegate.UpdateTriggerState(conn, triggerKey, StatePaused, cancellationToken).ConfigureAwait(false);
            }
            else if (oldState.Equals(StateBlocked))
            {
                await Delegate.UpdateTriggerState(conn, triggerKey, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't pause trigger '" + triggerKey + "': " + e.Message, e);
        }
    }

    /// <summary>
    /// Pause the <see cref="IJob" /> with the given name - by
    /// pausing all of its current <see cref="ITrigger" />s.
    /// </summary>
    /// <seealso cref="ResumeJob(JobKey,CancellationToken)" />
    public virtual Task PauseJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        Task DoPauseJob() => ExecuteInLock(LockTriggerAccess, async conn =>
        {
            var triggers = await GetTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
            foreach (IOperableTrigger trigger in triggers)
            {
                await PauseTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.PauseJob,
            DoPauseJob,
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.JobGroup, jobKey.Group);
                activity.AddTag(DiagnosticHeaders.JobName, jobKey.Name);
            });
#else
        return DoPauseJob();
#endif
    }

    /// <summary>
    /// Pause all of the <see cref="IJob" />s in the given
    /// group - by pausing all of their <see cref="ITrigger" />s.
    /// </summary>
    /// <seealso cref="ResumeJobs" />
    public virtual Task<IReadOnlyCollection<string>> PauseJobs(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        Task<IReadOnlyCollection<string>> DoPauseJobs() => ExecuteInLock(LockTriggerAccess, async conn =>
        {
            var groupNames = new HashSet<string>();
            var jobNames = await GetJobNames(conn, matcher, cancellationToken).ConfigureAwait(false);

            foreach (JobKey jobKey in jobNames)
            {
                var triggers = await GetTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
                foreach (IOperableTrigger trigger in triggers)
                {
                    await PauseTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                }
                groupNames.Add(jobKey.Group);
            }

            return (IReadOnlyCollection<string>) groupNames;
        }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(OperationName.JobStore.PauseJobs, DoPauseJobs);
#else
        return DoPauseJobs();
#endif
    }

    /// <summary>
    /// Checks whether the given job currently has a fired trigger in EXECUTING state.
    /// Uses <see cref="INextVersionDelegate"/> for an efficient COUNT query when available,
    /// otherwise falls back to <see cref="IDriverDelegate.SelectFiredTriggerRecordsByJob"/>.
    /// </summary>
    private async Task<bool> IsJobCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        if (Delegate is INextVersionDelegate nvd)
        {
            return await nvd.IsJobCurrentlyExecuting(conn, jobKey.Name, jobKey.Group, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyCollection<FiredTriggerRecord> firedRecords = await Delegate.SelectFiredTriggerRecordsByJob(conn, jobKey.Name, jobKey.Group, cancellationToken).ConfigureAwait(false);
        foreach (FiredTriggerRecord rec in firedRecords)
        {
            if (StateExecuting.Equals(rec.FireInstanceState))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether the given trigger currently has a fired trigger in EXECUTING state.
    /// Uses <see cref="INextVersionDelegate"/> for an efficient COUNT query when available,
    /// otherwise falls back to <see cref="IDriverDelegate.SelectFiredTriggerRecords"/>.
    /// </summary>
    private async Task<bool> IsTriggerCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        if (Delegate is INextVersionDelegate nvd)
        {
            return await nvd.IsTriggerCurrentlyExecuting(conn, triggerKey.Name, triggerKey.Group, cancellationToken).ConfigureAwait(false);
        }

        var firedTriggers = await Delegate.SelectFiredTriggerRecords(conn, triggerKey.Name, triggerKey.Group, cancellationToken).ConfigureAwait(false);
        foreach (var firedTrigger in firedTriggers)
        {
            if (StateExecuting.Equals(firedTrigger.FireInstanceState))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines if a Trigger for the given job should be blocked.
    /// State can only transition to StatePausedBlocked/StateBlocked from
    /// StatePaused/StateWaiting respectively.
    /// </summary>
    /// <returns>StatePausedBlocked, StateBlocked, or the currentState. </returns>
    protected virtual async Task<string> CheckBlockedState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        string currentState,
        CancellationToken cancellationToken = default)
    {
        // State can only transition to BLOCKED from PAUSED or WAITING.
        if (!currentState.Equals(StateWaiting) && !currentState.Equals(StatePaused))
        {
            return currentState;
        }

        try
        {
            var lst = await Delegate.SelectFiredTriggerRecordsByJob(conn, jobKey.Name, jobKey.Group, cancellationToken).ConfigureAwait(false);

            if (lst.Count > 0)
            {
                FiredTriggerRecord rec = lst.First();
                if (rec.JobDisallowsConcurrentExecution) // TODO: worry about failed/recovering/volatile job  states?
                {
                    return StatePaused.Equals(currentState) ? StatePausedBlocked : StateBlocked;
                }
            }

            return currentState;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException(
                "Couldn't determine if trigger should be in a blocked state '" + jobKey + "': " + e.Message, e);
        }
    }

    public virtual Task ResumeTrigger(
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ResumeTrigger,
            () => ExecuteInLock(LockTriggerAccess, conn => ResumeTrigger(conn, triggerKey, cancellationToken), cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, triggerKey.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, triggerKey.Name);
            });
#else
        return ExecuteInLock(LockTriggerAccess, conn => ResumeTrigger(conn, triggerKey, cancellationToken), cancellationToken);
#endif
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="ITrigger" /> with the
    /// given name.
    /// </summary>
    /// <remarks>
    /// If the <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </remarks>
    public virtual async Task ResumeTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            TriggerStatus? status = await Delegate.SelectTriggerStatus(conn, triggerKey, cancellationToken).ConfigureAwait(false);

            if (status?.NextFireTimeUtc == null || status.NextFireTimeUtc == DateTimeOffset.MinValue)
            {
                return;
            }

            bool blocked = StatePausedBlocked.Equals(status.Status);

            string newState = await CheckBlockedState(conn, status.JobKey, StateWaiting, cancellationToken).ConfigureAwait(false);

            bool misfired = false;

            if (schedulerRunning && status.NextFireTimeUtc.Value < SystemTime.UtcNow())
            {
                misfired = await UpdateMisfiredTrigger(conn, triggerKey, newState, true, cancellationToken).ConfigureAwait(false);
            }

            if (!misfired)
            {
                if (blocked)
                {
                    await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, newState, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, newState, StatePaused, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't resume trigger '" + triggerKey + "': " + e.Message, e);
        }
    }

    /// <summary>
    /// Resume (un-pause) the <see cref="IJob" /> with the
    /// given name.
    /// </summary>
    /// <remarks>
    /// If any of the <see cref="IJob"/>'s <see cref="ITrigger" /> s missed one
    /// or more fire-times, then the <see cref="ITrigger" />'s misfire
    /// instruction will be applied.
    /// </remarks>
    /// <seealso cref="PauseJob(JobKey,CancellationToken)" />
    public virtual Task ResumeJob(
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        Task DoResumeJob() => ExecuteInLock(LockTriggerAccess, async conn =>
        {
            var triggers = await GetTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
            foreach (IOperableTrigger trigger in triggers)
            {
                await ResumeTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ResumeJob,
            DoResumeJob,
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.JobGroup, jobKey.Group);
                activity.AddTag(DiagnosticHeaders.JobName, jobKey.Name);
            });
#else
        return DoResumeJob();
#endif
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="IJob" />s in
    /// the given group.
    /// </summary>
    /// <remarks>
    /// If any of the <see cref="IJob" /> s had <see cref="ITrigger" /> s that
    /// missed one or more fire-times, then the <see cref="ITrigger" />'s
    /// misfire instruction will be applied.
    /// </remarks>
    /// <seealso cref="PauseJobs" />
    public virtual Task<IReadOnlyCollection<string>> ResumeJobs(
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default)
    {
        Task<IReadOnlyCollection<string>> DoResumeJobs() => ExecuteInLock(LockTriggerAccess, async conn =>
        {
            IReadOnlyCollection<JobKey> jobKeys = await GetJobNames(conn, matcher, cancellationToken).ConfigureAwait(false);
            var groupNames = new HashSet<string>();

            foreach (JobKey jobKey in jobKeys)
            {
                var triggers = await GetTriggersForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
                foreach (IOperableTrigger trigger in triggers)
                {
                    await ResumeTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                }
                groupNames.Add(jobKey.Group);
            }
            return (IReadOnlyCollection<string>) groupNames;
        }, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(OperationName.JobStore.ResumeJobs, DoResumeJobs);
#else
        return DoResumeJobs();
#endif
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the given group.
    /// </summary>
    /// <seealso cref="ResumeTriggers(Quartz.Impl.Matchers.GroupMatcher{Quartz.TriggerKey}, CancellationToken)" />
    public virtual Task<IReadOnlyCollection<string>> PauseTriggers(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.PauseTriggers,
            () => ExecuteInLock(
                LockTriggerAccess,
                conn => PauseTriggerGroup(conn, matcher, cancellationToken),
                cancellationToken));
#else
        return ExecuteInLock(
            LockTriggerAccess,
            conn => PauseTriggerGroup(conn, matcher, cancellationToken),
            cancellationToken);
#endif
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the given group.
    /// </summary>
    public virtual async Task<IReadOnlyCollection<string>> PauseTriggerGroup(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await Delegate.UpdateTriggerGroupStateFromOtherStates(conn, matcher, StatePaused,
                StateAcquired, StateWaiting,
                StateWaiting, cancellationToken).ConfigureAwait(false);

            await Delegate.UpdateTriggerGroupStateFromOtherState(conn, matcher, StatePausedBlocked,
                StateBlocked, cancellationToken).ConfigureAwait(false);

            var groups = new List<string>(await Delegate.SelectTriggerGroups(conn, matcher, cancellationToken).ConfigureAwait(false));

            // make sure to account for an exact group match for a group that doesn't yet exist
            StringOperator op = matcher.CompareWithOperator;
            if (op.Equals(StringOperator.Equality) && !groups.Contains(matcher.CompareToValue))
            {
                groups.Add(matcher.CompareToValue);
            }

            foreach (string group in groups)
            {
                if (!await Delegate.IsTriggerGroupPaused(conn, group, cancellationToken).ConfigureAwait(false))
                {
                    await Delegate.InsertPausedTriggerGroup(conn, group, cancellationToken).ConfigureAwait(false);
                }
            }

            return new HashSet<string>(groups);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't pause trigger group '" + matcher + "': " + e.Message, e);
        }
    }

    public Task<IReadOnlyCollection<string>> GetPausedTriggerGroups(CancellationToken cancellationToken = default)
    {
        // no locks necessary for read...
        return ExecuteWithoutLock(conn => GetPausedTriggerGroups(conn, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Pause all of the <see cref="ITrigger" />s in the
    /// given group.
    /// </summary>
    public virtual async Task<IReadOnlyCollection<string>> GetPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Delegate.SelectPausedTriggerGroups(conn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't determine paused trigger groups: " + e.Message, e);
        }
    }

    public virtual Task<IReadOnlyCollection<string>> ResumeTriggers(
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ResumeTriggers,
            () => ExecuteInLock(
                LockTriggerAccess, conn => ResumeTriggers(conn, matcher, cancellationToken),
                cancellationToken));
#else
        return ExecuteInLock(
            LockTriggerAccess, conn => ResumeTriggers(conn, matcher, cancellationToken),
            cancellationToken);
#endif
    }

    /// <summary>
    /// Resume (un-pause) all of the <see cref="ITrigger" />s
    /// in the given group.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    public virtual async Task<IReadOnlyCollection<string>> ResumeTriggers(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Read before the rows go: a paused group that holds no trigger is named nowhere else.
            HashSet<string> groups = await SelectMatchingPausedTriggerGroups(conn, matcher, cancellationToken).ConfigureAwait(false);

            await Delegate.DeletePausedTriggerGroup(conn, matcher, cancellationToken).ConfigureAwait(false);

            IReadOnlyCollection<TriggerKey> keys = await Delegate.SelectTriggersInGroup(conn, matcher, cancellationToken).ConfigureAwait(false);

            foreach (TriggerKey key in keys)
            {
                await ResumeTrigger(conn, key, cancellationToken).ConfigureAwait(false);
                groups.Add(key.Group);
            }

            return new List<string>(groups);

            // TODO: find an efficient way to resume triggers (better than the
            // above)... logic below is broken because of
            // findTriggersToBeBlocked()
            /*
             * int res =
             * getDelegate().UpdateTriggerGroupStateFromOtherState(conn,
             * groupName, StateWaiting, StatePaused);
             *
             * if(res > 0) {
             *
             * long misfireTime = System.currentTimeMillis();
             * if(getMisfireThreshold() > 0) misfireTime -=
             * getMisfireThreshold();
             *
             * Key[] misfires =
             * getDelegate().SelectMisfiredTriggersInGroupInState(conn,
             * groupName, StateWaiting, misfireTime);
             *
             * List blockedTriggers = findTriggersToBeBlocked(conn,
             * groupName);
             *
             * Iterator itr = blockedTriggers.iterator(); while(itr.hasNext()) {
             * Key key = (Key)itr.next();
             * getDelegate().UpdateTriggerState(conn, key.getName(),
             * key.getGroup(), StateBlocked); }
             *
             * for(int i=0; i < misfires.length; i++) {               String
             * newState = StateWaiting;
             * if(blockedTriggers.contains(misfires[i])) newState =
             * StateBlocked; UpdateMisfiredTrigger(conn,
             * misfires[i].getName(), misfires[i].getGroup(), newState, true); } }
             */
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't pause trigger group '" + matcher + "': " + e.Message, e);
        }
    }

    /// <summary>
    /// The paused trigger groups a matcher selects, without the all-groups marker, which is a row and not
    /// a group.
    /// </summary>
    private async Task<HashSet<string>> SelectMatchingPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken)
    {
        StringOperator op = matcher.CompareWithOperator;
        string matcherGroup = matcher.CompareToValue;
        var groups = new HashSet<string>();

        if (op.Equals(StringOperator.Equality))
        {
            // One row by its key: ResumeAll comes here once per group.
            if (await Delegate.IsTriggerGroupPaused(conn, matcherGroup, cancellationToken).ConfigureAwait(false))
            {
                groups.Add(matcherGroup);
            }
        }
        else
        {
            foreach (string group in await Delegate.SelectPausedTriggerGroups(conn, cancellationToken).ConfigureAwait(false))
            {
                if (op.Evaluate(group, matcherGroup))
                {
                    groups.Add(group);
                }
            }
        }

        groups.Remove(AllGroupsPaused);
        return groups;
    }

    public virtual Task PauseAll(CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.PauseAll,
            () => ExecuteInLock(LockTriggerAccess, conn => PauseAll(conn, cancellationToken), cancellationToken));
#else
        return ExecuteInLock(LockTriggerAccess, conn => PauseAll(conn, cancellationToken), cancellationToken);
#endif
    }

    /// <summary>
    /// Pause all triggers - equivalent of calling <see cref="PauseTriggers(Quartz.Impl.Matchers.GroupMatcher{Quartz.TriggerKey},CancellationToken)" />
    /// on every group.
    /// <para>
    /// When <see cref="ResumeAll(CancellationToken)" /> is called (to un-pause), trigger misfire
    /// instructions WILL be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="ResumeAll(CancellationToken)" />
    public virtual async Task PauseAll(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        var groupNames = await GetTriggerGroupNames(conn, cancellationToken).ConfigureAwait(false);

        foreach (string groupName in groupNames)
        {
            await PauseTriggerGroup(conn, GroupMatcher<TriggerKey>.GroupEquals(groupName), cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (!await Delegate.IsTriggerGroupPaused(conn, AllGroupsPaused, cancellationToken).ConfigureAwait(false))
            {
                await Delegate.InsertPausedTriggerGroup(conn, AllGroupsPaused, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't pause all trigger groups: " + e.Message, e);
        }
    }

    /// <summary>
    /// Resume (un-pause) all triggers - equivalent of calling <see cref="ResumeTriggers(Quartz.Impl.Matchers.GroupMatcher{Quartz.TriggerKey}, CancellationToken)" />
    /// on every group.
    /// </summary>
    /// <remarks>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </remarks>
    /// <seealso cref="PauseAll(CancellationToken)" />
    public virtual Task ResumeAll(CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ResumeAll,
            () => ExecuteInLock(LockTriggerAccess, conn => ResumeAll(conn, cancellationToken), cancellationToken));
#else
        return ExecuteInLock(LockTriggerAccess, conn => ResumeAll(conn, cancellationToken), cancellationToken);
#endif
    }

    /// <summary>
    /// Resume (un-pause) all triggers - equivalent of calling <see cref="ResumeTriggers(Quartz.Impl.Matchers.GroupMatcher{Quartz.TriggerKey}, CancellationToken)" />
    /// on every group.
    /// <para>
    /// If any <see cref="ITrigger" /> missed one or more fire-times, then the
    /// <see cref="ITrigger" />'s misfire instruction will be applied.
    /// </para>
    /// </summary>
    /// <seealso cref="PauseAll(CancellationToken)" />
    public virtual async Task ResumeAll(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        var triggerGroupNames = await GetTriggerGroupNames(conn, cancellationToken).ConfigureAwait(false);

        foreach (string groupName in triggerGroupNames)
        {
            await ResumeTriggers(conn, GroupMatcher<TriggerKey>.GroupEquals(groupName), cancellationToken).ConfigureAwait(false);
        }

        try
        {
            // Every paused group, not just the all-groups marker: the loop above only visits groups the
            // trigger table knows about, so a group that was paused while it held no triggers would keep
            // its row and go on pausing whatever was scheduled into it after a resume-all had resumed
            // everything. RAMJobStore has always cleared its whole set here.
            await Delegate.DeletePausedTriggerGroup(conn, GroupMatcher<TriggerKey>.AnyGroup(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't resume all trigger groups: " + e.Message, e);
        }
    }

    private static long ftrCtr = SystemTime.UtcNow().Ticks;

    /// <summary>
    /// Get a handle to the next N triggers to be fired, and mark them as 'reserved'
    /// by the calling scheduler.
    /// </summary>
    /// <seealso cref="ReleaseAcquiredTrigger(IOperableTrigger, CancellationToken)" />
    public virtual Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTriggers(
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        CancellationToken cancellationToken = default)
    {
        Task<IReadOnlyCollection<IOperableTrigger>> DoAcquire() => AcquireNextTriggers(noLaterThan, maxCount, timeWindow, executionLimits: null, cancellationToken);

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.AcquireNextTriggers,
            DoAcquire,
            activity =>
            {
#if NET5_0_OR_GREATER
                activity.SetTag(DiagnosticHeaders.BatchSize, maxCount);
#else
                activity.AddTag(DiagnosticHeaders.BatchSize, maxCount.ToString());
#endif
            });
#else
        return DoAcquire();
#endif
    }

    /// <inheritdoc cref="INextVersionJobStore.AcquireNextTriggers"/>
    public virtual Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTriggers(
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        Dictionary<string, int?>? executionLimits,
        CancellationToken cancellationToken = default)
    {
        if (AwaitsFirstCheckIn)
        {
            // The first check-in recovers every firing under this node's id as one its last run left, so there
            // must be none of this run's when it succeeds.
            return Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(Array.Empty<IOperableTrigger>());
        }

        string? lockName;
        if (AcquireTriggersWithinLock || maxCount > 1)
        {
            lockName = LockTriggerAccess;
        }
        else
        {
            lockName = null;
        }

        return ExecuteInNonManagedTXLock(
            lockName,
            conn => AcquireNextTrigger(conn, noLaterThan, maxCount, timeWindow, executionLimits, cancellationToken), async (conn, result) =>
            {
                try
                {
                    var acquired = await Delegate.SelectInstancesFiredTriggerRecords(conn, InstanceId, cancellationToken).ConfigureAwait(false);
                    var fireInstanceIds = new HashSet<string>();
                    foreach (FiredTriggerRecord ft in acquired)
                    {
                        fireInstanceIds.Add(ft.FireInstanceId!);
                    }
                    foreach (IOperableTrigger tr in result)
                    {
                        if (fireInstanceIds.Contains(tr.FireInstanceId))
                        {
                            return true;
                        }
                    }
                    return false;
                }
                catch (Exception e)
                {
                    throw new JobPersistenceException("error validating trigger acquisition", e);
                }
            },
            cancellationToken);
    }

    // TODO: this really ought to return something like a FiredTriggerBundle,
    // so that the fireInstanceId doesn't have to be on the trigger...

    protected virtual async Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTrigger(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        CancellationToken cancellationToken = default)
    {
        return await AcquireNextTrigger(conn, noLaterThan, maxCount, timeWindow, executionLimits: null, cancellationToken).ConfigureAwait(false);
    }

    protected virtual async Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTrigger(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        int maxCount,
        TimeSpan timeWindow,
        Dictionary<string, int?>? executionLimits,
        CancellationToken cancellationToken = default)
    {
        if (timeWindow < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeWindow));
        }

        List<IOperableTrigger> acquiredTriggers = new List<IOperableTrigger>();
        HashSet<JobKey> acquiredJobKeysForNoConcurrentExec = new HashSet<JobKey>();
        const int MaxDoLoopRetry = 3;
        int retries = 0;

        // The most a round may acquire. At least one, as the delegate's read has always returned at
        // least one row whatever it was asked for.
        int takeCount = Math.Max(maxCount, 1);

        // Rows the previous round read and could not use, and which the next read will return
        // again ahead of everything else: still WAITING, and still first in the fire-time order.
        // Zero on the first round and on every acquisition that skips nothing, so the ordinary
        // acquisition reads exactly the count it was asked for.
        int readAhead = 0;

        do
        {
            try
            {
                // A round reading past skipped rows reads more than it may take, and stops taking
                // triggers at takeCount.
                int readCount = maxCount + readAhead;

                IReadOnlyCollection<TriggerAcquireResult> results;
                // Only take the preferred-node acquisition path once a full probe pass has
                // completed (optionalColumnsProbed): a pass deferred by a transient failure can
                // latch HasPreferredNodeColumn mid-way while suppressPreferredNodeAcquisition is
                // still unevaluated, so acting before completion could bypass a custom delegate's
                // override. Also skipped when that override was detected (suppress flag).
                bool hasPreferredNode = optionalColumnsProbed
                    && nextVersionDelegate is { HasPreferredNodeColumn: true }
                    && !suppressPreferredNodeAcquisition;
                string? prefNodeInstanceId = hasPreferredNode ? InstanceId : null;

                // The liveness cutoff determines when a preferred node is considered dead.
                // SQL check: node is live if (now - lastCheckin) <= checkinInterval + misfireThreshold.
                // This is equivalent to CalcFailedIfAfter for healthy acquiring nodes. The formulas
                // only diverge when the acquiring node itself is unhealthy (its own checkins are late),
                // in which case CalcFailedIfAfter becomes MORE lenient while the SQL stays fixed.
                // Being more aggressive in that edge case is the safer direction — it prevents triggers
                // pinned to a dead node from being stuck when the surviving nodes are under load.
                long liveNodeCutoff = hasPreferredNode
                    ? (SystemTime.UtcNow() - ClusterCheckinMisfireThreshold).UtcTicks
                    : 0;

                if (hasPreferredNode && nextVersionDelegate != null)
                {
                    // Preferred node requires the 7-arg overload with liveness parameters
                    results = await nextVersionDelegate.SelectTriggerToAcquire(conn, noLaterThan + timeWindow, MisfireTime, readCount, executionLimits, prefNodeInstanceId, liveNodeCutoff, cancellationToken).ConfigureAwait(false);
                }
                else if (executionLimits != null && nextVersionDelegate != null)
                {
                    // Execution limits only — use the 5-arg overload so custom delegate
                    // subclasses that override this virtual method are not bypassed.
                    results = await nextVersionDelegate.SelectTriggerToAcquire(conn, noLaterThan + timeWindow, MisfireTime, readCount, executionLimits, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    results = await Delegate.SelectTriggerToAcquire(conn, noLaterThan + timeWindow, MisfireTime, readCount, cancellationToken).ConfigureAwait(false);
                }

                // No trigger is ready to fire yet.
                if (results.Count == 0)
                {
                    return acquiredTriggers;
                }

                // Whether the read stopped at its own limit rather than at the end of what is due,
                // which is the only case in which rows this round skips can be hiding rows behind them.
                bool readWasLimited = results.Count >= Math.Max(readCount, 1);

                // Candidates this round read, could not use, and left WAITING - so a read of the same
                // length would return the same rows again - against candidates that stopped being
                // WAITING while this round ran, which a read of the same length will not return, and
                // may find something behind.
                int skipped = 0;
                int raced = 0;
                bool reachedBatchEnd = false;

                DateTimeOffset batchEnd = noLaterThan;

                foreach (var result in results)
                {
                    // Only a round reading past skipped rows can have more rows than it may take.
                    if (acquiredTriggers.Count >= takeCount)
                    {
                        break;
                    }

                    // A row the delegate read and refused for its execution group's limit, returned flagged
                    // rather than dropped so that this round knows it read it. It stays WAITING, first in the
                    // order, and hides what is due behind it from a read of the same length exactly as a row of
                    // an executing job does (#3928) - so it is a skipped row, and never read back.
                    if (result.ExecutionGroupAtLimit)
                    {
                        skipped++;
                        continue;
                    }

                    var triggerKey = new TriggerKey(result.TriggerName, result.TriggerGroup);

                    // If our trigger is no longer available, try a new one.
                    IOperableTrigger? nextTrigger;
                    try
                    {
                        nextTrigger = await RetrieveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
                    }
                    catch (JobPersistenceException e) when (IsUnreadableRow(e))
                    {
                        // A row that cannot be turned back into a trigger failed every round once due, and with
                        // it every trigger behind it. Stored ERROR, it is no longer a candidate, which the next
                        // read tells apart, so it counts as a race.
                        if (!await TryParkUnreadableTrigger(conn, triggerKey, StateWaiting, e, cancellationToken).ConfigureAwait(false))
                        {
                            throw;
                        }

                        raced++;
                        continue;
                    }

                    if (nextTrigger == null)
                    {
                        raced++;
                        continue; // next trigger
                    }

                    Type jobType;
                    try
                    {
                        jobType = typeLoadHelper.LoadType(result.JobType)!;
                    }
                    catch (Exception e)
                    {
                        try
                        {
                            Log.ErrorException("Error retrieving job, setting trigger state to ERROR.", e);
                            await Delegate.UpdateTriggerState(conn, triggerKey, StateError, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            Log.ErrorException("Unable to set trigger state to ERROR.", ex);
                        }

                        // The row is ERROR now, or about to be looked at again for the same reason;
                        // either way the next read tells the difference, so it counts as a race.
                        raced++;
                        continue;
                    }

                    // At most one trigger of a job that disallows concurrent execution goes into a batch. The
                    // stored flag is what the fire path obeys: a job configured with DisallowConcurrentExecution()
                    // says so without any attribute on its type, and asking the type alone let such a job into
                    // one batch once per trigger, where all but one could not fire (#4545). A delegate that did
                    // not read the flag is answered from the type, as before.
                    if (result.ConcurrentExecutionDisallowed ?? ObjectUtils.IsAttributePresent(jobType, typeof(DisallowConcurrentExecutionAttribute)))
                    {
                        if (!acquiredJobKeysForNoConcurrentExec.Add(nextTrigger.JobKey))
                        {
                            skipped++;
                            continue; // next trigger
                        }

                        // Cluster-safe check: skip if job is already executing on another node. The
                        // row stays WAITING, first in the order, and a read of the same length would
                        // return it again ahead of everything due behind it (#3926).
                        if (await IsJobCurrentlyExecuting(conn, nextTrigger.JobKey, cancellationToken).ConfigureAwait(false))
                        {
                            skipped++;
                            continue;
                        }
                    }

                    var nextFireTimeUtc = nextTrigger.GetNextFireTimeUtc();

                    // A trigger should not return NULL on nextFireTime when fetched from DB.
                    // But for whatever reason if we do have this (BAD trigger implementation or
                    // data?), we then should log a warning and continue to next trigger.
                    // User would need to manually fix these triggers from DB as they will not
                    // able to be clean up by Quartz since we are not returning it to be processed.
                    if (nextFireTimeUtc == null)
                    {
                        Log.Warn($"Trigger {nextTrigger.Key} returned null on nextFireTime and yet still exists in DB!");
                        skipped++;
                        continue;
                    }

                    if (nextFireTimeUtc > batchEnd)
                    {
                        // Everything behind this row is due later still, so there is nothing to
                        // read past to.
                        reachedBatchEnd = true;
                        break;
                    }

                    // We now have a acquired trigger, let's add to return list.
                    // If our trigger was no longer in the expected state, try a new one.
                    int rowsUpdated = await Delegate.UpdateTriggerStateFromOtherStateWithNextFireTime(conn, triggerKey, StateAcquired, StateWaiting, nextFireTimeUtc.Value, cancellationToken).ConfigureAwait(false);
                    if (rowsUpdated <= 0)
                    {
                        // TODO: Hum... shouldn't we log a warning here?
                        raced++;
                        continue; // next trigger
                    }
                    nextTrigger.FireInstanceId = GetFiredTriggerRecordId();
                    await Delegate.InsertFiredTrigger(conn, nextTrigger, StateAcquired, null, cancellationToken).ConfigureAwait(false);

                    if (acquiredTriggers.Count == 0)
                    {
                        var now = SystemTime.UtcNow();
                        var nextFireTime = nextFireTimeUtc.Value;
                        var max = now > nextFireTime ? now : nextFireTime;

                        batchEnd = max + timeWindow;
                    }

                    acquiredTriggers.Add(nextTrigger);
                }

                if (acquiredTriggers.Count > 0)
                {
                    break;
                }

                // Every row this round read was one it could not use, and the read stopped at its
                // limit, so what is due behind them has not been looked at. Read past them: the next
                // round asks for at least twice as many rows beyond the count as this one skipped,
                // so the rounds are few however many such rows there are, and it ends as soon as a
                // read comes back short of its limit. Not a retry - nothing raced - so it is not
                // charged as one.
                if (skipped > 0 && readWasLimited && !reachedBatchEnd)
                {
                    readAhead = 2 * Math.Max(skipped, readAhead);
                    continue;
                }

                // Rows that stopped being WAITING under this round, which is what losing them to
                // another node looks like; a read of the same length now finds whatever was due behind
                // them. Bounded, as a cluster under contention can lose every round. A round that only
                // skipped is not retried: the same read would return the same rows, and skip them for
                // the same reasons.
                if (raced > 0 && ++retries < MaxDoLoopRetry)
                {
                    continue;
                }

                // We are done with the while loop.
                break;
            }
            catch (Exception e)
            {
                throw new JobPersistenceException("Couldn't acquire next trigger: " + e.Message, e);
            }
        } while (true);

        // Return the acquired trigger list
        return acquiredTriggers;
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler no longer plans to
    /// fire the given <see cref="ITrigger" />, that it had previously acquired
    /// (reserved).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trigger goes back to <c>WAITING</c> — unless its job disallows concurrent execution and is
    /// executing somewhere in the cluster, in which case it goes to, or stays, <c>BLOCKED</c>, and the
    /// completion of that execution is what lets go of it. A reservation another node's fire found
    /// <c>ACQUIRED</c> is one that fire has already moved to <c>BLOCKED</c>; releasing it to
    /// <c>WAITING</c> undid that, and the row then sat first in the acquisition order while every node
    /// skipped it as executing — a node acquiring one trigger at a time read nothing else and idled
    /// for its whole idle wait behind it (#3926).
    /// </para>
    /// <para>
    /// The scheduler can also release a fire whose commit landed although it was told the commit failed.
    /// The store's check after a failed commit first writes a trigger row of the commit, which waits for
    /// a commit still in flight to settle, so such a fire is normally found and dispatched. This release
    /// is the fallback for one the check still missed: a delegate that does not derive from
    /// <see cref="StdAdoDelegate" /> checks by reading alone. That fire moved the other triggers of a job
    /// that disallows concurrent execution to <c>BLOCKED</c> and <c>PAUSED_BLOCKED</c>, and no completion
    /// will come for a firing the scheduler never dispatched. So when no other firing of the job is
    /// executing, the release lets go of the job's other triggers too, as a completion would. Without
    /// that they stayed held until the job next completed, or for good when the released trigger had no
    /// fire time left (#4259).
    /// </para>
    /// </remarks>
    public Task ReleaseAcquiredTrigger(
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.ReleaseAcquiredTrigger,
            () => RetryExecuteInNonManagedTXLock(
                LockTriggerAccess,
                conn => ReleaseAcquiredTrigger(conn, trigger, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, trigger.Key.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, trigger.Key.Name);
            });
#else
        return RetryExecuteInNonManagedTXLock(
            LockTriggerAccess,
            conn => ReleaseAcquiredTrigger(conn, trigger, cancellationToken),
            cancellationToken);
#endif
    }

    protected virtual async Task ReleaseAcquiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        await ReleaseAcquiredTrigger(conn, trigger.Key, trigger.JobKey, trigger.FireInstanceId, trigger.GetNextFireTimeUtc(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets go of one reservation: deletes its fired-trigger row and puts the trigger back where the
    /// job's state says it belongs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The question asked first — is this job executing? — is about other firings and never about the
    /// reservation being released: acquisition writes the reservation's fired row with no job, so the
    /// job's fired rows do not include it. The row stays <c>BLOCKED</c>, or becomes it, only while a
    /// fired row of a job that disallows concurrent execution says the job is running: that execution's
    /// completion releases the job's triggers, and cluster recovery does when the node running it dies.
    /// A <c>BLOCKED</c> row with no such execution behind it is one nothing else would ever let go of,
    /// so it goes back to <c>WAITING</c> as it always has.
    /// </para>
    /// <para>
    /// A trigger still <c>ACQUIRED</c> is a reservation given back unfired — a sooner trigger, standby,
    /// shutdown — and its release makes the four statements it always has. One that is not
    /// <c>ACQUIRED</c> any more was paused, deleted or blocked since it was acquired, or fired by a commit
    /// that landed although the scheduler was told it failed (#4259), and
    /// <see cref="ReleaseTriggerNoLongerAcquired" /> tells which before the fired row goes.
    /// </para>
    /// <para>
    /// A release whose fired row is gone moves nothing. The trigger it reserved was replaced, which cancels
    /// its reservations, or a peer recovered this node's rows; the trigger row is then the replacement,
    /// perhaps another node's acquisition of it, or the recovery's. Moved to <c>WAITING</c>, it let a third
    /// node acquire a fire time another node held (#4323). The delete's count says so, after the move, which
    /// is then undone in the same transaction: no other transaction sees it, and a release whose row is there
    /// makes the statements it always has.
    /// </para>
    /// <para>
    /// The trigger row is moved only while its stored next fire time is still the one this node acquired,
    /// when that is known. After a pause and resume, or a <c>BLOCKED</c> round-trip, another node may have
    /// fired that fire time and acquired the next one while this node's reservation row remained; moved by
    /// key alone, that newer acquisition went back to <c>WAITING</c> (#4349). Such a release is one whose
    /// trigger is no longer <c>ACQUIRED</c> as far as this node is concerned, and deletes only its own row.
    /// </para>
    /// </remarks>
    private async Task ReleaseAcquiredTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        JobKey jobKey,
        string fireInstanceId,
        DateTimeOffset? nextFireTimeUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            string released = await CheckBlockedState(conn, jobKey, StateWaiting, cancellationToken).ConfigureAwait(false);
            int reserved = await UpdateTriggerStateForRelease(conn, triggerKey, released, StateAcquired, nextFireTimeUtc, cancellationToken).ConfigureAwait(false);
            if (reserved <= 0)
            {
                await ReleaseTriggerNoLongerAcquired(conn, triggerKey, jobKey, fireInstanceId, nextFireTimeUtc, askedWithTheRow: released, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (await Delegate.DeleteFiredTrigger(conn, fireInstanceId, cancellationToken).ConfigureAwait(false) == 0)
            {
                // Nothing of this fire is left to release: the acquisition is no longer this node's. A replace
                // of the trigger cancelled it, and the row is another node's acquisition of the replacement
                // (#4323), or a peer's recovery took it back. Either way the row is somebody else's to move, so
                // the move above is undone.
                await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, StateAcquired, released, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (StateWaiting.Equals(released))
            {
                await UpdateTriggerStateForRelease(conn, triggerKey, StateWaiting, StateBlocked, nextFireTimeUtc, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't release acquired trigger: " + e.Message, e);
        }
    }

    /// <summary>
    /// A release's move of the trigger row from <paramref name="oldState" /> to <paramref name="newState" />:
    /// only while the stored next fire time is <paramref name="nextFireTimeUtc" />, when that is known (#4349).
    /// </summary>
    private Task<int> UpdateTriggerStateForRelease(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newState,
        string oldState,
        DateTimeOffset? nextFireTimeUtc,
        CancellationToken cancellationToken)
    {
        return nextFireTimeUtc.HasValue
            ? Delegate.UpdateTriggerStateFromOtherStateWithNextFireTime(conn, triggerKey, newState, oldState, nextFireTimeUtc.Value, cancellationToken)
            : Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, newState, oldState, cancellationToken);
    }

    /// <summary>
    /// The release of a reservation whose trigger is no longer <c>ACQUIRED</c>: deletes its fired-trigger
    /// row, and lets go of what a fire that wrote that row held back.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The job's fired rows are read before this one is deleted, and say whether a fire wrote it. A
    /// reservation's row names no job, so the read by job finds it only once a fire has written it
    /// <c>EXECUTING</c>: the fire committed, and the scheduler is releasing it because the commit check
    /// missed it (#4259). That is the fallback: the check waits for a commit in flight first. For a job
    /// that disallows concurrent execution that fire moved the job's other triggers to <c>BLOCKED</c> and
    /// <c>PAUSED_BLOCKED</c>, and the scheduler never dispatched the firing, so no completion will let go
    /// of them. With no other firing of the job executing, the release does what that completion would
    /// have done with them: <c>BLOCKED</c> to <c>WAITING</c>, <c>PAUSED_BLOCKED</c> to <c>PAUSED</c>, and
    /// the misfire policy of any that went late while held. The job's data is left alone, since the job
    /// never ran. The occurrence is lost, because the fire moved the trigger past it.
    /// </para>
    /// <para>
    /// A row a fire wrote names the job, so the blocked-state check the release asked first counted it.
    /// It is asked again once the row is gone, so that its answer is about other firings, as it is for a
    /// reservation.
    /// </para>
    /// </remarks>
    /// <param name="conn">The release's unit of work.</param>
    /// <param name="triggerKey">The trigger being released.</param>
    /// <param name="jobKey">The trigger's job.</param>
    /// <param name="fireInstanceId">The reservation's fired-trigger row.</param>
    /// <param name="nextFireTimeUtc">The fire time the reservation was for, when known.</param>
    /// <param name="askedWithTheRow">The blocked-state check's answer, asked with the row still there.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async Task ReleaseTriggerNoLongerAcquired(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        JobKey jobKey,
        string fireInstanceId,
        DateTimeOffset? nextFireTimeUtc,
        string askedWithTheRow,
        CancellationToken cancellationToken)
    {
        IReadOnlyCollection<FiredTriggerRecord> firings = await Delegate.SelectFiredTriggerRecordsByJob(conn, jobKey.Name, jobKey.Group, cancellationToken).ConfigureAwait(false);
        FiredTriggerRecord? fired = FiredRow(firings, fireInstanceId);

        if (await Delegate.DeleteFiredTrigger(conn, fireInstanceId, cancellationToken).ConfigureAwait(false) == 0)
        {
            // Nothing of this fire is left to release (#4323): the row is somebody else's to move. See
            // ReleaseAcquiredTrigger.
            return;
        }

        string released = fired != null
            ? await CheckBlockedState(conn, jobKey, StateWaiting, cancellationToken).ConfigureAwait(false)
            : askedWithTheRow;

        if (!StateWaiting.Equals(released))
        {
            return;
        }

        if (fired != null && fired.JobDisallowsConcurrentExecution && StateExecuting.Equals(fired.FireInstanceState))
        {
            // The released trigger is one of the job's own, so these transitions let go of it as well.
            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobKey, StateWaiting, StateBlocked, cancellationToken).ConfigureAwait(false);
            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobKey, StatePaused, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
            conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;

            await HandleMisfiresOfUnblockedTriggers(conn, jobKey, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await UpdateTriggerStateForRelease(conn, triggerKey, StateWaiting, StateBlocked, nextFireTimeUtc, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <paramref name="fireInstanceId" />'s row among a job's fired rows, or <see langword="null" /> when it
    /// is not one of them: a reservation's row names no job.
    /// </summary>
    private static FiredTriggerRecord? FiredRow(IReadOnlyCollection<FiredTriggerRecord> firings, string fireInstanceId)
    {
        foreach (FiredTriggerRecord firing in firings)
        {
            if (firing.FireInstanceId == fireInstanceId)
            {
                return firing;
            }
        }

        return null;
    }

    /// <summary>
    /// Fires a batch of acquired triggers in one transaction under the <c>TRIGGER_ACCESS</c> lock, and
    /// says for each what became of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A fire that fails for a reason a retry will not cure is not left half-written. A statement that
    /// fails partway leaves the writes before it in the transaction — the fired row updated, the job's
    /// other triggers <c>BLOCKED</c> — and a commit keeps them, with nothing executing to let go of
    /// them; on PostgreSQL the failure also dooms every statement after it, so the rest of the batch
    /// fails too and the fires reported before it are rolled back underneath the jobs about to run
    /// (#3931). So the attempt throws, the transaction wrapper rolls it back and releases the lock, and
    /// the batch runs again without that trigger — once per trigger that fails, so the attempts are
    /// bounded by the batch. A batch in which every fire succeeds is one attempt, exactly as before.
    /// </para>
    /// <para>
    /// A failure the store settles inside the transaction — a job that will not load, whose trigger is
    /// stored <c>ERROR</c> so that it is not acquired again — is not one of those: the attempt goes on
    /// and commits it.
    /// </para>
    /// <para>
    /// A trigger whose fire fails is released by the scheduler and acquired again, and its fire time has
    /// not moved, so one that fails every time would be first in every round for good. Each such failure
    /// is counted against it, and once it has failed <see cref="MaxConsecutiveFireFailures" /> times in a
    /// row it is stored <c>ERROR</c> after the batch has settled (#3963).
    /// </para>
    /// </remarks>
    public virtual Task<IReadOnlyCollection<TriggerFiredResult>> TriggersFired(
        IReadOnlyCollection<IOperableTrigger> triggers,
        CancellationToken cancellationToken = default)
    {
        async Task<IReadOnlyCollection<TriggerFiredResult>> DoTriggersFired()
        {
            // The batch as the scheduler handed it over, fired whole on the first attempt. Only a
            // failure copies it, to take the failed trigger out.
            IReadOnlyList<IOperableTrigger> attempt = triggers as IReadOnlyList<IOperableTrigger> ?? triggers.ToList();

            // What has been settled outside an attempt, by the position the scheduler knows the trigger
            // by, and which position each trigger still in the attempt has there. Neither exists until a
            // fire has failed.
            TriggerFiredResult?[]? settled = null;
            List<int>? positions = null;

            // The triggers whose failure in this batch was the last one in a row the store allows, with
            // how many that was. Stored ERROR once the batch has settled.
            List<KeyValuePair<TriggerKey, int>>? failing = null;

            while (true)
            {
                List<TriggerFiredResult> fired;
                try
                {
                    fired = await ExecuteInNonManagedTXLock(
                        LockTriggerAccess,
                        conn => FireBatch(conn, attempt, cancellationToken),
                        (conn, result) => ValidateFired(conn, result, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (TriggerFireFailedException failure)
                {
                    Exception cause = failure.InnerException!;
                    if (cause is JobPersistenceException)
                    {
                        Log.ErrorException("Caught job persistence exception: " + cause.Message, cause);
                    }
                    else
                    {
                        Log.ErrorException("Caught exception: " + cause.Message, cause);
                    }

                    settled ??= new TriggerFiredResult?[triggers.Count];
                    positions ??= Enumerable.Range(0, triggers.Count).ToList();
                    settled[positions[failure.Index]] = new TriggerFiredResult(cause);
                    positions.RemoveAt(failure.Index);

                    // Counted with the previous fire time it was acquired with, which only a fire that
                    // committed moves.
                    if (MaxConsecutiveFireFailures > 0)
                    {
                        int failures = fireFailures.RecordFailure(failure.TriggerKey, attempt[failure.Index].GetPreviousFireTimeUtc());
                        if (failures >= MaxConsecutiveFireFailures)
                        {
                            (failing ??= new List<KeyValuePair<TriggerKey, int>>()).Add(new KeyValuePair<TriggerKey, int>(failure.TriggerKey, failures));
                        }
                    }

                    List<IOperableTrigger> remaining = new(attempt.Count - 1);
                    for (int i = 0; i < attempt.Count; i++)
                    {
                        if (i != failure.Index)
                        {
                            remaining.Add(attempt[i]);
                        }
                    }

                    attempt = remaining;
                    Log.Warn($"Fire of trigger {failure.TriggerKey} failed; the batch of {triggers.Count} trigger(s) is rolled back and fired again without it, {remaining.Count} trigger(s) left");

                    if (remaining.Count > 0)
                    {
                        continue;
                    }

                    fired = new List<TriggerFiredResult>();
                }

                ForgetFireFailures(attempt, fired);

                if (settled == null)
                {
                    return fired;
                }

                // The attempt kept the scheduler's order for the triggers it still had, so its results
                // slot into the gaps between the settled ones in order.
                List<TriggerFiredResult> results = new(settled.Length);
                int next = 0;
                foreach (TriggerFiredResult? result in settled)
                {
                    results.Add(result ?? fired[next++]);
                }

                if (failing != null)
                {
                    await ParkFailingTriggers(failing, cancellationToken).ConfigureAwait(false);
                }

                return results;
            }
        }

#if DIAGNOSTICS_SOURCE
        return jobStoreDiagnostics.Trace(
            OperationName.JobStore.TriggersFired,
            DoTriggersFired,
            activity =>
            {
#if NET5_0_OR_GREATER
                activity.SetTag(DiagnosticHeaders.TriggerCount, triggers.Count);
#else
                activity.AddTag(DiagnosticHeaders.TriggerCount, triggers.Count.ToString());
#endif
            });
#else
        return DoTriggersFired();
#endif
    }

    /// <summary>
    /// Ends the run of failed fires of each trigger the committed attempt settled: fired, or stored
    /// <c>ERROR</c> because its job would not load.
    /// </summary>
    /// <remarks>
    /// A trigger the attempt did not fire at all — paused, deleted, held back — keeps its count, since
    /// nothing about it was written. Nothing to do while no trigger has a failure counted, which is the
    /// ordinary batch.
    /// </remarks>
    private void ForgetFireFailures(IReadOnlyList<IOperableTrigger> attempt, List<TriggerFiredResult> fired)
    {
        if (fireFailures.IsEmpty)
        {
            return;
        }

        for (int i = 0; i < fired.Count; i++)
        {
            TriggerFiredResult result = fired[i];
            if (result.TriggerFiredBundle != null || result.Exception != null)
            {
                fireFailures.Clear(attempt[i].Key);
            }
        }
    }

    /// <summary>
    /// Stores <c>ERROR</c> each trigger whose fire has failed as many times in a row as
    /// <see cref="MaxConsecutiveFireFailures" /> allows, so that it is not acquired again (#3963).
    /// </summary>
    /// <remarks>
    /// <para>
    /// One short transaction per trigger under the <c>TRIGGER_ACCESS</c> lock, once the batch has
    /// settled: the attempt the failure happened in was rolled back, so the park cannot be part of it.
    /// The row moves only from <c>ACQUIRED</c>, the reservation this batch still holds, so a trigger
    /// paused or deleted in the meantime is left as it is. The scheduler thread then releases the failed
    /// result as it releases any other, which deletes the reservation's fired row and leaves an
    /// <c>ERROR</c> row alone. Nothing is raised to the listeners, as for a job that will not load.
    /// </para>
    /// <para>
    /// A park that fails is logged, and the batch's results are returned all the same: the fires beside
    /// the failed one have committed, and their jobs are the scheduler's to run. The count is kept, so the
    /// trigger's next failure tries again.
    /// </para>
    /// </remarks>
    private async Task ParkFailingTriggers(List<KeyValuePair<TriggerKey, int>> failing, CancellationToken cancellationToken)
    {
        foreach (KeyValuePair<TriggerKey, int> entry in failing)
        {
            TriggerKey triggerKey = entry.Key;
            bool parked;
            try
            {
                parked = await ExecuteInNonManagedTXLock(
                    LockTriggerAccess,
                    async conn =>
                    {
                        try
                        {
                            int updated = await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, StateError, StateAcquired, cancellationToken).ConfigureAwait(false);
                            return updated > 0;
                        }
                        catch (Exception e) when (e is not JobPersistenceException)
                        {
                            throw new JobPersistenceException($"Couldn't store trigger '{triggerKey}' ERROR: " + e.Message, e);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Log.ErrorException("Unable to set trigger state to ERROR.", e);
                continue;
            }

            fireFailures.Clear(triggerKey);
            if (parked)
            {
                Log.Error($"Trigger {triggerKey} failed to fire {entry.Value} times in a row and is stored ERROR; ResetTriggerFromErrorState returns it once the cause is fixed");
            }
        }
    }

    /// <summary>
    /// One attempt at a batch: every trigger fired in turn, in the attempt's transaction.
    /// </summary>
    /// <exception cref="TriggerFireFailedException">
    /// A fire failed for a reason a retry will not cure. The transaction wrapper rolls the attempt back,
    /// and <see cref="TriggersFired" /> runs the batch again without the trigger.
    /// </exception>
    /// <exception cref="JobPersistenceException">
    /// A fire failed transiently. The transaction wrapper retries the whole attempt.
    /// </exception>
    private async Task<List<TriggerFiredResult>> FireBatch(
        ConnectionAndTransactionHolder conn,
        IReadOnlyList<IOperableTrigger> triggers,
        CancellationToken cancellationToken)
    {
        List<TriggerFiredResult> results = new(triggers.Count);

        for (int i = 0; i < triggers.Count; i++)
        {
            IOperableTrigger trigger = triggers[i];
            TriggerFiredResult result;
            try
            {
                // Clone so that trigger.Triggered() mutation doesn't affect retries
                var triggerCopy = (IOperableTrigger) trigger.Clone();
                var bundle = await TriggerFired(conn, triggerCopy, cancellationToken).ConfigureAwait(false);
                result = new TriggerFiredResult(bundle);
            }
            catch (JobPersistenceException jpe)
            {
                if (IsTransient(jpe))
                {
                    throw; // Let ExecuteInNonManagedTXLock retry the whole transaction
                }

                if (!trigger.Key.Equals(conn.SettledFireFailure))
                {
                    throw new TriggerFireFailedException(i, trigger.Key, jpe);
                }

                // TriggerFired stored the trigger ERROR because its job will not load: a failure it
                // settled, which the attempt commits beside the fires around it rather than undoing.
                Log.ErrorException("Caught job persistence exception: " + jpe.Message, jpe);
                result = new TriggerFiredResult(jpe);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A cancellation is not caught: it is the caller asking to stop, so the attempt is rolled
                // back once and reported - by the transaction wrapper, as a JobPersistenceException -
                // rather than fired again without this trigger.
                if (IsTransient(ex))
                {
                    // Wrap as JobPersistenceException so outer retry mechanism can handle it
                    throw new JobPersistenceException("Transient error firing trigger: " + ex.Message, ex);
                }

                throw new TriggerFireFailedException(i, trigger.Key, ex);
            }

            results.Add(result);
        }

        return results;
    }

    /// <summary>
    /// Asked when an attempt's commit reported a failure: whether the fires landed anyway, which is the
    /// case when any fired row this attempt reported fired is <c>EXECUTING</c>.
    /// </summary>
    /// <remarks>
    /// The first fire the attempt reported wrote its trigger's row, so the check waits on that row before
    /// it reads (<see cref="SettleCommitBeingChecked" />).
    /// </remarks>
    private async Task<bool> ValidateFired(
        ConnectionAndTransactionHolder conn,
        List<TriggerFiredResult> result,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (TriggerFiredResult tr in result)
            {
                if (tr.TriggerFiredBundle is { } fired)
                {
                    await SettleCommitBeingChecked(conn, fired.Trigger.Key, cancellationToken).ConfigureAwait(false);
                    break;
                }
            }

            var acquired = await Delegate
                .SelectInstancesFiredTriggerRecords(conn, InstanceId, cancellationToken)
                .ConfigureAwait(false);
            var executingTriggers = new HashSet<string>();
            foreach (FiredTriggerRecord ft in acquired)
            {
                if (StateExecuting.Equals(ft.FireInstanceState))
                {
                    executingTriggers.Add(ft.FireInstanceId!);
                }
            }

            foreach (TriggerFiredResult tr in result)
            {
                if (tr.TriggerFiredBundle != null &&
                    executingTriggers.Contains(tr.TriggerFiredBundle.Trigger.FireInstanceId))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("error validating trigger acquisition", e);
        }
    }

    /// <summary>
    /// The first statement of a check after a failed commit: waits until the commit being checked has
    /// landed or rolled back, by writing a trigger row that commit wrote (#4259).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A commit can still be settling on the database when the client hears that it failed. A read does
    /// not see it until then, so a check that only read answered "it did not land" for a commit that did.
    /// The fire was then released and its occurrence lost, and a job that disallows concurrent execution
    /// had its other triggers left <c>BLOCKED</c> unless the release could see the commit.
    /// </para>
    /// <para>
    /// A write waits on the row lock that commit holds, so the read after it gets the true answer. Asked of
    /// any delegate derived from <see cref="StdAdoDelegate" />, Quartz's or not. Any other delegate's check
    /// reads alone, as before. A healthy commit asks nothing, so this costs one statement after a failed
    /// commit and nothing else.
    /// </para>
    /// </remarks>
    /// <param name="conn">The check's unit of work.</param>
    /// <param name="triggerKey">A trigger whose row the commit being checked wrote.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private Task SettleCommitBeingChecked(ConnectionAndTransactionHolder conn, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        return Delegate is StdAdoDelegate std ? std.SettleTriggerRow(conn, triggerKey, cancellationToken) : Task.CompletedTask;
    }

    /// <summary>
    /// What the fire of a trigger acquired earlier decides on: the trigger's state and next fire time, and
    /// whether the reservation the acquisition wrote is still there (#4323).
    /// </summary>
    /// <remarks>
    /// One statement through a delegate Quartz ships. Any other delegate is asked the members it may have
    /// overridden: the trigger's state, as the fire has always asked it; then, only for a row that is
    /// <c>ACQUIRED</c>, which is the one case the answer decides, the trigger's fired-trigger rows; and only
    /// while this acquisition's reservation is among them, the trigger's status, for the fire time it holds.
    /// </remarks>
    private async Task<(string State, DateTimeOffset? NextFireTimeUtc, bool Reserved)> ReadAcquiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken)
    {
        if (Delegate is StdAdoDelegate { IsShipped: true } shipped)
        {
            return await shipped.SelectTriggerStateForFire(conn, trigger.Key, trigger.FireInstanceId, cancellationToken).ConfigureAwait(false);
        }

        string state = await Delegate.SelectTriggerState(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
        if (!StateAcquired.Equals(state))
        {
            return (state, null, false);
        }

        bool reserved = false;
        IReadOnlyCollection<FiredTriggerRecord> held = await Delegate.SelectFiredTriggerRecords(conn, trigger.Key.Name, trigger.Key.Group, cancellationToken).ConfigureAwait(false);
        foreach (FiredTriggerRecord row in held)
        {
            if (row.FireInstanceId == trigger.FireInstanceId && StateAcquired.Equals(row.FireInstanceState))
            {
                reserved = true;
                break;
            }
        }

        if (!reserved)
        {
            return (state, null, false);
        }

        TriggerStatus? status = await Delegate.SelectTriggerStatus(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
        return (state, status?.NextFireTimeUtc, true);
    }

    protected virtual async Task<TriggerFiredBundle?> TriggerFired(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        IJobDetail? job;
        ICalendar? cal = null;

        // Make sure trigger wasn't deleted, paused, or completed...
        try
        {
            // if trigger was deleted, state will be StateDeleted
            (string state, DateTimeOffset? storedNextFireTime, bool reserved) = await ReadAcquiredTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
            if (!state.Equals(StateAcquired))
            {
                return null;
            }

            // ACQUIRED says that somebody holds the row, not that this node does. The acquisition fired here
            // is still this node's while its reservation is: a replace of the trigger cancels the
            // reservations of the trigger it replaces, and another node may have acquired the replacement.
            // Fired anyway, the copy held here wrote its definition over the replacement by key, and its
            // release undid the other node's acquisition (#4323). And the copy still describes the row while
            // the fire time it holds is the row's: one another node fired since, its pause and resume having
            // let that node acquire it, has run.
            if (!reserved || storedNextFireTime != trigger.GetNextFireTimeUtc())
            {
                return null;
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't select trigger state: " + e.Message, e);
        }

        try
        {
            job = await RetrieveJob(conn, trigger.JobKey, cancellationToken).ConfigureAwait(false);
            if (job == null)
            {
                return null;
            }
        }
        catch (JobPersistenceException jpe)
        {
            try
            {
                Log.ErrorException("Error retrieving job, setting trigger state to ERROR.", jpe);
                await Delegate.UpdateTriggerState(conn, trigger.Key, StateError, cancellationToken).ConfigureAwait(false);

                // Settled: the trigger is stored ERROR so that it is not acquired again, and the batch
                // commits that beside the fires around it, where any other failed fire is rolled back
                // (#3931). Only once the write has gone through: a failed one settles nothing.
                conn.SettledFireFailure = trigger.Key;
            }
            catch (Exception sqle)
            {
                Log.ErrorException("Unable to set trigger state to ERROR.", sqle);
            }
            throw;
        }

        // Cluster-safe check: prevent concurrent execution across nodes for
        // [DisallowConcurrentExecution] jobs by checking the FIRED_TRIGGERS table.
        // This runs under the TRIGGER_ACCESS lock, providing serialized access.
        // The current trigger's own fired record has JOB_NAME=null (set during
        // AcquireNextTrigger) so it won't appear in the query results.
        if (job.ConcurrentExecutionDisallowed)
        {
            try
            {
                bool alreadyExecuting = await IsJobCurrentlyExecuting(conn, trigger.JobKey, cancellationToken).ConfigureAwait(false);
                if (alreadyExecuting)
                {
                    Log.Info($"Not firing trigger {trigger.Key} for [DisallowConcurrentExecution] job {trigger.JobKey} - already executing on another node.");
                    return null;
                }
            }
            catch (Exception e)
            {
                throw new JobPersistenceException($"Couldn't check concurrent execution for job '{trigger.JobKey}': " + e.Message, e);
            }
        }

        if (trigger.CalendarName != null)
        {
            cal = await RetrieveCalendar(conn, trigger.CalendarName, cancellationToken).ConfigureAwait(false);
            if (cal == null)
            {
                Log.Warn($"Trigger {trigger.Key} references calendar '{trigger.CalendarName}', which does not exist - the fire was skipped and the trigger will not run until the calendar is added or the reference is cleared.");
                return null;
            }
        }

        try
        {
            await Delegate.UpdateFiredTrigger(conn, trigger, StateExecuting, job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't update fired trigger: " + e.Message, e);
        }

        // Auto-pin: when preferred node is the "*" sentinel, claim the trigger by assigning this
        // node's instance id and flagging it as auto-claimed. When it is some OTHER node's id and
        // already auto-claimed, that node was stale or dead at acquisition time (the acquisition
        // SQL only releases another node's pin via the liveness fallback), so steal the pin —
        // sticky failover converges to a live node.
        // The write is a compare-and-swap against the value observed at acquire time,
        // so a concurrent change (an UpdateTriggerDetails re-pin or clear between acquisition
        // and firing, or ClusterRecover's reset to "*") wins over the claim instead of being
        // clobbered by it. Explicit pins (AUTO = false) are never re-pinned here.
        // Skipped when acquisition was kept on the legacy (unfiltered) path for a custom
        // delegate: the acquisition SQL did not apply the liveness filter this steal relies on,
        // so claiming here would re-steal on every fire and never stabilize on one node.
        if (optionalColumnsProbed
            && nextVersionDelegate is { HasPreferredNodeColumn: true }
            && !suppressPreferredNodeAcquisition
            && trigger is INextVersionTrigger nvtPrefNode)
        {
            string? rawPreferredNode = nvtPrefNode.PreferredNode;
            bool rawPreferredNodeAuto = nvtPrefNode.IsPreferredNodeAuto;
            bool claimUnpinned = rawPreferredNode == StdAdoConstants.AutoPinSentinel;
            bool stealFromStaleNode = rawPreferredNode != null
                && rawPreferredNodeAuto
                && rawPreferredNode != InstanceId;
            if (claimUnpinned || stealFromStaleNode)
            {
                int claimed = await nextVersionDelegate.UpdateTriggerPreferredNodeConditional(
                    conn, trigger.Key, InstanceId, preferredNodeAuto: true,
                    rawPreferredNode!, rawPreferredNodeAuto, cancellationToken).ConfigureAwait(false);
                if (claimed > 0)
                {
                    // Mirror the persisted value; not dirty — the row already holds it
                    nvtPrefNode.SetPreferredNodeRaw(InstanceId, auto: true, markDirty: false);
                }
                // else the pin changed concurrently: leave the concurrent value in place. The
                // in-memory value is stale but not dirty, so the StoreTrigger → UpdateTrigger
                // below will not write it back; the next acquisition reloads the current value.
            }
        }

        // Read saved original fire time from trigger (populated by SelectTrigger when column exists)
        DateTimeOffset? scheduledFireTime = (trigger as AbstractTrigger)?.MisfiredFromFireTimeUtc;
        if (scheduledFireTime.HasValue && Delegate is INextVersionDelegate misfireDelegate)
        {
            // Clear so it doesn't persist beyond this firing
            await misfireDelegate.ClearMisfireOriginalFireTime(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
        }

        DateTimeOffset? prevFireTime = trigger.GetPreviousFireTimeUtc();

        // call triggered - to update the trigger's next-fire-time state...
        trigger.Triggered(cal);

        string state2 = StateWaiting;
        bool force = true;

        if (job.ConcurrentExecutionDisallowed)
        {
            state2 = StateBlocked;
            force = false;
            try
            {
                await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, job.Key, StateBlocked, StateWaiting, cancellationToken).ConfigureAwait(false);
                await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, job.Key, StateBlocked, StateAcquired, cancellationToken).ConfigureAwait(false);
                await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, job.Key, StatePausedBlocked, StatePaused, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw new JobPersistenceException("Couldn't update states of blocked triggers: " + e.Message, e);
            }
        }

        if (!trigger.GetNextFireTimeUtc().HasValue)
        {
            state2 = StateComplete;
            force = true;
        }

        await StoreTrigger(conn, trigger, job, true, state2, force, false, cancellationToken).ConfigureAwait(false);

        job.JobDataMap.ClearDirtyFlag();

        return new TriggerFiredBundle(
            job,
            trigger,
            cal,
            trigger.Key.Group.Equals(SchedulerConstants.DefaultRecoveryGroup),
            SystemTime.UtcNow(),
            scheduledFireTime ?? trigger.GetPreviousFireTimeUtc(),
            prevFireTime,
            trigger.GetNextFireTimeUtc());
    }

    /// <summary>
    /// Inform the <see cref="IJobStore" /> that the scheduler has completed the
    /// firing of the given <see cref="ITrigger" /> (and the execution its
    /// associated <see cref="IJob" />), and that the <see cref="JobDataMap" />
    /// in the given <see cref="IJobDetail" /> should be updated if the <see cref="IJob" />
    /// is stateful.
    /// </summary>
    public virtual async Task TriggeredJobComplete(
        IOperableTrigger trigger,
        IJobDetail jobDetail,
        SchedulerInstruction triggerInstCode,
        CancellationToken cancellationToken = default)
    {
        // Completion bookkeeping belongs to the scheduler, not to the job, and it retries a failing
        // JobPersistenceException until it succeeds. If a job body left an enlistment behind, this
        // would borrow a connection whose transaction is long gone and retry against it forever,
        // leaving the fired trigger uncleaned and its DisallowConcurrentExecution siblings blocked.
        using IDisposable suppression = AmbientConnection.Suppress();

#if DIAGNOSTICS_SOURCE
        await jobStoreDiagnostics.Trace(
            OperationName.JobStore.TriggeredJobComplete,
            () => RetryExecuteInNonManagedTXLock(
                LockTriggerAccess,
                conn => TriggeredJobComplete(conn, trigger, jobDetail, triggerInstCode, cancellationToken),
                cancellationToken),
            activity =>
            {
                activity.AddTag(DiagnosticHeaders.TriggerGroup, trigger.Key.Group);
                activity.AddTag(DiagnosticHeaders.TriggerName, trigger.Key.Name);
                activity.AddTag(DiagnosticHeaders.JobGroup, jobDetail.Key.Group);
                activity.AddTag(DiagnosticHeaders.JobName, jobDetail.Key.Name);
            }).ConfigureAwait(false);
#else
        await RetryExecuteInNonManagedTXLock(
            LockTriggerAccess,
            conn => TriggeredJobComplete(conn, trigger, jobDetail, triggerInstCode, cancellationToken),
            cancellationToken).ConfigureAwait(false);
#endif
    }

    protected virtual async Task TriggeredJobComplete(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        IJobDetail jobDetail,
        SchedulerInstruction triggerInstCode,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (triggerInstCode == SchedulerInstruction.DeleteTrigger)
            {
                if (!trigger.GetNextFireTimeUtc().HasValue)
                {
                    // double check for possible reschedule within job
                    // execution, which would cancel the need to delete...
                    var stat = await Delegate.SelectTriggerStatus(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                    if (stat != null && !stat.NextFireTimeUtc.HasValue)
                    {
                        await RemoveTrigger(conn, trigger.Key, jobDetail, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    await RemoveTrigger(conn, trigger.Key, jobDetail, cancellationToken).ConfigureAwait(false);
                    conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
                }
            }
            else if (triggerInstCode == SchedulerInstruction.SetTriggerComplete)
            {
                await Delegate.UpdateTriggerState(conn, trigger.Key, StateComplete, cancellationToken).ConfigureAwait(false);
                conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
            }
            else if (triggerInstCode == SchedulerInstruction.SetTriggerError)
            {
                Log.Info("Trigger " + trigger.Key + " set to ERROR state.");
                await Delegate.UpdateTriggerState(conn, trigger.Key, StateError, cancellationToken).ConfigureAwait(false);
                conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
            }
            else if (triggerInstCode == SchedulerInstruction.SetAllJobTriggersComplete)
            {
                await Delegate.UpdateTriggerStatesForJob(conn, trigger.JobKey, StateComplete, cancellationToken).ConfigureAwait(false);
                conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
            }
            else if (triggerInstCode == SchedulerInstruction.SetAllJobTriggersError)
            {
                Log.Info("All triggers of Job " + trigger.JobKey + " set to ERROR state.");
                await Delegate.UpdateTriggerStatesForJob(conn, trigger.JobKey, StateError, cancellationToken).ConfigureAwait(false);
                conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;
            }
            else if (!trigger.GetNextFireTimeUtc().HasValue)
            {
                // Every instruction that settles the trigger is above, so what reaches here is a
                // firing that never happened - one a job listener abandoned, or one the scheduler
                // could not dispatch - completed with no instruction. That settles nothing about the
                // schedule of a trigger that can fire again, and for those this branch is not taken.
                // This one cannot fire again: TriggerFired stored it COMPLETE because firing left it
                // with no fire time, and outside a cluster nothing ever sweeps a COMPLETE row up, so
                // the trigger is one GetTrigger keeps handing back for good (#3507). The row is
                // deleted the way the DeleteTrigger branch above deletes one.
                var stat = await Delegate.SelectTriggerStatus(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
                if (stat != null && !stat.NextFireTimeUtc.HasValue)
                {
                    // Read back rather than trusted, exactly as the DeleteTrigger branch does: the
                    // trigger may have been rescheduled while the firing was in flight, and a trigger
                    // with a fire time ahead of it is nobody's leftover.
                    await RemoveTrigger(conn, trigger.Key, jobDetail, cancellationToken).ConfigureAwait(false);
                }
            }

            if (jobDetail.ConcurrentExecutionDisallowed)
            {
                await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobDetail.Key, StateWaiting, StateBlocked, cancellationToken).ConfigureAwait(false);
                await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jobDetail.Key, StatePaused, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
                conn.SignalSchedulingChangeOnTxCompletion = SchedulerConstants.SchedulingSignalDateTime;

                // The triggers just let go of may have misfired while they were blocked (#1646).
                await HandleMisfiresOfUnblockedTriggers(conn, jobDetail.Key, cancellationToken).ConfigureAwait(false);
            }
            if (jobDetail.PersistJobDataAfterExecution)
            {
                try
                {
                    if (jobDetail.JobDataMap.Dirty)
                    {
                        await Delegate.UpdateJobData(conn, jobDetail, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (IOException e)
                {
                    throw new JobPersistenceException("Couldn't serialize job data: " + e.Message, e);
                }
                catch (Exception e)
                {
                    throw new JobPersistenceException("Couldn't update job data: " + e.Message, e);
                }
            }
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't update trigger state(s): " + e.Message, e);
        }

        try
        {
            await Delegate.DeleteFiredTrigger(conn, trigger.FireInstanceId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Couldn't delete fired trigger: " + e.Message, e);
        }
    }

    /// <summary>
    /// Handles the misfires of the triggers a <see cref="DisallowConcurrentExecutionAttribute" /> job's
    /// completion has just let go of: a trigger blocked behind a long run can be late by more than the
    /// misfire threshold by the time it is released (#1646).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the job's misfired <c>WAITING</c> triggers are read, by the misfire handler's own predicate,
    /// so a completion costs the same however long the job's backlog is. It used to load every trigger of
    /// the job, read each one's state and load each waiting one again, all under <c>TRIGGER_ACCESS</c>:
    /// about seven statements per waiting trigger, per completion (#4167).
    /// </para>
    /// <para>
    /// A delegate that cannot ask for them has the job's trigger keys and each one's state read instead,
    /// and <see cref="HandleMisfireOfUnblockedTrigger" /> holds every candidate to the same rule, so both
    /// paths handle the same triggers.
    /// </para>
    /// </remarks>
    private async Task HandleMisfiresOfUnblockedTriggers(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        // One instant for the whole completion, so the query and the check after it agree on what is late.
        DateTimeOffset misfireTime = MisfireTime;

        if (Delegate is INextVersionDelegate nextVersionDelegate)
        {
            List<TriggerKey> misfired = await nextVersionDelegate.SelectMisfiredTriggersOfJobInState(conn, jobKey, StateWaiting, misfireTime, cancellationToken).ConfigureAwait(false);
            foreach (TriggerKey triggerKey in misfired)
            {
                await HandleMisfireOfUnblockedTrigger(conn, triggerKey, misfireTime, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        IReadOnlyCollection<TriggerKey> triggerKeys = await Delegate.SelectTriggerNamesForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);
        foreach (TriggerKey triggerKey in triggerKeys)
        {
            // Only the triggers the completion let go of; a paused one accrues no misfire until it is resumed.
            string state = await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            if (state.Equals(StateWaiting))
            {
                await HandleMisfireOfUnblockedTrigger(conn, triggerKey, misfireTime, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Applies the misfire policy of one trigger a serial job's completion let go of, when it is one the
    /// misfire handler would take: late by more than the misfire threshold, with a policy other than
    /// <see cref="MisfireInstruction.IgnoreMisfirePolicy" />. A policy that leaves the trigger no fire time
    /// stores it <c>COMPLETE</c>, and it is deleted rather than left for <c>GetTrigger</c> to keep handing
    /// back (#1646).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A late trigger that ignores misfires is fired late as it is, which is what acquisition, the misfire
    /// handler and <c>RAMJobStore</c> do with it. It used to be reported misfired here and written back
    /// unchanged.
    /// </para>
    /// <para>
    /// A policy that throws fails that trigger alone: it stays <c>WAITING</c> for the misfire handler, or is
    /// stored <c>ERROR</c> at the limit and kept, and the completion commits (#4006).
    /// </para>
    /// </remarks>
    private async Task HandleMisfireOfUnblockedTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        DateTimeOffset misfireTime,
        CancellationToken cancellationToken)
    {
        IOperableTrigger? trig;
        try
        {
            trig = await RetrieveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }
        catch (JobPersistenceException e) when (IsUnreadableRow(e))
        {
            // A late trigger of the job whose row cannot be turned back into a trigger failed the completion, which
            // was then retried for ever. Stored ERROR, it is not this completion's to settle.
            if (await TryParkUnreadableTrigger(conn, triggerKey, StateWaiting, e, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            throw new JobPersistenceException($"Couldn't update misfired trigger '{triggerKey}': {e.Message}", e);
        }

        bool storedComplete;
        try
        {
            DateTimeOffset? nextFireTime = trig?.GetNextFireTimeUtc();
            if (trig is null
                || !nextFireTime.HasValue
                || nextFireTime.Value > misfireTime
                || trig.MisfireInstruction == MisfireInstruction.IgnoreMisfirePolicy)
            {
                return;
            }

            // Stored without StoreTrigger's blocked-state check, which is what recovering skips and nothing
            // else: the completion has just let go of the job, and the check would find the completing
            // firing's own FIRED_TRIGGERS row, deleted only after this pass, and store the trigger BLOCKED
            // with nothing left to let it go (#4175). The optimized path writes WAITING the same way.
            MisfireOutcome outcome = Delegate is INextVersionDelegate
                ? await DoUpdateOfMisfiredTriggerOptimized(conn, trig, StateWaiting, batchCalendarCache: null, cancellationToken).ConfigureAwait(false)
                : await DoUpdateOfMisfiredTrigger(conn, trig, forceState: false, newStateIfNotComplete: StateWaiting, recovering: true, cancellationToken).ConfigureAwait(false);

            // Both paths store COMPLETE exactly when the applied policy left no fire time, so there is no
            // state to read back.
            storedComplete = outcome == MisfireOutcome.Applied && !trig.GetNextFireTimeUtc().HasValue;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException($"Couldn't update misfired trigger '{triggerKey}': {e.Message}", e);
        }

        if (storedComplete)
        {
            await RemoveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        }
    }

    //---------------------------------------------------------------------------
    // Management methods
    //---------------------------------------------------------------------------

    protected internal async Task<RecoverMisfiredJobsResult> DoRecoverMisfires(
        Guid requestorId,
        CancellationToken cancellationToken)
    {
        // Misfire recovery is the scheduler's own work and commits on its own schedule, so it must
        // not run inside a transaction the application owns.
        using IDisposable suppression = AmbientConnection.Suppress();

        bool transOwner = false;
        ConnectionAndTransactionHolder? conn = null;
        try
        {
            RecoverMisfiredJobsResult result = RecoverMisfiredJobsResult.NoOp;
            int staleCount = 0;

            if (LockAllOperations)
            {
                // For SQLite: acquire lock before opening connection to avoid
                // "database is locked" errors from concurrent serializable transactions.
                // Skip the double-check optimization since in-memory lock is cheap.
                transOwner = await LockHandler.ObtainLock(requestorId, null, LockTriggerAccess, cancellationToken).ConfigureAwait(false);
                conn = GetNonManagedTXConnection();
                result = await RecoverMisfiredJobs(conn, false, cancellationToken).ConfigureAwait(false);
                staleCount = await RecoverStaleAcquiredTriggers(conn, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                conn = GetNonManagedTXConnection();

                // Before we make the potentially expensive call to acquire the
                // trigger lock, peek ahead to see if it is likely we would find
                // misfired triggers requiring recovery.
                int misfireCount = DoubleCheckLockMisfireHandler
                    ? await Delegate.CountMisfiredTriggersInState(conn, StateWaiting, MisfireTime, cancellationToken).ConfigureAwait(false)
                    : int.MaxValue;

                if (Log.IsDebugEnabled())
                {
                    Log.DebugFormat("Found {0} triggers that missed their scheduled fire-time.", misfireCount);
                }

                if (misfireCount > 0)
                {
                    transOwner = await LockHandler.ObtainLock(requestorId, conn, LockTriggerAccess, cancellationToken).ConfigureAwait(false);

                    result = await RecoverMisfiredJobs(conn, false, cancellationToken).ConfigureAwait(false);
                    staleCount = await RecoverStaleAcquiredTriggers(conn, cancellationToken).ConfigureAwait(false);
                }
                else if (await HasStaleAcquiredTriggers(conn, cancellationToken).ConfigureAwait(false))
                {
                    // Even when no misfired triggers exist, check for triggers stuck
                    // in ACQUIRED state (e.g., from a failed ReleaseAcquiredTrigger call)
                    transOwner = await LockHandler.ObtainLock(requestorId, conn, LockTriggerAccess, cancellationToken).ConfigureAwait(false);
                    staleCount = await RecoverStaleAcquiredTriggers(conn, cancellationToken).ConfigureAwait(false);
                }
            }

            // Include stale recovery count so the caller signals the scheduler thread
            if (staleCount > 0)
            {
                int totalCount = result.ProcessedMisfiredTriggerCount + staleCount;
                DateTimeOffset earliestNewTime = result.EarliestNewTime < SystemTime.UtcNow()
                    ? result.EarliestNewTime
                    : SystemTime.UtcNow();
                result = new RecoverMisfiredJobsResult(result.HasMoreMisfiredTriggers, totalCount, earliestNewTime);
            }

            CommitConnection(conn, false);
            conn.RunAfterCommit();
            return result;
        }
        catch (JobPersistenceException jpe)
        {
            RollbackConnection(conn, jpe);
            throw;
        }
        catch (Exception e)
        {
            RollbackConnection(conn, e);
            throw new JobPersistenceException("Database error recovering from misfires.", e);
        }
        finally
        {
            try
            {
                await ReleaseLock(requestorId, LockTriggerAccess, transOwner, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                CleanupConnection(conn);
            }
        }
    }

    protected internal virtual void SignalSchedulingChangeImmediately(DateTimeOffset? candidateNewNextFireTime)
    {
        schedSignaler.SignalSchedulingChange(candidateNewNextFireTime);
    }

    /// <summary>
    /// Holds back a scheduling change signal until the transaction the application owns has
    /// completed. Signalling while our rows are still uncommitted would send the scheduler thread
    /// looking for a trigger it cannot see yet, and it would then wait out the idle interval before
    /// looking again.
    /// </summary>
    internal void SignalSchedulingChangeOnApplicationCommit(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset? candidateNewNextFireTime)
    {
        EnlistedConnection? enlisted = conn.BorrowedFrom;
        if (enlisted == null)
        {
            SignalSchedulingChangeImmediately(candidateNewNextFireTime);
            return;
        }

        // Accumulate on the enlistment rather than in the handler, so every operation in the scope
        // contributes and the earliest candidate wins. Capturing one operation's time in a closure
        // would let a later, sooner trigger go unannounced until the idle wait expired.
        enlisted.DeferSignal(candidateNewNextFireTime, SignalSchedulingChangeImmediately);

        Transaction? ambient = Transaction.Current;
        if (ambient == null)
        {
            // A bare DbTransaction reports no outcome, so the enlistment scope's disposal is the only
            // moment we have; the caller is documented to dispose it after committing.
            return;
        }

        // An ambient transaction does report its outcome, and reports it after the enlistment scope is
        // disposed, so let it own the signal: nothing is raised when the application rolls back.
        // Hooked once per enlistment - a scope that schedules hundreds of jobs would otherwise
        // accumulate that many handlers and fire them all back to back, each able to knock the
        // scheduler off its acquired triggers.
        enlisted.SignalOwnedByAmbient = true;

        if (enlisted.AmbientSignalHooked)
        {
            return;
        }

        enlisted.AmbientSignalHooked = true;
        ambient.TransactionCompleted += (_, e) =>
        {
            if (e.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
            {
                enlisted.FlushSignal();
            }
        };
    }

    //---------------------------------------------------------------------------
    // Cluster management methods
    //---------------------------------------------------------------------------

    protected bool firstCheckIn = true;

    /// <summary>
    /// When this node last recorded that it is alive — or last failed to read the state table, which
    /// stamps it too, so that <see cref="CalcFailedIfAfter" /> does not count this node's own outage
    /// against its peers. That second writer is why <see cref="ClusterManager" /> keeps its own record
    /// of the last check-in that reached the database and times its retries from that (#3777).
    /// </summary>
    protected internal DateTimeOffset LastCheckin { get; set; } = SystemTime.UtcNow();

    protected internal virtual async Task<bool> DoCheckin(
        Guid requestorId,
        CancellationToken cancellationToken = default)
    {
        // Cluster check-in has to run in a transaction of its own to avoid deadlocking under
        // recovery, so it must never borrow a connection the application enlisted.
        using IDisposable suppression = AmbientConnection.Suppress();

        int maxRetries = MaxTransientRetries;
        int totalAttempts = maxRetries + 1;
        for (int attempt = 1; attempt <= totalAttempts; attempt++)
        {
            bool transOwner = false;
            bool transStateOwner = false;
            bool recovered = false;

            ConnectionAndTransactionHolder conn = GetNonManagedTXConnection();
            try
            {
                // Other than the first time, always checkin first to make sure there is
                // work to be done before we acquire the lock (since that is expensive,
                // and is almost never necessary).  This must be done in a separate
                // transaction to prevent a deadlock under recovery conditions.
                IReadOnlyList<SchedulerStateRecord>? failedRecords = null;
                if (!firstCheckIn)
                {
                    failedRecords = await ClusterCheckIn(conn, cancellationToken).ConfigureAwait(false);
                    CommitConnection(conn, true);
                }

                if (firstCheckIn || failedRecords != null && failedRecords.Count > 0)
                {
                    transStateOwner = await LockHandler.ObtainLock(requestorId, conn, LockStateAccess, cancellationToken).ConfigureAwait(false);

                    // Now that we own the lock, make sure we still have work to do.
                    // The first time through, we also need to make sure we update/create our state record
                    if (firstCheckIn)
                    {
                        failedRecords = await ClusterCheckIn(conn, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        failedRecords = await FindFailedInstances(conn, cancellationToken).ConfigureAwait(false);
                    }

                    if (failedRecords.Count > 0)
                    {
                        transOwner = await LockHandler.ObtainLock(requestorId, conn, LockTriggerAccess, cancellationToken).ConfigureAwait(false);
                        //getLockHandler().obtainLock(conn, LockJobAccess);

                        await ClusterRecover(conn, failedRecords, cancellationToken).ConfigureAwait(false);
                        recovered = true;
                    }
                }

                CommitConnection(conn, false);

                firstCheckIn = false;
                return recovered;
            }
            catch (JobPersistenceException jpe)
            {
                RollbackConnection(conn, jpe);
                if (attempt < totalAttempts && IsTransient(jpe))
                {
                    Log.WarnException($"Transient exception on attempt {attempt} of {totalAttempts} in DoCheckin, will retry after {TransientRetryInterval}", jpe);
                }
                else
                {
                    throw;
                }
            }
            finally
            {
                try
                {
                    await ReleaseLock(requestorId, LockTriggerAccess, transOwner, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        await ReleaseLock(requestorId, LockStateAccess, transStateOwner, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        CleanupConnection(conn);
                    }
                }
            }

            // Delay before the next attempt
            await Task.Delay(TransientRetryInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("DoCheckin retry loop exited unexpectedly");
    }

    /// <summary>
    /// Get a list of all scheduler instances in the cluster that may have failed.
    /// This includes this scheduler if it is checking in for the first time.
    /// </summary>
    protected virtual async Task<IReadOnlyList<SchedulerStateRecord>> FindFailedInstances(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            List<SchedulerStateRecord> failedInstances = new List<SchedulerStateRecord>();
            bool foundThisScheduler = false;

            var states = await Delegate.SelectSchedulerStateRecords(conn, null, cancellationToken).ConfigureAwait(false);

            foreach (SchedulerStateRecord rec in states)
            {
                // find own record...
                if (rec.SchedulerInstanceId.Equals(InstanceId))
                {
                    foundThisScheduler = true;
                    if (firstCheckIn)
                    {
                        failedInstances.Add(rec);
                    }
                }
                else
                {
                    // find failed instances...
                    if (CalcFailedIfAfter(rec) < SystemTime.UtcNow())
                    {
                        failedInstances.Add(rec);
                    }
                }
            }

            // The first time through, also check for orphaned fired triggers.
            if (firstCheckIn)
            {
                failedInstances.AddRange(await FindOrphanedFailedInstances(conn, states, cancellationToken).ConfigureAwait(false));
            }

            // If not the first time but we didn't find our own instance, then
            // Someone must have done recovery for us.
            if (!foundThisScheduler && !firstCheckIn)
            {
                // TODO: revisit when handle self-failed-out impl'ed (see TODO in clusterCheckIn() below)
                Log.Warn(
                    "This scheduler instance (" + InstanceId + ") is still " +
                    "active but was recovered by another instance in the cluster.  " +
                    "This may cause inconsistent behavior.");
            }

            return failedInstances;
        }
        catch (Exception e)
        {
            LastCheckin = SystemTime.UtcNow();
            throw new JobPersistenceException("Failure identifying failed instances when checking-in: "
                                              + e.Message, e);
        }
    }

    /// <summary>
    /// Create dummy <see cref="SchedulerStateRecord" /> objects for fired triggers
    /// that have no scheduler state record.  Checkin timestamp and interval are
    /// left as zero on these dummy <see cref="SchedulerStateRecord" /> objects.
    /// </summary>
    /// <param name="conn"></param>
    /// <param name="schedulerStateRecords">List of all current <see cref="SchedulerStateRecord" />s</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async Task<IReadOnlyList<SchedulerStateRecord>> FindOrphanedFailedInstances(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<SchedulerStateRecord> schedulerStateRecords,
        CancellationToken cancellationToken)
    {
        List<SchedulerStateRecord> orphanedInstances = new List<SchedulerStateRecord>();

        var names = await Delegate.SelectFiredTriggerInstanceNames(conn, cancellationToken).ConfigureAwait(false);
        var allFiredTriggerInstanceNames = new HashSet<string>(names);
        if (allFiredTriggerInstanceNames.Count > 0)
        {
            foreach (SchedulerStateRecord rec in schedulerStateRecords)
            {
                allFiredTriggerInstanceNames.Remove(rec.SchedulerInstanceId);
            }

            foreach (string name in allFiredTriggerInstanceNames)
            {
                SchedulerStateRecord orphanedInstance = new SchedulerStateRecord();
                orphanedInstance.SchedulerInstanceId = name;

                orphanedInstances.Add(orphanedInstance);

                Log.Warn("Found orphaned fired triggers for instance: " + orphanedInstance.SchedulerInstanceId);
            }
        }

        return orphanedInstances;
    }

    protected DateTimeOffset CalcFailedIfAfter(SchedulerStateRecord rec)
    {
        TimeSpan passed = SystemTime.UtcNow() - LastCheckin;
        TimeSpan ts = rec.CheckinInterval > passed ? rec.CheckinInterval : passed;
        return rec.CheckinTimestamp.Add(ts).Add(ClusterCheckinMisfireThreshold);
    }

    protected virtual async Task<IReadOnlyList<SchedulerStateRecord>> ClusterCheckIn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        var failedInstances = await FindFailedInstances(conn, cancellationToken).ConfigureAwait(false);
        try
        {
            // TODO: handle self-failed-out

            // check in...
            var checkinTime = SystemTime.UtcNow();
            if (await Delegate.UpdateSchedulerState(conn, InstanceId, checkinTime, cancellationToken).ConfigureAwait(false) == 0)
            {
                await Delegate.InsertSchedulerState(conn, InstanceId, checkinTime, ClusterCheckinInterval, cancellationToken).ConfigureAwait(false);
            }
            LastCheckin = checkinTime;
        }
        catch (Exception e)
        {
            throw new JobPersistenceException("Failure updating scheduler state when checking-in: " + e.Message, e);
        }

        return failedInstances;
    }

    protected virtual async Task ClusterRecover(
        ConnectionAndTransactionHolder conn,
        IReadOnlyList<SchedulerStateRecord> failedInstances,
        CancellationToken cancellationToken = default)
    {
        if (failedInstances.Count > 0)
        {
            long recoverIds = SystemTime.UtcNow().Ticks;

            LogWarnIfNonZero(failedInstances.Count,
                "ClusterManager: detected " + failedInstances.Count + " failed or restarted instances.");
            try
            {
                foreach (SchedulerStateRecord rec in failedInstances)
                {
                    Log.Info("ClusterManager: Scanning for instance \"" + rec.SchedulerInstanceId +
                             "\"'s failed in-progress jobs.");

                    var firedTriggerRecs = await Delegate.SelectInstancesFiredTriggerRecords(conn, rec.SchedulerInstanceId, cancellationToken).ConfigureAwait(false);

                    int acquiredCount = 0;
                    int recoveredCount = 0;
                    int otherCount = 0;

                    var triggerKeys = new HashSet<TriggerKey>();

                    // Determine whether to preserve EXECUTING fired trigger records for
                    // DisallowConcurrentExecution jobs. On the first detection the node may
                    // still be alive, so we preserve the record and give it a grace period.
                    // Once the grace period expires (elapsed time exceeds two failure detection
                    // cycles), full cleanup is performed. This decision is derived entirely from
                    // DB state so all cluster nodes make the same choice (#2817).
                    //
                    // Except for this node's own previous run, which its first check-in recovers: there
                    // is no doubt about whether that one is still alive, and there is no second detection
                    // to leave the rows for — the check-in that follows writes a fresh timestamp over the
                    // row every later scan would have judged by. A deferral here is a fired-trigger row
                    // nothing ever settles and, for a job that disallows concurrent execution, a trigger
                    // left BLOCKED behind an execution that ended with the process (#3759).
                    bool isOrphanedInstance = rec.CheckinInterval == default && rec.CheckinTimestamp == default;
                    bool canDeferRecovery;
                    if (isOrphanedInstance || rec.SchedulerInstanceId.Equals(InstanceId))
                    {
                        canDeferRecovery = false;
                    }
                    else
                    {
                        TimeSpan elapsed = SystemTime.UtcNow() - rec.CheckinTimestamp;
                        TimeSpan gracePeriod = rec.CheckinInterval.Add(rec.CheckinInterval).Add(ClusterCheckinMisfireThreshold);
                        canDeferRecovery = elapsed < gracePeriod;
                    }
                    HashSet<string>? preservedFireInstanceIds = null;
                    int deferredCount = 0;

                    foreach (FiredTriggerRecord ftRec in firedTriggerRecs)
                    {
                        TriggerKey tKey = ftRec.TriggerKey!;
                        JobKey? jKey = ftRec.JobKey;

                        triggerKeys.Add(tKey);

                        // For timed-out (non-orphan) instances on first detection, preserve
                        // EXECUTING records for DisallowConcurrentExecution jobs. The node may
                        // still be alive and running the job. If it truly died, on the second
                        // detection (after the grace period) full cleanup will be performed.
                        if (canDeferRecovery
                            && ftRec.FireInstanceState!.Equals(StateExecuting)
                            && ftRec.JobDisallowsConcurrentExecution)
                        {
                            preservedFireInstanceIds ??= new HashSet<string>();
                            preservedFireInstanceIds.Add(ftRec.FireInstanceId!);
                            deferredCount++;
                            Log.Info(
                                "ClusterManager: Deferring recovery of [DisallowConcurrentExecution] job '" + jKey +
                                "' (fired trigger '" + ftRec.FireInstanceId + "') — may still be executing on instance '" +
                                rec.SchedulerInstanceId + "'.");
                            continue;
                        }

                        // release blocked triggers..
                        if (ftRec.FireInstanceState!.Equals(StateBlocked))
                        {
                            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jKey!, StateWaiting, StateBlocked, cancellationToken).ConfigureAwait(false);
                        }
                        else if (ftRec.FireInstanceState.Equals(StatePausedBlocked))
                        {
                            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jKey!, StatePaused, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
                        }

                        // release acquired triggers..
                        if (ftRec.FireInstanceState.Equals(StateAcquired))
                        {
                            await Delegate.UpdateTriggerStateFromOtherState(conn, tKey, StateWaiting, StateAcquired, cancellationToken).ConfigureAwait(false);
                            acquiredCount++;
                        }
                        else if (ftRec.JobRequestsRecovery)
                        {
                            // handle jobs marked for recovery that were not fully
                            // executed..
                            if (await JobExists(conn, jKey!, cancellationToken).ConfigureAwait(false))
                            {
                                // Built as the recovery a node runs over its own rows at startup builds its
                                // trigger: it starts at the row's scheduled time and ignores the misfire
                                // policy. The replay's ScheduledFireTimeUtc is therefore the original's to
                                // the tick, and however long ago the original fired, the next acquisition
                                // takes the replay: no misfire pass waits for it and no TriggerMisfired
                                // announces a firing nobody missed. It used to start at the time the
                                // execution fired and fire now on a misfire, so a long job's replay was a
                                // misfire. Every acquisition statement takes a trigger that ignores the
                                // misfire policy whatever its next fire time, as it takes startup recovery's.
                                SimpleTriggerImpl rcvryTrig =
                                    new SimpleTriggerImpl(
                                        "recover_" + rec.SchedulerInstanceId + "_" + Convert.ToString(recoverIds++, CultureInfo.InvariantCulture),
                                        SchedulerConstants.DefaultRecoveryGroup, ftRec.ScheduleTimestamp);

                                rcvryTrig.JobName = jKey!.Name;
                                rcvryTrig.JobGroup = jKey.Group;
                                rcvryTrig.MisfireInstruction = MisfireInstruction.IgnoreMisfirePolicy;
                                rcvryTrig.Priority = ftRec.Priority;
                                JobDataMap jd = await Delegate.SelectTriggerJobDataMap(conn, tKey, cancellationToken).ConfigureAwait(false);

                                // A replay of a replay keeps the original firing's markers, as startup
                                // recovery's does.
                                if (!RecoveryMarkers.ReplaysARecovery(tKey, jd))
                                {
                                    jd.Put(SchedulerConstants.FailedJobOriginalTriggerName, tKey.Name);
                                    jd.Put(SchedulerConstants.FailedJobOriginalTriggerGroup, tKey.Group);
                                    jd.Put(SchedulerConstants.FailedJobOriginalTriggerFiretime, Convert.ToString(ftRec.FireTimestamp, CultureInfo.InvariantCulture));

                                    // As the recovery a node runs over its own rows at startup writes it,
                                    // which cluster recovery used to leave out.
                                    jd.Put(SchedulerConstants.FailedJobOriginalTriggerScheduledFiretime, Convert.ToString(ftRec.ScheduleTimestamp, CultureInfo.InvariantCulture));
                                }

                                rcvryTrig.JobDataMap = jd;

                                // The replay is limited as the firing it stands in for was (#4081). 3.x
                                // writes no group to FIRED_TRIGGERS, so it is read from the original
                                // trigger, as the job data map is.
                                if (nextVersionDelegate is { HasExecutionGroupColumn: true })
                                {
                                    rcvryTrig.ExecutionGroup = await nextVersionDelegate.SelectTriggerExecutionGroup(conn, tKey, cancellationToken).ConfigureAwait(false);
                                }

                                rcvryTrig.ComputeFirstFireTimeUtc(null);
                                await StoreTrigger(conn, rcvryTrig, null, false, StateWaiting, false, true, cancellationToken).ConfigureAwait(false);
                                recoveredCount++;
                            }
                            else
                            {
                                Log.Warn("ClusterManager: failed job '" + jKey +
                                         "' no longer exists, cannot schedule recovery.");
                                otherCount++;
                            }
                        }
                        else
                        {
                            otherCount++;
                        }

                        // free up stateful job's triggers
                        if (ftRec.JobDisallowsConcurrentExecution)
                        {
                            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jKey!, StateWaiting, StateBlocked, cancellationToken).ConfigureAwait(false);
                            await Delegate.UpdateTriggerStatesForJobFromOtherState(conn, jKey!, StatePaused, StatePausedBlocked, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    // Delete fired triggers, preserving EXECUTING records for
                    // DisallowConcurrentExecution jobs on timed-out (non-orphan) instances
                    if (preservedFireInstanceIds is { Count: > 0 })
                    {
                        foreach (FiredTriggerRecord ftRec in firedTriggerRecs)
                        {
                            if (!preservedFireInstanceIds.Contains(ftRec.FireInstanceId!))
                            {
                                await Delegate.DeleteFiredTrigger(conn, ftRec.FireInstanceId!, cancellationToken).ConfigureAwait(false);
                            }
                        }
                    }
                    else
                    {
                        await Delegate.DeleteFiredTriggers(conn, rec.SchedulerInstanceId, cancellationToken).ConfigureAwait(false);
                    }

                    // Check if any of the fired triggers we just deleted were the last fired trigger
                    // records of a COMPLETE trigger.
                    int completeCount = 0;
                    foreach (TriggerKey triggerKey in triggerKeys)
                    {
                        if (StateComplete.Equals(await Delegate.SelectTriggerState(conn, triggerKey, cancellationToken).ConfigureAwait(false)))
                        {
                            var firedTriggers = await Delegate.SelectFiredTriggerRecords(conn, triggerKey.Name, triggerKey.Group, cancellationToken).ConfigureAwait(false);
                            if (firedTriggers.Count == 0)
                            {
                                if (await RemoveTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                                {
                                    completeCount++;
                                }
                            }
                        }
                    }
                    LogWarnIfNonZero(acquiredCount,
                        "ClusterManager: ......Freed " + acquiredCount + " acquired trigger(s).");
                    LogWarnIfNonZero(completeCount,
                        "ClusterManager: ......Deleted " + completeCount + " complete triggers(s).");
                    LogWarnIfNonZero(recoveredCount,
                        "ClusterManager: ......Scheduled " + recoveredCount +
                        " recoverable job(s) for recovery.");
                    LogWarnIfNonZero(otherCount,
                        "ClusterManager: ......Cleaned-up " + otherCount + " other failed job(s).");
                    LogWarnIfNonZero(deferredCount,
                        "ClusterManager: ......Deferred recovery of " + deferredCount + " executing [DisallowConcurrentExecution] job(s).");

                    if (rec.SchedulerInstanceId.Equals(InstanceId) == false)
                    {
                        if (preservedFireInstanceIds is { Count: > 0 })
                        {
                            // Don't delete scheduler state — keep it with the stale timestamp so
                            // the instance continues to be detected as failed. As elapsed time
                            // grows past the grace period, the next recovery will do full cleanup.
                        }
                        else
                        {
                            // Sticky failover: re-pin only AUTO-CLAIMED triggers from the dead node
                            // (PREFERRED_NODE_AUTO = true); explicit pins are left untouched so the
                            // original node reclaims them when it returns.
                            // Uses a single batch UPDATE for efficiency. This must happen before
                            // deleting the state row, and uses the already-confirmed dead-node
                            // detection from FindFailedInstances. Skipped when preferred-node
                            // acquisition is suppressed (custom delegate) — the auto-pin lifecycle
                            // is inert there, so re-pinning would be pointless churn.
                            if (optionalColumnsProbed
                                && nextVersionDelegate is { HasPreferredNodeColumn: true }
                                && !suppressPreferredNodeAcquisition)
                            {
                                // Reset auto-pinned triggers back to the "*" sentinel so any
                                // eligible node can claim them on the next fire. This avoids
                                // pinning to a node that might not be able to run them (e.g.,
                                // due to execution group limits).
                                int repinned = await nextVersionDelegate.RepinTriggersFromDeadNode(
                                    conn, rec.SchedulerInstanceId, StdAdoConstants.AutoPinSentinel, cancellationToken).ConfigureAwait(false);
                                if (repinned > 0)
                                {
                                    Log.Info($"ClusterManager: Reset {repinned} auto-pinned trigger(s) from dead node '{rec.SchedulerInstanceId}' to auto-pin sentinel for re-acquisition.");
                                }
                            }

                            await Delegate.DeleteSchedulerState(conn, rec.SchedulerInstanceId, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                throw new JobPersistenceException("Failure recovering jobs: " + e.Message, e);
            }
        }
    }

    protected virtual void LogWarnIfNonZero(int val, string warning)
    {
        if (val > 0)
        {
            Log.Info(warning);
        }
        else
        {
            Log.Debug(warning);
        }
    }

    /// <summary>
    /// Cleanup the given database connection.  This means restoring
    /// any modified auto commit or transaction isolation connection
    /// attributes, and then closing the underlying connection.
    /// </summary>
    ///
    /// <remarks>
    /// This is separate from closeConnection() because the Spring
    /// integration relies on being able to overload closeConnection() and
    /// expects the same connection back that it originally returned
    /// from the datasource.
    /// </remarks>
    /// <seealso cref="CloseConnection(ConnectionAndTransactionHolder)" />
    protected virtual void CleanupConnection(ConnectionAndTransactionHolder? conn)
    {
        if (conn != null)
        {
            // Hand the enlisted connection back so the next operation on this flow can claim it.
            // Released through the holder rather than by looking the enlistment up again, which with
            // nested scopes can resolve to a different entry than the one that was claimed.
            conn.BorrowedFrom?.Release();

            CloseConnection(conn);
        }
    }

    /// <summary>
    /// Closes the supplied connection.
    /// </summary>
    /// <param name="cth">(Optional)</param>
    protected virtual void CloseConnection(ConnectionAndTransactionHolder cth)
    {
        cth.Close();
    }

    /// <summary>
    /// Rollback the supplied connection.
    /// </summary>
    protected virtual void RollbackConnection(ConnectionAndTransactionHolder? cth, Exception cause)
    {
        if (cth == null)
        {
            // db might be down or similar
            Log.Info("ConnectionAndTransactionHolder passed to RollbackConnection was null, ignoring");
            return;
        }

        cth.Rollback(IsTransient(cause));
    }


    /// <summary>
    /// Whether a failed schema probe answered nothing about the schema: the database timed out, was busy or was
    /// out of reach, so the table it asked about may well be there (#4609).
    /// </summary>
    /// <remarks>
    /// SQL Server's command timeout, error -2, is asked for beside <see cref="IsTransient" />, which leaves it out
    /// on purpose: a write that timed out may have committed, so retrying it is not safe. A probe writes nothing.
    /// </remarks>
    private bool SaysNothingAboutTheSchema(Exception failure)
    {
        for (Exception? candidate = failure; candidate is not null; candidate = candidate.InnerException)
        {
            if (IsTransient(candidate) || IsSqlServerCommandTimeout(candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSqlServerCommandTimeout(Exception exception)
    {
        if (exception.GetType().GetProperty("Errors")?.GetValue(exception) is not IEnumerable errors)
        {
            return false;
        }

        foreach (object? error in errors)
        {
            if (error?.GetType().GetProperty("Number")?.GetValue(error) is -2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Taken from https://github.com/aspnet/EntityFrameworkCore/blob/d59be61006d78d507dea07a9779c3c4103821ca3/src/EFCore.SqlServer/Storage/Internal/SqlServerTransientExceptionDetector.cs
    /// and merged with https://docs.microsoft.com/en-us/azure/sql-database/sql-database-develop-error-messages
    ///
    /// Copied from EFCore because it states "not intended to be used directly from your code" and we don't
    /// want EF leaking into Quartz.
    /// </summary>
    /// <param name="ex"></param>
    /// <returns>If the exception is identified as transient.</returns>
    protected virtual bool IsTransient(Exception ex)
    {
        var isTransientProperty = ex.GetType().GetProperty("IsTransient");
        if (isTransientProperty != null)
        {
            try
            {
                // Only a true answer settles it. Since .NET 6 every DbException carries this property
                // and most providers - SqlException among them - never override it, so returning the
                // driver's verdict either way would leave every check below unreachable.
                if ((bool) (isTransientProperty.GetValue(ex) ?? false))
                {
                    return true;
                }
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            if (IsTransactionRollback(ex))
            {
                return true;
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            if (InspectSqlException(ex))
            {
                return true;
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            if (IsTransientSqliteError(ex) || (ex.InnerException != null && IsTransientSqliteError(ex.InnerException)))
            {
                return true;
            }
        }
        catch
        {
            // ignore
        }

        return ex is TimeoutException;
    }

    /// <summary>
    /// Whether the exception, or one it wraps, reports a SQLSTATE in class <c>40</c> — the standard's
    /// own "transaction rollback" class, which is its way of saying the database abandoned the
    /// transaction for a reason that has nothing to do with the statements in it, so running it again
    /// is the prescribed answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SQLSTATE is provider-neutral, which is why it is worth reading. <c>40001</c>, the serialization
    /// failure, is what Firebird reports for a write conflict between two transactions, what MySQL
    /// reports for its <c>1213</c> deadlock, and what PostgreSQL reports beside its own extension
    /// <c>40P01</c>, deadlock detected. Npgsql and MySqlConnector already say as much through their
    /// <c>IsTransient</c>, so for those two this is belt and braces. Firebird and MySql.Data do not:
    /// <c>FbException</c> reports <c>IsTransient: false</c> for a serialization failure, so the store
    /// treated the one condition retrying exists for as fatal, wrapped it in a
    /// <see cref="JobPersistenceException" /> and gave up (#3454).
    /// </para>
    /// <para>
    /// <c>40002</c> is the single member of the class that is excluded. It is an integrity-constraint
    /// violation the database deferred to commit time — a real error, which will fail in exactly the
    /// same way on the next attempt. The rest of the class is transient: <c>40000</c> (rollback with no
    /// subclass), <c>40001</c>, <c>40003</c> (statement completion unknown) and <c>40P01</c>.
    /// </para>
    /// <para>
    /// This leaves the SQL Server path alone. Both SqlClients report no SQLSTATE, so 1205 and its
    /// neighbours still arrive the way they always did, through <see cref="InspectSqlException" />.
    /// </para>
    /// </remarks>
    private static bool IsTransactionRollback(Exception ex)
    {
        for (Exception? candidate = ex; candidate != null; candidate = candidate.InnerException)
        {
            string? sqlState = GetSqlState(candidate);

            // The class is the first two characters and the subclass is the rest, so the whole class is
            // a prefix match with the one exception carved out by name.
            if (sqlState != null
                && sqlState.StartsWith("40", StringComparison.Ordinal)
                && sqlState != "40002")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The exception's SQLSTATE, read from whichever property the driver chose to spell it with, or
    /// <see langword="null" /> if it reports none.
    /// </summary>
    /// <remarks>
    /// <c>DbException.SqlState</c> is the property to ask, and Npgsql, MySqlConnector and MySql.Data
    /// all declare it on every framework; the base class only has it from .NET 5 on, which is why it is
    /// read by name here rather than through the type. Firebird does not use it: <c>FbException</c>
    /// declares a <c>SQLSTATE</c> of its own, so the state that prompted all this is reachable only by
    /// that name. Read by reflection for the reason the SQL Server error numbers are — Quartz references
    /// no driver — and matched on shape rather than on a base class, so the <c>IscException</c> Firebird
    /// nests inside, which carries the same property, answers too.
    /// </remarks>
    private static string? GetSqlState(Exception ex)
    {
        PropertyInfo?[] properties = sqlStateProperties.GetOrAdd(ex.GetType(), static type => new[]
        {
            type.GetProperty("SqlState", BindingFlags.Instance | BindingFlags.Public),
            type.GetProperty("SQLSTATE", BindingFlags.Instance | BindingFlags.Public)
        });

        foreach (PropertyInfo? property in properties)
        {
            if (property != null && property.PropertyType == typeof(string) && property.GetValue(ex) is string { Length: > 0 } sqlState)
            {
                return sqlState;
            }
        }

        return null;
    }

    private static readonly ConcurrentDictionary<Type, PropertyInfo?[]> sqlStateProperties = new ConcurrentDictionary<Type, PropertyInfo?[]>();

    private static bool InspectSqlException(Exception ex)
    {
        var sqlException = ex.GetType().GetProperty("Errors") != null
            ? ex
            : ex?.InnerException;

        var errors = (IEnumerable?) sqlException?.GetType().GetProperty("Errors")?.GetValue(sqlException);
        if (sqlException is null || errors is null)
        {
            return false;
        }

        // https://docs.microsoft.com/en-us/dotnet/api/system.data.sqlclient.sqlexception?view=netframework-4.7.2
        // "SqlException always contains at least one instance of SqlError"
        foreach (var err in errors)
        {
            if (err is null)
            {
                continue;
            }

            var errorNumber = Convert.ToInt32(err.GetType().GetProperty("Number")?.GetValue(err));
            switch (errorNumber)
            {
                // SQL Error Code: 49920
                // Cannot process request. Too many operations in progress for subscription "%ld".
                // The service is busy processing multiple requests for this subscription.
                // Requests are currently blocked for resource optimization. Query sys.dm_operation_status for operation status.
                // Wait until pending requests are complete or delete one of your pending requests and retry your request later.
                case 49920:
                // SQL Error Code: 49919
                // Cannot process create or update request. Too many create or update operations in progress for subscription "%ld".
                // The service is busy processing multiple create or update requests for your subscription or server.
                // Requests are currently blocked for resource optimization. Query sys.dm_operation_status for pending operations.
                // Wait till pending create or update requests are complete or delete one of your pending requests and
                // retry your request later.
                case 49919:
                // SQL Error Code: 49918
                // Cannot process request. Not enough resources to process request.
                // The service is currently busy.Please retry the request later.
                case 49918:
                // SQL Error Code: 41839
                // Transaction exceeded the maximum number of commit dependencies.
                case 41839:
                // SQL Error Code: 41325
                // The current transaction failed to commit due to a serializable validation failure.
                case 41325:
                // SQL Error Code: 41305
                // The current transaction failed to commit due to a repeatable read validation failure.
                case 41305:
                // SQL Error Code: 41302
                // The current transaction attempted to update a record that has been updated since the transaction started.
                case 41302:
                // SQL Error Code: 41301
                // Dependency failure: a dependency was taken on another transaction that later failed to commit.
                case 41301:
                // SQL Error Code: 40613
                // Database XXXX on server YYYY is not currently available. Please retry the connection later.
                // If the problem persists, contact customer support, and provide them the session tracing ID of ZZZZZ.
                case 40613:
                // SQL Error Code: 40501
                // The service is currently busy. Retry the request after 10 seconds. Code: (reason code to be decoded).
                case 40501:
                // SQL Error Code: 40197
                // The service has encountered an error processing your request. Please try again.
                case 40197:
                // SQL Error Code: 10929
                // Resource ID: %d. The %s minimum guarantee is %d, maximum limit is %d and the current usage for the database is %d.
                // However, the server is currently too busy to support requests greater than %d for this database.
                // For more information, see http://go.microsoft.com/fwlink/?LinkId=267637. Otherwise, please try again.
                case 10929:
                // SQL Error Code: 10928
                // Resource ID: %d. The %s limit for the database is %d and has been reached. For more information,
                // see http://go.microsoft.com/fwlink/?LinkId=267637.
                case 10928:
                // SQL Error Code: 10060
                // A network-related or instance-specific error occurred while establishing a connection to SQL Server.
                // The server was not found or was not accessible. Verify that the instance name is correct and that SQL Server
                // is configured to allow remote connections. (provider: TCP Provider, error: 0 - A connection attempt failed
                // because the connected party did not properly respond after a period of time, or established connection failed
                // because connected host has failed to respond.)"}
                case 10060:
                // SQL Error Code: 10054
                // A transport-level error has occurred when sending the request to the server.
                // (provider: TCP Provider, error: 0 - An existing connection was forcibly closed by the remote host.)
                case 10054:
                // SQL Error Code: 10053
                // A transport-level error has occurred when receiving results from the server.
                // An established connection was aborted by the software in your host machine.
                case 10053:
                // SQL Error Code: 1205
                // Deadlock
                case 1205:
                // SQL Error Code: 233
                // The client was unable to establish a connection because of an error during connection initialization process before login.
                // Possible causes include the following: the client tried to connect to an unsupported version of SQL Server;
                // the server was too busy to accept new connections; or there was a resource limitation (insufficient memory or maximum
                // allowed connections) on the server. (provider: TCP Provider, error: 0 - An existing connection was forcibly closed by
                // the remote host.)
                case 233:
                // SQL Error Code: 121
                // The semaphore timeout period has expired
                case 121:
                // SQL Error Code: 64
                // A connection was successfully established with the server, but then an error occurred during the login process.
                // (provider: TCP Provider, error: 0 - The specified network name is no longer available.)
                case 64:
                // DBNETLIB Error Code: 20
                // The instance of SQL Server you attempted to connect to does not support encryption.
                case 20:
                // Login to read - secondary failed due to long wait on 'HADR_DATABASE_WAIT_FOR_TRANSITION_TO_VERSIONING'.
                // The replica is not available for login because row versions are missing for transactions that were in-flight
                // when the replica was recycled.The issue can be resolved by rolling back or committing the active transactions on
                // the primary replica.Occurrences of this condition can be minimized by avoiding long write transactions on the primary.
                case 4221:
                // Cannot open database "%.*ls" requested by the login. The login failed
                case 4060:
                // SQL Error Code: 11001
                // A network-related or instance-specific error occurred while establishing a connection to SQL Server.
                // The server was not found or was not accessible. Verify that the instance name is correct and that SQL
                // Server is configured to allow remote connections. (provider: TCP Provider, error: 0 - No such host is known.)
                case 11001:
                    return true;
                // This exception can be thrown even if the operation completed succesfully, so it's safer to let the application fail.
                // DBNETLIB Error Code: -2
                // Timeout expired. The timeout period elapsed prior to completion of the operation or the server is not responding. The statement has been terminated.
                //case -2:
            }
        }

        return false;
    }

    /// <summary>
    /// Checks if the exception is a SQLite BUSY (error code 5), LOCKED (error code 6) or IOERR (error code 10) error.
    /// Uses reflection since Quartz does not take a direct dependency on SQLite libraries.
    /// </summary>
    /// <remarks>
    /// An I/O error is what a commit gets on Windows when another process, such as a virus scanner, holds the
    /// rollback journal open for longer than SQLite waits to delete it. SQLite then rolls the transaction back. In
    /// rare cases the commit has landed all the same, as when the other process deletes the journal itself: the doubt
    /// a connection lost during a commit leaves too. A disk that is really failing fails the retries as well, and the
    /// error is reported once they are used up.
    /// </remarks>
    private static bool IsTransientSqliteError(Exception ex)
    {
        string typeName = ex.GetType().Name;
        if (typeName != "SqliteException" && typeName != "SQLiteException")
        {
            return false;
        }

        // Microsoft.Data.Sqlite: SqliteException.SqliteErrorCode
        var sqliteErrorCodeProp = ex.GetType().GetProperty("SqliteErrorCode");
        if (sqliteErrorCodeProp != null)
        {
            int code = Convert.ToInt32(sqliteErrorCodeProp.GetValue(ex));
            return code is 5 /* SQLITE_BUSY */ or 6 /* SQLITE_LOCKED */ or 10 /* SQLITE_IOERR */;
        }

        // System.Data.SQLite: SQLiteException.ResultCode (enum)
        var resultCodeProp = ex.GetType().GetProperty("ResultCode");
        if (resultCodeProp != null)
        {
            string? codeValue = resultCodeProp.GetValue(ex)?.ToString();
            return codeValue is "Busy" or "Locked" or "IoErr";
        }

        return false;
    }

    /// <summary>
    /// Commit the supplied connection.
    /// </summary>
    /// <param name="cth">The CTH.</param>
    /// <param name="openNewTransaction">if set to <c>true</c> opens a new transaction.</param>
    /// <throws>JobPersistenceException thrown if a SQLException occurs when the </throws>
    protected virtual void CommitConnection(ConnectionAndTransactionHolder cth, bool openNewTransaction)
    {
        if (cth == null)
        {
            Log.Debug("ConnectionAndTransactionHolder passed to CommitConnection was null, ignoring");
            return;
        }
        cth.Commit(openNewTransaction);
    }

    /// <summary>
    /// Execute the given callback in a transaction. Depending on the JobStore,
    /// the surrounding transaction may be assumed to be already present
    /// (managed).
    /// </summary>
    /// <remarks>
    /// This method just forwards to ExecuteInLock() with a null lockName, except on SQLite, where every
    /// operation including reads has to be serialized. A transaction the application enlisted there serializes
    /// its reads itself, and one that only reads is not made to take SQLite's write lock.
    /// </remarks>
    protected Task<T> ExecuteWithoutLock<T>(
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        CancellationToken cancellationToken = default)
    {
        // For SQLite, all operations must be serialized to avoid "database is locked" errors.
        // Route read operations through the same lock as write operations.
        string? lockName = LockAllOperations && !LocksWithApplicationTransaction ? LockTriggerAccess : null;
        return ExecuteInLock(lockName, txCallback, cancellationToken);
    }

    protected Task ExecuteInLock(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task> txCallback,
        CancellationToken cancellationToken = default)
    {
        return ExecuteInLock<object>(lockName, async conn =>
        {
            await txCallback(conn).ConfigureAwait(false);
            return null!;
        }, cancellationToken);
    }

    /// <summary>
    /// Execute the given callback having acquired the given lock.
    /// Depending on the JobStore, the surrounding transaction may be
    /// assumed to be already present (managed).
    /// </summary>
    /// <param name="lockName">
    /// The name of the lock to acquire, for example
    /// "TRIGGER_ACCESS".  If null, then no lock is acquired, but the
    /// lockCallback is still executed in a transaction.
    /// </param>
    /// <param name="txCallback">
    /// The callback to execute after having acquired the given lock.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected abstract Task<T> ExecuteInLock<T>(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        CancellationToken cancellationToken = default);

    protected virtual Task RetryExecuteInNonManagedTXLock(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task> txCallback,
        CancellationToken cancellationToken = default)
    {
        return RetryExecuteInNonManagedTXLock<object>(lockName, async holder =>
        {
            await txCallback(holder).ConfigureAwait(false);
            return null!;
        }, requestorId: null, cancellationToken);
    }

    protected virtual async Task<T> RetryExecuteInNonManagedTXLock<T>(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        Guid? requestorId,
        CancellationToken cancellationToken = default)
    {
        for (int failures = 0; !shutdown; failures++)
        {
            try
            {
                return await ExecuteInNonManagedTXLock(lockName, txCallback, txValidator: null, requestorId, cancellationToken).ConfigureAwait(false);
            }
            catch (SchedulerConfigException)
            {
                // A configuration error is fatal, not transient — retrying it would loop forever
                // and never fire a trigger. Propagate it so it surfaces to the caller instead of
                // being swallowed by the catch-all below.
                throw;
            }
            catch (JobPersistenceException jpe)
            {
                // The first failure and then every n-th, as the misfire and check-in loops log theirs. Once the
                // caller has asked to stop there is no failure to report: the delay below ends the loop.
                if (failures % RetryableActionErrorLogThreshold == 0 && !cancellationToken.IsCancellationRequested)
                {
                    await schedSignaler.NotifySchedulerListenersError($"The job store could not complete an operation. It tries again every {DbRetryInterval} until it succeeds or the store shuts down", jpe, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                Log.ErrorException("retryExecuteInNonManagedTXLock: RuntimeException " + e.Message, e);
            }

            // retry every N seconds (the db connection must be failed)
            await Task.Delay(DbRetryInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("JobStore is shutdown - aborting retry");
    }

    protected Task ExecuteInNonManagedTXLock(
        string lockName,
        Func<ConnectionAndTransactionHolder, Task> txCallback,
        CancellationToken cancellationToken)
    {
        return ExecuteInNonManagedTXLock(lockName, async conn =>
        {
            await txCallback(conn).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    protected Task<T> ExecuteInNonManagedTXLock<T>(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        CancellationToken cancellationToken)
    {
        return ExecuteInNonManagedTXLock(lockName, txCallback, null, cancellationToken);
    }

    /// <summary>
    /// Execute the given callback having optionally acquired the given lock.
    /// This uses the non-managed transaction connection.
    /// </summary>
    /// <param name="lockName">
    /// The name of the lock to acquire, for example
    /// "TRIGGER_ACCESS".  If null, then no lock is acquired, but the
    /// lockCallback is still executed in a non-managed transaction.
    /// </param>
    /// <param name="txCallback">
    /// The callback to execute after having acquired the given lock.
    /// </param>
    /// <param name="txValidator"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected Task<T> ExecuteInNonManagedTXLock<T>(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        Func<ConnectionAndTransactionHolder, T, Task<bool>>? txValidator,
        CancellationToken cancellationToken) => ExecuteInNonManagedTXLock(lockName, txCallback, txValidator, requestorId: null, cancellationToken);

    protected async Task<T> ExecuteInNonManagedTXLock<T>(
        string? lockName,
        Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
        Func<ConnectionAndTransactionHolder, T, Task<bool>>? txValidator,
        Guid? requestorId,
        CancellationToken cancellationToken)
    {
        // Retry deferred optional-column probing (no-op once completed) so operations
        // before Start() see correct column availability even when the database was
        // unreachable during Initialize.
        await EnsureOptionalColumnsProbed(cancellationToken).ConfigureAwait(false);

        if (requestorId is null)
        {
            requestorId = Core.Context.CallerId.Value;
            if (requestorId is null)
            {
                requestorId = Guid.NewGuid();
            }
        }

        // Retrying inside a transaction the application owns is pointless and harmful: the first
        // failure has already doomed that transaction on most providers, so a second attempt would
        // only pile another error on top of it. Let the caller decide what to do instead.
        bool applicationOwnedTransaction = InApplicationOwnedTransaction;
        int maxRetries = applicationOwnedTransaction ? 0 : MaxTransientRetries;
        int totalAttempts = maxRetries + 1;
        for (int attempt = 1; attempt <= totalAttempts; attempt++)
        {
            bool transOwner = false;
            ConnectionAndTransactionHolder? conn = null;
            try
            {
                if (lockName != null)
                {
                    // If we aren't using db locks, then delay getting DB connection
                    // until after acquiring the lock since it isn't needed.
                    if (LockHandler.RequiresConnection || LocksWithApplicationTransaction)
                    {
                        conn = GetNonManagedTXConnection();
                    }

                    transOwner = await ObtainLock(requestorId.Value, conn, lockName, cancellationToken).ConfigureAwait(false);
                }

                if (conn == null)
                {
                    conn = GetNonManagedTXConnection();
                }

                T result = await txCallback(conn).ConfigureAwait(false);
                try
                {
                    CommitConnection(conn, false);
                }
                catch (JobPersistenceException jpe)
                {
                    RollbackConnection(conn, jpe);
                    if (txValidator == null)
                    {
                        throw;
                    }
                    if (!await RetryExecuteInNonManagedTXLock(
                            lockName,
                            async connection => await txValidator(connection, result).ConfigureAwait(false),
                            requestorId,
                            cancellationToken).ConfigureAwait(false))
                    {
                        throw;
                    }
                }

                DateTimeOffset? sigTime = conn.SignalSchedulingChangeOnTxCompletion;
                // Arrange a signal for after the commit even when the job store did not ask for one:
                // QuartzScheduler notifies the scheduler thread as soon as the store call returns,
                // which here is still before the application commits, so that notification finds
                // nothing and the thread settles down for a whole idle interval. Taking the lock
                // stands in for "this may have changed the schedule" - doing it for reads as well
                // would signal an unknown earlier time on every query and keep bouncing acquired
                // triggers back to waiting. A read in the application's transaction takes no lock, on
                // SQLite either.
                if (applicationOwnedTransaction
                    && (sigTime != null || lockName != null))
                {
                    SignalSchedulingChangeOnApplicationCommit(conn, sigTime);
                }
                else if (sigTime != null)
                {
                    SignalSchedulingChangeImmediately(sigTime);
                }

                conn.RunAfterCommit();
                return result;
            }
            catch (JobPersistenceException jpe)
            {
                RollbackConnection(conn, jpe);
                if (attempt < totalAttempts && IsTransient(jpe))
                {
                    Log.WarnException($"Transient exception on attempt {attempt} of {totalAttempts} in ExecuteInNonManagedTXLock, will retry after {TransientRetryInterval}", jpe);
                }
                else
                {
                    throw;
                }
            }
            catch (Exception e)
            {
                RollbackConnection(conn, e);
                throw new JobPersistenceException("Unexpected runtime exception: " + e.Message, e);
            }
            finally
            {
                try
                {
                    await ReleaseLock(requestorId.Value, lockName!, transOwner, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CleanupConnection(conn);
                }
            }

            // Delay before the next attempt
            await Task.Delay(TransientRetryInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("ExecuteInNonManagedTXLock retry loop exited unexpectedly");
    }
}