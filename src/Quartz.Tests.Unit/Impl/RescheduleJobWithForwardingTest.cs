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

using FakeItEasy;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// <see cref="IScheduler.RescheduleJobWith" /> and <see cref="IJobStore.ReplaceTriggerWith" /> where they are not
/// the store itself (#4581): the default interface members an implementation of an earlier 4.x runs, and the
/// types that hand them on.
/// </summary>
public sealed class RescheduleJobWithForwardingTest
{
    private static readonly TriggerKey triggerKey = new("nightly", "reports");
    private static readonly TriggerKey renamed = new("nightly-2", "reports");
    private static readonly JobKey jobKey = new("export", "reports");
    private static readonly DateTimeOffset firstFire = new(2031, 6, 18, 2, 30, 0, TimeSpan.Zero);
    private static readonly PauseInfo record = new("quarter close", "finance", new DateTimeOffset(2031, 3, 31, 18, 0, 0, TimeSpan.Zero));

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The scheduler's default
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ASchedulerOfAnEarlier4xKeepsThePauseInSeparateCalls()
    {
        IScheduler scheduler = SchedulerOfAnEarlier4x(TriggerState.Paused);
        ITrigger replacement = Replacement(renamed);

        (await scheduler.RescheduleJobWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause)).Should().Be(firstFire);

        A.CallTo(() => scheduler.RescheduleJob(triggerKey, replacement, A<CancellationToken>._)).MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => scheduler.PauseTriggerWith(
                renamed,
                A<PauseDetails?>.That.Matches(d => d != null && d.Reason == "quarter close" && d.RequestedBy == "finance"),
                A<CancellationToken>._)).MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task ASchedulerOfAnEarlier4xDoesNotPauseWhatWasNotPaused()
    {
        IScheduler scheduler = SchedulerOfAnEarlier4x(TriggerState.Normal);

        await scheduler.RescheduleJobWith(triggerKey, Replacement(triggerKey), RescheduleJobOptions.KeepingPause);

        A.CallTo(() => scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.GetTriggerPause(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task ASchedulerOfAnEarlier4xPausesNothingWhenThereWasNothingToReplace()
    {
        IScheduler scheduler = SchedulerOfAnEarlier4x(TriggerState.Paused);
        A.CallTo(() => scheduler.RescheduleJob(A<TriggerKey>._, A<ITrigger>._, A<CancellationToken>._)).Returns((DateTimeOffset?) null);

        (await scheduler.RescheduleJobWith(triggerKey, Replacement(triggerKey), RescheduleJobOptions.KeepingPause)).Should().BeNull();

        A.CallTo(() => scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task ASchedulerOfAnEarlier4xPausesWithTheOptionsOwnPauseWithoutReading()
    {
        IScheduler scheduler = SchedulerOfAnEarlier4x(TriggerState.Paused);

        await scheduler.RescheduleJobWith(triggerKey, Replacement(triggerKey), new RescheduleJobOptions { KeepPause = true, PauseReason = "under review" });

        A.CallTo(() => scheduler.GetTriggerState(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseTriggerWith(triggerKey, A<PauseDetails?>.That.Matches(d => d != null && d.Reason == "under review"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task DefaultOptionsAreRescheduleJob()
    {
        IScheduler scheduler = SchedulerOfAnEarlier4x(TriggerState.Paused);

        await scheduler.RescheduleJobWith(triggerKey, Replacement(triggerKey), default);

        A.CallTo(() => scheduler.RescheduleJob(triggerKey, A<ITrigger>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.GetTriggerState(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The store's default
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AStoreOfAnEarlier4xKeepsThePauseInSeparateCalls()
    {
        IJobStore store = StoreOfAnEarlier4x(TriggerState.Paused);
        IOperableTrigger replacement = Replacement(renamed);

        (await store.ReplaceTriggerWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        A.CallTo(() => store.ReplaceTrigger(triggerKey, replacement, A<CancellationToken>._)).MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => store.PauseTriggerWith(
                renamed,
                A<PauseDetails?>.That.Matches(d => d != null && d.Reason == "quarter close" && d.RequestedBy == "finance"),
                A<CancellationToken>._)).MustHaveHappenedOnceExactly());
    }

    [Test]
    public async Task AStoreOfAnEarlier4xDoesNotPauseWhatWasNotPausedOrNotReplaced()
    {
        IJobStore store = StoreOfAnEarlier4x(TriggerState.Normal);
        await store.ReplaceTriggerWith(triggerKey, Replacement(triggerKey), RescheduleJobOptions.KeepingPause);

        IJobStore emptied = StoreOfAnEarlier4x(TriggerState.Paused);
        A.CallTo(() => emptied.ReplaceTrigger(A<TriggerKey>._, A<IOperableTrigger>._, A<CancellationToken>._)).Returns(false);
        (await emptied.ReplaceTriggerWith(triggerKey, Replacement(triggerKey), new RescheduleJobOptions { Paused = true })).Should().BeFalse();

        A.CallTo(() => store.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => emptied.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task AStoreGivenOptionsThatSayNothingIsReplaceTrigger()
    {
        IJobStore store = StoreOfAnEarlier4x(TriggerState.Paused);

        await store.ReplaceTriggerWith(triggerKey, Replacement(triggerKey), default);

        A.CallTo(() => store.ReplaceTrigger(triggerKey, A<IOperableTrigger>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => store.GetTriggerState(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The types that hand it on
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ADelegatingSchedulerHandsItOnWithItsOptions()
    {
        IScheduler inner = A.Fake<IScheduler>();
        ITrigger replacement = Replacement(triggerKey);
        A.CallTo(() => inner.RescheduleJobWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause, A<CancellationToken>._)).Returns(firstFire);

        (await new DelegatingScheduler(inner).RescheduleJobWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause)).Should().Be(firstFire);

        A.CallTo(() => inner.RescheduleJob(A<TriggerKey>._, A<ITrigger>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task ADeferredSchedulerHandsItToTheSchedulerItResolves()
    {
        IScheduler inner = A.Fake<IScheduler>();
        ITrigger replacement = Replacement(triggerKey);
        A.CallTo(() => inner.RescheduleJobWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause, A<CancellationToken>._)).Returns(firstFire);
        ISchedulerFactory factory = A.Fake<ISchedulerFactory>();
        A.CallTo(() => factory.GetScheduler(A<CancellationToken>._)).Returns(new ValueTask<IScheduler>(inner));
        IOptionsMonitor<QuartzSchedulerOptions> options = A.Fake<IOptionsMonitor<QuartzSchedulerOptions>>();
        A.CallTo(() => options.Get(A<string>._)).Returns(new QuartzSchedulerOptions());

        DeferredScheduler deferred = new(factory, options, new SchedulerKey("reporting"), NullLogger<DeferredScheduler>.Instance);

        (await deferred.RescheduleJobWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause)).Should().Be(firstFire);
        A.CallTo(() => inner.RescheduleJob(A<TriggerKey>._, A<ITrigger>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task ADelegatingJobStoreHandsItOnWithItsOptions()
    {
        IJobStore inner = A.Fake<IJobStore>();
        IOperableTrigger replacement = Replacement(triggerKey);
        A.CallTo(() => inner.ReplaceTriggerWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause, A<CancellationToken>._)).Returns(true);

        (await new DelegatingJobStore(inner).ReplaceTriggerWith(triggerKey, replacement, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        A.CallTo(() => inner.ReplaceTrigger(A<TriggerKey>._, A<IOperableTrigger>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    private static IScheduler SchedulerOfAnEarlier4x(TriggerState state)
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.RescheduleJobWith(A<TriggerKey>._, A<ITrigger>._, A<RescheduleJobOptions>._, A<CancellationToken>._)).CallsBaseMethod();
        A.CallTo(() => scheduler.GetTriggerState(triggerKey, A<CancellationToken>._)).Returns(state);
        A.CallTo(() => scheduler.GetTriggerPause(triggerKey, A<CancellationToken>._)).Returns(record);
        A.CallTo(() => scheduler.RescheduleJob(A<TriggerKey>._, A<ITrigger>._, A<CancellationToken>._)).Returns(firstFire);
        return scheduler;
    }

    private static IJobStore StoreOfAnEarlier4x(TriggerState state)
    {
        IJobStore store = A.Fake<IJobStore>();
        A.CallTo(() => store.ReplaceTriggerWith(A<TriggerKey>._, A<IOperableTrigger>._, A<RescheduleJobOptions>._, A<CancellationToken>._)).CallsBaseMethod();
        A.CallTo(() => store.GetTriggerState(triggerKey, A<CancellationToken>._)).Returns(state);
        A.CallTo(() => store.GetTriggerPause(triggerKey, A<CancellationToken>._)).Returns(record);
        A.CallTo(() => store.ReplaceTrigger(A<TriggerKey>._, A<IOperableTrigger>._, A<CancellationToken>._)).Returns(true);
        return store;
    }

    private static IOperableTrigger Replacement(TriggerKey key)
    {
        return (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(key)
            .ForJob(jobKey)
            .WithCronSchedule("0 30 2 * * ?")
            .Build();
    }
}
