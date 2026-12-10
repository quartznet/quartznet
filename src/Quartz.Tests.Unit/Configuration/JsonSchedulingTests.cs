
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Impl.Triggers;

namespace Quartz.Tests.Unit.Configuration;

public class JsonSchedulingTests
{
    [Test]
    public void AddQuartz_WithCronTriggerInJson_PopulatesOptions()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Scheduler:InstanceName", "JsonTest" },
            { "Schedule:Jobs:0:Name", "testJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "testTrigger" },
            { "Schedule:Triggers:0:JobName", "testJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0/30 * * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<QuartzSchedulerOptions>>().Value
            .InstanceName.Should().Be("JsonTest");
        provider.ScheduledJobs().Should().HaveCount(1);
        provider.ScheduledTriggers().Should().HaveCount(1);
        provider.ScheduledTriggers()[0].Should().BeAssignableTo<ICronTrigger>();
    }

    [Test]
    public void AddQuartz_WithSimpleTrigger_PopulatesOptions()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "simpleJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "simpleTrigger" },
            { "Schedule:Triggers:0:JobName", "simpleJob" },
            { "Schedule:Triggers:0:Simple:RepeatCount", "-1" },
            { "Schedule:Triggers:0:Simple:Interval", "00:00:10" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        var trigger = (ISimpleTrigger) provider.ScheduledTriggers()[0];
        trigger.RepeatCount.Should().Be(-1);
        trigger.RepeatInterval.Should().Be(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// A recurrence rule is a schedule a file can declare, and everything the declaration says has to
    /// reach the trigger: the rule, the anchor it repeats from, the misfire instruction and the zone
    /// the rule's days and times are read in.
    /// </summary>
    /// <remarks>
    /// The anchor is the trigger's own <c>StartTime</c> rather than a field of the recurrence section:
    /// a rule repeats from a moment the way <c>DTSTART</c> does, and every other schedule type in this
    /// format already starts from that field.
    /// </remarks>
    [Test]
    public void AddQuartz_WithRecurrenceTriggerInJson_CarriesTheRuleAnchorMisfireAndZone()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "recurringJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "recurrenceTrigger" },
            { "Schedule:Triggers:0:JobName", "recurringJob" },
            { "Schedule:Triggers:0:StartTime", "2026-01-05T09:00:00Z" },
            { "Schedule:Triggers:0:Recurrence:Rule", "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO" },
            { "Schedule:Triggers:0:Recurrence:TimeZone", "America/New_York" },
            { "Schedule:Triggers:0:Recurrence:MisfireInstruction", "DoNothing" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();

        IRecurrenceTrigger trigger = provider.ScheduledTriggers().Should().ContainSingle()
            .Which.Should().BeAssignableTo<IRecurrenceTrigger>(
                "a Recurrence section is what makes the trigger a recurrence one").Subject;

        trigger.RecurrenceRule.Should().Be("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO");
        trigger.StartTimeUtc.Should().Be(new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero),
            "every second week is counted from somewhere, and the trigger's start time is where");
        trigger.MisfireInstruction.Should().Be(RecurrenceTriggerMisfireInstruction.DoNothing);
        trigger.TimeZone.Should().Be(TimeZones.FindById("America/New_York"),
            "a rule naming a day names it in some zone, and a schedule read on a machine in another one has to fire the same");
    }

    [Test]
    public void AddQuartz_WithAnUnparseableRecurrenceRule_IsRejected()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "recurringJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "recurrenceTrigger" },
            { "Schedule:Triggers:0:JobName", "recurringJob" },
            { "Schedule:Triggers:0:Recurrence:Rule", "FREQ=FORTNIGHTLY" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();

        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>(
                "a rule nobody can parse is a mistake to report while the application is still starting")
            .WithMessage("*FREQ=FORTNIGHTLY*");
    }

    [TestCase("DoNothing", 2)]
    [TestCase("FireOnceNow", 1)]
    [TestCase("FireAndProceed", 1)]
    [TestCase("IgnoreMisfirePolicy", -1)]
    // A simple trigger's name on a cron trigger. It resolved before the per-family maps existed and
    // still does - to 2, DoNothing - but the resolver now says so instead of leaving it to be
    // discovered in production.
    [TestCase("RescheduleNowWithExistingRepeatCount", 2)]
    public void AddQuartz_CronTriggerMisfireInstruction_IsReadPerFamily(string name, int expected)
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "misfireJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Job.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "misfireTrigger" },
            { "Schedule:Triggers:0:JobName", "misfireJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0/30 * * * * ?" },
            { "Schedule:Triggers:0:Cron:MisfireInstruction", name },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();

        provider.ScheduledTriggers()[0].MisfireInstructionCode.Should().Be(expected);
    }

    [Test]
    public void AddQuartz_MisfireInstructionOfAnotherFamilyWithNoCounterpart_IsRejected()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "misfireJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Job.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "misfireTrigger" },
            { "Schedule:Triggers:0:JobName", "misfireJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0/30 * * * * ?" },
            { "Schedule:Triggers:0:Cron:MisfireInstruction", "RescheduleNextWithRemainingCount" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();

        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>().WithMessage("*RescheduleNextWithRemainingCount*cron*");
    }

    [Test]
    public void AddQuartzSchedulers_SchedulersSection_RegistersNamedSchedulers()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedulers:Primary:ThreadPool:MaxConcurrency", "10" },
            { "Schedulers:Secondary:ThreadPool:MaxConcurrency", "5" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartzSchedulers(config);

        var provider = services.BuildServiceProvider();
        var threadPool = provider.GetRequiredService<IOptionsSnapshot<ThreadPoolOptions>>();

        threadPool.Get("Primary").MaxConcurrency.Should().Be(10);
        threadPool.Get("Secondary").MaxConcurrency.Should().Be(5);
    }

    [Test]
    public void AddQuartz_NamedScheduler_WithRootSectionContainingSchedulers_ResolvesSubsection()
    {
        // Reproduces #3106: passing the root "Quartz" section (which holds the scheduler under
        // "Schedulers:{name}") to the named overload should resolve down to that scheduler's section.
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedulers:LocalScheduler:ThreadPool:MaxConcurrency", "7" },
            { "Schedulers:LocalScheduler:Schedule:Jobs:0:Name", "rootJob" },
            { "Schedulers:LocalScheduler:Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedulers:LocalScheduler:Schedule:Jobs:0:Durable", "true" },
            { "Schedulers:LocalScheduler:Schedule:Triggers:0:Name", "rootTrigger" },
            { "Schedulers:LocalScheduler:Schedule:Triggers:0:JobName", "rootJob" },
            { "Schedulers:LocalScheduler:Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz("LocalScheduler", config);

        var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptionsSnapshot<ThreadPoolOptions>>()
            .Get("LocalScheduler").MaxConcurrency.Should().Be(7);
        provider.ScheduledJobs("LocalScheduler").Should().HaveCount(1);
        provider.ScheduledJobs("LocalScheduler")[0].Key.Name.Should().Be("rootJob");
        provider.ScheduledTriggers("LocalScheduler").Should().HaveCount(1);
    }

    [Test]
    public void AddQuartzSchedulers_SchedulersAndDirectConfig_Throws()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Scheduler:InstanceName", "Default" },
            { "Schedulers:Named:ThreadPool:MaxConcurrency", "5" },
        });

        var services = new ServiceCollection();
        services.AddLogging();

        var act = () => services.AddQuartzSchedulers(config);
        act.Should().Throw<SchedulerConfigException>().WithMessage("*both*Schedulers*");
    }

    [Test]
    public void AddQuartzSchedulers_SchedulersWithTopLevelSchedule_Throws()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedulers:Primary:ThreadPool:MaxConcurrency", "5" },
            { "Schedule:Jobs:0:Name", "strayJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
        });

        var services = new ServiceCollection();
        services.AddLogging();

        var act = () => services.AddQuartzSchedulers(config);
        act.Should().Throw<SchedulerConfigException>().WithMessage("*top-level*Schedule*");
    }

    [Test]
    public void AddQuartz_WithASchedulersSection_PointsAtAddQuartzSchedulers()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedulers:Primary:ThreadPool:MaxConcurrency", "5" },
        });

        var services = new ServiceCollection();
        services.AddLogging();

        var act = () => services.AddQuartz(config);
        act.Should().Throw<SchedulerConfigException>().WithMessage("*AddQuartzSchedulers*",
            "one call registering an unknown number of schedulers depending on the shape of a file is "
            + "two methods wearing one name");
    }

    [Test]
    public void AddQuartzSchedulers_WithoutASchedulersSection_PointsAtAddQuartz()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "ThreadPool:MaxConcurrency", "5" },
        });

        var services = new ServiceCollection();
        services.AddLogging();

        var act = () => services.AddQuartzSchedulers(config);
        act.Should().Throw<SchedulerConfigException>().WithMessage("*AddQuartz(configuration)*");
    }

    [Test]
    public void AddQuartz_WithoutScheduleSection_WorksFine()
    {
        var config = BuildConfig(new Dictionary<string, string> { { "Scheduler:InstanceName", "NoSchedule" } });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IOptions<QuartzSchedulerOptions>>().Value
            .InstanceName.Should().Be("NoSchedule");
        provider.ScheduledJobs().Should().BeEmpty();
    }

    [Test]
    public void AddQuartz_SchedulingSectionInJson_PopulatesSchedulingOptions()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Scheduling:OverwriteExistingData", "false" },
            { "Scheduling:IgnoreDuplicates", "true" },
            { "Scheduling:ScheduleTriggerRelativeToReplacedTrigger", "true" },
            { "Schedule:Jobs:0:Name", "testJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "testTrigger" },
            { "Schedule:Triggers:0:JobName", "testJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 12 * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<QuartzOptions>>().Value;

        options.Scheduling.OverwriteExistingData.Should().BeFalse();
        options.Scheduling.IgnoreDuplicates.Should().BeTrue();
        options.Scheduling.ScheduleTriggerRelativeToReplacedTrigger.Should().BeTrue();
        provider.ScheduledJobs().Should().HaveCount(1);
    }

    [Test]
    public void AddQuartz_SchedulingSectionOnly_WithoutScheduleSection_WorksFine()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Scheduler:InstanceName", "SchedulingOnly" },
            { "Scheduling:OverwriteExistingData", "false" },
            { "Scheduling:IgnoreDuplicates", "true" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<QuartzOptions>>().Value;

        options.Scheduling.OverwriteExistingData.Should().BeFalse();
        options.Scheduling.IgnoreDuplicates.Should().BeTrue();
        provider.ScheduledJobs().Should().BeEmpty();
    }

    [Test]
    public void AddQuartz_NamedScheduler_WithCustomTypeLoader_UsesConfiguredLoader()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "customLoaderJob" },
            { "Schedule:Jobs:0:JobType", "MyApp.AliasedJob" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "customLoaderTrigger" },
            { "Schedule:Triggers:0:JobName", "customLoaderJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz("CustomLoader", config, c =>
        {
            c.UseTypeLoader<AliasTypeLoader>();
        });

        var provider = services.BuildServiceProvider();
        var jobs = provider.ScheduledJobs("CustomLoader");

        jobs.Should().HaveCount(1);
        jobs[0].Key.Name.Should().Be("customLoaderJob");
        jobs[0].JobType.FullName.Should().Contain("Quartz.Jobs.NativeJob");
    }

    /// <summary>
    /// A job type named in configuration is resolved while the schedule is read, so a name nothing
    /// loads stops the scheduler from being built rather than the job from running at its first fire.
    /// </summary>
    [Test]
    public void AddQuartz_JobTypeNothingLoads_FailsWhenTheScheduleIsRead()
    {
        IConfiguration config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "missingJob" },
            { "Schedule:Jobs:0:JobType", "Acme.Jobs.MissingJob, Acme.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
        });

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz(config);

        using ServiceProvider provider = services.BuildServiceProvider();

        Action act = () => provider.ScheduledJobs();

        act.Should().Throw<TypeLoadException>().WithMessage("*Acme.Jobs.MissingJob*",
            "the scheduler's type loader is asked while the schedule is read, and its failure is the one the application sees");
    }

    /// <summary>
    /// The resolved type is checked for being a job in the same place, before anything is scheduled.
    /// </summary>
    [Test]
    public void AddQuartz_JobTypeThatIsNotAJob_FailsWhenTheScheduleIsRead()
    {
        IConfiguration config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "notAJob" },
            { "Schedule:Jobs:0:JobType", typeof(NotAJob).AssemblyQualifiedName! },
            { "Schedule:Jobs:0:Durable", "true" },
        });

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz(config);

        using ServiceProvider provider = services.BuildServiceProvider();

        Action act = () => provider.ScheduledJobs();

        act.Should().Throw<ArgumentException>().WithMessage("*IJob*",
            "a configured type that loads but is not a job is refused while the schedule is read, not deferred to its first fire");
    }

    /// <summary>A type that loads by name and implements nothing a scheduler can run.</summary>
    private sealed class NotAJob;

    [Test]
    public void AddQuartz_WithExecutionGroupInJson_PopulatesOptions()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "groupJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "groupTrigger" },
            { "Schedule:Triggers:0:JobName", "groupJob" },
            { "Schedule:Triggers:0:ExecutionGroup", "batch" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        triggers.Should().HaveCount(1);
        var trigger = (Quartz.Impl.Triggers.TriggerBase) triggers[0];
        trigger.ExecutionGroup.Should().Be("batch");
    }

    [Test]
    public void AddQuartz_WithPreferredNodeInJson_PinsTheTrigger()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "pinnedJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "pinnedTrigger" },
            { "Schedule:Triggers:0:JobName", "pinnedJob" },
            { "Schedule:Triggers:0:PreferredNode", "production-node-1" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Name", "autoPinnedTrigger" },
            { "Schedule:Triggers:1:JobName", "pinnedJob" },
            { "Schedule:Triggers:1:PreferredNode", "*" },
            { "Schedule:Triggers:1:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:2:Name", "unpinnedTrigger" },
            { "Schedule:Triggers:2:JobName", "pinnedJob" },
            { "Schedule:Triggers:2:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        triggers.Should().HaveCount(3);
        triggers.Single(x => x.Key.Name == "pinnedTrigger").PreferredNode.Node.Should().Be("production-node-1",
            "the Schedule section and a standalone quartz_jobs.json are one format, so a field on one is "
            + "a field on the other");
        triggers.Single(x => x.Key.Name == "autoPinnedTrigger").PreferredNode.Should().Be(PreferredNode.Auto);
        triggers.Single(x => x.Key.Name == "unpinnedTrigger").PreferredNode.Should().Be(PreferredNode.None);
    }

    [Test]
    public void AddQuartz_WithOverlapPolicyInJson_GivesTheTriggerThatPolicy()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "skipping" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:OverlapPolicy", "skip" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Name", "ordinary" },
            { "Schedule:Triggers:1:JobName", "reportJob" },
            { "Schedule:Triggers:1:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        triggers.Single(x => x.Key.Name == "skipping").OverlapPolicy.Should().Be(OverlapPolicy.Skip,
            "the policy is a setting of the trigger, named in any case");
        triggers.Single(x => x.Key.Name == "ordinary").OverlapPolicy.Should().Be(OverlapPolicy.Default,
            "a trigger that names none gets Default, as one built in code does");
    }

    [Test]
    public void AddQuartz_WithAnOverlapPolicyThatIsNotOne_IsRefused()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "typo" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:OverlapPolicy", "SkipIt" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>(
                "a trigger meant not to overlap that silently would is a mistake to report at startup")
            .WithMessage("*'SkipIt' is not an overlap policy*BufferOne*");
    }

    [Test]
    public void AddQuartz_WithMisfireThresholdInJson_GivesTheTriggerThatThresholdAndLeavesItsInstructionUnstated()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "tolerant" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:MisfireThreshold", "00:10:00" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Name", "smart" },
            { "Schedule:Triggers:1:JobName", "reportJob" },
            { "Schedule:Triggers:1:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Cron:MisfireInstruction", "SmartPolicy" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        ITrigger tolerant = triggers.Single(x => x.Key.Name == "tolerant");
        tolerant.MisfireThreshold.Should().Be(TimeSpan.FromMinutes(10), "the threshold is a setting of the trigger, whatever its schedule");
        ((Quartz.Impl.Triggers.TriggerBase) tolerant).MisfireInstructionStated.Should().BeFalse(
            "a file that names no instruction leaves it to the scheduler's default");

        ITrigger smart = triggers.Single(x => x.Key.Name == "smart");
        smart.MisfireThreshold.Should().BeNull("a trigger that names none is on the store's threshold, as one built in code is");
        ((Quartz.Impl.Triggers.TriggerBase) smart).MisfireInstructionStated.Should().BeTrue(
            "a file that names SmartPolicy states it, and the scheduler's default then leaves it alone");
    }

    [Test]
    public void AddQuartz_WithAMisfireThresholdThatIsNotOne_IsRefused()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "typo" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:MisfireThreshold", "ten minutes" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>(
                "a trigger meant to tolerate a delay that silently would not is a mistake to report at startup")
            .WithMessage("*'ten minutes' is not a misfire threshold*TimeSpan*");
    }

    [Test]
    public void AddQuartz_WithJobTimeoutInJson_GivesTheTriggerThatBudget()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "bounded" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:JobTimeout", "00:10:00" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Name", "unbounded" },
            { "Schedule:Triggers:1:JobName", "reportJob" },
            { "Schedule:Triggers:1:JobTimeout", "00:00:00" },
            { "Schedule:Triggers:1:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:2:Name", "ordinary" },
            { "Schedule:Triggers:2:JobName", "reportJob" },
            { "Schedule:Triggers:2:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        triggers.Single(x => x.Key.Name == "bounded").GetJobTimeout().Should().Be(TimeSpan.FromMinutes(10),
            "a budget kept in configuration is a setting of the trigger, whatever its schedule (#4560)");
        triggers.Single(x => x.Key.Name == "unbounded").GetJobTimeout().Should().Be(TimeSpan.Zero, "zero says the firings have no timeout");
        triggers.Single(x => x.Key.Name == "ordinary").GetJobTimeout().Should().BeNull(
            "a trigger that names none takes its job type's or the scheduler's, as one built in code does");
    }

    [Test]
    public void AddQuartz_WithAJobTimeoutThatIsNotOne_IsRefused()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "typo" },
            { "Schedule:Triggers:0:JobName", "reportJob" },
            { "Schedule:Triggers:0:JobTimeout", "five minutes" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>(
                "a trigger meant to be bounded that silently would not be is a mistake to report at startup")
            .WithMessage("*'five minutes' is not a job timeout*TimeSpan*");
    }

    [Test]
    public void AddQuartz_WithMeasureIntervalFromCompletionInJson_MakesTheSimpleTriggerAFixedDelayOne()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "pollJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "fixed-delay" },
            { "Schedule:Triggers:0:JobName", "pollJob" },
            { "Schedule:Triggers:0:Simple:Interval", "00:00:30" },
            { "Schedule:Triggers:0:Simple:RepeatCount", "-1" },
            { "Schedule:Triggers:0:Simple:MeasureIntervalFromCompletion", "true" },
            { "Schedule:Triggers:1:Name", "fixed-rate" },
            { "Schedule:Triggers:1:JobName", "pollJob" },
            { "Schedule:Triggers:1:Simple:Interval", "00:00:30" },
            { "Schedule:Triggers:1:Simple:RepeatCount", "-1" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        ((ISimpleTrigger) triggers.Single(x => x.Key.Name == "fixed-delay")).MeasureIntervalFromCompletion.Should().BeTrue();
        ((ISimpleTrigger) triggers.Single(x => x.Key.Name == "fixed-rate")).MeasureIntervalFromCompletion.Should().BeFalse(
            "a simple schedule that does not say so runs at a fixed rate, as one built in code does");
    }

    [Test]
    public void AddQuartz_WithAMeasureIntervalFromCompletionThatIsNotABoolean_IsRefused()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "pollJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "typo" },
            { "Schedule:Triggers:0:JobName", "pollJob" },
            { "Schedule:Triggers:0:Simple:Interval", "00:00:30" },
            { "Schedule:Triggers:0:Simple:MeasureIntervalFromCompletion", "sometimes" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        Action act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>().WithMessage("*'sometimes'*Simple.MeasureIntervalFromCompletion*");
    }

    [Test]
    public void AddQuartz_WithContinuationInJson_MakesTheTriggerWaitForTheParent()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "importJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "reconcile" },
            { "Schedule:Triggers:0:JobName", "importJob" },
            { "Schedule:Triggers:0:ContinuesAfter:Name", "import" },
            { "Schedule:Triggers:0:ContinuesAfter:Group", "nightly" },
            { "Schedule:Triggers:0:ContinuationCondition", "OnFailure|OnCancellation" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:1:Name", "cleanup" },
            { "Schedule:Triggers:1:JobName", "importJob" },
            { "Schedule:Triggers:1:ContinuesAfter:Name", "import" },
            { "Schedule:Triggers:1:Cron:Expression", "0 0 * * * ?" },
            { "Schedule:Triggers:2:Name", "ordinary" },
            { "Schedule:Triggers:2:JobName", "importJob" },
            { "Schedule:Triggers:2:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var triggers = provider.ScheduledTriggers();

        triggers.Should().HaveCount(3);
        triggers.Single(x => x.Key.Name == "reconcile").Continuation.Should().Be(
            Continuation.After(new TriggerKey("import", "nightly"), ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation),
            "the Schedule section and a standalone quartz_jobs.json are one format, so a field on one is "
            + "a field on the other");
        triggers.Single(x => x.Key.Name == "cleanup").Continuation.Should().Be(
            Continuation.After(new TriggerKey("import", "DEFAULT"), ContinuationCondition.OnSuccess),
            "an omitted group is the default group and an omitted condition is 'only if it worked'");
        triggers.Single(x => x.Key.Name == "ordinary").Continuation.IsNone.Should().BeTrue();
    }

    [Test]
    public void AddQuartz_WithAConditionAndNoParentInJson_IsRefused()
    {
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "importJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "reconcile" },
            { "Schedule:Triggers:0:JobName", "importJob" },
            { "Schedule:Triggers:0:ContinuationCondition", "OnAnyOutcome" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config);

        using var provider = services.BuildServiceProvider();
        var act = () => provider.ScheduledTriggers();

        act.Should().Throw<SchedulerConfigException>(
                "a condition says how a wait ends, and there is no wait here to end")
            .WithMessage("*names the trigger whose firing it waits for*");
    }

    [Test]
    public void AddQuartz_StartTimeSecondsInFutureInJson_IsRelativeToTheSchedulersClock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "clockJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "clockTrigger" },
            { "Schedule:Triggers:0:JobName", "clockJob" },
            { "Schedule:Triggers:0:StartTimeSecondsInFuture", "90" },
            { "Schedule:Triggers:0:Simple:Interval", "00:00:10" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config, q => q.UseTimeProvider(clock));

        using var provider = services.BuildServiceProvider();

        provider.ScheduledTriggers().Should().ContainSingle()
            .Which.StartTimeUtc.Should().Be(clock.GetUtcNow().AddSeconds(90),
                "a JSON-declared trigger is anchored to its scheduler's clock, the same as an XML-declared one");
    }

    [Test]
    public void AddQuartz_TriggerFromJsonWithNoStartTime_StartsAtTheSchedulersNow()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "nowJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "nowTrigger" },
            { "Schedule:Triggers:0:JobName", "nowJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz(config, q => q.UseTimeProvider(clock));

        using var provider = services.BuildServiceProvider();

        provider.ScheduledTriggers().Should().ContainSingle()
            .Which.StartTimeUtc.Should().Be(clock.GetUtcNow(),
                "a trigger given no start time starts now, and now is what its scheduler's clock says");
    }

    [Test]
    public void AddQuartz_NamedScheduler_TriggerFromJson_CarriesThatSchedulersClock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var config = BuildConfig(new Dictionary<string, string>
        {
            { "Schedule:Jobs:0:Name", "reportingJob" },
            { "Schedule:Jobs:0:JobType", "Quartz.Jobs.NativeJob, Quartz.Jobs" },
            { "Schedule:Jobs:0:Durable", "true" },
            { "Schedule:Triggers:0:Name", "reportingTrigger" },
            { "Schedule:Triggers:0:JobName", "reportingJob" },
            { "Schedule:Triggers:0:Cron:Expression", "0 0 * * * ?" },
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuartz("reporting", config, q => q.UseTimeProvider(clock));

        using var provider = services.BuildServiceProvider();

        provider.ScheduledTriggers("reporting").Should().ContainSingle()
            .Which.Should().BeAssignableTo<TriggerBase>()
            .Which.TimeProvider.Should().BeSameAs(clock,
                "the trigger keeps its scheduler's clock for its own misfire and retry arithmetic, "
                + "not just for the start time it was built with");
    }

    private static IConfiguration BuildConfig(Dictionary<string, string> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    /// <summary>
    /// A type loader that maps the alias "MyApp.AliasedJob" to NativeJob,
    /// proving the custom loader was used instead of the default.
    /// </summary>
    private sealed class AliasTypeLoader : Quartz.Extensibility.ITypeLoader
    {
        private readonly Quartz.Impl.SimpleTypeLoader inner = new();

        public Type LoadType(string name)
        {
            if (name == "MyApp.AliasedJob")
            {
                return inner.LoadType("Quartz.Jobs.NativeJob, Quartz.Jobs");
            }
            return inner.LoadType(name);
        }
    }
}
