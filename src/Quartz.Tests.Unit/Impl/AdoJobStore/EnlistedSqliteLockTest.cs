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

#nullable enable

using System.Data.Common;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Jobs;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A scheduler call in a transaction the application enlisted, on a SQLite file, while another operation of the
/// store is under way. The store lets its own operations at the database one at a time, through a gate in process,
/// and SQLite lets one transaction write at a time: a call that waited for the gate with its transaction open
/// waited for an operation that was itself waiting for that transaction, until the driver gave up on one of them.
/// </summary>
/// <remarks>
/// The driver blocks its thread while it waits for SQLite's lock, so the operation that has to wait runs on a
/// thread of its own. Nothing is retried: a retry would let an operation that timed out once pass for one that
/// waited its turn.
/// </remarks>
public sealed class EnlistedSqliteLockTest
{
    private const string Group = "orders";

    /// <summary>How long the driver waits for SQLite's lock before it fails with "database is locked".</summary>
    private static readonly TimeSpan lockTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private static readonly JobKey enlisted = new("enlisted", Group);
    private static readonly JobKey other = new("other", Group);

    private SqliteTestDatabase database = null!;
    private string connectionString = null!;
    private ServiceProvider? container;
    private IScheduler scheduler = null!;
    private WatchedDbProvider connections = null!;
    private PausingSqliteDelegate driverDelegate = null!;
    private ISchedulerSignaler signaler = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        driverDelegate = new PausingSqliteDelegate();
        signaler = A.Fake<ISchedulerSignaler>();
        database = new SqliteTestDatabase("enlisted-lock");
        connectionString = new SqliteConnectionStringBuilder(database.ConnectionString)
        {
            DefaultTimeout = (int) lockTimeout.TotalSeconds,
        }.ToString();
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        driverDelegate.Resume.TrySetResult();
        if (container is not null)
        {
            await container.DisposeAsync();
            container = null;
        }

        database.Dispose();
    }

    /// <summary>
    /// The application's transaction has SQLite's write lock, and another operation has the store's gate and waits
    /// for that lock. The application's call completes in the transaction it was made in, and the other operation
    /// follows once the application commits.
    /// </summary>
    [Test]
    public async Task ACallInTheApplicationsTransactionDoesNotWaitForAnOperationThatWaitsForThatTransaction(
        [Values] bool writes,
        [Values] bool ambientTransactions)
    {
        await Build(ambientTransactions);

        await using SqliteConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();

        // An operation of the store asks for its connection once it has the gate.
        Task gateTaken = connections.NextConnection();
        Task otherOperation = Task.Run(async () => await scheduler.AddJob(Job(other)));
        await gateTaken.WaitAsync(patience);

        using (scheduler.EnlistTransaction(transaction))
        {
            if (writes)
            {
                await scheduler.AddJob(Job(enlisted));
            }
            else
            {
                (await scheduler.Exists(enlisted)).Should().BeFalse();
            }

            otherOperation.IsCompleted.Should().BeFalse(
                "it waits for the write lock the application's transaction still has, so the call that has returned did not wait for it");
            await transaction.CommitAsync();
        }

        await otherOperation.WaitAsync(patience);
        (await scheduler.Exists(other)).Should().BeTrue("the other operation waited its turn and did not fail");
        (await scheduler.Exists(enlisted)).Should().Be(writes);
    }

    /// <summary>
    /// A deferred transaction has no lock until a statement takes one. The application's write asks for the write
    /// lock before it reads anything, so it waits for the operation that has the lock: had it read first, its
    /// transaction would keep that operation from committing, and neither could go on.
    /// </summary>
    [Test]
    public async Task AWriteInADeferredTransactionWaitsForTheOperationThatHasTheWriteLock()
    {
        await Build(ambientTransactions: false);
        Task otherOperation = await StartAnOperationThatKeepsTheWriteLock();

        await using SqliteConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);

        Task reachedDatabase = driverDelegate.NextCommandOn(connection);
        Task write = Task.Run(async () =>
        {
            using (scheduler.EnlistTransaction(transaction))
            {
                await scheduler.AddJob(Job(enlisted));
            }
        });
        await reachedDatabase.WaitAsync(patience);

        // Time for a call that read first to have read, and so to hold what the other operation's commit waits for.
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        write.IsCompleted.Should().BeFalse("the other operation still has the write lock");

        driverDelegate.Resume.SetResult();
        await otherOperation.WaitAsync(patience);
        await write.WaitAsync(patience);
        await transaction.CommitAsync();

        (await scheduler.Exists(other)).Should().BeTrue();
        (await scheduler.Exists(enlisted)).Should().BeTrue();
    }

    /// <summary>
    /// A read takes no lock of the store's in the application's transaction, so a transaction that only reads is
    /// never made one that writes, and does not wait for one that does.
    /// </summary>
    [Test]
    public async Task AReadInADeferredTransactionDoesNotWaitForTheOperationThatHasTheWriteLock()
    {
        await Build(ambientTransactions: false);
        Task otherOperation = await StartAnOperationThatKeepsTheWriteLock();

        await using SqliteConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
        {
            using (scheduler.EnlistTransaction(transaction))
            {
                Task<bool> read = Task.Run(async () => await scheduler.Exists(other));
                (await read.WaitAsync(patience)).Should().BeFalse("the operation that stores the job has not committed");
            }

            await transaction.CommitAsync();
        }

        driverDelegate.Resume.SetResult();
        await otherOperation.WaitAsync(patience);
        (await scheduler.Exists(other)).Should().BeTrue();
    }

    /// <summary>
    /// One connection carries one transaction and serves one call at a time, so a second call is refused, as it is
    /// on every other database.
    /// </summary>
    [Test]
    public async Task ACallWhileAnotherRunsInTheSameEnlistmentIsRefused()
    {
        await Build(ambientTransactions: false);

        await using SqliteConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();

        using (scheduler.EnlistTransaction(transaction))
        {
            Task first = await StartAnOperationThatKeepsTheWriteLock();

            Func<Task> second = () => Task.Run(async () => await scheduler.AddJob(Job(enlisted))).WaitAsync(patience);
            await second.Should().ThrowAsync<JobPersistenceException>().WithMessage("*is already serving another job store operation*");

            driverDelegate.Resume.SetResult();
            await first.WaitAsync(patience);
            await transaction.CommitAsync();
        }

        (await scheduler.Exists(other)).Should().BeTrue("the refusal left the first call and its transaction alone");
        (await scheduler.Exists(enlisted)).Should().BeFalse();
    }

    /// <summary>
    /// The scheduler looks for triggers as a call that wrote returns, which is before the application commits. The
    /// store tells it to look again as the enlistment ends, after the commit.
    /// </summary>
    [Test]
    public async Task TheSchedulerIsToldOfAWriteAsTheEnlistmentEndsAndNeverOfARead([Values] bool ambientTransactions)
    {
        await Build(ambientTransactions);

        await using SqliteConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();

        using (scheduler.EnlistTransaction(transaction))
        {
            await scheduler.Exists(enlisted);
        }

        SignalsReceived().Should().Be(0, "a read changes no schedule");

        using (scheduler.EnlistTransaction(transaction))
        {
            await scheduler.ScheduleJob(
                Job(enlisted),
                TriggerBuilder.Create().WithIdentity("enlisted", Group).StartAt(DateTimeOffset.UtcNow.AddHours(1)).Build());
            await transaction.CommitAsync();
            SignalsReceived().Should().Be(0, "the enlistment has not ended");
        }

        SignalsReceived().Should().Be(1);
    }

    private int SignalsReceived()
    {
        return Fake.GetCalls(signaler).Count(call => call.Method.Name == nameof(ISchedulerSignaler.SignalSchedulingChange));
    }

    /// <summary>
    /// Starts storing a job and stops halfway: the operation has the store's gate and SQLite's write lock until
    /// <see cref="PausingSqliteDelegate.Resume" /> is set.
    /// </summary>
    private async Task<Task> StartAnOperationThatKeepsTheWriteLock()
    {
        driverDelegate.PauseAt = other;
        Task operation = Task.Run(async () => await scheduler.AddJob(Job(other)));
        await driverDelegate.Paused.Task.WaitAsync(patience);
        return operation;
    }

    private static IJobDetail Job(JobKey key) => JobBuilder.Create<NoOpJob>().WithIdentity(key).StoreDurably().Build();

    private async Task Build(bool ambientTransactions)
    {
        ServiceCollection services = new();
        services.AddSingleton(signaler);
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "orders";
                options.InstanceId = "node-a";
            });

            q.UsePersistentStore(persistent =>
            {
                // Before UseSqlite, whose delegate registration is try-add.
                persistent.UseDriverDelegate(_ => driverDelegate);
                persistent.UseSqlite(SqliteFactory.Instance, connectionString);
                persistent.UseConnectionProvider(_ => connections = new WatchedDbProvider(new DbProvider("SQLite-Microsoft", connectionString)));
                persistent.ProvisionSchema();
                persistent.ConfigureStore(options =>
                {
                    options.AcceptEnlistedTransactions = true;
                    options.CommandTimeout = lockTimeout;
                    options.MaxTransientRetries = 0;

                    // Read only by the store that UseAmbientTransactions selects.
                    options.OpenConnection = true;
                });

                if (ambientTransactions)
                {
                    persistent.UseAmbientTransactions();
                }
            });
        });

        container = services.BuildServiceProvider();
        scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
    }

    /// <summary>A connection provider that says when the store next asks for a connection of its own.</summary>
    private sealed class WatchedDbProvider(IDbProvider inner) : IDbProvider
    {
        private TaskCompletionSource? next;

        public string ConnectionString => inner.ConnectionString;

        public DbMetadata Metadata => inner.Metadata;

        public Task NextConnection()
        {
            TaskCompletionSource source = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref next, source);
            return source.Task;
        }

        public DbCommand CreateCommand() => inner.CreateCommand();

        public DbConnection CreateConnection()
        {
            Volatile.Read(ref next)?.TrySetResult();
            return inner.CreateConnection();
        }

        public void Shutdown() => inner.Shutdown();
    }

    /// <summary>
    /// The SQLite delegate, which can stop in the middle of storing one job and says when a connection gets its
    /// next command.
    /// </summary>
    private sealed class PausingSqliteDelegate : SQLiteDelegate
    {
        private readonly TaskCompletionSource commandPrepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile DbConnection? watched;

        public JobKey? PauseAt { get; set; }

        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task NextCommandOn(DbConnection connection)
        {
            watched = connection;
            return commandPrepared.Task;
        }

        public override DbCommand PrepareCommand(ConnectionAndTransactionHolder cth, string commandText)
        {
            if (ReferenceEquals(cth.Connection, watched))
            {
                commandPrepared.TrySetResult();
            }

            return base.PrepareCommand(cth, commandText);
        }

        public override async ValueTask<int> InsertJobDetail(
            ConnectionAndTransactionHolder conn,
            IJobDetail job,
            CancellationToken cancellationToken = default)
        {
            int rows = await base.InsertJobDetail(conn, job, cancellationToken);
            if (job.Key.Equals(PauseAt))
            {
                Paused.TrySetResult();
                await Resume.Task;
            }

            return rows;
        }
    }
}
