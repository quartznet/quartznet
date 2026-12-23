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
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Quartz.Impl.AdoJobStore;
using Quartz.Spi;
using Quartz.Tests.Unit.Core;
using Quartz.Util;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// The persistent store's <c>SchedulerStarted</c> failing once it has started a loop, and being called again, as
/// the scheduler's next start does: the store stops what the failed call started, so one misfire handler and one
/// check-in loop run after it, never two.
/// </summary>
/// <remarks>
/// <para>
/// No database: the recovery, the check-in and the misfire pass are the test's own, and each loop is told apart by
/// the lock requestor id it keeps for its lifetime. The recovery failing on a real one, the failure an unclustered
/// store meets, is in <c>FailedFirstStartSqliteTest</c>.
/// </para>
/// <para>
/// A failed first check-in is logged and passed over, so a clustered store fails only where a thread cannot be
/// created, or in an override of <c>SchedulerStarted</c>, which is <c>virtual</c> on this branch. The first is
/// stood in for by the instance name, which each loop's thread is named after, throwing as it is read.
/// </para>
/// <para>
/// A store shut down while it is starting is the other start-up that must leave nothing running: the shutdown does
/// not wait for it, and finds no loop to stop yet.
/// </para>
/// </remarks>
public sealed class FailedStoreStartTest
{
    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private ObservedStore store;

    [SetUp]
    public void CreateStore()
    {
        store = new ObservedStore();
    }

    [TearDown]
    public async Task ShutDownStore()
    {
        await store.Shutdown();
    }

    /// <summary>
    /// An override that calls the base and then throws: the base completed, so nothing of it failed, and it is
    /// called again all the same.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AStartWhoseOverrideThrewAfterTheBaseIsStartedAgainWithOneOfEachLoop(bool clustered)
    {
        store.Clustered = clustered;
        store.FailOnceAfterTheBase = true;

        Func<Task> failed = () => store.SchedulerStarted();
        await failed.Should().ThrowAsync<InvalidOperationException>().WithMessage("The override failed.");

        await store.SchedulerStarted();

        (await LoopsRunning(store.MisfirePasses)).Should().ContainSingle("the failed start's misfire handler was stopped before the next one's was started");
        if (clustered)
        {
            (await LoopsRunning(store.CheckIns)).Should().ContainSingle("and so was its check-in loop");
        }
        else
        {
            store.Recoveries.Should().Be(2, "the store cannot tell that its own part completed, and recovering twice is safe while nothing has fired");
        }
    }

    /// <summary>
    /// A clustered start that fails where the cluster manager (0) or the misfire handler (1) creates its thread
    /// leaves no loop behind it, and the next one runs one of each.
    /// </summary>
    [TestCase(0)]
    [TestCase(1)]
    public async Task AClusteredStartThatCannotCreateAThreadStopsWhatItStarted(int threadsBefore)
    {
        store.Clustered = true;
        store.FailToNameAThreadAfter(threadsBefore);

        Func<Task> failed = () => store.SchedulerStarted();
        await failed.Should().ThrowAsync<InvalidOperationException>().WithMessage("A thread could not be created.");

        int checkIns = store.CheckIns.Count;
        await Task.Delay(300);
        store.CheckIns.Count.Should().Be(checkIns, "a node whose start failed does not go on checking in");
        store.MisfirePasses.Count.Should().Be(0);

        await store.SchedulerStarted();

        (await LoopsRunning(store.CheckIns)).Should().ContainSingle();
        (await LoopsRunning(store.MisfirePasses)).Should().ContainSingle();
    }

    /// <summary>
    /// The check-in of the start after a failed one is a first check-in again: the node stopped checking in, so
    /// its peers may have recovered it meanwhile, and it joins the cluster as any starting node does.
    /// </summary>
    [Test]
    public async Task TheNextStartsCheckInIsAFirstCheckInAgain()
    {
        store.Clustered = true;
        store.FailToNameAThreadAfter(1);

        Func<Task> failed = () => store.SchedulerStarted();
        await failed.Should().ThrowAsync<InvalidOperationException>();
        Guid firstLoop = store.CheckIns.Entries[0].Requestor;

        await store.SchedulerStarted();

        store.CheckIns.Entries.First(x => x.Requestor != firstLoop).First.Should().BeTrue();
        await WithPatience(store.CheckIns.Reaches(store.CheckIns.Count + 2));
        store.CheckIns.Entries.Count(x => x.First).Should().Be(2, "one for each start");
    }

    /// <summary>
    /// A store whose start failed part-way shuts down, whichever of its loops got its thread.
    /// </summary>
    [TestCase(0)]
    [TestCase(1)]
    public async Task AStoreWhoseClusteredStartFailedShutsDown(int threadsBefore)
    {
        store.Clustered = true;
        store.FailToNameAThreadAfter(threadsBefore);

        Func<Task> failed = () => store.SchedulerStarted();
        await failed.Should().ThrowAsync<InvalidOperationException>();

        Func<Task> shutdown = () => WithPatience(store.Shutdown());
        await shutdown.Should().NotThrowAsync();
    }

    /// <summary>
    /// A store shut down during its first check-in, clustered, or its recovery, unclustered: the shutdown finds no
    /// loop to stop and does not wait, and the start then starts none, and says why it failed.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AStoreShutDownWhileItIsStartingLeavesNoThreadBehind(bool clustered)
    {
        store.Clustered = clustered;
        TaskCompletionSource<bool> entered = NewSource();
        TaskCompletionSource<bool> release = NewSource();
        store.OnStartUpWork = () =>
        {
            entered.TrySetResult(true);
            return release.Task;
        };
        StoreThreads threads = new StoreThreads();

        Task start = threads.Watch(() => store.SchedulerStarted());
        await WithPatience(entered.Task);
        await WithPatience(store.Shutdown());
        start.IsCompleted.Should().BeFalse("the premise: the shutdown did not wait for the start");
        release.SetResult(true);
        Exception failure = await FailureOf(start);

        (await threads.LeftBehind()).Should().BeEmpty("nothing stops a thread created after the shutdown looked for one, and it keeps the process alive");
        store.MisfirePasses.Count.Should().Be(0, "the store is closed");
        ShouldSayTheSchedulerWasShutDown(failure);
    }

    /// <summary>
    /// A shutdown that comes as a loop's thread is being created, too late for the start's look before it and too
    /// early to find the thread: the start looks again once the thread can be found, and stops it.
    /// </summary>
    [TestCase(false, 0)]
    [TestCase(true, 0)]
    [TestCase(true, 1)]
    public async Task AThreadCreatedBesideAShutdownIsStopped(bool clustered, int threadsBefore)
    {
        store.Clustered = clustered;
        store.WhenNamingAThreadAfter(threadsBefore, () => store.Shutdown().GetAwaiter().GetResult());
        StoreThreads threads = new StoreThreads();

        Exception failure = await FailureOf(threads.Watch(() => store.SchedulerStarted()));

        (await threads.LeftBehind()).Should().BeEmpty();
        ShouldSayTheSchedulerWasShutDown(failure);
    }

    /// <summary>
    /// A store shut down before its start begins starts nothing. The scheduler looks for a shutdown before it starts
    /// the store, and one can still come after that.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AStoreShutDownBeforeItsStartStartsNothing(bool clustered)
    {
        store.Clustered = clustered;
        StoreThreads threads = new StoreThreads();
        await store.Shutdown();

        Exception failure = await FailureOf(threads.Watch(() => store.SchedulerStarted()));

        (await threads.LeftBehind()).Should().BeEmpty();
        store.CheckIns.Count.Should().Be(0);
        store.Recoveries.Should().Be(0);
        ShouldSayTheSchedulerWasShutDown(failure);
    }

    /// <summary>A store that started runs its loops, and its shutdown ends their threads.</summary>
    [TestCase(false, 1)]
    [TestCase(true, 2)]
    public async Task AStartedStoreShutsDownWithItsThreads(bool clustered, int loops)
    {
        store.Clustered = clustered;
        StoreThreads threads = new StoreThreads();

        await threads.Watch(() => store.SchedulerStarted());

        (await LoopsRunning(store.MisfirePasses)).Should().ContainSingle();
        if (clustered)
        {
            (await LoopsRunning(store.CheckIns)).Should().ContainSingle();
        }

        threads.Seen.Should().HaveCount(loops).And.OnlyContain(x => x.IsAlive);

        await WithPatience(store.Shutdown());

        (await threads.LeftBehind()).Should().BeEmpty();
    }

    /// <summary>
    /// A store that shut down and is started again by a new scheduler, as one the container holds is, stops the loops
    /// of its last run a second time, to no effect, and joins the cluster as any starting node does: its first
    /// check-in is one again.
    /// </summary>
    [Test]
    public async Task AStoreStartedAgainByANewSchedulerJoinsTheClusterAgain()
    {
        store.Clustered = true;
        StoreThreads threads = new StoreThreads();
        await store.Initialize(A.Fake<ITypeLoadHelper>(), A.Fake<ISchedulerSignaler>());
        await threads.Watch(() => store.SchedulerStarted());
        (await LoopsRunning(store.CheckIns)).Should().ContainSingle();
        await WithPatience(store.Shutdown());
        (await threads.LeftBehind()).Should().BeEmpty();
        int lastRun = store.CheckIns.Count;

        await store.Initialize(A.Fake<ITypeLoadHelper>(), A.Fake<ISchedulerSignaler>());
        await WithPatience(threads.Watch(() => store.SchedulerStarted()));

        store.CheckIns.Entries[lastRun].First.Should().BeTrue("the node recovers what its last run left, as a restarted one does");
        store.CheckIns.Entries[lastRun].Requestor.Should().NotBe(store.CheckIns.Entries[0].Requestor);
        (await LoopsRunning(store.CheckIns)).Should().ContainSingle();
        (await LoopsRunning(store.MisfirePasses)).Should().ContainSingle();
        store.CheckIns.Entries.Count(x => x.First).Should().Be(2, "one for each run");

        await WithPatience(store.Shutdown());
        threads.Seen.Should().HaveCount(4, "two loops for each run");
        (await threads.LeftBehind()).Should().BeEmpty();
    }

    /// <summary>
    /// A store started again acquires nothing until its new run has checked in, though the last run had, and though
    /// a misfire pass of the last run has outlived its shutdown: a start that overlaps the new scheduler's first has
    /// the scheduling loop ask at any time, and the check-in would recover what it was given.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AStoreStartedAgainAcquiresNothingUntilItHasCheckedInAgain(bool lastRunIsStillBusy)
    {
        store.Clustered = true;
        TaskCompletionSource<bool> busy = NewSource();
        TaskCompletionSource<bool> idle = NewSource();
        if (lastRunIsStillBusy)
        {
            store.OnMisfirePass = () =>
            {
                busy.TrySetResult(true);
                return idle.Task;
            };
        }
        else
        {
            busy.SetResult(true);
        }

        await store.Initialize(A.Fake<ITypeLoadHelper>(), A.Fake<ISchedulerSignaler>());
        await store.SchedulerStarted();
        await WithPatience(busy.Task);
        await Acquire();
        store.Acquisitions.Should().Be(1, "the premise: the last run had checked in");
        await WithPatience(store.Shutdown());
        store.OnMisfirePass = () => Task.CompletedTask;

        TaskCompletionSource<bool> checkingIn = NewSource();
        TaskCompletionSource<bool> checkedIn = NewSource();
        store.OnStartUpWork = () =>
        {
            checkingIn.TrySetResult(true);
            return checkedIn.Task;
        };
        await store.Initialize(A.Fake<ITypeLoadHelper>(), A.Fake<ISchedulerSignaler>());
        Task start = store.SchedulerStarted();
        await Acquire();
        await WithPatience(checkingIn.Task);
        await Acquire();
        store.Acquisitions.Should().Be(1, "the new run has yet to check in");

        checkedIn.SetResult(true);
        await WithPatience(start);
        await Acquire();
        store.Acquisitions.Should().Be(2);
        idle.TrySetResult(true);

        Task Acquire() => store.AcquireNextTriggers(DateTimeOffset.UtcNow, 1, TimeSpan.Zero, executionLimits: null);
    }

    /// <summary>A start that a shutdown ends does not tell the listeners that its first check-in failed.</summary>
    [Test]
    public async Task AStartEndedByAShutdownTellsNoListenerOfItsFailedCheckIn()
    {
        store.Clustered = true;
        TaskCompletionSource<bool> entered = NewSource();
        TaskCompletionSource<bool> release = NewSource();
        store.OnStartUpWork = async () =>
        {
            entered.TrySetResult(true);
            await release.Task;
            throw new InvalidOperationException("The database is down.");
        };
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        await store.Initialize(A.Fake<ITypeLoadHelper>(), signaler);

        Task start = store.SchedulerStarted();
        await WithPatience(entered.Task);
        await WithPatience(store.Shutdown());
        release.SetResult(true);

        ShouldSayTheSchedulerWasShutDown(await FailureOf(start));
        A.CallTo(() => signaler.NotifySchedulerListenersError(A<string>._, A<SchedulerException>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>A listener that shuts the scheduler down when it hears of the failed check-in finds both loops.</summary>
    [Test]
    public async Task AShutdownFromAListenerToldOfTheFailedCheckInStopsBothLoops()
    {
        store.Clustered = true;
        store.OnStartUpWork = () => throw new InvalidOperationException("The database is down.");
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        A.CallTo(() => signaler.NotifySchedulerListenersError(A<string>._, A<SchedulerException>._, A<CancellationToken>._))
            .ReturnsLazily(() => store.Shutdown());
        await store.Initialize(A.Fake<ITypeLoadHelper>(), signaler);
        StoreThreads threads = new StoreThreads();

        await WithPatience(threads.Watch(() => store.SchedulerStarted()));

        (await threads.LeftBehind()).Should().BeEmpty();
        threads.Seen.Should().HaveCount(2, "the listeners hear of it once both loops run");
    }

    /// <summary>
    /// A misfire handler shut down before its loop is queued, as by a store's shutdown between the two, refuses the
    /// loop quietly: its thread is gone, and queueing on it throws.
    /// </summary>
    [Test]
    public async Task AMisfireHandlerShutDownBeforeItsLoopIsQueuedRunsNone()
    {
        MisfireHandler handler = new MisfireHandler(store);
        await WithPatience(handler.Shutdown());

        Action initialize = () => handler.Initialize();

        initialize.Should().NotThrow();
        await WithPatience(handler.Shutdown());
        store.MisfirePasses.Count.Should().Be(0);
    }

    /// <summary>A cluster manager shut down before or during its first check-in creates no thread.</summary>
    [Test]
    public async Task AClusterManagerShutDownBeforeItsLoopCreatesNoThread()
    {
        ClusterManager manager = new ClusterManager(store);
        StoreThreads threads = new StoreThreads();
        await WithPatience(manager.Shutdown());

        await WithPatience(threads.Watch(() => manager.Initialize()));

        (await threads.LeftBehind()).Should().BeEmpty();
        threads.Seen.Should().BeEmpty();
        manager.CheckInsEnded.Should().BeTrue();
    }

    /// <summary>A misfire handler whose loop never started has a thread to release and no loop to wait for.</summary>
    [Test]
    public async Task AMisfireHandlerWhoseLoopNeverStartedShutsDown()
    {
        MisfireHandler handler = new MisfireHandler(store);

        Func<Task> shutdown = () => WithPatience(handler.Shutdown());

        await shutdown.Should().NotThrowAsync();
    }

    /// <summary>A cluster manager that never got past its first check-in has neither.</summary>
    [Test]
    public async Task AClusterManagerWhoseLoopNeverStartedShutsDown()
    {
        ClusterManager manager = new ClusterManager(store);

        Func<Task> shutdown = () => WithPatience(manager.Shutdown());

        await shutdown.Should().NotThrowAsync();
    }

    /// <summary>
    /// A loop its thread never picked up, as when a start fails right after queueing it and the store disposes the
    /// thread, has ended once its token is cancelled: it never runs, and is never completed either.
    /// </summary>
    [Test]
    public void ALoopCancelledBeforeItsThreadStartedItNeverRuns()
    {
        Task<Task> queued = new Task<Task>(() => Task.CompletedTask);
        queued.Start(new NeverRunningScheduler());
        using CancellationTokenSource loop = new CancellationTokenSource();

        ClusterManager.NeverRuns(queued, loop.Token).Should().BeFalse("a loop still queued may yet run while its token is not cancelled");

        loop.Cancel();

        queued.Status.Should().Be(TaskStatus.WaitingToRun, "the premise: the thread never picked it up");
        ClusterManager.NeverRuns(queued, loop.Token).Should().BeTrue("picked up now, it finds its token cancelled and does nothing");
        ClusterManager.NeverRuns(Task.FromResult(Task.CompletedTask), loop.Token).Should().BeFalse("a loop that started is judged by its own completion");
    }

    /// <summary>The loops heard from over the next twenty passes, each by its requestor id.</summary>
    private static async Task<IReadOnlyList<Guid>> LoopsRunning(CallLog<Pass> passes)
    {
        int heard = passes.Count;
        await WithPatience(passes.Reaches(heard + 20));
        return passes.Entries.Skip(heard).Select(x => x.Requestor).Distinct().ToList();
    }

    private static void ShouldSayTheSchedulerWasShutDown(Exception failure)
    {
        failure.Should().BeOfType<OperationCanceledException>("the shutdown ended the start, which did not fail and did not complete")
            .Which.Message.Should().Be("The Scheduler was shut down while it was starting.");
    }

    /// <summary>What a start failed with, or <see langword="null" /> when it did not.</summary>
    private static async Task<Exception> FailureOf(Task start)
    {
        (await Task.WhenAny(start, Task.Delay(patience))).Should().BeSameAs(start, "nothing here waits for long");
        try
        {
            await start;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private static TaskCompletionSource<bool> NewSource()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Awaits a task that a regression could leave waiting. Task.WaitAsync is not on net472.</summary>
    private static async Task WithPatience(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(patience))).Should().BeSameAs(task, "nothing here waits for long");
        await task;
    }

    /// <summary>One pass of a loop: whose, and whether it was a check-in made as a first one.</summary>
    private sealed record Pass(Guid Requestor, bool First);

    /// <summary>
    /// The shipped store's start-up over no database, its loops running every few milliseconds and recording
    /// each pass.
    /// </summary>
    private sealed class ObservedStore : JobStoreSupport
    {
        private int recoveries;
        private int acquisitions;
        private int threadsUntilAction = -1;
        private Action whenNamingAThread;

        public ObservedStore()
        {
            InstanceName = "orders";
            InstanceId = "node-a";
            ClusterCheckinInterval = TimeSpan.FromMilliseconds(10);
            MisfireHandlerFrequency = TimeSpan.FromMilliseconds(10);

            // So that every misfire pass takes the lock, which is where its requestor is seen.
            DoubleCheckLockMisfireHandler = false;
            LockHandler = new RecordingLockHandler(MisfirePasses);

            // What Initialize asks for.
            DataSource = "none";
            ConnectionManager = A.Fake<IDbConnectionManager>();
        }

        protected override IDriverDelegate Delegate { get; } = A.Fake<IDriverDelegate>();

        public CallLog<Pass> CheckIns { get; } = new CallLog<Pass>();

        public CallLog<Pass> MisfirePasses { get; } = new CallLog<Pass>();

        public int Recoveries => Volatile.Read(ref recoveries);

        public bool FailOnceAfterTheBase { get; set; }

        /// <summary>What the first check-in and the recovery wait for.</summary>
        public Func<Task> OnStartUpWork { get; set; } = () => Task.CompletedTask;

        /// <summary>What a pass of the misfire handler waits for.</summary>
        public Func<Task> OnMisfirePass { get; set; } = () => Task.CompletedTask;

        /// <summary>How many times an acquisition has got as far as the database.</summary>
        public int Acquisitions => Volatile.Read(ref acquisitions);

        /// <summary>
        /// Fails the start as it names a loop's thread, once <paramref name="threads" /> have been named: the
        /// cluster manager's is the first of a clustered start, the misfire handler's the second.
        /// </summary>
        public void FailToNameAThreadAfter(int threads)
        {
            WhenNamingAThreadAfter(threads, () => throw new InvalidOperationException("A thread could not be created."));
        }

        /// <summary>
        /// Runs <paramref name="action" /> as the start names a loop's thread, once <paramref name="threads" /> have
        /// been named.
        /// </summary>
        public void WhenNamingAThreadAfter(int threads, Action action)
        {
            whenNamingAThread = action;
            Volatile.Write(ref threadsUntilAction, threads);
        }

        public override string InstanceName
        {
            get
            {
                if (Volatile.Read(ref threadsUntilAction) >= 0 && Interlocked.Decrement(ref threadsUntilAction) == -1)
                {
                    whenNamingAThread();
                }

                return base.InstanceName;
            }
            set => base.InstanceName = value;
        }

        public override async Task SchedulerStarted(CancellationToken cancellationToken = default)
        {
            await base.SchedulerStarted(cancellationToken);
            if (FailOnceAfterTheBase)
            {
                FailOnceAfterTheBase = false;
                throw new InvalidOperationException("The override failed.");
            }
        }

        protected override Task RecoverJobs(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref recoveries);
            return OnStartUpWork();
        }

        protected internal override async Task<bool> DoCheckin(Guid requestorId, CancellationToken cancellationToken = default)
        {
            bool first = firstCheckIn;
            firstCheckIn = false;
            LastCheckin = DateTimeOffset.UtcNow;
            CheckIns.Record(new Pass(requestorId, first));
            if (first)
            {
                await OnStartUpWork();
            }

            return false;
        }

        public override async Task<RecoverMisfiredJobsResult> RecoverMisfiredJobs(ConnectionAndTransactionHolder conn, bool recovering, CancellationToken cancellationToken = default)
        {
            await OnMisfirePass();
            return RecoverMisfiredJobsResult.NoOp;
        }

        protected override Task<IReadOnlyCollection<IOperableTrigger>> AcquireNextTrigger(
            ConnectionAndTransactionHolder conn,
            DateTimeOffset noLaterThan,
            int maxCount,
            TimeSpan timeWindow,
            Dictionary<string, int?> executionLimits,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref acquisitions);
            return Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(Array.Empty<IOperableTrigger>());
        }

        protected override Task<int> RecoverStaleAcquiredTriggers(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(0);
        }

        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            return new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        }

        protected override Task<T> ExecuteInLock<T>(string lockName, Func<ConnectionAndTransactionHolder, Task<T>> txCallback, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(default(T));
        }
    }

    /// <summary>A task scheduler that takes tasks and never runs them, as a disposed dispatch thread does.</summary>
    private sealed class NeverRunningScheduler : TaskScheduler
    {
        protected override IEnumerable<Task> GetScheduledTasks() => Enumerable.Empty<Task>();

        protected override void QueueTask(Task task)
        {
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
    }

    private sealed class RecordingLockHandler : ISemaphore
    {
        private readonly CallLog<Pass> passes;

        public RecordingLockHandler(CallLog<Pass> passes)
        {
            this.passes = passes;
        }

        public bool RequiresConnection => false;

        public Task<bool> ObtainLock(Guid requestorId, ConnectionAndTransactionHolder conn, string lockName, CancellationToken cancellationToken = default)
        {
            passes.Record(new Pass(requestorId, First: false));
            return Task.FromResult(true);
        }

        public Task ReleaseLock(Guid requestorId, string lockName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
