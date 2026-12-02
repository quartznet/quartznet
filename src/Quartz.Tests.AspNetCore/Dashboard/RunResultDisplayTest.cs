using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The words the pages use for a run's result and a firing's reason, and how a run's metrics are read for
/// display.
/// </summary>
public class RunResultDisplayTest
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("not json")]
    [TestCase("[1, 2]")]
    [TestCase("\"a string\"")]
    public void MetricsThatAreNotAJsonObjectShowNothing(string? metricsJson)
    {
        RunResultDisplay.Metrics(metricsJson).Should().BeEmpty(
            "a store of an application's own may keep anything in the column, and the row still has to render");
    }

    [Test]
    public void EachMetricReadsAsItsNameAndItsValue()
    {
        RunResultDisplay.Metrics("""{"scanned":1200,"note":"café","ok":false,"nothing":null,"nested":{"a":1}}""")
            .Should().Equal(
                new KeyValuePair<string, string>("scanned", "1200"),
                new KeyValuePair<string, string>("note", "café"),
                new KeyValuePair<string, string>("ok", "false"),
                new KeyValuePair<string, string>("nothing", "null"),
                new KeyValuePair<string, string>("nested", """{"a":1}"""));
    }

    [Test]
    public void AResultANewerHostAppendedIsShownAsWhatItIs()
    {
        RunResultDisplay.Label((JobRunResult) 9).Should().Be("9",
            "calling it one of the four results it is not would be a lie about the run");
    }

    /// <summary>
    /// The count line tallies each result from a whole list, says only the failures of a partial one, and names a run
    /// over nothing (#4520).
    /// </summary>
    [Test]
    public void TheItemCountLineSaysWhatTheRowCanCount()
    {
        DashboardHistoryEntry entry = TestData.Dashboard.HistoryEntry(TimeSpan.FromSeconds(1));

        RunResultDisplay.ItemCountLine(entry).Should().BeNull("a run that reported no items has no line");
        RunResultDisplay.ItemCountLine(entry with { Items = [], ItemCount = 0, FailedItemCount = 0 }).Should().Be("No items",
            "a run over no tenants says so");
        RunResultDisplay.ItemCountLine(entry with
        {
            Items = [JobRunItem.Failed("a"), new JobRunItem("b", JobRunResult.Cancelled), new JobRunItem("c", (JobRunResult) 9), JobRunItem.Succeeded("d")],
            ItemCount = 4,
            FailedItemCount = 1
        }).Should().Be("4 items: 1 succeeded, 1 cancelled, 1 failed, 1 other",
            "a result a newer host appended is counted, as something other than the four this version names");
        RunResultDisplay.ItemCountLine(entry with { ItemCount = 1, FailedItemCount = 0 }).Should().Be("1 item: 0 failed",
            "a listing carries the counts alone");
        RunResultDisplay.FailedItemsChip(entry with { ItemCount = 2000, FailedItemCount = 3 }).Should().Be("3/2,000 items failed");
        RunResultDisplay.FailedItemsText(entry with { ItemCount = 1, FailedItemCount = 1 }).Should().Be("1 of 1 item failed");
        RunResultDisplay.FailedItemsChip(entry with { ItemCount = 2, FailedItemCount = 0 }).Should().BeNull("no item failed");
    }

    [Test]
    public void APartialListThatCouldNotKeepEveryFailureSaysHowManyAreLeftOff()
    {
        DashboardHistoryEntry entry = TestData.Dashboard.HistoryEntry(TimeSpan.FromSeconds(1)) with
        {
            Items = [JobRunItem.Failed("a"), JobRunItem.Failed("b")],
            ItemCount = 5000,
            FailedItemCount = 900
        };

        RunResultDisplay.PartialItemsNote(entry).Should().Be(
            "Showing the 2 items that fit of 5,000: all of them failed, and 898 more failed items are left off.");
        RunResultDisplay.PartialItemsNote(entry with { ItemCount = 2 }).Should().BeNull("every item is listed");
    }

    [TestCase(MisfireReason.Missed, "Misfire")]
    [TestCase(MisfireReason.Overlap, "Overlap")]
    [TestCase(MisfireReason.Vetoed, "Vetoed")]
    public void EachReasonHasItsWord(MisfireReason reason, string label)
    {
        RunResultDisplay.Label(reason).Should().Be(label);
    }
}
