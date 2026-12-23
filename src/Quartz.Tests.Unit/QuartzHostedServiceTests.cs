using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;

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

    /// <summary>A shutdown ends the store's start with a cancellation that the host's stopping does not explain.</summary>
    [Test]
    public async Task ASchedulerTheApplicationShutDownDuringItsDeferredStart_IsNotLogged()
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = null;
        scheduler = await SchedulerWhoseStart("shut-down-while-it-starts", async _ =>
        {
            await scheduler.Shutdown();
            throw new OperationCanceledException("The Scheduler was shut down while it was starting.");
        });
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions()));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync();

            scheduler.IsShutdown.Should().BeTrue();
            logs.Errors.Should().BeEmpty("the application shut the scheduler down itself: nothing failed");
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
    /// A scheduler whose name cannot be read, as a <c>RemoteScheduler</c>'s cannot once its server is
    /// unreachable, still has its failed start logged, rather than the name's failure thrown in its place.
    /// </summary>
    [Test]
    public async Task ADeferredStartThatFails_IsLogged_AlsoWhenTheSchedulersNameCannotBeRead()
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Throws(new SchedulerException("Error communicating with remote scheduler."));
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).Throws(new InvalidOperationException(DatabaseDown));
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions()));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync("reading the name for the log must not throw in place of the failure it reports");

            LoggedEntry failure = logs.Errors.Should().ContainSingle().Subject;
            failure.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(DatabaseDown);
            failure.Message.Should().Contain("could not be read");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A stop before the application has started ends the wait for it, rather than waiting for an
    /// <c>ApplicationStarted</c> that will not come.
    /// </summary>
    [Test]
    public async Task StopAsync_BeforeTheApplicationHasStarted_EndsWithoutStartingTheScheduler()
    {
        using LogRecording logs = LogRecording.Start();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        IScheduler scheduler = await SchedulerWhoseStart("stopped-before-the-application-started", _ => Task.CompletedTask);
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions()));

        await hostedService.StartAsync(CancellationToken.None);
        Task stop = hostedService.StopAsync(CancellationToken.None);

        try
        {
            (await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(stop, "the stop ends the wait for the application to start");
            await stop;

            scheduler.IsShutdown.Should().BeTrue();
            scheduler.IsStarted.Should().BeFalse("the stop came before the application started, so nothing started the scheduler");
            logs.Errors.Should().BeEmpty();
        }
        finally
        {
            // Ends a wait the stop did not end, so a failure here leaves nothing running.
            lifetime.SetStarted();
        }
    }

    /// <summary>
    /// A stop and then a start of the same service start the scheduler the factory builds anew, as a
    /// <c>BackgroundService</c> starts again: each start has a stop signal of its own.
    /// </summary>
    [Test]
    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task AStopAndThenAStart_StartTheRebuiltScheduler(bool awaitApplicationStarted, bool withStartDelay)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin plugin = new StartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = DefaultScheduler(logs, plugin);
        QuartzHostedService hostedService = new QuartzHostedService(lifetime, provider.GetRequiredService<ISchedulerFactory>(), Options.Create(new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
            StartDelay = withStartDelay ? TimeSpan.FromMilliseconds(1) : null,
        }));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();
            await hostedService.startupTask;
            IScheduler first = plugin.Scheduler;
            first.IsStarted.Should().BeTrue();

            await hostedService.StopAsync(CancellationToken.None);
            first.IsShutdown.Should().BeTrue();

            await hostedService.StartAsync(CancellationToken.None);
            await hostedService.startupTask;

            IScheduler rebuilt = plugin.Scheduler;
            rebuilt.Should().NotBeSameAs(first, "the factory builds the scheduler anew once the first one is shut down");
            rebuilt.IsStarted.Should().BeTrue("a start after a stop starts the scheduler again");
            rebuilt.InStandbyMode.Should().BeFalse();
            logs.Errors.Should().BeEmpty();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    // The same, for NamedSchedulerHostedService, which starts the schedulers added with AddQuartz(name, ...).
    // Their schedulers are built by the container, which hands its logger factory to the process-wide
    // LogProvider, so these record through Microsoft.Extensions.Logging and reset the provider after. Both
    // services log under the public QuartzHostedService's category.

    [Test]
    public async Task ANamedSchedulersDeferredStartThatFails_IsLoggedOnceWithItsName_AndTheApplicationRunsOn()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin failing = new StartPlugin(_ => throw new InvalidOperationException(DatabaseDown));
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-deferred-start-fails", failing));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions());

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync("the hosted service observes the start it deferred, rather than leaving it to fault a task nobody awaits");

            LoggedEntry failure = logs.Errors.Should().ContainSingle("the failure is logged once").Subject;
            failure.Message.Should().Contain("'named-deferred-start-fails'", "an operator has to know which scheduler did not start");
            failure.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(DatabaseDown);

            lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse("the application runs on, as it did before");
            failing.Scheduler.InStandbyMode.Should().BeTrue("the failed start left the scheduler in standby, running no jobs");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task ANamedSchedulersDeferredStartThatFails_DoesNotKeepTheNextOneFromStarting()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin failing = new StartPlugin(_ => throw new InvalidOperationException(DatabaseDown));
        SecondStartPlugin next = new SecondStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("first-fails", failing), ("second-starts", next));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions());

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();
            await Task.WhenAny(hostedService.startupTask);

            next.Scheduler.IsStarted.Should().BeTrue(
                "the schedulers are independent and the host is running either way, so one that fails its start does not "
                + "leave the ones after it unstarted, as it did before");
            next.Scheduler.InStandbyMode.Should().BeFalse();

            logs.Errors.Should().ContainSingle("only the first one failed")
                .Which.Message.Should().Contain("'first-fails'");
            failing.Scheduler.InStandbyMode.Should().BeTrue();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task ANamedSchedulersDelayedStartThatFails_IsLogged(bool awaitApplicationStarted)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin failing = new StartPlugin(_ => throw new InvalidOperationException(DatabaseDown));
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-delayed-start-fails", failing));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
            StartDelay = TimeSpan.FromMilliseconds(1),
        });

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            // The start task ends once the delay is over and the start has been made.
            Func<Task> delayed = () => hostedService.startupTask;
            await delayed.Should().NotThrowAsync();

            logs.Errors.Should().ContainSingle(
                    "StartDelayed ran the start on a task nobody observed, and logged only a SchedulerException, without the scheduler's name")
                .Which.Message.Should().Contain("'named-delayed-start-fails'");
            failing.Scheduler.InStandbyMode.Should().BeTrue("the failed start left the scheduler in standby, running no jobs");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task ANamedSchedulersStartCancelledBecauseTheApplicationIsStopping_IsNotLogged()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        TaskCompletionSource<bool> entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // A store that is cancelled mid-start wraps what its database call threw.
        StartPlugin cancelled = new StartPlugin(async token =>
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
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-cancelled-start", cancelled));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions());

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
    public async Task ANamedSchedulerTheApplicationShutDownBeforeItsDeferredStart_IsNeitherStartedNorLogged(bool withStartDelay)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin plugin = new StartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-shut-down-by-the-application", plugin));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions
        {
            StartDelay = withStartDelay ? TimeSpan.FromMilliseconds(1) : null,
        });

        try
        {
            await hostedService.StartAsync(CancellationToken.None);

            // The application stops it before it has started.
            await plugin.Scheduler.Shutdown();
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask;
            await deferred.Should().NotThrowAsync();

            logs.Errors.Should().BeEmpty("the application shut the scheduler down itself: there is nothing to start, and nothing failed");
            plugin.Scheduler.IsStarted.Should().BeFalse();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task ANamedSchedulersInlineStartThatFails_StillThrowsFromStartAsync_LeavesTheRestUnstarted_AndShutsAllDown()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        StartPlugin failing = new StartPlugin(_ => throw new InvalidOperationException(DatabaseDown));
        SecondStartPlugin next = new SecondStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("inline-first-fails", failing), ("inline-second", next));
        NamedSchedulerHostedService hostedService = NamedService(provider, new MockApplicationLifetime(), new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        });

        try
        {
            Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

            await start.Should().ThrowAsync<InvalidOperationException>("an inline start runs inside the host's start, which fails with it")
                .WithMessage(DatabaseDown);
            next.Scheduler.IsStarted.Should().BeFalse("the first failure leaves the rest unstarted, as it always has inline");
            failing.Scheduler.IsShutdown.Should().BeTrue("a failed inline start shuts every created scheduler down");
            next.Scheduler.IsShutdown.Should().BeTrue();
            logs.Errors.Should().BeEmpty("the exception reaches the host, which reports it");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A scheduler whose own plugin shuts it down inside its start ends that start with the exception a cancelled
    /// host start ends with. It says nothing about the other schedulers, nor about the host.
    /// </summary>
    [Test]
    public async Task ANamedSchedulerShutDownInsideItsInlineStart_LeavesTheOthersRunning()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        StartPlugin stopping = null;
        stopping = new StartPlugin(_ => stopping.Scheduler.Shutdown(CancellationToken.None));
        SecondStartPlugin next = new SecondStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("inline-shuts-itself-down", stopping), ("inline-runs-on", next));
        NamedSchedulerHostedService hostedService = NamedService(provider, new MockApplicationLifetime(), new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        });

        try
        {
            await hostedService.StartAsync(CancellationToken.None);

            stopping.Scheduler.IsShutdown.Should().BeTrue();
            next.Scheduler.IsShutdown.Should().BeFalse("only the first scheduler was shut down");
            next.Scheduler.IsStarted.Should().BeTrue();
            logs.Errors.Should().BeEmpty("the application shut the scheduler down itself: nothing failed");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// The same for the scheduler of the default hosted service.
    /// </summary>
    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnInlineStartItsOwnShutdownEnded_FailsTheHostsStartOnlyWhenItWasNoCancellation(bool cancelled)
    {
        IScheduler scheduler = null;
        scheduler = await SchedulerWhoseStart("inline-wraps", async _ =>
        {
            await scheduler.Shutdown(CancellationToken.None);
            throw new SchedulerException("The plugin could not start.", cancelled ? new OperationCanceledException() : new InvalidOperationException());
        });
        QuartzHostedService hostedService = new QuartzHostedService(new MockApplicationLifetime(), FactoryOf(scheduler), Options.Create(new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        }));

        Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

        if (cancelled)
        {
            await start.Should().NotThrowAsync("the application shut the scheduler down itself: nothing failed");
        }
        else
        {
            await start.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");
        }

        scheduler.IsShutdown.Should().BeTrue();
        await hostedService.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A scheduler the application shut down before its turn, as a plugin or a listener of the one before it can,
    /// is passed over: its start would be refused, and nothing failed.
    /// </summary>
    [Test]
    public async Task ANamedSchedulerShutDownBeforeItsInlineStart_IsPassedOver_AndTheOthersRun()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        SecondStartPlugin shutDown = new SecondStartPlugin(_ => Task.CompletedTask);
        StartPlugin first = new StartPlugin(_ => shutDown.Scheduler.Shutdown(CancellationToken.None));
        ThirdStartPlugin last = new ThirdStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("inline-shuts-the-next-down", first), ("inline-shut-down", shutDown), ("inline-last", last));
        NamedSchedulerHostedService hostedService = NamedService(provider, new MockApplicationLifetime(), new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        });

        try
        {
            Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

            await start.Should().NotThrowAsync("the application shut the second scheduler down itself: nothing failed");
            shutDown.Scheduler.IsShutdown.Should().BeTrue();
            first.Scheduler.IsStarted.Should().BeTrue();
            first.Scheduler.IsShutdown.Should().BeFalse("only the second scheduler was shut down");
            last.Scheduler.IsStarted.Should().BeTrue("the schedulers after it start");
            last.Scheduler.IsShutdown.Should().BeFalse();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A store or a plugin may wrap the cancellation a shutdown inside the start ends it with, which is no more a
    /// failure than the cancellation itself. Any other exception is one.
    /// </summary>
    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task ANamedSchedulersInlineStartItsOwnShutdownEnded_FailsTheHostsStartOnlyWhenItWasNoCancellation(bool cancelled)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        StartPlugin stopping = null;
        stopping = new StartPlugin(async _ =>
        {
            await stopping.Scheduler.Shutdown(CancellationToken.None);
            throw new SchedulerException("The plugin could not start.", cancelled ? new OperationCanceledException() : new InvalidOperationException());
        });
        SecondStartPlugin next = new SecondStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("inline-wraps", stopping), ("inline-after-it", next));
        NamedSchedulerHostedService hostedService = NamedService(provider, new MockApplicationLifetime(), new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = false,
        });

        try
        {
            Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

            if (cancelled)
            {
                await start.Should().NotThrowAsync("the application shut the scheduler down itself: nothing failed");
                next.Scheduler.IsStarted.Should().BeTrue();
                next.Scheduler.IsShutdown.Should().BeFalse();
            }
            else
            {
                await start.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");
                next.Scheduler.IsStarted.Should().BeFalse("the first failure leaves the rest unstarted");
            }
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task NamedStopAsync_AfterAFailedStart_ShutsTheSchedulersDown(bool awaitApplicationStarted)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin failing = new StartPlugin(_ => throw new InvalidOperationException(DatabaseDown));
        SecondStartPlugin next = new SecondStartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("stopped-first-fails", failing), ("stopped-second", next));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
        });

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // The inline start fails the host's start; that is the test above.
        }

        lifetime.SetStarted();
        if (hostedService.startupTask is not null)
        {
            await Task.WhenAny(hostedService.startupTask);
        }

        lifetime.StopApplication();
        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);

        await stop.Should().NotThrowAsync("the start failure was reported already, by the log or by the host's start");
        failing.Scheduler.IsShutdown.Should().BeTrue("the stop always shuts every scheduler down, which also unbinds it from the repository");
        next.Scheduler.IsShutdown.Should().BeTrue();
    }

    /// <summary>
    /// A start delay no timer will wait out is refused before any named scheduler is built, with the
    /// message the default scheduler's hosted service gives. Left to <c>StartDelayed</c>, a deferred one
    /// faulted a task nobody observed, and the scheduler simply never started.
    /// </summary>
    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public async Task ANamedSchedulersStartDelayNoTimerWillWaitOut_IsRefusedByStartAsync(bool awaitApplicationStarted)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        QuartzHostedServiceOptions options = new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
            StartDelay = TimeSpan.FromDays(60),
        };
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin plugin = new StartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-start-delay-too-long", plugin));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, options);

        Func<Task> defaultStart = () => new QuartzHostedService(new MockApplicationLifetime(), A.Fake<ISchedulerFactory>(), Options.Create(options))
            .StartAsync(CancellationToken.None);
        string defaultRefusal = (await defaultStart.Should().ThrowAsync<ArgumentOutOfRangeException>()).Which.Message;

        try
        {
            Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

            (await start.Should().ThrowAsync<ArgumentOutOfRangeException>("host startup is the last moment anybody is listening"))
                .Which.Message.Should().Be(defaultRefusal, "both hosted services refuse the same setting the same way");
            plugin.Scheduler.Should().BeNull(
                "the refusal comes before any scheduler is built, so nothing is left bound to a start that will never happen");
        }
        finally
        {
            // Started first, as a host does before it stops.
            lifetime.SetStarted();
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task NamedStopAsync_BeforeTheApplicationHasStarted_EndsWithoutStartingTheSchedulers()
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin plugin = new StartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-stopped-before-the-application-started", plugin));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions());

        await hostedService.StartAsync(CancellationToken.None);
        Task stop = hostedService.StopAsync(CancellationToken.None);

        try
        {
            (await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(stop, "the stop ends the wait for the application to start");
            await stop;

            plugin.Scheduler.IsShutdown.Should().BeTrue();
            plugin.Scheduler.IsStarted.Should().BeFalse("the stop came before the application started, so nothing started the scheduler");
            logs.Errors.Should().BeEmpty();
        }
        finally
        {
            // Ends a wait the stop did not end, so a failure here leaves nothing running.
            lifetime.SetStarted();
        }
    }

    [Test]
    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task ANamedSchedulersStopAndThenStart_StartTheRebuiltScheduler(bool awaitApplicationStarted, bool withStartDelay)
    {
        using ContainerLogRecording logs = new ContainerLogRecording();
        MockApplicationLifetime lifetime = new MockApplicationLifetime();
        StartPlugin plugin = new StartPlugin(_ => Task.CompletedTask);
        await using ServiceProvider provider = NamedSchedulers(logs, ("named-restarted", plugin));
        NamedSchedulerHostedService hostedService = NamedService(provider, lifetime, new QuartzHostedServiceOptions
        {
            AwaitApplicationStarted = awaitApplicationStarted,
            StartDelay = withStartDelay ? TimeSpan.FromMilliseconds(1) : null,
        });

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();
            await hostedService.startupTask;
            IScheduler first = plugin.Scheduler;
            first.IsStarted.Should().BeTrue();

            await hostedService.StopAsync(CancellationToken.None);
            first.IsShutdown.Should().BeTrue();

            await hostedService.StartAsync(CancellationToken.None);
            await hostedService.startupTask;

            IScheduler rebuilt = plugin.Scheduler;
            rebuilt.Should().NotBeSameAs(first, "the factory builds the scheduler anew once the first one is shut down");
            rebuilt.IsStarted.Should().BeTrue("a start after a stop starts the scheduler again");
            rebuilt.InStandbyMode.Should().BeFalse();
            logs.Errors.Should().BeEmpty();
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A container with the default scheduler, as <c>AddQuartz()</c> registers it, with a plugin whose
    /// start does what the test says. Its factory builds the scheduler anew once it is shut down.
    /// </summary>
    private static ServiceProvider DefaultScheduler(ContainerLogRecording logs, StartPlugin plugin)
    {
        ServiceCollection services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(logs);
        services.AddSingleton(plugin.GetType(), plugin);
        services.AddQuartz(q => q.SetProperty("quartz.plugin.start.type", plugin.GetType().AssemblyQualifiedName));
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// A container with named schedulers, as <c>AddQuartz(name, ...)</c> registers them, each with a plugin
    /// whose start does what the test says. Each plugin must be of a type of its own: the factory resolves a
    /// plugin from the container by its type.
    /// </summary>
    private static ServiceProvider NamedSchedulers(ContainerLogRecording logs, params (string Name, StartPlugin Plugin)[] schedulers)
    {
        ServiceCollection services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(logs);

        foreach ((string name, StartPlugin plugin) in schedulers)
        {
            services.AddSingleton(plugin.GetType(), plugin);
            services.AddQuartz(name, q => q.SetProperty("quartz.plugin.start.type", plugin.GetType().AssemblyQualifiedName));
        }

        return services.BuildServiceProvider();
    }

    private static NamedSchedulerHostedService NamedService(ServiceProvider provider, MockApplicationLifetime lifetime, QuartzHostedServiceOptions options)
    {
        return new NamedSchedulerHostedService(
            lifetime,
            provider,
            provider.GetRequiredService<IOptionsMonitor<QuartzOptions>>(),
            Options.Create(options));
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

    /// <summary>
    /// A plugin whose start does what the test says, and which keeps the scheduler it was initialized with.
    /// </summary>
    private class StartPlugin : ISchedulerPlugin
    {
        private readonly Func<CancellationToken, Task> start;

        public StartPlugin(Func<CancellationToken, Task> start)
        {
            this.start = start;
        }

        public IScheduler Scheduler { get; private set; }

        public Task Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            Scheduler = scheduler;
            return Task.CompletedTask;
        }

        public Task Start(CancellationToken cancellationToken = default) => start(cancellationToken);

        public Task Shutdown(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>
    /// The plugin of a second named scheduler, of a type of its own, since the container resolves a plugin
    /// by its type.
    /// </summary>
    private sealed class SecondStartPlugin : StartPlugin
    {
        public SecondStartPlugin(Func<CancellationToken, Task> start) : base(start)
        {
        }
    }

    /// <summary>The plugin of a third named scheduler, of a type of its own for the same reason.</summary>
    private sealed class ThirdStartPlugin : StartPlugin
    {
        public ThirdStartPlugin(Func<CancellationToken, Task> start) : base(start)
        {
        }
    }

    private sealed class LoggedEntry
    {
        public LoggedEntry(string message, Exception exception)
        {
            Message = message;
            Exception = exception;
        }

        public string Message { get; }

        public Exception Exception { get; }
    }

    /// <summary>
    /// Records what the hosted services log at error level or above under the category of the public
    /// <see cref="QuartzHostedService" />, which both use, through the container's logger factory. The first
    /// scheduler the container builds makes that factory the process-wide log provider; disposing this
    /// resets it.
    /// </summary>
    private sealed class ContainerLogRecording : Microsoft.Extensions.Logging.ILoggerProvider
    {
        private readonly List<LoggedEntry> errors = new List<LoggedEntry>();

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

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new RecordingLogger(this, categoryName);

        public void Dispose()
        {
            LogProvider.SetCurrentLogProvider(null);
        }

        private sealed class RecordingLogger : Microsoft.Extensions.Logging.ILogger
        {
            private readonly ContainerLogRecording owner;
            private readonly string categoryName;

            public RecordingLogger(ContainerLogRecording owner, string categoryName)
            {
                this.owner = owner;
                this.categoryName = categoryName;
            }

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(MelLogLevel logLevel) => true;

            public void Log<TState>(
                MelLogLevel logLevel,
                Microsoft.Extensions.Logging.EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (categoryName == typeof(QuartzHostedService).FullName && logLevel >= MelLogLevel.Error)
                {
                    lock (owner.errors)
                    {
                        owner.errors.Add(new LoggedEntry(formatter(state, exception), exception));
                    }
                }
            }
        }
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
                        errors.Add(new LoggedEntry(messageFunc(), exception));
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