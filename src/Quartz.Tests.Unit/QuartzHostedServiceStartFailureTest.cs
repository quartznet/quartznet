using FakeItEasy;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Configuration;
using Quartz.Extensibility;

using Lifetime = Microsoft.Extensions.Hosting.IHostApplicationLifetime;

namespace Quartz.Tests.Unit;

/// <summary>
/// A start the hosted service makes after the host has started is observed: a failure is logged as 4038,
/// <see cref="SchedulerStartFailureBehavior.StopHost" /> stops the host, and a cancelled start is not a
/// failure. Before 4.10.1 such a failure faulted a task nobody observed.
/// </summary>
public class QuartzHostedServiceStartFailureTest
{
    private const int DeferredStartFailed = 4038;
    private const int StoppingHost = 4039;

    private FakeLoggerProvider logs = null!;

    [SetUp]
    public void CreateLogs()
    {
        logs = new FakeLoggerProvider();
    }

    [TearDown]
    public void DisposeLogs()
    {
        logs.Dispose();
    }

    [Test]
    public async Task ADeferredStartThatFails_IsLoggedOnce_AndTheHostRunsOn()
    {
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(lifetime, failingStarts: 1, configureHostedService: null);
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();

        Func<Task> deferred = () => hostedService.startupTask!;
        await deferred.Should().NotThrowAsync("the hosted service observes the start it deferred, where 4.10.0 left it to fault a task nobody awaited");

        FakeLogRecord failure = logs.Collector.GetSnapshot().Should().ContainSingle(x => x.Id.Id == DeferredStartFailed).Subject;
        failure.Level.Should().Be(LogLevel.Error);
        failure.Message.Should().Contain("'failing-start'");
        failure.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(FailingStartPlugin.Failure);

        logs.Collector.GetSnapshot().Should().NotContain(x => x.Id.Id == StoppingHost);
        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse(
            "Ignore is the default, and keeps what 4.10.0 did to the host: the application runs on");

        scheduler.Status.Should().Be(SchedulerStatus.Created, "the failed start left the scheduler where it was");

        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);
        await stop.Should().NotThrowAsync("under Ignore the failure was logged, and the stop is a clean one");
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    [Test]
    public async Task ADeferredStartThatFails_WithStopHost_StopsTheHost_AndTheStopShutsEverySchedulerDownThenThrowsTheFailure()
    {
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(
            lifetime,
            failingStarts: 1,
            configureHostedService: options => options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost,
            secondScheduler: "second");
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IScheduler second = await provider.GetRequiredKeyedService<ISchedulerFactory>("second").GetScheduler();

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await hostedService.startupTask!;

        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeTrue("StopHost asks the host to stop");

        List<FakeLogRecord> records = logs.Collector.GetSnapshot().Where(x => x.Id.Id is DeferredStartFailed or StoppingHost).ToList();
        records.Select(x => x.Id.Id).Should().Equal([DeferredStartFailed, StoppingHost], "the failure is logged first, then why the host stops");
        records[1].Level.Should().Be(LogLevel.Critical);
        records[1].Message.Should().Contain("'failing-start'");

        // What the host does next on StopApplication.
        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);

        await stop.Should().ThrowAsync<InvalidOperationException>(
                "the host's stop fails with the start failure, so the process does not exit as if it had stopped cleanly")
            .WithMessage(FailingStartPlugin.Failure);

        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "every created scheduler is shut down before the failure is thrown, the one that failed included");
        second.Status.Should().Be(SchedulerStatus.Shutdown);

        await stop.Should().ThrowAsync<InvalidOperationException>("a second stop joins the first and observes the same outcome");
    }

    [Test]
    public async Task TwoDelayedStartsThatFailUnderStopHost_AreBothThrownByTheStop()
    {
        // Both starts are under way before either fails, so the first failure's stop does not keep the
        // second from being attempted.
        TaskCompletionSource bothStarting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler first = FailingScheduler("first", new InvalidOperationException("first is down"), bothStarting.Task);
        IScheduler second = FailingScheduler("second", new InvalidOperationException("second is down"), bothStarting.Task);

        await using ServiceProvider provider = BuildWithSchedulers(first, second);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions
            {
                AwaitApplicationStarted = false,
                StartDelay = TimeSpan.Zero,
                StartFailureBehavior = SchedulerStartFailureBehavior.StopHost,
            }));

        await hostedService.StartAsync(CancellationToken.None);
        bothStarting.SetResult();
        await hostedService.startupTask!;

        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);

        (await stop.Should().ThrowAsync<AggregateException>("each failure names a different scheduler, so all of them are reported"))
            .Which.InnerExceptions.Select(x => x.Message).Should().BeEquivalentTo(["first is down", "second is down"]);

        A.CallTo(() => first.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => second.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task AStartFailureUnderStopHost_AndAFailedShutdown_AreBothThrownByTheStop()
    {
        IScheduler scheduler = FailingScheduler("both", new InvalidOperationException("the database is down"));
        A.CallTo(() => scheduler.Shutdown(A<bool>._, A<CancellationToken>._)).Throws(new InvalidOperationException("the shutdown failed too"));

        await using ServiceProvider provider = BuildWithSchedulers(scheduler);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { StartDelay = TimeSpan.Zero, AwaitApplicationStarted = false, StartFailureBehavior = SchedulerStartFailureBehavior.StopHost }));

        await hostedService.StartAsync(CancellationToken.None);
        await hostedService.startupTask!;

        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);

        (await stop.Should().ThrowAsync<AggregateException>())
            .Which.InnerExceptions.Select(x => x.Message).Should().Equal(["the database is down", "the shutdown failed too"], "why the host stopped comes first");
    }

    [Test]
    public async Task UnderStopHost_RunAsyncThrowsTheStartFailure_SoTheProcessExitsWithAFailure()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSingleton<IHostLifetime, SilentHostLifetime>();
        builder.Services.AddLogging(logging => logging.AddProvider(logs));
        builder.Services.AddSingleton(new StartFailures(1));
        builder.Services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "run-async-start-failure");
            q.AddPlugin<FailingStartPlugin>();
        });
        builder.Services.AddQuartzHostedService(options => options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost);

        using IHost host = builder.Build();

        Exception thrown = null;
        try
        {
            await host.RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception e)
        {
            thrown = e;
        }

        thrown.Should().NotBeNull("a host stopped because its scheduler could not start must not look like a clean stop, on the .NET 10 host or the .NET 11 one");
        thrown.Should().NotBeOfType<TimeoutException>("StopHost stops the host");
        Flatten(thrown).Should().Contain(x => x is InvalidOperationException && x.Message == FailingStartPlugin.Failure);
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ASchedulerTheApplicationShutDownBeforeItsDeferredStart_IsNeitherStartedNorLogged(bool withStartDelay)
    {
        FakeTimeProvider clock = new();
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(
            lifetime,
            failingStarts: 0,
            configureHostedService: options =>
            {
                options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost;

                // A delay that does not wait for the application begins inside StartAsync, so the clock
                // is advanced only once the wait is under way.
                options.AwaitApplicationStarted = !withStartDelay;
                options.StartDelay = withStartDelay ? TimeSpan.FromMinutes(1) : null;
            },
            clock: clock);
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hostedService.StartAsync(CancellationToken.None);

        // The application stops it while it waits for the application to start, or for its delay.
        await scheduler.Shutdown();

        lifetime.SetStarted();
        if (withStartDelay)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        await hostedService.startupTask!;

        logs.Collector.GetSnapshot().Should().NotContain(
            x => x.Id.Id == DeferredStartFailed || x.Id.Id == StoppingHost,
            "the application shut the scheduler down itself: there is nothing to start, and nothing failed");
        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse("StopHost is for a start that failed, not for a scheduler the application stopped");

        Func<Task> stop = () => hostedService.StopAsync(CancellationToken.None);
        await stop.Should().NotThrowAsync();
    }

    [Test]
    public async Task ASchedulerTheApplicationShutsDownWhileItStarts_IsNotLoggedAsAFailure()
    {
        // The start refuses, as QuartzScheduler.Start does once Shutdown has been called beside it.
        bool shutDown = false;
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("shut-down-while-starting");
        A.CallTo(() => scheduler.Status).ReturnsLazily(() => shutDown ? SchedulerStatus.Shutdown : SchedulerStatus.Created);
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).Invokes(() => shutDown = true)
            .Throws(new SchedulerException("The Scheduler cannot be restarted after Shutdown() has been called."));

        await using ServiceProvider provider = BuildWithSchedulers(scheduler);
        TestLifetime lifetime = new();
        QuartzHostedService hostedService = new(
            lifetime,
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { StartFailureBehavior = SchedulerStartFailureBehavior.StopHost }));

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await hostedService.startupTask!;

        logs.Collector.GetSnapshot().Should().NotContain(x => x.Id.Id == DeferredStartFailed || x.Id.Id == StoppingHost);
        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse();
    }

    [Test]
    public async Task ADeferredStartThatFails_DoesNotKeepTheNextSchedulerFromStarting()
    {
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(lifetime, failingStarts: 1, configureHostedService: null, secondScheduler: "second");
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler failing = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        IScheduler second = await provider.GetRequiredKeyedService<ISchedulerFactory>("second").GetScheduler();

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            lifetime.SetStarted();

            Func<Task> deferred = () => hostedService.startupTask!;
            await deferred.Should().NotThrowAsync();

            failing.Status.Should().Be(SchedulerStatus.Created);
            second.Status.Should().Be(
                SchedulerStatus.Running,
                "the schedulers are independent and the host is running either way, so one that fails its start "
                + "does not leave the ones after it unstarted, as 4.10.0 did");

            logs.Collector.GetSnapshot().Should().ContainSingle(x => x.Id.Id == DeferredStartFailed)
                .Which.Message.Should().Contain("'failing-start'");
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task ADelayedStartThatFails_IsObservedToo()
    {
        FakeTimeProvider clock = new();
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(
            lifetime,
            failingStarts: 1,
            configureHostedService: options =>
            {
                // Not inline either: the host's start does not wait out a delay.
                options.AwaitApplicationStarted = false;
                options.StartDelay = TimeSpan.FromMinutes(1);
            },
            clock: clock);
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            scheduler.Status.Should().Be(SchedulerStatus.Created, "the delay is not over");

            // The scheduler's own clock, as StartDelayed's was.
            clock.Advance(TimeSpan.FromMinutes(1));
            await hostedService.startupTask!;

            logs.Collector.GetSnapshot().Should().ContainSingle(x => x.Id.Id == DeferredStartFailed,
                "StartDelayed ran the start on a task nobody observed, and logged only a SchedulerException, as 1003, "
                + "without the scheduler's name");
            scheduler.Status.Should().Be(SchedulerStatus.Created);
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task AStartCancelledBecauseTheHostIsStopping_IsNotLoggedAsAFailure()
    {
        TestLifetime lifetime = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("cancelled-start");
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).ReturnsLazily((CancellationToken token) => new ValueTask(StartUntilCancelled(entered, token)));

        await using ServiceProvider provider = BuildWithSchedulers(scheduler);
        QuartzHostedService hostedService = new(
            lifetime,
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { StartFailureBehavior = SchedulerStartFailureBehavior.StopHost }));

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        lifetime.StopApplication();

        Func<Task> deferred = () => hostedService.startupTask!;
        await deferred.Should().NotThrowAsync();

        logs.Collector.GetSnapshot().Should().NotContain(
            x => x.Id.Id == DeferredStartFailed || x.Id.Id == StoppingHost,
            "the host stopped while the scheduler was starting, and a start it cancels has not failed, even wrapped in a store's exception");

        await hostedService.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task AnInlineStartThatFails_StillFailsTheHostsStart_AndShutsTheCreatedSchedulersDown()
    {
        IScheduler failing = A.Fake<IScheduler>();
        A.CallTo(() => failing.Start(A<CancellationToken>._)).Throws(new InvalidOperationException("no database"));
        IScheduler second = A.Fake<IScheduler>();

        await using ServiceProvider provider = BuildWithSchedulers(failing, second);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions
            {
                AwaitApplicationStarted = false,

                // Inline, so not this setting's to decide: the host's start fails whatever it says.
                StartFailureBehavior = SchedulerStartFailureBehavior.Ignore,
            }));

        Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("no database");

        A.CallTo(() => second.Start(A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => failing.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => second.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        logs.Collector.GetSnapshot().Should().NotContain(x => x.Id.Id == DeferredStartFailed, "the exception reaches the host, which reports it");
    }

    /// <summary>
    /// A scheduler the application shut down before its turn, as a listener of the one before it can, is passed over:
    /// its start would be refused, and nothing failed.
    /// </summary>
    [Test]
    public async Task ASchedulerShutDownBeforeItsInlineStart_IsNotStarted_AndTheNextOneIs()
    {
        IScheduler shutDown = A.Fake<IScheduler>();
        A.CallTo(() => shutDown.Status).Returns(SchedulerStatus.Shutdown);
        A.CallTo(() => shutDown.Start(A<CancellationToken>._)).Throws(new SchedulerException("The Scheduler cannot be restarted after Shutdown() has been called."));
        IScheduler next = A.Fake<IScheduler>();

        await using ServiceProvider provider = BuildWithSchedulers(shutDown, next);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        await hostedService.StartAsync(CancellationToken.None);

        A.CallTo(() => shutDown.Start(A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => next.Start(A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        await hostedService.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A store or a plugin may wrap the cancellation a shutdown inside the start ends it with, which is no more a
    /// failure than the cancellation itself. Any other exception is one.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task AnInlineStartItsOwnShutdownEnded_FailsTheHostsStartOnlyWhenItWasNoCancellation(bool cancelled)
    {
        SchedulerStatus status = SchedulerStatus.Created;
        IScheduler shutDown = A.Fake<IScheduler>();
        A.CallTo(() => shutDown.Status).ReturnsLazily(() => status);
        A.CallTo(() => shutDown.Start(A<CancellationToken>._))
            .Invokes(() => status = SchedulerStatus.Shutdown)
            .Throws(new SchedulerException("The plugin could not start.", cancelled ? new OperationCanceledException() : new InvalidOperationException()));
        IScheduler next = A.Fake<IScheduler>();

        await using ServiceProvider provider = BuildWithSchedulers(shutDown, next);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);

        if (cancelled)
        {
            await start.Should().NotThrowAsync();
            A.CallTo(() => next.Start(A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        }
        else
        {
            await start.Should().ThrowAsync<SchedulerException>().WithMessage("The plugin could not start.");
            A.CallTo(() => next.Start(A<CancellationToken>._)).MustNotHaveHappened();
        }

        await hostedService.StopAsync(CancellationToken.None);
    }

    [Test]
    public void AStartFailureBehaviorThatNamesNoMember_IsRefused()
    {
        ServiceCollection services = new();
        services.AddQuartz();
        services.AddQuartzHostedService(options => options.StartFailureBehavior = (SchedulerStartFailureBehavior) 7);

        using ServiceProvider provider = services.BuildServiceProvider();

        Action read = () => _ = provider.GetRequiredService<IOptionsMonitor<QuartzHostedServiceOptions>>().Get(Options.DefaultName);

        read.Should().Throw<OptionsValidationException>().WithMessage("*StartFailureBehavior is 7*Ignore, StopHost*");
    }

    [Test]
    public async Task AStopWhileStartAsyncResolvesSchedulers_CancelsIt_AndShutsDownWhatItResolved()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler first = A.Fake<IScheduler>();

        // The second scheduler's factory is still resolving when the stop comes, and honours its token.
        ISchedulerFactory blocking = A.Fake<ISchedulerFactory>();
        A.CallTo(() => blocking.GetScheduler(A<CancellationToken>._))
            .ReturnsLazily((CancellationToken token) => new ValueTask<IScheduler>(ResolveUntilCancelled(entered, token)));

        SchedulerNameRegistry registry = new();
        registry.Add("second");
        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton(registry);
        services.AddSingleton(FactoryFor(first));
        services.AddKeyedSingleton(typeof(ISchedulerFactory), "second", (_, _) => blocking);
        await using ServiceProvider provider = services.BuildServiceProvider();

        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        Task start = hostedService.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Task stop = hostedService.StopAsync(CancellationToken.None);

        Func<Task> startEnds = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await startEnds.Should().NotThrowAsync("the stop cancels the start it interrupts, which then ends rather than failing the host's start");
        Func<Task> stopEnds = () => stop.WaitAsync(TimeSpan.FromSeconds(30));
        await stopEnds.Should().NotThrowAsync();

        A.CallTo(() => first.Start(A<CancellationToken>._)).MustNotHaveHappened();
        // The stop waits for the start to end, then shuts down every scheduler it resolved.
        A.CallTo(() => first.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task AStopWhileAnInlineStartRuns_CancelsIt_AndShutsTheSchedulerDown()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).ReturnsLazily((CancellationToken token) => new ValueTask(StartUntilCancelled(entered, token)));

        await using ServiceProvider provider = BuildWithSchedulers(scheduler);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        Task start = hostedService.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Task stop = hostedService.StopAsync(CancellationToken.None);

        Func<Task> startEnds = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await startEnds.Should().NotThrowAsync("a start the stop cancelled has not failed, even wrapped in a store's exception");
        Func<Task> stopEnds = () => stop.WaitAsync(TimeSpan.FromSeconds(30));
        await stopEnds.Should().NotThrowAsync();

        A.CallTo(() => scheduler.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task AStopWhoseBudgetRanOut_DisposesItsSignal_AndTheDeferredStartStillRunningEndsQuietly()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("outlives-the-stop");
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).ReturnsLazily((CancellationToken token) => new ValueTask(StartUntilCancelled(entered, token)));

        // FakeItEasy answers a call made with a cancelled token with a cancelled task unless told otherwise;
        // a real shutdown handed a spent budget still shuts down, and stops waiting for jobs.
        A.CallTo(() => scheduler.Shutdown(A<bool>._, A<CancellationToken>._)).Returns(default(ValueTask));

        await using ServiceProvider provider = BuildWithSchedulers(scheduler);
        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions
            {
                AwaitApplicationStarted = false,
                StartDelay = TimeSpan.Zero,
                StartFailureBehavior = SchedulerStartFailureBehavior.StopHost,
            }));

        await hostedService.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // A budget already spent: the stop does not wait for the start, shuts down and disposes its signal,
        // with the start still unwinding from the cancellation the stop sent first.
        Func<Task> stop = () => hostedService.StopAsync(new CancellationToken(canceled: true));
        await stop.Should().NotThrowAsync();

        Func<Task> deferred = () => hostedService.startupTask!.WaitAsync(TimeSpan.FromSeconds(30));
        await deferred.Should().NotThrowAsync("a start linked to a cancelled signal ends, and does not throw ObjectDisposedException once the signal is disposed");

        logs.Collector.GetSnapshot().Should().NotContain(x => x.Id.Id == DeferredStartFailed || x.Id.Id == StoppingHost);
        A.CallTo(() => scheduler.Shutdown(A<bool>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task AStartAfterAStop_StartsNothing()
    {
        ISchedulerFactory factory = A.Fake<ISchedulerFactory>();
        ServiceCollection services = new();
        services.AddSingleton(factory);
        await using ServiceProvider provider = services.BuildServiceProvider();

        QuartzHostedService hostedService = new(
            new TestLifetime(),
            provider,
            new StaticOptionsMonitor(new QuartzHostedServiceOptions { AwaitApplicationStarted = false }));

        await hostedService.StopAsync(CancellationToken.None);

        Func<Task> start = () => hostedService.StartAsync(CancellationToken.None);
        await start.Should().NotThrowAsync();

        // The stop has run and will not run again, so nothing would shut down a scheduler this start created.
        A.CallTo(() => factory.GetScheduler(A<CancellationToken>._)).MustNotHaveHappened();

        Func<Task> stopAgain = () => hostedService.StopAsync(CancellationToken.None);
        await stopAgain.Should().NotThrowAsync();
    }

    private static async Task<IScheduler> ResolveUntilCancelled(TaskCompletionSource entered, CancellationToken token)
    {
        entered.TrySetResult();
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (token.Register(() => cancelled.TrySetResult()))
        {
            await cancelled.Task;
        }

        throw new OperationCanceledException(token);
    }

    private static async Task StartUntilCancelled(TaskCompletionSource entered, CancellationToken token)
    {
        entered.TrySetResult();
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (token.Register(() => cancelled.TrySetResult()))
        {
            await cancelled.Task;
        }

        // As the ADO.NET store reports a database call the token cancelled.
        throw new JobPersistenceException("Couldn't start the scheduler", new OperationCanceledException(token));
    }

    private ServiceProvider BuildRealSchedulers(
        TestLifetime lifetime,
        int failingStarts,
        Action<QuartzHostedServiceOptions> configureHostedService,
        string secondScheduler = null,
        TimeProvider clock = null)
    {
        ServiceCollection services = new();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton<Lifetime>(lifetime);
        services.AddSingleton(new StartFailures(failingStarts));

        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "failing-start");
            q.AddPlugin<FailingStartPlugin>();
            if (clock is not null)
            {
                q.UseTimeProvider(clock);
            }
        });

        if (secondScheduler is not null)
        {
            services.AddQuartz(secondScheduler, q => { });
        }

        services.AddQuartzHostedService(configureHostedService);

        return services.BuildServiceProvider();
    }

    private ServiceProvider BuildWithSchedulers(IScheduler first, IScheduler second = null)
    {
        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton(FactoryFor(first));

        if (second is not null)
        {
            SchedulerNameRegistry registry = new();
            registry.Add("second");
            services.AddSingleton(registry);
            services.AddKeyedSingleton(typeof(ISchedulerFactory), "second", (_, _) => FactoryFor(second));
        }

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// A scheduler whose start fails, once <paramref name="release" /> completes if given.
    /// </summary>
    private static IScheduler FailingScheduler(string name, Exception failure, Task release = null)
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(name);
        A.CallTo(() => scheduler.Start(A<CancellationToken>._)).ReturnsLazily(() => new ValueTask(FailAfter(release ?? Task.CompletedTask, failure)));
        return scheduler;
    }

    private static async Task FailAfter(Task release, Exception failure)
    {
        await release;
        throw failure;
    }

    private static IEnumerable<Exception> Flatten(Exception exception)
    {
        for (Exception current = exception; current is not null; current = current.InnerException)
        {
            yield return current;

            if (current is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions.SelectMany(Flatten))
                {
                    yield return inner;
                }

                yield break;
            }
        }
    }

    private static QuartzHostedService HostedServiceOf(IServiceProvider provider)
    {
        return provider.GetServices<IHostedService>().OfType<QuartzHostedService>().Single();
    }

    private static ISchedulerFactory FactoryFor(IScheduler scheduler)
    {
        ISchedulerFactory factory = A.Fake<ISchedulerFactory>();
        A.CallTo(() => factory.GetScheduler(A<CancellationToken>._)).ReturnsLazily(() => new ValueTask<IScheduler>(scheduler));
        return factory;
    }

    /// <summary>
    /// How many starts of the scheduler <see cref="FailingStartPlugin" /> fails before it lets one through.
    /// </summary>
    private sealed class StartFailures(int count)
    {
        public int Remaining { get; set; } = count;
    }

    /// <summary>
    /// Fails the scheduler's start from inside it, as a store whose database is down does.
    /// </summary>
    private sealed class FailingStartPlugin(StartFailures failures) : ISchedulerPlugin
    {
        public const string Failure = "the database is down";

        public ValueTask Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default) => default;

        public ValueTask Start(CancellationToken cancellationToken = default)
        {
            if (failures.Remaining > 0)
            {
                failures.Remaining--;
                throw new InvalidOperationException(Failure);
            }

            return default;
        }
    }

    /// <summary>
    /// A host lifetime that neither waits for anything nor installs a console handler.
    /// </summary>
    private sealed class SilentHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestLifetime : Lifetime
    {
        private readonly CancellationTokenSource started = new();
        private readonly CancellationTokenSource stopping = new();

        public CancellationToken ApplicationStarted => started.Token;
        public CancellationToken ApplicationStopping => stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void SetStarted() => started.Cancel();

        public void StopApplication() => stopping.Cancel();
    }

    private sealed class StaticOptionsMonitor(QuartzHostedServiceOptions options) : IOptionsMonitor<QuartzHostedServiceOptions>
    {
        public QuartzHostedServiceOptions CurrentValue => options;

        public QuartzHostedServiceOptions Get(string name) => options;

        public IDisposable OnChange(Action<QuartzHostedServiceOptions, string> listener) => null;
    }
}
