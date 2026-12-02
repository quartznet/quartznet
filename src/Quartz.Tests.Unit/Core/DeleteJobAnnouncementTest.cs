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
using System.Threading;
using System.Threading.Tasks;

using Quartz.Listener;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A deleted job is announced to the scheduler's listeners once, by whoever removed it: the scheduler for a job it
/// deletes, the store for a non-durable job it removes as the orphan of its last trigger.
/// </summary>
/// <remarks>
/// <para>
/// Deleting a non-durable job announced <c>JobDeleted</c> twice. <c>DeleteJob</c> unschedules the job's triggers first,
/// the last one leaves the job an orphan that the store removes and announces, and the scheduler then announced the
/// job again. <c>RAMJobStore</c>'s own delete did the same to its own triggers, so its bulk <c>DeleteJobs</c> doubled
/// too, and its <c>Clear</c> announced each non-durable job beside the clearing.
/// </para>
/// <para>
/// The in-memory store here; the same cases run on the persistent store against SQLite in
/// <c>Quartz.Tests.Integration</c>'s <c>DeleteJobAnnouncementSqliteTest</c>, since this project has no SQLite.
/// </para>
/// </remarks>
[NonParallelizable]
public class DeleteJobAnnouncementTest
{
    private IScheduler scheduler;
    private RecordingSchedulerListener listener;

    [SetUp]
    public async Task BuildScheduler()
    {
        SchedulerBuilder config = SchedulerBuilder.Create("node", "delete-job-announcement-" + Guid.NewGuid().ToString("N"));
        config.UseInMemoryStore();

        scheduler = await config.BuildScheduler();
        listener = new RecordingSchedulerListener();
        scheduler.ListenerManager.AddSchedulerListener(listener);
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        await scheduler.Shutdown(waitForJobsToComplete: false);
    }

    [Test]
    public async Task ANonDurableJobWithOneTriggerIsAnnouncedOnce()
    {
        IJobDetail job = NonDurable("one-trigger");
        await scheduler.ScheduleJob(job, FarFuture(job.Key, "only"));

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key], "the store announced the job it removed with its last trigger, and the scheduler does not again");
        listener.UnscheduledTriggers.Should().Equal([new TriggerKey("only", "triggers")]);
        (await scheduler.CheckExists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ANonDurableJobWithTwoTriggersIsAnnouncedOnce()
    {
        IJobDetail job = NonDurable("two-triggers");
        await scheduler.ScheduleJob(job, [FarFuture(job.Key, "first"), FarFuture(job.Key, "second")], replace: false);

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key]);
        listener.UnscheduledTriggers.Should().BeEquivalentTo([new TriggerKey("first", "triggers"), new TriggerKey("second", "triggers")]);
        (await scheduler.CheckExists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ADurableJobIsAnnouncedOnce()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("durable", "jobs").StoreDurably().Build();
        await scheduler.ScheduleJob(job, FarFuture(job.Key, "durable"));

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key], "the scheduler announces the job its delete removed");
        (await scheduler.CheckExists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ABulkDeleteAnnouncesEachNonDurableJobOnce()
    {
        IJobDetail first = NonDurable("bulk-first");
        IJobDetail second = NonDurable("bulk-second");
        await scheduler.ScheduleJob(first, FarFuture(first.Key, "bulk-first"));
        await scheduler.ScheduleJob(second, FarFuture(second.Key, "bulk-second"));

        (await scheduler.DeleteJobs([first.Key, second.Key])).Should().BeTrue();

        listener.DeletedJobs.Should().BeEquivalentTo([first.Key, second.Key], "each job is announced once, by the scheduler that deleted it");
        (await scheduler.CheckExists(first.Key)).Should().BeFalse();
        (await scheduler.CheckExists(second.Key)).Should().BeFalse();
    }

    /// <summary>
    /// The store still announces a job it alone removes, which is the only way the listeners hear of it.
    /// </summary>
    [Test]
    public async Task UnschedulingANonDurableJobsLastTriggerStillAnnouncesTheJob()
    {
        IJobDetail job = NonDurable("orphaned");
        ITrigger trigger = FarFuture(job.Key, "orphaning");
        await scheduler.ScheduleJob(job, trigger);

        (await scheduler.UnscheduleJob(trigger.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key]);
        (await scheduler.CheckExists(job.Key)).Should().BeFalse();
    }

    /// <summary>
    /// The scheduler announces a clearing once, as itself, so neither store announces the jobs it removes. The in-memory
    /// store announced each non-durable job as the orphan of its triggers, and the persistent store none.
    /// </summary>
    [Test]
    public async Task ClearingAnnouncesTheClearingAndNoJob()
    {
        IJobDetail nonDurable = NonDurable("cleared");
        await scheduler.ScheduleJob(nonDurable, FarFuture(nonDurable.Key, "cleared"));
        IJobDetail durable = JobBuilder.Create<NoOpJob>().WithIdentity("cleared-durable", "jobs").StoreDurably().Build();
        await scheduler.AddJob(durable, replace: false);

        await scheduler.Clear();

        listener.DeletedJobs.Should().BeEmpty("a clearing is announced once, as itself, whichever jobs it removes");
        listener.ClearingsAnnounced.Should().Be(1);
        (await scheduler.CheckExists(nonDurable.Key)).Should().BeFalse();
        (await scheduler.CheckExists(durable.Key)).Should().BeFalse();
    }

    private static IJobDetail NonDurable(string name)
    {
        return JobBuilder.Create<NoOpJob>().WithIdentity(name, "jobs").Build();
    }

    private static ITrigger FarFuture(JobKey jobKey, string name)
    {
        return TriggerBuilder.Create()
            .WithIdentity(name, "triggers")
            .ForJob(jobKey)
            .StartAt(DateTimeOffset.UtcNow.AddYears(1))
            .Build();
    }

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    private sealed class RecordingSchedulerListener : SchedulerListenerSupport
    {
        public List<TriggerKey> UnscheduledTriggers { get; } = [];
        public List<JobKey> DeletedJobs { get; } = [];
        public int ClearingsAnnounced { get; private set; }

        public override Task SchedulingDataCleared(CancellationToken cancellationToken = default)
        {
            ClearingsAnnounced++;
            return Task.CompletedTask;
        }

        public override Task JobUnscheduled(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            UnscheduledTriggers.Add(triggerKey);
            return Task.CompletedTask;
        }

        public override Task JobDeleted(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            DeletedJobs.Add(jobKey);
            return Task.CompletedTask;
        }
    }
}
