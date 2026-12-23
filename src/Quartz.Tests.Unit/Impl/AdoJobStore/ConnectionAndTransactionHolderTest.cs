using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;

using FakeItEasy;

using Quartz.Impl.AdoJobStore;
using Quartz.Logging;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <remarks>
/// Non-parallelizable because the tests of what is logged hand the process-wide <see cref="LogProvider" /> a
/// recorder of their own.
/// </remarks>
[NonParallelizable]
public sealed class ConnectionAndTransactionHolderTest
{
    [TearDown]
    public void ForgetTheRecordingLogProvider()
    {
        LogProvider.SetCurrentLogProvider(null);
    }

    [Test]
    public void Rollback_WhenTransactionDisconnected_SkipsRollbackWithoutError()
    {
        DbConnection connection = A.Fake<DbConnection>();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: null);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        holder.Rollback(transientError: false);

        Assert.That(transaction.RollbackCalled, Is.False);
    }

    [Test]
    public void Rollback_WhenTransactionConnected_CallsRollback()
    {
        DbConnection connection = A.Fake<DbConnection>();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: connection);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        holder.Rollback(transientError: false);

        Assert.That(transaction.RollbackCalled, Is.True);
    }

    [Test]
    public void Rollback_WhenTransactionIsNull_DoesNothing()
    {
        DbConnection connection = A.Fake<DbConnection>();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction: null);

        holder.Rollback(transientError: false);
    }

    /// <summary>
    /// Npgsql reports a transaction its broken connector has disposed by throwing from
    /// <see cref="DbTransaction.Connection" /> rather than answering <see langword="null" />, which
    /// made the zombie check itself throw. The store's rollback after a failed commit then raised an
    /// <see cref="ObjectDisposedException" /> in place of the commit's own failure (#4255).
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void Rollback_WhenTheDriverHasDisposedTheTransaction_SkipsRollbackWithoutError(bool transientError)
    {
        DbConnection connection = A.Fake<DbConnection>();
        DisposedDbTransaction transaction = new DisposedDbTransaction();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        Action rollback = () => holder.Rollback(transientError);

        rollback.Should().NotThrow(
            "a disposed transaction has ended, so there is nothing to roll back, and the failure the caller is handling is the one to report");
        transaction.RollbackCalled.Should().BeFalse("the transaction is gone, and the database has aborted it");
        holder.IsTransactionZombied.Should().BeTrue();
    }

    [Test]
    public void Commit_WhenTheDriverHasDisposedTheTransaction_ReportsItDisconnected()
    {
        DbConnection connection = A.Fake<DbConnection>();
        DisposedDbTransaction transaction = new DisposedDbTransaction();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        Action commit = () => holder.Commit(openNewTransaction: false);

        // Exactly, because ObjectDisposedException is an InvalidOperationException too.
        commit.Should().Throw<JobPersistenceException>()
            .WithInnerExceptionExactly<InvalidOperationException>()
            .WithMessage("Transaction not connected, or was disconnected");
        transaction.CommitCalled.Should().BeFalse();
    }

    [Test]
    public void OwnsResources_DefaultsToTrue()
    {
        DbConnection connection = A.Fake<DbConnection>();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction: null);

        holder.OwnsResources.Should().BeTrue("a holder that opened its own connection is responsible for it");
    }

    [Test]
    public void BorrowedHolder_LeavesTheApplicationsTransactionAlone()
    {
        DbConnection connection = A.Fake<DbConnection>();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: connection);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction, ownsResources: false);

        holder.Commit(openNewTransaction: false);
        holder.Rollback(transientError: false);

        holder.OwnsResources.Should().BeFalse();
        transaction.CommitCalled.Should().BeFalse("the application decides when its transaction commits");
        transaction.RollbackCalled.Should().BeFalse("rolling back here would discard the application's own work too");
    }

    [Test]
    public void BorrowedHolder_LeavesTheApplicationsConnectionOpen()
    {
        TestDbConnection connection = new TestDbConnection();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: connection);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction, ownsResources: false);

        holder.Close();
        holder.Dispose();

        connection.CloseCalled.Should().BeFalse("the application keeps using its connection after we are done");
        connection.DisposeCalled.Should().BeFalse();
    }

    [Test]
    public void OwnedHolder_ClosesItsConnection()
    {
        TestDbConnection connection = new TestDbConnection();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction: null);

        holder.Close();

        connection.CloseCalled.Should().BeTrue();
    }

    /// <summary>
    /// Microsoft.Data.Sqlite before 10.0 does not notice that SQLite rolled a failed commit back. Its rollback
    /// throws, and closing the connection rolls back once more and throws the same. The failure that led there is
    /// transient and the operation is run again, so neither is an error of its own.
    /// </summary>
    [TestCase(true, new LogLevel[0])]
    [TestCase(false, new[] { LogLevel.Error, LogLevel.Error })]
    public void Close_AfterAFailedRollback_IsAnErrorOnlyWhenTheRollbackWas(bool transientError, LogLevel[] logged)
    {
        LevelRecordingLogProvider logs = new LevelRecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
        InvalidOperationException noTransaction = new InvalidOperationException("cannot rollback - no transaction is active");
        TestDbConnection connection = new TestDbConnection { CloseFailure = noTransaction };
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: connection) { RollbackFailure = noTransaction };
        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        holder.Rollback(transientError);
        holder.Close();

        connection.CloseCalled.Should().BeTrue();
        logs.WarningsAndErrors.Should().Equal(logged);
    }

    [Test]
    public void Close_ThatFailsOnItsOwn_IsAnError()
    {
        LevelRecordingLogProvider logs = new LevelRecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
        TestDbConnection connection = new TestDbConnection { CloseFailure = new InvalidOperationException("no") };
        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, new TestDbTransaction(dbConnection: connection));

        holder.Rollback(transientError: true);
        holder.Close();

        logs.WarningsAndErrors.Should().Equal(new[] { LogLevel.Error }, "the rollback went through, so nothing explains this failure");
    }

    /// <summary>Records the level of each warning and error logged while it is the current log provider.</summary>
    private sealed class LevelRecordingLogProvider : ILogProvider
    {
        public List<LogLevel> WarningsAndErrors { get; } = new List<LogLevel>();

        public Logger GetLogger(string name)
        {
            return (logLevel, messageFunc, exception, formatParameters) =>
            {
                // LibLog asks whether a level is enabled by passing no message.
                if (messageFunc != null && logLevel >= LogLevel.Warn)
                {
                    WarningsAndErrors.Add(logLevel);
                }

                return true;
            };
        }

        public IDisposable OpenNestedContext(string message) => throw new NotSupportedException();

        public IDisposable OpenMappedContext(string key, object value, bool destructure = false) => throw new NotSupportedException();
    }

    private sealed class TestDbConnection : DbConnection
    {
        public Exception CloseFailure { get; set; }

        public bool CloseCalled { get; private set; }

        public bool DisposeCalled { get; private set; }

        public override string ConnectionString { get; set; } = "";

        public override string Database => "";

        public override string DataSource => "";

        public override string ServerVersion => "";

        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Close()
        {
            CloseCalled = true;
            if (CloseFailure != null)
            {
                throw CloseFailure;
            }
        }

        public override void Open()
        {
        }

        protected override void Dispose(bool disposing)
        {
            DisposeCalled = true;
            base.Dispose(disposing);
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    private sealed class TestDbTransaction : DbTransaction
    {
        private readonly DbConnection dbConnection;

        public TestDbTransaction(DbConnection dbConnection)
        {
            this.dbConnection = dbConnection;
        }

        public Exception RollbackFailure { get; set; }

        public bool RollbackCalled { get; private set; }

        public bool CommitCalled { get; private set; }

        protected override DbConnection DbConnection => dbConnection;

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        public override void Commit()
        {
            CommitCalled = true;
        }

        public override void Rollback()
        {
            RollbackCalled = true;
            if (RollbackFailure != null)
            {
                throw RollbackFailure;
            }
        }
    }

    /// <summary>
    /// A transaction as Npgsql leaves it once its connector has broken: disposed, so that every member,
    /// <see cref="DbTransaction.Connection" /> included, throws <see cref="ObjectDisposedException" />.
    /// </summary>
    private sealed class DisposedDbTransaction : DbTransaction
    {
        public bool RollbackCalled { get; private set; }

        public bool CommitCalled { get; private set; }

        protected override DbConnection DbConnection => throw Disposed();

        public override IsolationLevel IsolationLevel => throw Disposed();

        public override void Commit()
        {
            CommitCalled = true;
            throw Disposed();
        }

        public override void Rollback()
        {
            RollbackCalled = true;
            throw Disposed();
        }

        private static ObjectDisposedException Disposed() => new ObjectDisposedException("NpgsqlTransaction");
    }
}
