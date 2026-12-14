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

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// <see cref="IScheduler.RescheduleJobWith" />: a reschedule that keeps the pause of the trigger it replaces, or
/// stores one of its own, decided by the store in the replace (#4581). Both stores, through the scheduler.
/// </summary>
/// <remarks>
/// The clock is a fake one, so a kept pause is told from one made again by its time: the dashboard's editor
/// paused the replacement again by hand before 4.11, which kept the reason and lost the time.
/// </remarks>
[NonParallelizable]
public sealed class RescheduleKeepingPauseTest
{
    public enum StoreKind
    {
        InMemory,
        Sqlite,
    }

    private static readonly DateTimeOffset epoch = new(2031, 6, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly JobKey jobKey = new("export", "reports");
    private static readonly TriggerKey triggerKey = new("nightly", "reports");
    private static readonly PauseDetails maintenance = new() { Reason = "database maintenance", RequestedBy = "alice" };

    private FakeTimeProvider clock = null!;
    private RAMJobStore? memoryStore;
    private SqliteTestDatabase? database;
    private ServiceProvider? provider;

    [SetUp]
    public void StartTheClock()
    {
        clock = new FakeTimeProvider(epoch);
    }

    [TearDown]
    public async Task Dispose()
    {
        if (provider is not null)
        {
            await provider.DisposeAsync();
        }

        provider = null;
        database?.Dispose();
        database = null;
        memoryStore = null;
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task KeepPauseKeepsTheTriggersOwnPauseWithItsRecord(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        await scheduler.PauseTriggerWith(triggerKey, maintenance);
        PauseInfo? before = await scheduler.GetTriggerPause(triggerKey);
        clock.Advance(TimeSpan.FromHours(1));

        (await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause)).Should().NotBeNull();

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused, "the reschedule asked to keep the pause");
        (await scheduler.GetTriggerPause(triggerKey)).Should().Be(before,
            "the pause is the operator's, with its reason, its requester and the time it was made, not one made again");
        ((ICronTrigger) (await scheduler.GetTrigger(triggerKey))!).CronExpressionString.Should().Be("0 30 2 * * ?",
            "the schedule is the new one all the same");
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task WithoutTheOptionTheReplacementIsResumedAsBefore(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        await scheduler.PauseTriggerWith(triggerKey, maintenance);

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), default);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal,
            "default options are exactly RescheduleJob, which decides the state afresh");
        (await scheduler.GetTriggerPause(triggerKey)).Should().BeNull();
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task KeepPauseOnATriggerThatIsNotPausedHasNothingToKeep(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal);
        (await scheduler.GetTriggerPause(triggerKey)).Should().BeNull();
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task KeepPauseOnATriggerInErrorStoresItAfresh(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind, startNow: true);
        IJobStore store = StoreOf();
        List<IOperableTrigger> acquired = await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = clock.GetUtcNow().AddMinutes(1),
            MaxCount = 1,
            TimeWindow = TimeSpan.Zero,
        });
        TriggerFiredBundle bundle = (await store.TriggersFired(acquired)).Should().ContainSingle().Which.TriggerFiredBundle!;
        await store.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.SetTriggerError);
        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Error, "the premise");

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal,
            "an error is not a pause, and a reschedule stores the trigger afresh out of it as it always has");
    }

    /// <summary>
    /// A trigger paused while a firing of its <c>[DisallowConcurrentExecution]</c> job runs is paused-blocked. Kept,
    /// the replacement is paused-blocked behind the same execution, and paused once it completes. Lost, it would be
    /// blocked, read as executing, and waiting once the execution completed.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task KeepPauseOfATriggerPausedWhileItsJobRunsKeepsItPausedBlocked(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind, startNow: true, nonConcurrent: true);
        IJobStore store = StoreOf();
        List<IOperableTrigger> acquired = await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = clock.GetUtcNow().AddMinutes(1),
            MaxCount = 1,
            TimeWindow = TimeSpan.Zero,
        });
        TriggerFiredBundle bundle = (await store.TriggersFired(acquired)).Should().ContainSingle().Which.TriggerFiredBundle!;
        await scheduler.PauseTriggerWith(triggerKey, maintenance);
        PauseInfo? before = await scheduler.GetTriggerPause(triggerKey);
        before.Should().NotBeNull("the premise: the trigger is paused, blocked behind its running job");

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused,
            "the pause is kept while the job still runs: a replacement only blocked would read as executing");
        (await scheduler.GetTriggerPause(triggerKey)).Should().Be(before);

        await store.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused,
            "the execution's completion releases a paused-blocked trigger to paused, not to waiting");
        (await scheduler.GetTriggerPause(triggerKey)).Should().Be(before);
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AnExplicitPauseWinsOverTheKeptOne(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        await scheduler.PauseTriggerWith(triggerKey, maintenance);
        clock.Advance(TimeSpan.FromHours(1));

        RescheduleJobOptions options = new() { KeepPause = true, PauseReason = "new schedule under review" };
        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), options);

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused);
        PauseInfo pause = (await scheduler.GetTriggerPause(triggerKey))!;
        pause.Reason.Should().Be("new schedule under review", "the call's own pause wins over the one it would keep");
        pause.RequestedBy.Should().BeNull();
        pause.PausedAtUtc.Should().Be(clock.GetUtcNow(), "it is a pause made by this call");
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task PausedStoresTheReplacementPausedAndAnnouncesIt(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        ISchedulerListener listener = Listening(scheduler);

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), new RescheduleJobOptions { Paused = true });

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused, "the replacement was asked to be stored paused");
        (await scheduler.GetTriggerPause(triggerKey)).Should().BeNull("a pause with no texts records nothing");
        A.CallTo(() => listener.TriggerPaused(A<IScheduler>._, triggerKey, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AKeptPauseIsNotAnnouncedAgain(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        await scheduler.PauseTriggerWith(triggerKey, maintenance);
        ISchedulerListener listener = Listening(scheduler);

        await scheduler.RescheduleJobWith(triggerKey, Daily(triggerKey, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause);

        A.CallTo(() => listener.TriggerPaused(A<IScheduler>._, A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => listener.JobScheduled(A<IScheduler>._, A<ITrigger>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A trigger paused only through its group is paused, and keeps the record it answers, its group's: renamed
    /// into a group that is not paused, it is paused on its own (the decision, documented on the option).
    /// </summary>
    /// <remarks>
    /// The trigger is stored into a group already paused, so it has no record of its own and answers its group's.
    /// The in-memory store kept only the trigger's own record through the start's re-apply (#4128), where the
    /// ADO store kept the one it answers; both keep the one it answers now.
    /// </remarks>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task ATriggerPausedThroughItsGroupKeepsTheGroupsRecordUnderAnotherKey(StoreKind kind)
    {
        IScheduler scheduler = await StartWithTrigger(kind);
        await scheduler.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(triggerKey.Group), new PauseDetails { Reason = "quarter close" });
        TriggerKey late = new("late", triggerKey.Group);
        await scheduler.ScheduleJob(Daily(late, "0 0 4 * * ?"));
        (await scheduler.GetTriggerPause(late))!.Reason.Should().Be("quarter close", "the premise: it answers its group's record");
        TriggerKey renamed = new("late", "reports-open");

        await scheduler.RescheduleJobWith(late, Daily(renamed, "0 30 2 * * ?"), RescheduleJobOptions.KeepingPause);

        (await scheduler.GetTriggerState(renamed)).Should().Be(TriggerState.Paused, "the trigger it replaced was paused");
        (await scheduler.GetTriggerPause(renamed))!.Reason.Should().Be("quarter close",
            "the record kept is the one the trigger answered, which was its group's: the same on both stores");
    }

    [Test]
    public async Task APausedReplacementThatIsAContinuationIsRefused()
    {
        IScheduler scheduler = await StartWithTrigger(StoreKind.InMemory);
        TriggerKey parent = new("parent", "reports");
        await scheduler.ScheduleJob(Daily(parent, "0 0 1 * * ?"));

        ITrigger continuation = TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartAfter(parent)
            .Build();

        Func<Task> act = async () => await scheduler.RescheduleJobWith(triggerKey, continuation, new RescheduleJobOptions { Paused = true });

        await act.Should().ThrowAsync<SchedulerException>().WithMessage("*continuation*");
        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Normal, "nothing was replaced");
    }

    [Test]
    public async Task KeepPauseOnAReplacementThatIsAContinuationStoresItAwaitingItsParent()
    {
        IScheduler scheduler = await StartWithTrigger(StoreKind.InMemory);
        TriggerKey parent = new("parent", "reports");
        await scheduler.ScheduleJob(Daily(parent, "0 0 1 * * ?"));
        await scheduler.PauseTrigger(triggerKey);

        ITrigger continuation = TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartAfter(parent)
            .Build();

        (await scheduler.RescheduleJobWith(triggerKey, continuation, RescheduleJobOptions.KeepingPause)).Should().NotBeNull();

        (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Awaiting,
            "a continuation waits for its parent whatever the options say");
    }

    private async Task<IScheduler> StartWithTrigger(StoreKind kind, bool startNow = false, bool nonConcurrent = false)
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "reschedule-keeping-pause";
                options.InstanceId = "one";
            });
            q.UseTimeProvider(clock);
            UseStore(q, kind);
        });

        provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        IJobDetail job = nonConcurrent
            ? JobBuilder.Create<NonConcurrentJob>().WithIdentity(jobKey).StoreDurably().Build()
            : JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
        ITrigger trigger = startNow
            ? TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(jobKey).StartNow().WithSimpleSchedule(s => s.WithInterval(TimeSpan.FromHours(1)).RepeatForever()).Build()
            : Daily(triggerKey, "0 0 2 * * ?");
        await scheduler.ScheduleJob(job, trigger);
        return scheduler;
    }

    private static ISchedulerListener Listening(IScheduler scheduler)
    {
        ISchedulerListener listener = A.Fake<ISchedulerListener>();
        A.CallTo(() => listener.Name).Returns("reschedule-keeping-pause");
        scheduler.ListenerManager.AddSchedulerListener(listener);
        return listener;
    }

    private static ITrigger Daily(TriggerKey key, string cronExpression)
    {
        return TriggerBuilder.Create()
            .WithIdentity(key)
            .ForJob(jobKey)
            .WithCronSchedule(cronExpression, cron => cron.InTimeZone(TimeZoneInfo.Utc))
            .Build();
    }

    private void UseStore(IQuartzBuilder q, StoreKind kind)
    {
        if (kind == StoreKind.InMemory)
        {
            memoryStore = new RAMJobStore(NullLoggerFactory.Instance, A.Fake<ISchedulerSignaler>(), clock);
            q.UseJobStore(memoryStore);
            return;
        }

        database = new SqliteTestDatabase("reschedule-keeping-pause");
        string connectionString = database.ConnectionString;
        q.UsePersistentStore(store =>
        {
            store.UseSqlite(SqliteFactory.Instance, connectionString);
            store.ProvisionSchema();
        });
    }

    private IJobStore StoreOf()
    {
        return memoryStore ?? provider!.GetRequiredService<IJobStore>();
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    [DisallowConcurrentExecution]
    public sealed class NonConcurrentJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
