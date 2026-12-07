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
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A node that shuts down without waiting for its jobs still records the firing it was running as complete,
/// when that firing ends while the shutdown is under way (#3746).
/// </summary>
/// <remarks>
/// <para>
/// The completion a firing owes the store is what deletes its fired-trigger row and unblocks the trigger its
/// <see cref="DisallowConcurrentExecutionAttribute" /> job was holding. Issued after the shutdown has closed
/// the store, it is refused with "JobStore is shutdown", and the firing is left <c>EXECUTING</c> with its
/// trigger <c>BLOCKED</c>: until a peer times the node out in a cluster, and until the node next starts
/// outside one.
/// </para>
/// <para>
/// The single-node SQLite form of <c>main</c>'s <c>UnwaitedShutdownClusteredPostgresTest</c>, which also
/// has a survivor finish the schedule. What it asserts of the leaver's own bookkeeping is asserted here; the
/// survivor's part needs a cluster, which a SQLite store is not configured as.
/// </para>
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class UnwaitedShutdownSqliteTest
{
    private const string SchedulerName = "unwaited-shutdown-sqlite";
    private const string Group = "unwaitedShutdown";

    private static SemaphoreSlim jobParked = new SemaphoreSlim(0);
    private static SemaphoreSlim jobMayFinish = new SemaphoreSlim(0);
    private static SemaphoreSlim jobFinished = new SemaphoreSlim(0);

    private string databaseFile;
    private string connectionString;
    private IScheduler scheduler;

    [SetUp]
    public async Task BuildScheduler()
    {
        jobParked = new SemaphoreSlim(0);
        jobMayFinish = new SemaphoreSlim(0);
        jobFinished = new SemaphoreSlim(0);

        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-unwaited-shutdown-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();

        SchedulerBuilder config = SchedulerBuilder.Create("node", SchedulerName);
        config.UsePersistentStore(store =>
        {
            store.UseMicrosoftSQLite(connectionString);
            store.UseSystemTextJsonSerializer();
        });

        scheduler = await config.BuildScheduler();
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        jobMayFinish.Release();
        await scheduler.Shutdown(waitForJobsToComplete: false);

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    [Test]
    public async Task ANodeLeavingWithoutWaitingForItsJobsStillCompletesTheFiringItWasRunning()
    {
        TriggerKey triggerKey = new TriggerKey("unwaitedShutdownTrigger", Group);
        IJobDetail job = JobBuilder.Create<ParkingJob>()
            .WithIdentity("unwaitedShutdownJob", Group)
            .StoreDurably()
            .Build();

        // An hour apart, so the firing under test is the only one and the trigger's state is its alone.
        await scheduler.ScheduleJob(job, TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(job)
            .StartNow()
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .Build());

        await scheduler.Start();

        (await jobParked.WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().BeTrue("the firing has to be inside Execute before its node leaves");
        (await TriggerState(triggerKey)).Should().Be("BLOCKED",
            "the premise: the executing firing of a job that disallows concurrent execution holds its trigger");

        // The firing ends of its own accord half a second after the node is told to come down, which is the
        // ordinary shape of this: an execution in flight when the shutdown was asked for, finishing while it
        // is still under way. Comfortably longer than a shutdown that does not wait takes to close the store,
        // and comfortably shorter than the window it gives an execution to report itself.
        Task release = Task.Run(async () =>
        {
            await Task.Delay(500);
            jobMayFinish.Release();
        });

        Stopwatch stopwatch = Stopwatch.StartNew();
        await scheduler.Shutdown(waitForJobsToComplete: false);
        stopwatch.Stop();
        TestContext.Out.WriteLine($"Shutdown(waitForJobsToComplete: false) returned after {stopwatch.ElapsedMilliseconds} ms.");

        await release;
        (await jobFinished.WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().BeTrue("the interrupted execution still runs to the end on the leaver's own thread");

        // The completion is issued the instant the job body returns, so ten seconds is a round trip's worth of
        // slack.
        int firedRows = await CountFiredTriggerRows();
        for (int i = 0; i < 100 && firedRows > 0; i++)
        {
            await Task.Delay(100);
            firedRows = await CountFiredTriggerRows();
        }

        firedRows.Should().Be(0,
            "a firing that ran to completion has to be recorded as complete by the node that ran it, whether or "
            + "not that node waited for it, or its fired-trigger row stays until somebody recovers it");

        (await TriggerState(triggerKey)).Should().Be("WAITING",
            "the execution that was holding the trigger has finished, so nothing is holding it any more — a "
            + "trigger left BLOCKED by a departed node is a schedule that stops dead");
    }

    private async Task<int> CountFiredTriggerRows()
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM QRTZ_FIRED_TRIGGERS WHERE SCHED_NAME = @schedulerName";
        command.Parameters.AddWithValue("@schedulerName", SchedulerName);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    /// <summary>
    /// The trigger's stored state, read from the row rather than through <c>GetTriggerState</c>, which maps
    /// several stored states onto one answer and so cannot tell BLOCKED from WAITING.
    /// </summary>
    private async Task<string> TriggerState(TriggerKey triggerKey)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE SCHED_NAME = @schedulerName "
            + "AND TRIGGER_NAME = @triggerName AND TRIGGER_GROUP = @triggerGroup";
        command.Parameters.AddWithValue("@schedulerName", SchedulerName);
        command.Parameters.AddWithValue("@triggerName", triggerKey.Name);
        command.Parameters.AddWithValue("@triggerGroup", triggerKey.Group);
        return (string) await command.ExecuteScalarAsync();
    }

    private void InstallSchemaFromFreshInstallScript()
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql"));
        command.ExecuteNonQuery();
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

        throw new FileNotFoundException($"Could not locate '{relativePath}' from '{AppContext.BaseDirectory}'.");
    }

    /// <summary>
    /// Parks until the test lets it go, so that the shutdown under test always lands mid-execution.
    /// </summary>
    /// <remarks>
    /// <see cref="DisallowConcurrentExecutionAttribute" /> is what makes the interrupted firing hold the
    /// trigger: the store blocks the job's triggers for as long as an execution is inside, and the
    /// completion is the only thing that unblocks them.
    /// </remarks>
    [DisallowConcurrentExecution]
    public sealed class ParkingJob : IJob
    {
        public async Task Execute(IJobExecutionContext context)
        {
            jobParked.Release();

            // Deliberately not the job's own token: the node shutting down mid-run is what is under test, and
            // a firing that turned into a cancellation here would be a different case.
            await jobMayFinish.WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None).ConfigureAwait(false);
            jobFinished.Release();
        }
    }
}
