using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

using Overview = Quartz.Dashboard.Components.Pages.Dashboard;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A page or a scheduler chosen while an earlier read is still out: it is read at once, and the earlier answer is
/// dropped, whether it is rows or a failure.
/// </summary>
/// <remarks>
/// The data source names every row after the scheduler, and the page of the listing, that it was asked for.
/// </remarks>
public class ChoiceDuringAReadTest
{
    private const string Other = "globex";

    private DashboardComponentContext context = null!;

    /// <summary>What the next read that asks for it waits for, or <see langword="null" /> while every read answers at once.</summary>
    private TaskCompletionSource? hold;

    private int held;

    [SetUp]
    public void SetUp()
    {
        hold = null;
        held = 0;
        context = new DashboardComponentContext();
        context.WithScheduler();
        A.CallTo(() => context.Api.GetScheduler(Other, A<CancellationToken>._))
            .Returns(TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, Other));
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string scheduler, DashboardFireInstanceQuery _, CancellationToken _) => Answer(TestData.Dashboard.Page<FireInstanceDto>([Firing(scheduler)])));
        A.CallTo(() => context.Api.QueryClusterNodes(A<string>._, A<CancellationToken>._))
            .ReturnsLazily((string scheduler, CancellationToken _) => Answer(new List<ClusterNodeDto> { new("row-" + scheduler, null, null, ClusterNodeState.Alive, IsCurrentNode: true) }));
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .ReturnsLazily((DashboardHistoryQuery query, CancellationToken _) => Answer(TestData.Dashboard.Page<DashboardHistoryEntry>(
                [TestData.Dashboard.HistoryEntry(TimeSpan.FromSeconds(1), succeeded: true) with { JobName = $"row-{query.SchedulerName}-{query.Skip}" }],
                60)));
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardJobQuery query, CancellationToken _) => Answer(TestData.Dashboard.Page<JobKeyDto>([new JobKeyDto("reports", $"row-{query.Skip}")], 60)));
        A.CallTo(() => context.Api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardTriggerQuery query, CancellationToken _) => Answer(TestData.Dashboard.Page<TriggerHeaderDto>(
                [TestData.Dashboard.TriggerHeaders("nightly", 1)[0] with { Name = $"row-{query.Skip}" }],
                60)));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public Task CurrentlyExecutingReadsTheSchedulerChosen([Values] bool fails) => ReadsTheSchedulerChosen<CurrentlyExecuting>(fails);

    [Test]
    public Task ClusterReadsTheSchedulerChosen([Values] bool fails) => ReadsTheSchedulerChosen<Cluster>(fails);

    [Test]
    public Task HistoryReadsTheSchedulerChosen([Values] bool fails) => ReadsTheSchedulerChosen<History>(fails);

    /// <summary>The five-second read of every figure, which started for the scheduler before.</summary>
    [Test]
    public async Task TheOverviewKeepsTheFiguresOfTheSchedulerChosen([Values] bool fails)
    {
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<FireInstanceDto>([], 0));
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string scheduler, DashboardJobQuery _, CancellationToken _) => Answer(TestData.Dashboard.Page<JobKeyDto>([], Figure(scheduler))));
        IRenderedComponent<Overview> page = context.Render<Overview>();

        await ReadsTheChoice(page, Figure(TestData.SchedulerName).ToString(), Figure(Other).ToString(), fails,
            () => page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = Other));
    }

    /// <summary>The once-a-second read of the executing count alone, which started for the scheduler before.</summary>
    [Test]
    public async Task TheOverviewKeepsTheExecutingCountOfTheSchedulerChosen([Values] bool fails)
    {
        A.CallTo(() => context.Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string scheduler, DashboardFireInstanceQuery _, CancellationToken _) => Answer(TestData.Dashboard.Page<FireInstanceDto>([], Figure(scheduler))));
        IRenderedComponent<Overview> page = context.Render<Overview>();

        await ReadsTheChoice(page, Figure(TestData.SchedulerName).ToString(), Figure(Other).ToString(), fails,
            () => page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = Other), timer: 1);
    }

    [Test]
    public async Task ExecutionGroupsReadTheSchedulerChosen([Values] bool fails)
    {
        IRenderedComponent<ExecutionGroups> panel = context.Render<ExecutionGroups>(parameters => parameters.Add(x => x.SchedulerName, TestData.SchedulerName));

        await ReadsTheChoice(panel, "row-" + TestData.SchedulerName, "row-" + Other, fails,
            () => panel.Render(parameters => parameters.Add(x => x.SchedulerName, Other)));
    }

    [Test]
    public async Task HistoryReadsThePageChosen([Values] bool fails)
    {
        IRenderedComponent<History> page = context.Render<History>();

        await ReadsTheChoice(page, $"row-{TestData.SchedulerName}-0", $"row-{TestData.SchedulerName}-25", fails, () => ChoosePage2(page));
    }

    /// <summary>
    /// The timer does not read while the choice is still being read: with a source slower than the timer, each timed read
    /// would drop the one before, and none would be shown.
    /// </summary>
    [Test]
    public async Task ATimedReadDoesNotReplaceTheReadOfTheChoice()
    {
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Markup.Should().Contain($"row-{TestData.SchedulerName}-0"));
        TaskCompletionSource chosen = Hold();
        ChoosePage2(page);
        page.WaitForAssertion(() => held.Should().Be(1));
        int reads = Reads();

        context.Clock.Advance(TimeSpan.FromSeconds(1));
        await page.InvokeAsync(static () => { });
        Reads().Should().Be(reads);

        await page.InvokeAsync(chosen.SetResult);
        page.WaitForAssertion(() => page.Markup.Should().Contain($"row-{TestData.SchedulerName}-25"));
        Reads().Should().Be(reads, "the page shown is the one the choice read");
    }

    /// <summary>
    /// Refresh keeps the rows on screen, and while another page is read there are none of its own: those of the page
    /// before do not come back under the new number.
    /// </summary>
    [Test]
    public Task JobsRefreshedBeforeThePageChosenIsReadKeepNoRows() => RefreshBeforeThePageChosenIsRead<Jobs>();

    [Test]
    public Task TriggersRefreshedBeforeThePageChosenIsReadKeepNoRows() => RefreshBeforeThePageChosenIsRead<Triggers>();

    [Test]
    public Task APageOfJobsChosenDuringARefreshKeepsNoRows() => PageChosenDuringARefresh<Jobs>();

    [Test]
    public Task APageOfTriggersChosenDuringARefreshKeepsNoRows() => PageChosenDuringARefresh<Triggers>();

    private async Task ReadsTheSchedulerChosen<TPage>(bool fails) where TPage : IComponent
    {
        IRenderedComponent<TPage> page = context.Render<TPage>();

        await ReadsTheChoice(page, "row-" + TestData.SchedulerName, "row-" + Other, fails,
            () => page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = Other));
    }

    private async Task ReadsTheChoice<TPage>(IRenderedComponent<TPage> page, string before, string after, bool fails, Action choose, int timer = 5) where TPage : IComponent
    {
        page.WaitForAssertion(() => page.Markup.Should().Contain(before));
        TaskCompletionSource timed = Hold();
        context.Clock.Advance(TimeSpan.FromSeconds(timer));
        page.WaitForAssertion(() => held.Should().Be(1, "the timed read is out"));

        choose();

        page.WaitForAssertion(() => page.Markup.Should().Contain(after, "the choice is read while the timed read is still out"));

        await page.InvokeAsync(() =>
        {
            if (fails)
            {
                timed.SetException(new InvalidOperationException("the timed read failed"));
            }
            else
            {
                timed.SetResult();
            }
        });
        page.Render();

        page.Markup.Should().Contain(after).And.NotContain(before, "the older answer is dropped").And.NotContain("the timed read failed");
    }

    private async Task RefreshBeforeThePageChosenIsRead<TPage>() where TPage : IComponent
    {
        IRenderedComponent<TPage> page = context.Render<TPage>();
        page.WaitForAssertion(() => page.Markup.Should().Contain("row-0"));

        TaskCompletionSource chosen = Hold();
        ChoosePage2(page);
        page.WaitForAssertion(() => held.Should().Be(1));
        TaskCompletionSource refreshed = Hold();
        Task refresh = page.Find("[data-testid=refresh]").ClickAsync(new());
        page.WaitForAssertion(() => held.Should().Be(2));

        page.Markup.Should().NotContain("row-0", "the rows held are the page before's");

        await page.InvokeAsync(chosen.SetResult);
        await page.InvokeAsync(refreshed.SetResult);
        await refresh;
        page.WaitForAssertion(() => page.Markup.Should().Contain("row-25"));
    }

    private async Task PageChosenDuringARefresh<TPage>() where TPage : IComponent
    {
        IRenderedComponent<TPage> page = context.Render<TPage>();
        page.WaitForAssertion(() => page.Markup.Should().Contain("row-0"));

        TaskCompletionSource refreshed = Hold();
        Task refresh = page.Find("[data-testid=refresh]").ClickAsync(new());
        page.WaitForAssertion(() => held.Should().Be(1));
        page.Markup.Should().Contain("row-0", "a refresh reads the same page");
        TaskCompletionSource chosen = Hold();
        ChoosePage2(page);
        page.WaitForAssertion(() => held.Should().Be(2));

        page.Markup.Should().NotContain("row-0", "the rows held are the page before's");

        await page.InvokeAsync(chosen.SetResult);
        page.WaitForAssertion(() => page.Markup.Should().Contain("row-25"));
        await page.InvokeAsync(refreshed.SetResult);
        await refresh;
        page.Markup.Should().Contain("row-25");
    }

    private static void ChoosePage2<TPage>(IRenderedComponent<TPage> page) where TPage : IComponent
    {
        page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == "2").Click();
    }

    /// <summary>Holds the next read back until the source returned is completed.</summary>
    private TaskCompletionSource Hold() => hold = new TaskCompletionSource();

    private async ValueTask<T> Answer<T>(T answer)
    {
        if (hold is { } waiting)
        {
            hold = null;
            held++;
            await waiting.Task;
        }

        return answer;
    }

    private static int Figure(string scheduler) => scheduler == Other ? 4812 : 4711;

    private int Reads() => Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.QueryExecutions));

    private static FireInstanceDto Firing(string scheduler) => new(
        "fire-" + scheduler,
        new TriggerKeyDto("nightly", "trigger-1"),
        new JobKeyDto("reports", "row-" + scheduler),
        TestData.SchedulerInstanceId,
        FireInstanceState.Executing,
        TestData.Dashboard.FiredAt,
        TestData.Dashboard.FiredAt,
        "row-" + scheduler);
}
