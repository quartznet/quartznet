using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Extensions.Options;

using Quartz.Impl;
using Quartz.Impl.Matchers;
using Quartz.Logging;
using Quartz.Simpl;
using Quartz.Spi;

#if NETCOREAPP3_1_OR_GREATER
using Lifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;
#else
using Lifetime = Microsoft.Extensions.Hosting.IApplicationLifetime;
#endif

namespace Quartz.Tests.Unit;

[NonParallelizable]
public class QuartzHostedServiceTests
{
    private sealed class MockApplicationLifetime : Lifetime
    {
        public CancellationTokenSource StartedSource { get; } = new CancellationTokenSource();
        public CancellationTokenSource StoppingSource { get; } = new CancellationTokenSource();
        public CancellationToken ApplicationStarted => this.StartedSource.Token;
        public CancellationToken ApplicationStopping => this.StoppingSource.Token;
        public CancellationToken ApplicationStopped => throw new NotImplementedException();

        public void SetStarted()
        {
            this.StartedSource.Cancel();
        }

        public void StopApplication()
        {
            this.StoppingSource.Cancel();
        }
    }

    private sealed class MockSchedulerFactory : ISchedulerFactory
    {
        public MockScheduler LastCreatedScheduler { get; private set; }

        public Task<IReadOnlyList<IScheduler>> GetAllSchedulers(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public async Task<IScheduler> GetScheduler(CancellationToken cancellationToken = default)
        {
            await Task.Yield();

            var scheduler = new MockScheduler();
            this.LastCreatedScheduler = scheduler;
            return scheduler;
        }

        public Task<IScheduler> GetScheduler(string schedName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }
    }

    private sealed class MockScheduler : IScheduler
    {
        public string SchedulerName { get; }
        public string SchedulerInstanceId { get; }
        public SchedulerContext Context { get; }
        public bool InStandbyMode { get; }
        public bool IsShutdown { get; private set; }

        public IJobFactory JobFactory
        {
            set => throw new NotImplementedException();
        }

        public IListenerManager ListenerManager { get; }
        public bool IsStarted { get; private set; }

        public Task AddCalendar(string calName, ICalendar calendar, bool replace, bool updateTriggers, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task AddJob(IJobDetail jobDetail, bool replace, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task AddJob(IJobDetail jobDetail, bool replace, bool storeNonDurableWhileAwaitingScheduling, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> CheckExists(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> CheckExists(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task Clear(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> DeleteCalendar(string calName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> DeleteJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> DeleteJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<ICalendar> GetCalendar(string calName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<string>> GetCalendarNames(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<IJobExecutionContext>> GetCurrentlyExecutingJobs(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IJobDetail> GetJobDetail(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<string>> GetJobGroupNames(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<JobKey>> GetJobKeys(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<SchedulerMetaData> GetMetaData(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<string>> GetPausedTriggerGroups(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<ITrigger> GetTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<string>> GetTriggerGroupNames(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<TriggerKey>> GetTriggerKeys(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyCollection<ITrigger>> GetTriggersOfJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<TriggerState> GetTriggerState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> Interrupt(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> Interrupt(string fireInstanceId, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> IsJobGroupPaused(string groupName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> IsTriggerGroupPaused(string groupName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task PauseAll(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task PauseJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task PauseJobs(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task PauseTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task PauseTriggers(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<DateTimeOffset?> RescheduleJob(TriggerKey triggerKey, ITrigger newTrigger, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResumeAll(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResumeJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResumeJobs(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResumeTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ResumeTriggers(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<DateTimeOffset> ScheduleJob(IJobDetail jobDetail, ITrigger trigger, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<DateTimeOffset> ScheduleJob(ITrigger trigger, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ScheduleJob(IJobDetail jobDetail, IReadOnlyCollection<ITrigger> triggersForJob, bool replace, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ScheduleJobs(IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>> triggersAndJobs, bool replace, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task Shutdown(CancellationToken cancellationToken = default)
        {
            this.IsShutdown = true;
            this.IsStarted = false;
            return Task.CompletedTask;
        }

        public Task Shutdown(bool waitForJobsToComplete, CancellationToken cancellationToken = default)
        {
            this.IsShutdown = true;
            this.IsStarted = false;
            return Task.CompletedTask;
        }

        public Task Standby(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task Start(CancellationToken cancellationToken = default)
        {
            this.IsStarted = true;
            return Task.CompletedTask;
        }

        public Task StartDelayed(TimeSpan delay, CancellationToken cancellationToken = default)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay, cancellationToken).ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnCanceled);

                if (!cancellationToken.IsCancellationRequested)
                    await this.Start(cancellationToken);
            }, CancellationToken.None);
            return Task.CompletedTask;
        }

        public Task TriggerJob(JobKey jobKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TriggerJob(JobKey jobKey, JobDataMap data, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> UnscheduleJob(TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> UnscheduleJobs(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// A start delay no timer will wait out is refused where the host can still hear about it. Left to
    /// the wait, it faults a task nothing observes until the host stops, and the application is left
    /// with a scheduler that was created, bound and reported healthy and simply never started (#3577).
    /// </summary>
    [Test]
    [TestCase(false)]
    [TestCase(true)]
    [Parallelizable(ParallelScope.All)]
    public async Task StartAsync_WithAStartDelayNoTimerWillWaitOut_ShouldRefuseItRatherThanNeverStart(bool awaitApplicationStarted)
    {
        var applicationLifetime = new MockApplicationLifetime();
        var schedulerFactory = new MockSchedulerFactory();
        var quartzHostedService = new QuartzHostedService(
            applicationLifetime,
            schedulerFactory,
            Options.Create(new QuartzHostedServiceOptions
            {
                AwaitApplicationStarted = awaitApplicationStarted,
                StartDelay = TimeSpan.FromDays(60),
            }));

        using var startupCts = new CancellationTokenSource();

        Func<Task> act = async () => await quartzHostedService.StartAsync(startupCts.Token);

        (await act.Should().ThrowAsync<ArgumentOutOfRangeException>(
                "host startup is the last moment anybody is listening"))
            .WithMessage("*StartDelay*");

        schedulerFactory.LastCreatedScheduler.Should().BeNull(
            "the refusal comes before the scheduler is built, so nothing is left bound to a start that will never happen");
    }

    [Test]
    [TestCase(false, false, true)]
    [TestCase(true, false, true)]
    [TestCase(false, true, false)]
    [TestCase(true, true, false)]
    [Parallelizable(ParallelScope.All)]
    public async Task StartAsync_WithStartedApplication_ShouldGetScheduler(bool awaitApplicationStarted, bool withStartDelay, bool shouldSchedulerBeStarted)
    {
        var appliationLifetime = new MockApplicationLifetime();
        var schedulerFactory = new MockSchedulerFactory();
        var quartzHostedService = new QuartzHostedService(
            appliationLifetime,
            schedulerFactory,
            Options.Create(new QuartzHostedServiceOptions()
            {
                AwaitApplicationStarted = awaitApplicationStarted,
                StartDelay = withStartDelay ? TimeSpan.FromMinutes(1) : null,
            }));

        Assert.Null(schedulerFactory.LastCreatedScheduler);

        using var startupCts = new CancellationTokenSource();

        await quartzHostedService.StartAsync(startupCts.Token);

        Assert.NotNull(schedulerFactory.LastCreatedScheduler);

        startupCts.Cancel();
    }

    [Test]
    [TestCase(false, false, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, true, false)]
    [Parallelizable(ParallelScope.All)]
    public async Task StartAsync_WithStartedApplication_ShouldStartSchedulerDependingOnPotentialDelay(bool awaitApplicationStarted, bool withStartDelay, bool shouldSchedulerBeStartedImmediately)
    {
        var applicationLifetime = new MockApplicationLifetime();
        var schedulerFactory = new MockSchedulerFactory();
        var quartzHostedService = new QuartzHostedService(
            applicationLifetime,
            schedulerFactory,
            Options.Create(new QuartzHostedServiceOptions
            {
                AwaitApplicationStarted = awaitApplicationStarted,
                StartDelay = withStartDelay ? TimeSpan.FromSeconds(5) : null,
            }));

        using var startupCts = new CancellationTokenSource();

        await quartzHostedService.StartAsync(startupCts.Token);

        Assert.NotNull(schedulerFactory.LastCreatedScheduler);
        Assert.AreEqual(shouldSchedulerBeStartedImmediately, schedulerFactory.LastCreatedScheduler.IsStarted);

        applicationLifetime.SetStarted();

        if (withStartDelay)
        {
            // The hosted service waits the delay out itself, so its start task is still running.
            quartzHostedService.startupTask.IsCompleted.Should().BeFalse("the five-second delay is not over");
        }
        else if (quartzHostedService.startupTask is not null)
        {
            await quartzHostedService.startupTask.ContinueWith(_ => { }); // Wait for the hosted service to respond to the ApplicationStarted token
        }

        Assert.AreEqual(!withStartDelay, schedulerFactory.LastCreatedScheduler.IsStarted);

        startupCts.Cancel();

        await quartzHostedService.StopAsync(CancellationToken.None);

        Assert.False(schedulerFactory.LastCreatedScheduler.IsStarted);
        Assert.True(schedulerFactory.LastCreatedScheduler.IsShutdown);
    }

    [Test]
    [TestCase(false, false, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, true, false)]
    [Parallelizable(ParallelScope.All)]
    public async Task StartAsync_WithCancelledApplicationStartup_ShouldNotStartSchedulerUnlessNonwaiting(bool awaitApplicationStarted, bool withStartDelay, bool shouldSchedulerBeStarted)
    {
        var appliationLifetime = new MockApplicationLifetime();
        var schedulerFactory = new MockSchedulerFactory();
        var quartzHostedService = new QuartzHostedService(
            appliationLifetime,
            schedulerFactory,
            Options.Create(new QuartzHostedServiceOptions()
            {
                AwaitApplicationStarted = awaitApplicationStarted,
                StartDelay = withStartDelay ? TimeSpan.FromMinutes(1) : null,
            }));

        using var startupCts = new CancellationTokenSource();

        var startupTask = quartzHostedService.StartAsync(startupCts.Token);

        startupCts.Cancel();

        await startupTask;

        Assert.AreEqual(shouldSchedulerBeStarted, schedulerFactory.LastCreatedScheduler.IsStarted);
    }

    [Test]
    [TestCase(false, false, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, true, false)]
    [Parallelizable(ParallelScope.All)]
    public async Task StopAsync_WithStoppedApplication_ShouldShutDownSchedulerAndNotStartItDelayedAfterwards(bool awaitApplicationStarted, bool withStartDelay, bool shouldSchedulerBeStarted)
    {
        var appliationLifetime = new MockApplicationLifetime();
        var schedulerFactory = new MockSchedulerFactory();
        var quartzHostedService = new QuartzHostedService(
            appliationLifetime,
            schedulerFactory,
            Options.Create(new QuartzHostedServiceOptions()
            {
                AwaitApplicationStarted = awaitApplicationStarted,
                StartDelay = withStartDelay ? TimeSpan.FromMinutes(1) : null,
            }));

        using var startupCts = new CancellationTokenSource();

        await quartzHostedService.StartAsync(startupCts.Token);
        appliationLifetime.SetStarted();

        appliationLifetime.StopApplication();
        await quartzHostedService.StopAsync(CancellationToken.None);

        if (quartzHostedService.startupTask is not null)
        {
            await quartzHostedService.startupTask.ContinueWith(_ => { }); // Wait for the hosted service to respond to the ApplicationStarted token
        }

        // Confirm that not only have we stopped, but that we have not started AFTER being stopped
        if (shouldSchedulerBeStarted) Assert.True(schedulerFactory.LastCreatedScheduler.IsShutdown);
        Assert.False(schedulerFactory.LastCreatedScheduler.IsStarted);

        startupCts.Cancel();
    }

    // The starts the hosted service makes after the host has started, with AwaitApplicationStarted, the
    // default, or with a StartDelay, are observed: a failure is logged with the scheduler's name, and a
    // cancelled start is not a failure. Before, such a failure faulted a task nobody observed (#4598).
    // These tests hand the process-wide LogProvider a recorder of their own, so they are not parallelizable,
    // and the fixture is not either.

    private const string DatabaseDown = "the database is down";

    [Test]
    public async Task ADeferredStartThatFails_IsLoggedOnceWithTheSchedulersName_AndTheApplicationRunsOn()
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = await SchedulerWhoseStart("deferred-start-fails", _ => throw new InvalidOperationException(DatabaseDown));
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions()));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync("the hosted service observes the start it deferred, rather than leaving it to fault a task nobody awaits");

            LoggedEntry failure = logs.Errors.Should().ContainSingle("the failure is logged once").Subject;
            failure.Message.Should().Contain($"'{scheduler.SchedulerName}'", "an operator has to know which scheduler did not start");
            failure.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(DatabaseDown);

            lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse("the application runs on, as it did before");
            scheduler.InStandbyMode.Should().BeTrue("the failed start left the scheduler in standby, running no jobs");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task ADelayedStartThatFails_IsLogged(bool awaitApplicationStarted)
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = await SchedulerWhoseStart("delayed-start-fails", _ => throw new InvalidOperationException(DatabaseDown));
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
            StartDelay = TimeSpan.FromMilliseconds(1),
        }));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            // The start task ends once the delay is over and the start has been made.
            Func<Task> delayed = () => hostedService.startupTask;
            await delayed.Should().NotThrowAsync();

            logs.Errors.Should().ContainSingle(
                    "StartDelayed ran the start on a task nobody observed, and logged only a SchedulerException, without the scheduler's name")
                .Which.Message.Should().Contain($"'{scheduler.SchedulerName}'");
            scheduler.InStandbyMode.Should().BeTrue("the failed start left the scheduler in standby, running no jobs");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task AStartCancelledBecauseTheApplicationIsStopping_IsNotLogged()
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        TaskCompletionSource<bool> entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // A store that is cancelled mid-start wraps what its database call threw.
        IScheduler scheduler = await SchedulerWhoseStart("cancelled-start", async token =>
        {
            entered.TrySetResult(true);
            try
            {
                await WhenCancelled(token);
            }
            catch (OperationCanceledException e)
            {
                throw new JobPersistenceException("Couldn't recover jobs: " + e.Message, e);
            }
        });
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions()));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();
            (await Task.WhenAny(entered.Task, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(entered.Task, "the deferred start reaches the store");

            lifetime.StopApplication();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync();

            logs.Errors.Should().BeEmpty("the host stopped while the scheduler was starting, and a start it cancels has not failed, even wrapped in a store's exception");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ASchedulerTheApplicationShutDownBeforeItsDeferredStart_IsNeitherStartedNorLogged(bool withStartDelay)
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = await SchedulerWhoseStart("shut-down-by-the-application", _ => Task.CompletedTask);
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions
        {
            StartDelay = withStartDelay ? TimeSpan.FromMilliseconds(1) : null,
        }));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);

            // The application stops it before it has started.
            await scheduler.Shutdown();
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync();

            logs.Errors.Should().BeEmpty("the application shut the scheduler down itself: there is nothing to start, and nothing failed");
            scheduler.IsStarted.Should().BeFalse();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task AnInlineStartThatFails_StillThrowsFromStartAsync()
    {
        using LogRecording logs = LogRecording.Start();
        IScheduler scheduler = await SchedulerWhoseStart("inline-start-fails", _ => throw new InvalidOperationException(DatabaseDown));
        QuartzHostedService hostedService = new QuartzHostedService(new MockApplicationLifetime(), FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        }));

        try
        {
            Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

            await start.Should().ThrowAsync<InvalidOperationException>("an inline start runs inside the host's start, which fails with it")
                .WithMessage(DatabaseDown);
            logs.Errors.Should().BeEmpty("the exception reaches the host, which reports it");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task StopAsync_AfterAFailedStart_ShutsTheSchedulerDown(bool awaitApplicationStarted)
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = await SchedulerWhoseStart("stopped-after-a-failed-start", _ => throw new InvalidOperationException(DatabaseDown));
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
        }));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // The inline start fails the host's start; that is the test above.
        }

        lifetime.SetStarted();
        await Task.WhenAny(hostedService.startupTask);

        lifetime.StopApplication();
        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);

        await stop.Should().NotThrowAsync("the start failure was reported already, by the log or by the host's start");
        scheduler.IsShutdown.Should().BeTrue("the stop always shuts the scheduler down, which also unbinds it from the repository");
    }

    /// <summary>
    /// A real scheduler, with a plugin that makes its start do what the test says: a plugin's start runs
    /// inside <see cref="IScheduler.Start" />, with its token.
    /// </summary>
    private static async Task<IScheduler> SchedulerWhoseStart(string name, Func<CancellationToken, Task> start)
    {
        string schedulerName = name + "-" + Guid.NewGuid().ToString("N");
        DirectSchedulerFactory.Instance.CreateScheduler(
            schedulerName,
            "node",
            new DefaultThreadPool(),
            new RAMJobStore(),
            new Dictionary<string, ISchedulerPlugin> { ["start"] = new StartPlugin(start) },
            TimeSpan.Zero);
        return await DirectSchedulerFactory.Instance.GetScheduler(schedulerName);
    }

    private static ISchedulerFactory FactoryOf(IScheduler scheduler)
    {
        ISchedulerFactory factory = A.Fake<ISchedulerFactory>();
        A.CallTo(() => factory.GetScheduler(A<CancellationToken>._)).Returns(scheduler);
        return factory;
    }

    private static Task WhenCancelled(CancellationToken token)
    {
        TaskCompletionSource<bool> cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        token.Register(() => cancelled.TrySetCanceled(token));
        return cancelled.Task;
    }

    private sealed class StartPlugin : ISchedulerPlugin
    {
        private readonly Func<CancellationToken, Task> start;

        public StartPlugin(Func<CancellationToken, Task> start)
        {
            this.start = start;
        }

        public Task Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Start(CancellationToken cancellationToken = default) => start(cancellationToken);

        public Task Shutdown(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class LoggedEntry
    {
        public LoggedEntry(LogLevel level, string message, Exception exception)
        {
            Level = level;
            Message = message;
            Exception = exception;
        }

        public LogLevel Level { get; }

        public string Message { get; }

        public Exception Exception { get; }
    }

    /// <summary>
    /// Records what <see cref="QuartzHostedService" /> logs at error level or above, for as long as it is
    /// not disposed.
    /// </summary>
    private sealed class LogRecording : ILogProvider, IDisposable
    {
        private readonly List<LoggedEntry> errors = new List<LoggedEntry>();

        private LogRecording()
        {
        }

        public static LogRecording Start()
        {
            LogRecording recording = new LogRecording();
            LogProvider.SetCurrentLogProvider(recording);
            return recording;
        }

        public IReadOnlyList<LoggedEntry> Errors
        {
            get
            {
                lock (errors)
                {
                    return errors.ToArray();
                }
            }
        }

        public Logger GetLogger(string name)
        {
            return (logLevel, messageFunc, exception, formatParameters) =>
            {
                // LibLog asks whether a level is enabled by passing no message.
                if (messageFunc is null)
                {
                    return true;
                }

                if (name == typeof(QuartzHostedService).FullName && logLevel >= LogLevel.Error)
                {
                    lock (errors)
                    {
                        errors.Add(new LoggedEntry(logLevel, messageFunc(), exception));
                    }
                }

                return true;
            };
        }

        public IDisposable OpenNestedContext(string message) => NoContext.Instance;

        public IDisposable OpenMappedContext(string key, object value, bool destructure = false) => NoContext.Instance;

        public void Dispose()
        {
            LogProvider.SetCurrentLogProvider(null);
        }

        private sealed class NoContext : IDisposable
        {
            public static readonly NoContext Instance = new NoContext();

            public void Dispose()
            {
            }
        }
    }
}