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

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A range of fire times: the chart's columns link to theirs, History shows the one its address names, and the reader
/// goes back from it.
/// </summary>
public class RunRangeTest
{
    /// <summary>14:00 on the clock <see cref="DashboardComponentContext" /> holds the pages to, which reads 14:23.</summary>
    private static readonly DateTimeOffset TwoOClock = new(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ElevenOClock = TwoOClock.AddHours(-3);

    private static readonly DateTimeOffset Noon = TwoOClock.AddHours(-2);

    private const string Eleven = "2026-10-05T11%3A00%3A00.0000000%2B00%3A00";

    private const string Twelve = "2026-10-05T12%3A00%3A00.0000000%2B00%3A00";

    private const string RangeInAddress = "from=" + Eleven + "&before=" + Twelve;

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [TestCase(5, 1)]
    [TestCase(60, 1)]
    [TestCase(6 * 60, 5)]
    [TestCase(24 * 60, 60)]
    [TestCase(7 * 24 * 60, 6 * 60)]
    [TestCase(100 * 24 * 60, 24 * 60)]
    public void ARangeIsChartedInTheSmallestBucketThatKeepsItToSeventyTwoColumns(int minutes, int bucketMinutes)
    {
        RunStatisticsWindow range = RunStatisticsWindow.Between(ElevenOClock, ElevenOClock.AddMinutes(minutes));

        range.BucketSize.Should().Be(TimeSpan.FromMinutes(bucketMinutes));
        range.IsRange.Should().BeTrue();
        range.Start.Should().Be(ElevenOClock);
        range.End.Should().Be(ElevenOClock.AddMinutes(minutes));
        range.Span.Should().BeNull();
        new[] { range.Key, range.Label, range.Scope }.Should().AllBe(string.Empty);
        range.From(TwoOClock).Should().Be(ElevenOClock, "a range does not move with the clock");
    }

    [TestCase("2026-10-05T11:00:00.0000000+00:00", "2026-10-05T12:00:00.0000000+00:00")]
    [TestCase("2026-10-05T13:00:00+02:00", "2026-10-05T12:00:00Z")]
    public void BothEndsInIso8601GiveARange(string from, string before)
    {
        RunStatisticsWindow range = RunStatisticsWindow.Parse("24h", from, before);

        range.Start.Should().Be(ElevenOClock);
        range.End.Should().Be(Noon);
    }

    [TestCase("2026-10-05T11:00:00Z", null)]
    [TestCase(null, "2026-10-05T12:00:00Z")]
    [TestCase("yesterday", "2026-10-05T12:00:00Z")]
    [TestCase("2026-10-05T11:00:00", "2026-10-05T12:00:00Z")]
    [TestCase("2026-10-05T12:00:00Z", "2026-10-05T12:00:00Z")]
    [TestCase("2026-10-05T12:00:00Z", "2026-10-05T11:00:00Z")]
    public void AnythingElseIsTheWindowTheKeyNames(string? from, string? before)
    {
        RunStatisticsWindow.Parse("24h", from, before).Should().BeSameAs(RunStatisticsWindow.LastDay);
    }

    [Test]
    public void HistoryOpenedWithARangeAsksForItAndSaysIt()
    {
        GivenHistory(rows: 1);
        context.SchedulerState.HistoryChartOpen = true;

        IRenderedComponent<History> page = Open("history?" + RangeInAddress);

        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.QueryExecutions(
                    A<DashboardHistoryQuery>.That.Matches(query => query.FiredFrom == ElevenOClock && query.FiredBefore == Noon),
                    A<CancellationToken>._))
                .MustHaveHappened();
            A.CallTo(() => context.Api.QueryExecutionStatistics(
                    A<ExecutionStatisticsQuery>.That.Matches(query =>
                        query.FiredFrom == ElevenOClock && query.FiredBefore == Noon && query.BucketSize == TimeSpan.FromMinutes(1)),
                    A<CancellationToken>._))
                .MustHaveHappened();

            page.Find("[data-testid=history-range]").TextContent.Should().Contain("Fired between").And.Contain("2026-10-05 11:00 – 12:00");
            page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("2026-10-05 11:00 – 12:00");
            page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Be("read 14:23:00", "not the range's end");
            page.Markup.Should().Contain("Window: 2026-10-05 11:00 – 12:00");
        });

        IElement select = page.Find("[data-testid=history-window-filter]");
        select.GetAttribute("value").Should().Be("range");
        IElement chosen = select.QuerySelector("option[value=range]")!;
        chosen.TextContent.Should().Be("Chosen range");
    }

    [Test]
    public void TheRangeIsSaidInTheSelectedTimeZoneWithDatesAndSecondsWhereItNeedsThem()
    {
        GivenHistory(rows: 1);
        context.SchedulerState.SelectedTimeZoneId = "Asia/Kathmandu";

        // 11:00 UTC is 16:45 in Kathmandu, and 19:00:30 UTC is 00:45:30 the next day.
        IRenderedComponent<History> page = Open("history?from=" + Eleven + "&before=2026-10-05T19%3A00%3A30Z");

        page.WaitForAssertion(() => page.Find("[data-testid=history-range]").TextContent.Should()
            .Contain("2026-10-05 16:45:00 – 2026-10-06 00:45:30"));
    }

    /// <summary>Helsinki puts its clocks back at 04:00 on 25 October 2026, so 03:00 comes twice.</summary>
    [Test]
    public void ARangeOverTheRepeatedHourSaysTheOffsets()
    {
        GivenHistory(rows: 1);
        context.SchedulerState.SelectedTimeZoneId = "Europe/Helsinki";

        IRenderedComponent<History> page = Open("history?from=2026-10-25T00%3A00%3A00Z&before=2026-10-25T01%3A00%3A00Z");

        page.WaitForAssertion(() => page.Find("[data-testid=history-range]").TextContent.Should()
            .Contain("2026-10-25 03:00 +03:00 – 03:00 +02:00"));
    }

    [Test]
    public void AnyTimeLeavesTheRange()
    {
        GivenHistory(rows: 1);
        IRenderedComponent<History> page = Open("history?job=night&" + RangeInAddress);
        page.WaitForAssertion(() => page.Find("[data-testid=history-range-clear]").TextContent.Should().Be("Any time"));
        Fake.ClearRecordedCalls(context.Api);

        page.Find("[data-testid=history-range-clear]").Click();

        page.WaitForAssertion(() =>
        {
            context.CurrentUri.Should().EndWith("/quartz/history?job=night");
            ShouldHaveAskedForAnyTime();
            page.FindAll("[data-testid=history-range]").Should().BeEmpty();
            page.FindAll("[data-testid=history-window-filter] option").Should().HaveCount(RunStatisticsWindow.Offered.Length);
        });
    }

    [Test]
    public void ChoosingAnotherWindowLeavesTheRange()
    {
        GivenHistory(rows: 1);
        IRenderedComponent<History> page = Open("history?" + RangeInAddress);
        page.WaitForAssertion(() => page.Find("[data-testid=history-range]"));

        page.Find("[data-testid=history-window-filter]").Change("7d");

        page.WaitForAssertion(() =>
        {
            context.CurrentUri.Should().EndWith("/quartz/history?window=7d");
            page.FindAll("[data-testid=history-range]").Should().BeEmpty();
        });
    }

    [Test]
    public void ClearLeavesTheRange()
    {
        GivenHistory(rows: 1);
        IRenderedComponent<History> page = Open("history?" + RangeInAddress);
        page.WaitForAssertion(() => page.Find("[data-testid=history-range]"));
        Fake.ClearRecordedCalls(context.Api);

        page.Find(".qz-filter-clear").Click();

        page.WaitForAssertion(() =>
        {
            context.CurrentUri.Should().EndWith("/quartz/history");
            ShouldHaveAskedForAnyTime();
            page.FindAll("[data-testid=history-range]").Should().BeEmpty();
        });
    }

    [Test]
    public void AnotherFilterKeepsTheRange()
    {
        GivenHistory(rows: 1);
        IRenderedComponent<History> page = Open("history?" + RangeInAddress);
        page.WaitForAssertion(() => page.Find("[data-testid=history-range]"));

        page.Find("#history-result-failed").Change(true);

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?result=failed&" + RangeInAddress));
    }

    [Test]
    public async Task AnotherPageKeepsTheRange()
    {
        GivenHistory(rows: 60);
        IRenderedComponent<History> page = Open("history?" + RangeInAddress);
        page.WaitForAssertion(() => page.FindComponent<Pagination>());
        IRenderedComponent<Pagination> pager = page.FindComponent<Pagination>();

        await page.InvokeAsync(() => pager.Instance.OnPageChanged.InvokeAsync(2));

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("/quartz/history?page=2&" + RangeInAddress));
    }

    /// <summary>The ranking counts the runs the figures count: from the range's own start, not its first column's, to its end.</summary>
    [Test]
    public void TheRankingOfJobsKeepsToTheRange()
    {
        GivenHistory(rows: 1);
        context.SchedulerState.HistoryJobsOpen = true;

        IRenderedComponent<History> page = Open("history?from=2026-10-05T11%3A00%3A30Z&before=" + Twelve);

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryJobExecutionStatistics(
                A<JobExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == ElevenOClock.AddSeconds(30) && query.FiredBefore == Noon),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>A second range is another question, though a range has no key of its own to tell it by.</summary>
    [Test]
    public void AnotherRangeReadsTheStatisticsAtOnce()
    {
        GivenHistory(rows: 1);
        IRenderedComponent<History> page = Open("history?" + RangeInAddress);
        page.WaitForAssertion(() => page.Find("[data-testid=history-range]"));

        context.Navigate("/quartz/history?from=" + Twelve + "&before=2026-10-05T13%3A00%3A00Z");

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == Noon), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>A host older than 4.4 cannot narrow by fire time, so the page says so, as it does for a window.</summary>
    [Test]
    public void AHostThatCannotNarrowByFireTimeRefusesTheRange()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("The host is too old."));

        IRenderedComponent<History> page = Open("history?" + RangeInAddress);

        page.WaitForAssertion(() => page.Find("[data-testid=history-filter-unsupported]").TextContent.Should().Contain("The host is too old."));
    }

    [Test]
    public void AColumnOnHistoryLinksToItsRunsWithEveryFilterApplied()
    {
        GivenHistory(rows: 60);
        context.SchedulerState.HistoryChartOpen = true;

        IRenderedComponent<History> page = Open("history?page=2&job=night&jobGroup=billing&jobName=nightly&result=failed&window=24h");

        string expected = "quartz/history?job=night&jobGroup=billing&jobName=nightly&result=failed&" + RangeInAddress;
        page.WaitForAssertion(() => page.Find("[data-testid=run-statistics-bucket]").GetAttribute("href").Should().Be(expected));
        page.Find("[data-testid=run-statistics-duration-bucket]").GetAttribute("href").Should().Be(expected);
    }

    [Test]
    public void AColumnOnJobDetailLinksToTheJobsRuns()
    {
        IRenderedComponent<JobDetail> page = OpenJobDetail();

        page.WaitForAssertion(() => page.Find("[data-testid=run-statistics-bucket]").GetAttribute("href").Should()
            .Be("quartz/history?jobGroup=billing&jobName=release-stale&" + RangeInAddress));
    }

    /// <summary>
    /// The chart stays on screen while another scheduler is read, and a column that takes the focus draws it again.
    /// </summary>
    [Test]
    public void AColumnOnJobDetailTakesTheFocusWhileAnotherSchedulerIsRead()
    {
        IRenderedComponent<JobDetail> page = OpenJobDetail();
        page.WaitForElement("[data-testid=run-statistics-bucket]");
        A.CallTo(() => context.Api.GetJobDetail("reports", A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<JobDetailDto>(new TaskCompletionSource<JobDetailDto>().Task));
        context.SchedulerState.AvailableSchedulers = [TestData.Dashboard.SchedulerHeader(), TestData.Dashboard.SchedulerHeader("reports")];

        context.SchedulerState.ActiveSchedulerName = "reports";
        page.WaitForAssertion(() => A.CallTo(() => context.Api.GetJobDetail("reports", A<JobKeyDto>._, A<CancellationToken>._)).MustHaveHappened());
        Action focus = () => page.Find("[data-testid=run-statistics-bucket]").Focus();

        focus.Should().NotThrow("the page has let the figures go, and the chart has not");
    }

    private IRenderedComponent<JobDetail> OpenJobDetail()
    {
        GivenHistory(rows: 0);
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new JobDetailDto(
                "release-stale",
                "billing",
                "Quartz.Tests.AspNetCore.Support.DummyJob",
                "Releases stale reservations",
                Durable: true,
                RequestsRecovery: false,
                ConcurrentExecutionDisallowed: false,
                PersistJobDataAfterExecution: false,
                JobDataMap: new JobDataMap()));
        A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new List<TriggerHeaderDto>());

        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
    }

    [Test]
    public void AColumnOnTheOverviewLinksToItsRuns()
    {
        GivenHistory(rows: 0);
        A.CallTo(() => context.Api.QueryTriggers(A<string>._, A<DashboardTriggerQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeaderDto>([], HasMore: false, TotalCount: 0));

        IRenderedComponent<NeedsAttention> panel = context.Render<NeedsAttention>(parameters => parameters
            .Add(x => x.SchedulerName, TestData.SchedulerName));

        panel.WaitForAssertion(() => panel.Find("[data-testid=run-statistics-bucket]").GetAttribute("href").Should()
            .Be("quartz/history?" + RangeInAddress));
    }

    [Test]
    public void AChartThatLinksNowhereDrawsMarksAndNoLinks()
    {
        IRenderedComponent<RunStatisticsChart> chart = RenderChart(linked: false);

        chart.FindAll("a").Should().BeEmpty();
        chart.FindAll("[data-testid=run-statistics-bucket]").Should()
            .OnlyContain(column => column.LocalName == "div" && column.GetAttribute("role") == "img");
        chart.FindAll("[data-testid=run-statistics-duration-bucket]").Should()
            .OnlyContain(column => column.LocalName == "div" && column.GetAttribute("aria-hidden") == null && column.GetAttribute("tabindex") == null);
        chart.Find("#run-statistics-runs-desc").TextContent.Should().EndWith("move from column to column.");
    }

    [Test]
    public void ALinkedColumnIsALinkTheKeysStillMoveAlong()
    {
        IRenderedComponent<RunStatisticsChart> chart = RenderChart(linked: true);

        chart.FindAll("[data-testid=run-statistics-bucket]").Should().OnlyContain(column =>
            column.LocalName == "a" && column.GetAttribute("role") == null && column.GetAttribute("aria-label")!.Contains(" runs: "));
        chart.FindAll("[data-testid=run-statistics-bucket]").Select(column => column.GetAttribute("href")).Should()
            .Equal(["runs/11", "runs/12"]);
        chart.FindAll("[data-testid=run-statistics-duration-bucket]").Select(column => column.GetAttribute("href")).Should()
            .Equal(["runs/11", "runs/12"]);
        chart.FindAll("[data-testid=run-statistics-duration-bucket]").Should()
            .OnlyContain(column => column.GetAttribute("tabindex") == "-1" && column.GetAttribute("aria-hidden") == "true",
                "the runs panel's links say the same");
        chart.Find("#run-statistics-runs-desc").TextContent.Should().EndWith("move from column to column. Enter opens the runs of a column.");
        TabStops(chart).Should().Equal(["0", "-1"]);

        Press(chart, 0, "ArrowRight");
        chart.WaitForAssertion(() => TabStops(chart).Should().Equal(["-1", "0"]));
        context.JSInterop.VerifyFocusAsyncInvoke();

        Press(chart, 1, "Home");
        chart.WaitForAssertion(() => TabStops(chart).Should().Equal(["0", "-1"]));

        Press(chart, 0, "End");
        chart.WaitForAssertion(() => TabStops(chart).Should().Equal(["-1", "0"]));

        Press(chart, 1, "ArrowLeft");
        chart.WaitForAssertion(() => TabStops(chart).Should().Equal(["0", "-1"]));

        Press(chart, 0, "Escape");
        chart.WaitForAssertion(() => chart.FindAll(".qz-run-chart-bucket-quiet").Should().ContainSingle());

        File.ReadAllText(HistoryPageTest.DashboardStylesheet()).Should().MatchRegex(
            @"a\.qz-run-chart-bucket,\s*a\.qz-run-chart-bucket:visited,\s*a\.qz-run-chart-bucket:hover \{\s*color: inherit;\s*text-decoration: none;\s*cursor: pointer;");
    }

    private static IEnumerable<string?> TabStops(IRenderedComponent<RunStatisticsChart> chart)
    {
        return chart.FindAll("[data-testid=run-statistics-bucket]").Select(column => column.GetAttribute("tabindex"));
    }

    private static void Press(IRenderedComponent<RunStatisticsChart> chart, int column, string key)
    {
        chart.FindAll("[data-testid=run-statistics-bucket]")[column].KeyDown(new KeyboardEventArgs { Key = key });
    }

    private IRenderedComponent<RunStatisticsChart> RenderChart(bool linked)
    {
        ExecutionStatistics statistics = new()
        {
            BucketSize = TimeSpan.FromHours(1),
            Buckets = [Bucket(ElevenOClock), Bucket(Noon)]
        };

        return context.Render<RunStatisticsChart>(parameters =>
        {
            parameters
                .Add(x => x.Statistics, statistics)
                .Add(x => x.Before, TwoOClock)
                .Add(x => x.Scope, "last 24 hours");

            if (linked)
            {
                parameters.Add(x => x.BucketHref, bucket => "runs/" + bucket.StartUtc.Hour.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        });
    }

    private IRenderedComponent<History> Open(string address)
    {
        context.Navigate("/quartz/" + address);
        return context.Render<History>();
    }

    private void ShouldHaveAskedForAnyTime()
    {
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.FiredFrom == null && query.FiredBefore == null),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null && query.FiredBefore == null),
                A<CancellationToken>._))
            .MustHaveHappened();
        A.CallTo(() => context.Api.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(query => query.FiredFrom != null || query.FiredBefore != null),
                A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    /// <summary>A listing of one row out of <paramref name="rows" />, and a run in the hour from 11:00.</summary>
    private void GivenHistory(int rows)
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>(
                [TestData.Dashboard.HistoryEntry(TimeSpan.FromMilliseconds(100), succeeded: true)], rows));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(new ExecutionStatistics { BucketSize = TimeSpan.FromHours(1), Buckets = [Bucket(ElevenOClock)] });
    }

    private static ExecutionStatisticsBucket Bucket(DateTimeOffset start) => new(start) { SucceededCount = 1 };
}
