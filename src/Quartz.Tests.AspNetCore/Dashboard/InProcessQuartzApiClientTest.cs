using System.Collections.Specialized;
using System.Text.Json;

using FakeItEasy;

using Microsoft.Extensions.Options;

using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Impl;
using Quartz.Impl.Calendar;
using Quartz.Impl.Matchers;
using Quartz.Impl.Triggers;

namespace Quartz.Tests.AspNetCore.Dashboard;

public class InProcessQuartzApiClientTest
{
    private static readonly JsonSerializerOptions requestSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Test]
    public async Task RescheduleJobShouldAcceptCronTriggerPayload()
    {
        // regression test for #3094 - rescheduling from the dashboard failed because the
        // Quartz JSON converters were never registered and ITrigger could not be deserialized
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

            // a hand-written payload, to pin the shape the HTTP API accepts independently of
            // whatever TriggerDetail.razor happens to send
            object payload = new
            {
                triggerType = "CronTrigger",
                key = new { name = triggerKey.Name, group = triggerKey.Group },
                jobKey = new { name = jobKey.Name, group = jobKey.Group },
                description = "updated by dashboard",
                calendarName = (string?) null,
                jobDataMap = new Dictionary<string, object>(),
                misfireInstruction = 0,
                startTimeUtc = DateTimeOffset.UtcNow,
                endTimeUtc = (DateTimeOffset?) null,
                priority = 5,
                timeZone = TimeZoneInfo.Utc.Id,
                cronExpressionString = "0 0 2 * * ?",
                executionGroup = "imports"
            };
            RescheduleRequest request = new(JsonSerializer.SerializeToElement(payload, requestSerializerOptions));

            await client.RescheduleJob(scheduler.SchedulerName, triggerKey.Group, triggerKey.Name, request);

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
                .WithPreferredNode("node-a")
                .Build();
            await scheduler.ScheduleJob(job, trigger);

            InProcessQuartzApiClient client = CreateClient(scheduler);

            // exactly what TriggerDetail.razor does: read the trigger, then edit its cron expression
            TriggerDetailDto detail = await client.GetTrigger(scheduler.SchedulerName, triggerKey.Group, triggerKey.Name);
            TriggerPayloadBuilder.TryWithCronExpression(detail.Value, "0 0 2 * * ?", DateTimeOffset.UtcNow, out JsonElement newTrigger)
                .Should().BeTrue();

            await client.RescheduleJob(scheduler.SchedulerName, triggerKey.Group, triggerKey.Name, new RescheduleRequest(newTrigger));

            ITrigger? updated = await scheduler.GetTrigger(triggerKey);
            CronTriggerImpl cronTrigger = updated.Should().BeOfType<CronTriggerImpl>().Subject;
            cronTrigger.CronExpressionString.Should().Be("0 0 2 * * ?");
            cronTrigger.JobKey.Should().Be(jobKey);
            cronTrigger.CalendarName.Should().BeNull(
                "the trigger never had a calendar, and an empty name would name one that cannot be found");
            cronTrigger.Description.Should().BeNull();
            cronTrigger.PreferredNode.Should().Be("node-a", "editing a schedule must not unpin the trigger");
            cronTrigger.GetNextFireTimeUtc().Should().NotBeNull("a rescheduled trigger has to keep firing");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task AddCalendarShouldAcceptCronCalendarPayload()
    {
        // the calendar deserialization path was broken the same way as reschedule (#3094)
        IScheduler scheduler = await CreateScheduler("AddCalendarTest");
        try
        {
            InProcessQuartzApiClient client = CreateClient(scheduler);

            // payload mirrors Calendars.razor calendarPayload
            object payload = new
            {
                type = "CronCalendar",
                description = "maintenance window",
                timeZoneId = TimeZoneInfo.Utc.Id,
                baseCalendar = (object?) null,
                cronExpressionString = "0 0 3 * * ?"
            };
            AddCalendarRequest request = new(
                "maintenance",
                JsonSerializer.SerializeToElement(payload, requestSerializerOptions),
                Replace: false,
                UpdateTriggers: false);

            await client.AddCalendar(scheduler.SchedulerName, request);

            ICalendar? calendar = await scheduler.GetCalendar("maintenance");
            CronCalendar cronCalendar = calendar.Should().BeOfType<CronCalendar>().Subject;
            cronCalendar.CronExpression.CronExpressionString.Should().Be("0 0 3 * * ?");
            cronCalendar.Description.Should().Be("maintenance window");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobExposesJobDataMapThatConvertsBackToJobDataMap()
    {
        // regression test for #3130 - JobDetail.razor cast the JsonElement directly to JobDataMap,
        // which always produced null. DisplayValueHelper.GetJobDataMap now performs the conversion.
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
            await scheduler.AddJob(job, replace: true);

            InProcessQuartzApiClient client = CreateClient(scheduler);
            JobDetailDto dto = await client.GetJob(scheduler.SchedulerName, jobKey.Group, jobKey.Name);

            dto.JobDataMap.GetProperty("Name").GetString().Should().Be("abc");

            JobDataMap? map = DisplayValueHelper.GetJobDataMap(dto, "JobDataMap");
            map.Should().NotBeNull();
            map!["Name"].Should().Be("abc");
            map["Count"].Should().Be(5);
            map["Enabled"].Should().Be(true);
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetTriggerForSimpleTriggerIncludesTypeScheduleAndJobDataMap()
    {
        // regression test for #3130 - simple triggers were serialized via plain reflection, so the
        // detail page was missing TriggerType / schedule / JobDataMap. GetTrigger now uses the
        // canonical Quartz converters.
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
                .WithSimpleSchedule(x => x.WithIntervalInSeconds(30).WithRepeatCount(3))
                .Build();
            await scheduler.ScheduleJob(job, trigger);

            InProcessQuartzApiClient client = CreateClient(scheduler);
            TriggerDetailDto detail = await client.GetTrigger(scheduler.SchedulerName, triggerKey.Group, triggerKey.Name);

            JsonElement value = detail.Value;
            value.GetProperty("triggerType").GetString().Should().Be("SimpleTrigger");
            value.GetProperty("jobDataMap").GetProperty("Color").GetString().Should().Be("red");
            value.TryGetProperty("repeatIntervalTimeSpan", out _).Should().BeTrue();

            DisplayValueHelper.GetJobDataMap(value, "JobDataMap", "jobDataMap")!["Color"].Should().Be("red");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Test]
    public async Task GetJobTriggersPopulatesTypeAndScheduleSummary()
    {
        // regression test for #3130 - the associated triggers table now shows each trigger's type
        // and a schedule summary, so SimpleSchedule triggers are no longer indistinguishable.
        IScheduler scheduler = await CreateScheduler("GetJobTriggersTest");
        try
        {
            JobKey jobKey = new("job1", "group1");
            IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build();
            await scheduler.ScheduleJob(
                job,
                TriggerBuilder.Create().WithIdentity("simple", "group1").ForJob(jobKey)
                    .WithSimpleSchedule(x => x.WithIntervalInSeconds(30).WithRepeatCount(2)).Build());
            await scheduler.ScheduleJob(
                TriggerBuilder.Create().WithIdentity("cron", "group1").ForJob(jobKey)
                    .WithCronSchedule("0 0 1 * * ?").Build());

            InProcessQuartzApiClient client = CreateClient(scheduler);
            List<TriggerHeaderDto> headers = await client.GetJobTriggers(scheduler.SchedulerName, jobKey.Group, jobKey.Name);

            headers.Should().HaveCount(2);
            TriggerHeaderDto simple = headers.Single(h => h.Name == "simple");
            simple.TriggerType.Should().Be("Simple");
            simple.ScheduleSummary.Should().Contain("Every").And.Contain("time(s)");
            TriggerHeaderDto cron = headers.Single(h => h.Name == "cron");
            cron.TriggerType.Should().Be("Cron");
            cron.ScheduleSummary.Should().Be("0 0 1 * * ?");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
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

            await client.PauseJobGroup(name, "reports");

            await ScheduleNightly(scheduler, "after");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Paused,
                "the pause is the group's, and a job added to a paused group comes in paused");
            (await client.IsJobGroupPaused(name, "reports")).Should().BeTrue("the group header reads the group's own pause");

            await client.ResumeJobGroup(name, "reports");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Normal);
            (await client.IsJobGroupPaused(name, "reports")).Should().BeFalse();

            // A pause made through the scheduler's own API, which the page's per-job resume used to leave in place.
            await scheduler.PauseJobs(GroupMatcher<JobKey>.GroupEquals("reports"));
            await client.ResumeJobGroup(name, "reports");

            (await client.IsJobGroupPaused(name, "reports")).Should().BeFalse(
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
            await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).StoreDurably().Build(), replace: false);
            IQuartzApiClient client = CreateClient(scheduler);
            string name = scheduler.SchedulerName;

            await client.PauseTriggerGroup(name, "nightly");

            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity("after", "nightly").ForJob(jobKey).WithCronSchedule("0 0 1 * * ?").Build());
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Paused,
                "the pause is the group's, and a trigger stored into a paused group comes in paused");
            (await scheduler.GetPausedTriggerGroups()).Should().Equal(["nightly"]);

            await client.ResumeTriggerGroup(name, "nightly");
            (await scheduler.GetTriggerState(new TriggerKey("after", "nightly"))).Should().Be(TriggerState.Normal);

            await scheduler.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals("nightly"));
            await client.ResumeTriggerGroup(name, "nightly");

            (await scheduler.GetPausedTriggerGroups()).Should().BeEmpty(
                "Resume group resumes the group, not only the triggers in it");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Each group member is the scheduler's own group call with an equality matcher, which names the group exactly
    /// rather than every group containing it, and never a call per member.
    /// </summary>
    [Test]
    public async Task AGroupMemberIsTheSchedulersGroupCallWithAnEqualityMatcher()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        IQuartzApiClient client = CreateClient(scheduler);

        await client.PauseJobGroup("acme", "reports");
        await client.ResumeJobGroup("acme", "reports");
        await client.PauseTriggerGroup("acme", "nightly");
        await client.ResumeTriggerGroup("acme", "nightly");

        GroupMatcher<JobKey> reports = GroupMatcher<JobKey>.GroupEquals("reports");
        GroupMatcher<TriggerKey> nightly = GroupMatcher<TriggerKey>.GroupEquals("nightly");
        A.CallTo(() => scheduler.PauseJobs(reports, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.ResumeJobs(reports, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseTriggers(nightly, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.ResumeTriggers(nightly, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.PauseJob(A<JobKey>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();

        Func<Task> nullGroup = () => client.PauseJobGroup("acme", null!);
        await nullGroup.Should().ThrowAsync<ArgumentNullException>();
    }

    /// <summary>
    /// A read-only dashboard refuses a group pause and a group resume as it refuses every other change.
    /// </summary>
    [Test]
    public async Task AReadOnlyDashboardRefusesTheGroupMembers()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("acme");
        SchedulerRepository repository = new();
        repository.Bind(scheduler);
        IQuartzApiClient client = new InProcessQuartzApiClient(
            repository,
            Options.Create(new QuartzDashboardOptions { ReadOnly = true }),
            new DashboardHistoryStore());

        Func<Task>[] calls =
        [
            () => client.PauseJobGroup("acme", "reports"),
            () => client.ResumeJobGroup("acme", "reports"),
            () => client.PauseTriggerGroup("acme", "nightly"),
            () => client.ResumeTriggerGroup("acme", "nightly"),
        ];
        foreach (Func<Task> call in calls)
        {
            await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*read-only*");
        }

        A.CallTo(scheduler).Where(call => call.Method.Name.StartsWith("Pause", StringComparison.Ordinal)
                                          || call.Method.Name.StartsWith("Resume", StringComparison.Ordinal))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// A data source of an application's own has no group members of its own. The defaults do what the pages did:
    /// read the group and act on each member of it, and of no group that merely contains its name.
    /// </summary>
    [Test]
    public async Task ADataSourceOfAnApplicationsOwnActsOnAGroupAMemberAtATime()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>();
        A.CallTo(client).Where(call => GroupMembers.Contains(call.Method.Name)).CallsBaseMethod();
        List<JobKeyDto> jobs = [new("reports", "job-1"), new("reports", "job-2"), new("reports-archive", "job-3")];
        A.CallTo(() => client.GetJobKeys("acme", A<string?>._))
            .ReturnsLazily((string _, string? groupFilter) => jobs.Where(job => job.Group.Contains(groupFilter!, StringComparison.Ordinal)).ToList());
        List<TriggerKeyDto> triggers = [new("nightly", "trigger-1"), new("nightly", "trigger-2"), new("nightly-archive", "trigger-3")];
        A.CallTo(() => client.GetTriggerKeys("acme", A<string?>._))
            .ReturnsLazily((string _, string? groupFilter) => triggers.Where(trigger => trigger.Group.Contains(groupFilter!, StringComparison.Ordinal)).ToList());

        await client.PauseJobGroup("acme", "reports");
        await client.ResumeJobGroup("acme", "reports");
        await client.PauseTriggerGroup("acme", "nightly");
        await client.ResumeTriggerGroup("acme", "nightly");

        A.CallTo(() => client.PauseJob("acme", "reports", A<string>._!)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.ResumeJob("acme", "reports", A<string>._!)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.PauseTrigger("acme", "nightly", A<string>._!)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.ResumeTrigger("acme", "nightly", A<string>._!)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.PauseJob("acme", "reports-archive", A<string>._!)).MustNotHaveHappened();
        A.CallTo(() => client.PauseTrigger("acme", "nightly-archive", A<string>._!)).MustNotHaveHappened();
    }

    /// <summary>
    /// The members the pages' group buttons call, by name.
    /// </summary>
    private static readonly HashSet<string> GroupMembers = ["PauseJobGroup", "ResumeJobGroup", "PauseTriggerGroup", "ResumeTriggerGroup"];

    private static async Task<IScheduler> CreateScheduler(string testName)
    {
        NameValueCollection properties = new()
        {
            ["quartz.scheduler.instanceName"] = testName + "_" + Guid.NewGuid().ToString("N"),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.serializer.type"] = "stj"
        };
        return await new StdSchedulerFactory(properties).GetScheduler();
    }

    private static InProcessQuartzApiClient CreateClient(IScheduler scheduler)
    {
        SchedulerRepository repository = new();
        repository.Bind(scheduler);
        return new InProcessQuartzApiClient(
            repository,
            Options.Create(new QuartzDashboardOptions()),
            new DashboardHistoryStore());
    }

    private sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            return Task.CompletedTask;
        }
    }
}
