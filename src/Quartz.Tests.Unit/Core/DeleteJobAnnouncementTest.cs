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

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A deleted job is announced to the scheduler's listeners once, by whoever removed it: the scheduler for a job it
/// deletes, the store for a non-durable job it removes as the orphan of its last trigger.
/// </summary>
/// <remarks>
/// Deleting a non-durable job announced <c>JobDeleted</c> twice. <c>DeleteJob</c> unschedules the job's triggers first,
/// the last one leaves the job an orphan that the store removes and announces, and the scheduler then announced the
/// job again. <c>RAMJobStore</c>'s own delete did the same to its own triggers, so its bulk <c>DeleteJobs</c> doubled
/// too, and its <c>Clear</c> announced each non-durable job beside the clearing.
/// </remarks>
[TestFixture(StoreKind.Memory)]
[TestFixture(StoreKind.Sqlite)]
[NonParallelizable]
public class DeleteJobAnnouncementTest
{
    private readonly StoreKind storeKind;
    private SqliteTestDatabase? database;
    private ServiceProvider container = null!;
    private IScheduler scheduler = null!;
    private RecordingSchedulerListener listener = null!;

    public DeleteJobAnnouncementTest(StoreKind storeKind)
    {
        this.storeKind = storeKind;
    }

    public enum StoreKind
    {
        Memory,
        Sqlite,
    }

    [SetUp]
    public async Task BuildScheduler()
    {
        if (storeKind == StoreKind.Sqlite)
        {
            database = new SqliteTestDatabase("delete-job-announcement");
        }

        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "delete-job-announcement-" + storeKind);

            if (database is not null)
            {
                q.UsePersistentStore(store =>
                {
                    store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                    store.ProvisionSchema();
                });
            }
        });

        container = services.BuildServiceProvider();
        scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        listener = new RecordingSchedulerListener();
        scheduler.ListenerManager.AddSchedulerListener(listener);
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        await scheduler.Shutdown(waitForJobsToComplete: false);
        await container.DisposeAsync();
        database?.Dispose();
    }

    [Test]
    public async Task ANonDurableJobWithOneTriggerIsAnnouncedOnce()
    {
        IJobDetail job = NonDurable("one-trigger");
        await scheduler.ScheduleJob(job, FarFuture(job.Key, "only"));

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key], "the store announced the job it removed with its last trigger, and the scheduler does not again");
        listener.UnscheduledTriggers.Should().Equal([new TriggerKey("only", "triggers")]);
        (await scheduler.Exists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ANonDurableJobWithTwoTriggersIsAnnouncedOnce()
    {
        IJobDetail job = NonDurable("two-triggers");
        await scheduler.ScheduleJob(job, [FarFuture(job.Key, "first"), FarFuture(job.Key, "second")]);

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key]);
        listener.UnscheduledTriggers.Should().BeEquivalentTo([new TriggerKey("first", "triggers"), new TriggerKey("second", "triggers")]);
        (await scheduler.Exists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ADurableJobIsAnnouncedOnce()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("durable", "jobs").StoreDurably().Build();
        await scheduler.ScheduleJob(job, FarFuture(job.Key, "durable"));

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue();

        listener.DeletedJobs.Should().Equal([job.Key], "the scheduler announces the job its delete removed");
        (await scheduler.Exists(job.Key)).Should().BeFalse();
    }

    [Test]
    public async Task ABulkDeleteAnnouncesEachNonDurableJobOnce([Values] bool byGroup)
    {
        IJobDetail first = NonDurable("bulk-first");
        IJobDetail second = NonDurable("bulk-second");
        await scheduler.ScheduleJob(first, FarFuture(first.Key, "bulk-first"));
        await scheduler.ScheduleJob(second, FarFuture(second.Key, "bulk-second"));

        List<JobKey> deleted = byGroup
            ? await scheduler.DeleteJobs(GroupMatcher<JobKey>.GroupEquals("jobs"))
            : await scheduler.DeleteJobs([first.Key, second.Key]);

        deleted.Should().BeEquivalentTo([first.Key, second.Key]);
        listener.DeletedJobs.Should().BeEquivalentTo([first.Key, second.Key], "each job is announced once, by the scheduler that deleted it");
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
        (await scheduler.Exists(job.Key)).Should().BeFalse();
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
        await scheduler.AddJob(durable);

        await scheduler.Clear();

        listener.DeletedJobs.Should().BeEmpty("a clearing is announced once, as itself, whichever jobs it removes");
        listener.ClearingsAnnounced.Should().Be(1);
        (await scheduler.Exists(nonDurable.Key)).Should().BeFalse();
        (await scheduler.Exists(durable.Key)).Should().BeFalse();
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
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    private sealed class RecordingSchedulerListener : ISchedulerListener
    {
        public List<TriggerKey> UnscheduledTriggers { get; } = [];
        public List<JobKey> DeletedJobs { get; } = [];
        public int ClearingsAnnounced { get; private set; }

        public ValueTask SchedulingDataCleared(IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            ClearingsAnnounced++;
            return default;
        }

        public ValueTask JobUnscheduled(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            UnscheduledTriggers.Add(triggerKey);
            return default;
        }

        public ValueTask JobDeleted(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken = default)
        {
            DeletedJobs.Add(jobKey);
            return default;
        }
    }
}
