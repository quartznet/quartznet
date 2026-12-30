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

using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The ranking of jobs under History's figures: what it reads and when, where a row leads, and what it says when
/// there is nothing to rank or no way to.
/// </summary>
public sealed class JobRankingPanelTest
{
    /// <summary>The context's clock as each case starts.</summary>
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 14, 23, 0, TimeSpan.Zero);

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();

        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>(
                [TestData.Dashboard.HistoryEntry(TimeSpan.FromMilliseconds(100), succeeded: true)], 1));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .ReturnsLazily(() => new ExecutionStatistics
            {
                Buckets = [new ExecutionStatisticsBucket(Now.AddHours(-1)) { SucceededCount = 3, FailedCount = 1 }]
            });
        GivenRanking(Job("nightly", 1234, 56, total: 1_330_799));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void AClosedPanelReadsNothing()
    {
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=history-jobs-toggle]").GetAttribute("aria-expanded").Should().Be("false"));
        page.Find("#history-jobs").HasAttribute("hidden").Should().BeTrue();
        page.FindAll("[data-testid=job-ranking]").Should().BeEmpty();
        Asked().Should().BeEmpty();
    }

    [Test]
    public void ThePanelOpensUnderTheChartAndIsRemembered()
    {
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForElement("[data-testid=history-jobs-toggle]").Click();
        page.FindAll(".qz-figures-toggles > button").Should().HaveCount(2, "what folds under the figures stands together");

        page.WaitForAssertion(() => Cells(page).Should().Equal("DummyGroup.nightly", "1,234", "56", "1.08 s", "10 ms", "22 min 10 s"));
        page.Find("[data-testid=history-jobs-toggle]").GetAttribute("aria-expanded").Should().Be("true");
        context.Invoked("quartzDashboardPrefs.set").Should().ContainSingle().Which.Arguments.Should().Equal("qz_history_jobs", "1");
        page.Markup.IndexOf("id=\"history-chart\"", StringComparison.Ordinal).Should().BeLessThan(page.Markup.IndexOf("id=\"history-jobs\"", StringComparison.Ordinal));
        page.Find("[data-qz-main]").ClassList.Should().Contain("qz-history-scroll", "the listing stays the page's main content");

        page.Find("[data-testid=history-jobs-toggle]").Click();
        page.WaitForAssertion(() => page.FindAll("[data-testid=job-ranking]").Should().BeEmpty());
        context.Invoked("quartzDashboardPrefs.set").Last().Arguments.Should().Equal("qz_history_jobs", "0");
    }

    [Test]
    public void ABrowserThatOpenedThePanelIsSentItOpen()
    {
        using DashboardComponentContext returning = new(requestCookies: "qz_history_jobs=1");

        returning.SchedulerState.HistoryJobsOpen.Should().BeTrue();
        returning.SchedulerState.DisplayPreferences.HistoryJobsOpen.Should().BeTrue("the circuit is handed what the prerender painted");
    }

    /// <summary>The listing is read every second; the ranking only with the figures, every thirty.</summary>
    [Test]
    public void AnOpenPanelReadsOncePerIntervalOfTheFigures()
    {
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => Asked().Should().ContainSingle());

        for (int second = 1; second < 30; second++)
        {
            int listed = Listed();
            context.Clock.Advance(TimeSpan.FromSeconds(1));
            page.WaitForAssertion(() => Listed().Should().BeGreaterThan(listed));
        }

        Asked().Should().ContainSingle("the listing was read again twenty-nine times, and the figures were not");

        context.Clock.Advance(TimeSpan.FromSeconds(1));
        page.WaitForAssertion(() => Asked().Should().HaveCount(2, "the figures were read again, and the ranking with them"));
    }

    [Test]
    public void ThePanelRanksWhatTheFiltersListAndReadsAgainWhenOneChanges()
    {
        context.SchedulerState.HistoryJobsOpen = true;
        context.Navigate("/quartz/history?job=night&trigger=midnight&node=node-b&outcome=failed&jobGroup=billing&jobName=nightly&result=failed&window=24h");
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => Asked().Should().ContainSingle());
        JobExecutionStatisticsQuery query = Asked()[0];
        query.SchedulerName.Should().Be(TestData.SchedulerName);
        query.SchedulerInstanceId.Should().Be("node-b");
        query.JobContains.Should().Be("night");
        query.TriggerContains.Should().Be("midnight");
        query.FailedFinally.Should().BeTrue();
        query.Job.Should().Be(new JobKey("nightly", "billing"));
        query.Results.Should().Equal(JobRunResult.Failed);
        query.FiredFrom.Should().Be(new DateTimeOffset(2026, 10, 4, 14, 0, 0, TimeSpan.Zero), "the window starts where the figures' does");
        query.Order.Should().Be(JobExecutionStatisticsOrder.MostFailures);
        query.Take.Should().Be(10);

        page.Find("[data-testid=history-window-filter]").Change("7d");

        page.WaitForAssertion(() => Asked().Should().HaveCount(2, "a new window is read at once"));
        Asked()[1].FiredFrom.Should().BeBefore(query.FiredFrom!.Value);
    }

    [Test]
    public void ChoosingTheOtherOrderReadsItOnce()
    {
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForElement("[data-testid=job-ranking-LongestTotalDuration]").Click();

        page.WaitForAssertion(() => Asked().Select(query => query.Order).Should().Equal(
            JobExecutionStatisticsOrder.MostFailures, JobExecutionStatisticsOrder.LongestTotalDuration));
        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-LongestTotalDuration]").GetAttribute("aria-pressed").Should().Be("true"));
        page.Find("[data-testid=job-ranking-MostFailures]").GetAttribute("aria-pressed").Should().Be("false");

        page.Find("[data-testid=job-ranking-LongestTotalDuration]").Click();
        page.WaitForAssertion(() => Asked().Should().HaveCount(2, "the order it has is not read again"));
    }

    [Test]
    public void AJobLinksToHistoryNarrowedToItAndKeepsTheOtherFilters()
    {
        GivenRanking(Job("night & day", 2, 1, total: 5));
        context.SchedulerState.HistoryJobsOpen = true;
        context.Navigate("/quartz/history?page=3&trigger=midnight&result=failed&window=24h");
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-table] a").GetAttribute("href").Should().Be(
            "quartz/history?trigger=midnight&result=failed&window=24h&jobGroup=DummyGroup&jobName=night%20%26%20day",
            "the listing starts at its first page again"));
    }

    [Test]
    public void AnEmptyRankingSaysWhatThereIsNoneOf()
    {
        GivenRanking();
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-empty]").TextContent.Should().Be("No failed run here."));

        page.Find("[data-testid=job-ranking-LongestTotalDuration]").Click();
        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-empty]").TextContent.Should().Be("No runs here."));
    }

    [Test]
    public void ARankingOverTheNewestRunsOnlySaysSo()
    {
        A.CallTo(() => context.Api.QueryJobExecutionStatistics(A<JobExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(new JobExecutionStatistics { Jobs = [Job("nightly", 2, 1, total: 5)], Truncated = true });
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-truncated]").TextContent.Should().Contain("newest 10,000 runs only"));
    }

    /// <summary>A source that counts and cannot rank, as a host from 4.4 to 4.10: the table and the choice are left out.</summary>
    [Test]
    public void ASourceThatCannotRankSaysSoInPlaceOfTheTable()
    {
        A.CallTo(() => context.Api.QueryJobExecutionStatistics(A<JobExecutionStatisticsQuery>._, A<CancellationToken>._)).CallsBaseMethod();
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-unsupported]").TextContent.Should().Contain("cannot rank jobs"));
        page.FindAll("[data-testid=job-ranking-table]").Should().BeEmpty();
        page.FindAll("[data-testid=job-ranking-MostFailures]").Should().BeEmpty("there is no order to choose");
        page.Figure("runs").Should().Be("4", "the figures and the listing are unaffected");
    }

    [Test]
    public void ARankingThatFailsIsReadAgainWithTheFigures()
    {
        A.CallTo(() => context.Api.QueryJobExecutionStatistics(A<JobExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the database is away")).Once();
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Find("[data-testid=job-ranking-failed]").TextContent.Should().Contain("the database is away"));

        context.Clock.Advance(TimeSpan.FromSeconds(30));

        page.WaitForAssertion(() => page.FindAll("[data-testid=job-ranking-table]").Should().ContainSingle());
        page.FindAll("[data-testid=job-ranking-failed]").Should().BeEmpty();
    }

    /// <summary>The figures fall back to the page's rows with these filters, and the ranking goes with them.</summary>
    [TestCase("origin=manual")]
    [TestCase("exceptionType=System.TimeoutException")]
    [TestCase("items=failed")]
    public void AFilterTheQueryDoesNotHaveLeavesThePanelOut(string filter)
    {
        context.SchedulerState.HistoryJobsOpen = true;
        context.Navigate("/quartz/history?" + filter);
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("the rows on this page"));
        page.FindAll("[data-testid=history-jobs-toggle]").Should().BeEmpty();
        page.FindAll("[data-testid=job-ranking]").Should().BeEmpty();
        Asked().Should().BeEmpty();
    }

    /// <summary>An answer that arrives after a later read's is of an order no longer chosen, and is dropped.</summary>
    [Test]
    public async Task AnAnswerThatWasOvertakenIsDropped()
    {
        TaskCompletionSource<JobExecutionStatistics> slow = new();
        A.CallTo(() => context.Api.QueryJobExecutionStatistics(
                A<JobExecutionStatisticsQuery>.That.Matches(query => query.Order == JobExecutionStatisticsOrder.MostFailures), A<CancellationToken>._))
            .Returns(new ValueTask<JobExecutionStatistics>(slow.Task));
        context.SchedulerState.HistoryJobsOpen = true;
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForElement("[data-testid=job-ranking-loading]");

        page.Find("[data-testid=job-ranking-LongestTotalDuration]").Click();
        page.WaitForAssertion(() => Cells(page)[0].Should().Be("DummyGroup.nightly"));

        await page.InvokeAsync(() => slow.SetResult(new JobExecutionStatistics { Jobs = [Job("overtaken", 1, 1, total: 1)] }));

        page.WaitForAssertion(() => Cells(page)[0].Should().Be("DummyGroup.nightly"));
    }

    private static List<string> Cells(IRenderedComponent<History> page)
    {
        return page.FindAll("[data-testid=job-ranking-table] tbody td").Select(cell => cell.TextContent.Trim().Replace(DisplayValueHelper.NoBreakSpace, ' ')).ToList();
    }

    private List<JobExecutionStatisticsQuery> Asked()
    {
        return Fake.GetCalls(context.Api)
            .Where(call => call.Method.Name == nameof(IQuartzApiClient.QueryJobExecutionStatistics))
            .Select(call => call.GetArgument<JobExecutionStatisticsQuery>(0)!)
            .ToList();
    }

    private int Listed() => Fake.GetCalls(context.Api).Count(call => call.Method.Name == nameof(IQuartzApiClient.QueryExecutions));

    private void GivenRanking(params JobExecutionStatisticsEntry[] jobs)
    {
        A.CallTo(() => context.Api.QueryJobExecutionStatistics(A<JobExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(new JobExecutionStatistics { Jobs = [.. jobs] });
    }

    private static JobExecutionStatisticsEntry Job(string name, long runs, long failed, int total) => new(new JobKey(name, "DummyGroup"))
    {
        RunCount = runs,
        FailedCount = failed,
        TotalDuration = TimeSpan.FromMilliseconds(total),
        MaxDuration = TimeSpan.FromMilliseconds(10)
    };
}
