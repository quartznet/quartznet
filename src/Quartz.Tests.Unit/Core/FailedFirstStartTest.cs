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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A first start that fails is continued by the next one, from the step that failed: the job store's
/// <see cref="IJobStore.SchedulerStarted" />, then each plugin's <see cref="ISchedulerPlugin.Start" />, then the
/// declared content. What completed is not run again, and the scheduler is Running only once every step has.
/// </summary>
/// <remarks>
/// Over the in-memory store, wrapped to fail once or to count; the persistent store's own steps are in
/// <c>FailedFirstStartSqliteTest</c>. Before this, any failure but a refusal or a cancellation left the start
/// marker set, so the next <see cref="IScheduler.Start" /> took the resume path: it told the store the scheduler
/// resumed and started the loop, and ran none of what the failed start had not reached.
/// </remarks>
public sealed class FailedFirstStartTest
{
    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private readonly List<IScheduler> schedulers = [];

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
        FlakyStore store = null!;
        RecordingPlugin[] plugins = Plugins(3);
        Firings firings = new();
        IScheduler scheduler = await Build(
            nameof(AStoreWhoseStartFailedIsStartedAgainAndThePluginsOnce),
            inner => store = new FlakyStore(inner) { FailStartOnce = true },
            plugins,
            firings: firings);
        StartListener listener = new();
        scheduler.ListenerManager.AddSchedulerListener(listener);

        Func<Task> failed = () => scheduler.Start().AsTask();
        await failed.Should().ThrowAsync<JobPersistenceException>().WithMessage("*database is down*");

        scheduler.Status.Should().Be(SchedulerStatus.Created, "the start did not complete");
        plugins.Should().AllSatisfy(x => x.StartCalls.Should().Be(0, "the start failed before the plugins"));

        // A trigger long past its fire time: the scheduler handles the misfire, and fires the job, once it runs.
        await scheduler.ScheduleJob(
            JobBuilder.Create<RecordingJob>().WithIdentity("late").Build(),
            TriggerBuilder.Create().WithIdentity("late").StartAt(DateTimeOffset.UtcNow.AddMinutes(-10))
                .WithSimpleSchedule(x => x.WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow)).Build());
        MisfireListener misfires = new();
        scheduler.ListenerManager.AddTriggerListener(misfires);

        await scheduler.Start();

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        store.StartedCalls.Should().Be(2, "the store's start did not complete, so it runs again");
        store.ResumedCalls.Should().Be(0, "a scheduler that never ran does not resume");
        plugins.Should().AllSatisfy(x => x.StartCalls.Should().Be(1));
        listener.Starting.Should().Be(2, "each start announces itself");
        listener.Started.Should().Be(1, "and the start that completed says so, once");

        await misfires.Heard.Task.WaitAsync(patience);
        await firings.Fired.Task.WaitAsync(patience);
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
        FlakyStore store = null!;
        RecordingPlugin[] plugins = Plugins(3);
        plugins[failing].FailStartOnce = true;
        IScheduler scheduler = await Build(
            nameof(APluginWhoseStartFailedIsStartedAgainAndOnlyIt) + failing,
            inner => store = new FlakyStore(inner),
            plugins);
        StartListener listener = new();
        scheduler.ListenerManager.AddSchedulerListener(listener);

        Func<Task> failed = () => scheduler.Start().AsTask();
        await failed.Should().ThrowAsync<SchedulerException>().WithMessage("*plugin 'p" + failing + "'*");
        scheduler.Status.Should().Be(SchedulerStatus.Created);

        await scheduler.Start();

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        store.StartedCalls.Should().Be(1, "the store's start completed, so it is not run again");
        store.ResumedCalls.Should().Be(0);
        for (int i = 0; i < plugins.Length; i++)
        {
            plugins[i].StartCalls.Should().Be(i == failing ? 2 : 1,
                "plugin " + i + ": the one that threw is started again, the others once, before it or after it");
        }

        listener.Started.Should().Be(1);
    }

    /// <summary>
    /// <see cref="SchedulerMetadata.RunningSince" /> is when the first start completed: nothing after a start that
    /// failed, since the scheduler has not run, and the time of the start that completed it.
    /// </summary>
    [Test]
    public async Task RunningSinceIsWhenTheFirstStartCompleted()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2031, 6, 17, 10, 0, 0, TimeSpan.Zero));
        IScheduler scheduler = await Build(
            nameof(RunningSinceIsWhenTheFirstStartCompleted),
            inner => new FlakyStore(inner) { FailStartOnce = true },
            [],
            clock: clock);

        Func<Task> failed = () => scheduler.Start().AsTask();
        await failed.Should().ThrowAsync<JobPersistenceException>();
        (await scheduler.GetMetadata()).RunningSince.Should().BeNull("the scheduler has not run");

        clock.Advance(TimeSpan.FromMinutes(5));
        await scheduler.Start();

        (await scheduler.GetMetadata()).RunningSince.Should().Be(clock.GetUtcNow(), "when the start that completed ran");
    }

    /// <summary>
    /// Standing a scheduler down after its first start failed does nothing, as on one never started, and the next
    /// start still continues the first.
    /// </summary>
    [Test]
    public async Task StandbyAfterAFailedStartDoesNothingAndTheNextStartContinues()
    {
        RecordingPlugin[] plugins = Plugins(2);
        plugins[1].FailStartOnce = true;
        IScheduler scheduler = await Build(nameof(StandbyAfterAFailedStartDoesNothingAndTheNextStartContinues), inner => new FlakyStore(inner), plugins);

        Func<Task> failed = () => scheduler.Start().AsTask();
        await failed.Should().ThrowAsync<SchedulerException>();

        await scheduler.Standby();
        scheduler.Status.Should().Be(SchedulerStatus.Created);

        await scheduler.Start();
        scheduler.Status.Should().Be(SchedulerStatus.Running);
        plugins[1].StartCalls.Should().Be(2);
    }

    /// <summary>
    /// A shutdown after a start that failed, with no start after it, tells every plugin and the store to shut down,
    /// and leaves nothing running: the loop never started.
    /// </summary>
    [Test]
    public async Task AShutdownAfterAFailedStartReleasesWhatTheStartSetUp()
    {
        FlakyStore store = null!;
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].FailStartOnce = true;
        IScheduler scheduler = await Build(nameof(AShutdownAfterAFailedStartReleasesWhatTheStartSetUp), inner => store = new FlakyStore(inner), plugins);

        Func<Task> failed = () => scheduler.Start().AsTask();
        await failed.Should().ThrowAsync<SchedulerException>();

        await scheduler.Shutdown().AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        plugins.Should().AllSatisfy(x => x.ShutdownCalls.Should().Be(1, "each plugin was initialized, started or not"));
        plugins[0].TimerRunning.Should().BeFalse("the plugin that started stopped what its start set up");
        store.ShutdownCalls.Should().Be(1);
        Internals(scheduler).schedThread.Running.Should().BeFalse("the loop starts only once the whole start has completed");
    }

    /// <summary>
    /// A start called while another is in progress waits for it rather than taking the resume path beside it, and
    /// returns once that start has completed.
    /// </summary>
    [Test]
    public async Task AStartCalledDuringAnotherWaitsForIt()
    {
        FlakyStore store = null!;
        RecordingPlugin[] plugins = Plugins(2);
        plugins[0].Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler scheduler = await Build(nameof(AStartCalledDuringAnotherWaitsForIt), inner => store = new FlakyStore(inner), plugins);
        StartListener listener = new();
        scheduler.ListenerManager.AddSchedulerListener(listener);

        Task first = scheduler.Start().AsTask();
        await plugins[0].Entered.Task.WaitAsync(patience);

        Task second = scheduler.Start().AsTask();

        second.IsCompleted.Should().BeFalse("the first start is still in its plugin");
        scheduler.Status.Should().Be(SchedulerStatus.Created, "and the scheduler runs only once it has completed");

        plugins[0].Hold!.SetResult();
        await Task.WhenAll(first, second).WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        store.StartedCalls.Should().Be(1);
        store.ResumedCalls.Should().Be(0, "the second start found the scheduler running");
        plugins.Should().AllSatisfy(x => x.StartCalls.Should().Be(1));
        listener.Started.Should().Be(1);
    }

    /// <summary>
    /// A shutdown during a start ends it through its token, waits for it, and only then shuts the plugins down: no
    /// plugin is shut down while its start is running, and none is started after the shutdown has begun.
    /// </summary>
    [Test]
    public async Task AShutdownDuringAStartEndsItAndWaitsForIt()
    {
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler scheduler = await Build(nameof(AShutdownDuringAStartEndsItAndWaitsForIt), inner => new FlakyStore(inner), plugins);

        Task start = scheduler.Start().AsTask();
        await plugins[1].Entered.Task.WaitAsync(patience);

        await scheduler.Shutdown().AsTask().WaitAsync(patience);

        Func<Task> ended = () => start.WaitAsync(patience);
        await ended.Should().ThrowAsync<OperationCanceledException>("the shutdown cancelled the start's token, which the plugin honours")
            .WithMessage("*was shut down while it was starting*", "the start says it was the shutdown that ended it, not a cancellation of its own");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        plugins[1].ShutdownBeganDuringStart.Should().BeFalse("the shutdown waited for the plugin's start to return");
        plugins[2].StartCalls.Should().Be(0, "nothing starts once the shutdown has begun");
        Internals(scheduler).schedThread.Running.Should().BeFalse();
    }

    /// <summary>
    /// A plugin that shuts the scheduler down from its own start is not waited for by that shutdown, which would
    /// wait for itself: the shutdown completes, and the start stops at its next step.
    /// </summary>
    [Test]
    public async Task AShutdownFromInsideAStartDoesNotWaitForIt()
    {
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].ShutDownTheSchedulerOnStart = true;
        IScheduler scheduler = await Build(nameof(AShutdownFromInsideAStartDoesNotWaitForIt), inner => new FlakyStore(inner), plugins);

        Func<Task> start = () => scheduler.Start().AsTask().WaitAsync(patience);

        await start.Should().ThrowAsync<OperationCanceledException>().WithMessage("*was shut down while it was starting*");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "a start that a shutdown ended does not run");
        plugins[2].StartCalls.Should().Be(0);
        Internals(scheduler).schedThread.Running.Should().BeFalse();
    }

    /// <summary>
    /// A start called from inside a start, by a plugin, returns: the start in progress completes, once, and is the
    /// one that says so.
    /// </summary>
    [Test]
    public async Task AStartFromInsideAStartLeavesItToTheStartInProgress()
    {
        FlakyStore store = null!;
        RecordingPlugin[] plugins = Plugins(2);
        plugins[0].StartTheSchedulerOnStart = true;
        IScheduler scheduler = await Build(nameof(AStartFromInsideAStartLeavesItToTheStartInProgress), inner => store = new FlakyStore(inner), plugins);
        StartListener listener = new();
        scheduler.ListenerManager.AddSchedulerListener(listener);

        await scheduler.Start().AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        plugins[0].InnerStartStatus.Should().Be(SchedulerStatus.Created, "the inner start returned without running anything");
        plugins[1].StartCalls.Should().Be(1);
        store.ResumedCalls.Should().Be(0);
        listener.Started.Should().Be(1);
    }

    /// <summary>
    /// A standby that lands once a start has made the scheduler Running, and before the start has returned, leaves
    /// the loop paused, as the status it reports says: the start had unpaused it before it said Running.
    /// </summary>
    [Test]
    public async Task AStandbyAfterAStartWentRunningLeavesTheLoopPausedAsItSays()
    {
        IScheduler scheduler = await Build(nameof(AStandbyAfterAStartWentRunningLeavesTheLoopPausedAsItSays), inner => new FlakyStore(inner), []);
        QuartzScheduler internals = Internals(scheduler);
        (Task start, ManualResetEventSlim release) = await StartHeldOnceRunning(scheduler);
        using (release)
        {
            await scheduler.Standby().AsTask().WaitAsync(patience);
            release.Set();
            await start.WaitAsync(patience);
        }

        scheduler.Status.Should().Be(SchedulerStatus.Standby);
        internals.schedThread.Paused.Should().BeTrue("a scheduler in standby fires nothing, so its loop is paused");
    }

    /// <summary>
    /// A standby that lands before the start has made the scheduler Running does nothing, and the start then runs:
    /// the status and the loop agree the other way round too.
    /// </summary>
    [Test]
    public async Task AStandbyBeforeAStartWentRunningLeavesItRunning()
    {
        RecordingPlugin[] plugins = Plugins(1);
        plugins[0].Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler scheduler = await Build(nameof(AStandbyBeforeAStartWentRunningLeavesItRunning), inner => new FlakyStore(inner), plugins);
        QuartzScheduler internals = Internals(scheduler);

        Task start = scheduler.Start().AsTask();
        await plugins[0].Held.Task.WaitAsync(patience);
        await scheduler.Standby().AsTask().WaitAsync(patience);
        scheduler.Status.Should().Be(SchedulerStatus.Created, "a scheduler that has not run has nothing to stand down");

        plugins[0].Hold!.SetResult();
        await start.WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        internals.schedThread.Running.Should().BeTrue();
        internals.schedThread.Paused.Should().BeFalse("a running scheduler's loop fires");
    }

    /// <summary>
    /// A start that finds the scheduler Running returns at once, and finds its loop running: the start that made it
    /// Running had started and unpaused the loop first.
    /// </summary>
    [Test]
    public async Task AStartThatFindsTheSchedulerRunningFindsItsLoopRunning()
    {
        IScheduler scheduler = await Build(nameof(AStartThatFindsTheSchedulerRunningFindsItsLoopRunning), inner => new FlakyStore(inner), []);
        QuartzScheduler internals = Internals(scheduler);
        (Task first, ManualResetEventSlim release) = await StartHeldOnceRunning(scheduler);
        using (release)
        {
            await scheduler.Start().AsTask().WaitAsync(patience);

            internals.schedThread.Running.Should().BeTrue("the second start returned, so the scheduler is firing");
            internals.schedThread.Paused.Should().BeFalse();

            release.Set();
            await first.WaitAsync(patience);
        }
    }

    /// <summary>
    /// A <c>SchedulerStarting</c> listener that shuts the scheduler down stops the start before the store is told
    /// the scheduler started: a store shut down is never started after it.
    /// </summary>
    [Test]
    public async Task AShutdownFromASchedulerStartingListenerStopsTheStartBeforeTheStore()
    {
        FlakyStore store = null!;
        IScheduler scheduler = await Build(nameof(AShutdownFromASchedulerStartingListenerStopsTheStartBeforeTheStore), inner => store = new FlakyStore(inner), Plugins(1));
        scheduler.ListenerManager.AddSchedulerListener(new ShutdownOnStarting());

        Func<Task> start = () => scheduler.Start().AsTask().WaitAsync(patience);

        await start.Should().ThrowAsync<OperationCanceledException>().WithMessage("*was shut down while it was starting*");
        store.StartedCalls.Should().Be(0, "the store had been shut down, and a clustered one would write a check-in row nothing removes");
        store.ShutdownCalls.Should().Be(1);
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    /// <summary>
    /// And the same on a start after standby: the store is not told the scheduler resumed after it was shut down.
    /// </summary>
    [Test]
    public async Task AShutdownFromASchedulerStartingListenerStopsAResumeBeforeTheStore()
    {
        FlakyStore store = null!;
        IScheduler scheduler = await Build(nameof(AShutdownFromASchedulerStartingListenerStopsAResumeBeforeTheStore), inner => store = new FlakyStore(inner), []);
        await scheduler.Start();
        await scheduler.Standby();
        scheduler.ListenerManager.AddSchedulerListener(new ShutdownOnStarting());

        Func<Task> start = () => scheduler.Start().AsTask().WaitAsync(patience);

        await start.Should().ThrowAsync<OperationCanceledException>().WithMessage("*was shut down while it was starting*");
        store.ResumedCalls.Should().Be(0, "the store had been shut down");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    /// <summary>
    /// A job the loop fires while the start that launched the loop is still running is not inside that start: the
    /// loop does not carry the start's marker, so a <c>Start</c> or <c>Shutdown</c> it calls waits like any other.
    /// </summary>
    [Test]
    public async Task AJobFiredWhileItsStartStillRunsIsNotInsideThatStart()
    {
        Firings firings = new();
        IScheduler scheduler = await Build(nameof(AJobFiredWhileItsStartStillRunsIsNotInsideThatStart), inner => new FlakyStore(inner), [], firings: firings);
        await scheduler.ScheduleJob(
            JobBuilder.Create<StartMarkerProbeJob>().WithIdentity("probe").Build(),
            TriggerBuilder.Create().WithIdentity("probe").StartNow().Build());

        // The start is held in its SchedulerStarted announcement, after the loop runs, until the job has fired.
        scheduler.ListenerManager.AddSchedulerListener(new StartedWhen(firings.InsideStart.Task));

        await scheduler.Start().AsTask().WaitAsync(patience);

        (await firings.InsideStart.Task.WaitAsync(patience)).Should().BeFalse(
            "the loop does not carry the marker of the start that launched it");
        firings.RunningSinceSeen.Should().NotBeNull("RunningSince is set before the loop starts, so a job it fires reads it");
    }

    /// <summary>
    /// Starts the scheduler on a thread of its own, held the moment it has made the scheduler Running, until released.
    /// </summary>
    private static async Task<(Task Start, ManualResetEventSlim Release)> StartHeldOnceRunning(IScheduler scheduler)
    {
        QuartzScheduler internals = Internals(scheduler);
        TaskCompletionSource decided = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualResetEventSlim release = new();
        internals.RunningDecidedForTesting = () =>
        {
            internals.RunningDecidedForTesting = null;
            decided.TrySetResult();
            release.Wait(patience);
        };

        Task start = Task.Run(() => scheduler.Start().AsTask());
        await decided.Task.WaitAsync(patience);
        return (start, release);
    }

    /// <summary>Shuts the scheduler down as it is told it is starting.</summary>
    private sealed class ShutdownOnStarting : ISchedulerListener
    {
        public async ValueTask SchedulerStarting(IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            await scheduler.Shutdown(cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Holds the <c>SchedulerStarted</c> announcement until a task completes.</summary>
    private sealed class StartedWhen(Task until) : ISchedulerListener
    {
        public async ValueTask SchedulerStarted(IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            await until.WaitAsync(patience, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Records whether the job runs inside the start that is in progress.</summary>
    public sealed class StartMarkerProbeJob(Firings firings) : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            firings.RunningSinceSeen = Internals(context.Scheduler).RunningSince;
            firings.InsideStart.TrySetResult(Internals(context.Scheduler).IsInsideStartInProgress());
            return default;
        }
    }

    /// <summary>
    /// A shutdown whose token has run out does not wait for a start whose step ignores its token: it shuts down,
    /// and the start stops once the step returns, without going Running and without starting what came after it.
    /// </summary>
    [Test]
    public async Task AShutdownPastItsTokenDoesNotWaitForAStepThatIgnoresIt()
    {
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plugins[1].HoldIgnoresToken = true;
        IScheduler scheduler = await Build(nameof(AShutdownPastItsTokenDoesNotWaitForAStepThatIgnoresIt), inner => new FlakyStore(inner), plugins);

        Task start = scheduler.Start().AsTask();
        await plugins[1].Entered.Task.WaitAsync(patience);

        await scheduler.Shutdown(cancellationToken: new CancellationToken(canceled: true)).AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "the shutdown went on once its token had run out");
        start.IsCompleted.Should().BeFalse("the premise: the plugin's start is still running");

        plugins[1].Hold!.SetResult();
        Func<Task> ended = () => start.WaitAsync(patience);
        await ended.Should().ThrowAsync<OperationCanceledException>().WithMessage("*was shut down while it was starting*");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "a start never goes Running once a shutdown has begun");
        plugins[2].StartCalls.Should().Be(0);
        Internals(scheduler).schedThread.Running.Should().BeFalse();
    }

    /// <summary>
    /// The hosted service's deferred start fails and is logged as 4038, leaving the scheduler
    /// <see cref="SchedulerStatus.Created" />; the application's own start then completes the first start, the
    /// plugin that failed included, where 4.10.0 resumed without it.
    /// </summary>
    [Test]
    public async Task ADeferredStartThatFailedIsCompletedByTheApplicationsNextStart()
    {
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].FailStartOnce = true;
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildHosted(nameof(ADeferredStartThatFailedIsCompletedByTheApplicationsNextStart), lifetime, plugins);
        QuartzHostedService hosted = provider.GetServices<IHostedService>().OfType<QuartzHostedService>().Single();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hosted.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await hosted.startupTask!.WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Created, "the deferred start failed, and the hosted service leaves the scheduler as it is");

        await scheduler.Start().AsTask().WaitAsync(patience);

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        plugins.Select(x => x.StartCalls).Should().Equal([1, 2, 1], "the start continued the first: the plugin that failed started again, and the one after it once");

        await hosted.StopAsync(CancellationToken.None).WaitAsync(patience);
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    /// <summary>
    /// The application starts the scheduler again after its deferred start failed, and the host stops while that
    /// start runs: the stop's shutdown cancels it and waits for it, and the host's stop completes.
    /// </summary>
    [Test]
    public async Task AStartTheApplicationRetriesIsEndedByTheHostsStop()
    {
        RecordingPlugin[] plugins = Plugins(3);
        plugins[1].FailStartOnce = true;
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildHosted(nameof(AStartTheApplicationRetriesIsEndedByTheHostsStop), lifetime, plugins);
        QuartzHostedService hosted = provider.GetServices<IHostedService>().OfType<QuartzHostedService>().Single();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hosted.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await hosted.startupTask!.WaitAsync(patience);

        plugins[1].Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task retry = scheduler.Start().AsTask();
        await plugins[1].Held.Task.WaitAsync(patience);

        lifetime.StopApplication();
        await hosted.StopAsync(CancellationToken.None).WaitAsync(patience);

        Func<Task> ended = () => retry.WaitAsync(patience);
        await ended.Should().ThrowAsync<OperationCanceledException>().WithMessage("*was shut down while it was starting*");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
        plugins[1].ShutdownBeganDuringStart.Should().BeFalse("the shutdown waited for the plugin's start to return");
        plugins[2].StartCalls.Should().Be(0);
    }

    private static ServiceProvider BuildHosted(string name, TestLifetime lifetime, RecordingPlugin[] plugins)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IHostApplicationLifetime>(lifetime);
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = name);
            foreach (RecordingPlugin plugin in plugins)
            {
                q.AddPlugin(_ => plugin, plugin.Name);
            }
        });
        services.AddQuartzHostedService();
        return services.BuildServiceProvider();
    }

    private sealed class TestLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource started = new();
        private readonly CancellationTokenSource stopping = new();

        public CancellationToken ApplicationStarted => started.Token;

        public CancellationToken ApplicationStopping => stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void SetStarted() => started.Cancel();

        public void StopApplication() => stopping.Cancel();

        public void Dispose()
        {
            started.Dispose();
            stopping.Dispose();
        }
    }

    private static RecordingPlugin[] Plugins(int count)
    {
        return Enumerable.Range(0, count).Select(i => new RecordingPlugin("p" + i)).ToArray();
    }

    private static QuartzScheduler Internals(IScheduler scheduler) => ((StdScheduler) scheduler).scheduler;

    private async Task<IScheduler> Build(
        string name,
        Func<IJobStore, IJobStore> wrap,
        RecordingPlugin[] plugins,
        TimeProvider? clock = null,
        Firings? firings = null)
    {
        IScheduler scheduler = await QuartzSchedulerBuilder
            .Create(q =>
            {
                q.ConfigureScheduler(options => options.InstanceName = name);
                if (clock is not null)
                {
                    q.UseTimeProvider(clock);
                }

                q.UseJobStore(provider => wrap(ActivatorUtilities.CreateInstance<RAMJobStore>(provider)));
                foreach (RecordingPlugin plugin in plugins)
                {
                    q.AddPlugin(_ => plugin, plugin.Name);
                }

                q.Services.AddSingleton(firings ?? new Firings());
            })
            .BuildScheduler();

        schedulers.Add(scheduler);
        return scheduler;
    }

    /// <summary>A store that counts the lifecycle calls and fails its first start when told to.</summary>
    private sealed class FlakyStore(IJobStore inner) : DelegatingJobStore(inner)
    {
        private int startedCalls;
        private int resumedCalls;
        private int shutdownCalls;

        public bool FailStartOnce { get; set; }

        public int StartedCalls => Volatile.Read(ref startedCalls);

        public int ResumedCalls => Volatile.Read(ref resumedCalls);

        public int ShutdownCalls => Volatile.Read(ref shutdownCalls);

        public override ValueTask SchedulerStarted(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref startedCalls) == 1 && FailStartOnce)
            {
                throw new JobPersistenceException("The database is down.");
            }

            return base.SchedulerStarted(cancellationToken);
        }

        public override ValueTask SchedulerResumed(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref resumedCalls);
            return base.SchedulerResumed(cancellationToken);
        }

        public override ValueTask Shutdown(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref shutdownCalls);
            return base.Shutdown(cancellationToken);
        }
    }

    /// <summary>
    /// A plugin that counts its starts and shutdowns, keeps a timer between them, and fails, holds or reaches back
    /// into the scheduler from its start when told to.
    /// </summary>
    private sealed class RecordingPlugin(string name) : ISchedulerPlugin
    {
        private int startCalls;
        private int shutdownCalls;
        private int starting;
        private IScheduler? scheduler;
        private ITimer? timer;

        public string Name { get; } = name;

        public bool FailStartOnce { get; set; }

        public bool ShutDownTheSchedulerOnStart { get; set; }

        public bool StartTheSchedulerOnStart { get; set; }

        /// <summary>Holds the start, in a wait its token ends, until it is set.</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Whether the hold ignores the start's token, as a step that cannot be cancelled does.</summary>
        public bool HoldIgnoresToken { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Set once a start is waiting on <see cref="Hold" />.</summary>
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StartCalls => Volatile.Read(ref startCalls);

        public int ShutdownCalls => Volatile.Read(ref shutdownCalls);

        public bool ShutdownBeganDuringStart { get; private set; }

        public bool TimerRunning => Volatile.Read(ref timer) is not null;

        public SchedulerStatus? InnerStartStatus { get; private set; }

        public ValueTask Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            this.scheduler = scheduler;
            return default;
        }

        public async ValueTask Start(CancellationToken cancellationToken = default)
        {
            int calls = Interlocked.Increment(ref startCalls);
            Interlocked.Exchange(ref starting, 1);
            try
            {
                Entered.TrySetResult();
                if (Hold is not null)
                {
                    Held.TrySetResult();
                    await (HoldIgnoresToken ? Hold.Task : Hold.Task.WaitAsync(cancellationToken)).ConfigureAwait(false);
                }

                if (ShutDownTheSchedulerOnStart)
                {
                    await scheduler!.Shutdown(cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }

                if (StartTheSchedulerOnStart)
                {
                    await scheduler!.Start(cancellationToken).ConfigureAwait(false);
                    InnerStartStatus = scheduler.Status;
                }

                if (calls == 1 && FailStartOnce)
                {
                    throw new SchedulerException($"The plugin '{Name}' could not start.");
                }

                Volatile.Write(ref timer, TimeProvider.System.CreateTimer(static _ => { }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
            }
            finally
            {
                Interlocked.Exchange(ref starting, 0);
            }
        }

        public ValueTask Shutdown(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref shutdownCalls);

            // From inside this plugin's own start, the shutdown is the one this start asked for.
            if (Volatile.Read(ref starting) == 1 && !ShutDownTheSchedulerOnStart)
            {
                ShutdownBeganDuringStart = true;
            }

            Interlocked.Exchange(ref timer, null)?.Dispose();
            return default;
        }
    }

    private sealed class StartListener : ISchedulerListener
    {
        private int starting;
        private int started;

        public int Starting => Volatile.Read(ref starting);

        public int Started => Volatile.Read(ref started);

        public ValueTask SchedulerStarting(IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref starting);
            return default;
        }

        public ValueTask SchedulerStarted(IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref started);
            return default;
        }
    }

    private sealed class MisfireListener : ITriggerListener
    {
        public string Name => nameof(MisfireListener);

        public TaskCompletionSource Heard { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask TriggerMisfired(ITrigger trigger, IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            Heard.TrySetResult();
            return default;
        }
    }

    public sealed class Firings
    {
        public TaskCompletionSource Fired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What <see cref="StartMarkerProbeJob" /> read as <c>RunningSince</c>.</summary>
        public DateTimeOffset? RunningSinceSeen { get; set; }

        /// <summary>Whether <see cref="StartMarkerProbeJob" /> ran inside the start in progress.</summary>
        public TaskCompletionSource<bool> InsideStart { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class RecordingJob(Firings firings) : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            firings.Fired.TrySetResult();
            return default;
        }
    }
}
