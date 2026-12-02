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

using System.Globalization;
using System.Text;

using Quartz.Impl;

namespace Quartz.Tests.Unit.Impl;

/// <summary>
/// How a run's items become the JSON array and the counts its history row keeps, and how the array is read back
/// (#4520).
/// </summary>
public sealed class ExecutionItemsWriterTest
{
    [Test]
    public void NoItemsIsNothingRecorded()
    {
        ExecutionItemsWriter.Fit(null).Should().Be(new RecordedItems(null, null, null),
            "a run that reported no items records no list and no counts, as a row written before 4.10 does");
        ExecutionItemsWriter.Write(null).Should().BeNull();
    }

    [Test]
    public void AnEmptyListIsRecordedAsZeroItems()
    {
        RecordedItems recorded = ExecutionItemsWriter.Fit([]);

        recorded.Items.Should().NotBeNull().And.BeEmpty();
        recorded.Count.Should().Be(0, "a run over no tenants says so, which is not the same as reporting nothing");
        recorded.FailedCount.Should().Be(0);
        ExecutionItemsWriter.Write([]).Should().Be("[]");
    }

    [Test]
    public void EachItemIsAnObjectWithItsResultAsTheInteger()
    {
        string? json = ExecutionItemsWriter.Write([JobRunItem.Failed("acme", "timed out"), JobRunItem.Succeeded("globex")]);

        json.Should().Be("[{\"key\":\"acme\",\"result\":1,\"message\":\"timed out\"},{\"key\":\"globex\",\"result\":0}]",
            "the result is persisted as its integer, as the RESULT column is, so a member added later reads back as itself");
    }

    [Test]
    public void FailedItemsComeFirstThenCancelledSkippedAndSucceededInTheJobsOrderWithinEach()
    {
        RecordedItems recorded = ExecutionItemsWriter.Fit(
        [
            JobRunItem.Succeeded("a"),
            new JobRunItem("b", JobRunResult.Cancelled),
            JobRunItem.Failed("c"),
            JobRunItem.Skipped("d"),
            JobRunItem.Failed("e"),
            JobRunItem.Succeeded("f")
        ]);

        recorded.Items!.Select(x => x.Key).Should().Equal(["c", "e", "b", "d", "a", "f"]);
        recorded.Count.Should().Be(6);
        recorded.FailedCount.Should().Be(2);
    }

    [Test]
    public void AKeyAndAMessageAreCutWithoutSplittingACharacter()
    {
        // A surrogate pair straddling each limit: cutting at the limit would keep half of it.
        string key = new string('k', JobRunReport.MaxItemKeyLength - 1) + "\U0001F600" + "tail";
        string message = new string('m', JobRunReport.MaxItemMessageLength - 1) + "\U0001F600" + "tail";

        JobRunItem item = ExecutionItemsWriter.Fit([JobRunItem.Failed(key, message)]).Items.Should().ContainSingle().Subject;

        item.Key.Should().Be(new string('k', JobRunReport.MaxItemKeyLength - 1));
        item.Message.Should().Be(new string('m', JobRunReport.MaxItemMessageLength - 1));
        item.Result.Should().Be(JobRunResult.Failed);
    }

    [Test]
    public void TheOutputIsAscii()
    {
        string json = ExecutionItemsWriter.Write([JobRunItem.Failed("größe", "Grüße \U0001F600")])!;

        json.Should().MatchRegex("^[\\x20-\\x7E]*$",
            "escaping everything outside ASCII makes the budget in characters a budget in bytes, for CLOB and VARCHAR alike");
        Encoding.UTF8.GetByteCount(json).Should().Be(json.Length);

        JobRunItem read = ExecutionItemsWriter.Read(json).Should().ContainSingle().Subject;
        read.Should().Be(JobRunItem.Failed("größe", "Grüße \U0001F600"), "escaping changes the text, not the value");
    }

    [Test]
    public void ALoneSurrogateIsWrittenWithoutThrowing()
    {
        string? json = null;
        Action write = () => json = ExecutionItemsWriter.Write([JobRunItem.Failed("a\uD800b", "half \uDC00 a pair")]);

        write.Should().NotThrow("a key is the job's text, and what is in it must not cost the run its history row");
        ExecutionItemsWriter.Read(json).Should().ContainSingle().Which.Key.Should().StartWith("a").And.EndWith("b");
    }

    [Test]
    public void ALongListKeepsEveryFailedItemFirstWithinTheBudgetAndCountsEveryItem()
    {
        List<JobRunItem> items = Enumerable.Range(0, 2000)
            .Select(i => i is 500 or 1000 or 1500
                ? JobRunItem.Failed(Tenant(i), "timed out")
                : JobRunItem.Succeeded(Tenant(i)))
            .ToList();

        RecordedItems recorded = ExecutionItemsWriter.Fit(items);
        string json = ExecutionItemsWriter.Write(recorded.Items)!;

        recorded.Count.Should().Be(2000, "the counts are taken from every item before any is left off");
        recorded.FailedCount.Should().Be(3);
        recorded.Items!.Count.Should().BeLessThan(2000, "2,000 items do not fit 16 KB of JSON");
        recorded.Items.Take(3).Select(x => x.Key).Should().Equal([Tenant(500), Tenant(1000), Tenant(1500)],
            "the failed items are what a reader opens the run for, so they are kept whatever else is left off");
        recorded.Items.Skip(3).Select(x => x.Key).Should().Equal(
            items.Where(x => x.Result == JobRunResult.Succeeded).Take(recorded.Items.Count - 3).Select(x => x.Key),
            "the rest are the job's next items in its order, up to the budget");
        json.Length.Should().BeLessThanOrEqualTo(JobRunReport.MaxItemsLength);
        json.Length.Should().BeGreaterThan(JobRunReport.MaxItemsLength - 64, "the list is filled up to the budget, not cut well short of it");
        ExecutionItemsWriter.Write(recorded.Items).Should().Be(json, "a list already fitted is written as it is");
    }

    [Test]
    public void AListOverTheBudgetIsFittedWhenWrittenToo()
    {
        List<JobRunItem> items = Enumerable.Range(0, 2000).Select(i => JobRunItem.Succeeded(Tenant(i))).ToList();

        string json = ExecutionItemsWriter.Write(items)!;

        json.Length.Should().BeLessThanOrEqualTo(JobRunReport.MaxItemsLength,
            "a store handed an entry it did not record itself still keeps the column within its budget");
        ExecutionItemsWriter.Read(json)!.Count.Should().Be(ExecutionItemsWriter.Fit(items).Items!.Count);
    }

    [Test]
    public void TheArrayIsReadBackAsTheItemsItHolds()
    {
        List<JobRunItem> items =
        [
            JobRunItem.Failed("acme", "timed out"),
            new JobRunItem("initech", JobRunResult.Cancelled),
            JobRunItem.Skipped("hooli", "no invoices"),
            JobRunItem.Succeeded("globex")
        ];

        ExecutionItemsWriter.Read(ExecutionItemsWriter.Write(items)).Should().Equal(items);
    }

    [Test]
    public void AResultThisVersionDoesNotNameIsReadAsItsInteger()
    {
        ExecutionItemsWriter.Read("[{\"key\":\"acme\",\"result\":7}]").Should().ContainSingle()
            .Which.Result.Should().Be((JobRunResult) 7, "a row a later version wrote reads back as what it says");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not json")]
    [TestCase("{\"key\":\"acme\",\"result\":1}")]
    [TestCase("[1,2]")]
    [TestCase("[{\"result\":1}]")]
    [TestCase("[{\"key\":\" \",\"result\":1}]")]
    [TestCase("[{\"key\":\"acme\",\"result\":\"Failed\"}]")]
    [TestCase("[{\"key\":\"acme\",\"result\":1}")]
    public void TextThatIsNotSuchAnArrayIsReadAsNoItems(string? text)
    {
        ExecutionItemsWriter.Read(text).Should().BeNull("a column an application wrote by hand costs the row its items, not its read");
    }

    [Test]
    public void AStoreCountsARowsItemsOnlyWhenTheRowCameWithoutTheirCounts()
    {
        ExecutionHistoryEntry row = new("s", "node-a", "g", "tenants", "g", "nightly", DateTimeOffset.UnixEpoch, TimeSpan.Zero, true, null);

        ExecutionItemsWriter.AsStored(row).Should().BeSameAs(row, "a row with no items is stored as it is");

        ExecutionHistoryEntry counted = ExecutionItemsWriter.AsStored(row with { Items = [JobRunItem.Succeeded("a"), JobRunItem.Failed("b")] });
        counted.ItemCount.Should().Be(2);
        counted.FailedItemCount.Should().Be(1);
        counted.Items!.Select(x => x.Key).Should().Equal(["b", "a"], "failed first, as the recorder keeps them");

        ExecutionHistoryEntry partial = ExecutionItemsWriter.AsStored(row with { Items = [JobRunItem.Failed("b")], ItemCount = 2000, FailedItemCount = 3 });
        partial.ItemCount.Should().Be(2000, "counts the row carries count every item, listed or not, and are kept");
        partial.FailedItemCount.Should().Be(3);
    }

    private static string Tenant(int i) => "tenant-" + i.ToString("D4", CultureInfo.InvariantCulture);
}
