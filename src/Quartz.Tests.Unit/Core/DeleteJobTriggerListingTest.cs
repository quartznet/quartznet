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

using FakeItEasy;

using Quartz.Impl;
using Quartz.Impl.Matchers;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// How <c>DeleteJob</c> learns which triggers to unschedule (#4603). A shipped store lists their keys without
/// reading a trigger whole, so a trigger whose stored row cannot be read back is deleted with its job; a store of
/// another make is asked for the triggers, as before.
/// </summary>
[NonParallelizable]
public class DeleteJobTriggerListingTest
{
    private IScheduler scheduler;

    [TearDown]
    public async Task ShutDownScheduler()
    {
        if (scheduler is not null)
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
            scheduler = null;
        }
    }

    [Test]
    public async Task AShippedStoreListsTheKeysWithoutReadingTheTriggers()
    {
        TriggerReadCountingJobStore store = new TriggerReadCountingJobStore();
        scheduler = await Build(store);
        JobKey job = await AddJobWithTwoTriggers();

        (await scheduler.DeleteJob(job)).Should().BeTrue();

        store.TriggerReads.Should().Be(0, "the delete lists the job's trigger keys, and reads no trigger whole to learn them");
        (await scheduler.CheckExists(job)).Should().BeFalse();
        (await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup())).Should().BeEmpty();
    }

    [Test]
    public async Task AStoreOfAnotherMakeIsAskedForTheTriggers()
    {
        // Every member forwarded to a RAMJobStore, but none of the shipped stores' internal capabilities.
        IJobStore store = A.Fake<IJobStore>(options => options.Wrapping(new RAMJobStore()));
        scheduler = await Build(store);
        JobKey job = await AddJobWithTwoTriggers();

        (await scheduler.DeleteJob(job)).Should().BeTrue();

        A.CallTo(() => store.GetTriggersForJob(job, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        (await scheduler.CheckExists(job)).Should().BeFalse();
        (await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup())).Should().BeEmpty();
    }

    private static async Task<IScheduler> Build(IJobStore store)
    {
        string name = "delete-job-trigger-listing-" + Guid.NewGuid().ToString("N");
        DirectSchedulerFactory.Instance.CreateScheduler(name, "node", new DefaultThreadPool(), store);
        return await DirectSchedulerFactory.Instance.GetScheduler(name);
    }

    private async Task<JobKey> AddJobWithTwoTriggers()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("nightly", "jobs").StoreDurably().Build();
        await scheduler.AddJob(job, replace: false);
        foreach (string name in new[] { "first", "second" })
        {
            await scheduler.ScheduleJob(TriggerBuilder.Create()
                .WithIdentity(name, "triggers")
                .ForJob(job.Key)
                .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                .Build());
        }

        return job.Key;
    }

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    private sealed class TriggerReadCountingJobStore : RAMJobStore
    {
        public int TriggerReads { get; private set; }

        public override Task<IReadOnlyCollection<IOperableTrigger>> GetTriggersForJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            TriggerReads++;
            return base.GetTriggersForJob(jobKey, cancellationToken);
        }
    }
}
