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
using System.Data.SQLite;
using System.IO;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Logging;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A commit that fails because another process, such as a virus scanner, holds SQLite's rollback journal open:
/// Windows does not delete an open file, and SQLite ends a transaction by deleting its journal. SQLite waits a
/// second or so for the file, then rolls the transaction back and reports a disk I/O error.
/// </summary>
/// <remarks>
/// Windows only, because elsewhere an open file can be deleted. Non-parallelizable because the process-wide
/// <see cref="LogProvider" /> is handed a recorder.
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
[Platform("Win")]
public sealed class JournalHeldDuringCommitSqliteTest
{
    private RecordingLogProvider logs;
    private string databaseFile;
    private JournalHoldingJobStore store;

    [SetUp]
    public void RecordTheLog()
    {
        logs = new RecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-journal-held-{Guid.NewGuid():N}.db");
    }

    [TearDown]
    public async Task ShutDownStore()
    {
        if (store != null)
        {
            await store.Shutdown();
        }

        LogProvider.SetCurrentLogProvider(null);

        // Microsoft.Data.Sqlite before 10.0 cannot close the connection whose commit failed, so its handle on the
        // file goes only when the connection is collected.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        File.Delete(databaseFile);
    }

    /// <summary>
    /// The operation is run again once and succeeds, and the log says why: one warning that carries the disk I/O
    /// error, and no error about a rollback or a close that failed because SQLite had already rolled back. The job
    /// is stored without replacing, so a first attempt that had been saved would make the second one fail.
    /// </summary>
    [TestCase("SQLite-Microsoft")]
    [TestCase("SQLite")]
    public async Task TheOperationIsRunAgainAndTheLogNamesTheCause(string provider)
    {
        await BuildStore(provider);
        IJobDetail job = JobBuilder.Create<NeverExecutedJob>().WithIdentity("nightly").StoreDurably().Build();
        store.HoldTheJournalDuringTheNextCommit = true;

        await store.StoreJob(job, replaceExisting: false);

        store.HoldTheJournalDuringTheNextCommit.Should().BeFalse("the premise: a commit ran while the journal was held");
        (await store.CheckExists(job.Key)).Should().BeTrue();
        LogEntry logged = logs.Entries.Should().ContainSingle().Subject;
        logged.Level.Should().Be(LogLevel.Warn);
        logged.Message.Should().StartWith("Transient exception on attempt 1 of 4");
        logged.Exception.Message.Should().Contain("disk I/O error");
    }

    private async Task BuildStore(string provider)
    {
        string connectionString = $"Data Source={databaseFile};Pooling=False";
        using (SqliteConnection connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql"));
            command.ExecuteNonQuery();
        }

        string dataSource = $"journal-held-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider(provider, connectionString));

        SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
        serializer.Initialize();

        store = new JournalHoldingJobStore
        {
            JournalFile = databaseFile + "-journal",
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = nameof(JournalHeldDuringCommitSqliteTest),
            InstanceId = "node-a",
            DriverDelegateType = typeof(SQLiteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
            TransientRetryInterval = TimeSpan.FromMilliseconds(100),
        };

        // Initialized but not started, so the only commits are the test's own.
        await store.Initialize(new SimpleTypeLoadHelper(), A.Fake<ISchedulerSignaler>());
        logs.Clear();
    }

    private static string ResolveRepositoryFile(params string[] pathSegments)
    {
        string relativePath = Path.Combine(pathSegments);
        for (DirectoryInfo current = new DirectoryInfo(AppContext.BaseDirectory); current != null; current = current.Parent)
        {
            string candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Could not find '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>The shipped store, which can have one commit run while its journal is open elsewhere.</summary>
    private sealed class JournalHoldingJobStore : JobStoreTX
    {
        public string JournalFile { get; set; }

        public bool HoldTheJournalDuringTheNextCommit { get; set; }

        protected override void CommitConnection(ConnectionAndTransactionHolder cth, bool openNewTransaction)
        {
            if (!HoldTheJournalDuringTheNextCommit)
            {
                base.CommitConnection(cth, openNewTransaction);
                return;
            }

            HoldTheJournalDuringTheNextCommit = false;

            // Shared for reading and writing and not for deleting, which is how most programs open a file.
            using FileStream held = new FileStream(JournalFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            base.CommitConnection(cth, openNewTransaction);
        }
    }

    /// <summary>Never executed: the test drives the store, not a scheduler.</summary>
    public sealed class NeverExecutedJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
