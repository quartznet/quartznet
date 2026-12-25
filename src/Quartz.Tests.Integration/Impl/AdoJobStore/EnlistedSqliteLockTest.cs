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
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Job;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A scheduler call in a transaction the application enlisted, on a SQLite file, while another operation of the
/// store is under way. The store lets its own operations at the database one at a time, through a gate in process,
/// and SQLite lets one transaction write at a time: a call that waited for the gate with its transaction open
/// waited for an operation that was itself waiting for that transaction, until the driver gave up on one of them.
/// </summary>
/// <remarks>
/// The driver blocks its thread while it waits for SQLite's lock, so the operation that has to wait runs on a
/// thread of its own. Nothing is retried: a retry would let an operation that timed out once pass for one that
/// waited its turn. Non-parallelizable because the store and its delegate are reached through statics.
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class EnlistedSqliteLockTest
{
    private const string Group = "orders";

    /// <summary>How long the driver waits for SQLite's lock before it fails with "database is locked".</summary>
    private static readonly TimeSpan lockTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private static readonly JobKey enlisted = new JobKey("enlisted", Group);
    private static readonly JobKey other = new JobKey("other", Group);

    private string databaseFile;
    private string connectionString;
    private IScheduler scheduler;

    [SetUp]
    public void CreateDatabase()
    {
        Hooks.Reset();
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-enlisted-lock-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile};Pooling=False;Default Timeout={(int) lockTimeout.TotalSeconds}";

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql"));
                command.ExecuteNonQuery();
            }
        }
    }

    [TearDown]
    public async Task DeleteDatabase()
    {
        Hooks.Resume.TrySetResult(true);
        if (scheduler != null)
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
            scheduler = null;
        }

        try
        {
            File.Delete(databaseFile);
        }
        catch (IOException)
        {
            // Scratch space in the temporary directory, which a test that failed can still have open.
        }
    }

    /// <summary>
    /// The application's transaction has SQLite's write lock, and another operation has the store's gate and waits
    /// for that lock. The application's call completes in the transaction it was made in, and the other operation
    /// follows once the application commits.
    /// </summary>
    [Test]
    public async Task ACallInTheApplicationsTransactionDoesNotWaitForAnOperationThatWaitsForThatTransaction(
        [Values] bool writes,
        [Values] bool containerManaged)
    {
        await Build(containerManaged);

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using (SqliteTransaction transaction = connection.BeginTransaction())
            {
                // An operation of the store asks for its connection once it has the gate.
                Task gateTaken = Hooks.NextConnection();
                Task otherOperation = Task.Run(() => scheduler.AddJob(Job(other), replace: false));
                await Completes(gateTaken);

                using (scheduler.EnlistTransaction(transaction))
                {
                    if (writes)
                    {
                        await scheduler.AddJob(Job(enlisted), replace: false);
                    }
                    else
                    {
                        (await scheduler.CheckExists(enlisted)).Should().BeFalse();
                    }

                    otherOperation.IsCompleted.Should().BeFalse(
                        "it waits for the write lock the application's transaction still has, so the call that has returned did not wait for it");
                    transaction.Commit();
                }

                await Completes(otherOperation);
            }
        }

        (await scheduler.CheckExists(other)).Should().BeTrue("the other operation waited its turn and did not fail");
        (await scheduler.CheckExists(enlisted)).Should().Be(writes);
    }

    /// <summary>
    /// A deferred transaction has no lock until a statement takes one. The application's write asks for the write
    /// lock before it reads anything, so it waits for the operation that has the lock: had it read first, its
    /// transaction would keep that operation from committing, and neither could go on.
    /// </summary>
    [Test]
    public async Task AWriteInADeferredTransactionWaitsForTheOperationThatHasTheWriteLock()
    {
        await Build(containerManaged: false);
        Task otherOperation = await StartAnOperationThatKeepsTheWriteLock();

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
            {
                Task reachedDatabase = Hooks.NextCommandOn(connection);
                Task write = Task.Run(async () =>
                {
                    using (scheduler.EnlistTransaction(transaction))
                    {
                        await scheduler.AddJob(Job(enlisted), replace: false);
                    }
                });
                await Completes(reachedDatabase);

                // Time for a call that read first to have read, and so to hold what the other operation's commit waits for.
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                write.IsCompleted.Should().BeFalse("the other operation still has the write lock");

                Hooks.Resume.SetResult(true);
                await Completes(otherOperation);
                await Completes(write);
                transaction.Commit();
            }
        }

        (await scheduler.CheckExists(other)).Should().BeTrue();
        (await scheduler.CheckExists(enlisted)).Should().BeTrue();
    }

    /// <summary>
    /// A read takes no lock of the store's in the application's transaction, so a transaction that only reads is
    /// never made one that writes, and does not wait for one that does.
    /// </summary>
    [Test]
    public async Task AReadInADeferredTransactionDoesNotWaitForTheOperationThatHasTheWriteLock()
    {
        await Build(containerManaged: false);
        Task otherOperation = await StartAnOperationThatKeepsTheWriteLock();

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
            {
                using (scheduler.EnlistTransaction(transaction))
                {
                    Task<bool> read = Task.Run(() => scheduler.CheckExists(other));
                    await Completes(read);
                    (await read).Should().BeFalse("the operation that stores the job has not committed");
                }

                transaction.Commit();
            }
        }

        Hooks.Resume.SetResult(true);
        await Completes(otherOperation);
        (await scheduler.CheckExists(other)).Should().BeTrue();
    }

    /// <summary>
    /// One connection carries one transaction and serves one call at a time, so a second call is refused, as it is
    /// on every other database.
    /// </summary>
    [Test]
    public async Task ACallWhileAnotherRunsInTheSameEnlistmentIsRefused()
    {
        await Build(containerManaged: false);

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using (SqliteTransaction transaction = connection.BeginTransaction())
            {
                using (scheduler.EnlistTransaction(transaction))
                {
                    Task first = await StartAnOperationThatKeepsTheWriteLock();

                    Func<Task> second = () => Completes(Task.Run(() => scheduler.AddJob(Job(enlisted), replace: false)));
                    await second.Should().ThrowAsync<JobPersistenceException>().WithMessage("*is already serving another job store operation*");

                    Hooks.Resume.SetResult(true);
                    await Completes(first);
                    transaction.Commit();
                }
            }
        }

        (await scheduler.CheckExists(other)).Should().BeTrue("the refusal left the first call and its transaction alone");
        (await scheduler.CheckExists(enlisted)).Should().BeFalse();
    }

    /// <summary>
    /// The scheduler looks for triggers as a call that wrote returns, which is before the application commits. The
    /// store tells it to look again as the enlistment ends, after the commit.
    /// </summary>
    [Test]
    public async Task TheSchedulerIsToldOfAWriteAsTheEnlistmentEndsAndNeverOfARead([Values] bool containerManaged)
    {
        await Build(containerManaged);

        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using (SqliteTransaction transaction = connection.BeginTransaction())
            {
                using (scheduler.EnlistTransaction(transaction))
                {
                    await scheduler.CheckExists(enlisted);
                }

                Hooks.Signals.Should().Be(0, "a read changes no schedule");

                using (scheduler.EnlistTransaction(transaction))
                {
                    await scheduler.ScheduleJob(
                        Job(enlisted),
                        TriggerBuilder.Create().WithIdentity("enlisted", Group).StartAt(DateTimeOffset.UtcNow.AddHours(1)).Build());
                    transaction.Commit();
                    Hooks.Signals.Should().Be(0, "the enlistment has not ended");
                }

                Hooks.Signals.Should().Be(1);
            }
        }
    }

    /// <summary>
    /// Starts storing a job and stops halfway: the operation has the store's gate and SQLite's write lock until
    /// <see cref="Hooks.Resume" /> is set.
    /// </summary>
    private async Task<Task> StartAnOperationThatKeepsTheWriteLock()
    {
        Hooks.PauseAt = other;
        Task operation = Task.Run(() => scheduler.AddJob(Job(other), replace: false));
        await Completes(Hooks.Paused.Task);
        return operation;
    }

    /// <summary>Awaits a task that a regression could leave waiting. Task.WaitAsync is not on net472.</summary>
    private static async Task Completes(Task task)
    {
        Task first = await Task.WhenAny(task, Task.Delay(patience));
        first.Should().BeSameAs(task, "it completes within {0}", patience);
        await task;
    }

    private static IJobDetail Job(JobKey key) => JobBuilder.Create<NoOpJob>().WithIdentity(key).StoreDurably().Build();

    private async Task Build(bool containerManaged)
    {
        SchedulerBuilder config = SchedulerBuilder.Create("node-a", "orders");
        if (containerManaged)
        {
            config.UsePersistentStore<WatchedStoreCMT>(UseSqlite);
            config.SetProperty("quartz.jobStore.openConnection", "true");
        }
        else
        {
            config.UsePersistentStore<WatchedStoreTX>(UseSqlite);
        }

        config.SetProperty("quartz.jobStore.driverDelegateType", typeof(PausingSqliteDelegate).AssemblyQualifiedName);
        config.SetProperty("quartz.jobStore.acceptEnlistedTransactions", "true");
        config.SetProperty("quartz.jobStore.commandTimeout", lockTimeout.TotalMilliseconds.ToString("F0"));
        config.SetProperty("quartz.jobStore.maxTransientRetries", "0");

        scheduler = await config.BuildScheduler();
    }

    private void UseSqlite(SchedulerBuilder.PersistentStoreOptions store)
    {
        store.UseMicrosoftSQLite(connectionString);
        store.UseSystemTextJsonSerializer();
    }

    private static string ResolveRepositoryFile(params string[] pathSegments)
    {
        string relativePath = Path.Combine(pathSegments);
        DirectoryInfo current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current != null)
        {
            string candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"Could not find '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>What the test and the store it configured by type name tell each other.</summary>
    private static class Hooks
    {
        private static TaskCompletionSource<bool> connectionAsked;
        private static TaskCompletionSource<bool> commandPrepared;
        private static volatile DbConnection watched;
        private static int signals;

        /// <summary>How many times the store has told the scheduler to look for triggers again.</summary>
        public static int Signals => Volatile.Read(ref signals);

        public static JobKey PauseAt { get; set; }

        public static TaskCompletionSource<bool> Paused { get; private set; }

        public static TaskCompletionSource<bool> Resume { get; private set; }

        public static void Reset()
        {
            connectionAsked = NewSource();
            commandPrepared = NewSource();
            watched = null;
            Volatile.Write(ref signals, 0);
            PauseAt = null;
            Paused = NewSource();
            Resume = NewSource();
        }

        public static Task NextConnection()
        {
            TaskCompletionSource<bool> source = NewSource();
            Volatile.Write(ref connectionAsked, source);
            return source.Task;
        }

        public static void Signalled() => Interlocked.Increment(ref signals);

        public static void ConnectionAsked() => Volatile.Read(ref connectionAsked).TrySetResult(true);

        public static Task NextCommandOn(DbConnection connection)
        {
            watched = connection;
            return commandPrepared.Task;
        }

        public static void CommandPrepared(DbConnection connection)
        {
            if (ReferenceEquals(connection, watched))
            {
                commandPrepared.TrySetResult(true);
            }
        }

        private static TaskCompletionSource<bool> NewSource() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The default store, which says when it asks for a connection and when it signals.</summary>
    public sealed class WatchedStoreTX : JobStoreTX
    {
        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            Hooks.ConnectionAsked();
            return base.GetNonManagedTXConnection();
        }

        protected internal override void SignalSchedulingChangeImmediately(DateTimeOffset? candidateNewNextFireTime)
        {
            Hooks.Signalled();
            base.SignalSchedulingChangeImmediately(candidateNewNextFireTime);
        }
    }

    /// <summary>The store for container-managed transactions, which says the same.</summary>
    public sealed class WatchedStoreCMT : JobStoreCMT
    {
        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            Hooks.ConnectionAsked();
            return base.GetNonManagedTXConnection();
        }

        protected internal override void SignalSchedulingChangeImmediately(DateTimeOffset? candidateNewNextFireTime)
        {
            Hooks.Signalled();
            base.SignalSchedulingChangeImmediately(candidateNewNextFireTime);
        }
    }

    /// <summary>
    /// The SQLite delegate, which can stop in the middle of storing one job and says when a connection gets its
    /// next command.
    /// </summary>
    public sealed class PausingSqliteDelegate : SQLiteDelegate
    {
        public override DbCommand PrepareCommand(ConnectionAndTransactionHolder cth, string commandText)
        {
            Hooks.CommandPrepared(cth.Connection);
            return base.PrepareCommand(cth, commandText);
        }

        public override async Task<int> InsertJobDetail(
            ConnectionAndTransactionHolder conn,
            IJobDetail job,
            CancellationToken cancellationToken = default)
        {
            int rows = await base.InsertJobDetail(conn, job, cancellationToken);
            if (job.Key.Equals(Hooks.PauseAt))
            {
                Hooks.Paused.TrySetResult(true);
                await Hooks.Resume.Task;
            }

            return rows;
        }
    }
}
