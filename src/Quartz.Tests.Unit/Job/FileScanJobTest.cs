using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Quartz.Impl;
using Quartz.Job;

namespace Quartz.Tests.Unit.Job;

public class FileScanJobTest
{
    private static readonly TimeSpan minimumUpdateAge = TimeSpan.FromHours(1);

    private readonly TestFileScanListener listener = new();
    private readonly SettableFileScanJob job = new();
    private readonly JobDataMap jobData = new();

    [SetUp]
    public void SetUp()
    {
        listener.UpdatedFiles.Clear();
        jobData.Clear();
        jobData[FileScanJob.FileName] = "watched.txt";
        jobData[FileScanJob.FileScanListenerName] = "listener";
        jobData[FileScanJob.MinimumUpdateAge] = (long) minimumUpdateAge.TotalMilliseconds;
    }

    [Test]
    public async Task ShouldReportAFreshChangeOnlyOnceItIsOldEnough()
    {
        DateTime now = DateTime.Now;

        job.LastModified = now.AddDays(-1);
        await Scan();
        listener.UpdatedFiles.Should().BeEmpty("the first scan only records the time");

        job.LastModified = now;
        await Scan();
        listener.UpdatedFiles.Should().BeEmpty("the file may still be being written");

        // The job reads the system clock, so the same change is aged by moving its time back, not the clock on.
        job.LastModified = now - minimumUpdateAge;
        await Scan();
        listener.UpdatedFiles.Should().Equal("watched.txt");

        await Scan();
        listener.UpdatedFiles.Should().ContainSingle("the change was reported already");
    }

    [Test]
    public async Task ShouldKeepTheRecordedTimeWhileAChangeIsTooFresh()
    {
        DateTime recorded = DateTime.Now.AddDays(-1);
        job.LastModified = recorded;
        await Scan();

        job.LastModified = DateTime.Now;
        await Scan();

        jobData.GetDateTime("LAST_MODIFIED_TIME").Should().Be(recorded,
            "a change recorded without being reported would never be reported");
    }

    [Test]
    public async Task ShouldRecordTheTimeOfAFreshFileOnTheFirstScan()
    {
        job.LastModified = DateTime.Now;
        await Scan();

        listener.UpdatedFiles.Should().BeEmpty();
        jobData.GetDateTime("LAST_MODIFIED_TIME").Should().Be(job.LastModified,
            "the next change shows against it");
    }

    /// <summary>
    /// Runs the job once and carries what it stored over to the next run, as a job store does.
    /// </summary>
    private async Task Scan()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.Context).Returns(new SchedulerContext { ["listener"] = listener });
        IJobExecutionContext context = new JobExecutionContextImpl(scheduler, TestUtil.NewMinimalTriggerFiredBundle(), job);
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

    private sealed class SettableFileScanJob : FileScanJob
    {
        public DateTime LastModified { get; set; }

        protected override DateTime GetLastModifiedDate(string fileName) => LastModified;
    }

    private sealed class TestFileScanListener : IFileScanListener
    {
        public List<string> UpdatedFiles { get; } = new();

        public Task FileUpdated(string fileName, CancellationToken cancellationToken = default)
        {
            UpdatedFiles.Add(fileName);
            return Task.CompletedTask;
        }
    }
}
