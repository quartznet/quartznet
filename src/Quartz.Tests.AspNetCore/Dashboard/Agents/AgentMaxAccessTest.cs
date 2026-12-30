using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Tests.AspNetCore.Support;
using Quartz.Util;

using Routes = Quartz.HttpApiContract.SchedulerRoutes;

namespace Quartz.Tests.AspNetCore.Dashboard.Agents;

/// <summary>
/// <see cref="DashboardAgentOptions.MaxAccess" />: the most an agent lets the dashboard do, decided in the
/// worker's process after the allow-list and before read-only, and told to the dashboard, which hides what
/// the agent would refuse.
/// </summary>
public sealed class AgentMaxAccessTest
{
    private static readonly JobKey Job = new("nightly", "max-access");
    private static readonly JobKeyDto JobDto = new(Job.Group, Job.Name);

    [Test]
    public async Task AnOperateAgentKeepsTheWorkerRunningAndRefusesChangesToWhatItHolds()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options => options.MaxAccess = SchedulerAccess.Operate);
        await worker.Scheduler.AddJob(JobBuilder.Create<DummyJob>().WithIdentity(Job).StoreDurably().Build());

        (await dashboard.Client.PauseJob(worker.Key, JobDto)).Should().BeTrue("pausing is Operate");
        await dashboard.Client.TriggerJob(worker.Key, JobDto);

        Func<Task> delete = () => dashboard.Client.DeleteJob(worker.Key, JobDto).AsTask();
        (await delete.Should().ThrowAsync<HttpClientException>())
            .Which.Message.Should().Contain(AgentCarrier.MaxAccessDetail("DeleteJob", SchedulerAccess.Administer, SchedulerAccess.Operate));
        (await worker.Scheduler.GetJobDetail(Job)).Should().NotBeNull("the refusal came before anything reached the scheduler");

        Func<Task> triggerWithData = () => dashboard.Client.TriggerJob(worker.Key, JobDto, new JobDataMap { ["command"] = "rm" }).AsTask();
        (await triggerWithData.Should().ThrowAsync<HttpClientException>())
            .Which.Message.Should().Contain("TriggerJob with job data needs Administer",
                "a stored NativeJob runs the command its job data names, so data is Administer");

        worker.Logs.WithEventId(9304).Should().HaveCount(2, "the agent logs what it turned away");
    }

    /// <summary>
    /// A run that names who asked for it reaches an Operate agent, which records the requester on the worker's
    /// history row: the requester travels as the request's own field, not as job data (#4504).
    /// </summary>
    [Test]
    public async Task AnOperateAgentRunsAJobNamingARequesterAndItsHistoryNamesThem()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options => options.MaxAccess = SchedulerAccess.Operate);
        await worker.Scheduler.AddJob(JobBuilder.Create<DummyJob>().WithIdentity(Job).StoreDurably().Build());
        IScheduler agent = dashboard.App.Services.GetRequiredService<ISchedulerRepository>().Lookup(AgentDashboard.SchedulerName, "w1")!;

        await agent.TriggerJob(Job, new TriggerJobOptions { RequestedBy = "alice" });

        PagedResult<DashboardHistoryEntry> history = await Eventually.Value(
            () => dashboard.Client.QueryExecutions(new DashboardHistoryQuery { SchedulerName = worker.Key, Origin = FiringOrigin.Manual }).AsTask(),
            page => page.Items.Count > 0);
        history.Items.Should().ContainSingle().Which.RequestedBy.Should().Be("alice",
            "the worker recorded who asked, and the agent carried the row's requester back up");
        worker.Logs.WithEventId(9304).Should().BeEmpty("a requester is not job data, so an Operate agent refused nothing");
    }

    [Test]
    public async Task AViewAgentServesReadsAndRefusesEveryChange()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options => options.MaxAccess = SchedulerAccess.View);
        await worker.Scheduler.AddJob(JobBuilder.Create<DummyJob>().WithIdentity(Job).StoreDurably().Build());

        Func<Task> pause = () => dashboard.Client.PauseJob(worker.Key, JobDto).AsTask();
        (await pause.Should().ThrowAsync<HttpClientException>()).Which.Message.Should().Contain("PauseJob needs Operate");

        (await dashboard.Client.GetJobDetail(worker.Key, JobDto)).Name.Should().Be(Job.Name);
        (await dashboard.Client.QueryJobs(worker.Key, new DashboardJobQuery())).Items.Should().ContainSingle();
    }

    /// <summary>
    /// The order the options are documented in: the allow-list first, then <c>MaxAccess</c>, then read-only.
    /// </summary>
    [Test]
    public async Task TheAllowListIsAskedFirstAndReadOnlyLast()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options =>
        {
            options.IsOperationAllowed = route => route != "Shutdown";
            options.MaxAccess = SchedulerAccess.Operate;
            options.ReadOnly = true;
        });
        await worker.Scheduler.AddJob(JobBuilder.Create<DummyJob>().WithIdentity(Job).StoreDurably().Build());

        Func<Task> shutdown = () => dashboard.Client.Shutdown(worker.Key).AsTask();
        Func<Task> delete = () => dashboard.Client.DeleteJob(worker.Key, JobDto).AsTask();
        Func<Task> pause = () => dashboard.Client.PauseJob(worker.Key, JobDto).AsTask();

        (await shutdown.Should().ThrowAsync<HttpClientException>()).Which.Message.Should().Contain("does not accept Shutdown");
        (await delete.Should().ThrowAsync<HttpClientException>()).Which.Message.Should().Contain("DeleteJob needs Administer");
        (await pause.Should().ThrowAsync<HttpClientException>()).Which.Message.Should().Contain(AgentCarrier.ReadOnlyDetail);
    }

    /// <summary>
    /// The registration says what the agent allows, and the dashboard's controls are the lower of a
    /// visitor's role and that: what the agent would refuse is not offered.
    /// </summary>
    [Test]
    public async Task TheDashboardHidesWhatTheAgentWouldRefuse()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options => options.MaxAccess = SchedulerAccess.Operate);

        dashboard.Registry.Find("w1")!.MaxAccess.Should().Be(SchedulerAccess.Operate);

        using IServiceScope scope = dashboard.App.Services.CreateScope();
        SchedulerAuthorization authorization = scope.ServiceProvider.GetRequiredService<SchedulerAuthorization>();

        authorization.Allows(worker.Key, Routes.PauseJob).Should().BeTrue();
        authorization.Allows(worker.Key, Routes.TriggerJob).Should().BeTrue();
        authorization.Allows(worker.Key, Routes.TriggerJob, carriesJobData: true).Should().BeFalse();
        authorization.Allows(worker.Key, Routes.DeleteJob).Should().BeFalse();
        authorization.Allows(worker.Key, Routes.Shutdown).Should().BeFalse();
    }

    /// <summary>
    /// A masked value leaves the worker only while the agent accepts a change of job data: at Administer, not
    /// read-only, and with an operation that carries job data on the allow-list (#4321).
    /// </summary>
    [TestCaseSource(nameof(MaskedAgents))]
    public async Task AMaskedValueReachesTheHubOnlyFromAnAgentThatTakesJobData(Action<DashboardAgentOptions> narrow, string expected)
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1", options =>
        {
            options.MaskedJobDataKeys.Add("*password*");
            narrow(options);
        });
        TriggerKey triggerKey = new("nightly", "max-access");
        await worker.Scheduler.ScheduleJob(
            JobBuilder.Create<DummyJob>().WithIdentity(Job).UsingJobData("dbPassword", "hunter2").UsingJobData("region", "eu").Build(),
            TriggerBuilder.Create().WithIdentity(triggerKey).StartAt(TimeProvider.System.GetUtcNow().AddYears(1))
                .UsingJobData("dbPassword", "hunter2").UsingJobData("region", "eu").Build());
        await worker.Services.GetRequiredService<IExecutionHistoryStore>().AddExecution(new ExecutionHistoryEntry(
            worker.Scheduler.SchedulerName, worker.Scheduler.SchedulerInstanceId, Job.Group, Job.Name, triggerKey.Group, triggerKey.Name,
            TimeProvider.System.GetUtcNow(), TimeSpan.FromMilliseconds(5), Succeeded: true, ExceptionMessage: null)
        {
            EntryId = "run-1",
            Input = """{"dbPassword":"hunter2","region":"eu"}""",
        });
        IScheduler agent = dashboard.App.Services.GetRequiredService<ISchedulerRepository>().Lookup(AgentDashboard.SchedulerName, "w1")!;

        List<JobDataMap> read =
        [
            (await agent.GetJobDetail(Job))!.JobDataMap,
            (await agent.GetJobDetails([Job])).Single().JobDataMap,
            (await agent.GetTrigger(triggerKey))!.JobDataMap,
            (await agent.GetTriggers([triggerKey])).Single().JobDataMap,
            (await agent.GetTriggersOfJob(Job)).Single().JobDataMap,
        ];
        DashboardHistoryEntry run = (await dashboard.Client.GetExecution(worker.Key, "run-1"))!;

        read.Select(map => map.GetString("dbPassword")).Should().Equal(Enumerable.Repeat(expected, 5));
        read.Select(map => map.GetString("region")).Should().Equal(Enumerable.Repeat("eu", 5));
        run.Input.Should().Be($$"""{"dbPassword":"{{expected}}","region":"eu"}""");
        (await worker.Scheduler.GetJobDetail(Job))!.JobDataMap.GetString("dbPassword").Should().Be("hunter2", "the worker keeps what it holds");
        (await worker.Scheduler.GetTrigger(triggerKey))!.JobDataMap.GetString("dbPassword").Should().Be("hunter2", "the worker keeps what it holds");
    }

    private static IEnumerable<TestCaseData> MaskedAgents()
    {
        yield return Case("Administer", _ => { }, "hunter2");
        yield return Case("Operate", options => options.MaxAccess = SchedulerAccess.Operate, JobDataMask.MaskedText);
        yield return Case("ReadOnly", options => options.ReadOnly = true, JobDataMask.MaskedText);
        yield return Case("OneWriterAllowed", options => options.IsOperationAllowed = route => !Writes(route) || route == "UpdateTriggerDetails", "hunter2");
        yield return Case("NoWriterAllowed", options => options.IsOperationAllowed = route => !Writes(route), JobDataMask.MaskedText);
        yield return Case("OnlyAddJobAndNoJobType", options => options.IsOperationAllowed = route => !Writes(route) || route == "AddJob", JobDataMask.MaskedText);

        static bool Writes(string route) => Routes.JobDataWriters.Any(writer => writer.Name == route);

        static TestCaseData Case(string name, Action<DashboardAgentOptions> narrow, string expected)
            => new TestCaseData(narrow, expected).SetArgDisplayNames(name);
    }

    [Test]
    public void ABlankPatternIsRefused()
    {
        DashboardAgentOptions options = new() { Endpoint = new Uri("https://ops.example.com/quartz/agents"), Token = AgentDashboard.Token };
        options.MaskedJobDataKeys.Add(" ");

        Microsoft.Extensions.Options.ValidateOptionsResult result = new DashboardAgentOptionsValidator().Validate(name: null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Be("MaskedJobDataKeys has a blank pattern, which hides nothing");
    }

    [Test]
    public void ALevelThatIsNoneOfTheThreeIsRefused()
    {
        DashboardAgentOptions options = new()
        {
            Endpoint = new Uri("https://ops.example.com/quartz/agents"),
            Token = AgentDashboard.Token,
            MaxAccess = (SchedulerAccess) 7,
        };

        Microsoft.Extensions.Options.ValidateOptionsResult result = new DashboardAgentOptionsValidator().Validate(name: null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Be("MaxAccess must be View, Operate or Administer, was 7.");
    }

    /// <summary>
    /// The default is Administer, which is every agent before 4.8: nothing is refused for a level.
    /// </summary>
    [Test]
    public async Task ByDefaultTheAgentAllowsEverything()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1");
        await worker.Scheduler.AddJob(JobBuilder.Create<DummyJob>().WithIdentity(Job).StoreDurably().Build());

        dashboard.Registry.Find("w1")!.MaxAccess.Should().Be(SchedulerAccess.Administer);
        await dashboard.Client.TriggerJob(worker.Key, JobDto, new JobDataMap { ["key"] = "value" });
        (await dashboard.Client.DeleteJob(worker.Key, JobDto)).Should().BeTrue();
        worker.Logs.WithEventId(9304).Should().BeEmpty();
    }
}
