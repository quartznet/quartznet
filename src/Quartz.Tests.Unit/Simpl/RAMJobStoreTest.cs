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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl;
using Quartz.Impl.Calendar;
using Quartz.Impl.Matchers;
using Quartz.Impl.Triggers;
using Quartz.Job;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
///  Unit test for RAMJobStore.  These tests were submitted by Johannes Zillmann
/// as part of issue QUARTZ-306.
/// </summary>
[NonParallelizable]
public class RAMJobStoreTest
{
    private IJobStore fJobStore;
    private JobDetailImpl fJobDetail;
    private SampleSignaler fSignaler;

    [SetUp]
    public void SetUp()
    {
        fJobStore = new RAMJobStore();
        fSignaler = new SampleSignaler();
        fJobStore.Initialize(null, fSignaler);
        fJobStore.SchedulerStarted();

        fJobDetail = new JobDetailImpl("job1", "jobGroup1", typeof(NoOpJob));
        fJobDetail.Durable = true;
        fJobStore.StoreJob(fJobDetail, false);
    }

    [Test]
    public async Task TestAcquireNextTrigger()
    {
        DateTimeOffset d = DateBuilder.EvenMinuteDateAfterNow();
        IOperableTrigger trigger1 = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(200), d.AddSeconds(400), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger2 = new SimpleTriggerImpl("trigger2", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(50), d.AddSeconds(250), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger3 = new SimpleTriggerImpl("trigger1", "triggerGroup2", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(100), d.AddSeconds(300), 2, TimeSpan.FromSeconds(2));

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);
        trigger3.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);
        await fJobStore.StoreTrigger(trigger3, false);

        DateTimeOffset firstFireTime = trigger1.GetNextFireTimeUtc().Value;

        Assert.AreEqual(0, (await fJobStore.AcquireNextTriggers(d.AddMilliseconds(10), 1, TimeSpan.Zero)).Count);
        Assert.AreEqual(trigger2, (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.Zero)).First());
        Assert.AreEqual(trigger3, (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.Zero)).First());
        Assert.AreEqual(trigger1, (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.Zero)).First());
        Assert.AreEqual(0, (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.Zero)).Count);

        // release trigger3
        await fJobStore.ReleaseAcquiredTrigger(trigger3);
        Assert.AreEqual(trigger3, (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.FromMilliseconds(1))).First());
    }

    [Test]
    public async Task TestAcquireNextTriggerBatch()
    {
        DateTimeOffset d = DateTimeOffset.UtcNow.Subtract(TimeSpan.FromSeconds(1));

        IOperableTrigger early = new SimpleTriggerImpl("early", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d, d.AddMilliseconds(220000), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger1 = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddMilliseconds(190000), d.AddMilliseconds(570000), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger2 = new SimpleTriggerImpl("trigger2", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddMilliseconds(229000), d.AddMilliseconds(610050), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger3 = new SimpleTriggerImpl("trigger3", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddMilliseconds(240000), d.AddMilliseconds(620050), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger4 = new SimpleTriggerImpl("trigger4", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddMilliseconds(240000), d.AddMilliseconds(630050), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger10 = new SimpleTriggerImpl("trigger10", "triggerGroup2", fJobDetail.Name, fJobDetail.Group, d.AddMilliseconds(5000000), d.AddMilliseconds(7000000), 2, TimeSpan.FromSeconds(2));

        early.ComputeFirstFireTimeUtc(null);
        early.MisfireInstruction = MisfireInstruction.IgnoreMisfirePolicy;

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);
        trigger3.ComputeFirstFireTimeUtc(null);
        trigger4.ComputeFirstFireTimeUtc(null);
        trigger10.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(early, false);
        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);
        await fJobStore.StoreTrigger(trigger3, false);
        await fJobStore.StoreTrigger(trigger4, false);
        await fJobStore.StoreTrigger(trigger10, false);

        DateTimeOffset firstFireTime = trigger1.GetNextFireTimeUtc().Value;
        DateTimeOffset firstFireTime2 = early.GetNextFireTimeUtc().Value;
        List<IOperableTrigger> acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 4, TimeSpan.FromSeconds(1))).ToList();
        Assert.AreEqual(1, acquiredTriggers.Count);
        Assert.AreEqual(early.Key, acquiredTriggers[0].Key);
        await fJobStore.ReleaseAcquiredTrigger(early);
            

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 4, TimeSpan.FromMilliseconds(200000))).ToList();
        Assert.AreEqual(2, acquiredTriggers.Count);
        Assert.AreEqual(early.Key, acquiredTriggers[0].Key);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[1].Key);
        await fJobStore.ReleaseAcquiredTrigger(early);
        await fJobStore.ReleaseAcquiredTrigger(trigger1);

        await fJobStore.RemoveTrigger(early.Key);

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 5, TimeSpan.FromMilliseconds(300000))).ToList();
        Assert.AreEqual(4, acquiredTriggers.Count);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[0].Key);
        Assert.AreEqual(trigger2.Key, acquiredTriggers[1].Key);
        Assert.AreEqual(trigger3.Key, acquiredTriggers[2].Key);
        Assert.AreEqual(trigger4.Key, acquiredTriggers[3].Key);
        await fJobStore.ReleaseAcquiredTrigger(trigger1);
        await fJobStore.ReleaseAcquiredTrigger(trigger2);
        await fJobStore.ReleaseAcquiredTrigger(trigger3);
        await fJobStore.ReleaseAcquiredTrigger(trigger4);

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 6, TimeSpan.FromMilliseconds(300000))).ToList();

        Assert.AreEqual(4, acquiredTriggers.Count);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[0].Key);
        Assert.AreEqual(trigger2.Key, acquiredTriggers[1].Key);
        Assert.AreEqual(trigger3.Key, acquiredTriggers[2].Key);
        Assert.AreEqual(trigger4.Key, acquiredTriggers[3].Key);

        await fJobStore.ReleaseAcquiredTrigger(trigger1);
        await fJobStore.ReleaseAcquiredTrigger(trigger2);
        await fJobStore.ReleaseAcquiredTrigger(trigger3);
        await fJobStore.ReleaseAcquiredTrigger(trigger4);

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddMilliseconds(1), 5, TimeSpan.Zero)).ToList();
        Assert.AreEqual(1, acquiredTriggers.Count);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[0].Key);

        await fJobStore.ReleaseAcquiredTrigger(trigger1);

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddMilliseconds(250), 5, TimeSpan.FromMilliseconds(40000))).ToList();
        Assert.AreEqual(2, acquiredTriggers.Count);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[0].Key);
        Assert.AreEqual(trigger2.Key, acquiredTriggers[1].Key);

        await fJobStore.ReleaseAcquiredTrigger(early);
        await fJobStore.ReleaseAcquiredTrigger(trigger1);
        await fJobStore.ReleaseAcquiredTrigger(trigger2);
        await fJobStore.ReleaseAcquiredTrigger(trigger3);

        acquiredTriggers = (await fJobStore.AcquireNextTriggers(firstFireTime.AddMilliseconds(150), 5, TimeSpan.FromMilliseconds(5000L))).ToList();
        Assert.AreEqual(1, acquiredTriggers.Count);
        Assert.AreEqual(trigger1.Key, acquiredTriggers[0].Key);
        await fJobStore.ReleaseAcquiredTrigger(trigger1);
    }

    [Test]
    public async Task TestTriggerStates()
    {
        IOperableTrigger trigger = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, DateTimeOffset.Now.AddSeconds(100), DateTimeOffset.Now.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        trigger.ComputeFirstFireTimeUtc(null);
        Assert.AreEqual(TriggerState.None, await fJobStore.GetTriggerState(trigger.Key));
        await fJobStore.StoreTrigger(trigger, false);
        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(trigger.Key));

        await fJobStore.PauseTrigger(trigger.Key);
        Assert.AreEqual(TriggerState.Paused, await fJobStore.GetTriggerState(trigger.Key));

        await fJobStore.ResumeTrigger(trigger.Key);
        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(trigger.Key));

        trigger = (await fJobStore.AcquireNextTriggers(trigger.GetNextFireTimeUtc().Value.AddSeconds(10), 1, TimeSpan.FromMilliseconds(1))).First();
        Assert.IsNotNull(trigger);
        await fJobStore.ReleaseAcquiredTrigger(trigger);
        trigger = (await fJobStore.AcquireNextTriggers(trigger.GetNextFireTimeUtc().Value.AddSeconds(10), 1, TimeSpan.FromMilliseconds(1))).First();
        Assert.IsNotNull(trigger);
        Assert.AreEqual(0, (await fJobStore.AcquireNextTriggers(trigger.GetNextFireTimeUtc().Value.AddSeconds(10), 1, TimeSpan.FromMilliseconds(1))).Count);
    }

    [Test]
    public void TestRemoveCalendarWhenTriggersPresent()
    {
        // QRTZNET-29

        IOperableTrigger trigger = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, DateTimeOffset.Now.AddSeconds(100), DateTimeOffset.Now.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        trigger.ComputeFirstFireTimeUtc(null);
        ICalendar cal = new MonthlyCalendar();
        fJobStore.StoreTrigger(trigger, false);
        fJobStore.StoreCalendar("cal", cal, false, true);

        fJobStore.RemoveCalendar("cal");
    }

    [Test]
    public async Task TestStoreTriggerReplacesTrigger()
    {
        string jobName = "StoreTriggerReplacesTrigger";
        string jobGroup = "StoreTriggerReplacesTriggerGroup";
        JobDetailImpl detail = new JobDetailImpl(jobName, jobGroup, typeof(NoOpJob));
        await fJobStore.StoreJob(detail, false);

        string trName = "StoreTriggerReplacesTrigger";
        string trGroup = "StoreTriggerReplacesTriggerGroup";
        IOperableTrigger tr = new SimpleTriggerImpl(trName, trGroup, DateTimeOffset.Now);
        tr.JobKey = new JobKey(jobName, jobGroup);
        tr.CalendarName = null;

        await fJobStore.StoreTrigger(tr, false);
        Assert.AreEqual(tr, await fJobStore.RetrieveTrigger(new TriggerKey(trName, trGroup)));

        tr.CalendarName = "NonExistingCalendar";
        await fJobStore.StoreTrigger(tr, true);
        Assert.AreEqual(tr, await fJobStore.RetrieveTrigger(new TriggerKey(trName, trGroup)));
        var trigger = await fJobStore.RetrieveTrigger(new TriggerKey(trName, trGroup));
        Assert.AreEqual(tr.CalendarName, trigger.CalendarName, "StoreJob doesn't replace triggers");

        bool exceptionRaised = false;
        try
        {
            await fJobStore.StoreTrigger(tr, false);
        }
        catch (ObjectAlreadyExistsException)
        {
            exceptionRaised = true;
        }
        Assert.IsTrue(exceptionRaised, "an attempt to store duplicate trigger succeeded");
    }

    [Test]
    public async Task PauseJobGroupPausesNewJob()
    {
        string jobName1 = "PauseJobGroupPausesNewJob";
        string jobName2 = "PauseJobGroupPausesNewJob2";
        string jobGroup = "PauseJobGroupPausesNewJobGroup";
        JobDetailImpl detail = new JobDetailImpl(jobName1, jobGroup, typeof(NoOpJob));
        detail.Durable = true;
        await fJobStore.StoreJob(detail, false);
        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));

        detail = new JobDetailImpl(jobName2, jobGroup, typeof(NoOpJob));
        detail.Durable = true;
        await fJobStore.StoreJob(detail, false);

        string trName = "PauseJobGroupPausesNewJobTrigger";
        string trGroup = "PauseJobGroupPausesNewJobTriggerGroup";
        IOperableTrigger tr = new SimpleTriggerImpl(trName, trGroup, DateTimeOffset.UtcNow);
        tr.JobKey = new JobKey(jobName2, jobGroup);
        await fJobStore.StoreTrigger(tr, false);
        Assert.AreEqual(TriggerState.Paused, await fJobStore.GetTriggerState(tr.Key));
    }

    [Test]
    public async Task ResumeJob_WhenGroupPaused_NewTriggerShouldNotBePaused()
    {
        string jobGroup = "ResumeJobGroupTest";
        JobDetailImpl job = new JobDetailImpl("job1", jobGroup, typeof(NoOpJob)) { Durable = true };
        await fJobStore.StoreJob(job, false);

        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));
        await fJobStore.ResumeJob(job.Key);

        IOperableTrigger tr = new SimpleTriggerImpl("newTrigger", "triggerGroup", DateTimeOffset.UtcNow);
        tr.JobKey = job.Key;
        await fJobStore.StoreTrigger(tr, false);

        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(tr.Key));
    }

    [Test]
    public async Task ResumeJob_WhenGroupPaused_OtherJobsStillPaused()
    {
        string jobGroup = "ResumeJobGroupTest2";
        JobDetailImpl job1 = new JobDetailImpl("job1", jobGroup, typeof(NoOpJob)) { Durable = true };
        JobDetailImpl job2 = new JobDetailImpl("job2", jobGroup, typeof(NoOpJob)) { Durable = true };
        await fJobStore.StoreJob(job1, false);
        await fJobStore.StoreJob(job2, false);

        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));
        await fJobStore.ResumeJob(job1.Key);

        IOperableTrigger tr1 = new SimpleTriggerImpl("trigger1", "triggerGroup", DateTimeOffset.UtcNow);
        tr1.JobKey = job1.Key;
        await fJobStore.StoreTrigger(tr1, false);

        IOperableTrigger tr2 = new SimpleTriggerImpl("trigger2", "triggerGroup", DateTimeOffset.UtcNow);
        tr2.JobKey = job2.Key;
        await fJobStore.StoreTrigger(tr2, false);

        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(tr1.Key));
        Assert.AreEqual(TriggerState.Paused, await fJobStore.GetTriggerState(tr2.Key));
    }

    [Test]
    public async Task ResumeJob_ThenRePauseGroup_ExemptionCleared()
    {
        string jobGroup = "ResumeJobGroupTest3";
        JobDetailImpl job = new JobDetailImpl("job1", jobGroup, typeof(NoOpJob)) { Durable = true };
        await fJobStore.StoreJob(job, false);

        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));
        await fJobStore.ResumeJob(job.Key);
        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));

        IOperableTrigger tr = new SimpleTriggerImpl("newTrigger", "triggerGroup", DateTimeOffset.UtcNow);
        tr.JobKey = job.Key;
        await fJobStore.StoreTrigger(tr, false);

        Assert.AreEqual(TriggerState.Paused, await fJobStore.GetTriggerState(tr.Key));
    }

    [Test]
    public async Task ResumeJob_NonexistentJob_DoesNotCreateExemption()
    {
        string jobGroup = "ResumeJobGroupTest4";
        JobDetailImpl job = new JobDetailImpl("job1", jobGroup, typeof(NoOpJob)) { Durable = true };
        await fJobStore.StoreJob(job, false);

        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(jobGroup));

        // resume a nonexistent job — should not create an exemption for that key
        await fJobStore.ResumeJob(new JobKey("nonexistent", jobGroup));

        // now store the previously-nonexistent job and a trigger for it
        JobDetailImpl laterJob = new JobDetailImpl("nonexistent", jobGroup, typeof(NoOpJob)) { Durable = true };
        await fJobStore.StoreJob(laterJob, false);

        IOperableTrigger tr = new SimpleTriggerImpl("newTrigger", "triggerGroup", DateTimeOffset.UtcNow);
        tr.JobKey = laterJob.Key;
        await fJobStore.StoreTrigger(tr, false);

        Assert.AreEqual(TriggerState.Paused, await fJobStore.GetTriggerState(tr.Key));
    }

    [Test]
    public async Task TestRetrieveJob_NoJobFound()
    {
        RAMJobStore store = new RAMJobStore();
        IJobDetail job = await store.RetrieveJob(new JobKey("not", "existing"));
        Assert.IsNull(job);
    }

    [Test]
    public async Task TestRetrieveTrigger_NoTriggerFound()
    {
        RAMJobStore store = new RAMJobStore();
        IOperableTrigger trigger = await store.RetrieveTrigger(new TriggerKey("not", "existing"));
        Assert.IsNull(trigger);
    }

    [Test]
    public async Task testStoreAndRetrieveJobs()
    {
        RAMJobStore store = new RAMJobStore();

        // Store jobs.
        for (int i = 0; i < 10; i++)
        {
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job" + i).Build();
            await store.StoreJob(job, false);
        }
        // Retrieve jobs.
        for (int i = 0; i < 10; i++)
        {
            JobKey jobKey = JobKey.Create("job" + i);
            IJobDetail storedJob = await store.RetrieveJob(jobKey);
            Assert.AreEqual(jobKey, storedJob.Key);
        }
    }

    [Test]
    public async Task TestStoreAndRetrieveTriggers()
    {
        RAMJobStore store = new RAMJobStore();

        // Store jobs and triggers.
        for (int i = 0; i < 10; i++)
        {
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job" + i).Build();
            await store.StoreJob(job, true);
            SimpleScheduleBuilder schedule = SimpleScheduleBuilder.Create();
            ITrigger trigger = TriggerBuilder.Create().WithIdentity("job" + i).WithSchedule(schedule).ForJob(job).Build();
            await store.StoreTrigger((IOperableTrigger)trigger, true);
        }
        // Retrieve job and trigger.
        for (int i = 0; i < 10; i++)
        {
            JobKey jobKey = JobKey.Create("job" + i);
            IJobDetail storedJob = await store.RetrieveJob(jobKey);
            Assert.AreEqual(jobKey, storedJob.Key);

            TriggerKey triggerKey = new TriggerKey("job" + i);
            ITrigger storedTrigger = await store.RetrieveTrigger(triggerKey);
            Assert.AreEqual(triggerKey, storedTrigger.Key);
        }
    }

    [Test]
    public async Task TestAcquireTriggers()
    {
        ISchedulerSignaler schedSignaler = new SampleSignaler();
        ITypeLoadHelper loadHelper = new SimpleTypeLoadHelper();
        loadHelper.Initialize();

        RAMJobStore store = new RAMJobStore();
        await store.Initialize(loadHelper, schedSignaler);

        // Setup: Store jobs and triggers.
        DateTime startTime0 = DateTime.UtcNow.AddMinutes(1).ToUniversalTime(); // a min from now.
        for (int i = 0; i < 10; i++)
        {
            DateTime startTime = startTime0.AddMinutes(i*1); // a min apart
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job" + i).Build();
            SimpleScheduleBuilder schedule = SimpleScheduleBuilder.RepeatMinutelyForever(2);
            IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().WithIdentity("job" + i).WithSchedule(schedule).ForJob(job).StartAt(startTime).Build();

            // Manually trigger the first fire time computation that scheduler would do. Otherwise
            // the store.acquireNextTriggers() will not work properly.
            DateTimeOffset? fireTime = trigger.ComputeFirstFireTimeUtc(null);
            Assert.AreEqual(true, fireTime != null);

            await store.StoreJobAndTrigger(job, trigger);
        }

        // Test acquire one trigger at a time
        for (int i = 0; i < 10; i++)
        {
            DateTimeOffset noLaterThan = startTime0.AddMinutes(i + 2);
            int maxCount = 1;
            TimeSpan timeWindow = TimeSpan.Zero;
            var triggers = await store.AcquireNextTriggers(noLaterThan, maxCount, timeWindow);
            Assert.AreEqual(1, triggers.Count);
            var trigger = triggers.First();
            Assert.AreEqual("job" + i, trigger.Key.Name);

            // Let's remove the trigger now.
            await store.RemoveJob(trigger.JobKey);
        }
    }

    [Test]
    public async Task TestAcquireTriggersInBatch()
    {
        ISchedulerSignaler schedSignaler = new SampleSignaler();
        ITypeLoadHelper loadHelper = new SimpleTypeLoadHelper();
        loadHelper.Initialize();

        RAMJobStore store = new RAMJobStore();
        await store.Initialize(loadHelper, schedSignaler);

        // Setup: Store jobs and triggers.
        DateTimeOffset startTime0 = DateTimeOffset.UtcNow.AddMinutes(1); // a min from now.
        for (int i = 0; i < 10; i++)
        {
            DateTimeOffset startTime = startTime0.AddMinutes(i); // a min apart
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job" + i).Build();
            SimpleScheduleBuilder schedule = SimpleScheduleBuilder.RepeatMinutelyForever(2);
            IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().WithIdentity("job" + i).WithSchedule(schedule).ForJob(job).StartAt(startTime).Build();

            // Manually trigger the first fire time computation that scheduler would do. Otherwise
            // the store.acquireNextTriggers() will not work properly.
            DateTimeOffset? fireTime = trigger.ComputeFirstFireTimeUtc(null);
            Assert.AreEqual(true, fireTime != null);

            await store.StoreJobAndTrigger(job, trigger);
        }

        // Test acquire batch of triggers at a time
        DateTimeOffset noLaterThan = startTime0.AddMinutes(10);
        int maxCount = 7;
        TimeSpan timeWindow = TimeSpan.FromMinutes(8);
        var triggers = (await store.AcquireNextTriggers(noLaterThan, maxCount, timeWindow)).ToList();
        Assert.AreEqual(7, triggers.Count);
        for (int i = 0; i < 7; i++)
        {
            Assert.AreEqual("job" + i, triggers[i].Key.Name);
        }
    }

    [Test]
    public async Task TestResetErrorTrigger()
    {
        var baseFireTimeDate = DateBuilder.EvenMinuteDateAfterNow();

        // create and store a trigger
        IOperableTrigger trigger1 = new SimpleTriggerImpl(
            "trigger1",
            "triggerGroup1",
            fJobDetail.Name,
            fJobDetail.Group,
            baseFireTimeDate,
            baseFireTimeDate.AddMilliseconds(200000),
            2,
            TimeSpan.FromMilliseconds(2000));

        trigger1.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger1, false);

        var firstFireTime = trigger1.GetNextFireTimeUtc().Value;

        // pretend to fire it
        var aqTs = await fJobStore.AcquireNextTriggers(firstFireTime.AddMilliseconds(10000), 1, TimeSpan.Zero);
        Assert.AreEqual(trigger1.Key, aqTs.First().Key);

        var fTs = await fJobStore.TriggersFired(aqTs);
        var ft = fTs.First();

        // get the trigger into error state
        await fJobStore.TriggeredJobComplete(ft.TriggerFiredBundle.Trigger, ft.TriggerFiredBundle.JobDetail, SchedulerInstruction.SetTriggerError);

        var state = await fJobStore.GetTriggerState(trigger1.Key);
        Assert.AreEqual(TriggerState.Error, state);

        // test reset
        await fJobStore.ResetTriggerFromErrorState(trigger1.Key);
        state = await fJobStore.GetTriggerState(trigger1.Key);
        Assert.AreEqual(TriggerState.Normal, state);
    }

    [Test]
    public async Task TestJobDeleteReturnValue()
    {
        var job = JobBuilder.Create<NoOpJob>()
            .WithIdentity("job0")
            .StoreDurably()
            .Build();

        var store = new RAMJobStore();
        await store.StoreJob(job, false);
            
        var deleteSuccess = await store.RemoveJob(new JobKey("job0"));
        Assert.IsTrue(deleteSuccess, "Expected RemoveJob to return True when deleting an existing job");

        deleteSuccess = await store.RemoveJob(new JobKey("job0"));
        Assert.IsFalse(deleteSuccess, "Expected RemoveJob to return False when deleting an non-existing job");
    }

    [Test]
    public async Task TestTriggeredJobComplete_UnblocksTriggersForDisallowConcurrentExecutionJob()
    {
        // Store a DisallowConcurrentExecution job with two triggers
        var job = new JobDetailImpl("blockedJob", "group1", typeof(DisallowConcurrentNoOpJob))
        {
            Durable = true
        };
        await fJobStore.StoreJob(job, true);

        var d = DateBuilder.EvenMinuteDateAfterNow();
        var trigger1 = new SimpleTriggerImpl("trigger1", "group1", job.Name, job.Group,
            d.AddSeconds(1), d.AddSeconds(200), 10, TimeSpan.FromSeconds(5));
        var trigger2 = new SimpleTriggerImpl("trigger2", "group1", job.Name, job.Group,
            d.AddSeconds(1), d.AddSeconds(200), 10, TimeSpan.FromSeconds(5));

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);

        // Acquire and fire one trigger
        var acquiredTriggers = await fJobStore.AcquireNextTriggers(d.AddSeconds(10), 1, TimeSpan.Zero);
        Assert.AreEqual(1, acquiredTriggers.Count);

        var firedResults = await fJobStore.TriggersFired(acquiredTriggers);
        Assert.AreEqual(1, firedResults.Count);

        // Both triggers should be blocked now (DisallowConcurrentExecution)
        Assert.AreEqual(TriggerState.Blocked, await fJobStore.GetTriggerState(trigger1.Key));
        Assert.AreEqual(TriggerState.Blocked, await fJobStore.GetTriggerState(trigger2.Key));

        // Simulate job completion with NoInstruction (graceful shutdown scenario)
        var firedResult = firedResults.First();
        await fJobStore.TriggeredJobComplete(
            firedResult.TriggerFiredBundle.Trigger,
            firedResult.TriggerFiredBundle.JobDetail,
            SchedulerInstruction.NoInstruction);

        // Both triggers should be unblocked (Normal = Waiting)
        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(trigger1.Key));
        Assert.AreEqual(TriggerState.Normal, await fJobStore.GetTriggerState(trigger2.Key));
    }

    [Test]
    public async Task TestReleaseAcquiredTrigger_DoesNotUnblockOtherTriggersForDisallowConcurrentExecutionJob()
    {
        // This test documents the reason we must use TriggeredJobComplete
        // (not ReleaseAcquiredTrigger) after TriggersFired for DisallowConcurrentExecution jobs

        var job = new JobDetailImpl("blockedJob", "group1", typeof(DisallowConcurrentNoOpJob))
        {
            Durable = true
        };
        await fJobStore.StoreJob(job, true);

        var d = DateBuilder.EvenMinuteDateAfterNow();
        var trigger1 = new SimpleTriggerImpl("trigger1", "group1", job.Name, job.Group,
            d.AddSeconds(1), d.AddSeconds(200), 10, TimeSpan.FromSeconds(5));
        var trigger2 = new SimpleTriggerImpl("trigger2", "group1", job.Name, job.Group,
            d.AddSeconds(1), d.AddSeconds(200), 10, TimeSpan.FromSeconds(5));

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);

        // Acquire and fire one trigger
        var acquiredTriggers = await fJobStore.AcquireNextTriggers(d.AddSeconds(10), 1, TimeSpan.Zero);
        Assert.AreEqual(1, acquiredTriggers.Count);
        var firedTrigger = acquiredTriggers.First();

        var firedResults = await fJobStore.TriggersFired(acquiredTriggers);
        Assert.AreEqual(1, firedResults.Count);

        // Both triggers should be blocked
        Assert.AreEqual(TriggerState.Blocked, await fJobStore.GetTriggerState(trigger1.Key));
        Assert.AreEqual(TriggerState.Blocked, await fJobStore.GetTriggerState(trigger2.Key));

        // ReleaseAcquiredTrigger only handles the specific trigger's Acquired state,
        // it does NOT unblock other triggers since it doesn't know about job concurrency
        await fJobStore.ReleaseAcquiredTrigger(firedTrigger);

        // The other trigger remains blocked - this is the bug scenario
        // that was fixed by using TriggeredJobComplete instead
        var trigger1State = await fJobStore.GetTriggerState(trigger1.Key);
        var trigger2State = await fJobStore.GetTriggerState(trigger2.Key);
        
        // At least one trigger should still be blocked since ReleaseAcquiredTrigger
        // does not handle the unblocking of all triggers for the job
        Assert.IsTrue(
            trigger1State == TriggerState.Blocked || trigger2State == TriggerState.Blocked,
            "ReleaseAcquiredTrigger should not unblock all triggers for DisallowConcurrentExecution jobs");
    }

    [Test]
    public async Task TestScheduledFireTimeUtc_CronTrigger_WithMisfire_ReturnsOriginalScheduledTime()
    {
        // Arrange: create a cron trigger that fires every minute, starting in the past
        var now = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero);
        var originalScheduledTime = new DateTimeOffset(2025, 6, 15, 10, 29, 0, TimeSpan.Zero);
        var previousFireTime = new DateTimeOffset(2025, 6, 15, 10, 28, 0, TimeSpan.Zero);

        var originalUtcNow = SystemTime.UtcNow;
        try
        {
            SystemTime.UtcNow = () => now;

            var store = new RAMJobStore { MisfireThreshold = TimeSpan.FromSeconds(5) };
            var signaler = new SampleSignaler();
            await store.Initialize(null, signaler);
            await store.SchedulerStarted();

            var job = new JobDetailImpl("testJob", "testGroup", typeof(NoOpJob)) { Durable = true };
            await store.StoreJob(job, false);

            // Build a cron trigger that fires every minute with FireAndProceed (FireOnceNow) misfire policy
            var trigger = (IOperableTrigger) TriggerBuilder.Create()
                .WithIdentity("testTrigger", "testGroup")
                .ForJob(job)
                .WithCronSchedule("0 * * * * ?", x => x.WithMisfireHandlingInstructionFireAndProceed())
                .Build();

            // Manually set trigger state to simulate a missed fire at 10:29:00
            trigger.SetPreviousFireTimeUtc(previousFireTime);
            trigger.SetNextFireTimeUtc(originalScheduledTime);

            await store.StoreTrigger(trigger, false);

            // Act: acquire triggers - this should detect the misfire (10:29:00 is > 5s in the past)
            // and call UpdateAfterMisfire which sets nextFireTimeUtc to ~now
            var acquired = await store.AcquireNextTriggers(now.AddMinutes(1), 1, TimeSpan.Zero);
            Assert.AreEqual(1, acquired.Count, "Should acquire the misfired trigger");

            // Fire the trigger
            var firedResults = await store.TriggersFired(acquired);
            Assert.AreEqual(1, firedResults.Count, "Should have one fired result");

            var bundle = firedResults.First().TriggerFiredBundle;

            // Assert: ScheduledFireTimeUtc should be the ORIGINAL scheduled time (10:29:00),
            // not the misfire-adjusted time (~10:30:00)
            Assert.IsNotNull(bundle);
            Assert.AreEqual(originalScheduledTime, bundle.ScheduledFireTimeUtc,
                "ScheduledFireTimeUtc should reflect the original scheduled time, not the misfire-adjusted time");
            Assert.AreEqual(previousFireTime, bundle.PrevFireTimeUtc,
                "PrevFireTimeUtc should be the previous fire time before this execution");
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }
    }

    [Test]
    public async Task TestScheduledFireTimeUtc_SimpleTrigger_WithMisfire_ReturnsOriginalScheduledTime()
    {
        // Arrange: create a simple trigger with FireNow misfire policy
        var now = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero);
        var originalScheduledTime = new DateTimeOffset(2025, 6, 15, 10, 29, 0, TimeSpan.Zero);

        var originalUtcNow = SystemTime.UtcNow;
        try
        {
            SystemTime.UtcNow = () => now;

            var store = new RAMJobStore { MisfireThreshold = TimeSpan.FromSeconds(5) };
            var signaler = new SampleSignaler();
            await store.Initialize(null, signaler);
            await store.SchedulerStarted();

            var job = new JobDetailImpl("testJob", "testGroup", typeof(NoOpJob)) { Durable = true };
            await store.StoreJob(job, false);

            // Build a one-shot simple trigger (RepeatCount = 0 -> FireNow misfire policy via SmartPolicy)
            var trigger = (IOperableTrigger) TriggerBuilder.Create()
                .WithIdentity("testTrigger", "testGroup")
                .ForJob(job)
                .WithSimpleSchedule(x => x.WithRepeatCount(0))
                .StartAt(originalScheduledTime)
                .Build();

            trigger.ComputeFirstFireTimeUtc(null);
            // nextFireTimeUtc should now be originalScheduledTime
            Assert.AreEqual(originalScheduledTime, trigger.GetNextFireTimeUtc());

            await store.StoreTrigger(trigger, false);

            // Act: acquire triggers - should detect misfire and apply FireNow
            var acquired = await store.AcquireNextTriggers(now.AddMinutes(1), 1, TimeSpan.Zero);
            Assert.AreEqual(1, acquired.Count, "Should acquire the misfired trigger");

            var firedResults = await store.TriggersFired(acquired);
            Assert.AreEqual(1, firedResults.Count, "Should have one fired result");

            var bundle = firedResults.First().TriggerFiredBundle;

            // Assert: ScheduledFireTimeUtc should be the ORIGINAL scheduled time
            Assert.IsNotNull(bundle);
            Assert.AreEqual(originalScheduledTime, bundle.ScheduledFireTimeUtc,
                "ScheduledFireTimeUtc should reflect the original scheduled time, not the misfire-adjusted time");
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }
    }

    /// <summary>
    /// A misfire policy that moves a trigger on to the next time of its schedule leads to a firing for that
    /// time, however soon it is. The store used to take one within 500 ms for "now", and told the job the
    /// time it had missed.
    /// </summary>
    [TestCaseSource(nameof(PoliciesThatMoveATriggerOn))]
    public async Task AMisfiredTriggerMovedOnToANearTimeReportsThatTime(IScheduleBuilder everyMinute)
    {
        DateTimeOffset missed = new DateTimeOffset(2025, 6, 15, 10, 29, 0, TimeSpan.Zero);
        DateTimeOffset next = missed.AddMinutes(1);
        DateTimeOffset now = next.AddMilliseconds(-200);

        Func<DateTimeOffset> originalUtcNow = SystemTime.UtcNow;
        try
        {
            SystemTime.UtcNow = () => now;

            RAMJobStore store = new RAMJobStore { MisfireThreshold = TimeSpan.FromSeconds(5) };
            await store.Initialize(null, new SampleSignaler());
            await store.SchedulerStarted();

            JobDetailImpl job = new JobDetailImpl("testJob", "testGroup", typeof(NoOpJob)) { Durable = true };
            await store.StoreJob(job, false);

            IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
                .WithIdentity("testTrigger", "testGroup")
                .ForJob(job)
                .StartAt(missed)
                .WithSchedule(everyMinute)
                .Build();
            trigger.SetNextFireTimeUtc(missed);
            await store.StoreTrigger(trigger, false);

            // Acquiring applies the misfire policy, which moves the trigger on, and then takes the trigger.
            IReadOnlyCollection<IOperableTrigger> acquired = await store.AcquireNextTriggers(next, 1, TimeSpan.Zero);
            IReadOnlyCollection<TriggerFiredResult> fired = await store.TriggersFired(acquired);

            fired.Should().ContainSingle().Which.TriggerFiredBundle.ScheduledFireTimeUtc.Should().Be(next);
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }
    }

    private static IEnumerable<TestCaseData> PoliciesThatMoveATriggerOn()
    {
        yield return new TestCaseData(CronScheduleBuilder.CronSchedule("0 * * * * ?").WithMisfireHandlingInstructionDoNothing())
            .SetArgDisplayNames("cron, DoNothing");
        yield return new TestCaseData(CalendarIntervalScheduleBuilder.Create().WithIntervalInMinutes(1).WithMisfireHandlingInstructionDoNothing())
            .SetArgDisplayNames("calendar interval, DoNothing");
        yield return new TestCaseData(SimpleScheduleBuilder.RepeatMinutelyForever())
            .SetArgDisplayNames("simple, SmartPolicy");
        yield return new TestCaseData(SimpleScheduleBuilder.RepeatMinutelyForever().WithMisfireHandlingInstructionNextWithRemainingCount())
            .SetArgDisplayNames("simple, NextWithRemainingCount");
        yield return new TestCaseData(SimpleScheduleBuilder.RepeatMinutelyForever().WithMisfireHandlingInstructionNextWithExistingCount())
            .SetArgDisplayNames("simple, NextWithExistingCount");
    }

    [Test]
    public async Task RescheduleNextWithExistingCount_PastStartTime_DoesNotFireImmediately()
    {
        // Regression test for #3096: a trigger with a start time in the past and the
        // RescheduleNextWithExistingCount misfire policy must not fire immediately on
        // scheduler start, even when 'now' is just after one of the scheduled fire
        // times (within the misfire threshold window). Misfire handling must
        // reschedule to the next scheduled time strictly after 'now'.
        var startTime = new DateTimeOffset(2025, 6, 15, 9, 0, 0, TimeSpan.Zero);
        // 30 seconds after the 10:30:00 occurrence, within the 60s misfire threshold
        var now = new DateTimeOffset(2025, 6, 15, 10, 30, 30, TimeSpan.Zero);

        var originalUtcNow = SystemTime.UtcNow;
        try
        {
            SystemTime.UtcNow = () => now;

            var store = new RAMJobStore { MisfireThreshold = TimeSpan.FromSeconds(60) };
            var signaler = new SampleSignaler();
            await store.Initialize(null, signaler);
            await store.SchedulerStarted();

            var job = new JobDetailImpl("testJob", "testGroup", typeof(NoOpJob)) { Durable = true };
            await store.StoreJob(job, false);

            var trigger = (IOperableTrigger) TriggerBuilder.Create()
                .WithIdentity("testTrigger", "testGroup")
                .ForJob(job)
                .StartAt(startTime)
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(5)
                    .RepeatForever()
                    .WithMisfireHandlingInstructionNextWithExistingCount())
                .Build();

            trigger.ComputeFirstFireTimeUtc(null);
            await store.StoreTrigger(trigger, false);

            // Act: acquiring triggers due by 'now' applies the misfire handling
            var acquired = await store.AcquireNextTriggers(now, 1, TimeSpan.Zero);

            // Assert: nothing is due now; the trigger was rescheduled to 10:35:00
            Assert.AreEqual(0, acquired.Count,
                "Trigger must not fire immediately after misfire handling (#3096)");

            var stored = await store.RetrieveTrigger(trigger.Key);
            Assert.IsNotNull(stored);
            Assert.AreEqual(new DateTimeOffset(2025, 6, 15, 10, 35, 0, TimeSpan.Zero), stored.GetNextFireTimeUtc(),
                "Trigger should be rescheduled to the next scheduled time strictly after now");
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }
    }

    [Test]
    public async Task TestScheduledFireTimeUtc_NoMisfire_ReturnsScheduledTime()
    {
        // Arrange: trigger fires on time (no misfire)
        var scheduledTime = DateTimeOffset.UtcNow.AddMinutes(1);

        var trigger = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group,
            scheduledTime, scheduledTime.AddHours(1), 2, TimeSpan.FromMinutes(30));
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);

        // Act: acquire at the scheduled time (no misfire)
        var acquired = await fJobStore.AcquireNextTriggers(scheduledTime.AddSeconds(1), 1, TimeSpan.Zero);
        Assert.AreEqual(1, acquired.Count);

        var firedResults = await fJobStore.TriggersFired(acquired);
        Assert.AreEqual(1, firedResults.Count);

        var bundle = firedResults.First().TriggerFiredBundle;

        // Assert: ScheduledFireTimeUtc should be the scheduled time
        Assert.IsNotNull(bundle);
        Assert.AreEqual(scheduledTime, bundle.ScheduledFireTimeUtc,
            "ScheduledFireTimeUtc should match the trigger's scheduled fire time when no misfire occurred");
    }

    /// <summary>
    /// Regression test for #1386: TriggersFired must return a result entry for every input trigger,
    /// using a null bundle for skipped triggers, so that QuartzSchedulerThread can correlate
    /// results by index position.
    /// </summary>
    [Test]
    public async Task TriggersFired_DeletedTrigger_ReturnsNullBundleInsteadOfSkipping()
    {
        DateTimeOffset d = DateTimeOffset.UtcNow;

        IOperableTrigger trigger1 = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger2 = new SimpleTriggerImpl("trigger2", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger3 = new SimpleTriggerImpl("trigger3", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);
        trigger3.ComputeFirstFireTimeUtc(null);

        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);
        await fJobStore.StoreTrigger(trigger3, false);

        // Acquire all three triggers
        DateTimeOffset firstFireTime = trigger1.GetNextFireTimeUtc()!.Value;
        var acquired = await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 3, TimeSpan.Zero);
        Assert.AreEqual(3, acquired.Count, "Should acquire all 3 triggers");

        // Delete trigger2 between acquire and fire — simulates the race condition
        Assert.IsTrue(await fJobStore.RemoveTrigger(trigger2.Key), "trigger2 should be removed");

        // Fire all acquired triggers
        var results = await fJobStore.TriggersFired(acquired.ToList());

        // Result count must match input count for correct index correlation
        Assert.AreEqual(3, results.Count,
            "TriggersFired must return one result per input trigger to maintain index alignment with QuartzSchedulerThread");

        var resultList = results.ToList();

        // trigger1 and trigger3 should have non-null bundles
        Assert.IsNotNull(resultList[0].TriggerFiredBundle, "trigger1 should have fired successfully");
        Assert.IsNotNull(resultList[2].TriggerFiredBundle, "trigger3 should have fired successfully");

        // trigger2 (deleted) should have a null bundle
        Assert.IsNull(resultList[1].TriggerFiredBundle,
            "Deleted trigger should produce a null bundle, not be omitted from results");
    }

    /// <summary>
    /// Regression test for #3294: the dashboard's reschedule wrote CALENDAR_NAME='' instead of NULL.
    /// The store gates its calendar lookup on a non-null name, so the empty string passed the gate,
    /// resolved to no calendar, and the trigger silently never fired again.
    /// </summary>
    [Test]
    public async Task TriggersFired_BlankCalendarName_StillProducesABundle()
    {
        DateTimeOffset d = DateTimeOffset.UtcNow;

        IOperableTrigger trigger = new SimpleTriggerImpl("blankCalendarTrigger", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        trigger.CalendarName = "";
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);

        IOperableTrigger stored = await fJobStore.RetrieveTrigger(trigger.Key);
        stored.CalendarName.Should().BeNull("a blank name is stored as no calendar, so nothing is ever looked up for it");

        DateTimeOffset firstFireTime = trigger.GetNextFireTimeUtc()!.Value;
        var acquired = await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 1, TimeSpan.Zero);
        acquired.Should().HaveCount(1);

        var fired = await fJobStore.TriggersFired(acquired.ToList());

        fired.Should().HaveCount(1);
        fired.First().TriggerFiredBundle.Should().NotBeNull(
            "a trigger with no calendar has to fire; naming the empty string is naming no calendar");
    }

    /// <summary>
    /// Regression test for #1386: TriggersFired returns null bundle for triggers
    /// that changed state (e.g., paused) between acquire and fire.
    /// </summary>
    [Test]
    public async Task TriggersFired_PausedTrigger_ReturnsNullBundleInsteadOfSkipping()
    {
        DateTimeOffset d = DateTimeOffset.UtcNow;

        IOperableTrigger trigger1 = new SimpleTriggerImpl("trigger1", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));
        IOperableTrigger trigger2 = new SimpleTriggerImpl("trigger2", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, d.AddSeconds(1), d.AddSeconds(200), 2, TimeSpan.FromSeconds(2));

        trigger1.ComputeFirstFireTimeUtc(null);
        trigger2.ComputeFirstFireTimeUtc(null);

        await fJobStore.StoreTrigger(trigger1, false);
        await fJobStore.StoreTrigger(trigger2, false);

        // Acquire both triggers
        DateTimeOffset firstFireTime = trigger1.GetNextFireTimeUtc()!.Value;
        var acquired = await fJobStore.AcquireNextTriggers(firstFireTime.AddSeconds(10), 2, TimeSpan.Zero);
        Assert.AreEqual(2, acquired.Count);

        // Pause trigger2's group between acquire and fire
        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals("triggerGroup1"));

        // Fire all acquired triggers
        var results = await fJobStore.TriggersFired(acquired.ToList());

        // Both triggers should have entries — paused ones get null bundles
        Assert.AreEqual(2, results.Count,
            "TriggersFired must return one result per input trigger even when some are paused");

        var resultList = results.ToList();
        Assert.IsNull(resultList[0].TriggerFiredBundle, "paused trigger1 should have null bundle");
        Assert.IsNull(resultList[1].TriggerFiredBundle, "paused trigger2 should have null bundle");
    }

    [Test]
    public async Task TestStoreJobsAndTriggersReplace_SwitchFromSimpleToCronTrigger()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>()
            .WithIdentity("job-switch", "group1")
            .StoreDurably(true)
            .Build();

        IOperableTrigger simpleTrigger = new SimpleTriggerImpl("trigger-switch", "group1", job.Key.Name, job.Key.Group, DateTimeOffset.UtcNow.AddSeconds(30), null, -1, TimeSpan.FromSeconds(30));
        simpleTrigger.ComputeFirstFireTimeUtc(null);

        await fJobStore.StoreJobAndTrigger(job, simpleTrigger);

        var stored = await fJobStore.RetrieveTrigger(new TriggerKey("trigger-switch", "group1"));
        Assert.That(stored, Is.InstanceOf<ISimpleTrigger>(), "Initial trigger should be a SimpleTrigger");

        // Now replace with a cron trigger using the same trigger key
        var cronTrigger = new CronTriggerImpl("trigger-switch", "group1", job.Key.Name, job.Key.Group, "0 0 * * * ?");
        cronTrigger.ComputeFirstFireTimeUtc(null);

        var triggersAndJobs = new Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>>
        {
            [job] = new[] { (ITrigger) cronTrigger }
        };

        await fJobStore.StoreJobsAndTriggers(triggersAndJobs, replace: true);

        var updated = await fJobStore.RetrieveTrigger(new TriggerKey("trigger-switch", "group1"));
        Assert.That(updated, Is.InstanceOf<ICronTrigger>(), "Trigger should have been replaced with a CronTrigger");
    }

    /// <summary>
    /// A non-equality matcher pauses several groups at once, and the store has to remember each of
    /// them by name. It used to record the matcher's own text instead, so the HashSet accepted it
    /// once and refused it for every later match: only the first group was really paused, and the
    /// pattern itself leaked out of GetPausedTriggerGroups as though it were a group.
    /// </summary>
    [Test]
    public async Task PauseTriggers_WithPrefixMatcher_PausesEveryMatchingGroup()
    {
        await StoreTriggerInGroup("t-alpha", "reports-daily");
        await StoreTriggerInGroup("t-beta", "reports-weekly");
        await StoreTriggerInGroup("t-other", "maintenance");

        var paused = await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("reports-"));

        paused.Should().BeEquivalentTo(new[] { "reports-daily", "reports-weekly" },
            "both groups match the prefix, so both are reported paused");

        (await fJobStore.GetTriggerState(new TriggerKey("t-alpha", "reports-daily"))).Should().Be(TriggerState.Paused);
        (await fJobStore.GetTriggerState(new TriggerKey("t-beta", "reports-weekly"))).Should().Be(TriggerState.Paused,
            "the second matching group was the one the shared HashSet entry used to swallow");
        (await fJobStore.GetTriggerState(new TriggerKey("t-other", "maintenance"))).Should().Be(TriggerState.Normal);

        var pausedGroups = await fJobStore.GetPausedTriggerGroups();
        pausedGroups.Should().BeEquivalentTo(new[] { "reports-daily", "reports-weekly" },
            "the groups that matched are what is remembered; a pattern is not a group");
        pausedGroups.Should().NotContain("reports-", "the matcher's text is not the name of any group");
    }

    /// <summary>
    /// The whole point of remembering a paused group is that triggers added to it later are born
    /// paused. That only works for the groups that were actually recorded.
    /// </summary>
    [Test]
    public async Task PauseTriggers_WithPrefixMatcher_TriggerAddedAfterwardsIsBornPaused()
    {
        await StoreTriggerInGroup("t-alpha", "reports-daily");
        await StoreTriggerInGroup("t-beta", "reports-weekly");

        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("reports-"));

        await StoreTriggerInGroup("t-late", "reports-weekly");

        (await fJobStore.GetTriggerState(new TriggerKey("t-late", "reports-weekly"))).Should().Be(TriggerState.Paused,
            "the group is paused, so a trigger stored into it afterwards is paused too");
    }

    /// <summary>
    /// The removal of the paused groups sat inside the equality branch, so a prefix pause could
    /// never be undone by the matcher that made it: the triggers resumed, the group stayed
    /// remembered as paused, and anything stored into it afterwards came back paused.
    /// </summary>
    [Test]
    public async Task ResumeTriggers_WithPrefixMatcher_ForgetsEveryMatchingGroup()
    {
        await StoreTriggerInGroup("t-alpha", "reports-daily");
        await StoreTriggerInGroup("t-beta", "reports-weekly");
        await StoreTriggerInGroup("t-other", "maintenance");

        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("reports-"));
        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals("maintenance"));

        await fJobStore.ResumeTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("reports-"));

        (await fJobStore.GetTriggerState(new TriggerKey("t-alpha", "reports-daily"))).Should().Be(TriggerState.Normal);
        (await fJobStore.GetTriggerState(new TriggerKey("t-beta", "reports-weekly"))).Should().Be(TriggerState.Normal);

        (await fJobStore.GetPausedTriggerGroups()).Should().BeEquivalentTo(new[] { "maintenance" },
            "the prefix resume forgets exactly the groups it matches, and leaves the others alone");

        await StoreTriggerInGroup("t-late", "reports-weekly");
        (await fJobStore.GetTriggerState(new TriggerKey("t-late", "reports-weekly"))).Should().Be(TriggerState.Normal,
            "the group is no longer paused, so a trigger stored into it now runs");
    }

    [Test]
    public async Task ResumingAPausedTriggerGroupThatHoldsNothingAnswersTheGroup()
    {
        GroupMatcher<TriggerKey> empty = GroupMatcher<TriggerKey>.GroupEquals("tg-empty");
        await StoreTriggerInGroup("held", "tg-held");

        await fJobStore.PauseTriggers(empty);
        (await fJobStore.ResumeTriggers(empty)).Should().Equal(["tg-empty"], "the pause was reported, so lifting it is too");
        (await fJobStore.ResumeTriggers(empty)).Should().BeEmpty("nothing is paused or stored under that name any more");

        await fJobStore.PauseTriggers(empty);
        (await fJobStore.ResumeTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("tg-")))
            .Should().BeEquivalentTo(["tg-empty", "tg-held"]);
    }

    [Test]
    public async Task ResumingAJobGroupWhoseJobWasPausedOnItsOwnAnswersTheGroup()
    {
        IJobDetail job = await StorePauseJob("reports");
        TriggerKey key = await ScheduleInPauseGroup("nightly", job);
        await fJobStore.PauseJob(job.Key);

        (await fJobStore.ResumeJobs(GroupMatcher<JobKey>.GroupEquals(PauseGroup))).Should().Equal([PauseGroup]);
        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Normal);
    }

    /// <summary>
    /// #4331. A group pause paused the members of a group only when the call newly recorded the group,
    /// so a trigger resumed on its own inside a paused group kept firing through a second group pause,
    /// and the group was left out of the answer, so no <c>TriggersPaused</c> was raised for it. The
    /// ADO.NET store pauses every member and answers every matched group.
    /// </summary>
    [Test]
    public async Task PausingAPausedTriggerGroupAgainPausesATriggerResumedOnItsOwn()
    {
        TriggerKey resumed = await ScheduleInPauseGroup("resumed");
        TriggerKey stayed = await ScheduleInPauseGroup("stayed");

        (await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals(PauseGroup))).Should().Equal([PauseGroup]);
        await fJobStore.ResumeTrigger(resumed);
        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Normal);

        IReadOnlyCollection<string> again = await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals(PauseGroup));

        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Paused,
            "a group pause pauses every trigger in the group, whether or not the group was paused already");
        (await fJobStore.GetTriggerState(stayed)).Should().Be(TriggerState.Paused);
        again.Should().Equal([PauseGroup], "a group that was paused already is still a group this call matched and paused");
    }

    [Test]
    public async Task PausingAPausedJobGroupAgainPausesAJobResumedOnItsOwn()
    {
        IJobDetail resumedJob = await StorePauseJob("resumed");
        IJobDetail stayedJob = await StorePauseJob("stayed");
        TriggerKey resumed = await ScheduleInPauseGroup("resumed", resumedJob);
        TriggerKey stayed = await ScheduleInPauseGroup("stayed", stayedJob);

        (await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(PauseGroup))).Should().Equal([PauseGroup]);
        await fJobStore.ResumeJob(resumedJob.Key);
        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Normal);

        IReadOnlyCollection<string> again = await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals(PauseGroup));

        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Paused,
            "a group pause pauses every job in the group, whether or not the group was paused already");
        (await fJobStore.GetTriggerState(stayed)).Should().Be(TriggerState.Paused);
        again.Should().Equal([PauseGroup], "a group that was paused already is still a group this call matched and paused");
    }

    [Test]
    public async Task APatternTriggerGroupPauseOverAPausedGroupAndANewOnePausesBothAndAnswersBoth()
    {
        TriggerKey resumed = await ScheduleInPauseGroup("resumed", group: "batch-old");
        TriggerKey fresh = await ScheduleInPauseGroup("fresh", group: "batch-new");

        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals("batch-old"));
        await fJobStore.ResumeTrigger(resumed);

        IReadOnlyCollection<string> paused = await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupStartsWith("batch-"));

        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Paused,
            "the pattern matched the group that was paused already, so its triggers are paused again");
        (await fJobStore.GetTriggerState(fresh)).Should().Be(TriggerState.Paused);
        paused.Should().BeEquivalentTo(["batch-old", "batch-new"],
            "the answer is every group the pattern matched, the one that was paused already included");
    }

    [Test]
    public async Task APatternJobGroupPauseOverAPausedGroupAndANewOnePausesBothAndAnswersBoth()
    {
        IJobDetail resumedJob = JobBuilder.Create<NoOpJob>().WithIdentity("resumed", "batch-old").StoreDurably().Build();
        IJobDetail freshJob = JobBuilder.Create<NoOpJob>().WithIdentity("fresh", "batch-new").StoreDurably().Build();
        await fJobStore.StoreJob(resumedJob, false);
        await fJobStore.StoreJob(freshJob, false);
        TriggerKey resumed = await ScheduleInPauseGroup("resumed", resumedJob);
        TriggerKey fresh = await ScheduleInPauseGroup("fresh", freshJob);

        await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupEquals("batch-old"));
        await fJobStore.ResumeJob(resumedJob.Key);

        IReadOnlyCollection<string> paused = await fJobStore.PauseJobs(GroupMatcher<JobKey>.GroupStartsWith("batch-"));

        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Paused,
            "the pattern matched the group that was paused already, so its jobs are paused again");
        (await fJobStore.GetTriggerState(fresh)).Should().Be(TriggerState.Paused);
        paused.Should().BeEquivalentTo(["batch-old", "batch-new"],
            "the answer is every group the pattern matched, the one that was paused already included");
    }

    [Test]
    public async Task PauseAllPausesATriggerResumedOnItsOwnInsideAPausedGroup()
    {
        TriggerKey resumed = await ScheduleInPauseGroup("resumed");
        TriggerKey stayed = await ScheduleInPauseGroup("stayed");

        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals(PauseGroup));
        await fJobStore.ResumeTrigger(resumed);

        await fJobStore.PauseAll();

        (await fJobStore.GetTriggerState(resumed)).Should().Be(TriggerState.Paused,
            "pause-all pauses every trigger, including one in a group that was paused already");
        (await fJobStore.GetTriggerState(stayed)).Should().Be(TriggerState.Paused);
    }

    /// <summary>
    /// The leak #3507 reported. A firing can be abandoned between the store committing it and the job
    /// running - a job listener that fails, a veto, a scheduler shutting down - and the run shell hands
    /// such a firing back with no instruction, which settles nothing about the schedule. For a trigger
    /// that can fire again that is right; for one <see cref="IJobStore.TriggersFired" /> already advanced
    /// past its last firing it left a trigger that waits forever, never fired and never removed, and that
    /// an operator still reads as about to fire.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteWithNoInstructionRemovesATriggerThatCannotFireAgain()
    {
        JobDetailImpl job = new JobDetailImpl("spentJob", "jobGroup1", typeof(NoOpJob));
        job.Durable = false;
        await fJobStore.StoreJob(job, false);

        DateTimeOffset fireAt = DateTimeOffset.UtcNow.AddSeconds(30);
        IOperableTrigger trigger = new SimpleTriggerImpl("once", "triggerGroup1", job.Name, job.Group, fireAt, null, 0, TimeSpan.Zero);
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);

        var acquired = await fJobStore.AcquireNextTriggers(fireAt.AddSeconds(10), 1, TimeSpan.Zero);
        acquired.Should().HaveCount(1);

        var fired = await fJobStore.TriggersFired(acquired);
        TriggerFiredBundle bundle = fired.First().TriggerFiredBundle;
        bundle.Should().NotBeNull();
        bundle.Trigger.GetNextFireTimeUtc().Should().BeNull("the firing that was committed was this trigger's last");

        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await fJobStore.RetrieveTrigger(trigger.Key)).Should().BeNull(
            "the trigger's only firing is over, however badly it went, so nothing is left to keep");
        (await fJobStore.GetTriggerState(trigger.Key)).Should().Be(TriggerState.None,
            "a trigger with no fire time left in it must not be reported to an operator as one about to fire");
        (await fJobStore.RetrieveJob(job.Key)).Should().BeNull(
            "the job is not durable and its only trigger is gone, which is where DeleteTrigger sends it too");
    }

    /// <summary>
    /// The other half of the same branch: no instruction settles nothing, so a trigger that still has a
    /// firing ahead of it is left exactly as it was.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteWithNoInstructionLeavesATriggerThatCanFireAgain()
    {
        DateTimeOffset fireAt = DateTimeOffset.UtcNow.AddSeconds(30);
        IOperableTrigger trigger = new SimpleTriggerImpl("repeating", "triggerGroup1", fJobDetail.Name, fJobDetail.Group, fireAt, null, SimpleTriggerImpl.RepeatIndefinitely, TimeSpan.FromMinutes(5));
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);

        var acquired = await fJobStore.AcquireNextTriggers(fireAt.AddSeconds(10), 1, TimeSpan.Zero);
        var fired = await fJobStore.TriggersFired(acquired);
        TriggerFiredBundle bundle = fired.First().TriggerFiredBundle;
        bundle.Trigger.GetNextFireTimeUtc().Should().NotBeNull("the trigger repeats, so the firing was not its last");

        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await fJobStore.RetrieveTrigger(trigger.Key)).Should().NotBeNull(
            "an abandoned firing says nothing about a schedule that still has firings in it");
        (await fJobStore.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);
    }

    /// <summary>
    /// #3463. A trigger blocked behind a <see cref="DisallowConcurrentExecutionAttribute" /> job cannot
    /// be acquired and is not swept, so however late it gets while it waits, the completion that
    /// unblocks it is the first thing that can settle the debt. The ADO store settles it there, in
    /// <c>RecoverUnblockedMisfires</c> and in the same transaction; this store put the trigger back in
    /// the queue and did nothing else, so until the next acquisition a caller read it with the fire time
    /// it had already missed.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteAppliesTheMisfirePolicyOfATriggerItUnblocks()
    {
        JobDetailImpl job = new JobDetailImpl("blockingJob", "jobGroup1", typeof(DisallowConcurrentNoOpJob));
        job.Durable = true;
        await fJobStore.StoreJob(job, false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TriggerFiredBundle bundle = await FireTriggerOf(job, now);

        // Stored while the job is blocked, so the store takes it in blocked and never offers it for
        // acquisition - which is precisely why nothing but this completion can notice it going overdue.
        IOperableTrigger overdue = new SimpleTriggerImpl("overdue", "triggerGroup1", job.Name, job.Group, now.AddHours(-1), null, 0, TimeSpan.Zero);
        overdue.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(overdue, false);
        (await fJobStore.GetTriggerState(overdue.Key)).Should().Be(TriggerState.Blocked);

        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        fSignaler.fMisfireCount.Should().Be(1,
            "the misfire is the trigger's, and the moment it stops being blocked is the moment it can be settled");
        (await fJobStore.GetTriggerState(overdue.Key)).Should().Be(TriggerState.Normal);
        (await fJobStore.RetrieveTrigger(overdue.Key)).GetNextFireTimeUtc().Should().BeOnOrAfter(now,
            "a one-shot trigger's smart policy is to fire now, so what a caller reads must be a fire time still ahead of it and not the one it missed");
    }

    /// <summary>
    /// The other half of the policy: a trigger the misfire leaves with nothing to fire is removed rather
    /// than left as a Complete entry <c>RetrieveTrigger</c> would keep handing back, which is what the
    /// ADO store does with such a row.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteRemovesAnUnblockedTriggerTheMisfirePolicyFinishes()
    {
        JobDetailImpl job = new JobDetailImpl("blockingJob", "jobGroup1", typeof(DisallowConcurrentNoOpJob));
        job.Durable = true;
        await fJobStore.StoreJob(job, false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TriggerFiredBundle bundle = await FireTriggerOf(job, now);

        IOperableTrigger overdue = new SimpleTriggerImpl("overdue", "triggerGroup1", job.Name, job.Group, now.AddHours(-1), null, 0, TimeSpan.Zero);
        overdue.MisfireInstruction = MisfireInstruction.SimpleTrigger.RescheduleNextWithExistingCount;
        overdue.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(overdue, false);

        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await fJobStore.RetrieveTrigger(overdue.Key)).Should().BeNull(
            "the policy said to take the next firing and there is none, so the trigger is finished and nothing is left to hand back");
        (await fJobStore.GetTriggerState(overdue.Key)).Should().Be(TriggerState.None);
    }

    /// <summary>
    /// A paused trigger accrues no misfire - pausing is a decision not to fire, and resuming is what
    /// settles the debt - so unblocking one is a state change and nothing more.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteAppliesNoMisfirePolicyToATriggerThatIsAlsoPaused()
    {
        JobDetailImpl job = new JobDetailImpl("blockingJob", "jobGroup1", typeof(DisallowConcurrentNoOpJob));
        job.Durable = true;
        await fJobStore.StoreJob(job, false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TriggerFiredBundle bundle = await FireTriggerOf(job, now);

        IOperableTrigger overdue = new SimpleTriggerImpl("overdue", "triggerGroup1", job.Name, job.Group, now.AddHours(-1), null, 0, TimeSpan.Zero);
        overdue.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(overdue, false);
        await fJobStore.PauseTrigger(overdue.Key);
        (await fJobStore.GetTriggerState(overdue.Key)).Should().Be(TriggerState.Paused);

        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        fSignaler.fMisfireCount.Should().Be(0, "a paused trigger has missed nothing it was going to fire");
        (await fJobStore.GetTriggerState(overdue.Key)).Should().Be(TriggerState.Paused,
            "unblocking leaves the pause where it was, for the resume to lift");
    }

    /// <summary>
    /// Pausing wrote Paused over every state but Complete, so a trigger that had failed into Error lost
    /// that state the moment its group, its job or the trigger itself was paused: the failure vanished
    /// from every listing, and <see cref="IJobStore.ResetTriggerFromErrorState" /> had nothing left to
    /// reset. The ADO store only writes PAUSED over WAITING and ACQUIRED, and PAUSED_BLOCKED over
    /// BLOCKED, and this store now names the same pausable set.
    /// </summary>
    [Test]
    public async Task PausingATriggerInErrorLeavesTheErrorWhereItIs()
    {
        TriggerKey key = await StoreAndFailATrigger("failing");

        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Error);

        await fJobStore.PauseTrigger(key);
        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Error,
            "a trigger in error is a failure somebody has to see, not something a pause may quietly clear");

        await fJobStore.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals(key.Group));
        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Error,
            "pausing the group the trigger is in is the way the error used to disappear");

        await fJobStore.ResetTriggerFromErrorState(key);
        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Paused,
            "the group is paused, so the trigger comes out of error into the pause rather than past it");
    }

    /// <summary>
    /// The pausable set is named rather than excluded one state at a time, so the states that are
    /// pausable have to keep pausing.
    /// </summary>
    [Test]
    public async Task PausingAWaitingTriggerStillPausesIt()
    {
        await StoreTriggerInGroup("waiting", "triggerGroup1");
        TriggerKey key = new TriggerKey("waiting", "triggerGroup1");

        await fJobStore.PauseTrigger(key);

        (await fJobStore.GetTriggerState(key)).Should().Be(TriggerState.Paused);
    }

    /// <summary>
    /// Stores a repeating trigger, fires it and completes the firing in error, which is the only way a
    /// store gets a trigger into <see cref="TriggerState.Error" />.
    /// </summary>
    private async Task<TriggerKey> StoreAndFailATrigger(string name)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IOperableTrigger trigger = new SimpleTriggerImpl(name, "triggerGroup1", fJobDetail.Name, fJobDetail.Group, now.AddSeconds(30), null, SimpleTriggerImpl.RepeatIndefinitely, TimeSpan.FromMinutes(5));
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);

        var acquired = await fJobStore.AcquireNextTriggers(now.AddSeconds(60), 1, TimeSpan.Zero);
        acquired.Should().HaveCount(1);

        var fired = await fJobStore.TriggersFired(acquired);
        TriggerFiredBundle bundle = fired.First().TriggerFiredBundle;
        await fJobStore.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.SetTriggerError);

        return trigger.Key;
    }

    /// <summary>
    /// Fires one trigger of the given job and hands back the bundle, which is what leaves a
    /// <see cref="DisallowConcurrentExecutionAttribute" /> job blocked.
    /// </summary>
    private async Task<TriggerFiredBundle> FireTriggerOf(IJobDetail job, DateTimeOffset now)
    {
        IOperableTrigger running = new SimpleTriggerImpl("running", "triggerGroup1", job.Key.Name, job.Key.Group, now.AddSeconds(30), null, 0, TimeSpan.Zero);
        running.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(running, false);

        var acquired = await fJobStore.AcquireNextTriggers(now.AddSeconds(60), 1, TimeSpan.Zero);
        acquired.Should().HaveCount(1);

        var fired = await fJobStore.TriggersFired(acquired);
        TriggerFiredBundle bundle = fired.First().TriggerFiredBundle;
        bundle.Should().NotBeNull();
        return bundle;
    }

    private Task StoreTriggerInGroup(string name, string group)
    {
        IOperableTrigger trigger = new SimpleTriggerImpl(
            name, group, fJobDetail.Name, fJobDetail.Group,
            DateTimeOffset.UtcNow.AddSeconds(30), null, -1, TimeSpan.FromSeconds(30));
        trigger.ComputeFirstFireTimeUtc(null);
        return fJobStore.StoreTrigger(trigger, false);
    }

    private const string PauseGroup = "pauses";

    private async Task<IJobDetail> StorePauseJob(string name)
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(name, PauseGroup).StoreDurably().Build();
        await fJobStore.StoreJob(job, false);
        return job;
    }

    /// <summary>
    /// Stores a job of its own and a trigger for it in <paramref name="group" />.
    /// </summary>
    private async Task<TriggerKey> ScheduleInPauseGroup(string name, string group = PauseGroup)
    {
        IJobDetail job = await StorePauseJob("job-" + name + "-" + group);
        return await ScheduleInPauseGroup(name, job, group);
    }

    /// <summary>
    /// A year out, so nothing here is due while the test reads the trigger's state.
    /// </summary>
    private async Task<TriggerKey> ScheduleInPauseGroup(string name, IJobDetail job, string group = PauseGroup)
    {
        IOperableTrigger trigger = new SimpleTriggerImpl(
            name, group, job.Key.Name, job.Key.Group,
            DateTimeOffset.UtcNow.AddYears(1), null, -1, TimeSpan.FromHours(1));
        trigger.ComputeFirstFireTimeUtc(null);
        await fJobStore.StoreTrigger(trigger, false);
        return trigger.Key;
    }

    [DisallowConcurrentExecution]
    private class DisallowConcurrentNoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            return Task.CompletedTask;
        }
    }

    public class SampleSignaler : ISchedulerSignaler
    {
        internal int fMisfireCount;

        public Task NotifyTriggerListenersMisfired(
            ITrigger trigger, 
            CancellationToken cancellationToken = default)
        {
            fMisfireCount++;
            return Task.FromResult(true);
        }

        public Task NotifySchedulerListenersFinalized(
            ITrigger trigger, 
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public void SignalSchedulingChange(
            DateTimeOffset? candidateNewNextFireTimeUtc, 
            CancellationToken cancellationToken = default)
        {
        }

        public Task NotifySchedulerListenersError(
            string message,
            SchedulerException jpe, 
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task NotifySchedulerListenersJobDeleted(
            JobKey jobKey, 
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }
    }
}