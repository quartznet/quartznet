using System.Collections.Specialized;

using Bunit;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Impl;
using Quartz.Impl.Matchers;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Trigger Detail page's <em>Save schedule</em> keeps a pause the operator set (#4412).
/// </summary>
/// <remarks>
/// A reschedule replaces the trigger, and the replacement takes the state its group gives it, so a trigger
/// paused on its own came back running. The page reads an in-memory scheduler through the in-process API
/// client, so the reschedule and the pause go through the store an application has.
/// </remarks>
public sealed class TriggerRescheduleTest
{
    private const string TriggerGroup = "reports";
    private const string TriggerName = "nightly";

    private static readonly JobKey ExportJob = new("export", "reports");
    private static readonly TriggerKey NightlyTrigger = new(TriggerName, TriggerGroup);

    private BunitContext context = null!;
    private IScheduler scheduler = null!;

    [SetUp]
    public async Task SetUp()
    {
        NameValueCollection properties = new()
        {
            ["quartz.scheduler.instanceName"] = "TriggerRescheduleTest_" + Guid.NewGuid().ToString("N"),
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.serializer.type"] = "stj"
        };
        scheduler = await new StdSchedulerFactory(properties).GetScheduler();
        await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity(ExportJob).StoreDurably().Build(), replace: false);
        await scheduler.ScheduleJob(TriggerBuilder.Create()
            .WithIdentity(NightlyTrigger)
            .ForJob(ExportJob)
            .WithCronSchedule("0 0 12 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc))
            .Build());

        SchedulerRepository repository = new();
        repository.Bind(scheduler);
        IOptions<QuartzDashboardOptions> options = Options.Create(new QuartzDashboardOptions());

        context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IQuartzApiClient>(new InProcessQuartzApiClient(repository, options, new DashboardHistoryStore()));
        context.Services.AddSingleton(options);
        context.Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        context.Services.AddSingleton<SchedulerState>();
        context.Services.AddSingleton<ToastService>();
        context.Services.AddSingleton<DashboardScript>();
        context.Services.AddSingleton<DashboardActionLogService>();

        SchedulerState state = context.Services.GetRequiredService<SchedulerState>();
        state.SelectedTimeZoneId = TimeZoneInfo.Utc.Id;
        state.ActiveSchedulerName = scheduler.SchedulerName;
    }

    [TearDown]
    public async Task TearDown()
    {
        await context.DisposeAsync();
        await scheduler.Shutdown(waitForJobsToComplete: false);
    }

    [Test(Description = "https://github.com/quartznet/quartznet/issues/4412")]
    public async Task APausedTriggerIsPausedAgainAfterItsScheduleIsSaved()
    {
        await scheduler.PauseTrigger(NightlyTrigger);
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.Find(".qz-state-indicator").GetAttribute("title").Should().Be("Paused"));

        SaveSchedule(page, "0 30 6 * * ?");

        page.WaitForAssertion(() => ActionLog().Should().Contain(entry => entry.Action == "RescheduleTrigger" && entry.Succeeded));
        page.WaitForAssertion(() => StateOf(NightlyTrigger).Should().Be(TriggerState.Paused,
            "the replacement takes the state its group gives it, which undid the pause the operator set"));
        ICronTrigger stored = (ICronTrigger) (await scheduler.GetTrigger(NightlyTrigger))!;
        stored.CronExpressionString.Should().Be("0 30 6 * * ?");
        page.WaitForAssertion(() => ActionLog().Select(entry => (entry.Action, entry.Succeeded, entry.Message)).Should().Equal(
            [("PauseTrigger", true, "kept across the reschedule"), ("RescheduleTrigger", true, null)],
            "the reschedule is one entry and the pause it keeps is another, newest first"));
        page.WaitForAssertion(() => page.Find(".qz-state-indicator").GetAttribute("title").Should().Be("Paused",
            "the page reads the trigger again once it is paused again"));
    }

    /// <summary>
    /// A trigger its paused group holds comes back paused already, so the page pauses nothing again.
    /// </summary>
    [Test]
    public async Task ATriggerItsPausedGroupHoldsIsNotPausedAgain()
    {
        await scheduler.PauseTriggers(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroup));
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.Find(".qz-state-indicator").GetAttribute("title").Should().Be("Paused"));

        SaveSchedule(page, "0 30 6 * * ?");

        page.WaitForAssertion(() => ActionLog().Should().ContainSingle(entry => entry.Action == "RescheduleTrigger"));
        (await scheduler.GetTriggerState(NightlyTrigger)).Should().Be(TriggerState.Paused, "the group still holds the replacement");
        ActionLog().Should().NotContain(entry => entry.Action == "PauseTrigger", "the group's pause already holds it");
    }

    [Test]
    public async Task ATriggerThatWasNotPausedIsNotPausedByASave()
    {
        IRenderedComponent<TriggerDetail> page = Render();
        page.WaitForAssertion(() => page.Find(".qz-state-indicator").GetAttribute("title").Should().Be("Normal"));

        SaveSchedule(page, "0 30 6 * * ?");

        page.WaitForAssertion(() => ActionLog().Should().ContainSingle(entry => entry.Action == "RescheduleTrigger"));
        (await scheduler.GetTriggerState(NightlyTrigger)).Should().Be(TriggerState.Normal);
        ActionLog().Should().NotContain(entry => entry.Action == "PauseTrigger");
    }

    private static void SaveSchedule(IRenderedComponent<TriggerDetail> page, string cronExpression)
    {
        page.Find("#trigger-cron-expression").Change(cronExpression);
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Save schedule").Click();
    }

    /// <summary>
    /// The trigger's state in the store, read where an assertion is retried on each render: the in-memory store
    /// answers at once.
    /// </summary>
    private TriggerState StateOf(TriggerKey key)
    {
        return scheduler.GetTriggerState(key).GetAwaiter().GetResult();
    }

    private IReadOnlyList<DashboardActionLogEntry> ActionLog()
    {
        return context.Services.GetRequiredService<DashboardActionLogService>().GetLatest(10);
    }

    private IRenderedComponent<TriggerDetail> Render()
    {
        return context.Render<TriggerDetail>(parameters => parameters
            .Add(x => x.Group, TriggerGroup)
            .Add(x => x.Name, TriggerName));
    }

    private sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            return Task.CompletedTask;
        }
    }
}
