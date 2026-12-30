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

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Impl.AdoJobStore;

internal abstract partial class AdoJobStoreBase
{
    protected abstract ValueTask<ConnectionAndTransactionHolder> GetLocalTransactionConnection(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the connection the application enlisted for this scheduler on the current
    /// asynchronous flow, or <see langword="null" /> when enlisted transactions are not accepted or
    /// nothing is enlisted. The returned holder does not own the connection or the transaction.
    /// </summary>
    /// <remarks>
    /// A store that overrides <see cref="GetLocalTransactionConnection" /> has to start with this, or
    /// it silently opens a connection of its own while the caller believes the scheduling is part of
    /// their transaction. Everything an enlistment needs in order to be safe to use happens here: the
    /// transaction is checked to be alive and still current, the provider is checked to match, the
    /// connection is opened if it is not, and it is booked out for the duration of the operation so
    /// two concurrent scheduler calls cannot share it. Cleaning the returned holder up through
    /// <see cref="CleanupConnection" /> hands the booking back.
    /// </remarks>
    protected async ValueTask<ConnectionAndTransactionHolder?> GetEnlistedConnection(CancellationToken cancellationToken = default)
    {
        var enlisted = AmbientConnection.Get(InstanceName);
        if (enlisted is null)
        {
            return null;
        }

        // Refused rather than ignored. Ignoring it would commit the scheduling in a transaction of the
        // store own while the caller believes it is part of theirs, and that only shows up later as a
        // job firing for an entity the caller rolled back. This is also what covers schedulers the
        // enlistment call site could not inspect, such as a decorator around the real one.
        if (!AcceptEnlistedTransactions)
        {
            Throw.JobPersistenceException(
                $"A connection is enlisted for scheduler '{InstanceName}', but it is not configured to take part in "
                + "transactions the application owns, so this operation would commit on its own. Configure the "
                + "persistent store with Configure(o => o.AcceptEnlistedTransactions = true), or set "
                + "'quartz.jobStore.acceptEnlistedTransactions' to true.");
        }

        // The enlisted transaction may have finished while its scope was still open - the application
        // committed or rolled back, or its TransactionScope ended. Carrying on would run this
        // operation in autocommit, where a half-finished write can no longer be rolled back, so refuse
        // rather than quietly drop the transactional guarantee the caller asked for. A transaction the
        // application or the driver has disposed is one of those too.
        if (enlisted.Transaction is not null && enlisted.Transaction.ConnectionUnlessDisposed() is null)
        {
            Throw.JobPersistenceException(
                $"The transaction enlisted for scheduler '{InstanceName}' has already been committed, rolled back or disposed, "
                + "so this operation would run with no transaction at all. Dispose the enlistment scope once the "
                + "transaction completes, and enlist a new one for any further scheduling.");
        }

        // Compared with == rather than by reference: a dependent clone is a different object standing
        // for the same transaction, and refusing those would break legitimate fan-out.
        if (enlisted.Ambient is not null && enlisted.Ambient != System.Transactions.Transaction.Current)
        {
            Throw.JobPersistenceException(
                $"The transaction the connection enlisted for scheduler '{InstanceName}' belongs to is no longer the "
                + "current one, so this operation would run with no transaction at all. Keep the enlistment scope inside "
                + "the transaction scope it was created in, and dispose it before that scope ends.");
        }

        var expected = DbProvider.ExpectedConnectionType();
        if (expected is not null && !expected.IsInstanceOfType(enlisted.Connection))
        {
            Throw.JobPersistenceException(
                $"The connection enlisted for scheduler '{InstanceName}' is {enlisted.Connection.GetType().FullName}, but "
                + $"this job store is configured for {expected.FullName}. A connection from a different provider cannot "
                + "carry its commands - configure both against the same one.");
        }

        if (!enlisted.TryClaim())
        {
            Throw.JobPersistenceException(
                $"The connection enlisted for scheduler '{InstanceName}' is already serving another job store operation. "
                + "An enlisted connection carries a single transaction and cannot be used concurrently, so scheduler calls "
                + "made inside an enlistment scope must be awaited one at a time.");
        }

        try
        {
            // Anything that is not open needs opening - Broken and Connecting are their own states, and
            // handing a broken connection to the delegate produces a provider error instead of any of
            // the diagnostics above.
            if (enlisted.Connection.State != ConnectionState.Open)
            {
                if (enlisted.Connection.State != ConnectionState.Closed)
                {
                    await enlisted.Connection.CloseAsync().ConfigureAwait(false);
                }

                await enlisted.Connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is not a persistence failure, and callers match on it.
            enlisted.Release();
            throw;
        }
        catch (Exception e)
        {
            enlisted.Release();
            Throw.JobPersistenceException($"Failed to open the connection enlisted for scheduler '{InstanceName}': {e}", e);
        }

        return new ConnectionAndTransactionHolder(enlisted.Connection, enlisted.Transaction, ownsResources: false, borrowedFrom: enlisted, logger: ConnectionLogger);
    }

    /// <summary>
    /// Whether the current operation runs inside a transaction the application owns. That is the case
    /// only when the application enlisted a connection: a connection the job store opens for itself
    /// deliberately stays outside whatever the caller has in flight.
    /// </summary>
    private bool InApplicationOwnedTransaction =>
        AcceptEnlistedTransactions && AmbientConnection.Get(InstanceName) is not null;

    /// <summary>
    /// Whether the current operation is serialized by the application's transaction instead of by
    /// <see cref="LockHandler" />, which is so for a transaction enlisted on SQLite.
    /// </summary>
    /// <remarks>
    /// <see cref="SqliteLockHandler" /> has a store's operation wait before it opens a transaction. The
    /// application's is open already, and has SQLite's write lock as a rule: waiting for the handler in it
    /// is waiting for an operation that itself waits for that transaction, until the command timeout fails
    /// one of them. That lock keeps every other writer out until the application completes its transaction. It
    /// does not wait for an operation of <see cref="ExternalTransactionJobStore" /> that is halfway: outside an ambient
    /// transaction those commit statement by statement, and the application's can run between two of them.
    /// </remarks>
    private protected bool LocksWithApplicationTransaction =>
        InApplicationOwnedTransaction && Delegate is SQLiteDelegate;

    /// <summary>
    /// Opens a connection that belongs to the job store.
    /// </summary>
    /// <remarks>
    /// While <see cref="AcceptEnlistedTransactions" /> is on, such a connection is kept out of any
    /// ambient <see cref="System.Transactions.Transaction" />. The application takes part by enlisting
    /// a connection, not by the job store quietly joining a scope whose outcome it does not control;
    /// letting it enlist would also put a second connection in that transaction, which needs a
    /// distributed transaction and is not available on every provider.
    /// </remarks>
    private async ValueTask<DbConnection> OpenOwnConnection(CancellationToken cancellationToken)
    {
        using var ambientSuppression = AcceptEnlistedTransactions && System.Transactions.Transaction.Current is not null
            ? new System.Transactions.TransactionScope(
                System.Transactions.TransactionScopeOption.Suppress,
                System.Transactions.TransactionScopeAsyncFlowOption.Enabled)
            : null;

        var conn = DbProvider.CreateConnection();
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return conn;
    }

    /// <summary>
    /// Gets the connection and starts a new transaction.
    /// </summary>
    protected virtual async ValueTask<ConnectionAndTransactionHolder> GetConnection(CancellationToken cancellationToken = default)
    {
        var enlisted = await GetEnlistedConnection(cancellationToken).ConfigureAwait(false);
        if (enlisted is not null)
        {
            return enlisted;
        }

        DbConnection conn;
        DbTransaction tx;
        try
        {
            conn = await OpenOwnConnection(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!IsCallerCancellation(e, cancellationToken))
        {
            Throw.JobPersistenceException($"Failed to obtain DB connection from data source '{DataSource}': {e}", e);
            return default;
        }

        try
        {
            // Quartz's own default rather than the provider's, which varies -- MySQL's is repeatable
            // read -- and would make the store behave differently depending on which database it is
            // talking to.
            tx = await conn.BeginTransactionAsync(
                TransactionIsolationLevel ?? IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await conn.CloseAsync().ConfigureAwait(false);
            if (IsCallerCancellation(e, cancellationToken))
            {
                // Caught rather than filtered out, because the connection just opened is this block's
                // to close whichever way the failure is reported.
                throw;
            }

            Throw.JobPersistenceException("Failure setting up connection.", e);
            return default;
        }

        return new ConnectionAndTransactionHolder(conn, tx, ownsResources: true, borrowedFrom: null, logger: ConnectionLogger);
    }

    /// <summary>
    /// Takes one of the scheduler's locks through the configured handler, and measures how long it took.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every acquisition in the store goes through here rather than calling the handler directly, so
    /// that the lock-wait histogram covers all of them: the scheduling operations, the cluster
    /// check-in's two locks and the misfire handler's. A wait on <c>QRTZ_LOCKS</c> is the one place a
    /// clustered scheduler can stall without anything failing, and this is the number that shows it.
    /// </para>
    /// <para>
    /// A re-entrant acquisition — the handler answering <see langword="false" /> because this requestor
    /// already holds the lock — is not measured. It waited on nothing, and recording it would pull the
    /// histogram down towards zero with hand-backs the operator did not ask about. Nor is an operation in a
    /// transaction the application enlisted on SQLite, which locks with that transaction
    /// (<see cref="LocksWithApplicationTransaction" />) and leaves nothing to release.
    /// </para>
    /// </remarks>
    /// <returns>Whether this caller is the one that has to release the lock.</returns>
    protected async ValueTask<bool> AcquireLock(
        Guid requestorId,
        ConnectionAndTransactionHolder? conn,
        SchedulerLock lockKind,
        CancellationToken cancellationToken = default)
    {
        if (!Meters.JobStoreLockWaitEnabled)
        {
            return await TakeLock(requestorId, conn, lockKind, cancellationToken).ConfigureAwait(false);
        }

        long started = timeProvider.GetTimestamp();
        bool acquired;
        try
        {
            acquired = await TakeLock(requestorId, conn, lockKind, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A failed acquisition is the interesting one: it is what a timed-out or refused lock
            // statement looks like, and leaving it out would report only the waits that ended well.
            Meters.RecordJobStoreLockWait(
                InstanceName,
                InstanceId,
                lockKind.ToLockName(),
                timeProvider.GetElapsedTime(started),
                exception);
            throw;
        }

        if (acquired)
        {
            Meters.RecordJobStoreLockWait(
                InstanceName,
                InstanceId,
                lockKind.ToLockName(),
                timeProvider.GetElapsedTime(started),
                exception: null);
        }

        return acquired;
    }

    private async ValueTask<bool> TakeLock(
        Guid requestorId,
        ConnectionAndTransactionHolder? conn,
        SchedulerLock lockKind,
        CancellationToken cancellationToken)
    {
        if (conn is not null && LocksWithApplicationTransaction)
        {
            await ((SQLiteDelegate) Delegate).TakeWriteLock(conn, cancellationToken).ConfigureAwait(false);
            return false;
        }

        return await LockHandler.AcquireLock(requestorId, conn, lockKind, cancellationToken).ConfigureAwait(false);
    }

    protected async ValueTask ReleaseLock(
        Guid requestorId,
        SchedulerLock? lockKind,
        bool shouldRelease,
        CancellationToken cancellationToken = default)
    {
        if (shouldRelease && lockKind is not null)
        {
            try
            {
                await LockHandler.ReleaseLock(requestorId, lockKind.Value, cancellationToken).ConfigureAwait(false);
            }
            catch (LockException le)
            {
                Logger.LockReleaseFailed(le.Message, le);
            }
        }
    }

    internal ValueTask SignalSchedulingChangeImmediately(
        DateTimeOffset? candidateNewNextFireTime,
        CancellationToken cancellationToken = default)
    {
        return signaler.SignalSchedulingChange(candidateNewNextFireTime, cancellationToken);
    }

    /// <summary>Tells the scheduler listeners of a failure one of the store's loops met.</summary>
    internal ValueTask NotifySchedulerListenersError(SchedulerErrorContext error, CancellationToken cancellationToken)
    {
        return signaler.NotifySchedulerListenersError(error, cancellationToken);
    }

    /// <summary>
    /// Holds back a scheduling change signal until the transaction the application owns has completed.
    /// Signalling while our rows are still uncommitted would send the scheduler thread looking for a
    /// trigger it cannot see yet, and it would then wait out the idle interval before looking again.
    /// </summary>
    internal void SignalSchedulingChangeOnApplicationCommit(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset? candidateNewNextFireTime,
        CancellationToken cancellationToken)
    {
        void Signal(DateTimeOffset? signalTime)
        {
            // Fire and forget: the signaler only wakes the scheduler thread, and this runs from a
            // transaction completion callback that has nothing to await it.
            _ = SignalSchedulingChangeImmediately(signalTime, cancellationToken).AsTask();
        }

        var enlisted = conn.BorrowedFrom;
        if (enlisted is null)
        {
            Signal(candidateNewNextFireTime);
            return;
        }

        // Accumulate on the enlistment rather than in the handler, so every operation in the scope
        // contributes and the earliest candidate wins. Capturing one operation time in a closure would
        // let a later, sooner trigger go unannounced until the idle wait expired.
        enlisted.DeferSignal(candidateNewNextFireTime, Signal);

        // The transaction the enlistment was made under, not whatever is ambient now: an unrelated outer
        // scope governs nothing here, and handing it the signal would drop it when that scope aborts.
        var ambient = enlisted.Ambient;
        if (ambient is null)
        {
            // A bare DbTransaction reports no outcome, so the enlistment scope disposal is the only
            // moment we have; the caller is documented to dispose it after committing.
            return;
        }

        // An ambient transaction does report its outcome, and reports it after the enlistment scope is
        // disposed, so let it own the signal: nothing is raised when the application rolls back. Hooked
        // once per enlistment - a scope that schedules hundreds of jobs would otherwise accumulate that
        // many handlers and fire them all back to back, each able to knock the scheduler off its
        // acquired triggers.
        if (enlisted.AmbientSignalHooked)
        {
            return;
        }

        // Subscribe first: the add accessor throws once the transaction has been disposed, and latching
        // the flags before that would leave neither the ambient flush nor the scope fallback able to
        // raise the signal at all.
        ambient.TransactionCompleted += (_, e) =>
        {
            if (e.Transaction?.TransactionInformation.Status == System.Transactions.TransactionStatus.Committed)
            {
                enlisted.FlushSignal();
            }
        };

        enlisted.AmbientSignalHooked = true;
        enlisted.SignalOwnedByAmbient = true;
    }

    //---------------------------------------------------------------------------
    // Cluster management methods
    //---------------------------------------------------------------------------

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
    /// <seealso cref="CloseConnection(ConnectionAndTransactionHolder, CancellationToken)" />
    protected static async ValueTask CleanupConnection(
        ConnectionAndTransactionHolder? conn,
        CancellationToken cancellationToken = default)
    {
        if (conn is not null)
        {
            // Hand the enlisted connection back so the next operation on this flow can claim it.
            // Released through the holder rather than by looking the enlistment up again, which with
            // nested scopes can resolve to a different entry than the one that was claimed.
            conn.BorrowedFrom?.Release();

            await CloseConnection(conn, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Closes the supplied connection.
    /// </summary>
    /// <param name="connection">The unit of work to close.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected static async ValueTask CloseConnection(
        ConnectionAndTransactionHolder connection,
        CancellationToken cancellationToken = default)
    {
        await connection.Close(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rollback the supplied connection.
    /// </summary>
    protected async ValueTask RollbackConnection(
        ConnectionAndTransactionHolder? connection,
        Exception cause,
        CancellationToken cancellationToken = default)
    {
        if (connection is null)
        {
            // db might be down or similar
            Logger.RollbackWithoutConnectionHolder();
            return;
        }

        await connection.Rollback(IsTransient(cause), cancellationToken).ConfigureAwait(false);
    }


    /// <summary>
    /// Whether a failure is worth retrying — a dropped connection, a deadlock victim, a database that
    /// is momentarily too busy — as opposed to one that will fail again just as surely the second time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The built-in answer comes from <see cref="TransientErrorDetector" />: the driver's own
    /// <see cref="DbException.IsTransient" />, a SQLSTATE in class <c>40</c> (transaction rollback,
    /// <c>40002</c> excepted), SQL Server's transient error numbers, SQLite's busy, locked and
    /// disk I/O error codes, and <see cref="TimeoutException" />, over the whole chain of inner exceptions.
    /// </para>
    /// <para>
    /// <see cref="AdoJobStoreOptions.IsTransient" /> is asked first, for a driver that reports a
    /// retryable condition none of that recognises. It can only add: its <see langword="false" /> is
    /// the same as not having one, so a predicate cannot make the store stop retrying what it already
    /// retries.
    /// </para>
    /// </remarks>
    /// <param name="ex">The exception to classify.</param>
    /// <returns>If the exception is identified as transient.</returns>
    protected virtual bool IsTransient(Exception ex)
        => configuredIsTransient?.Invoke(ex) == true || TransientErrorDetector.IsTransient(ex);

    /// <summary>
    /// Whether a failure is the caller having asked the operation to stop, rather than anything the
    /// database did. Such a failure is reported as itself: nothing has gone wrong with the store,
    /// callers match on <see cref="OperationCanceledException" />, and cancellation was never
    /// transient, so no retry classification depends on it being wrapped.
    /// </summary>
    /// <remarks>
    /// The question is whether the caller asked to stop, not which token the exception happens to
    /// carry. A provider cancels a command through a token of its own linked to the one it was handed
    /// and reports that one, so comparing tokens would fail to recognise most real cancellations. An
    /// <see cref="OperationCanceledException" /> that arises inside the store from something else
    /// entirely — a timeout of its own — keeps the classification it had, because the caller did not
    /// ask to stop and telling them the operation was cancelled would be an answer to a question they
    /// did not ask.
    /// </remarks>
    /// <param name="failure">The exception to classify.</param>
    /// <param name="cancellationToken">The token the operation was given.</param>
    private protected static bool IsCallerCancellation(Exception failure, CancellationToken cancellationToken)
    {
        return failure is OperationCanceledException && cancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// Commit the supplied connection.
    /// </summary>
    /// <param name="connection">The unit of work to commit.</param>
    /// <param name="openNewTransaction">if set to <c>true</c> opens a new transaction.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="JobPersistenceException">The commit failed.</exception>
    protected async ValueTask CommitConnection(
        ConnectionAndTransactionHolder connection,
        bool openNewTransaction,
        CancellationToken cancellationToken = default)
    {
        if (connection is null)
        {
            Logger.CommitWithoutConnectionHolder();
            return;
        }
        await connection.Commit(openNewTransaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one piece of store work, and reports its failure as a <see cref="JobPersistenceException" />
    /// that says what the store was trying to do.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every operation owes its caller that much: a provider exception reaching
    /// <see cref="Extensibility.IJobStore" /> names the statement the database refused and nothing at all
    /// about the scheduling operation that asked for it. This is where the two are put together — once,
    /// rather than in the fifty copies of the same three lines that used to surround every delegate call.
    /// </para>
    /// <para>
    /// Two failures pass through as themselves. A <see cref="JobPersistenceException" /> is already an
    /// answer of this kind: either one this store raised on purpose — an
    /// <see cref="ObjectAlreadyExistsException" /> a caller catches by type, a calendar that is still
    /// referenced — or one an inner operation has already described. Wrapping it would push that answer
    /// into <see cref="Exception.InnerException" />, where nobody reads it, behind a message naming only
    /// whichever outer operation happened to be in progress. An
    /// <see cref="OperationCanceledException" /> is not a persistence failure at all: nothing has gone
    /// wrong with the database, the caller asked to stop, and callers match on the type.
    /// </para>
    /// <para>
    /// Stored JSON that cannot be read stays in the inner exception: the message reaches the dashboard and the HTTP
    /// API, whose readers may not be allowed to see job data (<c>MaskedJobDataKeys</c>).
    /// </para>
    /// </remarks>
    /// <param name="operation">The work to run.</param>
    /// <param name="description">
    /// What that work was, as the tail of "Couldn't …": a verb phrase naming the operation and, where
    /// there is one, its subject — <c>pause trigger 'group.name'</c>.
    /// </param>
    /// <param name="reason">
    /// Asked to explain a failure that is about the stored bytes rather than about the database, and
    /// appended to <paramref name="description" /> when it has an answer.
    /// </param>
    private static async ValueTask<T> Guarded<T>(
        Func<ValueTask<T>> operation,
        string description,
        Func<Exception, string?>? reason = null)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not JobPersistenceException and not OperationCanceledException)
        {
            Throw.JobPersistenceException("Couldn't " + description + reason?.Invoke(e) + ": " + JsonSerializationException.MessageForCaller(e), e);
            return default;
        }
    }

    /// <inheritdoc cref="Guarded{T}(Func{ValueTask{T}}, string, Func{Exception, string})" />
    private static async ValueTask Guarded(
        Func<ValueTask> operation,
        string description,
        Func<Exception, string?>? reason = null)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not JobPersistenceException and not OperationCanceledException)
        {
            Throw.JobPersistenceException("Couldn't " + description + reason?.Invoke(e) + ": " + JsonSerializationException.MessageForCaller(e), e);
        }
    }

    /// <summary>
    /// Why reading a stored object failed, when the failure is about the bytes in the row rather than
    /// about the database that handed them over.
    /// </summary>
    private static string? ReadFailureReason(Exception failure) => failure switch
    {
        TypeLoadException => " because a required type was not found",
        IOException => " because the BLOB couldn't be deserialized",
        _ => null,
    };

    /// <inheritdoc cref="ReadFailureReason" />
    private static string? WriteFailureReason(Exception failure)
    {
        return failure is IOException ? " because the BLOB couldn't be serialized" : null;
    }

    /// <summary>
    /// Execute the given callback in a transaction, taking no lock.
    /// </summary>
    /// <remarks>
    /// Forwards to <see cref="ExecuteInLock{T}" /> with no lock — except under
    /// <see cref="LockAllOperations" />, where every operation including reads has to be serialized. A
    /// transaction the application enlisted there serializes its reads itself
    /// (<see cref="LocksWithApplicationTransaction" />), and one that only reads is not made to take SQLite's
    /// write lock.
    /// </remarks>
    protected ValueTask<T> ExecuteWithoutLock<T>(
        Func<ConnectionAndTransactionHolder, ValueTask<T>> txCallback,
        CancellationToken cancellationToken = default)
    {
        // For SQLite, all operations must be serialized to avoid "database is locked" errors.
        // Route read operations through the same lock as write operations.
        SchedulerLock? lockKind = LockAllOperations && !LocksWithApplicationTransaction ? SchedulerLock.TriggerAccess : null;
        return ExecuteInLock(lockKind, txCallback, cancellationToken);
    }

    /// <summary>
    /// Execute the given callback having acquired the given lock, when it produces no result.
    /// </summary>
    /// <param name="lockKind">
    /// The lock to acquire. If <see langword="null" />, then no lock is acquired, but the
    /// <paramref name="txCallback" /> is still executed in a transaction.
    /// </param>
    /// <param name="txCallback">
    /// The callback to execute after having acquired the given lock.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected async ValueTask ExecuteInLock(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask> txCallback,
        CancellationToken cancellationToken = default)
    {
        await ExecuteInLock<object?>(lockKind, async conn =>
        {
            await txCallback(conn).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Execute the given callback having acquired the given lock.
    /// Depending on the JobStore, the surrounding transaction may be
    /// assumed to be already present (managed).
    /// </summary>
    /// <param name="lockKind">
    /// The lock to acquire. If <see langword="null" />, then no lock is acquired, but the
    /// <paramref name="txCallback" /> is still executed in a transaction.
    /// </param>
    /// <param name="txCallback">
    /// The callback to execute after having acquired the given lock.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected abstract ValueTask<T> ExecuteInLock<T>(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask<T>> txCallback,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Keep retrying <see cref="ExecuteInLocalTransactionLock{T}" /> until it succeeds or the store
    /// shuts down, for work the scheduler cannot simply abandon — completing a firing, releasing an
    /// acquired trigger, and finding out whether a commit that failed was saved after all — whose failure
    /// is almost always a database that is temporarily gone.
    /// </summary>
    /// <remarks>
    /// The scheduler listeners are told of the first failure and then of every
    /// <see cref="AdoJobStoreOptions.RetryableActionErrorLogThreshold" />-th, as the misfire and check-in
    /// loops log theirs.
    /// </remarks>
    protected async ValueTask RetryExecuteInLocalTransactionLock(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask> txCallback,
        CancellationToken cancellationToken = default)
    {
        await RetryExecuteInLocalTransactionLock<object?>(lockKind, async holder =>
        {
            await txCallback(holder).ConfigureAwait(false);
            return null;
        }, requestorId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="RetryExecuteInLocalTransactionLock(SchedulerLock?, Func{ConnectionAndTransactionHolder, ValueTask}, CancellationToken)" />
    /// <param name="lockKind">
    /// The lock to acquire. If <see langword="null" />, then no lock is acquired.
    /// </param>
    /// <param name="txCallback">The callback to execute after having acquired the given lock.</param>
    /// <param name="requestorId">
    /// The identity the lock is taken under. Pass the one an outer attempt used, so that a nested
    /// retry is recognised as the same owner rather than deadlocking against itself.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected async ValueTask<T> RetryExecuteInLocalTransactionLock<T>(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask<T>> txCallback,
        Guid? requestorId = null,
        CancellationToken cancellationToken = default)
    {
        int failures = 0;
        while (!shutdown)
        {
            try
            {
                return await ExecuteInLocalTransactionLock(lockKind, txCallback, txValidator: null, requestorId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (IsCallerCancellation(e, cancellationToken))
            {
                // There is nothing here to retry. Without this the delay below would throw the same
                // exception one interval later, after this loop had reported a store failure that did
                // not happen - to the log, or to every scheduler listener.
                throw;
            }
            catch (JobPersistenceException jpe)
            {
                // A commit the caller cancelled arrives here too, as a failure of the commit. That is not a
                // store failure to report either, and the delay below ends the loop.
                if (failures % RetryableActionErrorLogThreshold == 0 && !cancellationToken.IsCancellationRequested)
                {
                    // No keys: the callback being retried is an arbitrary unit of store work, and the
                    // failure is the connection rather than anything the work was about.
                    SchedulerErrorContext error = new()
                    {
                        Message = $"The job store could not complete an operation. It tries again every {DbRetryInterval} until it succeeds or the store shuts down",
                        Exception = jpe,
                    };
                    await signaler.NotifySchedulerListenersError(error, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                Logger.RetryInLocalTransactionLockFailed(e.Message, e);
            }

            failures++;

            // retry every N seconds (the db connection must be failed)
            await Task.Delay(DbRetryInterval, timeProvider, cancellationToken).ConfigureAwait(false);
        }

        Throw.InvalidOperationException("JobStore is shutdown - aborting retry");
        return default;
    }

    /// <summary>
    /// Execute the given callback having optionally acquired the given lock, on a connection and
    /// transaction this store owns and commits itself, when the callback produces no result.
    /// </summary>
    protected async ValueTask ExecuteInLocalTransactionLock(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask> txCallback,
        CancellationToken cancellationToken = default)
    {
        await ExecuteInLocalTransactionLock<object?>(lockKind, async conn =>
        {
            await txCallback(conn).ConfigureAwait(false);
            return null;
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Execute the given callback having optionally acquired the given lock, on a connection and
    /// transaction this store owns and commits itself.
    /// </summary>
    /// <param name="lockKind">
    /// The lock to acquire. If <see langword="null" />, then no lock is acquired, but the
    /// <paramref name="txCallback" /> is still executed in a transaction of this store's own.
    /// </param>
    /// <param name="txCallback">
    /// The callback to execute after having acquired the given lock.
    /// </param>
    /// <param name="txValidator">
    /// Asked, when the commit fails, whether the work landed anyway. Trigger acquisition uses it: a
    /// commit that reported an error but did reach the database must not be retried, or the same
    /// triggers are acquired twice.
    /// </param>
    /// <param name="requestorId">
    /// The identity the lock is taken under. Defaults to the caller id of the current operation, and
    /// otherwise to a fresh one.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected async ValueTask<T> ExecuteInLocalTransactionLock<T>(
        SchedulerLock? lockKind,
        Func<ConnectionAndTransactionHolder, ValueTask<T>> txCallback,
        Func<ConnectionAndTransactionHolder, T, ValueTask<bool>>? txValidator = null,
        Guid? requestorId = null,
        CancellationToken cancellationToken = default)
    {
        if (requestorId is null)
        {
            requestorId = Core.AmbientJobExecution.CurrentCallerId;
            if (requestorId is null)
            {
                requestorId = Guid.NewGuid();
            }
        }

        // Retrying inside a transaction the application owns is pointless and harmful: the first failure
        // has already doomed that transaction on most providers, so a second attempt would only pile
        // another error on top of it. Let the caller decide what to do instead.
        bool applicationOwnedTransaction = InApplicationOwnedTransaction;
        int maxRetries = applicationOwnedTransaction ? 0 : MaxTransientRetries;
        int totalAttempts = maxRetries + 1;
        for (int attempt = 1; attempt <= totalAttempts; attempt++)
        {
            bool transOwner = false;
            ConnectionAndTransactionHolder? conn = null;

            // What the work owes the listeners, taken from the unit of work only once it has committed
            // and raised only once the lock is released: listener code neither runs inside the store's
            // transaction and lock nor hears of work that rolled back. An attempt that fails leaves this
            // null, and its unit of work — notifications and all — is discarded with it.
            List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? committedNotifications = null;
            try
            {
                if (lockKind is not null)
                {
                    // If we aren't using db locks, then delay getting DB connection
                    // until after acquiring the lock since it isn't needed.
                    if (LockHandler.RequiresConnection || LocksWithApplicationTransaction)
                    {
                        conn = await GetLocalTransactionConnection(cancellationToken).ConfigureAwait(false);
                    }

                    transOwner = await AcquireLock(requestorId.Value, conn, lockKind.Value, cancellationToken).ConfigureAwait(false);
                }

                if (conn is null)
                {
                    conn = await GetLocalTransactionConnection(cancellationToken).ConfigureAwait(false);
                }

                T result = await txCallback(conn).ConfigureAwait(false);
                try
                {
                    await CommitConnection(conn, false, cancellationToken).ConfigureAwait(false);
                }
                catch (JobPersistenceException jpe)
                {
                    await RollbackConnection(conn, jpe, cancellationToken).ConfigureAwait(false);
                    if (txValidator is null)
                    {
                        throw;
                    }
                    if (!await RetryExecuteInLocalTransactionLock(
                            lockKind,
                            async connection => await txValidator(connection, result).ConfigureAwait(false),
                            requestorId,
                            cancellationToken).ConfigureAwait(false))
                    {
                        throw;
                    }
                }

                DateTimeOffset? sigTime = conn.SignalSchedulingChangeOnTxCompletion;

                // Arrange a signal for after the commit even when the job store did not ask for one:
                // QuartzScheduler notifies the scheduler thread as soon as the store call returns, which
                // here is still before the application commits, so that notification finds nothing and
                // the thread settles down for a whole idle interval. Taking the lock stands in for "this
                // may have changed the schedule" - doing it for reads as well would signal an unknown
                // earlier time on every query and keep bouncing acquired triggers back to waiting. A read
                // in the application's transaction takes no lock, on SQLite either.
                // Asked of the holder rather than the registry: a subclass overriding GetConnection can
                // return one it opened itself even while an enlistment exists on this flow.
                if (conn.BorrowedFrom is not null
                    && (sigTime is not null || lockKind is not null))
                {
                    SignalSchedulingChangeOnApplicationCommit(conn, sigTime, cancellationToken);
                }
                else if (sigTime is not null)
                {
                    await SignalSchedulingChangeImmediately(sigTime, cancellationToken).ConfigureAwait(false);
                }

                committedNotifications = conn.TakeNotificationsAfterCommit();
                return result;
            }
            catch (JobPersistenceException jpe)
            {
                await RollbackConnection(conn, jpe, cancellationToken).ConfigureAwait(false);
                if (attempt < totalAttempts && IsTransient(jpe))
                {
                    Logger.TransientFailureInLocalTransactionLock(attempt, totalAttempts, TransientRetryInterval, jpe);
                }
                else
                {
                    throw;
                }
            }
            catch (OperationCanceledException e) when (IsCallerCancellation(e, cancellationToken))
            {
                // Rolled back and released as any other failure is, and then reported as itself: the
                // caller asked to stop, so "Unexpected runtime exception" is the wrong answer and the
                // wrong type for a caller matching on cancellation. The rollback runs on
                // CancellationToken.None deliberately - the token that just fired is the reason there
                // is anything to roll back, and passing it makes RollbackAsync refuse before it starts,
                // which leaves the transaction to the connection close and logs a rollback failure that
                // is only this method having handed the rollback a cancelled token.
                await RollbackConnection(conn, e, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception e)
            {
                await RollbackConnection(conn, e, cancellationToken).ConfigureAwait(false);
                Throw.JobPersistenceException("Unexpected runtime exception: " + JsonSerializationException.MessageForCaller(e), e);
                return default;
            }
            finally
            {
                try
                {
                    await ReleaseLock(requestorId.Value, lockKind, transOwner, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await CleanupConnection(conn, cancellationToken).ConfigureAwait(false);
                }

                await RaiseNotificationsAfterCommit(committedNotifications, cancellationToken).ConfigureAwait(false);
            }

            // Delay before the next attempt
            await Task.Delay(TransientRetryInterval, timeProvider, cancellationToken).ConfigureAwait(false);
        }

        Throw.InvalidOperationException("ExecuteInLocalTransactionLock retry loop exited unexpectedly");
        return default;
    }

    /// <summary>
    /// Raises the listener notifications a unit of work recorded with
    /// <see cref="ConnectionAndTransactionHolder.NotifyAfterCommit" />, in the order it recorded them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called by each wrapper that runs store work once that work is committed and its lock released —
    /// or, where the transaction is the application's, once the store's own part is done, which is as
    /// late as the store can see.
    /// </para>
    /// <para>
    /// One that throws is logged and the rest are raised: the work has committed, and nothing here may
    /// fail it. A wrapper that retries on a failure would otherwise run committed work again, and keep
    /// doing so while the callback keeps throwing. A cancellation is the caller's, and still ends the call.
    /// </para>
    /// </remarks>
    private protected async ValueTask RaiseNotificationsAfterCommit(
        List<Func<ISchedulerSignaler, CancellationToken, ValueTask>>? notifications,
        CancellationToken cancellationToken)
    {
        if (notifications is null)
        {
            return;
        }

        foreach (Func<ISchedulerSignaler, CancellationToken, ValueTask> notify in notifications)
        {
            try
            {
                await notify(signaler, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!IsCallerCancellation(e, cancellationToken))
            {
                LogWorkAfterCommitFailed(e);
            }
        }
    }

    /// <summary>
    /// Logs a failure of the work after a commit, unless the log is what keeps failing: there is nowhere
    /// left to say so then, and the committed operation must not fail for it either.
    /// </summary>
    private void LogWorkAfterCommitFailed(Exception failure)
    {
        try
        {
            Logger.WorkAfterCommitFailed(failure);
        }
        catch (Exception)
        {
            // Nowhere left to report it.
        }
    }
}
