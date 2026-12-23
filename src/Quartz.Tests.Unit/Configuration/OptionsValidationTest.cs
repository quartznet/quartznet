#nullable enable

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Util;

namespace Quartz.Tests.Unit.Configuration;

/// <summary>
/// Guards that a configuration mistake is reported when the host starts, by one mechanism, rather than
/// whenever the component that reads it happens to be built.
/// </summary>
/// <remarks>
/// <see cref="IStartupValidator"/> is what a host resolves and runs at the end of <c>Build()</c>, so
/// resolving it here is the same check the application gets — without needing a host.
/// </remarks>
public class OptionsValidationTest
{
    [Test]
    public void ABadSchedulerSettingFailsAtStartupRatherThanAtFirstUse()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.ConfigureScheduler(options => options.IdleWaitTime = TimeSpan.FromMilliseconds(5)));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*IdleWaitTime*",
            "nothing had to resolve QuartzSchedulerOptions for the mistake to be reported");
    }

    [Test]
    public void ABadThreadPoolSettingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UseDefaultThreadPool(options => options.MaxConcurrency = 0));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxConcurrency*");
    }

    /// <summary>
    /// The batch size and the pool size are configured through different builder methods and different
    /// configuration sections, so the pair is only ever wrong by accident — which is what makes it worth
    /// checking.
    /// </summary>
    [Test]
    public void ABatchLargerThanTheThreadPoolFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q =>
        {
            q.UseDefaultThreadPool(maxConcurrency: 4);
            q.ConfigureScheduler(options => options.MaxBatchSize = 10);
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxBatchSize*MaxConcurrency*");
    }

    [Test]
    public void ABatchThatFitsTheThreadPoolIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q =>
        {
            q.UseDefaultThreadPool(maxConcurrency: 10);
            q.ConfigureScheduler(options => options.MaxBatchSize = 10);
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }

    /// <summary>
    /// The ADO.NET options are only checked for a scheduler that chose a persistent store. Validating
    /// them everywhere would make an unset <c>DataSource</c> a startup failure for every in-memory
    /// scheduler, which is a configuration nobody wrote.
    /// </summary>
    [Test]
    public void TheJobStoreOptionsOfAStoreNobodyChoseAreNotChecked()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UseInMemoryStore());

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("AdoJobStoreOptions.DataSource is unset, and this scheduler never reads it");
    }

    [Test]
    public void AMissingDataSourceOnAPersistentStoreFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options => options.DataSource = "")));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*DataSource*");
    }

    /// <summary>
    /// Zero would reach ADO.NET as "wait forever", which is the opposite of what anyone setting a
    /// timeout means, and a negative value throws when it is assigned to the command. Both are caught
    /// at startup rather than at the first statement.
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void ACommandTimeoutThatIsNotPositiveIsAConfigurationError(int seconds)
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.CommandTimeout = TimeSpan.FromSeconds(seconds);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*CommandTimeout*");
    }

    [Test]
    public void ACommandTimeoutLeftUnsetIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options => options.DataSource = "test")));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("an unset timeout means the provider's own default, not a mistake");
    }

    /// <summary>
    /// Zero turns parking a failing trigger off, which is 4.3's behaviour; a negative limit says nothing.
    /// </summary>
    [Test]
    public void ANegativeMaxConsecutiveFireFailuresIsAConfigurationError()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MaxConsecutiveFireFailures = -1;
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxConsecutiveFireFailures*");
    }

    [TestCase(0)]
    [TestCase(1)]
    public void AMaxConsecutiveFireFailuresOfZeroOrMoreIsFine(int limit)
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MaxConsecutiveFireFailures = limit;
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("zero never parks a failing trigger, and any positive count is a limit");
    }

    /// <summary>
    /// The in-memory store's spelling of the same limit, refused the same way (#3974).
    /// </summary>
    [Test]
    public void ANegativeInMemoryMaxConsecutiveFireFailuresIsAConfigurationError()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UseInMemoryStore(options => options.MaxConsecutiveFireFailures = -1));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxConsecutiveFireFailures*");
    }

    /// <summary>
    /// Both of the in-memory store's checks are reported together, so a configuration with two mistakes
    /// is not fixed one restart at a time.
    /// </summary>
    [Test]
    public void EveryInMemoryStoreOptionThatIsWrongIsReported()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UseInMemoryStore(options =>
        {
            options.MisfireThreshold = TimeSpan.Zero;
            options.MaxConsecutiveFireFailures = -1;
        }));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .Which.Failures.Should().HaveCount(2).And.Contain(x => x.Contains("MisfireThreshold")).And.Contain(x => x.Contains("MaxConsecutiveFireFailures"));
    }

    [Test]
    public void AnInMemoryStoreSetsAFailingTriggerErrorAfterFiveFailuresWithoutBeingAskedFor()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UseInMemoryStore());

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<InMemoryJobStoreOptions>>().Value.MaxConsecutiveFireFailures.Should().Be(5,
            "the persistent store's default, for the same reason");
    }

    /// <summary>
    /// A trigger whose every fire fails is parked without being asked for, because the alternative is one
    /// acquired again ahead of its job-mates forever.
    /// </summary>
    [Test]
    public void AFailingTriggerIsParkedAfterFiveFailuresWithoutBeingAskedFor()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options => options.DataSource = "test")));

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<AdoJobStoreOptions>>().Value.MaxConsecutiveFireFailures.Should().Be(5);
    }

    /// <summary>
    /// The store's loops divide by it, so zero ended a loop at its first failure instead of quietening the
    /// log: a node stopped checking in, and its peers took it for dead.
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void ARetryableActionErrorLogThresholdBelowOneIsAConfigurationError(int threshold)
    {
        ServiceCollection services = new();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.RetryableActionErrorLogThreshold = threshold;
        })));

        using ServiceProvider provider = services.BuildServiceProvider();

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*RetryableActionErrorLogThreshold must be at least 1*");
    }

    /// <summary>One reports every failure, which is the most a threshold can ask for.</summary>
    [Test]
    public void ARetryableActionErrorLogThresholdOfOneIsFine()
    {
        ServiceCollection services = new();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.RetryableActionErrorLogThreshold = 1;
        })));

        using ServiceProvider provider = services.BuildServiceProvider();

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }

    /// <summary>
    /// Zero would be a warning on every lock the store takes — the same as no signal at all — and a
    /// negative threshold is a timer that refuses to be created. "Report nothing" is spelled by leaving
    /// it unset.
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void ALockWaitWarningThresholdThatIsNotPositiveIsAConfigurationError(int seconds)
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.LockWaitWarningThreshold = TimeSpan.FromSeconds(seconds);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*LockWaitWarningThreshold*");
    }

    [Test]
    public void ALockWaitWarningThresholdNoTimerWillWaitOutIsAConfigurationError()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.LockWaitWarningThreshold = TimeSpan.FromDays(90);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*LockWaitWarningThreshold*4294967294ms (49.7 days)*");
    }

    [Test]
    public void ALockWaitWarningThresholdTurnedOffIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.LockWaitWarningThreshold = null;
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("null is how an application says it does not want a slow lock reported");
    }

    /// <summary>
    /// A default rather than an opt-in, because the failure it reports is one nothing else reports at
    /// all: a blocked lock statement returns nothing and throws nothing.
    /// </summary>
    [Test]
    public void ASlowLockIsReportedWithoutBeingAskedFor()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options => options.DataSource = "test")));

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<AdoJobStoreOptions>>().Value.LockWaitWarningThreshold
            .Should().Be(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Asking for clustering and then switching it off leaves database locking on, no cluster manager
    /// and no check-in row — a shape nobody means to configure. Not clustering is spelled by not calling
    /// <c>UseClustering</c>.
    /// </summary>
    [Test]
    public void ClusteringThatWasAskedForAndThenTurnedOffIsAConfigurationError()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.ConfigureStore(options => options.DataSource = "test");
            store.UseClustering(clustering => clustering.Enabled = false);
        }));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*UseClustering*");
    }

    [Test]
    public void ClusteringLeftEnabledIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.ConfigureStore(options => options.DataSource = "test");
            store.UseClustering(clustering => clustering.CheckinInterval = TimeSpan.FromSeconds(20));
        }));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }

    /// <summary>
    /// The rule is per scheduler: one clustered and one not is an ordinary deployment.
    /// </summary>
    [Test]
    public void ASchedulerWithoutClusteringIsUnaffectedByAnotherThatHasIt()
    {
        var services = new ServiceCollection();
        services.AddQuartz("clustered", q => q.UsePersistentStore(store =>
        {
            store.ConfigureStore(options => options.DataSource = "test");
            store.UseClustering();
        }));
        services.AddQuartz("solo", q => q.UsePersistentStore(store =>
            store.ConfigureStore(options => options.DataSource = "test")));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
        provider.GetRequiredService<IOptionsMonitor<ClusteringOptions>>().Get("solo").Enabled.Should().BeFalse();
    }

    /// <summary>
    /// A key in the flat bag without the <c>quartz.</c> prefix is read by nothing, so it has no symptom
    /// at all — the scheduler simply runs as if the application had said nothing. Startup is the only
    /// place it can be reported.
    /// </summary>
    [Test]
    public void APropertyKeyNothingReadsFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options => options.Properties["scheduler.instanceName"] = "svc");

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*scheduler.instanceName*quartz.scheduler.instanceName*",
                "the report has to name the key and the spelling that would have worked");
    }

    [Test]
    public void APropertyKeyNothingReadsIsAllowedWhenTheConfigurationCheckIsOff()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options =>
        {
            options.Properties["quartz.checkConfiguration"] = "false";
            options.Properties["myComponent.setting"] = "value";
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("checkConfiguration is the existing way to say the keys are yours");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Durations that end up in a timer
    //
    // Each of these is handed to a wait whose own ceiling is lower than a TimeSpan's, so a value past
    // it is refused by the BCL — in an ArgumentOutOfRangeException naming a parameter of whichever
    // method happened to be running, from wherever that method happened to be called. #3577's arrived
    // out of Shutdown. Startup is where a misconfigured duration can still be reported as one.
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// #3577: the store used to start happily on a 90-day frequency, and the failure arrived later,
    /// out of <c>Shutdown</c>, saying only that something called 'delay' was out of range.
    /// </summary>
    [Test]
    public void AMisfireHandlerFrequencyPastTheTimerCeilingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MisfireHandlerFrequency = TimeSpan.FromDays(90);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*MisfireHandlerFrequency*4294967294ms (49.7 days)*",
                "the report has to name the option and the ceiling, and the one out of Task.Delay named neither");
    }

    [Test]
    public void AMisfireHandlerFrequencyAtTheTimerCeilingIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MisfireHandlerFrequency = TimerLimits.MaxDelay;
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("the ceiling is the longest delay a timer accepts, not the first it refuses");
    }

    /// <summary>
    /// Unset, the frequency <em>is</em> the threshold, so the threshold is what the misfire handler
    /// sleeps for — and it is the setting the application wrote, so it is the one named.
    /// </summary>
    [Test]
    public void AMisfireThresholdPastTheTimerCeilingFailsWhenItIsAlsoTheHandlerFrequency()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MisfireThreshold = TimeSpan.FromDays(90);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*MisfireThreshold*MisfireHandlerFrequency is unset*");
    }

    /// <summary>
    /// With a frequency of its own the threshold never reaches a timer: it is only ever subtracted
    /// from a clock reading, so it is bounded by nothing but the calendar.
    /// </summary>
    [Test]
    public void AMisfireThresholdPastTheTimerCeilingIsFineOnceTheHandlerHasItsOwnFrequency()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.MisfireThreshold = TimeSpan.FromDays(90);
            options.MisfireHandlerFrequency = TimeSpan.FromMinutes(1);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }

    [Test]
    public void ADbRetryIntervalPastTheTimerCeilingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.DbRetryInterval = TimeSpan.FromDays(90);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*DbRetryInterval*4294967294ms (49.7 days)*");
    }

    [Test]
    public void ATransientRetryIntervalPastTheTimerCeilingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store => store.ConfigureStore(options =>
        {
            options.DataSource = "test";
            options.TransientRetryInterval = TimeSpan.FromDays(90);
        })));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*TransientRetryInterval*4294967294ms (49.7 days)*");
    }

    [Test]
    public void ACheckinIntervalPastTheTimerCeilingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.ConfigureStore(options => options.DataSource = "test");
            store.UseClustering(clustering => clustering.CheckinInterval = TimeSpan.FromDays(90));
        }));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*CheckinInterval*4294967294ms (49.7 days)*");
    }

    /// <summary>
    /// The threshold never reached a timer of its own until the check-in loop started retrying a failed
    /// check-in inside interval + threshold (#3777); a value past the ceiling would overflow that sum
    /// in the loop, where nothing catches it, and it already broke every check-in through
    /// <c>CalcFailedIfAfter</c>'s date arithmetic — so it is refused where the interval is.
    /// </summary>
    [Test]
    public void ACheckinMisfireThresholdPastTheTimerCeilingFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.ConfigureStore(options => options.DataSource = "test");
            store.UseClustering(clustering => clustering.CheckinMisfireThreshold = TimeSpan.FromDays(90));
        }));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*CheckinMisfireThreshold*4294967294ms (49.7 days)*");
    }

    /// <summary>
    /// The idle wait is the one duration in the sweep that gets no ceiling. It is spent on a semaphore
    /// rather than a timer, so that a scheduling change can cut it short, and a semaphore takes a
    /// timeout of any length — so a wait past the timer ceiling is strange to configure but not a thing
    /// that breaks, and refusing it would be inventing a limit.
    /// </summary>
    [Test]
    public void AnIdleWaitTimePastTheTimerCeilingIsAllowedBecauseNoTimerWaitsItOut()
    {
        var services = new ServiceCollection();
        services.AddQuartz(q => q.ConfigureScheduler(options => options.IdleWaitTime = TimerLimits.MaxDelay + TimeSpan.FromDays(1)));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("TimerLimitsTest holds the semaphore behaviour this rests on");
    }

    /// <summary>
    /// The start delay has the worst symptom of the lot: <c>StartDelayed</c> waits on a task nobody
    /// observes, so a delay the timer refuses faults that task, is collected without a word, and leaves
    /// a scheduler that was created, bound and reported healthy and simply never starts.
    /// </summary>
    /// <remarks>
    /// Read through the monitor rather than <see cref="IStartupValidator"/>, because these options are
    /// per scheduler name and the names are not known where the validator is registered. This is the
    /// read the hosted service makes for every scheduler while the host starts.
    /// </remarks>
    [Test]
    public void AStartDelayPastTheTimerCeilingFailsWhenTheHostedServiceReadsIt()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.AddQuartzHostedService(options => options.StartDelay = TimeSpan.FromDays(90));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptionsMonitor<QuartzHostedServiceOptions>>().Get(Options.DefaultName);

        act.Should().Throw<OptionsValidationException>().WithMessage("*StartDelay*4294967294ms (49.7 days)*");
    }

    [Test]
    public void AStartDelayShortEnoughToWaitOutIsFine()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.AddQuartzHostedService(options => options.StartDelay = TimeSpan.FromMinutes(5));

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptionsMonitor<QuartzHostedServiceOptions>>().Get(Options.DefaultName);

        act.Should().NotThrow();
    }

    /// <summary>
    /// The two settings are two answers to the same question, and writing both down asks for opposite
    /// things. Only both being <em>stated</em> is refused: <c>OverwriteExistingData</c>'s default of
    /// <see langword="true" /> is a default rather than a statement.
    /// </summary>
    [Test]
    public void AskingToIgnoreDuplicatesWhileStillOverwritingThemFailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options =>
        {
            options.Scheduling.IgnoreDuplicates = true;
            options.Scheduling.OverwriteExistingData = true;
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*IgnoreDuplicates*", "the setting that would do nothing is named")
            .WithMessage("*OverwriteExistingData*", "and so is the one that made it do nothing")
            .WithMessage("*default rather than a statement*",
                "the message says why setting IgnoreDuplicates on its own is fine and this is not");
    }

    /// <summary>
    /// The one-liner the migration guide recommends. Setting <c>IgnoreDuplicates</c> and nothing else
    /// starts, and means what it says: overwriting is off.
    /// </summary>
    /// <remarks>
    /// It used to be a fatal startup error, which is what stopped this repository's own Worker and
    /// ASP.NET Core examples booting on beta.1.
    /// </remarks>
    [Test]
    public void IgnoringDuplicatesOnItsOwnStartsAndTurnsOverwritingOff()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options => options.Scheduling.IgnoreDuplicates = true);

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();

        SchedulingOptions scheduling = provider.GetRequiredService<IOptions<QuartzOptions>>().Value.Scheduling;
        scheduling.EffectiveOverwriteExistingData.Should().BeFalse(
            "nothing stated OverwriteExistingData, so asking for duplicates to be passed over is the "
            + "whole of what was asked for");
    }

    /// <summary>
    /// Clearing <c>OverwriteExistingData</c> and stopping there still makes a duplicate key an error, so
    /// the two settings remain three distinct positions rather than two.
    /// </summary>
    [Test]
    public void ClearingOverwriteWithoutIgnoringDuplicatesLeavesADuplicateAnError()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options => options.Scheduling.OverwriteExistingData = false);

        using var provider = services.BuildServiceProvider();

        provider.Invoking(p => p.GetRequiredService<IStartupValidator>().Validate()).Should().NotThrow();

        SchedulingOptions scheduling = provider.GetRequiredService<IOptions<QuartzOptions>>().Value.Scheduling;
        scheduling.EffectiveOverwriteExistingData.Should().BeFalse();
        scheduling.IgnoreDuplicates.Should().BeFalse("a duplicate key is still reported rather than passed over");
    }

    [Test]
    public void IgnoringDuplicatesInsteadOfOverwritingThemPassesValidation()
    {
        var services = new ServiceCollection();
        services.AddQuartz();
        services.Configure<QuartzOptions>(options =>
        {
            options.Scheduling.OverwriteExistingData = false;
            options.Scheduling.IgnoreDuplicates = true;
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("this is the pair that says 'leave what is already stored alone'");
    }

    [Test]
    public void TheDefaultSchedulingSettingsPassValidation()
    {
        var services = new ServiceCollection();
        services.AddQuartz();

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow("OverwriteExistingData is on by default and the other two are off, which is a pair that agrees");
    }

    /// <summary>
    /// A health check tag that names nothing, or names the same thing twice, is a typo — and a probe
    /// filtered on it silently matches nothing.
    /// </summary>
    [TestCase("", "empty or whitespace", TestName = "AHealthCheckTagThatNamesNothingIsRefused(empty)")]
    [TestCase("   ", "empty or whitespace", TestName = "AHealthCheckTagThatNamesNothingIsRefused(whitespace)")]
    public void AHealthCheckTagThatNamesNothingIsRefused(string tag, string expected)
    {
        QuartzHealthCheckOptions options = new();
        options.Tags.Add("ready");
        options.Tags.Add(tag);

        ValidateOptionsResult result = new QuartzHealthCheckOptionsValidator().Validate(name: null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain(expected);
    }

    [Test]
    public void AHealthCheckTagGivenTwiceIsRefused()
    {
        QuartzHealthCheckOptions options = new();
        options.Tags.Add("ready");
        options.Tags.Add("ready");

        ValidateOptionsResult result = new QuartzHealthCheckOptionsValidator().Validate(name: null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("'ready' is given more than once");
    }

    [Test]
    public void TagsThatNameDistinctProbesPassValidation()
    {
        QuartzHealthCheckOptions options = new();
        options.Tags.Add("ready");
        options.Tags.Add("live");

        new QuartzHealthCheckOptionsValidator().Validate(name: null, options).Succeeded.Should().BeTrue();
    }

    /// <summary>
    /// <see cref="JobFactoryOptions" /> has nothing that can be wrong, and its validator says so rather
    /// than the type being missing from the set — see <c>OptionsConventionTest</c>.
    /// </summary>
    [Test]
    public void TheJobFactoryOptionsValidatorRefusesNothing()
    {
        new JobFactoryOptionsValidator()
            .Validate(name: null, new JobFactoryOptions { ConfigureScope = (_, _, _) => { } })
            .Succeeded.Should().BeTrue();
    }

    [Test]
    public void TheFlatKeysASchedulerIsConfiguredWithPassValidation()
    {
        var services = new ServiceCollection();
        services.AddQuartz(new Dictionary<string, string?>
        {
            ["quartz.scheduler.instanceName"] = "svc",
            ["quartz.threadPool.maxConcurrency"] = "4",
        });

        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }
}
