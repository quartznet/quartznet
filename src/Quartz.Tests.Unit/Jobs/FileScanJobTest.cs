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

using Microsoft.Extensions.Time.Testing;

using Quartz.Jobs;

namespace Quartz.Tests.Unit.Job;

public class FileScanJobTest
{
    [Test]
    public async Task ShouldNotifyTheListenerNamedByTypedOptions()
    {
        string fileName = Path.Combine(Path.GetTempPath(), $"QuartzTest_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(fileName, "content");
        File.SetLastWriteTimeUtc(fileName, DateTime.UtcNow.AddMinutes(-1));

        try
        {
            var listener = new TestFileScanListener();
            var schedulerContext = new SchedulerContext { ["listener"] = listener };

            var job = new FileScanJob();
            var context = TestUtil.NewJobExecutionContextFor(job, schedulerContext);

            JobDataMap data = new FileScanOptions
            {
                FileName = fileName,
                ScanListenerName = "listener",
                MinimumUpdateAge = TimeSpan.FromSeconds(1),
            }.ToJobData();

            foreach (var pair in data)
            {
                context.MergedJobDataMap[pair.Key] = pair.Value;
            }

            // What a previous run of the job would have left behind. The key is the job's own
            // bookkeeping, not something the options say.
            context.MergedJobDataMap["LAST_MODIFIED_TIME"] = DateTimeOffset.UtcNow.AddDays(-1);

            await job.Execute(context);

            listener.UpdatedFiles.Should().Equal(fileName);
            context.JobDetail.JobDataMap.Should().ContainKey("LAST_MODIFIED_TIME",
                "the job records what it saw so the next run can tell whether the file moved on");
        }
        finally
        {
            File.Delete(fileName);
        }
    }

    [Test]
    public async Task ShouldReportAFreshChangeOnlyOnceItIsOldEnough()
    {
        DateTimeOffset start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        TestFileScanListener listener = new();
        SettableFileScanJob job = new(clock) { LastModified = start.AddHours(-1) };
        JobDataMap jobData = new FileScanOptions
        {
            FileName = "watched.txt",
            ScanListenerName = "listener",
        }.ToJobData();

        await Scan(job, listener, jobData);
        listener.UpdatedFiles.Should().BeEmpty("the first scan only records the time");

        job.LastModified = start;
        await Scan(job, listener, jobData);
        listener.UpdatedFiles.Should().BeEmpty("the file may still be being written");

        // Written to again: the age counts from the last write.
        clock.Advance(TimeSpan.FromSeconds(4));
        job.LastModified = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromSeconds(4.999));
        await Scan(job, listener, jobData);
        listener.UpdatedFiles.Should().BeEmpty("the last write is not yet five seconds old, the default age");

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Scan(job, listener, jobData);
        listener.UpdatedFiles.Should().Equal("watched.txt");

        clock.Advance(TimeSpan.FromMinutes(1));
        await Scan(job, listener, jobData);
        listener.UpdatedFiles.Should().ContainSingle("the change was reported already");
    }

    [Test]
    public async Task ShouldReportAChangeMadeAfterAFirstScanOfAFreshFile()
    {
        DateTimeOffset start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        TestFileScanListener listener = new();
        SettableFileScanJob job = new(clock) { LastModified = start };
        JobDataMap jobData = new FileScanOptions
        {
            FileName = "watched.txt",
            ScanListenerName = "listener",
        }.ToJobData();

        await Scan(job, listener, jobData);

        job.LastModified = start.AddSeconds(1);
        clock.Advance(TimeSpan.FromMinutes(1));
        await Scan(job, listener, jobData);

        listener.UpdatedFiles.Should().Equal(["watched.txt"],
            "the first scan records the time however fresh the file is, so the next change shows against it");
    }

    [Test]
    public async Task ShouldSayWhichSettingIsMissing()
    {
        var job = new FileScanJob();
        var context = TestUtil.NewJobExecutionContextFor(job, new SchedulerContext());

        Func<Task> act = async () => await job.Execute(context);

        await act.Should().ThrowAsync<JobExecutionException>().WithMessage($"*{FileScanJob.FileName}*");
    }

    /// <summary>
    /// Runs the job once and carries what it stored over to the next run, as a job store does.
    /// </summary>
    private static async Task Scan(FileScanJob job, TestFileScanListener listener, JobDataMap jobData)
    {
        IJobExecutionContext context = TestUtil.NewJobExecutionContextFor(job, new SchedulerContext { ["listener"] = listener });
        foreach (KeyValuePair<string, object> pair in jobData)
        {
            context.MergedJobDataMap[pair.Key] = pair.Value;
        }

        await job.Execute(context);

        foreach (KeyValuePair<string, object> pair in context.JobDetail.JobDataMap)
        {
            jobData[pair.Key] = pair.Value;
        }
    }

    private sealed class SettableFileScanJob(TimeProvider timeProvider) : FileScanJob(timeProvider)
    {
        public DateTimeOffset LastModified { get; set; }

        protected override DateTimeOffset? GetLastModifiedTime(string fileName) => LastModified;
    }

    private sealed class TestFileScanListener : IFileScanListener
    {
        public List<string> UpdatedFiles { get; } = new();

        public ValueTask FileUpdated(string fileName, CancellationToken cancellationToken = default)
        {
            UpdatedFiles.Add(fileName);
            return default;
        }
    }
}
