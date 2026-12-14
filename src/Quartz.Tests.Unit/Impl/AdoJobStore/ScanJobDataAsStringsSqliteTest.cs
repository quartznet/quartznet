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

using Quartz.Jobs;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A scan job's data under <c>StoreJobDataAsStrings</c>: the store writes a map that names a scan
/// listener typed even with the setting on, so it reads one back typed too (#4582).
/// </summary>
/// <remarks>
/// <c>FileScanOptions</c> stores a long, <c>DirectoryScanOptions</c> a bool and a long, and
/// <c>DirectoryScanJob</c> stores the files it saw as a <c>Dictionary&lt;string, string&gt;</c> after its
/// first run. Read as strings, that map is a mismatch no process made: a warning that blames the
/// setting, and after the first run a job that cannot be loaded.
/// </remarks>
[TestFixture(false)]
[TestFixture(true)]
public sealed class ScanJobDataAsStringsSqliteTest
{
    private const int JobDataReadAsStrings = 3065;

    private readonly bool newtonsoft;
    private SqliteTestDatabase database = null!;
    private ServiceProvider? container;
    private string directory = null!;
    private RecordingLoggerProvider logs = null!;

    public ScanJobDataAsStringsSqliteTest(bool newtonsoft)
    {
        this.newtonsoft = newtonsoft;
    }

    [SetUp]
    public void SetUp()
    {
        database = new SqliteTestDatabase("scan-job-data");
        directory = Path.Combine(Path.GetTempPath(), $"QuartzTest_{Guid.NewGuid()}");
        Directory.CreateDirectory(directory);
        logs = new RecordingLoggerProvider();
    }

    [TearDown]
    public async Task TearDown()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
            container = null;
        }

        logs.Dispose();
        database.Dispose();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task AFileScanJobsDataIsReadBackTyped()
    {
        JobKey jobKey = new("file-scan", "scan");
        IScheduler scheduler = await GetScheduler(q => q.AddJob<FileScanJob>(job => job
            .WithIdentity(jobKey)
            .StoreDurably()
            .UsingFileScanOptions(new FileScanOptions
            {
                FileName = Path.Combine(directory, "watched.txt"),
                ScanListenerName = "inbox",
                MinimumUpdateAge = TimeSpan.FromSeconds(2),
            })));

        IJobDetail job = (await scheduler.GetJobDetail(jobKey))!;

        job.JobDataMap[FileScanJob.MinimumUpdateAge].Should().NotBeOfType<string>(
            "the store wrote this map typed, so it reads it typed: the write and the read agree");
        job.JobDataMap.GetLong(FileScanJob.MinimumUpdateAge).Should().Be(2000);
        logs.Entries.Should().NotContain(x => x.EventId.Id == JobDataReadAsStrings,
            "one process with one setting wrote and read this map: there is no disagreement to report");
    }

    /// <summary>
    /// The rule is the map's, not the job detail's: a trigger's own map that names a scan listener is
    /// written typed and read typed too.
    /// </summary>
    [Test]
    public async Task ATriggersOwnMapThatNamesAScanListenerIsReadBackTyped()
    {
        JobKey jobKey = new("holder", "scan");
        IScheduler scheduler = await GetScheduler(q => q.AddJob<NoOpJob>(job => job.WithIdentity(jobKey).StoreDurably()));

        TriggerKey triggerKey = new("scan-trigger", "scan");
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

        ITrigger trigger = (await scheduler.GetTrigger(triggerKey))!;

        trigger.JobDataMap[FileScanJob.MinimumUpdateAge].Should().NotBeOfType<string>();
        trigger.JobDataMap.GetLong(FileScanJob.MinimumUpdateAge).Should().Be(2000);
        trigger.JobDataMap["recursive"].Should().Be(true);
        trigger.JobDataMap["seen"].Should().BeOfType<Dictionary<string, string>>().Which.Should().ContainKey("a.txt");
        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal);
        logs.Entries.Should().NotContain(x => x.EventId.Id == JobDataReadAsStrings);
    }

    [Test]
    public async Task ADirectoryScanJobRunsAgainAfterStoringItsFileList()
    {
        string path = Path.Combine(directory, "report.csv");
        await File.WriteAllTextAsync(path, "content");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));

        RecordingListener listener = new();
        JobKey jobKey = new("directory-scan", "scan");
        IScheduler scheduler = await GetScheduler(
            q => q.AddJob<DirectoryScanJob>(job => job
                .WithIdentity(jobKey)
                .StoreDurably()
                .UsingDirectoryScanOptions(new DirectoryScanOptions
                {
                    Directories = [directory],
                    ScanListenerName = "inbox",
                    MinimumUpdateAge = TimeSpan.FromMilliseconds(1),
                })),
            services => services.AddKeyedSingleton<IDirectoryScanListener>("inbox", listener));
        await scheduler.Start();

        FiringResult first = await scheduler.TriggerJobAndWait(jobKey, TimeSpan.FromSeconds(30));
        first.Outcome.Should().Be(ExecutionOutcome.Succeeded);
        listener.Calls.Should().Be(1, "the premise: the first run saw the file");

        // The job disallows concurrent execution, so the second run starts once the first has stored its
        // data, and loads the map with the file list in it.
        FiringResult second = await scheduler.TriggerJobAndWait(jobKey, TimeSpan.FromSeconds(30));
        second.Outcome.Should().Be(ExecutionOutcome.Succeeded,
            "the job loads with the file list in its map, where it was stored ERROR or handed the list as its map");
        listener.Calls.Should().Be(1, "the second run read the list the first stored, so the file is not new to it");

        IJobDetail stored = (await scheduler.GetJobDetail(jobKey))!;
        stored.JobDataMap["CURRENT_FILE_LIST"].Should().BeOfType<Dictionary<string, string>>(
                "the file list the run stored is read back as what it is")
            .Which.Should().ContainKey(path);

        foreach (TriggerKey triggerKey in (await scheduler.GetTriggersOfJob(jobKey)).Select(x => x.Key))
        {
            (await scheduler.GetTriggerState(triggerKey)).Should().NotBe(TriggerState.Error);
        }

        logs.Entries.Should().NotContain(x => x.EventId.Id == JobDataReadAsStrings);
        logs.Entries.Should().NotContain(x => x.Level >= LogLevel.Error, "nothing failed to load");

        IJobDetail after = (await scheduler.GetJobDetail(jobKey))!;
        after.JobDataMap[DirectoryScanJob.IncludeSubDirectories].Should().Be(false, "the options' bool reads back as one");
    }

    private async Task<IScheduler> GetScheduler(Action<IQuartzBuilder> configure, Action<IServiceCollection>? services = null)
    {
        ServiceCollection collection = new();
        collection.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services?.Invoke(collection);
        collection.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "scan-job-data";
                options.InstanceId = "one";
            });

            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                if (newtonsoft)
                {
                    store.UseNewtonsoftJsonSerializer();
                }
            });

            configure(q);
        });

        container = collection.BuildServiceProvider();
        return await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    private sealed class RecordingListener : IDirectoryScanListener
    {
        private int calls;

        public int Calls => calls;

        public ValueTask FilesDeleted(IReadOnlyCollection<FileInfo> deletedFiles, CancellationToken cancellationToken = default) => default;

        public ValueTask FilesUpdatedOrAdded(IReadOnlyCollection<FileInfo> updatedFiles, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref calls);
            return default;
        }
    }
}
