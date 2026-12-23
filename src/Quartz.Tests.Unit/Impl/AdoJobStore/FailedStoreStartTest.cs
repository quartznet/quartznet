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
using Quartz.Tests.Unit.Core;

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
        private int threadsUntilFailure = -1;

        public ObservedStore()
        {
            InstanceName = "orders";
            InstanceId = "node-a";
            ClusterCheckinInterval = TimeSpan.FromMilliseconds(10);
            MisfireHandlerFrequency = TimeSpan.FromMilliseconds(10);

            // So that every misfire pass takes the lock, which is where its requestor is seen.
            DoubleCheckLockMisfireHandler = false;
            LockHandler = new RecordingLockHandler(MisfirePasses);
        }

        public CallLog<Pass> CheckIns { get; } = new CallLog<Pass>();

        public CallLog<Pass> MisfirePasses { get; } = new CallLog<Pass>();

        public int Recoveries => Volatile.Read(ref recoveries);

        public bool FailOnceAfterTheBase { get; set; }

        /// <summary>
        /// Fails the start as it names a loop's thread, once <paramref name="threads" /> have been named: the
        /// cluster manager's is the first of a clustered start, the misfire handler's the second.
        /// </summary>
        public void FailToNameAThreadAfter(int threads) => Volatile.Write(ref threadsUntilFailure, threads);

        public override string InstanceName
        {
            get
            {
                if (Volatile.Read(ref threadsUntilFailure) >= 0 && Interlocked.Decrement(ref threadsUntilFailure) == -1)
                {
                    throw new InvalidOperationException("A thread could not be created.");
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
            return Task.CompletedTask;
        }

        protected internal override Task<bool> DoCheckin(Guid requestorId, CancellationToken cancellationToken = default)
        {
            bool first = firstCheckIn;
            firstCheckIn = false;
            LastCheckin = DateTimeOffset.UtcNow;
            CheckIns.Record(new Pass(requestorId, first));
            return Task.FromResult(false);
        }

        public override Task<RecoverMisfiredJobsResult> RecoverMisfiredJobs(ConnectionAndTransactionHolder conn, bool recovering, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(RecoverMisfiredJobsResult.NoOp);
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
