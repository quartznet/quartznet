using System.Collections.Specialized;

using FakeItEasy;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Hubs;
using Quartz.Dashboard.Plugins;
using Quartz.Dashboard.Services;
using Quartz.Impl;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The execution history and the live events say what a failing job threw, not the run shell's wrapper (#3992).
/// </summary>
/// <remarks>
/// The run shell reports an exception a job throws, other than a <see cref="JobExecutionException" />, inside two
/// wrappers that both say "Job threw an unhandled exception", which is true of every failure there is. The job runs
/// in an in-memory scheduler, so the wrappers are the ones the run shell builds.
/// </remarks>
public sealed class DashboardPluginFailureMessageTest
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private IScheduler scheduler = null!;
    private RecordingHistoryStore history = null!;
    private IQuartzDashboardHubClient hubClient = null!;
    private TaskCompletionSource<JobExecutionResultDto> executed = null!;
    private ServiceProvider services = null!;

    [SetUp]
    public async Task SetUp()
    {
        NameValueCollection properties = new()
        {
            ["quartz.scheduler.instanceName"] = "DashboardPluginFailureMessageTest_" + Guid.NewGuid().ToString("N"),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.serializer.type"] = "stj"
        };
        scheduler = await new StdSchedulerFactory(properties).GetScheduler();

        history = new RecordingHistoryStore();
        executed = new TaskCompletionSource<JobExecutionResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        hubClient = A.Fake<IQuartzDashboardHubClient>();
        A.CallTo(() => hubClient.JobExecuted(A<JobExecutionResultDto>._))
            .Invokes((JobExecutionResultDto result) => executed.TrySetResult(result));

        services = new ServiceCollection()
            .AddSingleton<IDashboardHistoryStore>(history)
            .AddSingleton<IHubContext<QuartzDashboardHub, IQuartzDashboardHubClient>>(new RecordingHubContext(hubClient))
            .BuildServiceProvider();
        scheduler.Context.Put(DashboardPluginKeys.ServiceProvider, services);

        await new DashboardHistoryPlugin().Initialize("history", scheduler);
        await new DashboardLiveEventsPlugin().Initialize("live", scheduler);
    }

    [TearDown]
    public async Task TearDown()
    {
        await scheduler.Shutdown(waitForJobsToComplete: false);
        await services.DisposeAsync();
    }

    [Test(Description = "https://github.com/quartznet/quartznet/issues/3992")]
    public async Task TheHistoryRowSaysWhatTheJobThrew()
    {
        DashboardHistoryEntry entry = await Run<ThrowingJob>();

        entry.Succeeded.Should().BeFalse();
        entry.ExceptionMessage.Should().Be("the ledger is locked",
            "the run shell's wrapper says only that Quartz caught something, which is true of every failure there is");
    }

    [Test(Description = "https://github.com/quartznet/quartznet/issues/3992")]
    public async Task TheLiveEventSaysWhatTheJobThrew()
    {
        await Run<ThrowingJob>();

        JobExecutionResultDto result = await executed.Task.WaitAsync(Timeout);
        result.ExceptionMessage.Should().Be("the ledger is locked", "the live event says what the history row says");
    }

    [Test]
    public async Task AJobExecutionExceptionTheJobThrewKeepsItsOwnMessage()
    {
        DashboardHistoryEntry entry = await Run<ReportingJob>();

        entry.ExceptionMessage.Should().Be("quota exceeded", "a job that wrapped its own failure said what it meant in the wrapper");
        JobExecutionResultDto result = await executed.Task.WaitAsync(Timeout);
        result.ExceptionMessage.Should().Be("quota exceeded");
    }

    [Test]
    public async Task AJobThatSucceedsHasNoMessage()
    {
        DashboardHistoryEntry entry = await Run<NoOpJob>();

        entry.Succeeded.Should().BeTrue();
        entry.ExceptionMessage.Should().BeNull();
        JobExecutionResultDto result = await executed.Task.WaitAsync(Timeout);
        result.ExceptionMessage.Should().BeNull();
    }

    private async Task<DashboardHistoryEntry> Run<TJob>() where TJob : IJob
    {
        JobKey jobKey = new("ledger", "reports");
        await scheduler.ScheduleJob(
            JobBuilder.Create<TJob>().WithIdentity(jobKey).Build(),
            TriggerBuilder.Create().WithIdentity("now", "reports").ForJob(jobKey).StartNow().Build());
        await scheduler.Start();

        return await history.Added.Task.WaitAsync(Timeout);
    }

    private sealed class RecordingHistoryStore : IDashboardHistoryStore
    {
        public TaskCompletionSource<DashboardHistoryEntry> Added { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(DashboardHistoryEntry entry)
        {
            Added.TrySetResult(entry);
        }

        public DashboardHistoryPage GetPage(string schedulerName, int page, int pageSize, string? jobFilter = null, string? triggerFilter = null)
        {
            throw new NotSupportedException("No test here reads the history back.");
        }
    }

    private sealed class RecordingHubContext : IHubContext<QuartzDashboardHub, IQuartzDashboardHubClient>
    {
        public RecordingHubContext(IQuartzDashboardHubClient client)
        {
            Clients = A.Fake<IHubClients<IQuartzDashboardHubClient>>();
            A.CallTo(() => Clients.Group(A<string>._)).Returns(client);
        }

        public IHubClients<IQuartzDashboardHubClient> Clients { get; }

        public IGroupManager Groups { get; } = A.Fake<IGroupManager>();
    }

    private sealed class ThrowingJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            throw new InvalidOperationException("the ledger is locked");
        }
    }

    private sealed class ReportingJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            throw new JobExecutionException("quota exceeded", new InvalidOperationException("HTTP 429"));
        }
    }

    private sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            return Task.CompletedTask;
        }
    }
}
