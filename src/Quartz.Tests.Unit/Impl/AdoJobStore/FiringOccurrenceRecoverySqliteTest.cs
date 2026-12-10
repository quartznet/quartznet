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
using Microsoft.Extensions.Time.Testing;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A recovery serves the occurrence of the firing it runs again, keeps its origin, and answers to the retry
/// policy of the trigger that fired, on each of the three paths that build a recovery trigger: cluster
/// recovery of a dead node, a firing a shutdown hands back, and a node recovering its own firing when it
/// starts again (#4246).
/// </summary>
/// <remarks>
/// <para>
/// Each path copies the original trigger's data onto the recovery trigger, which is what carries a manual
/// run's mark and a backfill's slot across, and its retry policy. The firing left behind ran ten seconds
/// late, inside the misfire threshold, so its fire time and its occurrence differ.
/// </para>
/// <para>
/// The harness is <see cref="RecoveredExecutionGroupSqliteTest" />'s: SQLite refuses to be clustered, so the
/// dead node is a second container on the same file, and the survivor is told it is clustered after it is
/// built. Every node runs on one <see cref="FakeTimeProvider" /> that only the test moves.
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class FiringOccurrenceRecoverySqliteTest
{
    public enum RecoveryPath
    {
        ClusterRecovery,
        ShutdownHandBack,
        StartupRecovery
    }

    private const string SchedulerName = "firing-occurrence-recovery";

    private static readonly TimeSpan waitLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan late = TimeSpan.FromSeconds(10);
    private static readonly JobKey jobKey = new("publish", "occurrence");
    private static readonly TriggerKey nightlyKey = new("nightly", "occurrence");

    /// <summary>When the firing left behind is due: a quarter second past the hour, as a run asked for now is.</summary>
    private static readonly DateTimeOffset due = new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero).AddMilliseconds(250);

    /// <summary>The slot a backfill stands in for, ten days earlier.</summary>
    private static readonly DateTimeOffset slot = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The policy of the triggers whose firings are left behind; neither the job type nor the scheduler has one.</summary>
    private static readonly RetryPolicy retryEveryFiveMinutes = RetryPolicy.Fixed(2, TimeSpan.FromMinutes(5));

    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("firing-occurrence-recovery");
        Recordings.Reset();
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database.Dispose();
    }

    [Test]
    public async Task ARecoveryServesTheOccurrenceOfTheFiringItRunsAgain(
        [Values] FiringOrigin origin,
        [Values] RecoveryPath path,
        [Values] bool subSecond)
    {
        DateTimeOffset dueAt = subSecond ? due : due.AddMilliseconds(-due.Millisecond);
        FakeTimeProvider clock = new(dueAt);

        (FiringOccurrence original, FiringOccurrence recovered, RetryPolicy? recoveredRetryPolicy) = path switch
        {
            RecoveryPath.ClusterRecovery => await RecoveredByAPeer(origin, clock),
            RecoveryPath.ShutdownHandBack => await HandedBackAtShutdown(origin, clock),
            _ => await RecoveredAtStartup(origin, clock)
        };

        string? requester = origin switch
        {
            FiringOrigin.Manual => ManualRequester,
            FiringOrigin.Backfill => BackfillRequester,
            _ => null
        };

        original.Should().Be(new FiringOccurrence(origin == FiringOrigin.Backfill ? slot : dueAt, origin),
            "the premise: the firing left behind serves its own occurrence");
        recovered.Should().Be(original with { Recovering = true },
            "a recovery runs that firing again: the same occurrence, for the same reason");

        // Not part of the occurrence's equality, so asserted on its own (#4504).
        original.RequestedBy.Should().Be(requester, "the premise: the firing left behind names who asked for it");
        recovered.RequestedBy.Should().Be(requester, "a recovery runs that firing again, asked for by the same caller");

        // The policy of the trigger that fired: a schedule's own, the one a backfill's slot copied from its
        // trigger, and none for a manual run, which has none of its own.
        recoveredRetryPolicy.Should().Be(origin == FiringOrigin.Manual ? null : retryEveryFiveMinutes,
            "a recovery is retried under the policy the firing it runs again was");

        // The trigger's job timeout is its data too, so the firing run again is bounded as the one left behind was (#4560).
        Recordings.RecoveredJobTimeout.Should().Be(origin == FiringOrigin.Manual ? null : budget,
            "every recovery path copies the trigger's data, and a backfill slot carries its original's");
    }

    private static readonly TimeSpan budget = TimeSpan.FromMinutes(7);

    private const string ManualRequester = "alice";
    private const string BackfillRequester = "ops";

    /// <summary>
    /// The gap #4272 closed: when the firing a recovery runs again was itself a retry or a misfire
    /// catch-up, the recovery serves the occurrence, and keeps the attempt that firing was, rather than
    /// the time that attempt was due with its attempts started again from <c>0</c>.
    /// </summary>
    /// <remarks>
    /// The fired-trigger row's <c>OCCURRENCE_TIME</c> is the occurrence the firing serves, and its
    /// <c>RETRY_ATTEMPT</c> the attempt it was, so the replay is the same firing again on the cluster
    /// path this test drives.
    /// </remarks>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ARecoveredRetryOrCatchUpServesItsOccurrence(bool catchUp)
    {
        FakeTimeProvider clock = new(due);
        await using ServiceProvider dead = BuildNode("node-a", clock);
        IScheduler deadScheduler = await dead.GetRequiredService<ISchedulerFactory>().GetScheduler();
        AdoJobStoreBase deadStore = (AdoJobStoreBase) dead.GetRequiredService<IJobStore>();

        IJobDetail job = JobBuilder.Create<RecordingJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
        await deadScheduler.ScheduleJob(job, TriggerBuilder.Create(clock)
            .WithIdentity("hourly", "occurrence")
            .ForJob(jobKey)
            .StartAt(due)
            .WithRetryPolicy(RetryPolicy.Fixed(2, TimeSpan.FromMinutes(5)))
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever().WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
            .Build());

        if (catchUp)
        {
            // Ten minutes late: the misfire pass moves the trigger to now, and the catch-up fires then.
            clock.Advance(TimeSpan.FromMinutes(10));
            await deadStore.RecoverMisfires(Guid.NewGuid());
        }
        else
        {
            // The occurrence fails on time, and its retry is due five minutes later.
            TriggerFiredBundle first = await Fire(deadStore, clock);
            using JobExecutionContextImpl context = new(deadScheduler, first, new RecordingJob());
            SchedulerInstruction instruction = first.Trigger.ExecutionComplete(context, new JobExecutionException(new InvalidOperationException("boom")));
            instruction.Should().Be(SchedulerInstruction.RetryTrigger, "the premise: a failure with attempts left is retried");
            await deadStore.TriggeredJobComplete(first.Trigger, first.JobDetail, instruction);

            clock.Advance(TimeSpan.FromMinutes(5));
        }

        TriggerFiredBundle leftBehind = await Fire(deadStore, clock);
        FiringOccurrence original = OccurrenceOf(deadScheduler, leftBehind);
        original.Should().Be(new FiringOccurrence(due, FiringOrigin.Schedule) { RetryAttempt = catchUp ? 0 : 1 },
            "the premise: the attempt left behind serves the occurrence due at nine");
        leftBehind.DueTimeUtc.Should().BeAfter(due, "the premise: the attempt was due after the occurrence it serves");

        // No completion: the node dies here, and a peer recovers the attempt.
        await using ServiceProvider survivor = BuildNode("node-b", clock);
        IScheduler scheduler = await survivor.GetRequiredService<ISchedulerFactory>().GetScheduler();
        AdoJobStoreBase store = (AdoJobStoreBase) survivor.GetRequiredService<IJobStore>();
        store.Clustered = true;
        (await store.CheckIn(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's attempt");

        TriggerFiredBundle replay = await Fire(store, clock);
        FiringOccurrence recovered = OccurrenceOf(scheduler, replay);
        recovered.Should().Be(new FiringOccurrence(due, FiringOrigin.Schedule) { RetryAttempt = catchUp ? 0 : 1, Recovering = true },
            "a recovery runs that firing again: the same occurrence, for the same reason");
        replay.DueTimeUtc.Should().Be(leftBehind.DueTimeUtc,
            "the recovery is due when the attempt it runs again was, so its late start counts the outage and not the backoff or the time missed");
    }

    /// <summary>
    /// A recovered plain firing keeps the original's previous fire time: the recovery trigger takes
    /// none of its own, so the job sees the null the original firing reported rather than the
    /// occurrence, which is also its scheduled fire time (#4272).
    /// </summary>
    [Test]
    public async Task ARecoveredPlainFiringKeepsTheOriginalsPreviousFireTime()
    {
        FakeTimeProvider clock = new(due);
        await using ServiceProvider dead = BuildNode("node-a", clock);
        IScheduler deadScheduler = await dead.GetRequiredService<ISchedulerFactory>().GetScheduler();
        AdoJobStoreBase deadStore = (AdoJobStoreBase) dead.GetRequiredService<IJobStore>();

        IJobDetail job = JobBuilder.Create<RecordingJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
        await deadScheduler.ScheduleJob(job, TriggerBuilder.Create(clock)
            .WithIdentity("hourly", "occurrence")
            .ForJob(jobKey)
            .StartAt(due)
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever().WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
            .Build());

        TriggerFiredBundle original = await Fire(deadStore, clock);
        original.PreviousFireTimeUtc.Should().BeNull("the premise: the trigger has not fired before");
        original.ScheduledFireTimeUtc.Should().Be(due, "the premise: the firing left behind was due at nine");

        // No completion: the node dies here, and a peer recovers the plain firing.
        await using ServiceProvider survivor = BuildNode("node-b", clock);
        IScheduler scheduler = await survivor.GetRequiredService<ISchedulerFactory>().GetScheduler();
        AdoJobStoreBase store = (AdoJobStoreBase) survivor.GetRequiredService<IJobStore>();
        store.Clustered = true;
        (await store.CheckIn(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's firing");

        TriggerFiredBundle recovered = await Fire(store, clock);
        recovered.PreviousFireTimeUtc.Should().Be(original.PreviousFireTimeUtc,
            "a recovered plain firing keeps the original's previous fire time");
        recovered.ScheduledFireTimeUtc.Should().Be(due, "the recovery still serves the occurrence the firing was due at");
        OccurrenceOf(scheduler, recovered).Should().Be(new FiringOccurrence(due, FiringOrigin.Schedule) { Recovering = true },
            "a recovery runs that firing again: the same occurrence, for the same reason");
    }

    /// <summary>
    /// The hand-back path keeps the retry too: a retry a shutdown hands back serves the occurrence and
    /// keeps the attempt it was, rather than the time that attempt was due with its attempts started
    /// again from <c>0</c> (#4272).
    /// </summary>
    [Test]
    public async Task ARetryHandedBackAtShutdownServesItsOccurrence()
    {
        FakeTimeProvider clock = new(due);
        await using ServiceProvider node = BuildNode("one", clock, handBack: true);
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IJobStore store = node.GetRequiredService<IJobStore>();

        TriggerFiredBundle retry = await LeaveARetryBehind(node, clock);
        FiringOccurrence original = OccurrenceOf(scheduler, retry);

        // The shutdown cancels the retry and hands it back, and the node runs the recovery itself.
        await HandBack(store, retry);

        TriggerFiredBundle replay = await Fire(store, clock);
        FiringOccurrence recovered = OccurrenceOf(scheduler, replay);
        recovered.Should().Be(original with { Recovering = true },
            "a hand-back runs that firing again: the same occurrence, for the same reason");
        replay.DueTimeUtc.Should().Be(retry.DueTimeUtc,
            "the hand-back is due when the retry it runs again was, five minutes after the occurrence");
    }

    /// <summary>
    /// The startup path keeps the attempt too, even once the trigger's next occurrence has passed: the
    /// misfire pass startup recovery runs first zeroes the trigger's own count, so only the fired
    /// row's <c>RETRY_ATTEMPT</c> can say the retry was attempt 1 (#4272).
    /// </summary>
    [Test]
    public async Task ARetryRecoveredAtStartupKeepsItsAttemptAfterTheNextOccurrence()
    {
        FakeTimeProvider clock = new(due);
        FiringOccurrence original;
        await using (ServiceProvider dead = BuildNode("one", clock))
        {
            IScheduler deadScheduler = await dead.GetRequiredService<ISchedulerFactory>().GetScheduler();
            original = OccurrenceOf(deadScheduler, await LeaveARetryBehind(dead, clock));

            // The trigger's next occurrence passes before the node starts again, so the misfire pass
            // zeroes the trigger's own count first.
            clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(10));
        }

        // A real start: the store recovers the node's own firing, and the scheduler runs the recovery.
        await using ServiceProvider restarted = BuildNode("one", clock);
        IScheduler scheduler = await restarted.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();

        FiringOccurrence recovered = (await Recordings.Recovered.WaitAsync(waitLimit)).Occurrence;
        await scheduler.Shutdown(waitForJobsToComplete: true);
        recovered.Should().Be(original with { Recovering = true },
            "a startup recovery runs that firing again: the same occurrence, for the same reason, even after the trigger's next occurrence");
    }

    /// <summary>
    /// A row a 4.8 node wrote has neither new column: the recovery serves the time the attempt was due
    /// with attempt <c>0</c>, as it always has (#4272).
    /// </summary>
    [Test]
    public async Task ARowWithoutTheNewColumnsRecoversAtTheTimeThatAttemptWasDue()
    {
        FakeTimeProvider clock = new(due);
        await LeaveARowWithoutTheNewColumnsBehind("node-a", clock);

        // A peer recovers the attempt.
        await using ServiceProvider survivor = BuildNode("node-b", clock);
        IScheduler scheduler = await survivor.GetRequiredService<ISchedulerFactory>().GetScheduler();
        AdoJobStoreBase store = (AdoJobStoreBase) survivor.GetRequiredService<IJobStore>();
        store.Clustered = true;
        (await store.CheckIn(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's attempt");

        FiringOccurrence recovered = OccurrenceOf(scheduler, await Fire(store, clock));
        recovered.Should().Be(new FiringOccurrence(due.AddMinutes(5), FiringOrigin.Schedule) { RetryAttempt = 0, Recovering = true },
            "a row without the new columns recovers at the time the attempt was due, with its attempts started again from 0");
    }

    /// <summary>
    /// The startup path reads the same row the same way: its <c>NULL</c> fallback serves the time the
    /// attempt was due with attempt <c>0</c> too (#4272).
    /// </summary>
    [Test]
    public async Task ARowWithoutTheNewColumnsRecoversAtTheTimeThatAttemptWasDueAtStartup()
    {
        FakeTimeProvider clock = new(due);
        await LeaveARowWithoutTheNewColumnsBehind("one", clock);

        // A real start: the store recovers the node's own firing, and the scheduler runs the recovery.
        await using ServiceProvider restarted = BuildNode("one", clock);
        IScheduler scheduler = await restarted.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();

        FiringOccurrence recovered = (await Recordings.Recovered.WaitAsync(waitLimit)).Occurrence;
        await scheduler.Shutdown(waitForJobsToComplete: true);
        recovered.Should().Be(new FiringOccurrence(due.AddMinutes(5), FiringOrigin.Schedule) { RetryAttempt = 0, Recovering = true },
            "a row without the new columns recovers at the time the attempt was due, with its attempts started again from 0");
    }

    /// <summary>
    /// Leaves behind a retry's row with neither new column, as a 4.8 node would have written it: the
    /// occurrence fails on time, its retry is left running, and both columns are then nulled.
    /// </summary>
    private async Task LeaveARowWithoutTheNewColumnsBehind(string instanceId, FakeTimeProvider clock)
    {
        await using ServiceProvider dead = BuildNode(instanceId, clock);
        await LeaveARetryBehind(dead, clock);

        // Rewritten as a 4.8 node would have written it.
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE QRTZ_FIRED_TRIGGERS SET OCCURRENCE_TIME = NULL, RETRY_ATTEMPT = NULL";
        (await command.ExecuteNonQueryAsync()).Should().Be(1, "the premise: one fired row, the retry left behind");
    }

    /// <summary>
    /// A replay of a retry is retried under the trigger's own policy when it fails too. The recovery trigger
    /// used to have no policy of its own and answer to the job type's or the scheduler's, and with neither,
    /// a failing replay was not retried at all, though #4272 carries the attempt so that the replay counts it.
    /// </summary>
    [Test]
    public async Task AFailingReplayOfARetryIsRetriedUnderItsTriggersPolicy([Values] RecoveryPath path)
    {
        FakeTimeProvider clock = new(due);
        await ReplayOn(path, clock, node => LeaveARetryBehind(node, clock), (scheduler, store) => TheReplayFailsAndIsRetried(scheduler, store, clock));
    }

    /// <summary>
    /// A replay keeps a trigger's <see cref="RetryPolicy.None" /> too, so the job type's policy does not retry
    /// it. The recovery trigger used to have no policy of its own, and the job type's retried the replay of a
    /// trigger that refuses retries.
    /// </summary>
    [Test]
    public async Task AFailingReplayOfATriggerThatRefusesRetriesIsNotRetriedByItsJobTypesPolicy([Values] RecoveryPath path)
    {
        FakeTimeProvider clock = new(due);
        await ReplayOn(path, clock, node => LeaveAFiringThatRefusesRetriesBehind(node, clock), async (scheduler, store) =>
        {
            TriggerFiredBundle replay = await Fire(store, clock);
            replay.Trigger.Key.Group.Should().Be(SchedulerConstants.DefaultRecoveryGroup, "the premise: the recovery trigger fires");
            replay.Trigger.RetryPolicy.Should().Be(RetryPolicy.None, "a replay keeps the trigger's refusal");

            using JobExecutionContextImpl context = new(scheduler, replay, new RetryingJob());
            context.RetryPolicy.Should().BeNull("the trigger's refusal wins over the job type's policy");
            replay.Trigger.ExecutionComplete(context, new JobExecutionException(new InvalidOperationException("boom")))
                .Should().Be(SchedulerInstruction.DeleteTrigger, "a failing replay nothing retries is spent");
        });
    }

    /// <summary>
    /// Leaves a firing behind on a node, has <paramref name="path" /> recover it, and hands the node that
    /// holds the replay to <paramref name="replay" />, which fires it.
    /// </summary>
    private async Task ReplayOn(
        RecoveryPath path,
        FakeTimeProvider clock,
        Func<ServiceProvider, Task<TriggerFiredBundle>> leaveBehind,
        Func<IScheduler, IJobStore, Task> replay)
    {
        switch (path)
        {
            case RecoveryPath.ClusterRecovery:
            {
                await using ServiceProvider dead = BuildNode("node-a", clock);
                await leaveBehind(dead);

                await using ServiceProvider survivor = BuildNode("node-b", clock);
                IScheduler scheduler = await survivor.GetRequiredService<ISchedulerFactory>().GetScheduler();
                AdoJobStoreBase store = (AdoJobStoreBase) survivor.GetRequiredService<IJobStore>();
                store.Clustered = true;
                (await store.CheckIn(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's firing");

                await replay(scheduler, store);
                break;
            }

            case RecoveryPath.ShutdownHandBack:
            {
                await using ServiceProvider node = BuildNode("one", clock, handBack: true);
                IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
                IJobStore store = node.GetRequiredService<IJobStore>();
                await HandBack(store, await leaveBehind(node));

                await replay(scheduler, store);
                break;
            }

            default:
            {
                await using (ServiceProvider killed = BuildNode("one", clock))
                {
                    await leaveBehind(killed);
                }

                await using ServiceProvider restarted = BuildNode("one", clock);
                IScheduler scheduler = await restarted.GetRequiredService<ISchedulerFactory>().GetScheduler();
                IJobStore store = restarted.GetRequiredService<IJobStore>();

                // What Start() asks of the store first, without the scheduler thread that would run the
                // replay before the test could fail it. It starts the store's misfire handler too, which
                // only a shutdown stops.
                await store.SchedulerStarted();
                try
                {
                    await replay(scheduler, store);
                }
                finally
                {
                    await scheduler.Shutdown(waitForJobsToComplete: false);
                }

                break;
            }
        }
    }

    /// <summary>
    /// Fires the replay of the retry <see cref="LeaveARetryBehind" /> left, fails it, and fires the retry
    /// that failure schedules.
    /// </summary>
    private static async Task TheReplayFailsAndIsRetried(IScheduler scheduler, IJobStore store, FakeTimeProvider clock)
    {
        TriggerFiredBundle replay = await Fire(store, clock);
        replay.Trigger.Key.Group.Should().Be(SchedulerConstants.DefaultRecoveryGroup, "the premise: the recovery trigger fires");
        replay.Trigger.RetryAttempt.Should().Be(1, "the premise: the replay counts the retry it runs again");
        replay.Trigger.RetryPolicy.Should().Be(retryEveryFiveMinutes, "a replay keeps the policy of the trigger whose firing it runs again");

        using JobExecutionContextImpl context = new(scheduler, replay, new RecordingJob());
        context.RetryPolicy.Should().Be(retryEveryFiveMinutes, "the job sees the policy it is retried under");
        SchedulerInstruction instruction = replay.Trigger.ExecutionComplete(context, new JobExecutionException(new InvalidOperationException("boom")));
        instruction.Should().Be(SchedulerInstruction.RetryTrigger, "a failing replay with attempts left is retried");
        await store.TriggeredJobComplete(replay.Trigger, replay.JobDetail, instruction);

        clock.Advance(TimeSpan.FromMinutes(5));
        TriggerFiredBundle retry = await Fire(store, clock);
        retry.Trigger.Key.Should().Be(replay.Trigger.Key, "the replay's own retry fires");
        retry.Trigger.RetryAttempt.Should().Be(2, "as the occurrence's second retry");
        retry.DueTimeUtc.Should().Be(replay.FireTimeUtc.AddMinutes(5), "the policy's five minutes after the replay failed");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The three paths
    //////////////////////////////////////////////////////////////////////////////////////////////

    private async Task<(FiringOccurrence Original, FiringOccurrence Recovered, RetryPolicy? RecoveredRetryPolicy)> RecoveredByAPeer(FiringOrigin origin, FakeTimeProvider clock)
    {
        await using ServiceProvider dead = BuildNode("node-a", clock);
        (FiringOccurrence original, _) = await LeaveAFiringBehind(dead, origin, clock);

        await using ServiceProvider survivor = BuildNode("node-b", clock);
        IScheduler scheduler = await survivor.GetRequiredService<ISchedulerFactory>().GetScheduler();

        // A SQLite store refuses to be configured clustered, so it is told after it is built. Its first
        // check-in finds the dead node's row with no scheduler state beside it, and recovers it.
        AdoJobStoreBase store = (AdoJobStoreBase) survivor.GetRequiredService<IJobStore>();
        store.Clustered = true;
        (await store.CheckIn(Guid.NewGuid())).Should().BeTrue("the premise: the check-in recovers the dead node's firing");

        TriggerFiredBundle replay = Recordings.Replayed(await Fire(store, clock));
        return (original, OccurrenceOf(scheduler, replay), replay.Trigger.RetryPolicy);
    }

    private async Task<(FiringOccurrence Original, FiringOccurrence Recovered, RetryPolicy? RecoveredRetryPolicy)> HandedBackAtShutdown(FiringOrigin origin, FakeTimeProvider clock)
    {
        await using ServiceProvider node = BuildNode("one", clock, handBack: true);
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IJobStore store = node.GetRequiredService<IJobStore>();
        (FiringOccurrence original, TriggerFiredBundle bundle) = await LeaveAFiringBehind(node, origin, clock);
        await HandBack(store, bundle);

        TriggerFiredBundle replay = Recordings.Replayed(await Fire(store, clock));
        return (original, OccurrenceOf(scheduler, replay), replay.Trigger.RetryPolicy);
    }

    private async Task<(FiringOccurrence Original, FiringOccurrence Recovered, RetryPolicy? RecoveredRetryPolicy)> RecoveredAtStartup(FiringOrigin origin, FakeTimeProvider clock)
    {
        FiringOccurrence original;
        await using (ServiceProvider killed = BuildNode("one", clock))
        {
            (original, _) = await LeaveAFiringBehind(killed, origin, clock);
        }

        // A real start: the store recovers the node's own firing, and the scheduler runs the recovery.
        await using ServiceProvider restarted = BuildNode("one", clock);
        IScheduler scheduler = await restarted.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();

        Recovery recovered = await Recordings.Recovered.WaitAsync(waitLimit);
        await scheduler.Shutdown(waitForJobsToComplete: true);
        return (original, recovered.Occurrence, recovered.RetryPolicy);
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Helpers
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// What a node killed mid-execution leaves in the database: a firing of the given origin, due at the
    /// clock's time and fired ten seconds later, that asks to be recovered and is never completed.
    /// </summary>
    private static async Task<(FiringOccurrence Occurrence, TriggerFiredBundle Bundle)> LeaveAFiringBehind(
        ServiceProvider node,
        FiringOrigin origin,
        FakeTimeProvider clock)
    {
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.AddJob(JobBuilder.Create<RecordingJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build());

        switch (origin)
        {
            case FiringOrigin.Schedule:
                // Hourly, so the firing moves the trigger an hour on and the recovery trigger is the only one due.
                await scheduler.ScheduleJob(TriggerBuilder.Create(clock)
                    .WithIdentity("hourly", "occurrence")
                    .ForJob(jobKey)
                    .StartAt(clock.GetUtcNow())
                    .WithRetryPolicy(retryEveryFiveMinutes)
                    .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
                    .WithJobTimeout(budget)
                    .Build());
                break;

            case FiringOrigin.Manual:
                await scheduler.TriggerJob(jobKey, new TriggerJobOptions { RequestedBy = ManualRequester });
                break;

            default:
                // A nightly trigger backfilled for its first night, then paused so that only the backfill is due.
                await scheduler.ScheduleJob(TriggerBuilder.Create(clock)
                    .WithIdentity(nightlyKey)
                    .ForJob(jobKey)
                    .StartAt(slot)
                    .WithRetryPolicy(retryEveryFiveMinutes)
                    .WithCronSchedule("0 0 0 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc))
                    .WithJobTimeout(budget)
                    .Build());
                BackfillResult backfill = await scheduler.Backfill(nightlyKey, slot, slot.AddDays(1), new BackfillOptions { RequestedBy = BackfillRequester });
                backfill.Scheduled.Should().Be(1, "the premise: one night, one backfilled firing");
                await scheduler.PauseTriggers([nightlyKey]);
                break;
        }

        clock.Advance(late);
        TriggerFiredBundle bundle = await Fire(node.GetRequiredService<IJobStore>(), clock);
        bundle.FireTimeUtc.Should().Be(clock.GetUtcNow(), "the premise: it fired ten seconds after it was due");

        // No completion: this is where the node dies.
        return (OccurrenceOf(scheduler, bundle), bundle);
    }

    /// <summary>
    /// What a node killed while it retries an occurrence leaves in the database: the occurrence due at nine
    /// failed on time under the trigger's own policy, and its first retry fired five minutes later and is
    /// never completed.
    /// </summary>
    private static async Task<TriggerFiredBundle> LeaveARetryBehind(ServiceProvider node, FakeTimeProvider clock)
    {
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IJobStore store = node.GetRequiredService<IJobStore>();

        IJobDetail job = JobBuilder.Create<RecordingJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
        await scheduler.ScheduleJob(job, TriggerBuilder.Create(clock)
            .WithIdentity("hourly", "occurrence")
            .ForJob(jobKey)
            .StartAt(due)
            .WithRetryPolicy(retryEveryFiveMinutes)
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever().WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
            .Build());

        // The occurrence fails on time, and its retry is due five minutes later.
        TriggerFiredBundle first = await Fire(store, clock);
        using JobExecutionContextImpl context = new(scheduler, first, new RecordingJob());
        SchedulerInstruction instruction = first.Trigger.ExecutionComplete(context, new JobExecutionException(new InvalidOperationException("boom")));
        instruction.Should().Be(SchedulerInstruction.RetryTrigger, "the premise: a failure with attempts left is retried");
        await store.TriggeredJobComplete(first.Trigger, first.JobDetail, instruction);

        clock.Advance(TimeSpan.FromMinutes(5));
        TriggerFiredBundle retry = await Fire(store, clock);
        OccurrenceOf(scheduler, retry).Should().Be(new FiringOccurrence(due, FiringOrigin.Schedule) { RetryAttempt = 1 },
            "the premise: the retry left behind serves the occurrence due at nine");

        // No completion: this is where the node dies.
        return retry;
    }

    /// <summary>
    /// What a node killed mid-execution leaves in the database: the firing due at nine of a job type whose own
    /// policy retries it, on a trigger that refuses retries, never completed.
    /// </summary>
    private static async Task<TriggerFiredBundle> LeaveAFiringThatRefusesRetriesBehind(ServiceProvider node, FakeTimeProvider clock)
    {
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IJobDetail job = JobBuilder.Create<RetryingJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
        await scheduler.ScheduleJob(job, TriggerBuilder.Create(clock)
            .WithIdentity("hourly", "occurrence")
            .ForJob(jobKey)
            .StartAt(due)
            .WithRetryPolicy(RetryPolicy.None)
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .Build());

        // No completion: this is where the node dies.
        return await Fire(node.GetRequiredService<IJobStore>(), clock);
    }

    /// <summary>
    /// What the run shell reports for a firing the shutdown cancelled, to a store that hands such firings back.
    /// </summary>
    private static async Task HandBack(IJobStore store, TriggerFiredBundle bundle)
    {
        await store.FiringComplete(new TriggeredJobCompleteContext
        {
            Trigger = bundle.Trigger,
            JobDetail = bundle.JobDetail,
            Instruction = SchedulerInstruction.NoInstruction,
            Outcome = ExecutionOutcome.Cancelled,
            HandBackForRecovery = true
        });
    }

    /// <summary>Acquires and fires the one trigger due, as the scheduler thread would.</summary>
    private static async Task<TriggerFiredBundle> Fire(IJobStore store, FakeTimeProvider clock)
    {
        List<IOperableTrigger> acquired = await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = clock.GetUtcNow().AddMinutes(1),
            MaxCount = 1,
            TimeWindow = TimeSpan.Zero
        });
        acquired.Should().ContainSingle("one trigger is due");

        List<TriggerFiredResult> fired = await store.TriggersFired(acquired);
        return fired.Should().ContainSingle().Which.TriggerFiredBundle!;
    }

    private static FiringOccurrence OccurrenceOf(IScheduler scheduler, TriggerFiredBundle bundle)
    {
        using JobExecutionContextImpl context = new(scheduler, bundle, new RecordingJob());
        return context.GetOccurrence();
    }

    /// <param name="instanceId">The node's instance id; two ids on one file are two nodes.</param>
    /// <param name="clock">The clock every node runs on.</param>
    /// <param name="handBack">Whether the store hands back what a shutdown cancels.</param>
    private ServiceProvider BuildNode(string instanceId, FakeTimeProvider clock, bool handBack = false)
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.UseTimeProvider(clock);
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = instanceId;
            });

            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.ConfigureStore(options => options.RecoverFiringsCancelledByShutdown = handBack);
            });
        });

        return services.BuildServiceProvider();
    }

    /// <summary>What a recovery run served, and the retry policy of the trigger that fired it.</summary>
    private readonly record struct Recovery(FiringOccurrence Occurrence, RetryPolicy? RetryPolicy);

    /// <summary>The recovery run, once it happens.</summary>
    private static class Recordings
    {
        private static TaskCompletionSource<Recovery> recovered = NewSource();

        public static Task<Recovery> Recovered => recovered.Task;

        /// <summary>
        /// The job timeout the recovered firing's trigger carried: read as it runs on the startup path, and off the
        /// replay a test fires itself on the others.
        /// </summary>
        public static TimeSpan? RecoveredJobTimeout { get; private set; }

        public static TriggerFiredBundle Replayed(TriggerFiredBundle replay)
        {
            RecoveredJobTimeout = replay.Trigger.GetJobTimeout();
            return replay;
        }

        public static void Reset()
        {
            recovered = NewSource();
            RecoveredJobTimeout = null;
        }

        public static void Record(IJobExecutionContext context)
        {
            if (context.Recovering)
            {
                RecoveredJobTimeout = context.Trigger.GetJobTimeout();
                recovered.TrySetResult(new Recovery(context.GetOccurrence(), context.Trigger.RetryPolicy));
            }
        }

        private static TaskCompletionSource<Recovery> NewSource()
        {
            return new TaskCompletionSource<Recovery>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public sealed class RecordingJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Recordings.Record(context);
            return default;
        }
    }

    /// <summary>A job type whose own policy retries it, which a trigger's <see cref="RetryPolicy.None" /> refuses.</summary>
    [RetryPolicy(3, "00:01:00")]
    public sealed class RetryingJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
