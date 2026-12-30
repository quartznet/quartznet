using System.Collections.Specialized;
using System.Security.Claims;

using FakeItEasy;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.Calendar;
using Quartz.Impl.Triggers;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

public class InProcessQuartzApiClientTest
{
    [Test]
    public async Task RescheduleJobStoresTheTriggerItWasGiven()
    {
        // #3094 was this client failing to parse a trigger out of JSON. In-process there is no JSON:
        // the request carries the trigger, and the client hands it to the scheduler as it stands.
        IScheduler scheduler = await CreateScheduler("RescheduleJobTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>()
                .WithIdentity(jobKey)
                .StoreDurably()
                .Build();
            TriggerKey triggerKey = new("trigger1", "group1");
            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .WithCronSchedule("0 0 1 * * ?")
                .Build();
            await scheduler.ScheduleJob(job, trigger);

            InProcessQuartzApiClient client = CreateClient(scheduler);

            ITrigger replacement = TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .WithDescription("updated by dashboard")
                .WithExecutionGroup("imports")
                .WithCronSchedule("0 0 2 * * ?")
                .Build();

            await client.RescheduleJob(scheduler.SchedulerName, new TriggerKeyDto(triggerKey.Group, triggerKey.Name), new RescheduleRequest(replacement));

            ITrigger? updated = await scheduler.GetTrigger(triggerKey);
            CronTriggerImpl cronTrigger = updated.Should().BeOfType<CronTriggerImpl>().Subject;
            cronTrigger.CronExpressionString.Should().Be("0 0 2 * * ?");
            cronTrigger.JobKey.Should().Be(jobKey);
            cronTrigger.Description.Should().Be("updated by dashboard");
            cronTrigger.ExecutionGroup.Should().Be("imports");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The client says a scheduler's history is in this process's memory when it reads it from the in-memory store,
    /// and claims nothing over a store an application registered, which may be a database (#4506).
    /// </summary>
    [Test]
    public async Task TheClientSaysWhenASchedulersHistoryIsInThisProcesssMemory()
    {
        IScheduler scheduler = await CreateScheduler("HistoryScopeTest");
        try
        {
            SchedulerRepository repository = new();
            repository.Bind(scheduler);
            IOptions<QuartzDashboardOptions> options = Options.Create(new QuartzDashboardOptions());
            InProcessQuartzApiClient inMemory = new(
                repository,
                new StubSchedulerRegistry(repository, []),
                options,
                new InMemoryExecutionHistoryStore(Options.Create(new ExecutionHistoryOptions())),
                NoKeyedServices.Instance,
                new SchedulerAuthorization(options, new TestSchedulerAuthorizationService(), new TestAuthenticationStateProvider()),
                new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));

            inMemory.IsHistoryInProcessMemory(scheduler.SchedulerName).Should().BeTrue();
            CreateClient(scheduler).IsHistoryInProcessMemory(scheduler.SchedulerName).Should().BeFalse(
                "the history is an application's own IDashboardHistoryStore, which the dashboard cannot see into");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task APauseWithAReasonReachesTheSchedulerAndItsRecordComesBackOnEveryRead()
    {
        IScheduler scheduler = await CreateScheduler("PauseReasonTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
            TriggerKey triggerKey = new("cron", "group1");
            await scheduler.ScheduleJob(job, TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;
            PauseDetails details = new() { Reason = "vendor outage", RequestedBy = "alice" };

            (await client.PauseTriggerWith(name, new TriggerKeyDto("group1", "cron"), details)).Should().BeTrue();

            (await client.GetTriggerPause(name, new TriggerKeyDto("group1", "cron")))!.Reason.Should().Be("vendor outage");
            (await client.QueryTriggers(name, new DashboardTriggerQuery())).Items.Single().Pause!.RequestedBy.Should().Be("alice",
                "the listing carries each trigger's own record, so the page shows it without a read per row");
            (await client.GetTriggersOfJob(name, new JobKeyDto("group1", "job1"))).Single().Pause!.Reason.Should().Be("vendor outage",
                "a job's page lists its triggers with their records too");

            await scheduler.ResumeAll();
            (await client.PauseJobWith(name, new JobKeyDto("group1", "job1"), details)).Should().BeTrue();
            (await scheduler.GetTriggerPause(triggerKey))!.Reason.Should().Be("vendor outage");

            await scheduler.ResumeAll();
            await client.PauseAllWith(name, details);
            (await scheduler.GetTriggerGroupPause("group1"))!.RequestedBy.Should().Be("alice");

            await scheduler.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupEquals("group1"), details);
            (await client.GetJobGroupPause(name, "group1"))!.Reason.Should().Be("vendor outage");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task APauseThatSaysNothingIsTheSchedulersReasonlessPause()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        A.CallTo(() => scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => scheduler.PauseJob(A<JobKey>._, A<CancellationToken>._)).Returns(true);
        InProcessQuartzApiClient client = CreateClient(scheduler);

        // No reason typed and nobody signed in: the dashboard's pause is the one it made before 4.3.
        (await client.PauseTriggerWith("acme", new TriggerKeyDto("g", "t"), new PauseDetails())).Should().BeTrue();
        (await client.PauseJobWith("acme", new JobKeyDto("g", "j"), null)).Should().BeTrue();
        await client.PauseAllWith("acme", new PauseDetails { Reason = "  " });

        A.CallTo(() => scheduler.PauseTrigger(new TriggerKey("t", "g"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseJob(new JobKey("j", "g"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseAll(A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseJobWith(A<JobKey>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseAllWith(A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// The firing listing's job filter reaches the scheduler as its own (#4411), which an HTTP target and an
    /// agent send as <c>jobName</c> and <c>jobGroup</c>: Trigger Detail's diagnosis names the firing that
    /// holds a blocked trigger's job with it.
    /// </summary>
    [Test]
    public async Task TheFiringListingsJobFilterIsTheSchedulers()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        FireInstanceQuery? asked = null;
        A.CallTo(() => scheduler.QueryFireInstances(A<FireInstanceQuery>._, A<CancellationToken>._))
            .Invokes((FireInstanceQuery query, CancellationToken _) => asked = query)
            .Returns(new PagedResult<FireInstance>([], HasMore: false, TotalCount: 0));
        InProcessQuartzApiClient client = CreateClient(scheduler);

        await client.QueryFireInstances("acme", new DashboardFireInstanceQuery { Job = new JobKeyDto("billing", "invoice"), State = null });
        asked!.Job.Should().Be(new JobKey("invoice", "billing"));
        asked.State.Should().BeNull();

        await client.QueryFireInstances("acme", new DashboardFireInstanceQuery());
        asked!.Job.Should().BeNull("no job named lists every job's firings");
    }

    [Test]
    public async Task ADataSourceOfAnEarlier4xPausesWithoutTheDetailsAndReportsNoRecord()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(client).Where(call => call.Method.Name.EndsWith("With", StringComparison.Ordinal) || call.Method.Name.EndsWith("Pause", StringComparison.Ordinal))
            .CallsBaseMethod();
        A.CallTo(() => client.PauseTrigger("acme", A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => client.PauseJob("acme", A<JobKeyDto>._, A<CancellationToken>._)).Returns(true);
        PauseDetails details = new() { Reason = "ignored" };

        (await client.PauseTriggerWith("acme", new TriggerKeyDto("g", "t"), details)).Should().BeTrue(
            "the default is the reasonless pause an implementation of its own already has");
        (await client.PauseJobWith("acme", new JobKeyDto("g", "j"), details)).Should().BeTrue();
        await client.PauseAllWith("acme", details);

        A.CallTo(() => client.PauseAll("acme", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        (await client.GetTriggerPause("acme", new TriggerKeyDto("g", "t"))).Should().BeNull("the datum is reported as unavailable");
        (await client.GetJobGroupPause("acme", "g")).Should().BeNull();
    }

    /// <summary>
    /// A client of an application's own, written before 4.9, cannot say whether a trigger is declared, and the
    /// editors then warn of nothing (#4412).
    /// </summary>
    [Test]
    public async Task ADataSourceOfAnEarlier4xCannotSayWhetherATriggerIsDeclared()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(client).Where(call => call.Method.Name == nameof(IQuartzApiClient.IsTriggerDeclaredAtStartup)).CallsBaseMethod();

        (await client.IsTriggerDeclaredAtStartup("acme", new TriggerKeyDto("g", "t"))).Should().BeNull("the datum is reported as unavailable");
    }

    [Test]
    public async Task ASetPausedWithAReasonIsOneSchedulerCallAndItsRecordComesBack()
    {
        IScheduler scheduler = await CreateScheduler("KeySetPauseReasonTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
            await scheduler.ScheduleJob(job, TriggerBuilder.Create().WithIdentity("first", "group1").ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("second", "group1").ForJob(jobKey).WithCronSchedule("0 0 2 * * ?").Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;
            PauseDetails details = new() { Reason = "vendor outage", RequestedBy = "alice" };
            TriggerKeyDto first = new("group1", "first");
            TriggerKeyDto second = new("group1", "second");

            (await client.PauseTriggersWith(name, [second, new TriggerKeyDto("group1", "gone"), first], details)).Should().Equal([second, first],
                "a key that names nothing is left out, and the rest keep the order they were given in");
            (await client.GetTriggerPause(name, first))!.Reason.Should().Be("vendor outage");
            (await client.GetTriggerPause(name, second))!.RequestedBy.Should().Be("alice");

            await scheduler.ResumeAll();
            (await client.PauseJobsWith(name, [new JobKeyDto("group1", "job1"), new JobKeyDto("group1", "gone")], details))
                .Should().Equal([new JobKeyDto("group1", "job1")]);
            (await client.GetTriggerPause(name, second))!.Reason.Should().Be("vendor outage");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task ASetPauseThatSaysNothingIsTheSchedulersReasonlessSetPause()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        A.CallTo(() => scheduler.PauseTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._)).Returns(new List<TriggerKey> { new("t", "g") });
        A.CallTo(() => scheduler.PauseJobs(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._)).Returns(new List<JobKey> { new("j", "g") });
        InProcessQuartzApiClient client = CreateClient(scheduler);

        (await client.PauseTriggersWith("acme", [new TriggerKeyDto("g", "t")], new PauseDetails())).Should().Equal([new TriggerKeyDto("g", "t")]);
        (await client.PauseJobsWith("acme", [new JobKeyDto("g", "j")], null)).Should().Equal([new JobKeyDto("g", "j")]);

        A.CallTo(() => scheduler.PauseTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseJobs(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseTriggersWith(A<IReadOnlyCollection<TriggerKey>>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseJobsWith(A<IReadOnlyCollection<JobKey>>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// A data source written against 4.3 has <see cref="IQuartzApiClient.PauseTriggerWith" /> and
    /// <see cref="IQuartzApiClient.PauseJobWith" /> of its own; the key-set defaults walk the set through them,
    /// so the reason still reaches it.
    /// </summary>
    [Test]
    public async Task ADataSourceOf43KeepsTheReasonThroughTheKeySetDefaults()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(() => client.PauseTriggersWith(A<string>._, A<IReadOnlyCollection<TriggerKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._)).CallsBaseMethod();
        A.CallTo(() => client.PauseJobsWith(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._)).CallsBaseMethod();
        A.CallTo(() => client.PauseTriggerWith("acme", new TriggerKeyDto("g", "t"), A<PauseDetails>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => client.PauseJobWith("acme", new JobKeyDto("g", "j"), A<PauseDetails>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => client.PauseJob("acme", new JobKeyDto("g", "j"), A<CancellationToken>._)).Returns(true);
        A.CallTo(() => client.PauseTriggers("acme", A<IReadOnlyCollection<TriggerKeyDto>>._, A<CancellationToken>._))
            .Returns(new List<TriggerKeyDto> { new("g", "t") });
        PauseDetails details = new() { Reason = "kept" };

        (await client.PauseTriggersWith("acme", [new TriggerKeyDto("g", "t"), new TriggerKeyDto("g", "gone")], details))
            .Should().Equal([new TriggerKeyDto("g", "t")]);
        (await client.PauseJobsWith("acme", [new JobKeyDto("g", "j")], details)).Should().Equal([new JobKeyDto("g", "j")]);

        A.CallTo(() => client.PauseTriggerWith("acme", A<TriggerKeyDto>._, details, A<CancellationToken>._)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.PauseJobWith("acme", A<JobKeyDto>._, details, A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        (await client.PauseTriggersWith("acme", [new TriggerKeyDto("g", "t")], null)).Should().Equal([new TriggerKeyDto("g", "t")],
            "details that say nothing are the key-set pause the data source already has");
        (await client.PauseJobsWith("acme", [new JobKeyDto("g", "j")], new PauseDetails())).Should().Equal([new JobKeyDto("g", "j")]);
        A.CallTo(() => client.PauseTriggers("acme", A<IReadOnlyCollection<TriggerKeyDto>>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => client.PauseJob("acme", new JobKeyDto("g", "j"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// <em>Pause group</em> pauses the group, so a job added to it afterwards is held; <em>Resume group</em>
    /// lifts a group pause however it was made (#4319).
    /// </summary>
    [Test]
    public async Task AJobGroupPausedThroughTheClientHoldsAJobAddedLaterAndResumingItLiftsAnyGroupPause()
    {
        IScheduler scheduler = await CreateScheduler("JobGroupPauseTest");
        try
        {
            await ScheduleNightly(scheduler, "before");
            IQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;

            await client.PauseJobGroupWith(name, "reports", new PauseDetails { Reason = "quarter close", RequestedBy = "alice" });

            await ScheduleNightly(scheduler, "after");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Paused,
                "the pause is the group's, and a job added to a paused group comes in paused");
            (await client.QueryJobGroups(name, new DashboardGroupQuery { Paused = true })).Items.Should().Equal(
                [new JobGroupDto("reports", Paused: true)], "the group header reads the group's own pause");
            (await client.GetJobGroupPause(name, "reports"))!.Reason.Should().Be("quarter close");

            await client.ResumeJobGroup(name, "reports");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Normal);
            (await client.QueryJobGroups(name, new DashboardGroupQuery { Paused = true })).Items.Should().BeEmpty();

            // A pause made through the scheduler's own API, which the page's per-job resume used to leave in place.
            await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("reports"));
            await client.ResumeJobGroup(name, "reports");

            (await client.QueryJobGroups(name, new DashboardGroupQuery { Paused = true })).Items.Should().BeEmpty(
                "Resume group resumes the group, not only the jobs in it");
            await ScheduleNightly(scheduler, "later");
            (await scheduler.GetTriggerState(new TriggerKey("later", "nightly"))).Should().Be(TriggerState.Normal,
                "a job added after the resume is not held by a pause nobody can see");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }

        static async Task ScheduleNightly(IScheduler scheduler, string name)
        {
            JobKey jobKey = new(name, "reports");
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).Build(),
                TriggerBuilder.Create().WithIdentity(name, "nightly").ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
        }
    }

    /// <summary>
    /// The trigger group's pair, which the Triggers page's group buttons call: a trigger stored into the group
    /// after the pause is held, and resuming lifts a pause made with the scheduler's own API.
    /// </summary>
    [Test]
    public async Task ATriggerGroupPausedThroughTheClientHoldsATriggerAddedLaterAndResumingItLiftsAnyGroupPause()
    {
        IScheduler scheduler = await CreateScheduler("TriggerGroupPauseTest");
        try
        {
            JobKey jobKey = new("job1", "reports");
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build());
            IQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;

            await client.PauseTriggerGroupWith(name, "nightly", new PauseDetails { Reason = "vendor outage" });

            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("after", "nightly").ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Paused,
                "the pause is the group's, and a trigger stored into a paused group comes in paused");
            (await client.QueryTriggerGroups(name, new DashboardGroupQuery { Paused = true })).Items.Should().Equal(
                [new TriggerGroupDto("nightly", Paused: true)]);

            await client.ResumeTriggerGroup(name, "nightly");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Normal);

            await scheduler.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("nightly"));
            await client.ResumeTriggerGroup(name, "nightly");

            (await client.QueryTriggerGroups(name, new DashboardGroupQuery { Paused = true })).Items.Should().BeEmpty(
                "Resume group resumes the group, not only the triggers in it");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A group pause that says nothing is the scheduler's reasonless group pause, as every other pause the
    /// client makes is, and every group member names the group exactly rather than every group containing it.
    /// </summary>
    [Test]
    public async Task AGroupPauseThatSaysNothingIsTheSchedulersReasonlessGroupPause()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        IQuartzApiClient client = CreateClient(scheduler);
        PauseDetails details = new() { Reason = "vendor outage" };

        await client.PauseJobGroupWith("acme", "reports", new PauseDetails());
        await client.PauseJobGroupWith("acme", "reports", details);
        await client.ResumeJobGroup("acme", "reports");
        await client.PauseTriggerGroupWith("acme", "nightly", null);
        await client.PauseTriggerGroupWith("acme", "nightly", details);
        await client.ResumeTriggerGroup("acme", "nightly");

        GroupMatcher<JobKey> reports = GroupMatcher<JobKey>.GroupEquals("reports");
        GroupMatcher<TriggerKey> nightly = GroupMatcher<TriggerKey>.GroupEquals("nightly");
        A.CallTo(() => scheduler.PauseJobGroups(reports, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseJobGroupsWith(reports, details, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.ResumeJobGroups(reports, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseTriggerGroups(nightly, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseTriggerGroupsWith(nightly, details, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.ResumeTriggerGroups(nightly, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseJobWith(A<JobKey>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails>._, A<CancellationToken>._)).MustNotHaveHappened();

        Func<Task> nullGroup = async () => await client.PauseJobGroupWith("acme", null!, details);
        await nullGroup.Should().ThrowAsync<ArgumentNullException>();
    }

    /// <summary>
    /// A data source written before 4.8 has no group members of its own. The defaults do what the pages did:
    /// read the group a page at a time and act on each member, through the members such a source has.
    /// </summary>
    [Test]
    public async Task ADataSourceOfAnEarlier4xActsOnAGroupAMemberAtATime()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(client).Where(call => GroupMembers.Contains(call.Method.Name)).CallsBaseMethod();
        List<JobKeyDto> jobs = [.. TestData.Dashboard.JobKeys("reports", PagedQuery.DefaultTake + 1), .. TestData.Dashboard.JobKeys("reports-archive", 2)];
        A.CallTo(() => client.QueryJobs("acme", A<DashboardJobQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardJobQuery query, CancellationToken _) =>
            {
                List<JobKeyDto> matched = jobs.Where(job => job.Group.Contains(query.GroupContains!, StringComparison.Ordinal)).ToList();
                return TestData.Dashboard.Page<JobKeyDto>(matched.Skip(query.Skip).Take(query.Take).ToList(), matched.Count);
            });
        List<TriggerHeaderDto> triggers = [.. TestData.Dashboard.TriggerHeaders("nightly", 2), .. TestData.Dashboard.TriggerHeaders("nightly-archive", 1)];
        A.CallTo(() => client.QueryTriggers("acme", A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<TriggerHeaderDto>(triggers, triggers.Count));
        PauseDetails details = new() { Reason = "kept" };

        await client.PauseJobGroupWith("acme", "reports", details);
        await client.ResumeJobGroup("acme", "reports");
        await client.PauseTriggerGroupWith("acme", "nightly", details);
        await client.ResumeTriggerGroup("acme", "nightly");

        // Every job of a group larger than one page, with the reason, and none of the group that merely contains its name.
        A.CallTo(() => client.PauseJobWith("acme", A<JobKeyDto>.That.Matches(key => key.Group == "reports"), details, A<CancellationToken>._))
            .MustHaveHappened(PagedQuery.DefaultTake + 1, Times.Exactly);
        A.CallTo(() => client.ResumeJob("acme", A<JobKeyDto>.That.Matches(key => key.Group == "reports"), A<CancellationToken>._))
            .MustHaveHappened(PagedQuery.DefaultTake + 1, Times.Exactly);
        A.CallTo(() => client.PauseTriggerWith("acme", A<TriggerKeyDto>.That.Matches(key => key.Group == "nightly"), details, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.ResumeTrigger("acme", A<TriggerKeyDto>.That.Matches(key => key.Group == "nightly"), A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.PauseJobWith("acme", A<JobKeyDto>.That.Matches(key => key.Group != "reports"), A<PauseDetails>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => client.PauseTriggerWith("acme", A<TriggerKeyDto>.That.Matches(key => key.Group != "nightly"), A<PauseDetails>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The members 4.8 added for the pages' group buttons, by name.
    /// </summary>
    private static readonly HashSet<string> GroupMembers = ["PauseJobGroupWith", "ResumeJobGroup", "PauseTriggerGroupWith", "ResumeTriggerGroup"];

    [Test]
    public async Task RescheduleFromTriggerDetailPayloadChangesNothingButTheSchedule()
    {
        // regression test for #3294 - the detail page rebuilt the trigger from its display strings,
        // so a trigger with no calendar came back with CALENDAR_NAME='', which every job store reads
        // as a calendar it then cannot find. The trigger silently never fired again. The node pin
        // was dropped outright, because the hand-written payload never listed it.
        IScheduler scheduler = await CreateScheduler("RescheduleRoundTripTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>()
                .WithIdentity(jobKey)
                .StoreDurably()
                .Build();
            TriggerKey triggerKey = new("trigger1", "group1");
            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .WithCronSchedule("0 0 1 * * ?")
                .WithPreferredNode(PreferredNode.For("node-a"))
                .Build();
            await scheduler.ScheduleJob(job, trigger);

            InProcessQuartzApiClient client = CreateClient(scheduler);

            // exactly what the schedule editor does: read the trigger, then edit its cron expression
            ITrigger detail = await client.GetTrigger(scheduler.SchedulerName, new TriggerKeyDto(triggerKey.Group, triggerKey.Name));
            ScheduleForm form = ScheduleForm.From(detail)!;
            form.CronExpression = "0 0 2 * * ?";
            ScheduleBuild build = form.Apply(detail, calendar: null, TimeProvider.System);
            build.Errors.Should().BeEmpty();

            await client.RescheduleJob(scheduler.SchedulerName, new TriggerKeyDto(triggerKey.Group, triggerKey.Name), new RescheduleRequest(build.Trigger!));

            ITrigger? updated = await scheduler.GetTrigger(triggerKey);
            CronTriggerImpl cronTrigger = updated.Should().BeOfType<CronTriggerImpl>().Subject;
            cronTrigger.CronExpressionString.Should().Be("0 0 2 * * ?");
            cronTrigger.JobKey.Should().Be(jobKey);
            cronTrigger.CalendarName.Should().BeNull(
                "the trigger never had a calendar, and an empty name would name one that cannot be found");
            cronTrigger.Description.Should().BeNull();
            cronTrigger.PreferredNode.Node.Should().Be("node-a", "editing a schedule must not unpin the trigger");
            cronTrigger.NextFireTimeUtc.Should().NotBeNull("a rescheduled trigger has to keep firing");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task AddCalendarStoresTheCalendarItWasGiven()
    {
        IScheduler scheduler = await CreateScheduler("AddCalendarTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            // the calendar Calendars.razor builds
            CronCalendar calendar = new(baseCalendar: null, "0 0 3 * * ?", TimeZoneInfo.Utc)
            {
                Description = "maintenance window"
            };
            AddCalendarRequest request = new("maintenance", calendar, Replace: false, UpdateTriggers: false);

            await client.AddCalendar(scheduler.SchedulerName, request);

            ICalendar? stored = await scheduler.GetCalendar("maintenance");
            CronCalendar cronCalendar = stored.Should().BeOfType<CronCalendar>().Subject;
            cronCalendar.CronExpression.CronExpressionString.Should().Be("0 0 3 * * ?");
            cronCalendar.Description.Should().Be("maintenance window");

            // and the detail page reads the calendar itself back, not a rendering of one
            ICalendar readBack = await client.GetCalendar(scheduler.SchedulerName, "maintenance");
            readBack.Should().BeOfType<CronCalendar>()
                .Which.CronExpression.CronExpressionString.Should().Be("0 0 3 * * ?");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobReturnsTheJobDataMapWithItsValuesAsTheyWereStored()
    {
        // #3130 was the detail page casting a JsonElement to JobDataMap and always getting null. The
        // map is a JobDataMap on the way out now, so an int is an int and a bool is a bool - reading
        // it back out of JSON turned every value into whatever the reader guessed.
        IScheduler scheduler = await CreateScheduler("GetJobDataMapTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>()
                .WithIdentity(jobKey)
                .UsingJobData("Name", "abc")
                .UsingJobData("Count", 5)
                .UsingJobData("Enabled", true)
                .StoreDurably()
                .Build();
            await scheduler.AddJob(job, new AddJobOptions { Replace = true });

            InProcessQuartzApiClient client = CreateClient(scheduler);
            JobDetailDto dto = await client.GetJobDetail(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name));

            dto.JobDataMap["Name"].Should().Be("abc");
            dto.JobDataMap["Count"].Should().Be(5);
            dto.JobDataMap["Enabled"].Should().Be(true);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetTriggerReturnsTheTriggerItself()
    {
        // #3130 was the detail page missing type, schedule and job data because the trigger had been
        // reflected into JSON. There is no JSON in the way now: the page gets the trigger, and reads
        // the schedule off the interface its kind implements.
        IScheduler scheduler = await CreateScheduler("GetSimpleTriggerTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
            TriggerKey triggerKey = new("trigger1", "group1");
            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .UsingJobData("Color", "red")
                .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(30)).WithRepeatCount(3))
                .Build();
            await scheduler.ScheduleJob(job, trigger);

            InProcessQuartzApiClient client = CreateClient(scheduler);
            ITrigger detail = await client.GetTrigger(scheduler.SchedulerName, new TriggerKeyDto(triggerKey.Group, triggerKey.Name));

            ISimpleTrigger simple = detail.Should().BeAssignableTo<ISimpleTrigger>().Subject;
            simple.RepeatInterval.Should().Be(TimeSpan.FromSeconds(30));
            simple.RepeatCount.Should().Be(3);
            detail.JobDataMap["Color"].Should().Be("red");
            TriggerDisplay.TypeName(detail).Should().Be("Simple");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Both listings carry what a waiting trigger is waiting for: the paged one out of the store's
    /// header, and the per-job one out of the trigger it already loaded.
    /// </summary>
    [Test]
    public async Task BothTriggerListingsCarryTheContinuation()
    {
        IScheduler scheduler = await CreateScheduler("ContinuationListingTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            TriggerKey parentKey = new("import", "group1");
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(),
                TriggerBuilder.Create().WithIdentity(parentKey).ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.ScheduleJob(
                TriggerBuilder.Create().WithIdentity("reconcile", "group1").ForJob(jobKey)
                    .StartAfter(parentKey, ContinuationCondition.OnAnyOutcome)
                    .WithCronSchedule("0 0 2 * * ?")
                    .Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);

            PagedResult<TriggerHeaderDto> page = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery());
            TriggerHeaderDto waiting = page.Items.Single(x => x.Name == "reconcile");
            waiting.State.Should().Be(TriggerState.Awaiting);
            waiting.ContinuesAfter.Should().Be(new TriggerKeyDto("group1", "import"),
                "the store's header says what the trigger waits for, so the listing does not have to "
                + "load a trigger per row to find out");
            waiting.ContinuationCondition.Should().Be(ContinuationCondition.OnAnyOutcome);
            page.Items.Single(x => x.Name == "import").ContinuesAfter.Should().BeNull(
                "an ordinary trigger waits for nothing");

            List<TriggerHeaderDto> ofJob = await client.GetTriggersOfJob(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name));
            ofJob.Single(x => x.Name == "reconcile").ContinuesAfter.Should().Be(new TriggerKeyDto("group1", "import"),
                "this listing loads the triggers themselves, and the two listings may not disagree");
            ofJob.Single(x => x.Name == "import").ContinuationCondition.Should().BeNull();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobTriggersPopulatesTypeDescriptionAndExpression()
    {
        // regression test for #3130 - the associated triggers table now shows each trigger's type
        // and its schedule, so SimpleSchedule triggers are no longer indistinguishable. From 4.8 (#4243)
        // the schedule is in words, and the expression it is written in rides beside it.
        IScheduler scheduler = await CreateScheduler("GetJobTriggersTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
            await scheduler.ScheduleJob(
                job,
                TriggerBuilder.Create().WithIdentity("simple", "group1").ForJob(jobKey)
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(30)).WithRepeatCount(2)).Build());
            await scheduler.ScheduleJob(
                TriggerBuilder.Create().WithIdentity("cron", "group1").ForJob(jobKey)
                    .WithCronSchedule("0 0 1 * * ?").Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            List<TriggerHeaderDto> headers = await client.GetTriggersOfJob(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name));

            headers.Should().HaveCount(2);
            TriggerHeaderDto simple = headers.Single(h => h.Name == "simple");
            simple.TriggerType.Should().Be("Simple");
            simple.ScheduleDescription.Should().Be("Every 30 seconds, 3 times");
            simple.ScheduleSummary.Should().Be("Every 00:00:30, 2 time(s)",
                "the summary keeps what it said before 4.8; the words are an addition beside it");
            simple.ScheduleExpression.Should().BeNull("a simple trigger is built from numbers, not written in an expression");
            TriggerHeaderDto cron = headers.Single(h => h.Name == "cron");
            cron.TriggerType.Should().Be("Cron");
            cron.ScheduleDescription.Should().StartWith("Every day at 01:00 (");
            cron.ScheduleSummary.Should().Be("0 0 1 * * ?");
            cron.ScheduleExpression.Should().Be("0 0 1 * * ?");

            headers.Should().AllSatisfy(
                header => header.State.Should().Be(TriggerState.Normal),
                "the states come from the single trigger query the associated triggers table used to make one call per trigger for");

            await scheduler.PauseTrigger(new TriggerKey("cron", "group1"));
            headers = await client.GetTriggersOfJob(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name));

            headers.Single(h => h.Name == "cron").State.Should().Be(TriggerState.Paused, "each header carries its own trigger's state");
            headers.Single(h => h.Name == "simple").State.Should().Be(TriggerState.Normal);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The trigger listing says each row's schedule in words, which it used to leave out because it does not
    /// load the triggers (#4243). It reads the page's triggers in one go to say it.
    /// </summary>
    [Test]
    public async Task QueryTriggersDescribesEachRowOfThePage()
    {
        IScheduler scheduler = await CreateScheduler("QueryTriggersDescribed");
        try
        {
            JobKey jobKey = new("job1", "group1");
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("cron", "group1").ForJob(jobKey)
                .WithCronSchedule("0 0 7 ? * MON-FRI", x => x.InTimeZone(TimeZoneInfo.Utc)).Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("simple", "group1").ForJob(jobKey)
                .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(30)).RepeatForever()).Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("recurrence", "group1").ForJob(jobKey)
                .WithSchedule(RecurrenceScheduleBuilder.Create("FREQ=MONTHLY;BYDAY=2TU").InTimeZone(TimeZoneInfo.Utc)).Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            PagedResult<TriggerHeaderDto> page = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { Take = 10 });

            page.Items.Select(x => (x.Name, x.ScheduleDescription, x.ScheduleExpression)).Should().BeEquivalentTo(
            [
                ("cron", "Every weekday at 07:00 (UTC)", "0 0 7 ? * MON-FRI"),
                ("recurrence", "Monthly on the second Tuesday (UTC)", "FREQ=MONTHLY;BYDAY=2TU"),
                ("simple", "Every 30 seconds", (string?) null)
            ]);
            page.Items.Should().AllSatisfy(x => x.TriggerType.Should().BeNull("the listing still names no kind it could disagree with the job's table about"));
            page.Items.Should().AllSatisfy(x => x.ScheduleSummary.Should().BeNull("the listing's summary is what it was before 4.8"));
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A page whose triggers cannot be read back — a stored trigger of a type this process cannot load — is
    /// listed as it was before 4.8, without descriptions, rather than failing the page.
    /// </summary>
    [Test]
    public async Task QueryTriggersListsAPageWhoseTriggersCannotBeReadWithoutDescriptions()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("unreadable");
        A.CallTo(() => scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerHeader>(
            [
                new TriggerHeader(new TriggerKey("t1", "g"), new JobKey("j", "g"), Description: null, "CUSTOM", TriggerState.Normal,
                    DateTimeOffset.UnixEpoch, EndTimeUtc: null, NextFireTimeUtc: null, PreviousFireTimeUtc: null, CalendarName: null,
                    Priority: 5, ExecutionGroup: null, RetryPolicy: null, RetryAttempt: 0)
            ],
            HasMore: false,
            TotalCount: 1));
        A.CallTo(() => scheduler.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Throws(new JobPersistenceException("Couldn't retrieve triggers: type CustomTrigger could not be loaded"));

        InProcessQuartzApiClient client = CreateClient(scheduler);
        PagedResult<TriggerHeaderDto> page = await client.QueryTriggers("unreadable", new DashboardTriggerQuery { Take = 10 });

        TriggerHeaderDto row = page.Items.Should().ContainSingle().Subject;
        row.Name.Should().Be("t1");
        row.ScheduleDescription.Should().BeNull();
        row.ScheduleExpression.Should().BeNull();
        row.ScheduleSummary.Should().BeNull();
    }

    /// <summary>
    /// A trigger that cannot be described — one of an application's own whose expression throws when read — leaves
    /// its own row without a description, and every other row of the page is described as usual.
    /// </summary>
    [Test]
    public async Task QueryTriggersListsATriggerThatCannotBeDescribedWithoutADescription()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("one-unreadable-row");
        A.CallTo(() => scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerHeader>(
            [Header("broken"), Header("nightly")],
            HasMore: false,
            TotalCount: 2));

        ICronTrigger broken = A.Fake<ICronTrigger>();
        A.CallTo(() => broken.Key).Returns(new TriggerKey("broken", "g"));
        A.CallTo(() => broken.CronExpressionString).Throws(new InvalidOperationException("the expression could not be read"));
        ITrigger nightly = TriggerBuilder.Create()
            .WithIdentity("nightly", "g")
            .WithCronSchedule("0 0 2 * * ?", x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build();
        A.CallTo(() => scheduler.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._)).Returns(new List<ITrigger> { broken, nightly });

        InProcessQuartzApiClient client = CreateClient(scheduler);
        PagedResult<TriggerHeaderDto> page = await client.QueryTriggers("one-unreadable-row", new DashboardTriggerQuery { Take = 10 });

        page.Items.Select(x => (x.Name, x.ScheduleDescription, x.ScheduleExpression)).Should().Equal(
            ("broken", (string?) null, (string?) null),
            ("nightly", "Every day at 02:00 (UTC)", "0 0 2 * * ?"));

        static TriggerHeader Header(string name) => new(new TriggerKey(name, "g"), new JobKey("j", "g"), Description: null, "CRON", TriggerState.Normal,
            DateTimeOffset.UnixEpoch, EndTimeUtc: null, NextFireTimeUtc: null, PreviousFireTimeUtc: null, CalendarName: null,
            Priority: 5, ExecutionGroup: null, RetryPolicy: null, RetryAttempt: 0);
    }

    [Test]
    public async Task GetTriggersOfJobMapsScheduleBoundsAndFireTimes()
    {
        IScheduler scheduler = await CreateScheduler("TriggerFireTimesMapping");
        try
        {
            JobKey jobKey = new("job1", "group1");
            DateTimeOffset start = TimeProvider.System.GetUtcNow().AddMinutes(-5);
            DateTimeOffset end = TimeProvider.System.GetUtcNow().AddHours(1);
            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity("simple", "group1")
                .ForJob(jobKey)
                .StartAt(start)
                .EndAt(end)
                .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(30)).RepeatForever())
                .Build();
            await scheduler.ScheduleJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(), trigger);
            await scheduler.Start();
            ITrigger stored = await Eventually.Value(
                async () => (await scheduler.GetTrigger(trigger.Key))!,
                static t => t.PreviousFireTimeUtc is not null);

            InProcessQuartzApiClient client = CreateClient(scheduler);
            TriggerHeaderDto header = (await client.GetTriggersOfJob(
                scheduler.SchedulerName,
                new JobKeyDto(jobKey.Group, jobKey.Name))).Should().ContainSingle().Subject;

            header.StartTimeUtc.Should().NotBeNull("StartTimeUtc is always set").And.Be(stored.StartTimeUtc);
            header.EndTimeUtc.Should().NotBeNull("EndTimeUtc was given to the trigger").And.Be(stored.EndTimeUtc);
            header.NextFireTimeUtc.Should().NotBeNull("the trigger repeats and fires every 30 s").And.Be(stored.NextFireTimeUtc);
            header.PreviousFireTimeUtc.Should().NotBeNull("the first fire left a previous fire time").And.Be(stored.PreviousFireTimeUtc);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobsPagesServerSideAndCountsExactly()
    {
        // #3008 - the jobs page fetched every key and paged in the browser
        IScheduler scheduler = await CreateScheduler("GetJobsPagingTest");
        try
        {
            for (int i = 1; i <= 30; i++)
            {
                await scheduler.AddJob(
                    JobBuilder.Create<NoOpJob>()
                        .WithIdentity("job" + i.ToString("00"), "group1")
                        .StoreDurably()
                        .Build(), new AddJobOptions { Replace = true });
            }

            InProcessQuartzApiClient client = CreateClient(scheduler);

            PagedResult<JobKeyDto> firstPage = await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { Take = 25 });
            firstPage.Items.Should().HaveCount(25, "the page size limits what the store returns");
            firstPage.TotalCount.Should().Be(30, "the total is counted regardless of paging");
            firstPage.HasMore.Should().BeTrue("30 jobs do not fit on one page of 25");
            firstPage.Items[0].Name.Should().Be("job01", "results are ordered by group and then name");

            PagedResult<JobKeyDto> secondPage = await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { Skip = 25, Take = 25 });
            secondPage.Items.Should().HaveCount(5, "the second page holds the remainder");
            secondPage.Items.Select(x => x.Name).Should().Equal(["job26", "job27", "job28", "job29", "job30"],
                "page 2 continues where page 1 ended");
            secondPage.HasMore.Should().BeFalse("nothing matches beyond the second page");
            secondPage.TotalCount.Should().Be(30);

            PagedResult<JobKeyDto> countOnly = await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { Take = 0 });
            countOnly.Items.Should().BeEmpty("a page size of zero fetches no items");
            countOnly.TotalCount.Should().Be(30, "the dashboard total jobs tile is a count query, not a materialized list");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A reader types what they remember of a name. History's filters ignore case, and so do the lists and the search,
    /// on every store.
    /// </summary>
    [Test]
    public async Task TheListsFindAGroupOrANameHoweverItIsWritten()
    {
        IScheduler scheduler = await CreateScheduler("ListsIgnoreCaseTest");
        try
        {
            JobKey job = new("ExampleJob", "Imports");
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(job).StoreDurably().Build(), new AddJobOptions { Replace = true });
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("ExampleTrigger", "Nightly").ForJob(job).StartAt(DateTimeOffset.UtcNow.AddHours(1)).Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);

            (await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { NameContains = "examplej", Take = 25 }))
                .Items.Should().Equal(new JobKeyDto("Imports", "ExampleJob"));
            (await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { GroupContains = "IMPORT", Take = 25 }))
                .Items.Should().Equal(new JobKeyDto("Imports", "ExampleJob"));
            (await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { NameContains = "examplet", Take = 25 }))
                .Items.Should().ContainSingle();
            (await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { GroupContains = "NIGHT", Take = 25 }))
                .Items.Should().ContainSingle();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobsFiltersByGroup()
    {
        IScheduler scheduler = await CreateScheduler("GetJobsGroupFilterTest");
        try
        {
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity("job1", "imports").StoreDurably().Build(), new AddJobOptions { Replace = true });
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity("job2", "reports").StoreDurably().Build(), new AddJobOptions { Replace = true });

            InProcessQuartzApiClient client = CreateClient(scheduler);

            PagedResult<JobKeyDto> filtered = await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { GroupContains = "mpor", Take = 25 });

            filtered.Items.Should().ContainSingle("the group filter matches groups that contain it")
                .Which.Group.Should().Be("imports");
            filtered.TotalCount.Should().Be(1, "the total counts the filtered set, not everything");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetTriggersPagesServerSideAndCarriesStateAndExecutionGroup()
    {
        // #3008 - the triggers page fetched every key and then one state per trigger
        IScheduler scheduler = await CreateScheduler("GetTriggersPagingTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(), new AddJobOptions { Replace = true });

            for (int i = 1; i <= 30; i++)
            {
                await scheduler.ScheduleJob(
                    TriggerBuilder.Create()
                        .WithIdentity("trigger" + i.ToString("00"), "group1")
                        .ForJob(jobKey)
                        .WithExecutionGroup("imports")
                        .WithCronSchedule("0 0 1 * * ?")
                        .Build());
            }

            for (int i = 1; i <= 26; i++)
            {
                await scheduler.PauseTrigger(new TriggerKey("trigger" + i.ToString("00"), "group1"));
            }

            InProcessQuartzApiClient client = CreateClient(scheduler);

            PagedResult<TriggerHeaderDto> firstPage = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { Take = 25 });
            firstPage.Items.Should().HaveCount(25);
            firstPage.TotalCount.Should().Be(30);
            firstPage.HasMore.Should().BeTrue("30 triggers do not fit on one page of 25");
            firstPage.Items[0].State.Should().Be(TriggerState.Paused, "the header carries the state the listing used to fetch per trigger");
            firstPage.Items[0].ExecutionGroup.Should().Be("imports", "the header carries the execution group without loading the trigger");

            PagedResult<TriggerHeaderDto> secondPage = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { Skip = 25, Take = 25 });
            secondPage.Items.Select(x => x.Name).Should().Equal(["trigger26", "trigger27", "trigger28", "trigger29", "trigger30"],
                "page 2 continues where page 1 ended");
            secondPage.HasMore.Should().BeFalse();
            secondPage.Items[^1].State.Should().Be(TriggerState.Normal, "the last four triggers were never paused");

            PagedResult<TriggerHeaderDto> pausedCount = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { Take = 0, State = TriggerState.Paused });
            pausedCount.TotalCount.Should().Be(26,
                "a state-filtered count is exact, where the dashboard tile used to count states over the first 25 items only");

            PagedResult<TriggerHeaderDto> errorCount = await client.QueryTriggers(scheduler.SchedulerName, new DashboardTriggerQuery { Take = 0, State = TriggerState.Error });
            errorCount.Items.Should().BeEmpty();
            errorCount.TotalCount.Should().Be(0, "no trigger has failed, and the error tile reports that exactly");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task ScheduleJobStoresTheJobAndTheTriggerItWasGiven()
    {
        IScheduler scheduler = await CreateScheduler("ScheduleJobTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            JobDetailDto job = new(
                Name: "job1",
                Group: "group1",
                JobType: typeof(NoOpJob).FullName!,
                Description: "scheduled from the dashboard",
                Durable: true,
                RequestsRecovery: false,
                ConcurrentExecutionDisallowed: false,
                PersistJobDataAfterExecution: false,
                JobDataMap: new JobDataMap { ["colour"] = "green" });

            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity("trigger1", "group1")
                .ForJob("job1", "group1")
                .WithCronSchedule("0 0 1 * * ?")
                .Build();

            await client.ScheduleJob(scheduler.SchedulerName, new ScheduleJobRequest(trigger, job));

            IJobDetail? stored = await scheduler.GetJobDetail(new JobKey("job1", "group1"));
            stored.Should().NotBeNull();
            stored!.Description.Should().Be("scheduled from the dashboard");
            stored.JobDataMap["colour"].Should().Be("green", "the map travels as a JobDataMap, not as re-parsed JSON");
            (await scheduler.GetTrigger(new TriggerKey("trigger1", "group1"))).Should().NotBeNull();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task ScheduleJobWithNoJobSchedulesTheTriggerAgainstAStoredJob()
    {
        IScheduler scheduler = await CreateScheduler("ScheduleTriggerOnlyTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            await scheduler.AddJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(),
                new AddJobOptions { Replace = true });

            InProcessQuartzApiClient client = CreateClient(scheduler);

            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity("trigger1", "group1")
                .ForJob(jobKey)
                .WithCronSchedule("0 0 1 * * ?")
                .Build();

            await client.ScheduleJob(scheduler.SchedulerName, new ScheduleJobRequest(trigger, Job: null));

            (await scheduler.GetTrigger(new TriggerKey("trigger1", "group1"))).Should().NotBeNull(
                "a request with no job detail schedules against the job already stored");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task TriggerJobWithDataPassesTheOverridesStraightThrough()
    {
        IScheduler scheduler = await CreateScheduler("TriggerWithDataTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            await scheduler.AddJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(),
                new AddJobOptions { Replace = true });

            InProcessQuartzApiClient client = CreateClient(scheduler);

            // in process there is no serializer between the page and the scheduler, so a value keeps
            // the type it was given rather than the one a JSON reader would have guessed
            JobDataMap overrides = new() { ["Count"] = 5 };
            await client.TriggerJob(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name), overrides);

            PagedResult<TriggerHeader> triggers = await scheduler.QueryTriggers(new TriggerQuery { Job = jobKey });
            triggers.Items.Should().ContainSingle("triggering a job now schedules the one-off trigger that fires it");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Run now and Run again record the visitor as who asked for the run, and an operator may do it: the page's own
    /// data decides the role, and the visitor's name is not job data (#4504). A backfill records the visitor too.
    /// </summary>
    [Test]
    public async Task RunNowRecordsTheVisitorAndStaysAtOperate()
    {
        IScheduler scheduler = await CreateScheduler("RunNowRequesterTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            TriggerKey nightly = new("nightly", "group1");
            DateTimeOffset start = TimeProvider.System.GetUtcNow().AddDays(-3);
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(),
                TriggerBuilder.Create().WithIdentity(nightly).StartAt(start)
                    .WithCronSchedule("0 0 0 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc).WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)).Build());

            QuartzDashboardOptions dashboardOptions = new() { OperationAuthorizationPolicy = TestSchedulerAuthorizationService.OperationPolicyName };
            TestSchedulerAuthorizationService authorizationService = new() { Role = SchedulerAccess.Operate };
            authorizationService.Allowed.Add(scheduler.SchedulerName);
            TestAuthenticationStateProvider visitor = new() { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test")) };
            SchedulerRepository repository = new();
            repository.Bind(scheduler);
            IOptions<QuartzDashboardOptions> options = Options.Create(dashboardOptions);
            InProcessQuartzApiClient client = new(
                repository,
                new StubSchedulerRegistry(repository, []),
                options,
                new ExecutionHistoryStoreOverDashboardStore(TestData.Dashboard.HistoryStore()),
                NoKeyedServices.Instance,
                new SchedulerAuthorization(options, authorizationService, visitor),
                new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));

            await client.TriggerJob(scheduler.SchedulerName, new JobKeyDto(jobKey.Group, jobKey.Name));
            DateTimeOffset until = new DateTimeOffset(TimeProvider.System.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero).AddDays(-1);
            await client.Backfill(scheduler.SchedulerName, new TriggerKeyDto(nightly.Group, nightly.Name), until.AddDays(-1), until);

            List<ITrigger> triggers = await scheduler.GetTriggersOfJob(jobKey);
            ITrigger run = triggers.Should().ContainSingle(t => t.Key.Name.StartsWith("MT_", StringComparison.Ordinal),
                "an operator may run a job now: the visitor's name is not job data").Subject;
            run.JobDataMap.GetString(SchedulerConstants.RequestedBy).Should().Be("alice", "the run records who clicked Run now");
            triggers.Where(t => t.Key.Group.StartsWith(SchedulerConstants.BackfillGroupPrefix, StringComparison.Ordinal))
                .Should().NotBeEmpty().And.OnlyContain(t => t.JobDataMap.GetString(SchedulerConstants.RequestedBy) == "alice",
                    "each slot of the backfill records who asked for it");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetCalendarThrowsForACalendarThatIsNotThere()
    {
        IScheduler scheduler = await CreateScheduler("GetMissingCalendarTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            Func<Task> act = async () => await client.GetCalendar(scheduler.SchedulerName, "no-such-calendar");

            await act.Should().ThrowAsync<KeyNotFoundException>()
                .WithMessage("*no-such-calendar*",
                    "the detail page shows the message, so it has to name what was missing");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobGroupsReportsPausedStateInOneCall()
    {
        // #3008 - the jobs page asked IsJobGroupPaused once per group
        IScheduler scheduler = await CreateScheduler("GetJobGroupsTest");
        try
        {
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity("job1", "paused").StoreDurably().Build(), new AddJobOptions { Replace = true });
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity("job2", "running").StoreDurably().Build(), new AddJobOptions { Replace = true });
            await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("paused"));

            InProcessQuartzApiClient client = CreateClient(scheduler);
            PagedResult<JobGroupDto> groups = await client.QueryJobGroups(scheduler.SchedulerName, new DashboardGroupQuery());

            groups.Items.Select(x => x.Name).Should().Contain(["paused", "running"], "every job group is listed");
            groups.Items.Single(x => x.Name == "paused").Paused.Should().BeTrue("the group was paused");
            groups.Items.Single(x => x.Name == "running").Paused.Should().BeFalse("the other group was not");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The paused-groups tile counts with the paused filter rather than by listing every group, and
    /// <c>Take = 0</c> is what turns that filter into a count.
    /// </summary>
    /// <remarks>
    /// The distinction is not academic: a group can be paused while it holds nothing, and the unfiltered
    /// listing enumerates the groups that hold something, so tallying it would miss exactly the group an
    /// operator most needs to be told about — one that was paused and then emptied.
    /// </remarks>
    [Test]
    public async Task GroupListingsCountThePausedOnesWithoutListingThem()
    {
        IScheduler scheduler = await CreateScheduler("PausedGroupCountTest");
        try
        {
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job1", "reports").StoreDurably().Build();
            await scheduler.AddJob(job, new AddJobOptions { Replace = true });
            await scheduler.ScheduleJob(TriggerBuilder.Create()
                .WithIdentity("trigger1", "nightly")
                .ForJob(job)
                .WithCronSchedule("0 0 1 * * ?")
                .Build());

            await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("reports"));
            await scheduler.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("nightly"));
            await scheduler.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("empty-and-paused"));

            InProcessQuartzApiClient client = CreateClient(scheduler);

            PagedResult<TriggerGroupDto> pausedTriggerGroups = await client.QueryTriggerGroups(
                scheduler.SchedulerName,
                new DashboardGroupQuery { Take = 0, Paused = true });
            PagedResult<JobGroupDto> pausedJobGroups = await client.QueryJobGroups(
                scheduler.SchedulerName,
                new DashboardGroupQuery { Take = 0, Paused = true });

            pausedTriggerGroups.Items.Should().BeEmpty("Take = 0 is a count, not a page");
            pausedTriggerGroups.TotalCount.Should().Be(2,
                "a trigger group that was paused while empty is still paused, and only the filtered "
                + "query reports it");
            pausedJobGroups.TotalCount.Should().Be(1);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetTriggerGroupsReportsPausedStateInOneCall()
    {
        IScheduler scheduler = await CreateScheduler("GetTriggerGroupsTest");
        try
        {
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job1", "jobs").StoreDurably().Build();
            await scheduler.AddJob(job, new AddJobOptions { Replace = true });
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("t1", "paused").ForJob(job).WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("t2", "running").ForJob(job).WithCronSchedule("0 0 2 * * ?").Build());
            await scheduler.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("paused"));

            InProcessQuartzApiClient client = CreateClient(scheduler);
            PagedResult<TriggerGroupDto> groups = await client.QueryTriggerGroups(scheduler.SchedulerName, new DashboardGroupQuery());

            groups.Items.Select(x => x.Name).Should().Contain(["paused", "running"], "every trigger group is listed");
            groups.Items.Single(x => x.Name == "paused").Paused.Should().BeTrue("the group was paused");
            groups.Items.Single(x => x.Name == "running").Paused.Should().BeFalse("the other group was not");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The dashboard reads a limit's scope as well as its number, so a cluster-wide quota is not shown
    /// as a per-node one.
    /// </summary>
    [Test]
    public async Task GetExecutionLimitsShouldReportEachLimitsScope()
    {
        IScheduler scheduler = await CreateScheduler("GetExecutionLimitsTest");
        try
        {
            await scheduler.SetExecutionLimits(ExecutionLimitsBuilder.Create()
                .ForGroup("batch", 2)
                .ForGroup("tenant-acme", 8, ExecutionLimitScope.Cluster)
                .ForDefaultGroup(3)
                .Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);

            ExecutionLimitsDto limits = await client.GetExecutionLimits(scheduler.SchedulerName);

            limits.CanReport.Should().BeTrue();
            limits.Limits.Should().BeEquivalentTo(new Dictionary<string, DashboardExecutionLimit>
            {
                ["batch"] = new(2, ExecutionLimitScope.Node),
                ["tenant-acme"] = new(8, ExecutionLimitScope.Cluster),
                ["_"] = new(3, ExecutionLimitScope.Node),
            }, "the keys are the spellings configuration and the HTTP API use, which is what lets the "
               + "overview join a firing's execution group to the limit governing it");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetExecutionLimitsCarriesTheTriggerGroupDerivation()
    {
        IScheduler scheduler = await CreateScheduler("GetExecutionLimitsDerivationTest");
        try
        {
            await scheduler.SetExecutionLimits(ExecutionLimitsBuilder.Create()
                .ForOtherGroups(4)
                .UseTriggerGroupWhenUnset()
                .Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);

            ExecutionLimitsDto limits = await client.GetExecutionLimits(scheduler.SchedulerName);

            limits.UsesTriggerGroupWhenUnset.Should().BeTrue(
                "the overview has to apply the same derivation when it counts what is in flight, or its "
                + "counts and the acquisition filter would key the same firing differently");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetExecutionLimitsIsEmptyRatherThanUnknownWhenNothingIsLimited()
    {
        IScheduler scheduler = await CreateScheduler("GetExecutionLimitsEmptyTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            ExecutionLimitsDto limits = await client.GetExecutionLimits(scheduler.SchedulerName);

            limits.Limits.Should().BeEmpty("nothing is limited");
            limits.CanReport.Should().BeTrue(
                "a scheduler that limits nothing has answered the question, and the overview says every "
                + "group is unlimited rather than that it cannot tell");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A scheduler that refuses the question is a different answer from one that limits nothing, and the
    /// client no longer flattens the two into a bare null.
    /// </summary>
    [Test]
    public async Task GetExecutionLimitsSaysSoWhenTheSchedulerCannotReportThem()
    {
        IScheduler scheduler = await CreateScheduler("GetExecutionLimitsUnsupportedTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(new LimitlessScheduler(scheduler));

            ExecutionLimitsDto limits = await client.GetExecutionLimits(scheduler.SchedulerName);

            limits.CanReport.Should().BeFalse(
                "reporting a refusal as 'nothing is limited' would have the panel state a fact nobody "
                + "established");
            limits.Limits.Should().BeEmpty();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// An <see cref="IScheduler" /> of an application's own that does not implement execution limits.
    /// </summary>
    private sealed class LimitlessScheduler : DelegatingScheduler
    {
        public LimitlessScheduler(IScheduler scheduler) : base(scheduler)
        {
        }

        public override ValueTask<ExecutionLimits?> GetExecutionLimits(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("This scheduler does not implement execution limits.");
        }
    }

    /// <summary>
    /// The node listing reaches the scheduler rather than being answered by the dashboard.
    /// </summary>
    /// <remarks>
    /// In-process the scheduler here is backed by the in-memory store, so the honest answer is one node
    /// with no check-in history.
    /// </remarks>
    [Test]
    public async Task ClusterNodesComeFromTheScheduler()
    {
        IScheduler scheduler = await CreateScheduler("ClusterNodesTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            List<ClusterNodeDto> nodes = await client.QueryClusterNodes(scheduler.SchedulerName);

            ClusterNodeDto node = nodes.Should().ContainSingle().Subject;
            node.InstanceId.Should().Be(scheduler.SchedulerInstanceId);
            node.IsCurrentNode.Should().BeTrue();
            node.State.Should().Be(ClusterNodeState.Alive);
            node.LastCheckInUtc.Should().BeNull();
            node.CheckInInterval.Should().BeNull();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The scheduler detail carries what the scheduler is made of, not only its name and its state.
    /// </summary>
    /// <remarks>
    /// Everything <see cref="SchedulerMetadata" /> knows used to be dropped on the way to the UI, so the
    /// dashboard could not say whether a scheduler was clustered, what store it used, or how many
    /// threads it had. The values are read from the scheduler rather than assembled here, which is why
    /// this asserts against its own metadata rather than against literals.
    /// </remarks>
    [Test]
    public async Task TheSchedulerDetailCarriesTheMetadataTheSchedulerReports()
    {
        IScheduler scheduler = await CreateScheduler("SchedulerDetailTest");
        try
        {
            await scheduler.Start();
            InProcessQuartzApiClient client = CreateClient(scheduler);

            SchedulerMetadata metadata = await scheduler.GetMetadata();
            SchedulerDetailDto detail = await client.GetScheduler(scheduler.SchedulerName);

            detail.SchedulerName.Should().Be(scheduler.SchedulerName);
            detail.SchedulerInstanceId.Should().Be(scheduler.SchedulerInstanceId);
            detail.Status.Should().Be(SchedulerStatus.Running);
            detail.Clustered.Should().BeFalse("an in-memory store has no cluster to be part of");
            detail.Persistent.Should().BeFalse();
            detail.JobStoreTypeName.Should().Be(metadata.JobStoreTypeName);
            detail.ThreadPoolTypeName.Should().Be(metadata.ThreadPoolTypeName);
            detail.ThreadPoolSize.Should().Be(1, "the scheduler was built with one thread");
            detail.RunningSince.Should().NotBeNull("the scheduler has been started");
            detail.JobsExecuted.Should().Be(metadata.JobsExecuted);
            detail.Version.Should().Be(metadata.Version);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The listing is the registrations, so a tenant nothing has built is in it — with no status and no
    /// instance id, because there is no scheduler to have either.
    /// </summary>
    [Test]
    public async Task TheListingCarriesRegistrationsNothingHasBuilt()
    {
        IScheduler scheduler = await CreateScheduler("SchedulerListingTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler, "acme");

            List<SchedulerHeaderDto> schedulers = await client.GetSchedulers();

            SchedulerHeaderDto built = schedulers.Should().ContainSingle(x => x.SchedulerName == scheduler.SchedulerName).Subject;
            built.IsCreated.Should().BeTrue();
            built.SchedulerInstanceId.Should().Be(scheduler.SchedulerInstanceId,
                "the registration carries the instance id of the scheduler behind it, asked for once and "
                + "asynchronously rather than read off the scheduler here");

            SchedulerHeaderDto registered = schedulers.Should().ContainSingle(x => x.SchedulerName == "acme").Subject;
            registered.IsCreated.Should().BeFalse();
            registered.Status.Should().BeNull("null is what says the registration is there and nothing has built it");
            registered.SchedulerInstanceId.Should().BeNull("there is no scheduler to have one");
            registered.Origin.Should().Be(SchedulerOrigin.Container);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A scheduler added while the application was running reaches the dashboard's listing carrying the
    /// origin that says so.
    /// </summary>
    /// <remarks>
    /// Over a real container rather than the stub registry above, because what is under test is the
    /// whole path — <c>SchedulerRuntime</c> appending the tenant to the container's registrations, and
    /// the registry filling in the state and the node. The origin is the only thing in the listing that
    /// distinguishes the two kinds, and an operator needs it: a container registration comes back after
    /// a restart and this one does not.
    /// </remarks>
    [Test]
    public async Task TheListingCarriesASchedulerAddedAtRuntimeWithItsOrigin()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz("core", q => q.UseInMemoryStore());

        await using ServiceProvider provider = services.BuildServiceProvider();

        IScheduler tenant = await provider.GetRequiredService<ISchedulerRuntime>()
            .Add("runtime-acme", q => q.UseInMemoryStore());

        try
        {
            IOptions<QuartzDashboardOptions> options = Options.Create(new QuartzDashboardOptions());
            InProcessQuartzApiClient client = new(
                provider.GetRequiredService<ISchedulerRepository>(),
                provider.GetRequiredService<ISchedulerRegistry>(),
                options,
                new ExecutionHistoryStoreOverDashboardStore(TestData.Dashboard.HistoryStore()),
                NoKeyedServices.Instance,
                new SchedulerAuthorization(options, new TestSchedulerAuthorizationService(), new TestAuthenticationStateProvider()),
                new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));

            List<SchedulerHeaderDto> schedulers = await client.GetSchedulers();

            SchedulerHeaderDto header = schedulers.Should().ContainSingle(x => x.SchedulerName == "runtime-acme").Subject;
            header.Origin.Should().Be(SchedulerOrigin.Runtime,
                "nothing in the container registered it, so nothing in the container will bring it back");
            header.Status.Should().Be(SchedulerStatus.Running);
            header.SchedulerInstanceId.Should().Be(tenant.SchedulerInstanceId,
                "the registry asks the scheduler which node it is and puts the answer on the registration "
                + "- and the tenant is in the same repository every other scheduler is in");

            schedulers.Should().ContainSingle(x => x.SchedulerName == "core")
                .Which.Origin.Should().Be(SchedulerOrigin.Container);
        }
        finally
        {
            await tenant.Shutdown();
        }
    }

    /// <summary>
    /// The history feeds answer for themselves. A store holding nothing has an empty page and a count of
    /// zero, which is the only "no history" answer there is: the nullable returns these replace meant
    /// "this data source keeps no history", which was the deleted HTTP-backed client's 404 and never a
    /// thing an in-process store could say.
    /// </summary>
    [Test]
    public async Task TheHistoryFeedsAnswerWithAPageEvenWhenNothingWasRecorded()
    {
        IScheduler scheduler = await CreateScheduler(nameof(TheHistoryFeedsAnswerWithAPageEvenWhenNothingWasRecorded));
        try
        {
            IDashboardHistoryStore store = TestData.Dashboard.HistoryStore();
            InProcessQuartzApiClient client = CreateClient(scheduler, store);
            DashboardHistoryQuery historyQuery = new() { SchedulerName = scheduler.SchedulerName };
            DashboardMisfireQuery misfireQuery = new() { SchedulerName = scheduler.SchedulerName };

            PagedResult<DashboardHistoryEntry> executions = await client.QueryExecutions(historyQuery);
            PagedResult<DashboardMisfireEntry> misfires = await client.QueryMisfires(misfireQuery);
            int misfireCount = await client.CountMisfires(scheduler.SchedulerName, DateTimeOffset.MinValue);

            executions.Items.Should().BeEmpty("nothing has run, which is an empty page rather than no page");
            misfires.Items.Should().BeEmpty("nothing has misfired, which is an empty page rather than no page");
            misfireCount.Should().Be(0);

            await store.AddExecution(new DashboardHistoryEntry(
                SchedulerName: scheduler.SchedulerName,
                SchedulerInstanceId: scheduler.SchedulerInstanceId,
                JobGroup: "reports",
                JobName: "rollup",
                TriggerGroup: "nightly",
                TriggerName: "midnight",
                FiredAtUtc: DateTimeOffset.UtcNow,
                Duration: TimeSpan.FromSeconds(1),
                Succeeded: true,
                ExceptionMessage: null));

            executions = await client.QueryExecutions(historyQuery);

            executions.Items.Should().ContainSingle("the client reads the store it was given, unchanged")
                .Which.SchedulerName.Should().Be(scheduler.SchedulerName);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Every mutation that can find nothing to act on hands back the scheduler's own answer.
    /// </summary>
    /// <remarks>
    /// Five of these ten used to discard it with a literal <c>_ =</c>, so a dashboard could not tell a
    /// deletion from a job a cluster peer had already removed. The pairs are asserted together because
    /// the flag is only worth anything if both answers reach the caller.
    /// </remarks>
    [Test]
    public async Task EveryMutationSaysWhetherItFoundAnythingToActOn()
    {
        IScheduler scheduler = await CreateScheduler("AppliedFlagTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            TriggerKey triggerKey = new("trigger1", "group1");
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).Build(),
                TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.AddCalendar("holidays", new HolidayCalendar(), new AddCalendarOptions());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;
            JobKeyDto job = new(jobKey.Group, jobKey.Name);
            TriggerKeyDto trigger = new(triggerKey.Group, triggerKey.Name);

            (await client.Interrupt(name, job)).Should().BeFalse(
                "the job is scheduled but not running, so there is no execution to interrupt");
            (await client.InterruptFireInstance(name, "no-such-fire-instance")).Should().BeFalse();

            (await client.UnscheduleJob(name, trigger)).Should().BeTrue("the trigger was there");
            (await client.UnscheduleJob(name, trigger)).Should().BeFalse(
                "the second call finds nothing, which is what a second operator clicking the same button does");

            (await client.DeleteCalendar(name, "holidays")).Should().BeTrue();
            (await client.DeleteCalendar(name, "holidays")).Should().BeFalse();

            (await client.DeleteJob(name, job)).Should().BeFalse(
                "unscheduling the only trigger of a non-durable job took the job with it");
            (await client.DeleteJob(name, new JobKeyDto("group1", "never-existed"))).Should().BeFalse();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The per-scheduler policy is evaluated on every call, not only where a page frame happened to ask:
    /// this client is the one place every read and every write goes through, which is where
    /// <see cref="QuartzDashboardOptions.ReadOnly" /> is enforced and where the policy belongs too.
    /// </summary>
    /// <remarks>
    /// The refusal comes before the repository is asked anything, so it cannot be told from a scheduler
    /// that does not exist.
    /// </remarks>
    [Test]
    public async Task EveryCallIsRefusedForASchedulerTheVisitorMayNotSee()
    {
        IScheduler scheduler = await CreateScheduler("SchedulerAuthorizationTest");
        try
        {
            string name = scheduler.SchedulerName;
            QuartzDashboardOptions options = new() { SchedulerAuthorizationPolicy = "SchedulerOwner" };
            TestSchedulerAuthorizationService authorizationService = new();
            InProcessQuartzApiClient client = CreateClient(scheduler, TestData.Dashboard.HistoryStore(), options, authorizationService);

            Func<Task> read = async () => await client.QueryJobs(name, new DashboardJobQuery { Take = 25 });
            await read.Should().ThrowAsync<UnauthorizedAccessException>(
                "a read of a scheduler the visitor fails the policy for is refused at the chokepoint, "
                + "whatever put that name in front of the client");

            Func<Task> metadata = async () => await client.GetScheduler(name);
            await metadata.Should().ThrowAsync<UnauthorizedAccessException>();

            Func<Task> write = async () => await client.PauseJob(name, new JobKeyDto("group1", "job1"));
            await write.Should().ThrowAsync<UnauthorizedAccessException>();

            Func<Task> history = async () => await client.CountMisfires(name, DateTimeOffset.UnixEpoch);
            await history.Should().ThrowAsync<UnauthorizedAccessException>(
                "the history store's rows belong to a scheduler too, and it has no repository entry to be "
                + "refused by");

            (await client.GetSchedulers()).Should().BeEmpty(
                "the listing is filtered here as well, so the count of tenants in a process is not "
                + "something this client hands out");

            authorizationService.Allowed.Add(name);
            (await client.QueryJobs(name, new DashboardJobQuery { Take = 25 })).Items.Should().BeEmpty(
                "the same call for a scheduler the visitor does pass for goes through");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A scheduler of this process whose name contains <c>/</c> is asked about by that name and no
    /// target, on the members that resolve it and on the history members alike: the key is resolved
    /// first, and the resource is built from what it resolved to.
    /// </summary>
    [Test]
    public async Task ALocalSchedulerWhoseNameContainsTheSeparatorIsAuthorizedByItsName()
    {
        IScheduler scheduler = await CreateScheduler("tenant/billing");
        try
        {
            string name = scheduler.SchedulerName;
            name.Should().Contain("/");

            QuartzDashboardOptions options = new() { SchedulerAuthorizationPolicy = "SchedulerOwner" };
            TestSchedulerAuthorizationService authorizationService = new();
            authorizationService.Allowed.Add(name);
            InProcessQuartzApiClient client = CreateClient(scheduler, TestData.Dashboard.HistoryStore(), options, authorizationService);

            (await client.GetScheduler(name)).SchedulerName.Should().Be(name,
                "the policy passed for the whole name, which is the scheduler's own");
            (await client.CountMisfires(name, DateTimeOffset.UnixEpoch)).Should().Be(0);

            SchedulerResource byName = new(name);
            authorizationService.Asked.Should().OnlyContain(x => Equals(x.Resource, byName),
                "a handler written against the name before 4.5 must keep matching it, so the key is not read as target/name");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// With no policy configured nothing is asked and nothing is refused, which is what keeps every
    /// dashboard that never set the option exactly as it was.
    /// </summary>
    [Test]
    public async Task WithNoPolicyConfiguredNothingIsAsked()
    {
        IScheduler scheduler = await CreateScheduler("NoSchedulerPolicyTest");
        try
        {
            TestSchedulerAuthorizationService authorizationService = new();
            InProcessQuartzApiClient client = CreateClient(
                scheduler, TestData.Dashboard.HistoryStore(), new QuartzDashboardOptions(), authorizationService);

            (await client.QueryJobs(scheduler.SchedulerName, new DashboardJobQuery { Take = 25 })).Items.Should().BeEmpty();
            authorizationService.Asked.Should().BeEmpty(
                "an unset policy is not a policy that always succeeds - there is nothing to evaluate");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// <see cref="QuartzDashboardOptions.IsJobTypeAllowed" /> is enforced where every other rule the
    /// dashboard has is: in the client, so it holds for whatever calls it rather than for the pages alone.
    /// </summary>
    /// <remarks>
    /// The refused name is <c>Quartz.Jobs.NativeJob</c> — the type <c>SECURITY.md</c> names as the reason
    /// a visitor who may write is trusted with the host — and neither it nor its package is referenced
    /// here, so nothing could have resolved it on the way to being refused.
    /// </remarks>
    [Test]
    public async Task ARefusedJobTypeIsNotAddedAndNotScheduled()
    {
        IScheduler scheduler = await CreateScheduler("JobTypeAllowListTest");
        try
        {
            string name = scheduler.SchedulerName;
            QuartzDashboardOptions options = new()
            {
                IsJobTypeAllowed = jobType => jobType.StartsWith("Quartz.Tests.AspNetCore.", StringComparison.Ordinal)
            };

            InProcessQuartzApiClient client = CreateClient(
                scheduler, TestData.Dashboard.HistoryStore(), options, new TestSchedulerAuthorizationService());

            Func<Task> add = async () => await client.AddJob(name, new AddJobRequest(JobDto("refused", NativeJobTypeName), Replace: true, StoreNonDurableWhileAwaitingScheduling: null));
            await add.Should().ThrowAsync<UnauthorizedAccessException>(
                "a refused job type is the same kind of answer as a scheduler the visitor may not see")
                .WithMessage("*" + NativeJobTypeName + "*");

            ITrigger trigger = TriggerBuilder.Create()
                .WithIdentity("refused-trigger", "group1")
                .ForJob("refused", "group1")
                .StartAt(DateTimeOffset.UtcNow.AddHours(1))
                .Build();

            Func<Task> schedule = async () => await client.ScheduleJob(name, new ScheduleJobRequest(trigger, JobDto("refused", NativeJobTypeName)));
            await schedule.Should().ThrowAsync<UnauthorizedAccessException>(
                "both writes that name a job type go through the same builder, which is why the rule is there");

            (await scheduler.Exists(new JobKey("refused", "group1"))).Should().BeFalse(
                "the refusal comes before anything is built, so the scheduler never hears about it");

            await client.AddJob(name, new AddJobRequest(JobDto("allowed", typeof(NoOpJob).AssemblyQualifiedName!), Replace: true, StoreNonDurableWhileAwaitingScheduling: null));
            (await scheduler.Exists(new JobKey("allowed", "group1"))).Should().BeTrue(
                "an allow-list decides which names are accepted and changes nothing about the one that is");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The default. Every dashboard that never set the option names whatever it always named.
    /// </summary>
    [Test]
    public async Task WithNoAllowListAnyJobTypeIsAccepted()
    {
        IScheduler scheduler = await CreateScheduler("NoJobTypeAllowListTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            await client.AddJob(
                scheduler.SchedulerName,
                new AddJobRequest(JobDto("native", NativeJobTypeName), Replace: true, StoreNonDurableWhileAwaitingScheduling: null));

            IJobDetail? stored = await scheduler.GetJobDetail(new JobKey("native", "group1"));
            stored.Should().NotBeNull();
            stored!.JobType.FullName.Should().Be(NativeJobTypeName,
                "null allows every type, it is the default, and the name is still stored unresolved");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// The type <c>SECURITY.md</c> names, and one this project cannot resolve — asserted rather than
    /// assumed, because the tests above mean less if it can.
    /// </summary>
    private const string NativeJobTypeName = "Quartz.Jobs.NativeJob, Quartz.Jobs";

    [Test]
    public void TheRefusedJobTypeNameIsGenuinelyUnresolvable()
    {
        Type.GetType(NativeJobTypeName, throwOnError: false).Should().BeNull();
    }

    private static JobDetailDto JobDto(string name, string jobTypeName) => new(
        Name: name,
        Group: "group1",
        JobType: jobTypeName,
        Description: null,
        Durable: true,
        RequestsRecovery: false,
        // Stated, so that nothing has a reason to go looking for the type to deduce them.
        ConcurrentExecutionDisallowed: false,
        PersistJobDataAfterExecution: false,
        JobDataMap: new JobDataMap());

    /// <summary>
    /// One execution is read back by its key with its log, through the same store the listing reads —
    /// here the dashboard's own 4.0 seam, which answers through the single read's default.
    /// </summary>
    [Test]
    public async Task OneExecutionIsReadWithItsLog()
    {
        IScheduler scheduler = await CreateScheduler(nameof(OneExecutionIsReadWithItsLog));
        try
        {
            IDashboardHistoryStore store = TestData.Dashboard.HistoryStore();
            InProcessQuartzApiClient client = CreateClient(scheduler, store);

            await store.AddExecution(new DashboardHistoryEntry(
                SchedulerName: scheduler.SchedulerName,
                SchedulerInstanceId: scheduler.SchedulerInstanceId,
                JobGroup: "reports",
                JobName: "rollup",
                TriggerGroup: "nightly",
                TriggerName: "midnight",
                FiredAtUtc: DateTimeOffset.UtcNow,
                Duration: TimeSpan.FromSeconds(1),
                Succeeded: true,
                ExceptionMessage: null)
            {
                EntryId = "entry-1",
                Log = "one captured line"
            });

            DashboardHistoryEntry? entry = await client.GetExecution(scheduler.SchedulerName, "entry-1");

            entry.Should().NotBeNull();
            entry!.JobName.Should().Be("rollup");
            entry.EntryId.Should().Be("entry-1", "the key travels both ways through the two seams' adapters");
            entry.Log.Should().Be("one captured line", "and so does the log");

            (await client.GetExecution(scheduler.SchedulerName, "no-such-entry")).Should().BeNull();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// What a running job reported reaches the page's row: the client carries the store's two values
    /// over rather than leaving the bar empty.
    /// </summary>
    [Test]
    public async Task ARunningFiringCarriesWhatItReported()
    {
        IScheduler scheduler = await CreateScheduler("FireProgressTest");
        try
        {
            JobKey jobKey = new("reporting", "progress");
            await scheduler.AddJob(JobBuilder.Create<ReportingJob>().WithIdentity(jobKey).StoreDurably().Build());
            await scheduler.Start();
            await scheduler.TriggerJob(jobKey);

            InProcessQuartzApiClient client = CreateClient(scheduler);

            FireInstanceDto? running = null;
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (running is null && DateTimeOffset.UtcNow < deadline)
            {
                PagedResult<FireInstanceDto> page = await client.QueryFireInstances(scheduler.SchedulerName, new DashboardFireInstanceQuery());
                running = page.Items.FirstOrDefault(x => x.Progress is not null);
                await Task.Delay(20);
            }

            running.Should().NotBeNull("the first report of a firing is written at once, while the job is still running");
            running!.Progress.Should().Be(64);
            running.ProgressMessage.Should().Be("sixty-four");
        }
        finally
        {
            ReportingJob.Release.TrySetResult();
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }
    }

    /// <summary>
    /// The editor's save reaches the scheduler as the patch it is: what the update names changes, and the
    /// fire times the trigger was running with do not.
    /// </summary>
    [Test]
    public async Task UpdateTriggerDetailsEditsTheTriggerInPlace()
    {
        IScheduler scheduler = await CreateScheduler("UpdateTriggerDetailsTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            TriggerKey triggerKey = new("cron", "group1");
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(),
                TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(jobKey).WithDescription("before").WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.AddCalendar("holidays", new HolidayCalendar(), new AddCalendarOptions());
            DateTimeOffset? nextFire = (await scheduler.GetTrigger(triggerKey))!.NextFireTimeUtc;

            InProcessQuartzApiClient client = CreateClient(scheduler);
            TriggerDetailsUpdate update = new TriggerDetailsUpdate()
                .WithDescription("after")
                .WithPriority(9)
                .WithCalendarName("holidays")
                .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)
                .WithRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(5)))
                .WithOverlapPolicy(OverlapPolicy.Skip)
                .WithMisfireThreshold(TimeSpan.FromMinutes(5))
                .WithJobDataMap(new JobDataMap { ["region"] = "eu" });

            (await client.UpdateTriggerDetails(scheduler.SchedulerName, new TriggerKeyDto("group1", "cron"), update)).Should().BeTrue();

            ICronTrigger stored = (await scheduler.GetTrigger(triggerKey)).Should().BeAssignableTo<ICronTrigger>().Subject;
            stored.Description.Should().Be("after");
            stored.Priority.Should().Be(9);
            stored.CalendarName.Should().Be("holidays");
            stored.MisfireInstruction.Should().Be(CronTriggerMisfireInstruction.DoNothing);
            stored.RetryPolicy.Should().Be(RetryPolicy.Fixed(3, TimeSpan.FromMinutes(5)));
            stored.OverlapPolicy.Should().Be(OverlapPolicy.Skip);
            stored.MisfireThreshold.Should().Be(TimeSpan.FromMinutes(5));
            stored.JobDataMap.GetString("region").Should().Be("eu");
            stored.NextFireTimeUtc.Should().Be(nextFire, "an edit in place is not a reschedule, and the fire time is kept");

            (await client.UpdateTriggerDetails(scheduler.SchedulerName, new TriggerKeyDto("group1", "gone"), new TriggerDetailsUpdate().WithPriority(1)))
                .Should().BeFalse("a trigger that is not there is the scheduler's own false, not an exception");

            Func<Task> unknownCalendar = async () => await client.UpdateTriggerDetails(
                scheduler.SchedulerName, new TriggerKeyDto("group1", "cron"), new TriggerDetailsUpdate().WithCalendarName("no-such-calendar"));
            await unknownCalendar.Should().ThrowAsync<SchedulerException>(
                "the scheduler's refusal reaches the page as itself, which shows its message beside the field");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Every filter the trigger listing offers is the store's own predicate, so paging and the total stay
    /// exact however narrow the listing is.
    /// </summary>
    [Test]
    public async Task TheListingsAreNarrowedByEveryFilterTheStoreHas()
    {
        IScheduler scheduler = await CreateScheduler("ListingFiltersTest");
        try
        {
            await scheduler.AddCalendar("holidays", new HolidayCalendar(), new AddCalendarOptions());
            JobKey imports = new("imports", "etl");
            JobKey exports = new("exports", "etl");
            DateTimeOffset soon = DateTimeOffset.UtcNow.AddMinutes(10);
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(imports).StoreDurably().Build(),
                TriggerBuilder.Create().WithIdentity("imports-soon", "etl").ForJob(imports).StartAt(soon).WithCalendarName("holidays").Build());
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(exports).StoreDurably().Build(),
                TriggerBuilder.Create().WithIdentity("exports-later", "etl").ForJob(exports).StartAt(soon.AddDays(3)).Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;

            async Task<List<string>> Names(DashboardTriggerQuery query) =>
                (await client.QueryTriggers(name, query)).Items.Select(x => x.Name).ToList();

            (await Names(new DashboardTriggerQuery { NameContains = "soon" })).Should().Equal(["imports-soon"]);
            (await Names(new DashboardTriggerQuery { Job = new JobKeyDto("etl", "exports") })).Should().Equal(["exports-later"]);
            (await Names(new DashboardTriggerQuery { CalendarName = "holidays" })).Should().Equal(["imports-soon"]);
            (await Names(new DashboardTriggerQuery { NextFireTimeBefore = soon.AddHours(1) })).Should().Equal(["imports-soon"],
                "only the trigger due within the hour is before the bound");
            (await Names(new DashboardTriggerQuery { CalendarName = "   " })).Should().HaveCount(2, "a blank calendar is no filter");

            PagedResult<TriggerHeaderDto> counted = await client.QueryTriggers(name, new DashboardTriggerQuery { NameContains = "later", Take = 1 });
            counted.TotalCount.Should().Be(1, "the total counts the filtered set, not the store");

            (await client.QueryJobs(name, new DashboardJobQuery { NameContains = "port" })).Items.Select(x => x.Name)
                .Should().BeEquivalentTo(["imports", "exports"]);
            (await client.QueryJobs(name, new DashboardJobQuery { NameContains = "exp" })).Items.Should().ContainSingle()
                .Which.Name.Should().Be("exports");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// A selection is one call, answered with the keys it applied to, so the page can say which rows it
    /// did not reach.
    /// </summary>
    [Test]
    public async Task AKeySetMutationAnswersWithTheKeysItAppliedTo()
    {
        IScheduler scheduler = await CreateScheduler("KeySetTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("a", "group1").ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("b", "group1").ForJob(jobKey).WithCronSchedule("0 0 2 * * ?").Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;
            List<TriggerKeyDto> selection = [new("group1", "a"), new("group1", "b"), new("group1", "gone")];

            (await client.PauseTriggers(name, selection)).Should().BeEquivalentTo(
                [new TriggerKeyDto("group1", "a"), new TriggerKeyDto("group1", "b")],
                "a key that names nothing is absent from the answer, which is how the page reports it");
            (await scheduler.GetTriggerState(new TriggerKey("a", "group1"))).Should().Be(TriggerState.Paused);

            (await client.ResumeTriggers(name, selection)).Should().HaveCount(2);
            (await scheduler.GetTriggerState(new TriggerKey("b", "group1"))).Should().Be(TriggerState.Normal);

            (await client.UnscheduleJobs(name, selection)).Should().HaveCount(2);
            (await scheduler.GetTriggersOfJob(jobKey)).Should().BeEmpty();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task ReadOnlyRefusesTheEditorAndTheBulkActions()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        InProcessQuartzApiClient client = CreateClient(
            scheduler, TestData.Dashboard.HistoryStore(), new QuartzDashboardOptions { ReadOnly = true }, new TestSchedulerAuthorizationService());
        List<TriggerKeyDto> keys = [new("g", "t")];

        Func<Task> update = async () => await client.UpdateTriggerDetails("acme", new TriggerKeyDto("g", "t"), new TriggerDetailsUpdate().WithPriority(1));
        await update.Should().ThrowAsync<InvalidOperationException>().WithMessage("*read-only*",
            "the client is where ReadOnly is enforced, whatever put the call in front of it");
        Func<Task> pause = async () => await client.PauseTriggers("acme", keys);
        await pause.Should().ThrowAsync<InvalidOperationException>();
        Func<Task> resume = async () => await client.ResumeTriggers("acme", keys);
        await resume.Should().ThrowAsync<InvalidOperationException>();
        Func<Task> unschedule = async () => await client.UnscheduleJobs("acme", keys);
        await unschedule.Should().ThrowAsync<InvalidOperationException>();

        A.CallTo(scheduler).Where(call => BulkOrEditMembers.Contains(call.Method.Name))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task ReadOnlyRefusesABackfillBeforeTheSchedulerIsAsked()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        InProcessQuartzApiClient client = CreateClient(
            scheduler, TestData.Dashboard.HistoryStore(), new QuartzDashboardOptions { ReadOnly = true }, new TestSchedulerAuthorizationService());
        DateTimeOffset until = new(2026, 9, 2, 0, 0, 0, TimeSpan.Zero);

        Func<Task> backfill = async () => await client.Backfill("acme", new TriggerKeyDto("g", "t"), until.AddDays(-1), until);

        await backfill.Should().ThrowAsync<InvalidOperationException>().WithMessage("*read-only*",
            "a backfill schedules triggers, and the client is where ReadOnly is enforced");
        A.CallTo(() => scheduler.GetTrigger(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// An <see cref="IQuartzApiClient" /> written against 4.2 says it cannot backfill rather than pretending
    /// to, which is what the Trigger Detail page disables its button with.
    /// </summary>
    [Test]
    public async Task ADataSourceOfAnEarlier4xCannotBackfill()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(() => client.Backfill(A<string>._, A<TriggerKeyDto>._, A<DateTimeOffset>._, A<DateTimeOffset>._, A<BackfillOptions>._, A<CancellationToken>._))
            .CallsBaseMethod();
        DateTimeOffset until = new(2026, 9, 2, 0, 0, 0, TimeSpan.Zero);

        Func<Task> backfill = async () => await client.Backfill("acme", new TriggerKeyDto("g", "t"), until.AddDays(-1), until);

        await backfill.Should().ThrowAsync<NotSupportedException>().WithMessage("*cannot backfill a trigger*",
            "nothing else on the interface schedules a backfill's triggers, so the default reports the operation unavailable");
    }

    /// <summary>
    /// A target that ignored the next-fire filter answers with triggers it excludes, and the client says
    /// the filter is unavailable rather than handing the page a filtered listing that is not filtered.
    /// </summary>
    [Test]
    public async Task ANextFireFilterTheTargetIgnoredIsRefusedRatherThanShown()
    {
        DateTimeOffset before = new(2026, 9, 27, 12, 0, 0, TimeSpan.Zero);
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        A.CallTo(() => scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeader>(
                [Header("due", before.AddMinutes(-5)), Header("later", before.AddDays(1)), Header("never", null)],
                HasMore: false,
                TotalCount: 3));
        InProcessQuartzApiClient client = CreateClient(scheduler);

        Func<Task> filtered = async () => await client.QueryTriggers("acme", new DashboardTriggerQuery { NextFireTimeBefore = before });
        await filtered.Should().ThrowAsync<NotSupportedException>().WithMessage("*older than 4.2*",
            "a Quartz HTTP API that predates the filter drops it and answers with every trigger");

        (await client.QueryTriggers("acme", new DashboardTriggerQuery())).Items.Should().HaveCount(3,
            "without the filter there is nothing to check, and every row is the answer");

        static TriggerHeader Header(string name, DateTimeOffset? nextFire) => new(
            new TriggerKey(name, "g"), new JobKey("j", "g"), null, "CRON", TriggerState.Normal,
            DateTimeOffset.UnixEpoch, null, nextFire, null, null, 5, null, null, 0);
    }

    /// <summary>
    /// An <see cref="IQuartzApiClient" /> written against 4.2 acts on a selection a key at a time, and
    /// says it cannot edit a trigger in place rather than pretending to.
    /// </summary>
    [Test]
    public async Task ADataSourceOfAnEarlier4xActsOnASelectionAKeyAtATimeAndCannotEditInPlace()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(client).Where(call => BulkOrEditMembers.Contains(call.Method.Name))
            .CallsBaseMethod();
        A.CallTo(() => client.PauseTrigger("acme", A<TriggerKeyDto>._, A<CancellationToken>._))
            .ReturnsLazily((string _, TriggerKeyDto key, CancellationToken _) => key.Name != "gone");
        A.CallTo(() => client.ResumeTrigger("acme", A<TriggerKeyDto>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => client.UnscheduleJob("acme", A<TriggerKeyDto>._, A<CancellationToken>._))
            .ReturnsLazily((string _, TriggerKeyDto key, CancellationToken _) => key.Name == "a");
        List<TriggerKeyDto> keys = [new("g", "a"), new("g", "gone")];

        (await client.PauseTriggers("acme", keys)).Should().Equal([new TriggerKeyDto("g", "a")],
            "the default is the single-key member once per key, with the same answer");
        (await client.ResumeTriggers("acme", keys)).Should().HaveCount(2);
        (await client.UnscheduleJobs("acme", keys)).Should().Equal([new TriggerKeyDto("g", "a")]);
        A.CallTo(() => client.PauseTrigger("acme", A<TriggerKeyDto>._, A<CancellationToken>._)).MustHaveHappenedTwiceExactly();

        Func<Task> update = async () => await client.UpdateTriggerDetails("acme", new TriggerKeyDto("g", "a"), new TriggerDetailsUpdate().WithPriority(1));
        await update.Should().ThrowAsync<NotSupportedException>().WithMessage("*cannot edit a trigger in place*",
            "nothing else on the interface edits without replacing, so the default reports the operation unavailable");

        Func<Task> nullKeys = async () => await client.PauseTriggers("acme", null!);
        await nullKeys.Should().ThrowAsync<ArgumentNullException>();
        Func<Task> nullResumeKeys = async () => await client.ResumeTriggers("acme", null!);
        await nullResumeKeys.Should().ThrowAsync<ArgumentNullException>();
        Func<Task> nullUnscheduleKeys = async () => await client.UnscheduleJobs("acme", null!);
        await nullUnscheduleKeys.Should().ThrowAsync<ArgumentNullException>();
    }

    /// <summary>
    /// The members 4.3 added for the editor and the bulk actions, by name.
    /// </summary>
    private static readonly HashSet<string> BulkOrEditMembers = ["UpdateTriggerDetails", "PauseTriggers", "ResumeTriggers", "UnscheduleJobs"];

    /// <summary>
    /// A running firing's log, read in this process where it runs (#4437): the scheduler's page as the DTO, with the
    /// cursor, the lines the capture dropped before they could be read, and whether more are kept.
    /// </summary>
    [Test]
    public async Task ARunningFiringsLogIsReadWhereItRuns()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options =>
            {
                options.InstanceName = "running-log-" + Guid.NewGuid().ToString("N");
                options.InstanceId = "local-node";
            });
            quartz.UseExecutionLogCapture(options => options.MaxLines = 2);
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();
        LoggingHeldJob.Reset();
        try
        {
            JobKey job = new("held", "running-log");
            await scheduler.AddJob(JobBuilder.Create<LoggingHeldJob>().WithIdentity(job).StoreDurably().Build());
            await scheduler.TriggerJob(job);
            string firing = await LoggingHeldJob.Logged.Task.WaitAsync(TimeSpan.FromSeconds(20));

            InProcessQuartzApiClient client = CreateClient(scheduler);
            FireInstanceLogDto log = await client.GetFireInstanceLog(scheduler.SchedulerName, new DashboardFireInstanceLogQuery
            {
                FireInstanceId = firing,
                Take = 1,
            });

            log.Status.Should().Be(FireInstanceLogStatus.Running);
            log.SchedulerInstanceId.Should().Be("local-node");
            log.Entries.Should().ContainSingle().Which.Should().EndWith("line 2", "the capture keeps two lines, so the first is gone");
            log.Missed.Should().Be(1, "line 1 was dropped before the reader got it, and the panel says so");
            log.Next.Should().Be(2);
            log.HasMore.Should().BeTrue("line 3 is kept, and the page was one line");
        }
        finally
        {
            LoggingHeldJob.Release.TrySetResult();
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }
    }

    /// <summary>
    /// Every state the scheduler answers reaches the page as the status of the same name, with the node and the
    /// cursor it answered, and the request reaches the scheduler as the page made it.
    /// </summary>
    [TestCase(FireInstanceLogStatus.Running)]
    [TestCase(FireInstanceLogStatus.NotCaptured)]
    [TestCase(FireInstanceLogStatus.NotRunning)]
    [TestCase(FireInstanceLogStatus.Unreachable)]
    public async Task EveryStateOfARunningLogReadIsCarriedToThePage(FireInstanceLogStatus status)
    {
        FireInstanceLogState state = Enum.Parse<FireInstanceLogState>(status.ToString());
        IScheduler inner = A.Fake<IScheduler>();
        A.CallTo(() => inner.SchedulerName).Returns(TestData.SchedulerName);
        AnsweringLogScheduler scheduler = new(inner, new FireInstanceLog(state, "node-x", ["a line"], 8, Missed: 3, HasMore: true));
        InProcessQuartzApiClient client = CreateClient(scheduler);

        FireInstanceLogDto log = await client.GetFireInstanceLog(TestData.SchedulerName, new DashboardFireInstanceLogQuery
        {
            FireInstanceId = "fire-1",
            After = 7,
            SchedulerInstanceId = "node-x",
            Take = 20,
        });

        log.Should().BeEquivalentTo(new FireInstanceLogDto(status, "node-x", ["a line"], 8) { Missed = 3, HasMore = true });
        scheduler.Asked.Should().Be(new FireInstanceLogRequest("fire-1", 7, 20, "node-x"));
    }

    [TestCase(-1, 500)]
    [TestCase(0, 0)]
    [TestCase(0, 1001)]
    public async Task ARunningLogReadOutOfRangeIsRefusedBeforeTheSchedulerIsAsked(long after, int take)
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(TestData.SchedulerName);
        InProcessQuartzApiClient client = CreateClient(scheduler);

        Func<Task> read = async () => await client.GetFireInstanceLog(TestData.SchedulerName, new DashboardFireInstanceLogQuery
        {
            FireInstanceId = "any",
            After = after,
            Take = take,
        });

        await read.Should().ThrowAsync<ArgumentException>().WithMessage("*must be*");
    }

    /// <summary>
    /// The default interface member: an application's own data source written before 4.9 says it cannot read a
    /// running firing's log, which Currently Executing's Show log shows in its words.
    /// </summary>
    [Test]
    public async Task AnApplicationsOwnClientSaysItCannotReadARunningLog()
    {
        IQuartzApiClient own = A.Fake<IQuartzApiClient>();
        A.CallTo(() => own.GetFireInstanceLog(A<string>._, A<DashboardFireInstanceLogQuery>._, A<CancellationToken>._)).CallsBaseMethod();

        Func<Task> read = async () => await own.GetFireInstanceLog("any", new DashboardFireInstanceLogQuery { FireInstanceId = "any" });

        await read.Should().ThrowAsync<NotSupportedException>().WithMessage("*cannot read a running firing's log*does not implement GetFireInstanceLog*");
    }

    /// <summary>
    /// A scheduler that answers a running log read with what it was given, and remembers what it was asked: a fake
    /// cannot implement the capability, which is internal to a strong-named assembly.
    /// </summary>
    private sealed class AnsweringLogScheduler(IScheduler inner, FireInstanceLog answer) : DelegatingScheduler(inner), IFireInstanceLogScheduler
    {
        public FireInstanceLogRequest? Asked { get; private set; }

        ValueTask<FireInstanceLog> IFireInstanceLogScheduler.ReadFireInstanceLog(FireInstanceLogRequest request, CancellationToken cancellationToken)
        {
            Asked = request;
            return new ValueTask<FireInstanceLog>(answer);
        }
    }

    /// <summary>Logs three lines and runs until it is released.</summary>
    public sealed class LoggingHeldJob : IJob
    {
        private readonly ILogger<LoggingHeldJob> logger;

        public LoggingHeldJob(ILogger<LoggingHeldJob> logger)
        {
            this.logger = logger;
        }

        public static TaskCompletionSource<string> Logged { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static void Reset()
        {
            Logged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            logger.LogInformation("line 1");
            logger.LogInformation("line 2");
            logger.LogInformation("line 3");
            Logged.TrySetResult(context.FireInstanceId);
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
    }

    public sealed class ReportingJob : IJob
    {
        public static readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            context.ReportProgress(64, "sixty-four");
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
    }

    private static async Task<IScheduler> CreateScheduler(string testName)
    {
        NameValueCollection properties = new()
        {
            ["quartz.scheduler.instanceName"] = testName + "_" + Guid.NewGuid().ToString("N"),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.serializer.type"] = "stj"
        };
        return await QuartzSchedulerBuilder.Create().UseProperties(properties).BuildScheduler();
    }

    private static InProcessQuartzApiClient CreateClient(IScheduler scheduler, params string[] registeredButNotCreated)
    {
        return CreateClient(scheduler, TestData.Dashboard.HistoryStore(), registeredButNotCreated);
    }

    private static InProcessQuartzApiClient CreateClient(
        IScheduler scheduler,
        IDashboardHistoryStore historyStore,
        params string[] registeredButNotCreated)
    {
        return CreateClient(scheduler, historyStore, new QuartzDashboardOptions(), new TestSchedulerAuthorizationService(), registeredButNotCreated);
    }

    private static InProcessQuartzApiClient CreateClient(
        IScheduler scheduler,
        IDashboardHistoryStore historyStore,
        QuartzDashboardOptions dashboardOptions,
        TestSchedulerAuthorizationService authorizationService,
        params string[] registeredButNotCreated)
    {
        SchedulerRepository repository = new();
        repository.Bind(scheduler);
        IOptions<QuartzDashboardOptions> options = Options.Create(dashboardOptions);
        return new InProcessQuartzApiClient(
            repository,
            new StubSchedulerRegistry(repository, registeredButNotCreated),
            options,
            // The dashboard's seam is one side of a pair, and what the client reads is the other: an
            // application that registered its own IDashboardHistoryStore has Quartz's history answered
            // out of it, which is exactly what AddQuartzDashboard wires up.
            new ExecutionHistoryStoreOverDashboardStore(historyStore),
            NoKeyedServices.Instance,
            new SchedulerAuthorization(options, authorizationService, new TestAuthenticationStateProvider()),

            // No store attached, which is what every scheduler in these cases is: one of this process's.
            new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));
    }

    /// <summary>
    /// A container with no keyed services in it, which is what a scheduler with no remote target beside
    /// it looks like: every history read falls through to the process's own store.
    /// </summary>
    private sealed class NoKeyedServices : IServiceProvider
    {
        public static readonly NoKeyedServices Instance = new();

        public object? GetService(Type serviceType) => null;
    }

    /// <summary>
    /// A registry over a repository plus the names nothing has built, which is the shape
    /// <c>ContainerSchedulerRegistry</c> answers with. The real one needs a container to be told what was
    /// registered; what this client does with the answer is what these tests are about.
    /// </summary>
    private sealed class StubSchedulerRegistry : ISchedulerRegistry
    {
        private readonly ISchedulerRepository repository;
        private readonly IReadOnlyList<string> registeredButNotCreated;

        public StubSchedulerRegistry(ISchedulerRepository repository, IReadOnlyList<string> registeredButNotCreated)
        {
            this.repository = repository;
            this.registeredButNotCreated = registeredButNotCreated;
        }

        public ValueTask<List<SchedulerRegistration>> QuerySchedulers(CancellationToken cancellationToken = default)
        {
            List<SchedulerRegistration> registrations = [];
            foreach (IScheduler scheduler in repository.LookupAll())
            {
                // The instance id travels on the registration, as the real registry puts it there: a
                // listing must not read it off a scheduler, because for one in another process that is a
                // blocking round trip.
                registrations.Add(new SchedulerRegistration(scheduler.SchedulerName, SchedulerOrigin.Container, scheduler.Status)
                {
                    SchedulerInstanceId = scheduler.SchedulerInstanceId
                });
            }

            foreach (string name in registeredButNotCreated)
            {
                registrations.Add(new SchedulerRegistration(name, SchedulerOrigin.Container, Status: null));
            }

            registrations.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
            return new ValueTask<List<SchedulerRegistration>>(registrations);
        }
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }
    }
}
