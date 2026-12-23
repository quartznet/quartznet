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
using Quartz.Listener;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A first start that fails is continued by the next one, from the step that failed: the job store's
/// <see cref="IJobStore.SchedulerStarted" />, then each plugin's <see cref="ISchedulerPlugin.Start" />. What
/// completed is not run again.
/// </summary>
/// <remarks>
/// <para>
/// Over the in-memory store, made to fail once and to record what it is told; the persistent store's own steps
/// are in <c>FailedStoreStartTest</c> and, on a real database, in <c>FailedFirstStartSqliteTest</c>. Before this,
/// any failure but a refusal left the start marker set, so the next <see cref="IScheduler.Start" /> took the
/// resume path: it told the store the scheduler resumed and set the loop going, and ran none of what the failed
/// start had not reached.
/// </para>
/// <para>
/// <c>main</c> runs starts one at a time. 3.x does not: a start that overlaps another resumes beside it, and the
/// last tests here are about what that leaves for the start after a failed one.
/// </para>
/// </remarks>
public sealed class FailedFirstStartTest
{
    private const string Started = "started";
    private const string Resumed = "resumed";
    private const string Paused = "paused";

    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private readonly List<IScheduler> schedulers = new List<IScheduler>();

    [TearDown]
    public async Task ShutDown()
    {
        foreach (IScheduler scheduler in schedulers)
        {
            await scheduler.Shutdown();
        }

        schedulers.Clear();
    }

    /// <summary>
    /// A store whose start failed, as one whose database was down does, is started again by the next start, and
    /// the plugins, which the failed start never reached, start once.
    /// </summary>
    [Test]
    public async Task AStoreWhoseStartFailedIsStartedAgainAndThePluginsOnce()
    {
        FlakyStore store = new FlakyStore { OnStarted = call => call == 1 ? throw new JobPersistenceException("The database is down.") : Task.CompletedTask };
        RecordingPlugin[] plugins = Plugins(3);
        IScheduler scheduler = await Build(store, plugins);
        StartListener listener = new StartListener();
        scheduler.ListenerManager.AddSchedulerListener(listener);

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<JobPersistenceException>().WithMessage("*database is down*");

        plugins.Should().OnlyContain(x => x.StartCalls == 0, "the start failed before the plugins");
        scheduler.InStandbyMode.Should().BeTrue("a scheduler whose start failed fires nothing");

        await scheduler.Start();

        store.Calls.Should().Equal(new[] { Started, Started }, "the store's start did not complete, so it runs again, and a scheduler that never ran does not resume");
        plugins.Should().OnlyContain(x => x.StartCalls == 1);
        scheduler.InStandbyMode.Should().BeFalse();
        listener.Starting.Should().Be(2, "each start announces itself");
        listener.Started.Should().Be(1, "and the start that completed says so, once");
    }

    /// <summary>
    /// A plugin whose start failed is started again by the next start; the plugins before it are not, and the ones
    /// after it start once.
    /// </summary>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task APluginWhoseStartFailedIsStartedAgainAndOnlyIt(int failing)
    {
        FlakyStore store = new FlakyStore();
        RecordingPlugin[] plugins = Plugins(3);
        plugins[failing].OnStart = (call, _) => call == 1 ? throw new SchedulerException("The plugin could not start.") : Task.CompletedTask;
        IScheduler scheduler = await Build(store, plugins);

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");

        await scheduler.Start();

        store.Calls.Count(x => x == Started).Should().Be(1, "the store's start completed, so it is not run again");
        plugins.Select(x => x.StartCalls).Should().Equal(
            Enumerable.Range(0, 3).Select(i => i == failing ? 2 : 1),
            "the plugin that threw is started again, the others once, before it or after it");
        scheduler.InStandbyMode.Should().BeFalse();
    }

    /// <summary>
    /// A start that fails more than once is continued each time from where the last one stopped.
    /// </summary>
    [Test]
    public async Task EachStartGoesOnFromWhereTheLastOneStopped()
    {
        FlakyStore store = new FlakyStore { OnStarted = call => call == 1 ? throw new JobPersistenceException("The database is down.") : Task.CompletedTask };
        RecordingPlugin[] plugins = Plugins(3);
        plugins[0].OnStart = plugins[2].OnStart = (call, _) => call == 1 ? throw new SchedulerException("The plugin could not start.") : Task.CompletedTask;
        IScheduler scheduler = await Build(store, plugins);

        Func<Task> start = () => scheduler.Start();
        await start.Should().ThrowAsync<JobPersistenceException>();
        await start.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");
        await start.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");
        await start.Should().NotThrowAsync();

        store.Calls.Count(x => x == Started).Should().Be(2);
        plugins.Select(x => x.StartCalls).Should().Equal(2, 1, 2);
    }

    /// <summary>
    /// A start its caller cancelled part-way is one that failed, and the next start continues it.
    /// </summary>
    [Test]
    public async Task AStartCancelledInAPluginIsContinuedByTheNext()
    {
        FlakyStore store = new FlakyStore();
        RecordingPlugin[] plugins = Plugins(2);
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        plugins[0].OnStart = (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        IScheduler scheduler = await Build(store, plugins);

        Func<Task> cancelled = () => scheduler.Start(cancellation.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();

        await scheduler.Start();

        store.Calls.Count(x => x == Started).Should().Be(1);
        plugins.Select(x => x.StartCalls).Should().Equal(2, 1);
    }

    /// <summary>
    /// A scheduler whose first start failed has not started: <see cref="IScheduler.IsStarted" /> and
    /// <see cref="SchedulerMetaData.RunningSince" /> say so, and name the start that completed once one has.
    /// </summary>
    [Test]
    public async Task ASchedulerWhoseFirstStartFailedHasNotStarted()
    {
        FlakyStore store = new FlakyStore { OnStarted = call => call == 1 ? throw new JobPersistenceException("The database is down.") : Task.CompletedTask };
        IScheduler scheduler = await Build(store, Plugins(0));

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<JobPersistenceException>();

        scheduler.IsStarted.Should().BeFalse("the scheduler has not run");
        (await scheduler.GetMetaData()).RunningSince.Should().BeNull();

        DateTimeOffset before = DateTimeOffset.UtcNow;
        await scheduler.Start();

        scheduler.IsStarted.Should().BeTrue();
        (await scheduler.GetMetaData()).RunningSince.Should().BeOnOrAfter(before, "it runs since the start that completed, not the one that failed");
    }

    /// <summary>
    /// A standby between a start that failed after the store had started and the one that continues it tells the
    /// store the scheduler paused. The next start does not start the store again, so it tells it the scheduler
    /// resumed: a store left paused treats the running scheduler as one in standby from then on.
    /// </summary>
    [Test]
    public async Task AStandbyAfterAFailedStartDoesNotLeaveTheStorePaused()
    {
        FlakyStore store = new FlakyStore();
        RecordingPlugin[] plugins = Plugins(2);
        plugins[0].OnStart = (call, _) => call == 1 ? throw new SchedulerException("The plugin could not start.") : Task.CompletedTask;
        IScheduler scheduler = await Build(store, plugins);

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<SchedulerException>();
        await scheduler.Standby();

        await scheduler.Start();

        store.Calls.Should().Equal(Started, Paused, Resumed);
        plugins.Select(x => x.StartCalls).Should().Equal(2, 1);
        scheduler.InStandbyMode.Should().BeFalse();
    }

    /// <summary>
    /// And one before the store has started changes nothing: the next start starts it.
    /// </summary>
    [Test]
    public async Task AStandbyAfterTheStoresStartFailedLeavesTheNextStartToStartIt()
    {
        FlakyStore store = new FlakyStore { OnStarted = call => call == 1 ? throw new JobPersistenceException("The database is down.") : Task.CompletedTask };
        IScheduler scheduler = await Build(store, Plugins(0));

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<JobPersistenceException>();
        await scheduler.Standby();

        await scheduler.Start();

        store.Calls.Should().Equal(Started, Paused, Started);
        scheduler.InStandbyMode.Should().BeFalse();
    }

    /// <summary>
    /// A start that overlaps one still in its first step does not start the store a second time beside it, which
    /// would give a persistent store two misfire handlers and two check-in loops: it resumes, as it always has.
    /// </summary>
    [Test]
    public async Task AStartThatOverlapsAnotherDoesNotStartTheStoreBesideIt()
    {
        TaskCompletionSource<bool> entered = NewSource();
        TaskCompletionSource<bool> release = NewSource();
        FlakyStore store = new FlakyStore { OnStarted = _ => Hold(entered, release) };
        RecordingPlugin[] plugins = Plugins(1);
        IScheduler scheduler = await Build(store, plugins);

        Task first = scheduler.Start();
        await WithPatience(entered.Task);
        await WithPatience(scheduler.Start());

        release.SetResult(true);
        await WithPatience(first);

        store.Calls.Should().Equal(Started, Resumed);
        plugins[0].StartCalls.Should().Be(1);
    }

    /// <summary>
    /// A first start that fails once a start overlapping it has set the loop going is not continued: the store's
    /// start recovers what a stopped scheduler left behind, and would take the firings the running one has in
    /// flight for that. The scheduler stays started, as the overlapping start left it, standby or not.
    /// </summary>
    /// <remarks>
    /// Standby is the reason the loop being paused is not the question: the jobs the loop fired before it are
    /// still running.
    /// </remarks>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AFailedStartIsNotContinuedOnceAnOverlappingOneHasSetTheLoopGoing(bool standby)
    {
        TaskCompletionSource<bool> entered = NewSource();
        TaskCompletionSource<bool> release = NewSource();
        FlakyStore store = new FlakyStore { OnStarted = _ => Hold(entered, release) };
        IScheduler scheduler = await Build(store, Plugins(0));

        Task first = scheduler.Start();
        await WithPatience(entered.Task);
        await WithPatience(scheduler.Start());
        if (standby)
        {
            await scheduler.Standby();
        }

        release.SetException(new JobPersistenceException("The database went down."));
        Func<Task> failed = () => WithPatience(first);
        await failed.Should().ThrowAsync<JobPersistenceException>();

        scheduler.IsStarted.Should().BeTrue("the overlapping start set the loop going");
        await scheduler.Start();

        store.Calls.Count(x => x == Started).Should().Be(1, "recovery must not run over firings that may be in flight");
        store.Calls.Last().Should().Be(Resumed);
        scheduler.InStandbyMode.Should().BeFalse();
    }

    /// <summary>
    /// The same when the first start fails while the overlapping one is still resuming: that one goes on to set
    /// the loop going, so a later start does not recover under it, and neither does one that comes before it has.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AFailedStartIsNotContinuedWhenTheOverlappingOneSetsTheLoopGoingAfterIt(bool startBetween)
    {
        TaskCompletionSource<bool> starting = NewSource();
        TaskCompletionSource<bool> failStart = NewSource();
        TaskCompletionSource<bool> resuming = NewSource();
        TaskCompletionSource<bool> resume = NewSource();
        FlakyStore store = new FlakyStore
        {
            OnStarted = call => call == 1 ? Hold(starting, failStart) : Task.CompletedTask,
            OnResumed = call => call == 1 ? Hold(resuming, resume) : Task.CompletedTask,
        };
        IScheduler scheduler = await Build(store, Plugins(0));

        Task first = scheduler.Start();
        await WithPatience(starting.Task);
        Task overlapping = scheduler.Start();
        await WithPatience(resuming.Task);

        failStart.SetException(new JobPersistenceException("The database went down."));
        Func<Task> failed = () => WithPatience(first);
        await failed.Should().ThrowAsync<JobPersistenceException>();
        if (startBetween)
        {
            await WithPatience(scheduler.Start());
        }

        resume.SetResult(true);
        await WithPatience(overlapping);

        scheduler.IsStarted.Should().BeTrue("the overlapping start set the loop going");
        await WithPatience(scheduler.Start());

        store.Calls.Count(x => x == Started).Should().Be(1, "recovery must not run over firings that may be in flight");
    }

    /// <summary>
    /// A shutdown after a start that failed, with no start after it, tells every plugin and the store to shut
    /// down, whether or not the start reached them.
    /// </summary>
    [Test]
    public async Task AShutdownAfterAFailedStartShutsDownThePluginsAndTheStore()
    {
        FlakyStore store = new FlakyStore();
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].OnStart = (_, _) => throw new SchedulerException("The plugin could not start.");
        IScheduler scheduler = await Build(store, plugins);

        Func<Task> failed = () => scheduler.Start();
        await failed.Should().ThrowAsync<SchedulerException>();

        await WithPatience(scheduler.Shutdown());

        plugins.Should().OnlyContain(x => x.ShutdownCalls == 1, "each plugin was initialized, started or not");
        store.ShutdownCalls.Should().Be(1);
        Func<Task> start = () => scheduler.Start();
        await start.Should().ThrowAsync<SchedulerException>("a scheduler shut down is not started again, whatever became of its first start");
    }

    /// <summary>
    /// A shutdown that comes inside a first start, from a listener that hears of the start (-2) or that the store
    /// tells (-1), or from a plugin, ends the start: a store or a plugin that has been told to shut down is not
    /// started after it, and no listener hears of a start.
    /// </summary>
    [TestCase(-2)]
    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public async Task AShutdownInsideTheStartEndsIt(int step)
    {
        IScheduler scheduler = null;
        FlakyStore store = new FlakyStore();
        RecordingPlugin[] plugins = Plugins(2);
        StartListener listener = new StartListener();
        switch (step)
        {
            case -2:
                listener.OnStarting = () => scheduler.Shutdown();
                break;
            case -1:
                store.OnStarted = _ => scheduler.Shutdown();
                break;
            default:
                plugins[step].OnStart = (_, _) => scheduler.Shutdown();
                break;
        }

        scheduler = await Build(store, plugins);
        scheduler.ListenerManager.AddSchedulerListener(listener);

        Func<Task> start = () => WithPatience(scheduler.Start());

        await start.Should().ThrowAsync<OperationCanceledException>("the scheduler was shut down, so it has not started");
        store.Calls.Count(x => x == Started).Should().Be(step == -2 ? 0 : 1);
        plugins.Select(x => x.StartCalls).Should().Equal(Enumerable.Range(0, 2).Select(i => i <= step ? 1 : 0));
        plugins.Should().OnlyContain(x => x.ShutdownCalls == 1);
        listener.Started.Should().Be(0);
        scheduler.IsShutdown.Should().BeTrue();
    }

    private async Task<IScheduler> Build(FlakyStore store, RecordingPlugin[] plugins)
    {
        string name = $"{nameof(FailedFirstStartTest)}-{Guid.NewGuid():N}";
        DirectSchedulerFactory.Instance.CreateScheduler(
            name,
            "node-a",
            new DefaultThreadPool { MaxConcurrency = 1 },
            store,
            plugins.Select((plugin, index) => (Name: "p" + index, Plugin: (ISchedulerPlugin) plugin)).ToDictionary(x => x.Name, x => x.Plugin),
            TimeSpan.Zero);

        IScheduler scheduler = await DirectSchedulerFactory.Instance.GetScheduler(name);
        schedulers.Add(scheduler);
        return scheduler;
    }

    private static RecordingPlugin[] Plugins(int count)
    {
        return Enumerable.Range(0, count).Select(_ => new RecordingPlugin()).ToArray();
    }

    private static TaskCompletionSource<bool> NewSource()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static Task Hold(TaskCompletionSource<bool> entered, TaskCompletionSource<bool> release)
    {
        entered.TrySetResult(true);
        return release.Task;
    }

    /// <summary>Awaits a task that a regression could leave waiting. Task.WaitAsync is not on net472.</summary>
    private static async Task WithPatience(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(patience))).Should().BeSameAs(task, "nothing here waits for long");
        await task;
    }

    /// <summary>
    /// The in-memory store, recording what the scheduler tells it in order, and failing or waiting where told to.
    /// </summary>
    /// <remarks>
    /// Its <c>SchedulerPaused</c> and <c>SchedulerResumed</c> are not virtual, so the interface is implemented again.
    /// </remarks>
    private sealed class FlakyStore : RAMJobStore, IJobStore
    {
        private readonly List<string> calls = new List<string>();
        private int shutdownCalls;

        /// <summary>What the store's start does, given which call of it this is.</summary>
        public Func<int, Task> OnStarted { get; set; } = _ => Task.CompletedTask;

        /// <summary>What the store does when told the scheduler resumed, given which call of it this is.</summary>
        public Func<int, Task> OnResumed { get; set; } = _ => Task.CompletedTask;

        public List<string> Calls
        {
            get
            {
                lock (calls)
                {
                    return calls.ToList();
                }
            }
        }

        public int ShutdownCalls => Volatile.Read(ref shutdownCalls);

        public override async Task SchedulerStarted(CancellationToken cancellationToken = default)
        {
            await OnStarted(Record(Started));
        }

        async Task IJobStore.SchedulerPaused(CancellationToken cancellationToken)
        {
            Record(Paused);
            await SchedulerPaused(cancellationToken);
        }

        async Task IJobStore.SchedulerResumed(CancellationToken cancellationToken)
        {
            await OnResumed(Record(Resumed));
        }

        public override Task Shutdown(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref shutdownCalls);
            return base.Shutdown(cancellationToken);
        }

        private int Record(string call)
        {
            lock (calls)
            {
                calls.Add(call);
                return calls.Count(x => x == call);
            }
        }
    }

    /// <summary>A plugin that counts its starts and shutdowns, and whose start does what the test says.</summary>
    private sealed class RecordingPlugin : ISchedulerPlugin
    {
        private int startCalls;
        private int shutdownCalls;

        /// <summary>What the plugin's start does, given which call of it this is and its token.</summary>
        public Func<int, CancellationToken, Task> OnStart { get; set; } = (_, _) => Task.CompletedTask;

        public int StartCalls => Volatile.Read(ref startCalls);

        public int ShutdownCalls => Volatile.Read(ref shutdownCalls);

        public Task Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task Start(CancellationToken cancellationToken = default)
        {
            await OnStart(Interlocked.Increment(ref startCalls), cancellationToken);
        }

        public Task Shutdown(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref shutdownCalls);
            return Task.CompletedTask;
        }
    }

    private sealed class StartListener : SchedulerListenerSupport
    {
        private int starting;
        private int started;

        public int Starting => Volatile.Read(ref starting);

        public int Started => Volatile.Read(ref started);

        public Func<Task> OnStarting { get; set; } = () => Task.CompletedTask;

        public override Task SchedulerStarting(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref starting);
            return OnStarting();
        }

        public override Task SchedulerStarted(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref started);
            return Task.CompletedTask;
        }
    }
}
