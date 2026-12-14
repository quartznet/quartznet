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

using System.Collections.Specialized;
using System.Reflection;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Configuration;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.Calendar;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Configuration;

/// <summary>
/// <see cref="SchedulingOptions.ExistingTriggers" /> and
/// <see cref="ITriggerConfigurator{TJob}.WithExistingTriggerHandling" />: a declared trigger the store already holds
/// is left as stored, so an operator's change to it survives a start, while a declared job's detail is still
/// replaced (#4580).
/// </summary>
/// <remarks>
/// The shape of <see cref="TriggerRunStateAcrossARestartTest" />: each start is a container of its own over the same
/// store, the in-memory one handed to each in turn or one SQLite file, and the scheduler is created and never
/// started, which is when the declarations are applied. What an operator does between two starts is done through
/// the first start's scheduler.
/// </remarks>
[NonParallelizable]
public sealed class ExistingTriggerHandlingTest
{
    public enum StoreKind
    {
        InMemory,
        Sqlite,
    }

    /// <summary>Log event <c>XmlSchedulingLog.KeptTriggerFiresAnotherJob</c>.</summary>
    private const int KeptTriggerFiresAnotherJob = 5039;

    /// <summary>Log event <c>XmlSchedulingLog.NotOverwritingExistingTrigger</c>, one for each trigger a start keeps.</summary>
    private const int NotOverwritingExistingTrigger = 5028;

    /// <summary>Log event <c>ClusterLog.WaitingForRecentCheckIns</c>.</summary>
    private const int WaitingForRecentCheckIns = 3526;

    private const string DeclaredCron = "0 0 6 * * ?";
    private const string EditedCron = "0 30 7 * * ?";

    private static readonly JobKey jobKey = new("report", "existing-triggers");
    private static readonly TriggerKey triggerKey = new("report-daily", "existing-triggers");
    private static readonly TriggerKey secondKey = new("report-weekly", "existing-triggers");

    private RAMJobStore? memoryStore;
    private SqliteTestDatabase? database;
    private RecordingLoggerProvider logs = null!;

    [SetUp]
    public void SetUp()
    {
        logs = new RecordingLoggerProvider();
    }

    [TearDown]
    public void TearDown()
    {
        logs.Dispose();
        database?.Dispose();
        database = null;
        memoryStore = null;
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AnEditToAKeptTriggerSurvivesAStartAndTheChangedJobDetailIsApplied(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, q =>
                     {
                         q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).WithDescription("v1").StoreDurably()
                             .UsingJobData("region", "eu").UsingJobData("batch", "100"));
                         q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
                     }, keep: true))
        {
            await EditSchedule(first, triggerKey, EditedCron);

            // What a [PersistJobDataAfterExecution] job writes back into its stored map between two starts.
            IScheduler running = await SchedulerOf(first);
            IJobDetail stored = (await running.GetJobDetail(jobKey))!;
            await running.AddJob(stored.GetJobBuilder().UsingJobData("lastRun", "2031-06-17").Build(), new AddJobOptions { Replace = true });
        }

        await using ServiceProvider restarted = await Start(kind, q =>
        {
            // The code changed: another type, one that disallows concurrency, no longer durable, a success window,
            // and other data.
            q.AddJob<NonConcurrentJob>(j => j.WithIdentity(jobKey).WithDescription("v2").RequireSuccessWithin(TimeSpan.FromHours(2))
                .UsingJobData("region", "us"));
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
        }, keep: true);
        IScheduler scheduler = await SchedulerOf(restarted);

        (await CronOf(scheduler, triggerKey)).Should().Be(EditedCron,
            "the stored trigger is the operator's after its first start, and Keep leaves it as stored");

        IJobDetail job = (await scheduler.GetJobDetail(jobKey))!;
        job.Description.Should().Be("v2", "a declared job's detail is code, and is replaced at every start");
        job.ConcurrentExecutionDisallowed.Should().BeTrue("the job's new type says [DisallowConcurrentExecution]");
        job.Durable.Should().BeFalse("the declaration made it non-durable, and its kept trigger still fires it");
        job.GetSuccessRequirement().Should().NotBeNull("a success window added in code reaches the stored job");

        // A declared job's data is code too: the stored map is replaced by the declared one, not merged with it.
        job.JobDataMap.GetString("region").Should().Be("us", "the declared value replaces the stored one");
        job.JobDataMap.ContainsKey("batch").Should().BeFalse("a key the declaration dropped is gone");
        job.JobDataMap.ContainsKey("lastRun").Should().BeFalse("what the job wrote into its stored map is not kept");
    }

    /// <summary>
    /// Today's default, unchanged: the start stores the declaration over the stored trigger.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task WithoutKeepTheStartPutsTheDeclaredScheduleBack(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, DeclareOne()))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind, DeclareOne());

        (await CronOf(await SchedulerOf(restarted), triggerKey)).Should().Be(DeclaredCron,
            "OverwriteExistingData, the default, stores every declared trigger over the stored one at every start");
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AKeptTriggerIsLeftEntirelyAlone(StoreKind kind)
    {
        DateTimeOffset? nextFireTime;
        DateTimeOffset startTime;
        await using (ServiceProvider first = await Start(kind, DeclareOne(), keep: true))
        {
            IScheduler scheduler = await SchedulerOf(first);
            await scheduler.AddCalendar("holidays", new HolidayCalendar());

            ITrigger stored = (await scheduler.GetTrigger(triggerKey))!;
            ITrigger edited = stored.GetTriggerBuilder()
                .WithDescription("moved by ops")
                .WithPriority(9)
                .WithCalendarName("holidays")
                .UsingJobData("region", "eu")
                .Build();
            (await scheduler.RescheduleJob(triggerKey, edited)).Should().NotBeNull();
            (await scheduler.PauseTriggerWith(triggerKey, new PauseDetails { Reason = "quarter close", RequestedBy = "ops" })).Should().BeTrue();

            ITrigger afterEdit = (await scheduler.GetTrigger(triggerKey))!;
            nextFireTime = afterEdit.NextFireTimeUtc;
            startTime = afterEdit.StartTimeUtc;
        }

        await using ServiceProvider restarted = await Start(kind, DeclareOne(), keep: true);
        IScheduler again = await SchedulerOf(restarted);
        ITrigger kept = (await again.GetTrigger(triggerKey))!;

        kept.Description.Should().Be("moved by ops");
        kept.Priority.Should().Be(9);
        kept.CalendarName.Should().Be("holidays");
        kept.JobDataMap.GetString("region").Should().Be("eu");
        kept.StartTimeUtc.Should().Be(startTime, "the start did not store the trigger again");
        kept.NextFireTimeUtc.Should().Be(nextFireTime, "the start did not store the trigger again");
        (await again.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused);
        (await again.GetTriggerPause(triggerKey))!.Reason.Should().Be("quarter close");
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task ATriggerAddedToAnExistingJobsDeclarationsIsCreated(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, DeclareOne(), keep: true))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind, q =>
        {
            DeclareOne()(q);
            q.AddTrigger(t => t.WithIdentity(secondKey).ForJob(jobKey).WithCronSchedule("0 0 8 ? * MON"));
        }, keep: true);
        IScheduler scheduler = await SchedulerOf(restarted);

        (await CronOf(scheduler, secondKey)).Should().Be("0 0 8 ? * MON", "a declared trigger the store does not hold is created");
        (await CronOf(scheduler, triggerKey)).Should().Be(EditedCron);
    }

    /// <summary>
    /// A trigger an operator deleted is not one the store holds, so it is created again: Keep keeps what is stored.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task ATriggerAnOperatorDeletedIsCreatedAgain(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, DeclareOne(), keep: true))
        {
            (await (await SchedulerOf(first)).UnscheduleJob(triggerKey)).Should().BeTrue();
        }

        await using ServiceProvider restarted = await Start(kind, DeclareOne(), keep: true);

        (await CronOf(await SchedulerOf(restarted), triggerKey)).Should().Be(DeclaredCron);
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task OneTriggerCanBeKeptUnderTheDefault(StoreKind kind)
    {
        Action<IQuartzBuilder> declare = q =>
        {
            q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron)
                .WithExistingTriggerHandling(ExistingTriggerHandling.Keep));
            q.AddTrigger(t => t.WithIdentity(secondKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
        };

        await using (ServiceProvider first = await Start(kind, declare))
        {
            await EditSchedule(first, triggerKey, EditedCron);
            await EditSchedule(first, secondKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind, declare);
        IScheduler scheduler = await SchedulerOf(restarted);

        (await CronOf(scheduler, triggerKey)).Should().Be(EditedCron, "the trigger said Keep, which wins over the scheduler's answer");
        (await CronOf(scheduler, secondKey)).Should().Be(DeclaredCron, "a trigger that says nothing takes the scheduler's answer, Replace");
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task OneTriggerCanBeReplacedUnderKeep(StoreKind kind)
    {
        Action<IQuartzBuilder> declare = q =>
        {
            q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron)
                .WithExistingTriggerHandling(ExistingTriggerHandling.Replace));
            q.AddTrigger(t => t.WithIdentity(secondKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
        };

        await using (ServiceProvider first = await Start(kind, declare, keep: true))
        {
            await EditSchedule(first, triggerKey, EditedCron);
            await EditSchedule(first, secondKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind, declare, keep: true);
        IScheduler scheduler = await SchedulerOf(restarted);

        (await CronOf(scheduler, triggerKey)).Should().Be(DeclaredCron, "the trigger said Replace, which wins over the scheduler's Keep");
        (await CronOf(scheduler, secondKey)).Should().Be(EditedCron, "a trigger that says nothing takes the scheduler's answer, Keep");
    }

    /// <summary>
    /// Every registration a configurator reaches carries the trigger's own answer to the start.
    /// </summary>
    [TestCase("AddTrigger")]
    [TestCase("ScheduleJob")]
    [TestCase("ScheduleJob with a delegate")]
    [TestCase("AddConfiguredTrigger")]
    [TestCase("Quartz:Schedule")]
    public async Task EachWayOfDeclaringATriggerCanKeepIt(string registration)
    {
        Dictionary<string, string?>? section = null;
        Action<IQuartzBuilder> declare = q => { };
        switch (registration)
        {
            case "AddTrigger":
                declare = q =>
                {
                    q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
                    q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron)
                        .WithExistingTriggerHandling(ExistingTriggerHandling.Keep));
                };
                break;
            case "ScheduleJob":
                declare = q => q.ScheduleJob<NoOpJob>(
                    t => t.WithIdentity(triggerKey).WithCronSchedule(DeclaredCron).WithExistingTriggerHandling(ExistingTriggerHandling.Keep),
                    j => j.WithIdentity(jobKey));
                break;
            case "ScheduleJob with a delegate":
                declare = q => q.ScheduleJob(triggerKey.Name, (IJobExecutionContext _) => { },
                    t => t.WithIdentity(triggerKey).WithCronSchedule(DeclaredCron).WithExistingTriggerHandling(ExistingTriggerHandling.Keep));
                break;
            case "AddConfiguredTrigger":
                declare = q =>
                {
                    q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
                    q.AddConfiguredTrigger<IJob>("Jobs:Report:Cron", static (_, _) => null,
                        (_, configured, t) => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(configured ?? DeclaredCron)
                            .WithExistingTriggerHandling(ExistingTriggerHandling.Keep));
                };
                break;
            case "Quartz:Schedule":
                section = new Dictionary<string, string?>
                {
                    ["Quartz:Schedule:Jobs:0:Name"] = jobKey.Name,
                    ["Quartz:Schedule:Jobs:0:Group"] = jobKey.Group,
                    ["Quartz:Schedule:Jobs:0:JobType"] = typeof(NoOpJob).AssemblyQualifiedName,
                    ["Quartz:Schedule:Jobs:0:Durable"] = "true",
                    ["Quartz:Schedule:Triggers:0:Name"] = triggerKey.Name,
                    ["Quartz:Schedule:Triggers:0:Group"] = triggerKey.Group,
                    ["Quartz:Schedule:Triggers:0:JobName"] = jobKey.Name,
                    ["Quartz:Schedule:Triggers:0:JobGroup"] = jobKey.Group,
                    ["Quartz:Schedule:Triggers:0:Cron:Expression"] = DeclaredCron,
                    // Any case, as every other enum the section reads.
                    ["Quartz:Schedule:Triggers:0:ExistingTriggerHandling"] = "keep",
                };
                declare = q => q.AddJobType<NoOpJob>();
                break;
        }

        await using (ServiceProvider first = await Start(StoreKind.InMemory, declare, section: section))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(StoreKind.InMemory, declare, section: section);

        (await CronOf(await SchedulerOf(restarted), triggerKey)).Should().Be(EditedCron, $"{registration} said Keep for its trigger");
    }

    /// <summary>
    /// Kept means the job it fires too: a declaration that moved the trigger to another job does not reach it, and
    /// the start says so.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AKeptTriggerThatADeclarationGivesAnotherJobGoesOnFiringItsOwnAndIsReported(StoreKind kind)
    {
        JobKey otherJob = new("archive", jobKey.Group);
        Action<IQuartzBuilder> bothJobs = q =>
        {
            q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
            q.AddJob<NoOpJob>(j => j.WithIdentity(otherJob).StoreDurably());
        };

        await using (ServiceProvider first = await Start(kind, q =>
                     {
                         bothJobs(q);
                         q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
                     }, keep: true))
        {
        }

        await using ServiceProvider restarted = await Start(kind, q =>
        {
            bothJobs(q);
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(otherJob).WithCronSchedule(DeclaredCron));
        }, keep: true);

        (await (await SchedulerOf(restarted)).GetTrigger(triggerKey))!.JobKey.Should().Be(jobKey);

        LogEntry reported = logs.Entries.Should().ContainSingle(x => x.EventId.Id == KeptTriggerFiresAnotherJob).Which;
        reported.Level.Should().Be(LogLevel.Warning);
        reported.Message.Should().Contain(triggerKey.ToString()).And.Contain(otherJob.ToString()).And.Contain(jobKey.ToString());
    }

    /// <summary>
    /// Replaced, the trigger keeps its stored job too, as before 4.11: <c>RescheduleJob</c> keeps the job of the
    /// trigger it replaces, and the start warns with 5029. Only the schedule reaches the store.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task AReplacedTriggerThatADeclarationGivesAnotherJobAlsoKeepsItsStoredJob(StoreKind kind)
    {
        JobKey otherJob = new("archive", jobKey.Group);

        await using (ServiceProvider first = await Start(kind, q =>
                     {
                         q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
                         q.AddJob<NoOpJob>(j => j.WithIdentity(otherJob).StoreDurably());
                         q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
                     }))
        {
        }

        await using ServiceProvider restarted = await Start(kind, q =>
        {
            q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).StoreDurably());
            q.AddJob<NoOpJob>(j => j.WithIdentity(otherJob).StoreDurably());
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(otherJob).WithCronSchedule(EditedCron));
        });
        ITrigger replaced = (await (await SchedulerOf(restarted)).GetTrigger(triggerKey))!;

        ((ICronTrigger) replaced).CronExpressionString.Should().Be(EditedCron, "the declaration's schedule was stored over the trigger");
        replaced.JobKey.Should().Be(jobKey, "a replace keeps the job of the trigger it replaces");
        logs.Entries.Should().Contain(x => x.EventId.Id == 5029, "the start has always warned of a declared trigger that names another job");
        logs.Entries.Should().NotContain(x => x.EventId.Id == KeptTriggerFiresAnotherJob);
    }

    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task ReplaceBesideIgnoreDuplicatesReplacesTriggersAndPassesOverJobs(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, DeclareOne("v1")))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind, DeclareOne("v2"), scheduling: s =>
        {
            s.IgnoreDuplicates = true;
            s.ExistingTriggers = ExistingTriggerHandling.Replace;
        });
        IScheduler scheduler = await SchedulerOf(restarted);

        (await scheduler.GetJobDetail(jobKey))!.Description.Should().Be("v1", "IgnoreDuplicates still answers for jobs");
        (await CronOf(scheduler, triggerKey)).Should().Be(DeclaredCron, "Replace answers for triggers");
    }

    /// <summary>
    /// A durable job whose declaration no longer names a trigger of it is replaced, and the stored trigger, which no
    /// declaration names, is not touched and fires it.
    /// </summary>
    [TestCase(StoreKind.InMemory)]
    [TestCase(StoreKind.Sqlite)]
    public async Task ADurableJobWhoseDeclarationNamesNoTriggerIsReplacedAndTheStoredTriggerStays(StoreKind kind)
    {
        await using (ServiceProvider first = await Start(kind, q =>
                     {
                         q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).WithDescription("v1"));
                         q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
                     }, keep: true))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await using ServiceProvider restarted = await Start(kind,
            q => q.AddJob<NonConcurrentJob>(j => j.WithIdentity(jobKey).WithDescription("v2").StoreDurably()), keep: true);
        IScheduler scheduler = await SchedulerOf(restarted);

        (await scheduler.GetJobDetail(jobKey))!.Description.Should().Be("v2");
        (await CronOf(scheduler, triggerKey)).Should().Be(EditedCron);
        (await scheduler.GetTrigger(triggerKey))!.JobKey.Should().Be(jobKey);
    }

    /// <summary>
    /// A non-durable job declared with no trigger is refused, as before 4.11, whatever triggers the store holds for
    /// it: a job whose triggers are the operator's is declared durable, or an operator deleting the last of them
    /// would delete it too.
    /// </summary>
    [Test]
    public async Task ANonDurableJobDeclaredWithoutATriggerIsStillRefused()
    {
        await using (ServiceProvider first = await Start(StoreKind.Sqlite, DeclareOne(), keep: true))
        {
        }

        Func<Task> act = async () =>
        {
            await using ServiceProvider restarted = await Start(StoreKind.Sqlite, q => q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey)), keep: true);
        };

        await act.Should().ThrowAsync<SchedulerException>().WithMessage("*was added with no trigger, so it must be durable*");
    }

    /// <summary>
    /// A start cancelled while an unclustered store waits for a clustered node's recent check-in can run again in
    /// full (#4582), and the declarations are not applied again by it: they are applied once, as the scheduler is
    /// built. A kept trigger stays as stored, and the record still says the next start leaves it alone.
    /// </summary>
    [Test]
    public async Task ARetriedStartDoesNotApplyTheDeclarationsAgain()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2031, 6, 17, 10, 0, 0, TimeSpan.Zero));
        Action<IQuartzBuilder> declare = q =>
        {
            q.UseTimeProvider(clock);
            DeclareOne()(q);
        };

        await using (ServiceProvider first = await Start(StoreKind.Sqlite, declare, keep: true))
        {
            await EditSchedule(first, triggerKey, EditedCron);
        }

        await WriteCheckIn("node-b", clock.GetUtcNow().AddSeconds(-2));

        await using ServiceProvider restarted = await Start(StoreKind.Sqlite, declare, keep: true);
        IScheduler scheduler = await SchedulerOf(restarted);
        Kept().Should().Be(1, "the premise: building the scheduler applied the declarations, and kept the stored trigger");

        using CancellationTokenSource cancellation = new();
        Task start = scheduler.Start(cancellation.Token).AsTask();
        await Until(() => logs.Entries.Any(x => x.EventId.Id == WaitingForRecentCheckIns), start);
        await cancellation.CancelAsync();
        Func<Task> cancelled = () => start.WaitAsync(TimeSpan.FromSeconds(30));
        await cancelled.Should().ThrowAsync<OperationCanceledException>("the premise: the start was cancelled while it waited");

        await ExecuteSql("DELETE FROM QRTZ_SCHEDULER_STATE");
        await scheduler.Start();

        scheduler.Status.Should().Be(SchedulerStatus.Running);
        (await CronOf(scheduler, triggerKey)).Should().Be(EditedCron);
        Kept().Should().Be(1, "neither start applied the declarations again");
        (await StartupDeclarations.IsDeclaredAtStartup(scheduler, triggerKey)).Should().BeFalse(
            "the record kept across the cancelled start still says the next start leaves the trigger alone");

        await scheduler.Shutdown();

        int Kept() => logs.Entries.Count(x => x.EventId.Id == NotOverwritingExistingTrigger);
    }

    [Test]
    public void TheOptionBindsFromTheSchedulingSection()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Scheduling:ExistingTriggers"] = "keep",
        }).Build();

        ServiceCollection services = new();
        services.AddQuartz(configuration);

        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IOptions<QuartzOptions>>().Value.Scheduling.ExistingTriggers.Should().Be(ExistingTriggerHandling.Keep);
    }

    [Test]
    public void TheOptionBindsFromTheFlatKey()
    {
        ServiceCollection services = new();
        services.AddQuartz(new NameValueCollection { ["quartz.scheduler.existingTriggers"] = "Keep" });

        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IOptions<QuartzOptions>>().Value.Scheduling.ExistingTriggers.Should().Be(ExistingTriggerHandling.Keep);
    }

    [TestCase("Sometimes")]
    [TestCase("7")]
    public void TheSectionRefusesAValueThatIsNotAHandling(string value)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Scheduling:ExistingTriggers"] = value,
        }).Build();

        ServiceCollection services = new();
        services.AddQuartz(configuration);

        using ServiceProvider provider = services.BuildServiceProvider();
        Action act = () => _ = provider.GetRequiredService<IOptions<QuartzOptions>>().Value;

        act.Should().Throw<SchedulerConfigException>().WithMessage($"*'{value}'*Quartz:Scheduling:ExistingTriggers*Default, Replace, Keep*");
    }

    [Test]
    public void TheFlatKeyRefusesAValueThatIsNotAHandling()
    {
        ServiceCollection services = new();
        services.AddQuartz(new NameValueCollection { ["quartz.scheduler.existingTriggers"] = "7" });

        using ServiceProvider provider = services.BuildServiceProvider();
        Action act = () => _ = provider.GetRequiredService<IOptions<QuartzOptions>>().Value;

        act.Should().Throw<SchedulerConfigException>().WithMessage("*'7'*quartz.scheduler.existingTriggers*Default, Replace, Keep*");
    }

    [Test]
    public void AnUndefinedValueIsRefusedAtStartUp()
    {
        SchedulingOptions options = new() { ExistingTriggers = (ExistingTriggerHandling) 7 };

        ValidateOptionsResult result = new SchedulingOptionsValidator().Validate(name: null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle()
            .Which.Should().StartWith("SchedulingOptions.ExistingTriggers (Quartz:Scheduling:ExistingTriggers) is 7");
    }

    [TestCase(ExistingTriggerHandling.Replace, true)]
    [TestCase(ExistingTriggerHandling.Keep, false)]
    [TestCase(ExistingTriggerHandling.Keep, true)]
    public void NoHandlingContradictsTheDuplicateDirectives(ExistingTriggerHandling handling, bool ignoreDuplicates)
    {
        SchedulingOptions options = new() { ExistingTriggers = handling, IgnoreDuplicates = ignoreDuplicates };

        new SchedulingOptionsValidator().Validate(name: null, options).Succeeded.Should().BeTrue(
            "the handling answers for triggers only, so no combination with the job directives asks for opposite things");
    }

    [Test]
    public void AScheduleSectionTriggerWhoseHandlingCannotBeReadIsRefused()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Triggers:0:Name"] = "t",
            ["Triggers:0:JobName"] = "j",
            ["Triggers:0:Cron:Expression"] = DeclaredCron,
            ["Triggers:0:ExistingTriggerHandling"] = "Sometimes",
        }).Build();

        Action act = () => JsonSchedulingHelper.ReadTriggers(configuration.GetSection("Triggers"), TimeProvider.System, []);

        act.Should().Throw<SchedulerConfigException>().WithMessage("*'Sometimes'*JSON trigger 't'*");
    }

    [Test]
    public void TheConfiguratorRefusesAnUndefinedValue()
    {
        ITriggerConfigurator<IJob> configurator = TriggerBuilder.Create();

        Action act = () => configurator.WithExistingTriggerHandling((ExistingTriggerHandling) 7);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("handling");
    }

    [Test]
    public void TheBuilderHasNoPublicMemberOfThatName()
    {
        typeof(TriggerBuilder<IJob>).GetMethod(nameof(ITriggerConfigurator<IJob>.WithExistingTriggerHandling), BindingFlags.Public | BindingFlags.Instance)
            .Should().BeNull("a builder handed to IScheduler is no declaration, so the member is the configurator's only");
    }

    [Test]
    public void AConfiguratorOfAnApplicationsOwnSaysItCannotCarryTheHandling()
    {
        ITriggerConfigurator<IJob> configurator = A.Fake<ITriggerConfigurator<IJob>>();
        A.CallTo(() => configurator.WithExistingTriggerHandling(A<ExistingTriggerHandling>._)).CallsBaseMethod();

        Action act = () => configurator.WithExistingTriggerHandling(ExistingTriggerHandling.Keep);

        act.Should().Throw<NotSupportedException>().WithMessage("*WithExistingTriggerHandling was added in Quartz.NET 4.11*");
    }

    private static Action<IQuartzBuilder> DeclareOne(string description = "declared")
    {
        return q =>
        {
            q.AddJob<NoOpJob>(j => j.WithIdentity(jobKey).WithDescription(description).StoreDurably());
            q.AddTrigger(t => t.WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule(DeclaredCron));
        };
    }

    /// <summary>
    /// What the dashboard's schedule editor does: the trigger as stored, with another schedule.
    /// </summary>
    private static async Task EditSchedule(ServiceProvider provider, TriggerKey key, string cron)
    {
        IScheduler scheduler = await SchedulerOf(provider);
        ITrigger stored = (await scheduler.GetTrigger(key))!;
        (await scheduler.RescheduleJobWith(key, stored.GetTriggerBuilder().WithCronSchedule(cron).Build(), RescheduleJobOptions.KeepingPause))
            .Should().NotBeNull();
        (await CronOf(scheduler, key)).Should().Be(cron, "the premise: the operator's edit is stored");
    }

    /// <summary>
    /// A clustered node's check-in under this test's scheduler name, as <c>UnclusteredSchedulerStartSqliteTest</c>
    /// writes one.
    /// </summary>
    private Task WriteCheckIn(string instanceId, DateTimeOffset checkedIn)
    {
        return ExecuteSql(
            "INSERT INTO QRTZ_SCHEDULER_STATE (SCHED_NAME, INSTANCE_NAME, LAST_CHECKIN_TIME, CHECKIN_INTERVAL, QUARTZ_VERSION) "
            + "VALUES (@scheduler, @node, @checkedIn, 7500, '4.11')",
            ("@scheduler", "existing-triggers"),
            ("@node", instanceId),
            ("@checkedIn", checkedIn.UtcTicks));
    }

    private async Task ExecuteSql(string sql, params (string Name, object Value)[] parameters)
    {
        await using SqliteConnection connection = new(database!.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task Until(Func<bool> condition, Task start)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            start.IsCompleted.Should().BeFalse("the start should be waiting, not finished");
            DateTime.UtcNow.Should().BeBefore(giveUp);
            await Task.Delay(10);
        }
    }

    private static async Task<string> CronOf(IScheduler scheduler, TriggerKey key)
    {
        ITrigger? trigger = await scheduler.GetTrigger(key);
        trigger.Should().NotBeNull($"trigger {key} is stored");
        return ((ICronTrigger) trigger!).CronExpressionString!;
    }

    private async Task<ServiceProvider> Start(
        StoreKind kind,
        Action<IQuartzBuilder> declare,
        bool keep = false,
        Action<SchedulingOptions>? scheduling = null,
        Dictionary<string, string?>? section = null)
    {
        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(logs));

        void Configure(IQuartzBuilder q)
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "existing-triggers";
                options.InstanceId = "one";
            });
            UseStore(q, kind);
            declare(q);
        }

        if (section is null)
        {
            services.AddQuartz(Configure);
        }
        else
        {
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(section).Build();
            services.AddSingleton(configuration);
            services.AddQuartz(configuration.GetSection("Quartz"), Configure);
        }

        services.Configure<QuartzOptions>(options =>
        {
            if (keep)
            {
                options.Scheduling.ExistingTriggers = ExistingTriggerHandling.Keep;
            }

            scheduling?.Invoke(options.Scheduling);
        });

        ServiceProvider provider = services.BuildServiceProvider();
        try
        {
            // Created and never started: creating it applies the declarations.
            await SchedulerOf(provider);
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }

        return provider;
    }

    private void UseStore(IQuartzBuilder q, StoreKind kind)
    {
        if (kind == StoreKind.InMemory)
        {
            memoryStore ??= new RAMJobStore(NullLoggerFactory.Instance, A.Fake<ISchedulerSignaler>(), TimeProvider.System);
            q.UseJobStore(memoryStore);
            return;
        }

        database ??= new SqliteTestDatabase("existing-triggers");
        string connectionString = database.ConnectionString;
        q.UsePersistentStore(store =>
        {
            store.UseSqlite(SqliteFactory.Instance, connectionString);
            store.ProvisionSchema();
        });
    }

    private static ValueTask<IScheduler> SchedulerOf(ServiceProvider provider)
    {
        return provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    [DisallowConcurrentExecution]
    public sealed class NonConcurrentJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
