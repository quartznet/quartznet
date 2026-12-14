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
/// failure. Before 4.11 such a failure faulted a task nobody observed.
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
    public async Task ADeferredStartThatFails_IsLoggedOnce_AndTheHostRunsOnWithTheSchedulerStartable()
    {
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(lifetime, failingStarts: 1, configureHostedService: null);
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();

        Func<Task> deferred = () => hostedService.startupTask!;
        await deferred.Should().NotThrowAsync("the hosted service observes the start it deferred, where 4.10 left it to fault a task nobody awaited");

        FakeLogRecord failure = logs.Collector.GetSnapshot().Should().ContainSingle(x => x.Id.Id == DeferredStartFailed).Subject;
        failure.Level.Should().Be(LogLevel.Error);
        failure.Message.Should().Contain("'failing-start'");
        failure.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(FailingStartPlugin.Failure);

        logs.Collector.GetSnapshot().Should().NotContain(x => x.Id.Id == StoppingHost);
        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeFalse(
            "Ignore is the default, and keeps what 4.10 did to the host: the application runs on");

        scheduler.Status.Should().Be(SchedulerStatus.Created, "the failed start left the scheduler where it was");

        await scheduler.Start();
        scheduler.Status.Should().Be(SchedulerStatus.Running, "the application can start it once the cause is gone");

        await hostedService.StopAsync(CancellationToken.None);
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown);
    }

    [Test]
    public async Task ADeferredStartThatFails_WithStopHost_StopsTheHost_AndTheStopShutsTheSchedulerDown()
    {
        TestLifetime lifetime = new();
        await using ServiceProvider provider = BuildRealSchedulers(
            lifetime,
            failingStarts: 1,
            configureHostedService: options => options.StartFailureBehavior = SchedulerStartFailureBehavior.StopHost);
        QuartzHostedService hostedService = HostedServiceOf(provider);
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await hostedService.StartAsync(CancellationToken.None);
        lifetime.SetStarted();
        await hostedService.startupTask!;

        lifetime.ApplicationStopping.IsCancellationRequested.Should().BeTrue("StopHost asks the host to stop");

        List<FakeLogRecord> records = logs.Collector.GetSnapshot().Where(x => x.Id.Id is DeferredStartFailed or StoppingHost).ToList();
        records.Select(x => x.Id.Id).Should().Equal([DeferredStartFailed, StoppingHost], "the failure is logged first, then why the host stops");
        records[1].Level.Should().Be(LogLevel.Critical);
        records[1].Message.Should().Contain("'failing-start'");

        // What the host does next on StopApplication.
        await hostedService.StopAsync(CancellationToken.None);
        scheduler.Status.Should().Be(SchedulerStatus.Shutdown, "the stop shuts every created scheduler down, the one that failed included");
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
                + "does not leave the ones after it unstarted, as 4.10 did");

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
