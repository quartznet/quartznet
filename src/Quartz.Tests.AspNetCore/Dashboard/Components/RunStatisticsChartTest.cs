using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The run chart, and the History and Job Detail pages that read it: what it draws, what it says when
/// there is nothing to draw, and which filters it is read with.
/// </summary>
public class RunStatisticsChartTest
{
    /// <summary>14:00 on the clock <see cref="DashboardComponentContext" /> holds the pages to, which reads 14:23.</summary>
    private static readonly DateTimeOffset TwoOClock = new(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Midnight = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A day more than three days back, so a whole history that starts on it is charted by the day.</summary>
    private static readonly DateTimeOffset LongAgo = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);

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

    [Test]
    public void EachBucketIsAColumnStackedByResultWithTheDurationsBeneath()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(
                Bucket(TwoOClock.AddHours(-3), succeeded: 40, failed: 2, p50: 120, p95: 450, max: 900),
                Bucket(TwoOClock.AddHours(-2), succeeded: 10, skipped: 5, cancelled: 1, p50: 80, p95: 200, max: 210),
                Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 100, max: 100)))
            .Add(x => x.From, TwoOClock.AddHours(-3))
            .Add(x => x.Before, TwoOClock.AddMinutes(23))
            .Add(x => x.Scope, "last 24 hours"));

        IReadOnlyList<IElement> buckets = chart.FindAll("[data-testid=run-statistics-bucket]");
        buckets.Select(bucket => bucket.GetAttribute("data-start")).Should().Equal(
            ["2026-10-05T11:00:00.0000000+00:00", "2026-10-05T12:00:00.0000000+00:00", "2026-10-05T14:00:00.0000000+00:00"]);
        buckets.Select(bucket => bucket.GetAttribute("data-runs")).Should().Equal(["42", "16", "3"]);

        buckets[0].QuerySelectorAll("[data-testid=run-statistics-segment]").Select(segment => segment.GetAttribute("data-result"))
            .Should().Equal(["Failed", "Succeeded"], "a column stacks failures from the baseline up, and leaves out a result with no run");
        buckets[1].QuerySelectorAll("[data-testid=run-statistics-segment]").Select(segment => segment.GetAttribute("data-result"))
            .Should().Equal(["Cancelled", "Skipped", "Succeeded"]);
        buckets[0].GetAttribute("aria-label").Should().Be(
            "2026-10-05 11:00 · 42 runs: 40 succeeded, 2 failed · median 120 ms, 95th percentile 450 ms, longest 900 ms",
            "a column's name leads with the values");

        IElement runs = chart.Find("[data-testid=run-statistics-runs]");
        runs.GetAttribute("role").Should().Be("group", "its columns are marks a keyboard reaches, which an image's children cannot be");
        runs.GetAttribute("aria-labelledby").Should().Be("run-statistics-runs-title", "the group's name is short");
        runs.GetAttribute("aria-describedby").Should().Be("run-statistics-runs-desc", "and the long account of it a description");
        runs.QuerySelectorAll("[data-testid=run-statistics-label]").Should().OnlyContain(label => label.GetAttribute("aria-hidden") == "true",
            "the axis labels are for the eye; read out, they were \"Runs 0 30 60\" before every column");
        chart.Find("#run-statistics-runs-title").TextContent.Should().Be("Runs per hour, by result");
        chart.Find("#run-statistics-runs-desc").TextContent.Should().StartWith("61 runs from 2026-10-05 11:00: 53 succeeded, 5 skipped, 1 cancelled, 2 failed.");
        chart.Find("#run-statistics-durations-desc").TextContent.Should().Contain("The 95th percentile was highest, 450 ms");

        chart.FindAll("path[data-testid=run-statistics-p95]").Should().ContainSingle(
            "11:00 and 12:00 are neighbours and are joined by a line");
        chart.FindAll("span.qz-run-chart-dot[data-testid=run-statistics-p95]").Should().ContainSingle(
            "13:00 holds no run, so 14:00 stands alone as a dot rather than being joined across the gap");

        chart.FindAll("[data-testid=run-statistics-table] tbody tr").Should().HaveCount(3, "every bucket is in the table too");
        chart.Find("[data-testid=run-statistics-summary]").TextContent.Should().Be("61 runs · 95.1 % succeeded · 2 failed · last 24 hours");
        chart.FindAll("[data-testid=run-statistics-truncated]").Should().BeEmpty();
    }

    [Test]
    public void AWindowWithNoRunSaysSoRatherThanDrawingEmptyAxes()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly())
            .Add(x => x.Before, TwoOClock)
            .Add(x => x.Scope, "last hour"));

        chart.Find("[data-testid=run-statistics-empty]").TextContent.Should().Be("No runs recorded (last hour).");
        chart.FindAll("[data-testid=run-statistics-runs], [data-testid=run-statistics-durations], svg").Should().BeEmpty();
    }

    /// <summary>
    /// The labels are HTML at the page's font size, the plots are as tall in pixels at any width, and only the
    /// time axis is laid out in percentages, so a wide page widens the chart without enlarging it (#4282).
    /// </summary>
    [Test]
    public void TheLabelsAreHtmlAndThePlotsKeepTheirHeightAtAnyWidth()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(
                Bucket(TwoOClock.AddHours(-3), succeeded: 40, failed: 2, p50: 120, p95: 450, max: 900),
                Bucket(TwoOClock.AddHours(-2), succeeded: 10, skipped: 5, cancelled: 1, p50: 80, p95: 200, max: 210),
                Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 100, max: 100)))
            .Add(x => x.From, TwoOClock.AddHours(-3))
            .Add(x => x.Before, TwoOClock.AddMinutes(23))
            .Add(x => x.Scope, "last 24 hours"));

        IReadOnlyList<IElement> labels = chart.FindAll("[data-testid=run-statistics-label]");
        labels.Select(label => label.TextContent).Should().Equal(
            ["Runs", "0", "30", "60", "Duration", "0", "300 ms", "600 ms", "11:00", "12:00", "13:00", "14:00"]);
        labels.Should().OnlyContain(label => label.Closest("svg") == null,
            "a label inside a stretched SVG would stretch with it, so every one is HTML");
        chart.FindAll("svg text, svg circle").Should().BeEmpty("text and circles would distort when the plot stretches");

        IElement lines = chart.Find("svg");
        lines.GetAttribute("data-testid").Should().Be("run-statistics-lines", "the duration lines are the only SVG");
        lines.GetAttribute("preserveAspectRatio").Should().Be("none", "the lines stretch across with the time axis");

        chart.FindAll(".qz-run-chart-plot").Select(plot => plot.GetAttribute("style")).Should().Equal(
            ["height: 140px", "height: 92px"], "a plot's height is in pixels, not a share of its width");

        IReadOnlyList<IElement> buckets = chart.FindAll("[data-testid=run-statistics-bucket]");
        buckets.Select(bucket => bucket.QuerySelector(".qz-run-chart-slot")!.GetAttribute("style")).Should().Equal(
            ["left: 0%; width: 100%", "left: 0%; width: 66.67%", "left: 33.33%; width: 66.67%"],
            "11:00 to 14:00 is four slots across, a quarter each, and 13:00 is left empty");
        buckets.Select(bucket => bucket.GetAttribute("style")).Should().Equal(
            ["left: 0%; width: 25%", "left: 25%; width: 37.5%", "left: 62.5%; width: 37.5%"],
            "a column answers a pointer up to halfway to the next, so 12:00 and 14:00 share the empty 13:00 between them");
        chart.FindAll("[data-testid=run-statistics-duration-bucket]").Select(bucket => bucket.GetAttribute("style")).Should().Equal(
            buckets.Select(bucket => bucket.GetAttribute("style")), "a pointer over the lines finds the same columns");
        buckets[0].QuerySelectorAll("[data-testid=run-statistics-segment]").Select(segment => segment.GetAttribute("style")).Should().Equal(
            ["top: 135.33px; height: 4.67px", "top: 42px; height: 91.33px"],
            "two failures of a 60-run axis are 4.67 of 140 pixels, and two pixels of the column show between the results");

        chart.Find("span.qz-run-chart-dot[data-testid=run-statistics-p95]").GetAttribute("style").Should().Be(
            "left: 87.5%; top: 76.67px", "14:00's 100 ms is a sixth of the way up a 600 ms axis, at the centre of the fourth slot");
    }

    /// <summary>
    /// The stylesheet caps a column in pixels, since a cap in the plot's own units would grow with the page,
    /// and keeps the duration lines two pixels wide however far the plot stretches.
    /// </summary>
    [Test]
    public void AColumnIsCappedInPixelsAndTheLinesDoNotThickenWithThePlot()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        css.Should().MatchRegex(@"\.qz-run-chart-bar \{[^}]*width: clamp\(1px, 62%, 24px\);",
            "with three buckets on a 3,000-pixel plot a share of the slot alone would be a column 600 pixels wide");
        css.Should().MatchRegex(@"\.qz-run-chart-line \{[^}]*vector-effect: non-scaling-stroke;");
        css.Should().MatchRegex(@"\.qz-run-chart-tick \{[^}]*font-size: var\(--qz-font-size-xs\);",
            "the labels are the dashboard's rem size, the Timeline's, and follow the browser's font setting");
        css.Should().NotMatchRegex(@"\.qz-run-chart[^{]*\{[^}]*font-size: \d+px",
            "a pixel size would ignore the browser's font setting");
    }

    /// <summary>
    /// Every result is parted from the one under it by two pixels, however small: one run on top of a thousand
    /// failures was drawn two pixels tall and touching them, too short to give up the gap.
    /// </summary>
    [Test]
    public void AResultOfOneRunStillStandsApartFromTheOneUnderIt()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(Bucket(TwoOClock, succeeded: 1, failed: 1000, p50: 10, p95: 10, max: 10)))
            .Add(x => x.Before, TwoOClock.AddMinutes(30))
            .Add(x => x.Scope, "last hour"));

        chart.FindAll("[data-testid=run-statistics-segment]").Select(segment => segment.GetAttribute("style")).Should().Equal(
            ["top: 70px; height: 70px", "top: 66px; height: 2px"],
            "1,000 of a 2,000-run axis is half the plot, and the one success above it is two pixels with two of surface under it");
    }

    /// <summary>
    /// A keyboard reaches the columns: Tab stops once, at the first, and the arrow keys move along them. Each column's
    /// name is its figures, and it shows them as a hover does, values first, every result listed even at zero.
    /// </summary>
    [Test]
    public void EachColumnIsAKeyboardStopThatSaysAndShowsItsFigures()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(
                Bucket(TwoOClock.AddHours(-3), succeeded: 40, failed: 2, p50: 120, p95: 450, max: 900),
                Bucket(TwoOClock.AddHours(-2), succeeded: 10, skipped: 5, cancelled: 1, p50: 80, p95: 200, max: 210),
                Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 100, max: 100)))
            .Add(x => x.From, TwoOClock.AddHours(-3))
            .Add(x => x.Before, TwoOClock.AddMinutes(23))
            .Add(x => x.Scope, "last 24 hours"));

        IReadOnlyList<IElement> buckets = chart.FindAll("[data-testid=run-statistics-bucket]");
        buckets.Select(bucket => bucket.GetAttribute("tabindex")).Should().Equal(["0", "-1", "-1"], "the panel is one tab stop");
        buckets.Should().OnlyContain(bucket => bucket.GetAttribute("role") == "img" && bucket.GetAttribute("aria-label")!.Contains(" runs: "));
        chart.Find("#run-statistics-runs-desc").TextContent.Should().EndWith("The arrow keys, Home and End move from column to column.");
        context.JSInterop.Invocations.Should().Contain(invocation => invocation.Identifier == "quartzDashboardKeys.holdArrowKeys",
            "the keys that move focus along the columns must not scroll the page too");

        IElement tip = buckets[0].QuerySelector(".qz-run-chart-tip")!;
        tip.GetAttribute("aria-hidden").Should().Be("true", "a screen reader has the figures from the column's name");
        tip.QuerySelector(".qz-run-chart-tip-head")!.TextContent.Should().Be("42 runs 2026-10-05 11:00");
        tip.QuerySelectorAll(".qz-run-chart-tip-value").Select(value => value.TextContent).Should().Equal(
            ["40", "0", "0", "2", "120 ms", "450 ms", "900 ms"], "succeeded, skipped, cancelled and failed, then the median, the 95th percentile and the longest");
        tip.QuerySelectorAll(".qz-run-chart-tip-key").Take(4).Select(key => key.GetAttribute("class")).Should().Equal(
            ["qz-run-chart-tip-key qz-run-succeeded", "qz-run-chart-tip-key qz-run-skipped", "qz-run-chart-tip-key qz-run-cancelled", "qz-run-chart-tip-key qz-run-failed"],
            "each result is keyed by its fill, as in the legend");
        buckets[2].ClassList.Should().Contain("qz-run-chart-bucket-late", "the figures of a column in the right half open to its left");
        buckets[0].ClassList.Should().NotContain("qz-run-chart-bucket-late");

        buckets[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });

        chart.WaitForAssertion(() => chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.GetAttribute("tabindex"))
            .Should().Equal(["-1", "0", "-1"], "the tab stop moves with the focus"));
        context.JSInterop.VerifyFocusAsyncInvoke();

        chart.FindAll("[data-testid=run-statistics-bucket]")[1].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowLeft" });
        chart.WaitForAssertion(() => chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.GetAttribute("tabindex"))
            .Should().Equal(["0", "-1", "-1"]));

        chart.FindAll("[data-testid=run-statistics-bucket]")[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowLeft" });
        chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.GetAttribute("tabindex"))
            .Should().Equal(["0", "-1", "-1"], "the first column has none before it");

        chart.FindAll("[data-testid=run-statistics-bucket]")[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "End" });
        chart.WaitForAssertion(() => chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.GetAttribute("tabindex"))
            .Should().Equal(["-1", "-1", "0"], "End goes to the last column"));

        chart.FindAll("[data-testid=run-statistics-bucket]")[2].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Home" });
        chart.WaitForAssertion(() => chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.GetAttribute("tabindex"))
            .Should().Equal(["0", "-1", "-1"], "and Home to the first"));
    }

    /// <summary>
    /// Escape puts a focused column's figures away without moving focus, as a tooltip that covers its neighbours has to
    /// be dismissible (WCAG 1.4.13); they come back when focus or a key moves.
    /// </summary>
    [Test]
    public void EscapePutsAFocusedColumnsFiguresAwayUntilFocusMoves()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(
                Bucket(TwoOClock.AddHours(-1), succeeded: 4, p50: 100, p95: 100, max: 100),
                Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 100, max: 100)))
            .Add(x => x.From, TwoOClock.AddHours(-1))
            .Add(x => x.Before, TwoOClock.AddMinutes(23))
            .Add(x => x.Scope, "last hour"));

        chart.FindAll("[data-testid=run-statistics-bucket]")[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        chart.WaitForAssertion(() => chart.FindAll("[data-testid=run-statistics-bucket]").Select(bucket => bucket.ClassList.Contains("qz-run-chart-bucket-quiet"))
            .Should().Equal([true, false], "the focused column's figures are put away, and it keeps the focus and the tab stop"));
        chart.FindAll("[data-testid=run-statistics-bucket]")[0].GetAttribute("tabindex").Should().Be("0");

        chart.FindAll("[data-testid=run-statistics-bucket]")[0].Focus();
        chart.WaitForAssertion(() => chart.FindAll(".qz-run-chart-bucket-quiet").Should().BeEmpty("focus coming back brings them back"));

        chart.FindAll("[data-testid=run-statistics-bucket]")[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        chart.WaitForAssertion(() => chart.FindAll(".qz-run-chart-bucket-quiet").Should().ContainSingle());
        chart.FindAll("[data-testid=run-statistics-bucket]")[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });
        chart.WaitForAssertion(() => chart.FindAll(".qz-run-chart-bucket-quiet").Should().BeEmpty("the next column shows its figures"));

        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());
        css.Should().MatchRegex(@"\.qz-run-chart-bucket-quiet:focus \.qz-run-chart-tip \{\s*display: none;",
            "the quiet column's figures stay away while it keeps the focus");
        css.IndexOf(".qz-run-chart-bucket-quiet:focus .qz-run-chart-tip", StringComparison.Ordinal).Should().BeGreaterThan(
            css.IndexOf(".qz-run-chart-bucket:focus-visible .qz-run-chart-tip", StringComparison.Ordinal),
            "as specific as the rule that shows them, it comes after it");
    }

    /// <summary>
    /// The figures open beside the bar, which is at most 24 px wide and centred in its slot, not beside the slot: a slot can
    /// be the whole plot, as History's "All retained" is when every run fired this hour, and the figures opened past the
    /// card and scrolled the page sideways. Their width is capped at half the chart less the room beside a centred bar.
    /// </summary>
    [Test]
    public void TheFiguresOpenBesideTheBarSoAWideSlotKeepsThemInTheCard()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, Hourly(Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 100, max: 100)))
            .Add(x => x.Before, TwoOClock.AddMinutes(23))
            .Add(x => x.Scope, "all retained"));

        IElement bucket = chart.Find("[data-testid=run-statistics-bucket]");
        bucket.QuerySelector(".qz-run-chart-slot")!.GetAttribute("style").Should().Be("left: 0%; width: 100%", "one slot is the whole plot");
        bucket.ClassList.Should().NotContain("qz-run-chart-bucket-late", "its centre is the plot's, so its figures open to the right");

        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());
        css.Should().MatchRegex(@"(?m)^\.qz-run-chart-tip \{[^}]*left: calc\(50% \+ 18px\);[^}]*max-width: min\(15rem, calc\(50cqw - 20px\)\);",
            "12 px of half a bar and 6 px of air from the slot's centre");
        css.Should().MatchRegex(@"\.qz-run-chart-bucket-late \.qz-run-chart-tip \{\s*left: auto;\s*right: calc\(50% \+ 18px\);");
    }

    /// <summary>
    /// The gap between two results is painted the colour behind the column, the card's or the hover band's, so no grid
    /// line shows through it; a column a keyboard is on is ringed and shows its figures as a hovered one does.
    /// </summary>
    [Test]
    public void TheGapIsTheColourBehindAndAFocusedColumnShowsItsFiguresInARing()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        css.Should().MatchRegex(@"(?m)^\.qz-run-chart \{\s*--qz-run-chart-gap: var\(--qz-color-surface\);");
        css.Should().MatchRegex(@"\.qz-run-chart-segment \+ \.qz-run-chart-segment \{\s*box-shadow: 0 2px 0 var\(--qz-run-chart-gap\);",
            "every segment that sits on another paints the two pixels under it");
        css.Should().MatchRegex(@"\.qz-run-chart-bucket:hover,\s*\.qz-run-chart-bucket:focus-visible \{\s*--qz-run-chart-gap: var\(--qz-color-surface-hover\);",
            "on the hover band the gap is the band's colour");
        css.Should().MatchRegex(@"\.qz-run-chart-bucket:focus-visible > \.qz-run-chart-slot \{\s*outline: 2px solid var\(--qz-color-focus\);",
            "the ring is on the column's slot");
        css.Should().MatchRegex(@"\.qz-run-chart-bucket:hover \.qz-run-chart-tip,\s*\.qz-run-chart-bucket:focus-visible \.qz-run-chart-tip \{\s*display: block;",
            "a keyboard sees what a pointer does");
    }

    [Test]
    public void NothingIsDrawnWithoutStatistics()
    {
        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, null));

        chart.Markup.Trim().Should().BeEmpty();
    }

    [Test]
    public void AShortCountSaysTheOldestBucketsMayBeShort()
    {
        ExecutionStatistics statistics = Hourly(Bucket(TwoOClock, succeeded: 1, p50: 10, p95: 10, max: 10)) with { Truncated = true };

        IRenderedComponent<RunStatisticsChart> chart = context.Render<RunStatisticsChart>(parameters => parameters
            .Add(x => x.Statistics, statistics)
            .Add(x => x.Before, TwoOClock.AddMinutes(30))
            .Add(x => x.Scope, "all retained"));

        chart.Find("[data-testid=run-statistics-truncated]").TextContent.Should().Contain("newest 10,000 runs only");
    }

    /// <summary>
    /// The History page counts with every filter it lists with, over the window it lists, and its stat cards
    /// say which window they cover.
    /// </summary>
    [Test]
    public void TheHistoryPageChartsWhatItsFiltersList()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 3, failed: 1, p50: 100, p95: 200, max: 250)));

        context.SchedulerState.HistoryChartOpen = true;
        context.Navigate("/quartz/history?job=night&trigger=midnight&node=node-b&outcome=failed&jobGroup=billing&jobName=nightly&result=failed&window=24h");
        IRenderedComponent<History> page = context.Render<History>();

        DateTimeOffset from = TwoOClock.AddHours(-24);
        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.QueryExecutionStatistics(
                    A<ExecutionStatisticsQuery>.That.Matches(query =>
                        query.SchedulerName == TestData.SchedulerName
                        && query.SchedulerInstanceId == "node-b"
                        && query.JobContains == "night"
                        && query.TriggerContains == "midnight"
                        && query.FailedFinally == true
                        && new JobKey("nightly", "billing").Equals(query.Job)
                        && query.Results!.SequenceEqual(new[] { JobRunResult.Failed })
                        && query.FiredFrom == from
                        && query.BucketSize == TimeSpan.FromHours(1)),
                    A<CancellationToken>._))
                .MustHaveHappened();

            A.CallTo(() => context.Api.QueryExecutions(
                    A<DashboardHistoryQuery>.That.Matches(query => query.FiredFrom == from),
                    A<CancellationToken>._))
                .MustHaveHappened();

            page.Find("[data-testid=run-statistics]").Should().NotBeNull();
            page.Figure("runs").Should().Be("4");
            page.Figure("succeeded").Should().Be("75.0 %");
            page.Figure("failed").Should().Be("1");
            page.Figure("longest").Should().Be("250 ms");
            page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("last 24 hours, node-b");
            page.Markup.Should().Contain("Window: last 24 hours");
        });
    }

    [Test]
    public void ChoosingAWindowPutsItInTheUrl()
    {
        GivenOneListedRow();

        IRenderedComponent<History> page = context.Render<History>();
        page.Find("[data-testid=history-window-filter]").Change("7d");

        page.WaitForAssertion(() => context.CurrentUri.Should().EndWith("history?window=7d"));
    }

    /// <summary>
    /// The whole history is charted by the day, unless every run is from the last three days, when it is read
    /// again by the hour.
    /// </summary>
    [Test]
    public void TheWholeHistoryIsChartedByTheHourWhileItIsRecent()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.BucketSize == TimeSpan.FromDays(1)), A<CancellationToken>._))
            .Returns(new ExecutionStatistics { BucketSize = TimeSpan.FromDays(1), Buckets = [Bucket(Midnight, succeeded: 2, p50: 1, p95: 1, max: 1)] });
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.BucketSize == TimeSpan.FromHours(1)), A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock.AddHours(-1), succeeded: 1, p50: 1, p95: 1, max: 1), Bucket(TwoOClock, succeeded: 1, p50: 1, p95: 1, max: 1)));
        context.SchedulerState.HistoryChartOpen = true;

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() =>
        {
            page.FindAll("[data-testid=run-statistics-bucket]").Should().HaveCount(2, "a day's runs are charted hour by hour");
            page.Figure("runs").Should().Be("2");
        });
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .MustHaveHappenedTwiceOrMore();
    }

    [Test]
    public void ASourceThatCannotCountLeavesTheChartOutAndTheCardsOverThePage()
    {
        GivenOneListedRow();

        IRenderedComponent<History> page = context.Render<History>();

        page.FindAll("[data-testid=run-statistics]").Should().BeEmpty();
        page.Figure("succeeded").Should().Be("100.0 %",
            "with nothing to count the window with, the cards are over the rows on the page and say so");
    }

    /// <summary>
    /// The rows are read every second and the statistics every 30, so the line of figures says when they were
    /// read, in the zone the reader chose, and that time moves only when they are read again.
    /// </summary>
    [Test]
    public void TheHistoryPageSaysWhenItReadItsStatisticsAndChangesThatOnlyOnAReRead()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 200, max: 250)));
        context.SchedulerState.SelectedTimeZoneId = "Asia/Kathmandu";

        // One window, so one statistics read is one call.
        context.Navigate("/quartz/history?window=24h");
        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Be(
            "read 20:08:00",
            "14:23 UTC is 20:08 in Kathmandu, five hours and 45 minutes ahead"));
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        context.Clock.Advance(TimeSpan.FromSeconds(1));

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Contain("20:08:00",
            "the rows were read again a second later, and the statistics were not");

        context.Clock.Advance(TimeSpan.FromSeconds(29));

        page.WaitForAssertion(() => page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Contain("20:08:30",
            "30 seconds after the last read, the statistics are read again and say so"));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._)).MustHaveHappenedTwiceExactly();
    }

    /// <summary>
    /// A filter changes what the statistics count, so the page reads them at once rather than at the next 30
    /// seconds, and the time says so.
    /// </summary>
    [Test]
    public void AFilterChangeReadsTheStatisticsAtOnceAndTheTimeSaysSo()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 3, p50: 100, p95: 200, max: 250)));

        context.Navigate("/quartz/history?window=24h");
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Contain("14:23:00"));

        // One tick: the rows are read again and the statistics, a second old, are kept.
        context.Clock.Advance(TimeSpan.FromSeconds(1));
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        page.Find("[data-testid=history-window-filter]").Change("7d");

        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.QueryExecutionStatistics(
                    A<ExecutionStatisticsQuery>.That.Matches(query => query.BucketSize == TimeSpan.FromHours(6)),
                    A<CancellationToken>._))
                .MustHaveHappenedOnceExactly();
            page.Find("[data-testid=history-statistics-read-at]").TextContent.Should().Contain("14:23:01",
                "a second into the 30, the new window is read at once");
        });
    }

    /// <summary>
    /// A source that cannot count runs over time gets the figures over the rows on the page, read with the rows, so
    /// the line names no read time and offers no chart.
    /// </summary>
    [Test]
    public void FiguresOverThePagesRowsNameNoReadTimeAndOfferNoChart()
    {
        GivenOneListedRow();

        IRenderedComponent<History> page = context.Render<History>();

        page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("the rows on this page");
        page.FindAll("[data-testid=history-statistics-read-at]").Should().BeEmpty("figures over the page are read with the rows");
        page.FindAll("[data-testid=history-chart-toggle]").Should().BeEmpty("there is no chart to open");
        page.Find("[data-testid=history-page-summary]").TextContent.Should().Be("Showing 1 row(s) · Total 1 row(s)");
    }

    [Test]
    public void TheJobDetailPageChartsThatJobAndItsWindow()
    {
        GivenJob();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(new ExecutionStatistics { BucketSize = TimeSpan.FromDays(1), Buckets = [Bucket(Midnight, succeeded: 2, p50: 1, p95: 1, max: 1)] });

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.Find("#job-run-statistics").TextContent.Should().Be("Runs over time"));
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => new JobKey("release-stale", "billing").Equals(query.Job) && query.FiredFrom == null),
                A<CancellationToken>._))
            .MustHaveHappened();

        page.Find("[data-testid=job-run-window]").Change("30d");

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query =>
                    new JobKey("release-stale", "billing").Equals(query.Job)
                    && query.FiredFrom == new DateTimeOffset(2026, 9, 5, 0, 0, 0, TimeSpan.Zero)
                    && query.BucketSize == TimeSpan.FromDays(1)),
                A<CancellationToken>._))
            .MustHaveHappened());
    }

    [Test]
    public void TheJobDetailPageLeavesTheChartOutWhereTheSourceCannotCount()
    {
        GivenJob();

        IRenderedComponent<JobDetail> page = context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));

        page.WaitForAssertion(() => page.Markup.Should().Contain("JobDataMap"));
        page.FindAll("[data-testid=run-statistics]").Should().BeEmpty();
    }

    /// <summary>
    /// A read of the Job Detail page that took the window before the reader chose another, and answers after that
    /// window's read, leaves the chosen window's figures: it would otherwise chart the old window under the new one's
    /// name. The selector stays on screen while a Refresh is out.
    /// </summary>
    [Test]
    public async Task AJobDetailReadThatTookTheOldWindowLeavesTheChosenWindowsFigures()
    {
        GivenJob();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .Returns(Daily(Bucket(LongAgo, succeeded: 2)));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom != null), A<CancellationToken>._))
            .Returns(Daily(Bucket(Midnight, succeeded: 7)));
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => Summary(page).Should().StartWith("2 runs "));
        TaskCompletionSource<ExecutionStatistics> refreshesRead = new();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .Returns(new ValueTask<ExecutionStatistics>(refreshesRead.Task));
        Task refreshed = page.Find("[data-testid=refresh]").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());

        page.Find("[data-testid=job-run-window]").Change("30d");
        page.WaitForAssertion(() => Summary(page).Should().StartWith("7 runs "));

        refreshesRead.SetResult(Daily(Bucket(LongAgo, succeeded: 2)));
        await refreshed;

        Summary(page).Should().Be("7 runs · 100.0 % succeeded · 0 failed · last 30 days", "the chart shows the window its selector names");
    }

    /// <summary>
    /// A window's read that answers after the read of a window chosen later is dropped: it would chart the first window
    /// under the second one's name.
    /// </summary>
    [Test]
    public async Task AJobDetailWindowsReadThatAnswersAfterALaterWindowsIsDropped()
    {
        GivenJob();
        TaskCompletionSource<ExecutionStatistics> monthsRead = new();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.BucketSize == TimeSpan.FromDays(1)), A<CancellationToken>._))
            .Returns(Daily(Bucket(LongAgo, succeeded: 2)));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom != null && query.BucketSize == TimeSpan.FromDays(1)), A<CancellationToken>._))
            .Returns(new ValueTask<ExecutionStatistics>(monthsRead.Task));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.BucketSize == TimeSpan.FromHours(6)), A<CancellationToken>._))
            .Returns(new ExecutionStatistics { BucketSize = TimeSpan.FromHours(6), Buckets = [Bucket(Midnight, succeeded: 5)] });
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => Summary(page).Should().StartWith("2 runs "));

        Task monthChosen = page.Find("[data-testid=job-run-window]").ChangeAsync(new ChangeEventArgs { Value = "30d" });
        page.Find("[data-testid=job-run-window]").Change("7d");
        page.WaitForAssertion(() => Summary(page).Should().StartWith("5 runs "));

        monthsRead.SetResult(Daily(Bucket(Midnight, succeeded: 7)));
        await monthChosen;

        Summary(page).Should().Be("5 runs · 100.0 % succeeded · 0 failed · last 7 days", "the chart shows the window its selector names");
    }

    /// <summary>
    /// A window's read that answers after a newer read of the same window is dropped: a Refresh pressed while the window
    /// loads reads it again, and the older figures would leave out the runs between the two.
    /// </summary>
    [Test]
    public async Task AJobDetailWindowsReadThatAnswersAfterARefreshOfTheSameWindowIsDropped()
    {
        GivenJob();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .Returns(Daily(Bucket(LongAgo, succeeded: 2)));
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom != null), A<CancellationToken>._))
            .Returns(Daily(Bucket(Midnight, succeeded: 7)));
        TaskCompletionSource<ExecutionStatistics> monthsRead = new();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom != null), A<CancellationToken>._))
            .Returns(new ValueTask<ExecutionStatistics>(monthsRead.Task)).Once();
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => Summary(page).Should().StartWith("2 runs "));

        Task monthChosen = page.Find("[data-testid=job-run-window]").ChangeAsync(new ChangeEventArgs { Value = "30d" });
        await page.Find("[data-testid=refresh]").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Summary(page).Should().StartWith("7 runs "));

        monthsRead.SetResult(Daily(Bucket(Midnight, succeeded: 3)));
        await monthChosen;

        Summary(page).Should().Be("7 runs · 100.0 % succeeded · 0 failed · last 30 days", "the Refresh read the window after the first read did");
    }

    /// <summary>
    /// A window's read still out as the page moves to another job is dropped when it answers: its figures are the first
    /// job's.
    /// </summary>
    [Test]
    public async Task AJobDetailWindowsReadThatAnswersAfterThePageMovedToAnotherJobIsDropped()
    {
        GivenJob();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom == null), A<CancellationToken>._))
            .Returns(Daily(Bucket(LongAgo, succeeded: 2)));
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => new JobKey("close-books", "billing").Equals(query.Job)), A<CancellationToken>._))
            .Returns(Daily(Bucket(Midnight, succeeded: 4)));
        TaskCompletionSource<ExecutionStatistics> firstJobsMonth = new();
        A.CallTo(() => context.Api.QueryExecutionStatistics(
                A<ExecutionStatisticsQuery>.That.Matches(query => query.FiredFrom != null && new JobKey("release-stale", "billing").Equals(query.Job)),
                A<CancellationToken>._))
            .Returns(new ValueTask<ExecutionStatistics>(firstJobsMonth.Task));
        IRenderedComponent<JobDetail> page = RenderJobDetail();
        page.WaitForAssertion(() => Summary(page).Should().StartWith("2 runs "));

        Task monthChosen = page.Find("[data-testid=job-run-window]").ChangeAsync(new ChangeEventArgs { Value = "30d" });
        page.Render(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "close-books"));
        page.WaitForAssertion(() => Summary(page).Should().StartWith("4 runs "));

        firstJobsMonth.SetResult(Daily(Bucket(Midnight, succeeded: 9)));
        await monthChosen;

        Summary(page).Should().Be("4 runs · 100.0 % succeeded · 0 failed · last 30 days", "the chart shows the job the page is on");
    }

    /// <summary>
    /// The History page leads with its listing (maintainers/dashboard-ui.md): the figures are one line over it, said
    /// once, and nothing as tall as a tile or a chart stands between the filters and the rows until the visitor asks.
    /// </summary>
    [Test]
    public void TheHistoryListingLeadsAndItsFiguresAreOneLine()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 3, failed: 1, p50: 100, p95: 200, max: 250)));

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.Figure("runs").Should().Be("4"));
        page.Figure("succeeded").Should().Be("75.0 %");
        page.Figure("failed").Should().Be("1");
        page.Figure("longest").Should().Be("250 ms");
        page.Find("[data-testid=history-figures-scope]").TextContent.Should().Be("all retained");
        page.Find("[data-qz-main]").ClassList.Should().Contain("qz-history-scroll", "the listing is what the page is for");
        page.FindAll(".qz-stat-card").Should().BeEmpty("a tile repeated what the line says");
        page.FindAll(".qz-run-chart").Should().BeEmpty("the chart is closed until it is asked for");
        page.Find("[data-testid=history-chart-toggle]").GetAttribute("aria-expanded").Should().Be("false");
        page.FindAll("[data-testid=history-filter-summary]").Should().BeEmpty("nothing narrows the listing, so no line lists the defaults");
        string markup = page.Markup;
        markup.IndexOf("data-testid=\"history-figures\"", StringComparison.Ordinal).Should()
            .BeLessThan(markup.IndexOf("data-qz-main", StringComparison.Ordinal), "the figures summarise the listing under them");
        markup.IndexOf("data-testid=\"history-page-summary\"", StringComparison.Ordinal).Should()
            .BeGreaterThan(markup.IndexOf("data-qz-main", StringComparison.Ordinal), "the row count stands with the pager, under the table");
        page.FindAll("#misfires").Should().ContainSingle("the Overview's misfire tile links to it");
    }

    /// <summary>
    /// The chart opens where it stands, under the line that already says its figures, and the browser is told, so the
    /// next page load is painted with it.
    /// </summary>
    [Test]
    public void TheHistoryChartOpensUnderItsFiguresAndIsRemembered()
    {
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 3, failed: 1, p50: 100, p95: 200, max: 250)));
        IRenderedComponent<History> page = context.Render<History>();
        page.WaitForAssertion(() => page.Figure("runs").Should().Be("4"));

        page.Find("[data-testid=history-chart-toggle]").Click();

        page.WaitForAssertion(() => page.FindAll("#history-chart [data-testid=run-statistics]").Should().ContainSingle());
        page.Find("[data-testid=history-chart-toggle]").GetAttribute("aria-expanded").Should().Be("true");
        page.FindAll("[data-testid=run-statistics-summary]").Should().BeEmpty("the line over the chart says the figures, once");
        page.Find("[data-testid=history-statistics-cadence]").TextContent.Should().Contain("every 30 s");
        context.Invoked("quartzDashboardPrefs.set").Should().ContainSingle()
            .Which.Arguments.Should().Equal("qz_history_chart", "1");

        page.Find("[data-testid=history-chart-toggle]").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid=run-statistics]").Should().BeEmpty());
        page.Find("#history-chart").HasAttribute("hidden").Should().BeTrue("the button still names what it opens");
        context.Invoked("quartzDashboardPrefs.set").Last().Arguments.Should().Equal("qz_history_chart", "0");
    }

    /// <summary>A browser that opened the chart is sent the page with it open: the cookie is the choice's copy for the prerender.</summary>
    [Test]
    public void ABrowserThatOpenedTheHistoryChartIsSentItOpen()
    {
        context.Dispose();
        context = new DashboardComponentContext(requestCookies: "qz_history_chart=1");
        context.WithScheduler();
        GivenOneListedRow();
        A.CallTo(() => context.Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .Returns(Hourly(Bucket(TwoOClock, succeeded: 1, p50: 100, p95: 100, max: 100)));

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() => page.FindAll("[data-testid=run-statistics]").Should().ContainSingle());
        page.Find("[data-testid=history-chart-toggle]").GetAttribute("aria-expanded").Should().Be("true");
    }

    private IRenderedComponent<JobDetail> RenderJobDetail()
    {
        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
    }

    private static string Summary(IRenderedComponent<JobDetail> page)
    {
        return page.Find("[data-testid=run-statistics-summary]").TextContent.Trim();
    }

    private void GivenOneListedRow()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>(
                [TestData.Dashboard.HistoryEntry(TimeSpan.FromMilliseconds(100), succeeded: true)], 1));
    }

    private void GivenJob()
    {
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
    }

    private static ExecutionStatistics Hourly(params ExecutionStatisticsBucket[] buckets) => new()
    {
        BucketSize = TimeSpan.FromHours(1),
        Buckets = [.. buckets]
    };

    private static ExecutionStatistics Daily(params ExecutionStatisticsBucket[] buckets) => new()
    {
        BucketSize = TimeSpan.FromDays(1),
        Buckets = [.. buckets]
    };

    private static ExecutionStatisticsBucket Bucket(
        DateTimeOffset start,
        long succeeded = 0,
        long failed = 0,
        long cancelled = 0,
        long skipped = 0,
        int p50 = 0,
        int p95 = 0,
        int max = 0) => new(start)
    {
        SucceededCount = succeeded,
        FailedCount = failed,
        CancelledCount = cancelled,
        SkippedCount = skipped,
        P50Duration = TimeSpan.FromMilliseconds(p50),
        P95Duration = TimeSpan.FromMilliseconds(p95),
        MaxDuration = TimeSpan.FromMilliseconds(max)
    };
}
