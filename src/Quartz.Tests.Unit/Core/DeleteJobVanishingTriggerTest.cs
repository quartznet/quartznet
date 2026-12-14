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

using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A job that loses a trigger while it is being deleted (#322). <c>DeleteJob</c> lists the job's triggers, then unschedules
/// each, and in between a one-shot trigger that finished its last firing has removed itself, or another caller or node
/// has removed one. The trigger is gone, which is what the delete wants, so the delete goes on.
/// </summary>
/// <remarks>
/// The store here removes the trigger right after listing it, which is the race made certain: in a running scheduler it
/// is a <c>TriggerJob</c> followed at once by <c>DeleteJob</c>, whose run finishes in between.
/// </remarks>
[NonParallelizable]
public class DeleteJobVanishingTriggerTest
{
    private TriggerRemovedAfterListingJobStore store = null!;
    private RecordingSchedulerListener listener = null!;
    private IScheduler scheduler = null!;

    [SetUp]
    public async Task BuildScheduler()
    {
        listener = new RecordingSchedulerListener();

        IScheduler built = await QuartzSchedulerBuilder
            .Create(q => q
                .UseJobStore(provider =>
                {
                    store = new TriggerRemovedAfterListingJobStore(ActivatorUtilities.CreateInstance<RAMJobStore>(provider));
                    return store;
                }))
            .BuildScheduler();

        built.ListenerManager.AddSchedulerListener(listener);
        scheduler = built;
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        await scheduler.Shutdown(waitForJobsToComplete: false);
        scheduler = null!;
    }

    [Test]
    public async Task ATriggerGoneBeforeItIsUnscheduledDoesNotFailTheDelete()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("nightly", "jobs").StoreDurably().Build();
        await scheduler.AddJob(job);
        TriggerKey finished = await Schedule(job.Key, "finished");
        TriggerKey waiting = await Schedule(job.Key, "waiting");
        store.RemoveAfterListing = finished;

        bool deleted = await scheduler.DeleteJob(job.Key);

        deleted.Should().BeTrue("the job itself is deleted");
        (await scheduler.Exists(job.Key)).Should().BeFalse();
        (await scheduler.Exists(waiting)).Should().BeFalse();
        listener.UnscheduledTriggers.Should().Equal([waiting], "the delete announces the trigger it removed, not one already gone");
        listener.DeletedJobs.Should().Equal([job.Key]);
    }

    [Test]
    public async Task ANonDurableJobGoneWithItsLastTriggerIsNotDeletedAgain()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("once", "jobs").Build();
        ITrigger trigger = FarFuture(job.Key, "once");
        await scheduler.ScheduleJob(job, trigger);
        store.RemoveAfterListing = trigger.Key;

        bool deleted = await scheduler.DeleteJob(job.Key);

        deleted.Should().BeFalse(
            "the store removed the non-durable job with its last trigger before this call reached either, which is what a call made a moment later would find");
        (await scheduler.Exists(job.Key)).Should().BeFalse();
        listener.UnscheduledTriggers.Should().BeEmpty();
        listener.DeletedJobs.Should().Equal([job.Key], "the store announced the job it removed, and the delete does not announce it again");
    }

    private async Task<TriggerKey> Schedule(JobKey jobKey, string name)
    {
        ITrigger trigger = FarFuture(jobKey, name);
        await scheduler.ScheduleJob(trigger);
        return trigger.Key;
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

    /// <summary>
    /// Removes one trigger from the store right after listing it among its job's triggers, as a trigger finishing its
    /// last firing would. <c>DeleteJob</c> lists them with <c>QueryTriggers</c>, which reads their keys alone (#4603).
    /// </summary>
    private sealed class TriggerRemovedAfterListingJobStore : DelegatingJobStore
    {
        public TriggerRemovedAfterListingJobStore(IJobStore inner) : base(inner)
        {
        }

        public TriggerKey? RemoveAfterListing { get; set; }

        public override async ValueTask<PagedResult<TriggerHeader>> QueryTriggers(TriggerQuery query, CancellationToken cancellationToken = default)
        {
            PagedResult<TriggerHeader> listed = await base.QueryTriggers(query, cancellationToken);
            if (RemoveAfterListing is { } key)
            {
                RemoveAfterListing = null;
                (await base.DeleteTrigger(key, cancellationToken)).Should().BeTrue("the trigger was listed, so it is stored until now");
            }

            return listed;
        }
    }

    private sealed class RecordingSchedulerListener : ISchedulerListener
    {
        public List<TriggerKey> UnscheduledTriggers { get; } = [];
        public List<JobKey> DeletedJobs { get; } = [];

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
