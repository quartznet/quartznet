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

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A commit that fails because another process, such as a virus scanner, holds SQLite's rollback journal open:
/// Windows does not delete an open file, and SQLite ends a transaction by deleting its journal. SQLite waits a
/// second or so for the file, then rolls the transaction back and reports a disk I/O error.
/// </summary>
/// <remarks>
/// Windows only, because elsewhere an open file can be deleted.
/// </remarks>
[NonParallelizable]
[Platform("Win")]
public sealed class JournalHeldDuringCommitSqliteTest
{
    /// <summary>Log event <c>AdoJobStoreLog.TransientFailureInLocalTransactionLock</c>, the warning before a retry.</summary>
    private const int RetriedAfterTransientFailure = 3038;

    private SqliteTestDatabase database = null!;
    private RecordingLoggerProvider logs = null!;
    private ServiceProvider node = null!;

    [SetUp]
    public void BuildNode()
    {
        database = new SqliteTestDatabase("journal-held");
        logs = new RecordingLoggerProvider();
        JournalHoldingDelegate.HoldNext = null;

        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddQuartz(q => q.UsePersistentStore(persistent =>
        {
            // Before UseSqlite, which registers the delegate it names only where none is registered.
            persistent.UseDriverDelegate<JournalHoldingDelegate>();
            persistent.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
            persistent.ProvisionSchema();
            persistent.ConfigureStore(options =>
            {
                options.TransientRetryInterval = TimeSpan.Zero;

                // Asked about a failed commit before anything else is done about it, so this is where the other
                // process lets go. The built-in classification still decides.
                options.IsTransient = _ =>
                {
                    JournalHoldingDelegate.LetGo();
                    return false;
                };
            });
        }));

        node = services.BuildServiceProvider();
    }

    [TearDown]
    public async Task DisposeNode()
    {
        JournalHoldingDelegate.LetGo();
        await node.DisposeAsync();
        logs.Dispose();
        database.Dispose();
    }

    /// <summary>
    /// The operation is run again once and succeeds, and the log says why: one warning that carries the disk I/O
    /// error, and no error about a rollback or a close that failed because SQLite had already rolled back. The job
    /// is stored without replacing, so a first attempt that had been saved would make the second one fail.
    /// </summary>
    [Test]
    public async Task TheOperationIsRunAgainAndTheLogNamesTheCause()
    {
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IJobDetail job = JobBuilder.Create<NeverExecutedJob>().WithIdentity("nightly").StoreDurably().Build();
        JournalHoldingDelegate.HoldNext = database.DatabaseFile + "-journal";

        await scheduler.AddJob(job);

        JournalHoldingDelegate.HoldNext.Should().BeNull("the premise: the job was written while its journal was held");
        (await scheduler.GetJobDetail(job.Key)).Should().NotBeNull();
        LogEntry logged = logs.Entries.Where(x => x.Level >= LogLevel.Warning).Should().ContainSingle().Subject;
        logged.EventId.Id.Should().Be(RetriedAfterTransientFailure);
        logged.Exception!.GetBaseException().Should().BeOfType<SqliteException>()
            .Which.SqliteErrorCode.Should().Be(10, "SQLITE_IOERR is what the commit failed with");
    }

    /// <summary>
    /// The shipped delegate, which opens the transaction's journal once it has written a job, and keeps it open
    /// as the store commits.
    /// </summary>
    public sealed class JournalHoldingDelegate : SQLiteDelegate
    {
        private static FileStream? held;

        /// <summary>The journal to open after the next job is written, or <see langword="null" />.</summary>
        public static string? HoldNext { get; set; }

        public static void LetGo()
        {
            held?.Dispose();
            held = null;
        }

        public override async ValueTask<int> InsertJobDetail(ConnectionAndTransactionHolder conn, IJobDetail job, CancellationToken cancellationToken = default)
        {
            int inserted = await base.InsertJobDetail(conn, job, cancellationToken);
            if (HoldNext is not null)
            {
                // Shared for reading and writing and not for deleting, which is how most programs open a file.
                held = new FileStream(HoldNext, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                HoldNext = null;
            }

            return inserted;
        }
    }

    /// <summary>Never executed: the test drives the store through a scheduler it does not start.</summary>
    public sealed class NeverExecutedJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) => default;
    }
}
