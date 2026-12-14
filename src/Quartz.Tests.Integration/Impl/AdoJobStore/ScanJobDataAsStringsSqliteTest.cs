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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;

using Quartz.Impl.Matchers;
using Quartz.Job;
using Quartz.Logging;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A scan job's data under <c>UseProperties</c>: the store writes a map that names a scan listener typed
/// even with the setting on, so it reads one back typed too (#4582, #4597 on 4.x).
/// </summary>
/// <remarks>
/// <c>FileScanJob</c> reads a long, <c>DirectoryScanJob</c> a bool and a long, and <c>DirectoryScanJob</c>
/// stores the files it saw as a <c>Dictionary&lt;string, string&gt;</c> after its first run. Read as
/// strings, that map is a mismatch no process made: a warning that blames the setting, and after the first
/// run a job that cannot be loaded. Non-parallelizable because the process-wide <see cref="LogProvider" /> is
/// handed a recorder.
/// </remarks>
[TestFixture(false)]
[TestFixture(true)]
[NonParallelizable]
[Category("db-sqlite")]
public sealed class ScanJobDataAsStringsSqliteTest
{
    /// <summary>The start of the warning a converted entry gets; 3.x's counterpart of event 3065.</summary>
    private const string JobDataReadAsStrings = "A job data map read as strings";

    /// <summary>The key <c>DirectoryScanJob</c> reads its sub-directory option from; internal to Quartz.Jobs.</summary>
    private const string IncludeSubDirectories = "INCLUDE_SUB_DIRECTORIES";

    /// <summary>The key <c>DirectoryScanJob</c> stores its file list under; internal to Quartz.Jobs.</summary>
    private const string CurrentFileList = "CURRENT_FILE_LIST";

    private readonly bool newtonsoft;
    private string databaseFile;
    private string connectionString;
    private string directory;
    private RecordingLogProvider logs;
    private IScheduler scheduler;

    public ScanJobDataAsStringsSqliteTest(bool newtonsoft)
    {
        this.newtonsoft = newtonsoft;
    }

    [SetUp]
    public void SetUp()
    {
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-scan-job-data-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();

        directory = Path.Combine(Path.GetTempPath(), $"QuartzTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        logs = new RecordingLogProvider();
        LogProvider.SetCurrentLogProvider(logs);
    }

    [TearDown]
    public async Task TearDown()
    {
        if (scheduler != null)
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
            scheduler = null;
        }

        LogProvider.SetCurrentLogProvider(null);

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }

        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task AFileScanJobsDataIsReadBackTyped()
    {
        JobKey jobKey = new JobKey("file-scan", "scan");
        scheduler = await GetScheduler();
        await scheduler.AddJob(JobBuilder.Create<FileScanJob>()
            .WithIdentity(jobKey)
            .StoreDurably()
            .UsingJobData(new JobDataMap
            {
                [FileScanJob.FileName] = Path.Combine(directory, "watched.txt"),
                [FileScanJob.FileScanListenerName] = "inbox",
                [FileScanJob.MinimumUpdateAge] = 2000L,
            })
            .Build(), replace: false);

        IJobDetail job = await scheduler.GetJobDetail(jobKey);

        job.JobDataMap.Should().ContainKey(FileScanJob.MinimumUpdateAge, "a number in the map is not dropped");
        job.JobDataMap[FileScanJob.MinimumUpdateAge].Should().NotBeOfType<string>(
            "the store wrote this map typed, so it reads it typed: the write and the read agree");
        job.JobDataMap.GetLong(FileScanJob.MinimumUpdateAge).Should().Be(2000);
        logs.Entries.Should().NotContain(x => x.Message.StartsWith(JobDataReadAsStrings, StringComparison.Ordinal),
            "one process with one setting wrote and read this map: there is no disagreement to report");
    }

    /// <summary>
    /// The rule is the map's, not the job detail's: a trigger's own map that names a scan listener is
    /// written typed and read typed too.
    /// </summary>
    [Test]
    public async Task ATriggersOwnMapThatNamesAScanListenerIsReadBackTyped()
    {
        JobKey jobKey = new JobKey("holder", "scan");
        scheduler = await GetScheduler();
        await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(), replace: false);

        TriggerKey triggerKey = new TriggerKey("scan-trigger", "scan");
        await scheduler.ScheduleJob(TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .UsingJobData(new JobDataMap
            {
                [FileScanJob.FileScanListenerName] = "inbox",
                [FileScanJob.MinimumUpdateAge] = 2000L,
                ["recursive"] = true,
                ["seen"] = new Dictionary<string, string> { ["a.txt"] = "1" },
            })
            .StartAt(DateTimeOffset.UtcNow.AddHours(1))
            .Build());

        ITrigger trigger = await scheduler.GetTrigger(triggerKey);

        trigger.JobDataMap[FileScanJob.MinimumUpdateAge].Should().NotBeOfType<string>();
        trigger.JobDataMap.GetLong(FileScanJob.MinimumUpdateAge).Should().Be(2000);
        trigger.JobDataMap["recursive"].Should().Be(true);
        trigger.JobDataMap["seen"].Should().BeOfType<Dictionary<string, string>>().Which.Should().ContainKey("a.txt");
        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal);
        logs.Entries.Should().NotContain(x => x.Message.StartsWith(JobDataReadAsStrings, StringComparison.Ordinal));
    }

    [Test]
    public async Task ADirectoryScanJobRunsAgainAfterStoringItsFileList()
    {
        string path = Path.Combine(directory, "report.csv");
        File.WriteAllText(path, "content");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));

        RecordingListener listener = new RecordingListener();
        RunRecorder runs = new RunRecorder();
        JobKey jobKey = new JobKey("directory-scan", "scan");
        scheduler = await GetScheduler();
        scheduler.Context["inbox"] = listener;
        scheduler.ListenerManager.AddJobListener(runs, KeyMatcher<JobKey>.KeyEquals(jobKey));

        // What 4.x's UsingDirectoryScanOptions stores; 3.x has no options type, so the keys are written here.
        await scheduler.AddJob(JobBuilder.Create<DirectoryScanJob>()
            .WithIdentity(jobKey)
            .StoreDurably()
            .UsingJobData(new JobDataMap
            {
                [DirectoryScanJob.DirectoryName] = directory,
                [DirectoryScanJob.DirectoryScanListenerName] = "inbox",
                [DirectoryScanJob.MinimumUpdateAge] = 1L,
                [IncludeSubDirectories] = false,
            })
            .Build(), replace: false);
        await scheduler.Start();

        await scheduler.TriggerJob(jobKey);
        Run first = await runs.Next(TimeSpan.FromSeconds(30));
        first.Ran.Should().BeTrue("the premise: the first run loads the job");
        first.Exception.Should().BeNull();
        listener.Calls.Should().Be(1, "the premise: the first run saw the file");

        // The job disallows concurrent execution, so the second run starts once the first has stored its
        // data, and loads the map with the file list in it.
        await scheduler.TriggerJob(jobKey);
        Run second = await runs.Next(TimeSpan.FromSeconds(30));
        second.Ran.Should().BeTrue("the job loads with the file list in its map, where it was stored ERROR");
        second.Exception.Should().BeNull("the job is handed its own map, where it was handed the file list as its map");
        listener.Calls.Should().Be(1, "the second run read the list the first stored, so the file is not new to it");

        IJobDetail stored = await scheduler.GetJobDetail(jobKey);
        stored.JobDataMap[CurrentFileList].Should().BeOfType<Dictionary<string, string>>(
                "the file list the run stored is read back as what it is")
            .Which.Should().ContainKey(path);

        foreach (TriggerKey triggerKey in (await scheduler.GetTriggersOfJob(jobKey)).Select(x => x.Key))
        {
            (await scheduler.GetTriggerState(triggerKey)).Should().NotBe(TriggerState.Error);
        }

        logs.Entries.Should().NotContain(x => x.Message.StartsWith(JobDataReadAsStrings, StringComparison.Ordinal));
        logs.Entries.Should().NotContain(x => x.Level >= LogLevel.Error, "nothing failed to load");

        stored.JobDataMap[IncludeSubDirectories].Should().Be(false, "the bool reads back as one");
    }

    private async Task<IScheduler> GetScheduler()
    {
        SchedulerBuilder config = SchedulerBuilder.Create("one", $"scan-job-data-{Guid.NewGuid():N}");
        config.UsePersistentStore(store =>
        {
            store.UseMicrosoftSQLite(connectionString);
            store.UseProperties = true;
            if (newtonsoft)
            {
                store.UseNewtonsoftJsonSerializer();
            }
            else
            {
                store.UseSystemTextJsonSerializer();
            }
        });

        return await config.BuildScheduler();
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

        throw new FileNotFoundException($"Could not find '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    private sealed class RecordingListener : IDirectoryScanListener
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public void FilesDeleted(IReadOnlyCollection<FileInfo> deletedFiles)
        {
        }

        public void FilesUpdatedOrAdded(IReadOnlyCollection<FileInfo> updatedFiles)
        {
            Interlocked.Increment(ref calls);
        }
    }

    private readonly struct Run
    {
        public Run(bool ran, JobExecutionException exception)
        {
            Ran = ran;
            Exception = exception;
        }

        public bool Ran { get; }

        public JobExecutionException Exception { get; }
    }

    /// <summary>
    /// Hands each run of the job to the test in turn, with the exception it ended with.
    /// </summary>
    private sealed class RunRecorder : IJobListener
    {
        private readonly Queue<JobExecutionException> outcomes = new Queue<JobExecutionException>();
        private readonly SemaphoreSlim completed = new SemaphoreSlim(0);

        public string Name => "run-recorder";

        public async Task<Run> Next(TimeSpan timeout)
        {
            if (!await completed.WaitAsync(timeout))
            {
                return new Run(ran: false, exception: null);
            }

            lock (outcomes)
            {
                return new Run(ran: true, outcomes.Dequeue());
            }
        }

        public Task JobToBeExecuted(IJobExecutionContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task JobExecutionVetoed(IJobExecutionContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task JobWasExecuted(IJobExecutionContext context, JobExecutionException jobException, CancellationToken cancellationToken = default)
        {
            lock (outcomes)
            {
                outcomes.Enqueue(jobException);
            }

            completed.Release();
            return Task.CompletedTask;
        }
    }
}
