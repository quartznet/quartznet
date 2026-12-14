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
using System.Threading.Tasks;

using FakeItEasy;

using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
/// <see cref="RAMJobStore" /> lists a job's trigger keys off the job's own triggers, which <c>DeleteJob</c>
/// unschedules (#4603).
/// </summary>
public sealed class RAMJobStoreTriggerKeysForJobTest
{
    private RAMJobStore store;

    [SetUp]
    public async Task SetUp()
    {
        store = new RAMJobStore();
        await store.Initialize(null, A.Fake<ISchedulerSignaler>());
    }

    [Test]
    public async Task TheKeysAreThoseOfTheJobsOwnTriggers()
    {
        JobKey job = await AddJob("j1");
        JobKey other = await AddJob("j2");
        await AddTrigger("t1", "first", job);
        await AddTrigger("t2", "second", job);
        await AddTrigger("t3", "first", other);

        (await KeysOf(job)).Should().BeEquivalentTo([new TriggerKey("t1", "first"), new TriggerKey("t2", "second")],
            "every group's triggers of the job, and no other job's");
        (await KeysOf(new JobKey("none", "g"))).Should().BeEmpty("a job that is not stored has no triggers");
    }

    private Task<IReadOnlyCollection<TriggerKey>> KeysOf(JobKey job)
    {
        return ((INextVersionJobStore) store).GetTriggerKeysForJob(job);
    }

    private async Task<JobKey> AddJob(string name)
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(name, "g").StoreDurably().Build();
        await store.StoreJob(job, replaceExisting: false);
        return job.Key;
    }

    private async Task AddTrigger(string name, string group, JobKey job)
    {
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, group)
            .ForJob(job)
            .StartAt(DateTimeOffset.UtcNow.AddDays(1))
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
