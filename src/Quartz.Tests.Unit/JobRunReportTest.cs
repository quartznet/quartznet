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

namespace Quartz.Tests.Unit;

/// <summary>
/// What a job's <see cref="JobRunReport" /> says, as each factory and <see cref="JobRunReport.With" />
/// build it.
/// </summary>
public sealed class JobRunReportTest
{
    [Test]
    public void EachFactorySaysItsOwnResult()
    {
        JobRunReport.Succeeded().Result.Should().Be(JobRunResult.Succeeded);
        JobRunReport.Skipped().Result.Should().Be(JobRunResult.Skipped);
        JobRunReport.Failed().Result.Should().Be(JobRunResult.Failed);

        JobRunReport.Skipped("nothing to do").Summary.Should().Be("nothing to do");
        JobRunReport.Succeeded().Summary.Should().BeNull("a summary is the job's to give, and it gave none");
        JobRunReport.Failed().Metrics.Should().BeNull("no metric was added");
    }

    [Test]
    public void ANewReportIsASuccess()
    {
        new JobRunReport().Result.Should().Be(JobRunResult.Succeeded,
            "Succeeded is the enum's zero, so an object initialiser that names only a summary reports a success");
    }

    [Test]
    public void WithAddsAMetricToACopy()
    {
        JobRunReport original = JobRunReport.Skipped("no stale reservations");

        JobRunReport withOne = original.With("released", 0);
        JobRunReport withTwo = withOne.With("scanned", 1200L);

        original.Metrics.Should().BeNull("a report is a value, and With leaves the one it was called on alone");
        withOne.Metrics.Should().BeEquivalentTo(new Dictionary<string, object?> { ["released"] = 0 });
        withTwo.Metrics.Should().BeEquivalentTo(new Dictionary<string, object?> { ["released"] = 0, ["scanned"] = 1200L });

        withTwo.Result.Should().Be(JobRunResult.Skipped, "the copy keeps everything but the metrics");
        withTwo.Summary.Should().Be("no stale reservations");
    }

    [Test]
    public void TheLastValueForANameWins()
    {
        JobRunReport report = JobRunReport.Succeeded().With("rows", 1).With("rows", 2);

        report.Metrics.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object?>("rows", 2),
            "a metric measured twice is reported with its latest value, not twice");
    }

    [Test]
    public void AMetricMayBeNull()
    {
        JobRunReport.Succeeded().With("lastError", null).Metrics.Should().ContainKey("lastError")
            .WhoseValue.Should().BeNull();
    }

    [Test]
    public void AMetricNeedsAName()
    {
        Action act = () => JobRunReport.Succeeded().With(null!, 1);

        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void WithItemAddsAnItemToACopyAndLeavesTheResultAlone()
    {
        JobRunReport original = JobRunReport.Succeeded("nightly");

        JobRunReport withOne = original.WithItem("acme", JobRunResult.Succeeded);
        JobRunReport withTwo = withOne.WithItem("globex", JobRunResult.Failed, "timed out");

        original.Items.Should().BeNull("a report is a value, and WithItem leaves the one it was called on alone");
        withOne.Items.Should().Equal(JobRunItem.Succeeded("acme"));
        withTwo.Items.Should().Equal(JobRunItem.Succeeded("acme"), JobRunItem.Failed("globex", "timed out"));
        withTwo.Result.Should().Be(JobRunResult.Succeeded,
            "an item never changes the run's result: FromItems is what decides one from the items");
        withTwo.Summary.Should().Be("nightly");
    }

    [Test]
    public void WithItemReplacesAnItemUnderTheSameKeyWhereItStands()
    {
        JobRunReport report = JobRunReport.Succeeded()
            .WithItem("acme", JobRunResult.Failed, "first try")
            .WithItem("globex", JobRunResult.Succeeded)
            .WithItem("acme", JobRunResult.Succeeded, "second try");

        report.Items.Should().Equal(JobRunItem.Succeeded("acme", "second try"), JobRunItem.Succeeded("globex"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void WithItemRefusesABlankKey(string? key)
    {
        Action act = () => JobRunReport.Succeeded().WithItem(key!, JobRunResult.Succeeded);

        act.Should().Throw<ArgumentException>("an item nobody can name tells a reader nothing");
    }

    [TestCase(new[] { JobRunResult.Succeeded, JobRunResult.Failed, JobRunResult.Skipped }, JobRunResult.Failed)]
    [TestCase(new[] { JobRunResult.Cancelled, JobRunResult.Failed }, JobRunResult.Failed)]
    [TestCase(new[] { JobRunResult.Skipped, JobRunResult.Succeeded, JobRunResult.Cancelled }, JobRunResult.Succeeded)]
    [TestCase(new[] { JobRunResult.Succeeded }, JobRunResult.Succeeded)]
    [TestCase(new[] { JobRunResult.Skipped, JobRunResult.Cancelled }, JobRunResult.Skipped)]
    [TestCase(new[] { JobRunResult.Skipped }, JobRunResult.Skipped)]
    public void FromItemsFoldsTheItemsIntoTheRunsResult(JobRunResult[] results, JobRunResult expected)
    {
        JobRunItem[] items = results.Select((result, i) => new JobRunItem("tenant-" + i, result)).ToArray();

        JobRunReport report = JobRunReport.FromItems(items, "nightly");

        report.Result.Should().Be(expected, "any failed item fails the run, then any succeeded one makes it a success, and otherwise it skipped");
        report.Items.Should().Equal(items, "the items are kept in the order the job gave them");
        report.Summary.Should().Be("nightly");
    }

    [Test]
    public void FromNoItemsIsASkipWithAnEmptyList()
    {
        JobRunReport report = JobRunReport.FromItems([]);

        report.Result.Should().Be(JobRunResult.Skipped, "a run over nothing found nothing to do");
        report.Items.Should().NotBeNull("an empty list records that the run had no items, which is not the same as reporting none")
            .And.BeEmpty();
        report.Summary.Should().BeNull();
    }

    [Test]
    public void FromItemsNeedsItems()
    {
        Action act = () => JobRunReport.FromItems(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void TheReportKeepsACopyOfTheItemsItIsGiven()
    {
        List<JobRunItem> items = [JobRunItem.Succeeded("acme")];

        JobRunReport report = JobRunReport.Succeeded() with { Items = items };
        items.Add(JobRunItem.Failed("globex"));

        report.Items.Should().ContainSingle("a list the job goes on filling after it reported changes nothing recorded");
    }

    [Test]
    public void ANullItemIsRefused()
    {
        Action act = () => _ = JobRunReport.Succeeded() with { Items = [JobRunItem.Succeeded("acme"), null!] };
        Action fromItems = () => JobRunReport.FromItems([null!]);

        act.Should().Throw<ArgumentException>();
        fromItems.Should().Throw<ArgumentException>();
    }

    /// <summary>
    /// The history-logging plugins print the report with <c>ToString</c>: its items read as how many there were and how
    /// many failed, not as the type of the array that holds them.
    /// </summary>
    [Test]
    public void ItsTextSaysHowManyItemsThereWereAndHowManyFailed()
    {
        JobRunReport report = JobRunReport.FromItems([JobRunItem.Succeeded("globex"), JobRunItem.Failed("acme")], "nightly");

        Convert.ToString(report, System.Globalization.CultureInfo.InvariantCulture).Should().Be(
            "JobRunReport { Result = Failed, Summary = nightly, Metrics = , Items = 2 (1 failed) }");
        JobRunReport.Succeeded("done").With("rows", 3).ToString().Should().StartWith("JobRunReport { Result = Succeeded, Summary = done, Metrics = ")
            .And.EndWith(", Items =  }", "a report without items prints as the record always has");
    }

    [Test]
    public void ItIsTheShippedReport()
    {
        IJobRunReport report = JobRunReport.Failed("the upstream refused").With("attempts", 3);

        report.Result.Should().Be(JobRunResult.Failed);
        report.Summary.Should().Be("the upstream refused");
        report.Metrics.Should().ContainKey("attempts");
    }
}
