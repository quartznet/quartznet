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
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// What a shutdown that does not wait for its jobs still owes the schedule (#3746).
/// </summary>
/// <remarks>
/// Two firings are at stake and they are different firings. One has been committed to the job store —
/// <c>TriggersFired</c> has run, the trigger has moved past it — but not yet handed to the thread pool;
/// dropping that one loses an occurrence outright, because nothing but a job asking for recovery ever
/// gets it back. The other is already executing, and what it owes the store is the completion that
/// unblocks its trigger and deletes its fired-trigger row; losing that one leaves a schedule stopped
/// until a peer times the departed node out, which on a default cluster is half a minute and outside a
/// cluster is until the node next starts.
/// </remarks>
[NonParallelizable]
public class UnwaitedShutdownTest
{
    private static readonly TimeSpan waitLimit = TimeSpan.FromSeconds(30);

    public enum PoolKind
    {
        /// <summary>A pool of Quartz's own, whose wait for a free thread the firing loop can wake.</summary>
        Quartz,

        /// <summary>An <see cref="IThreadPool" /> the application wrote, which only its own shutdown wakes.</summary>
        Foreign
    }

    [SetUp]
    public void ResetJobs()
    {
        CountingJob.Reset();
        ParkingJob.Reset();
    }

    /// <summary>
    /// The scheduler's own firing loop is stopped before the thread pool is closed to new work, so a
    /// firing it has already committed to the store is still dispatched.
    /// </summary>
    /// <remarks>
    /// The store double parks the loop between <c>TriggersFired</c> and the dispatch, which is the
    /// window the loss lived in: it is a real window, not a contrived one, because the acquisition
    /// cycle takes the cluster lock and a database round trip while a shutdown running on another
    /// thread needs neither.
    /// </remarks>
    [TestCase(PoolKind.Quartz)]
    [TestCase(PoolKind.Foreign)]
    public async Task AShutdownThatDidNotWaitStillRunsTheFiringItHadAlreadyCommitted(PoolKind poolKind)
    {
        GateAfterFiringStore store = new GateAfterFiringStore();
        IRecordingThreadPool pool = poolKind == PoolKind.Quartz
            ? new RecordingThreadPool()
            : new ForeignRecordingThreadPool(new DefaultThreadPool());

        IScheduler scheduler = await CreateScheduler("unwaited-shutdown-keeps-the-firing", pool, store);

        await scheduler.ScheduleJob(
            JobBuilder.Create<CountingJob>().WithIdentity("counted").Build(),
            TriggerBuilder.Create().WithIdentity("counted").StartNow().Build());

        await scheduler.Start();

        // The firing is now in the store — the trigger has been advanced past it — and the loop is
        // holding it, one statement short of handing it to the pool.
        await WithTimeout(store.FiringCommitted, waitLimit);

        Task shutdown = scheduler.Shutdown(waitForJobsToComplete: false);

        // Released the moment the pool is closed to new work, which is what the loop used to wake up
        // to and be refused by; where the loop is stopped first, no such call comes and the short
        // delay is what lets it finish its cycle instead.
        await Task.WhenAny(pool.ClosedToNewWork, Task.Delay(TimeSpan.FromSeconds(1)));
        store.ReleaseFiring();

        await WithTimeout(shutdown, waitLimit);

        CountingJob.Executions.Should().Be(1,
            "TriggersFired has already committed this firing and advanced the trigger, so a shutdown "
            + "that refuses to dispatch it loses the occurrence outright — the trigger will not offer "
            + "it again, and only a job that asked for recovery would ever get it back");
    }

    /// <summary>
    /// An execution that ends while the shutdown is still under way reports its completion to a store
    /// that is still open, rather than to one that has already been torn down.
    /// </summary>
    /// <remarks>
    /// Stated as an ordering rather than as a state, because the state a lost completion leaves is the
    /// job store's business and every store leaves a different one: the in-memory store shrugs it off,
    /// the ADO store answers "JobStore is shutdown" and leaves the trigger BLOCKED with its
    /// fired-trigger row in place. What is common to all of them is that the update has to reach the
    /// store before the store is told to close.
    /// </remarks>
    [Test]
    public async Task AShutdownThatDidNotWaitLetsAnInFlightCompletionReachTheStore()
    {
        RecordingJobStore store = new RecordingJobStore();

        IScheduler scheduler = await CreateScheduler("unwaited-shutdown-settles-its-books", new DefaultThreadPool(), store);

        await scheduler.ScheduleJob(
            JobBuilder.Create<ParkingJob>().WithIdentity("parked").Build(),
            TriggerBuilder.Create().WithIdentity("parked").StartNow().Build());

        await scheduler.Start();
        await WithTimeout(ParkingJob.Started, waitLimit);

        // The job ends a fraction of a second after the node is told to come down, which is the
        // ordinary shape of an interrupted firing: it was already running, and it finishes while the
        // shutdown is still working through its steps.
        Task release = Task.Run(async () =>
        {
            await Task.Delay(200);
            ParkingJob.Release();
        });

        await scheduler.Shutdown(waitForJobsToComplete: false);
        await release;

        store.Events.Should().Equal(new[] { RecordingJobStore.CompletionRecorded, RecordingJobStore.StoreShutDown },
            "a firing that ran to completion has to be recorded as complete by the node that ran it, "
            + "whether or not that node waited for it — a completion issued after the store has closed "
            + "is refused, and the firing's bookkeeping is left for somebody else to do");
    }

    /// <summary>
    /// The short window an unwaited shutdown gives its executions is not a wait for them, and stopping
    /// the firing loop first does not make it one either, even when the job holds the pool's only thread
    /// and the loop is waiting for it.
    /// </summary>
    /// <remarks>
    /// The job outlasts the window, because the window is exactly what could be mistaken for the wait
    /// this test says does not happen. With every thread taken the loop is inside
    /// <see cref="IThreadPool.BlockForAvailableThreads" />, which until the pool shuts down waits for
    /// a job to end. A pool of Quartz's own wakes that wait when the loop is halted. A pool the
    /// application wrote cannot be told to, so the loop is given the window and then left for the pool's
    /// own shutdown to wake, as it always was.
    /// </remarks>
    [TestCase(PoolKind.Quartz)]
    [TestCase(PoolKind.Foreign)]
    public async Task AShutdownThatDidNotWaitDoesNotWaitForAJobHoldingEveryThread(PoolKind poolKind)
    {
        TimeSpan jobDuration = TimeSpan.FromSeconds(10);
        DefaultThreadPool quartzPool = new DefaultThreadPool { MaxConcurrency = 1 };
        IThreadPool pool = poolKind == PoolKind.Quartz ? quartzPool : new ForeignRecordingThreadPool(quartzPool);

        IScheduler scheduler = await CreateScheduler("unwaited-shutdown-does-not-wait", pool, new RAMJobStore());

        await scheduler.ScheduleJob(
            JobBuilder.Create<ParkingJob>().WithIdentity("parked").Build(),
            TriggerBuilder.Create().WithIdentity("parked").StartNow().Build());

        await scheduler.Start();
        await WithTimeout(ParkingJob.Started, waitLimit);

        // Long enough for the loop to come round to the pool again and find it full.
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        // The job ends of its own accord well after a shutdown that did not wait should be over.
        Task release = Task.Run(async () =>
        {
            await Task.Delay(jobDuration);
            ParkingJob.Release();
        });

        Stopwatch stopwatch = Stopwatch.StartNew();
        await scheduler.Shutdown(waitForJobsToComplete: false);
        stopwatch.Stop();

        stopwatch.Elapsed.Should().BeLessThan(jobDuration,
            "a shutdown that was told not to wait for its jobs must come back long before the job it "
            + "abandoned does");

        ParkingJob.Finished.IsCompleted.Should().BeFalse(
            "the job is still running, which is what 'did not wait' means — it is left to finish on its "
            + "own thread");

        ParkingJob.Release();
        await release;
    }

    private static async Task<IScheduler> CreateScheduler(string name, IThreadPool pool, IJobStore store)
    {
        string schedulerName = name + "-" + Guid.NewGuid().ToString("N");
        DirectSchedulerFactory.Instance.CreateScheduler(schedulerName, "node", pool, store);
        return await DirectSchedulerFactory.Instance.GetScheduler(schedulerName);
    }

    private static async Task WithTimeout(Task task, TimeSpan timeout)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(timeout));
        if (completed != task)
        {
            throw new TimeoutException($"Operation did not complete within {timeout}.");
        }

        await task;
    }

    /// <summary>
    /// Counts what actually ran.
    /// </summary>
    public sealed class CountingJob : IJob
    {
        private static int executions;

        public static int Executions => Volatile.Read(ref executions);

        public static void Reset() => Interlocked.Exchange(ref executions, 0);

        public Task Execute(IJobExecutionContext context)
        {
            Interlocked.Increment(ref executions);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Runs until the test lets it stop, so that a shutdown can be asked for while it is inside.
    /// </summary>
    public sealed class ParkingJob : IJob
    {
        private static TaskCompletionSource<bool> started = NewSource();
        private static TaskCompletionSource<bool> release = NewSource();
        private static TaskCompletionSource<bool> finished = NewSource();

        public static Task Started => started.Task;

        public static Task Finished => finished.Task;

        public static void Reset()
        {
            release.TrySetResult(true);
            started = NewSource();
            release = NewSource();
            finished = NewSource();
        }

        public static void Release() => release.TrySetResult(true);

        public async Task Execute(IJobExecutionContext context)
        {
            started.TrySetResult(true);

            // Deliberately not the job's own token: what is under test is a node coming down while a
            // firing is in flight, and a firing that turned into a cancellation here would be a
            // different case with a different answer.
            await release.Task.ConfigureAwait(false);
            finished.TrySetResult(true);
        }

        private static TaskCompletionSource<bool> NewSource()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>
    /// Holds the scheduler's firing loop between the firing and the dispatch, which is the only place a
    /// committed occurrence can still be dropped.
    /// </summary>
    private sealed class GateAfterFiringStore : RAMJobStore
    {
        private readonly TaskCompletionSource<bool> firingCommitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> releaseFiring = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FiringCommitted => firingCommitted.Task;

        public void ReleaseFiring() => releaseFiring.TrySetResult(true);

        public override async Task<IReadOnlyCollection<TriggerFiredResult>> TriggersFired(
            IReadOnlyCollection<IOperableTrigger> triggers,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<TriggerFiredResult> fired = await base.TriggersFired(triggers, cancellationToken).ConfigureAwait(false);

            if (fired.Any(x => x.TriggerFiredBundle != null))
            {
                firingCommitted.TrySetResult(true);
                await releaseFiring.Task.ConfigureAwait(false);
            }

            return fired;
        }
    }

    /// <summary>
    /// Records the two events whose order is the promise: the completion of the firing that was in
    /// flight, and the store being told to close.
    /// </summary>
    private sealed class RecordingJobStore : RAMJobStore
    {
        public const string CompletionRecorded = "completion recorded";
        public const string StoreShutDown = "job store shut down";

        private readonly List<string> events = new List<string>();

        public List<string> Events
        {
            get
            {
                lock (events)
                {
                    return events.ToList();
                }
            }
        }

        public override async Task TriggeredJobComplete(
            IOperableTrigger trigger,
            IJobDetail jobDetail,
            SchedulerInstruction triggerInstCode,
            CancellationToken cancellationToken = default)
        {
            await base.TriggeredJobComplete(trigger, jobDetail, triggerInstCode, cancellationToken).ConfigureAwait(false);
            Record(CompletionRecorded);
        }

        public override Task Shutdown(CancellationToken cancellationToken = default)
        {
            Record(StoreShutDown);
            return base.Shutdown(cancellationToken);
        }

        private void Record(string what)
        {
            lock (events)
            {
                events.Add(what);
            }
        }
    }

    /// <summary>
    /// Says when the pool stopped accepting work, which is the instant a firing the loop still holds
    /// becomes undispatchable.
    /// </summary>
    private interface IRecordingThreadPool : IThreadPool
    {
        Task ClosedToNewWork { get; }
    }

    /// <summary>
    /// A pool of Quartz's own that says when it was closed to new work.
    /// </summary>
    /// <remarks>
    /// Derived rather than wrapped, so that the loop sees the pool it would see in production; only
    /// <see cref="IThreadPool.Shutdown" /> is taken over.
    /// </remarks>
    private sealed class RecordingThreadPool : DefaultThreadPool, IRecordingThreadPool
    {
        private readonly TaskCompletionSource<bool> closedToNewWork = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ClosedToNewWork => closedToNewWork.Task;

        void IThreadPool.Shutdown(bool waitForJobsToComplete)
        {
            closedToNewWork.TrySetResult(true);
            Shutdown(waitForJobsToComplete);
        }
    }

    /// <summary>
    /// A pool the application wrote: it forwards to a pool of Quartz's own through
    /// <see cref="IThreadPool" /> alone, so nothing but its own shutdown wakes its wait for a free thread.
    /// </summary>
    private sealed class ForeignRecordingThreadPool : IRecordingThreadPool
    {
        private readonly IThreadPool inner;
        private readonly TaskCompletionSource<bool> closedToNewWork = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public ForeignRecordingThreadPool(IThreadPool inner)
        {
            this.inner = inner;
        }

        public Task ClosedToNewWork => closedToNewWork.Task;

        public int PoolSize => inner.PoolSize;

        public string InstanceId
        {
            set => inner.InstanceId = value;
        }

        public string InstanceName
        {
            set => inner.InstanceName = value;
        }

        public bool RunInThread(Func<Task> runnable) => inner.RunInThread(runnable);

        public int BlockForAvailableThreads() => inner.BlockForAvailableThreads();

        public void Initialize() => inner.Initialize();

        public void Shutdown(bool waitForJobsToComplete = true)
        {
            closedToNewWork.TrySetResult(true);
            inner.Shutdown(waitForJobsToComplete);
        }
    }
}
