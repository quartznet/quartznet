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

using Microsoft.Extensions.Logging;

using Quartz.Diagnostics;
using Quartz.Extensibility;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// Unit of work for AdoJobStore operations.
/// </summary>
/// <author>Marko Lahma</author>
public sealed class ConnectionAndTransactionHolder : IDisposable, IAsyncDisposable
{
    private DateTimeOffset? sigChangeForTxCompletion;

    private readonly ILogger<ConnectionAndTransactionHolder> logger;
    private readonly DbConnection connection;
    private DbTransaction? transaction;
    private readonly bool ownsResources;

    /// <summary>
    /// Whether rolling back after a transient failure failed as well: the database had already ended the
    /// transaction, and the driver did not notice.
    /// </summary>
    private bool transientRollbackFailed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionAndTransactionHolder"/> class that owns
    /// the connection and the transaction, and therefore commits, rolls back, closes and disposes them.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    public ConnectionAndTransactionHolder(DbConnection connection, DbTransaction? transaction)
        : this(connection, transaction, ownsResources: true)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionAndTransactionHolder"/> class over a
    /// connection somebody else owns.
    /// </summary>
    /// <remarks>
    /// This is the shape a job store outside this assembly needs in order to run on a connection it
    /// did not open — the one an application enlisted, or one a container hands it. Owning nothing
    /// means committing nothing: whoever owns the transaction decides its outcome, and a rollback here
    /// would discard their work along with the scheduling.
    /// <para>
    /// A store that wants to honour <see cref="SchedulerEnlistmentExtensions">enlisted transactions</see>
    /// has more to do than build a holder over the enlisted connection: the enlistment has to be
    /// checked for the connection still being usable, and booked out for the duration of the
    /// operation so that two overlapping operations do not share it. The shipped ADO stores do both
    /// before they get here.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction, if the caller began one.</param>
    /// <param name="ownsResources">
    /// Whether this unit of work owns the connection and transaction. When <see langword="false" />
    /// they belong to the caller, and this holder will neither commit, roll back, close nor dispose
    /// them.
    /// </param>
    public ConnectionAndTransactionHolder(DbConnection connection, DbTransaction? transaction, bool ownsResources)
        : this(connection, transaction, ownsResources, borrowedFrom: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionAndTransactionHolder"/> class.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="ownsResources">
    /// Whether this unit of work owns the connection and transaction. When <see langword="false" />
    /// they belong to the caller, who enlisted them via
    /// <see cref="SchedulerEnlistmentExtensions.EnlistTransaction" />, and this holder will neither
    /// commit, roll back, close nor dispose them.
    /// </param>
    /// <param name="borrowedFrom">
    /// The enlistment the connection was borrowed from, so its single-use claim can be returned to
    /// that exact entry when this unit of work is cleaned up.
    /// </param>
    /// <param name="logger">
    /// Where a connection or transaction that fails to close, dispose or roll back is reported. The job
    /// store hands over the one its container gave it. A holder built by a caller outside this assembly
    /// gets none and reads <see cref="LogProvider" />, which is what every holder used to do.
    /// </param>
    internal ConnectionAndTransactionHolder(
        DbConnection connection,
        DbTransaction? transaction,
        bool ownsResources,
        EnlistedConnection? borrowedFrom,
        ILogger<ConnectionAndTransactionHolder>? logger = null)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.ownsResources = ownsResources;
        this.logger = logger ?? LogProvider.CreateLogger<ConnectionAndTransactionHolder>();
        BorrowedFrom = borrowedFrom;
    }

    /// <summary>
    /// Whether this unit of work owns the connection and the transaction. When it does not, whoever
    /// handed them over is responsible for committing, rolling back and disposing them.
    /// </summary>
    public bool OwnsResources => ownsResources;

    /// <summary>
    /// The enlistment this unit of work borrowed its connection from, so that the claim is returned
    /// to that exact entry rather than to whatever is enlisted by the time cleanup runs.
    /// </summary>
    internal EnlistedConnection? BorrowedFrom { get; }

    /// <summary>
    /// The connection this unit of work runs on.
    /// </summary>
    public DbConnection Connection => connection;

    /// <summary>
    /// The transaction this unit of work runs in, or <see langword="null" /> when there is none.
    /// </summary>
    public DbTransaction? Transaction => transaction;

    /// <summary>
    /// Whether the database has ended this unit of work's transaction from its side — as it does to a
    /// deadlock victim, or to the loser of a write conflict on a memory-optimized table — which the driver
    /// reports by detaching the transaction from its connection, or by disposing it as Npgsql does when
    /// its connector breaks. Nothing can be committed or rolled back in it any more, and SQL Server runs
    /// a command still bound to it outside any transaction rather than refusing it.
    /// </summary>
    /// <remarks>
    /// Never throws: it is asked inside the handlers of the failure that ended the transaction, and an
    /// exception of its own there would replace that failure (#4255).
    /// </remarks>
    internal bool IsTransactionZombied => transaction is not null && transaction.ConnectionUnlessDisposed() is null;

    /// <summary>
    /// Puts this unit of work's connection and transaction on a command, so that it takes part in it.
    /// </summary>
    /// <param name="cmd">The command to attach.</param>
    public void Attach(DbCommand cmd)
    {
        cmd.Connection = connection;
        cmd.Transaction = transaction;
    }

    /// <summary>
    /// Whether the underlying provider can execute several statements as one <see cref="DbBatch" />,
    /// i.e. in a single round-trip. Defaults to <see langword="false" /> on <see cref="DbConnection" />,
    /// so providers without batching support simply report no support and callers fall back to issuing
    /// the statements one at a time.
    /// </summary>
    public bool CanCreateBatch => connection.CanCreateBatch;

    /// <summary>
    /// Creates a <see cref="DbBatch" /> enlisted in this unit of work. Only valid when
    /// <see cref="CanCreateBatch" /> is <see langword="true" />.
    /// </summary>
    public DbBatch CreateBatch()
    {
        DbBatch batch = connection.CreateBatch();
        batch.Connection = connection;
        batch.Transaction = transaction;
        return batch;
    }

    /// <remarks>
    /// Internal because deciding when the unit of work commits is the job store's, not its caller's:
    /// <see cref="AdoJobStoreBase.CommitConnection" /> is the seam a subclass overrides.
    /// </remarks>
    internal async ValueTask Commit(bool openNewTransaction, CancellationToken cancellationToken = default)
    {
        if (!ownsResources)
        {
            // The application owns the transaction and decides when it commits.
            return;
        }

        if (transaction is not null)
        {
            try
            {
                CheckNotZombied();
                IsolationLevel il = transaction.IsolationLevel;
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                if (openNewTransaction)
                {
                    // open new transaction to go with
                    transaction = await connection.BeginTransactionAsync(il, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                Throw.JobPersistenceException("Couldn't commit ADO.NET transaction. " + e.Message, e);
            }
        }
    }

    /// <summary>
    /// Closes the connection, if this unit of work owns it.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public async ValueTask Close(CancellationToken cancellationToken = default)
    {
        if (!ownsResources)
        {
            // Borrowed connection, the application keeps using it after we are done.
            return;
        }

        try
        {
            await connection.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (transientRollbackFailed)
        {
            // A driver that still counts the transaction as open rolls it back again before it closes, and
            // fails again: Microsoft.Data.Sqlite before 10.0 does, after a commit that SQLite rolled back.
            logger.ConnectionDisposeFailed(e);
        }
        catch (Exception e)
        {
            logger.ConnectionCloseFailed(e);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!ownsResources)
        {
            // Hand the enlistment back even when disposed directly rather than through
            // CleanupConnection, or its single-use claim would stay held for the rest of the scope.
            BorrowedFrom?.Release();
            return;
        }

        try
        {
            connection?.Dispose();
        }
        catch (Exception e)
        {
            LogDisposeFailure(e);
        }
        try
        {
            transaction?.Dispose();
        }
        catch (Exception e)
        {
            LogDisposeFailure(e);
        }
    }

    /// <summary>
    /// Disposes asynchronously, letting a provider close its connection without blocking a thread.
    /// The form to prefer in an async method: <c>await using var conn = ...</c>.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (!ownsResources)
        {
            BorrowedFrom?.Release();
            return;
        }

        try
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            LogDisposeFailure(e);
        }
        try
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            LogDisposeFailure(e);
        }
    }

    /// <summary>
    /// Logged rather than swallowed: the async <see cref="Close" /> path always reported its
    /// failures, and the two disposal paths differed from it in observability for no reason.
    /// </summary>
    private void LogDisposeFailure(Exception e)
    {
        logger.ConnectionDisposeFailed(e);
    }

    /// <summary>
    /// Listener notifications this unit of work owes once its transaction has committed, in the order
    /// they were recorded; <see langword="null" /> until the first.
    /// </summary>
    private List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? notificationsAfterCommit;

    /// <summary>
    /// Records a listener notification to raise once this unit of work's transaction has committed,
    /// rather than now.
    /// </summary>
    /// <remarks>
    /// A notification runs listener code, which has no business executing inside the store's
    /// transaction and lock or hearing of a change that may yet roll back. The store's transaction
    /// wrappers raise what was recorded once the transaction has committed and the lock is released,
    /// and drop it when the work rolls back — which is the rule <c>FiringComplete</c>'s own error
    /// notifications already followed.
    /// </remarks>
    internal void NotifyAfterCommit(Func<ISchedulerSignaler, CancellationToken, ValueTask> notification)
    {
        (notificationsAfterCommit ??= []).Add(notification);
    }

    /// <summary>
    /// Hands over the notifications recorded so far and forgets them, so that a unit of work is never
    /// asked to raise the same one twice.
    /// </summary>
    internal List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? TakeNotificationsAfterCommit()
    {
        List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? notifications = notificationsAfterCommit;
        notificationsAfterCommit = null;
        return notifications;
    }

    internal DateTimeOffset? SignalSchedulingChangeOnTxCompletion
    {
        get => sigChangeForTxCompletion;
        set
        {
            DateTimeOffset? sigTime = sigChangeForTxCompletion;
            if (sigChangeForTxCompletion is null && value.HasValue)
            {
                sigChangeForTxCompletion = value;
            }
            else
            {
                if (sigChangeForTxCompletion is null || value < sigTime)
                {
                    sigChangeForTxCompletion = value;
                }
            }
        }
    }

    /// <remarks>
    /// Internal for the same reason as <see cref="Commit" />:
    /// <see cref="AdoJobStoreBase.RollbackConnection" /> is the seam a subclass overrides.
    /// </remarks>
    internal async ValueTask Rollback(bool transientError, CancellationToken cancellationToken = default)
    {
        if (!ownsResources)
        {
            // The application owns the transaction; the failure propagates to it and it decides
            // whether to roll back. Rolling back here would silently discard its work as well.
            return;
        }

        if (transaction is not null)
        {
            if (IsTransactionZombied)
            {
                // Transaction lost its connection - nothing to rollback, the database
                // will have already aborted it. This commonly happens with transient
                // connectivity issues (see https://github.com/quartznet/quartznet/issues/2290),
                // and Npgsql reports it by disposing the transaction (#4255).
                logger.RollbackSkippedTransactionDisconnected();
                return;
            }

            try
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                if (transientError)
                {
                    // original error was transient, ones we have in Azure, don't complain too much about it
                    // we will try again anyway
                    transientRollbackFailed = true;
                    logger.RollbackFailedTransiently();
                }
                else
                {
                    logger.RollbackFailed(e.Message, e);
                }
            }
        }
    }

    private void CheckNotZombied()
    {
        if (IsTransactionZombied)
        {
            Throw.InvalidOperationException("Transaction not connected, or was disconnected");
        }
    }
}