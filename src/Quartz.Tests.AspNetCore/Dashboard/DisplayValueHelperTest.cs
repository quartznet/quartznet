using Quartz.Dashboard.Components.Shared;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// How the pages that list fire times say how far away each one is.
/// </summary>
public sealed class DisplayValueHelperTest
{
    private static readonly DateTimeOffset now = new(2026, 10, 5, 14, 23, 0, TimeSpan.Zero);

    [TestCase(-90, "in under a minute")]
    [TestCase(0, "in under a minute")]
    [TestCase(59, "in under a minute")]
    [TestCase(60, "in 1m")]
    [TestCase(59 * 60 + 59, "in 59m")]
    [TestCase(60 * 60, "in 1h")]
    [TestCase(23 * 60 * 60 + 59 * 60, "in 23h")]
    [TestCase(24 * 60 * 60, "in 1d")]
    [TestCase(3 * 24 * 60 * 60 + 5 * 60 * 60, "in 3d")]
    public void AFireTimeIsSaidAsHowLongUntilItInItsLargestWholeUnit(int secondsAhead, string expected)
    {
        DisplayValueHelper.FormatUntil(now.AddSeconds(secondsAhead), now).Should().Be(expected,
            "a fire time already due, or due within a minute, is not worth counting down in seconds");
    }

    [TestCase(0, "00:00:00")]
    [TestCase(1 * 60 * 60 + 2 * 60 + 3, "01:02:03")]
    [TestCase(23 * 60 * 60 + 59 * 60 + 59, "23:59:59")]
    [TestCase(24 * 60 * 60, "1.00:00:00")]
    [TestCase(26 * 60 * 60, "1.02:00:00")]
    [TestCase(3 * 24 * 60 * 60 + 4 * 60 * 60 + 5 * 60 + 6, "3.04:05:06")]
    public void AClockShowsItsDaysFromADayUp(int seconds, string expected)
    {
        DisplayValueHelper.FormatClock(TimeSpan.FromSeconds(seconds)).Should().Be(expected,
            "hh:mm:ss alone writes the hours component, so 26 hours would read as 2");
    }

    [TestCase(0.043, "< 1 ms")]
    [TestCase(0.999, "< 1 ms")]
    [TestCase(1, "1 ms")]
    [TestCase(40, "40 ms")]
    [TestCase(4070, "4.07 s")]
    [TestCase(0, "n/a")]
    public void ARunsDurationUnderAMillisecondReadsAsUnderOne(double milliseconds, string expected)
    {
        DisplayValueHelper.FormatRunDuration(TimeSpan.FromMilliseconds(milliseconds)).Should().Be(expected,
            "a fraction of a millisecond is noise beside a run that took seconds; anything longer reads as everywhere else");
    }

    [TestCase(12_000, "12 s")]
    [TestCase(3_830, "3.83 s")]
    [TestCase(10_800, "10.8 s")]
    [TestCase(66_000, "1 min 6 s")]
    [TestCase(252_031, "4 min 12 s")]
    [TestCase(602_000, "10 min 2 s")]
    [TestCase(7_530_000, "2 h 5 min")]
    [TestCase(273_600_000, "3 d 4 h")]
    public void HowLateARunStartedIsWrittenAsTheDashboardsOtherDurationsAre(double milliseconds, string expected)
    {
        // Written here with plain spaces; a number and its unit are joined by a no-break space, so a narrow column
        // wraps between the parts and never inside one.
        string formatted = DisplayValueHelper.FormatLateness(TimeSpan.FromMilliseconds(milliseconds));

        formatted.Replace(DisplayValueHelper.NoBreakSpace, ' ').Should().Be(expected,
            "a number, a space and its unit, as Duration and every other duration on the dashboard; a minute or more is its two "
            + "largest whole units, never a clock with its fraction of a second");
        formatted.Split(' ').Should().OnlyContain(part => part.Contains(DisplayValueHelper.NoBreakSpace),
            "the only breakable space is between two number-and-unit parts");
    }

    [TestCase(30_000, "30 s")]
    [TestCase(60_000, "1 min")]
    [TestCase(90_000, "1 min 30 s")]
    [TestCase(600_000, "10 min")]
    [TestCase(3_600_000, "1 h")]
    [TestCase(5_400_000, "1 h 30 min")]
    [TestCase(93_600_000, "26 h")]
    [TestCase(172_800_000, "2 d")]
    [TestCase(273_600_000, "3 d 4 h")]
    public void ASuccessWindowIsWrittenInWordsWithoutAZeroPart(long milliseconds, string expected)
    {
        string formatted = DisplayValueHelper.FormatWindow(TimeSpan.FromMilliseconds(milliseconds));

        formatted.Replace(DisplayValueHelper.NoBreakSpace, ' ').Should().Be(expected,
            "a window is read as the dashboard's other durations are, never as a clock: 26 hours is 26 h, not 1.02:00:00");
    }

    [Test]
    public void AFormatterThatChartsDurationsKeepsTheFraction()
    {
        DisplayValueHelper.FormatDuration(TimeSpan.FromMilliseconds(0.5)).Should().Be("0.5 ms",
            "the run statistics chart labels a sub-millisecond axis with it");
    }

    [TestCase(1, "failing ×1: the last run of demo.hourly failed. Open it in History")]
    [TestCase(6, "failing ×6: the last 6 runs of demo.hourly failed. Open them in History")]
    public void AFailingBadgesLinkIsNamedByWhatItShowsThenWhoseRunsAndWhereItGoes(int failures, string expected)
    {
        DisplayValueHelper.FormatFailingLinkLabel(failures, "demo.hourly").Should().Be(expected);
    }
}
