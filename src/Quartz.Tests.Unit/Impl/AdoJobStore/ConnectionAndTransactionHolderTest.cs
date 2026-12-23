using System.Data;
using System.Data.Common;

using FakeItEasy;

using Microsoft.Extensions.Logging;

using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

public sealed class ConnectionAndTransactionHolderTest
{
    [Test]
    public async Task Rollback_WhenTransactionDisconnected_SkipsRollbackWithoutError()
    {
        DbConnection connection = A.Fake<DbConnection>();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: null);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        await holder.Rollback(transientError: false);

        Assert.That(transaction.RollbackCalled, Is.False);
    }

    [Test]
    public async Task Rollback_WhenTransactionConnected_CallsRollback()
    {
        DbConnection connection = A.Fake<DbConnection>();
        TestDbTransaction transaction = new TestDbTransaction(dbConnection: connection);

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        await holder.Rollback(transientError: false);

        Assert.That(transaction.RollbackCalled, Is.True);
    }

    [Test]
    public async Task Rollback_WhenTransactionIsNull_DoesNothing()
    {
        DbConnection connection = A.Fake<DbConnection>();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction: null);

        await holder.Rollback(transientError: false);
    }

    /// <summary>
    /// Npgsql reports a transaction its broken connector has disposed by throwing from
    /// <see cref="DbTransaction.Connection" /> rather than answering <see langword="null" />, which
    /// made the zombie check itself throw. The store's rollback after a failed commit then raised an
    /// <see cref="ObjectDisposedException" /> in place of the commit's own failure (#4255).
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Rollback_WhenTheDriverHasDisposedTheTransaction_SkipsRollbackWithoutError(bool transientError)
    {
        DbConnection connection = A.Fake<DbConnection>();
        DisposedDbTransaction transaction = new DisposedDbTransaction();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        Func<Task> rollback = async () => await holder.Rollback(transientError);

        await rollback.Should().NotThrowAsync(
            "a disposed transaction has ended, so there is nothing to roll back, and the failure the caller is handling is the one to report");
        transaction.RollbackCalled.Should().BeFalse("the transaction is gone, and the database has aborted it");
        holder.IsTransactionZombied.Should().BeTrue();
    }

    [Test]
    public async Task Commit_WhenTheDriverHasDisposedTheTransaction_ReportsItDisconnected()
    {
        DbConnection connection = A.Fake<DbConnection>();
        DisposedDbTransaction transaction = new DisposedDbTransaction();

        ConnectionAndTransactionHolder holder = new ConnectionAndTransactionHolder(connection, transaction);

        Func<Task> commit = async () => await holder.Commit(openNewTransaction: false);

        // Exactly, because ObjectDisposedException is an InvalidOperationException too.
        (await commit.Should().ThrowAsync<JobPersistenceException>())
            .WithInnerExceptionExactly<InvalidOperationException>()
            .WithMessage("Transaction not connected, or was disconnected");
        transaction.CommitCalled.Should().BeFalse();
    }

    [Test]
    public async Task BorrowedHolder_LeavesTheApplicationsTransactionAlone()
    {
        var connection = new TestDbConnection();
        var transaction = new TestDbTransaction(dbConnection: connection);

        var holder = new ConnectionAndTransactionHolder(connection, transaction, ownsResources: false);

        await holder.Commit(openNewTransaction: false);
        await holder.Rollback(transientError: false);

        holder.OwnsResources.Should().BeFalse();
        transaction.CommitCalled.Should().BeFalse("the application decides when its transaction commits");
        transaction.RollbackCalled.Should().BeFalse("rolling back here would discard the application's own work too");
    }

    [Test]
    public async Task BorrowedHolder_LeavesTheApplicationsConnectionOpen()
    {
        var connection = new TestDbConnection();
        var transaction = new TestDbTransaction(dbConnection: connection);

        var holder = new ConnectionAndTransactionHolder(connection, transaction, ownsResources: false);

        await holder.Close();
        holder.Dispose();

        connection.CloseCalled.Should().BeFalse("the application keeps using its connection after we are done");
        connection.DisposeCalled.Should().BeFalse();
    }

    [Test]
    public async Task OwnedHolder_ClosesItsConnection()
    {
        var connection = new TestDbConnection();

        var holder = new ConnectionAndTransactionHolder(connection, transaction: null);

        holder.OwnsResources.Should().BeTrue("a holder that opened its own connection is responsible for it");

        await holder.Close();

        connection.CloseCalled.Should().BeTrue();
    }

    /// <summary>
    /// Microsoft.Data.Sqlite before 10.0 does not notice that SQLite rolled a failed commit back. Its rollback
    /// throws, and in 8.0 closing the connection rolls back once more and throws the same. The failure that led
    /// there is transient and the operation is run again, so neither is an error of its own.
    /// </summary>
    [TestCase(true, LogLevel.Debug)]
    [TestCase(false, LogLevel.Error)]
    public async Task Close_AfterAFailedRollback_IsAnErrorOnlyWhenTheRollbackWas(bool transientError, LogLevel logged)
    {
        InvalidOperationException noTransaction = new("cannot rollback - no transaction is active");
        TestDbConnection connection = new() { CloseFailure = noTransaction };
        TestDbTransaction transaction = new(dbConnection: connection) { RollbackFailure = noTransaction };
        using RecordingLoggerProvider logs = new();
        ConnectionAndTransactionHolder holder = LoggingHolder(connection, transaction, logs);

        await holder.Rollback(transientError);
        await holder.Close();

        connection.CloseCalled.Should().BeTrue();
        logs.Entries.Select(x => x.Level).Should().Equal([logged, logged], "the rollback failed, and then the close did");
    }

    [Test]
    public async Task Close_ThatFailsOnItsOwn_IsAnError()
    {
        TestDbConnection connection = new() { CloseFailure = new InvalidOperationException("no") };
        using RecordingLoggerProvider logs = new();
        ConnectionAndTransactionHolder holder = LoggingHolder(connection, new TestDbTransaction(dbConnection: connection), logs);

        await holder.Rollback(transientError: true);
        await holder.Close();

        logs.Entries.Select(x => x.Level).Should().Equal([LogLevel.Error], "the rollback went through, so nothing explains this failure");
    }

    private static ConnectionAndTransactionHolder LoggingHolder(DbConnection connection, DbTransaction transaction, RecordingLoggerProvider logs)
    {
        using LoggerFactory factory = new([logs]);
        return new ConnectionAndTransactionHolder(connection, transaction, ownsResources: true, borrowedFrom: null, factory.CreateLogger<ConnectionAndTransactionHolder>());
    }

    private sealed class TestDbConnection : DbConnection
    {
        public Exception CloseFailure { get; init; }

        public bool CloseCalled { get; private set; }

        public bool DisposeCalled { get; private set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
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
            if (CloseFailure is not null)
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

        public Exception RollbackFailure { get; init; }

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
            if (RollbackFailure is not null)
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
