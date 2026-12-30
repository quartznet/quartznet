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

using System.Data.Common;
using System.Globalization;
using System.Text;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Tests.Integration.TestHelpers;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// The 4.4 outcome of a run — its result, summary, metrics and manual flag, and its job's
/// <c>QRTZ_JOB_STATUS</c> row — written, read and swept on every dialect.
/// </summary>
/// <remarks>
/// <para>
/// A SQLite-backed unit test proves the store's logic; only a real database of each dialect proves its
/// statements: Firebird's refusal of a parameter compared with a literal, MySQL's left-to-right <c>SET</c>,
/// Oracle's byte-counted <c>VARCHAR2</c> and its <c>CLOB</c> binding, each dialect's boolean and paging, and
/// a correlated <c>NOT EXISTS</c> in a <c>DELETE</c>.
/// </para>
/// <para>
/// Each case runs under a scheduler name of its own, so rows another case or another run left in the
/// container's database are not what it counts. The store's clock is frozen and never starts the sweep
/// timer, so a case sweeps exactly when it says so.
/// </para>
/// </remarks>
public abstract class ExecutionOutcomeRoundTripTest
{
    private string schedulerName;
    private FakeTimeProvider clock;
    private IDbProvider dbProvider;
    private StdAdoDelegate driverDelegate;

    /// <summary>The Quartz provider name of the ADO.NET driver.</summary>
    protected abstract string DbProviderName { get; }

    /// <summary>The delegate that speaks this database's dialect.</summary>
    protected abstract StdAdoDelegate CreateDriverDelegate();

    /// <summary>Makes the database ready and answers the connection string to reach it with.</summary>
    protected abstract ValueTask<string> PrepareDatabase();

    /// <summary>
    /// How many bytes of UTF-8 <c>SUMMARY</c>, <c>LAST_SUMMARY</c> and <c>LAST_FAILURE_MESSAGE</c> hold in
    /// this database, where they count bytes; <see langword="null" /> where they count characters. Stated
    /// from the dialect's schema script rather than asked of the store.
    /// </summary>
    protected virtual int? TextBytes => null;

    private DateTimeOffset Now => clock.GetUtcNow();

    [SetUp]
    public void NameThisCase()
    {
        schedulerName = "Outcome_" + GetType().Name.Replace("ExecutionOutcomeRoundTripTest", "", StringComparison.Ordinal)
                        + "_" + Guid.NewGuid().ToString("N")[..12];

        // Whole milliseconds, so what a dialect's BIGINT gives back compares equal whatever it rounds.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        clock = new FakeTimeProvider(new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero));
    }

    [Test]
    public async Task TheOutcomeTheManualFlagAndAVetoRoundTrip()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        await store.AddExecution(Run("nightly", "manual", Now.AddMinutes(-2), JobRunResult.Skipped) with
        {
            Summary = "nothing to do",
            MetricsJson = "{\"released\":0}",
            Manual = true,
            FireInstanceId = "node-a-17"
        });
        await store.AddExecution(Run("nightly", "scheduled", Now.AddMinutes(-1), JobRunResult.Succeeded));
        await store.AddExecution(Run("other", "other", Now, JobRunResult.Cancelled));

        List<ExecutionHistoryEntry> rows = (await store.QueryExecutions(Query())).Items.ToList();

        ExecutionHistoryEntry manual = rows.Should().ContainSingle(row => row.EntryId == "manual").Subject;
        manual.Result.Should().Be(JobRunResult.Skipped);
        manual.Succeeded.Should().BeTrue();
        manual.Summary.Should().Be("nothing to do");
        manual.MetricsJson.Should().Be("{\"released\":0}", "the listing carries the metrics; only the log is left out");
        manual.Manual.Should().BeTrue("MANUAL is written in this dialect's spelling of true and read back from it");
        manual.FireInstanceId.Should().Be("node-a-17");

        rows.Single(row => row.EntryId == "scheduled").Manual.Should().BeFalse("and of false");
        rows.Single(row => row.EntryId == "other").Result.Should().Be(JobRunResult.Cancelled);

        (await store.QueryExecutions(Query() with { Results = [JobRunResult.Skipped, JobRunResult.Cancelled] })).Items
            .Select(row => row.EntryId).Should().BeEquivalentTo(["manual", "other"]);
        (await store.QueryExecutions(Query() with { Job = new JobKey("nightly", "outcome"), FiredFrom = Now.AddMinutes(-1) })).Items
            .Should().ContainSingle().Which.EntryId.Should().Be("scheduled");
        (await store.QueryExecutions(Query() with { FiredBefore = Now.AddMinutes(-1), IncludeTotalCount = true })).TotalCount
            .Should().Be(1, "the end of the window is exclusive");

        await store.AddMisfire(new MisfireHistoryEntry(
            SchedulerName: schedulerName,
            SchedulerInstanceId: "node-a",
            TriggerGroup: "outcome",
            TriggerName: "vetoed",
            JobKey: new JobKey("nightly", "outcome"),
            MisfiredAtUtc: Now,
            ScheduledFireTimeUtc: Now)
        {
            Reason = MisfireReason.Vetoed
        });

        (await store.QueryMisfires(new MisfireHistoryQuery { SchedulerName = schedulerName, Job = new JobKey("nightly", "outcome") }))
            .Items.Should().ContainSingle().Which.Reason.Should().Be(MisfireReason.Vetoed, "REASON = 2 comes back as a veto");
        (await store.CountMisfires(schedulerName, Now.AddHours(-1))).Should().Be(0, "a veto is not a misfire");

        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", "outcome", "missed", null, Now.AddMinutes(-1), null));

        PagedResult<MisfireHistoryEntry> readable = await store.QueryMisfires(new MisfireHistoryQuery
        {
            SchedulerName = schedulerName,
            Reasons = [MisfireReason.Missed, MisfireReason.Overlap],
            IncludeTotalCount = true
        });

        readable.Items.Should().ContainSingle().Which.TriggerName.Should().Be("missed",
            "the reason filter binds each reason it names, and leaves the veto out of the page");
        readable.TotalCount.Should().Be(1, "and out of the count");
        (await store.QueryMisfires(new MisfireHistoryQuery { SchedulerName = schedulerName, Reasons = [MisfireReason.Vetoed] }))
            .Items.Should().ContainSingle().Which.TriggerName.Should().Be("vetoed");
    }

    /// <summary>
    /// An execution looked up by its exact trigger key and by its fire instance id, each bound as this
    /// dialect binds a string and compared by equality rather than as a pattern; and the run statistics and
    /// the misfire listing narrowed the same way.
    /// </summary>
    [Test]
    public async Task ExecutionsAreLookedUpByTriggerAndFiringExactly()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        await store.AddExecution(Run("nightly", "first", Now.AddMinutes(-3), JobRunResult.Succeeded) with { TriggerName = "t", FireInstanceId = "node-a-1" });
        await store.AddExecution(Run("nightly", "second", Now.AddMinutes(-2), JobRunResult.Failed) with { TriggerName = "t2", FireInstanceId = "node-a-17" });
        await store.AddExecution(Run("other", "third", Now.AddMinutes(-1), JobRunResult.Succeeded) with { TriggerName = "t", FireInstanceId = "node-a-2" });

        (await store.QueryExecutions(Query() with { Trigger = new TriggerKey("t", "outcome"), IncludeTotalCount = true })).Items
            .Select(row => row.EntryId).Should().Equal(["third", "first"], "outcome.t is not outcome.t2");
        (await store.QueryExecutions(Query() with { FireInstanceId = "node-a-1", IncludeTotalCount = true })).TotalCount
            .Should().Be(1, "node-a-1 is not node-a-17, in the count as in the page");

        PagedResult<ExecutionHistoryEntry> all = await store.QueryExecutions(Query() with
        {
            Job = new JobKey("nightly", "outcome"),
            Trigger = new TriggerKey("t", "outcome"),
            FireInstanceId = "node-a-1",
            Results = [JobRunResult.Succeeded]
        });
        all.Items.Should().ContainSingle().Which.EntryId.Should().Be("first", "every exact filter binds its own parameters in order");

        (await store.QueryExecutions(Query() with { Trigger = new TriggerKey("t", "outcome"), FireInstanceId = "node-a-17" }))
            .Items.Should().BeEmpty("node-a-17 fired outcome.t2");

        (await RunCount(store, Statistics() with { Trigger = new TriggerKey("t", "outcome") })).Should().Be(2);
        (await RunCount(store, Statistics() with { Trigger = new TriggerKey("t", "outcome"), FireInstanceId = "node-a-2" })).Should().Be(1,
            "the statistics read binds the same two predicates, after the listing's");

        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", "outcome", "t", null, Now, null));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", "outcome", "t2", null, Now, null));
        (await store.QueryMisfires(new MisfireHistoryQuery { SchedulerName = schedulerName, Trigger = new TriggerKey("t2", "outcome"), IncludeTotalCount = true }))
            .TotalCount.Should().Be(1, "outcome.t2's misfire, and not outcome.t's");
    }

    /// <summary>
    /// A trigger's backfills on this dialect: two <c>LIKE</c>s with their <c>ESCAPE</c> beside the exact match,
    /// five parameters bound in order, and a name whose <c>%</c>, <c>_</c>, <c>!</c> and T-SQL's <c>[</c> are
    /// characters rather than a pattern.
    /// </summary>
    [Test]
    public async Task ATriggersBackfillsAreLookedUpWithItsNameReadLiterally()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        const string Name = "50%_off![x]";
        const string BackfillGroup = SchedulerConstants.BackfillGroupPrefix + "outcome";
        const string Slot = "@2026-09-01T00:00:00Z";

        await store.AddExecution(Run("nightly", "own", Now.AddMinutes(-6), JobRunResult.Succeeded) with { TriggerName = Name });
        await store.AddExecution(Run("nightly", "slot", Now.AddMinutes(-5), JobRunResult.Failed) with { TriggerGroup = BackfillGroup, TriggerName = Name + Slot });
        await store.AddExecution(Run("nightly", "nested", Now.AddMinutes(-4), JobRunResult.Succeeded) with { TriggerGroup = BackfillGroup, TriggerName = Name + "@x" + Slot });
        await store.AddExecution(Run("nightly", "wildcards", Now.AddMinutes(-3), JobRunResult.Succeeded) with { TriggerGroup = BackfillGroup, TriggerName = "50abcoff[x]" + Slot });
        await store.AddExecution(Run("nightly", "class", Now.AddMinutes(-2), JobRunResult.Succeeded) with { TriggerGroup = BackfillGroup, TriggerName = "50%_off!x" + Slot });
        await store.AddExecution(Run("nightly", "elsewhere", Now.AddMinutes(-1), JobRunResult.Succeeded) with { TriggerGroup = SchedulerConstants.BackfillGroupPrefix + "other", TriggerName = Name + Slot });

        TriggerKey trigger = new(Name, "outcome");

        (await store.QueryExecutions(Query() with { Trigger = trigger })).Items.Select(row => row.EntryId)
            .Should().Equal(["own"], "without the option the trigger is matched exactly");

        PagedResult<ExecutionHistoryEntry> withBackfills = await store.QueryExecutions(Query() with { Trigger = trigger, IncludeBackfills = true, IncludeTotalCount = true });
        withBackfills.Items.Select(row => row.EntryId).Should().Equal(["slot", "own"],
            "the slot backfilled for the trigger, and not a slot of a trigger named after it, nor a name its wildcards would match unescaped");
        withBackfills.TotalCount.Should().Be(2);

        (await RunCount(store, Statistics() with { Trigger = trigger, IncludeBackfills = true })).Should().Be(2);
        (await store.QueryExecutions(Query() with { Trigger = trigger, IncludeBackfills = true, Results = [JobRunResult.Failed] }))
            .Items.Should().ContainSingle("the predicate binds before the result filter's, in order").Which.EntryId.Should().Be("slot");

        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", "outcome", Name, null, Now, null));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", BackfillGroup, Name + Slot, null, Now, null));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", BackfillGroup, "50abcoff[x]" + Slot, null, Now, null));
        (await store.QueryMisfires(new MisfireHistoryQuery { SchedulerName = schedulerName, Trigger = trigger, IncludeBackfills = true, IncludeTotalCount = true }))
            .TotalCount.Should().Be(2, "the misfire feed reads the same predicate");
    }

    /// <summary>
    /// A trigger's history with its backfills on this dialect: two branches of a <c>UNION ALL</c>, each paged by
    /// the dialect's own clause inside a derived table, then ordered and paged once. Every page is the listing's
    /// slice, ties on the fire time broken by the entry, and every filter applies to both branches.
    /// </summary>
    [Test]
    public async Task ATriggersHistoryWithItsBackfillsPagesAsTheOneListingItIs()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        const string SlotGroup = SchedulerConstants.BackfillGroupPrefix + "outcome";

        // Three rows to each instant, the trigger's own and a slot's on every tie, in an entry order that is not
        // the order they were written in: 5 and 18 are coprime, so r00 to r17 each appear once.
        List<ExecutionHistoryEntry> listing = [];
        for (int i = 0; i < 18; i++)
        {
            bool slot = i % 3 == 1;
            string entryId = "r" + (i * 5 % 18).ToString("D2", CultureInfo.InvariantCulture);
            ExecutionHistoryEntry row = Run("nightly", entryId, Now.AddMinutes(-(i / 3)), i % 4 == 0 ? JobRunResult.Failed : JobRunResult.Succeeded) with
            {
                TriggerGroup = slot ? SlotGroup : "outcome",
                TriggerName = slot ? "nightly@2026-09-01T" + i.ToString("D2", CultureInfo.InvariantCulture) + ":00:00Z" : "nightly",
                JobGroup = i % 5 == 2 ? "elsewhere" : "outcome",
                Duration = TimeSpan.FromMilliseconds(100 * (i % 6))
            };

            listing.Add(row);
            await store.AddExecution(row);
        }

        await store.AddExecution(Run("nightly", "x1", Now, JobRunResult.Succeeded) with { TriggerName = "nightly@x" });
        await store.AddExecution(Run("nightly", "x2", Now, JobRunResult.Succeeded) with { TriggerGroup = SlotGroup, TriggerName = "nightly@x@2026-09-01T00:00:00Z" });
        await store.AddExecution(Run("nightly", "x3", Now.AddMinutes(-1), JobRunResult.Failed) with { TriggerGroup = SlotGroup, TriggerName = "nightlyX@2026-09-01T00:00:00Z" });

        listing = listing.OrderByDescending(row => row.FiredAtUtc).ThenByDescending(row => row.EntryId, StringComparer.Ordinal).ToList();
        ExecutionHistoryQuery query = Query() with { Trigger = new TriggerKey("nightly", "outcome"), IncludeBackfills = true };

        foreach (int take in (int[]) [1, 4, 7])
        {
            for (int skip = 0; skip <= listing.Count; skip++)
            {
                PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(query with { Skip = skip, Take = take });
                page.Items.Select(row => row.EntryId).Should().Equal(listing.Skip(skip).Take(take).Select(row => row.EntryId),
                    "the page at {0} of {1} is the listing's, newest first and the later entry first on a tie", skip, take);
                page.HasMore.Should().Be(skip + take < listing.Count, "at {0} of {1}", skip, take);
            }
        }

        (await store.QueryExecutions(query with { Take = 0, IncludeTotalCount = true })).TotalCount.Should().Be(listing.Count);
        (await store.QueryExecutions(query with { Skip = 2, Take = PagedQuery.All })).Items.Select(row => row.EntryId)
            .Should().Equal(listing.Skip(2).Select(row => row.EntryId), "a page with no end reads both branches whole");

        List<ExecutionHistoryEntry> failed = listing.Where(row => row.Result == JobRunResult.Failed).ToList();
        PagedResult<ExecutionHistoryEntry> failures = await store.QueryExecutions(query with { Results = [JobRunResult.Failed], Skip = 1, Take = 2, IncludeTotalCount = true });
        failures.Items.Select(row => row.EntryId).Should().Equal(failed.Skip(1).Take(2).Select(row => row.EntryId), "the result filter applies to both branches");
        failures.TotalCount.Should().Be(failed.Count);

        DateTimeOffset from = Now.AddMinutes(-4);
        DateTimeOffset before = Now.AddMinutes(-1);
        (await store.QueryExecutions(query with { FiredFrom = from, FiredBefore = before, Take = 4 })).Items.Select(row => row.EntryId)
            .Should().Equal(listing.Where(row => row.FiredAtUtc >= from && row.FiredAtUtc < before).Take(4).Select(row => row.EntryId),
                "and so does the window, on both branches' spelling of the fire time");

        // The run statistics read the same two branches, through this dialect's head and tail: every bucket mixes
        // the trigger's own runs and a slot's, and their durations tie.
        ExecutionStatisticsQuery statistics = Statistics() with { Trigger = query.Trigger, IncludeBackfills = true };
        await AssertCountedAsListed(store, statistics with { BucketSize = TimeSpan.FromMinutes(1) }, listing);
        await AssertCountedAsListed(store, statistics with { BucketSize = TimeSpan.FromDays(1) }, listing);
        await AssertCountedAsListed(store, statistics with { FiredFrom = from, FiredBefore = before, Results = [JobRunResult.Succeeded], JobGroup = "outcome" },
            listing.Where(row => row.FiredAtUtc >= from && row.FiredAtUtc < before && row.Result == JobRunResult.Succeeded && row.JobGroup == "outcome").ToList());
    }

    /// <summary>
    /// The buckets of <paramref name="query" /> are those the in-memory store's arithmetic gives
    /// <paramref name="expected" />: the counts by result, the longest run and both percentiles.
    /// </summary>
    private static async Task AssertCountedAsListed(AdoExecutionHistoryStore store, ExecutionStatisticsQuery query, List<ExecutionHistoryEntry> expected)
    {
        expected.Should().Contain(row => !row.TriggerGroup.StartsWith(SchedulerConstants.BackfillGroupPrefix, StringComparison.Ordinal))
            .And.Contain(row => row.TriggerGroup.StartsWith(SchedulerConstants.BackfillGroupPrefix, StringComparison.Ordinal), "both branches count");

        ExecutionStatisticsBuilder oracle = new(query.BucketSize);
        foreach (ExecutionHistoryEntry row in expected)
        {
            oracle.Add(row);
        }

        (await store.QueryExecutionStatistics(query)).Buckets.Should().Equal(oracle.Build(truncated: false).Buckets,
            "the {0} buckets count the {1} rows the listing lists", query.BucketSize, expected.Count);
    }

    /// <summary>
    /// A trigger's misfires with its backfills on this dialect, read as its executions are: two branches of a
    /// <c>UNION ALL</c>, each paged by the dialect's own clause inside a derived table, then ordered and paged once.
    /// Every page is the whole listing's slice, ties on the misfire time broken by the entry, and the reason filter
    /// applies to both branches.
    /// </summary>
    /// <remarks>
    /// Each misfire carries a node label of its own, because the store mints its entry at random and a misfire
    /// reads back without it.
    /// </remarks>
    [Test]
    public async Task ATriggersMisfiresWithItsBackfillsPageAsTheOneListingTheyAre()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        const string SlotGroup = SchedulerConstants.BackfillGroupPrefix + "outcome";

        // Three misfires to each instant, the trigger's own and a slot's on every tie.
        Dictionary<string, (DateTimeOffset At, bool Overlap)> written = [];
        for (int i = 0; i < 18; i++)
        {
            bool slot = i % 3 == 1;
            string label = "m" + i.ToString("D2", CultureInfo.InvariantCulture);
            DateTimeOffset at = Now.AddMinutes(-(i / 3));
            bool overlap = i % 4 == 0;

            await store.AddMisfire(new MisfireHistoryEntry(
                schedulerName,
                label,
                slot ? SlotGroup : "outcome",
                slot ? "nightly@2026-09-01T" + i.ToString("D2", CultureInfo.InvariantCulture) + ":00:00Z" : "nightly",
                null,
                at,
                null) { Reason = overlap ? MisfireReason.Overlap : MisfireReason.Missed });
            written.Add(label, (at, overlap));
        }

        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "x1", "outcome", "nightly@x", null, Now, null));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "x2", SlotGroup, "nightly@x@2026-09-01T00:00:00Z", null, Now, null));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "x3", SlotGroup, "nightlyX@2026-09-01T00:00:00Z", null, Now.AddMinutes(-1), null));

        MisfireHistoryQuery query = new() { SchedulerName = schedulerName, Trigger = new TriggerKey("nightly", "outcome"), IncludeBackfills = true };

        List<string> listing = (await store.QueryMisfires(query with { Take = PagedQuery.All })).Items.Select(row => row.SchedulerInstanceId).ToList();
        listing.Should().BeEquivalentTo(written.Keys, "the trigger's own misfires and its slots', and none of the ones beside them");
        listing.Select(label => written[label].At).Should().BeInDescendingOrder("newest first");

        foreach (int take in (int[]) [1, 4, 7])
        {
            for (int skip = 0; skip <= listing.Count; skip++)
            {
                PagedResult<MisfireHistoryEntry> page = await store.QueryMisfires(query with { Skip = skip, Take = take });
                page.Items.Select(row => row.SchedulerInstanceId).Should().Equal(listing.Skip(skip).Take(take),
                    "the page at {0} of {1} is the listing's, newest first and the later entry first on a tie", skip, take);
                page.HasMore.Should().Be(skip + take < listing.Count, "at {0} of {1}", skip, take);
            }
        }

        (await store.QueryMisfires(query with { Take = 0, IncludeTotalCount = true })).TotalCount.Should().Be(listing.Count);

        List<string> overlapped = listing.Where(label => written[label].Overlap).ToList();
        PagedResult<MisfireHistoryEntry> overlaps = await store.QueryMisfires(query with { Reasons = [MisfireReason.Overlap], Skip = 1, Take = 2, IncludeTotalCount = true });
        overlaps.Items.Select(row => row.SchedulerInstanceId).Should().Equal(overlapped.Skip(1).Take(2), "the reason filter applies to both branches");
        overlaps.TotalCount.Should().Be(overlapped.Count);
    }

    [TestCaseSource(typeof(MultibyteTexts), nameof(MultibyteTexts.Kinds))]
    public async Task AMultibyteSummaryAndFailureAreKeptToWhatTheirColumnsHold(MultibyteText kind)
    {
        string text = MultibyteTexts.Of(kind, JobRunReport.MaxSummaryLength);
        string kept = MultibyteTexts.Kept(text, JobRunReport.MaxSummaryLength, TextBytes);

        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        // The first run inserts the job's status and the second updates it: both statements cut.
        foreach ((string entryId, int minutes) in new[] { ("first", -1), ("second", 0) })
        {
            await store.AddExecution(Run("failing", entryId, Now.AddMinutes(minutes), JobRunResult.Failed) with
            {
                ExceptionMessage = text,
                Summary = text
            });

            ExecutionHistoryEntry read = await store.GetExecution(schedulerName, entryId);
            read.Should().NotBeNull("the store drops a row whose unit fails, so a missing row is the database refusing a text");
            read.Summary.Should().Be(kept, "SUMMARY is cut to what the column holds, in the unit it counts");
            read.ExceptionMessage.Should().Be(kept);

            JobRunStatus status = await store.GetJobRunStatus(schedulerName, new JobKey("failing", "outcome"));
            status.Should().NotBeNull();
            status.LastSummary.Should().Be(kept, "LAST_SUMMARY is cut as SUMMARY is, after the {0} run", entryId);
            status.LastFailureMessage.Should().Be(kept, "LAST_FAILURE_MESSAGE is cut as ERROR_MESSAGE is, after the {0} run", entryId);

            TriggerRunStatus triggerStatus = await TriggerStatus(store, "failing");
            triggerStatus.Should().NotBeNull();
            triggerStatus.LastSummary.Should().Be(kept, "the trigger's LAST_SUMMARY is cut as its job's is, after the {0} run", entryId);
            triggerStatus.LastFailureMessage.Should().Be(kept, "and its LAST_FAILURE_MESSAGE, after the {0} run", entryId);
        }
    }

    /// <summary>
    /// Metrics far longer than any string column, in characters of more than one byte, go through the
    /// large-text binding whole: the managed Oracle driver's <c>Clob</c>, where a <c>Varchar2</c> fails
    /// past 4,000 bytes.
    /// </summary>
    [Test]
    public async Task MetricsLongerThanAnyStringColumnRoundTripWhole()
    {
        string metrics = "{\"text\":\"" + string.Concat(Enumerable.Repeat("é日本", 2_000)) + "\"}";
        Encoding.UTF8.GetByteCount(metrics).Should().BeGreaterThan(4_000 * 4);

        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        await store.AddExecution(Run("measured", "measured", Now, JobRunResult.Succeeded) with { MetricsJson = metrics });

        ExecutionHistoryEntry read = await store.GetExecution(schedulerName, "measured");

        read.Should().NotBeNull("on Oracle a Varchar2 parameter past 4,000 bytes into the CLOB fails the whole unit");
        read.MetricsJson.Should().Be(metrics);
    }

    /// <summary>
    /// A run's input goes into <c>JOB_INPUT</c> whole and comes back on the single read only, and the flag
    /// that says one was too large is written and read in this dialect's spelling of true and false.
    /// </summary>
    /// <remarks>
    /// The input is longer than any string column, in characters of more than one byte, so it goes through
    /// the large-text binding as the metrics do.
    /// </remarks>
    [Test]
    public async Task TheInputAndItsTooLargeFlagRoundTrip()
    {
        string input = "{\"note\":\"" + string.Concat(Enumerable.Repeat("é日本", 2_000)) + "\"}";
        Encoding.UTF8.GetByteCount(input).Should().BeGreaterThan(4_000 * 4);

        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        await store.AddExecution(Run("invoice", "with-input", Now.AddMinutes(-2), JobRunResult.Failed) with { Input = input });
        await store.AddExecution(Run("invoice", "too-large", Now.AddMinutes(-1), JobRunResult.Failed) with { InputTooLarge = true });
        await store.AddExecution(Run("invoice", "without-input", Now, JobRunResult.Succeeded));

        List<ExecutionHistoryEntry> rows = (await store.QueryExecutions(Query())).Items.ToList();
        rows.Should().HaveCount(3);
        rows.Should().OnlyContain(row => row.Input == null, "the listing leaves JOB_INPUT out, as it leaves the log out");
        rows.Single(row => row.EntryId == "too-large").InputTooLarge.Should().BeTrue("JOB_INPUT_TOO_LARGE is read back from this dialect's true");
        rows.Single(row => row.EntryId == "with-input").InputTooLarge.Should().BeFalse("and from its false");

        ExecutionHistoryEntry withInput = await store.GetExecution(schedulerName, "with-input");
        withInput.Should().NotBeNull("on Oracle a Varchar2 parameter past 4,000 bytes into the CLOB fails the whole unit");
        withInput.Input.Should().Be(input, "the input is kept whole: a cut one would run the job with something else");

        ExecutionHistoryEntry tooLarge = await store.GetExecution(schedulerName, "too-large");
        tooLarge.Input.Should().BeNull();
        tooLarge.InputTooLarge.Should().BeTrue();

        (await store.GetExecution(schedulerName, "without-input")).Input.Should().BeNull("no input is NULL, not an empty string");
    }

    /// <summary>
    /// A run's items go into <c>ITEMS</c> as JSON through the large-text binding and come back on the single read
    /// only, their counts on every read, and the failed-items filter is a predicate this dialect answers (#4520).
    /// </summary>
    /// <remarks>
    /// The list is filled to its 16 KB with keys and messages outside ASCII, so it is longer than any string column
    /// in characters of more than one byte once read back, and on Oracle past the 4,000 bytes a <c>Varchar2</c>
    /// parameter holds.
    /// </remarks>
    [Test]
    public async Task ARunsItemsAndTheirCountsRoundTripAndTheFailedItemsFilterNarrows()
    {
        RecordedItems recorded = ExecutionItemsWriter.Fit(Enumerable.Range(0, 2000)
            .Select(i => i % 500 == 3
                ? JobRunItem.Failed("Mandant-é日本-" + i.ToString(CultureInfo.InvariantCulture), "Zeitüberschreitung 日本")
                : JobRunItem.Succeeded("Mandant-é日本-" + i.ToString(CultureInfo.InvariantCulture)))
            .ToList());
        ExecutionItemsWriter.Write(recorded.Items)!.Length.Should().BeGreaterThan(JobRunReport.MaxItemsLength - 200,
            "the case is only worth having near the budget");

        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        await store.AddExecution(Run("tenants", "failed-by-items", Now.AddMinutes(-3), JobRunResult.Failed) with
        {
            Items = recorded.Items,
            ItemCount = recorded.Count,
            FailedItemCount = recorded.FailedCount
        });
        await store.AddExecution(Run("tenants", "all-fine", Now.AddMinutes(-2), JobRunResult.Succeeded) with
        {
            Items = [JobRunItem.Succeeded("acme")],
            ItemCount = 1,
            FailedItemCount = 0
        });
        await store.AddExecution(Run("plain", "no-items", Now.AddMinutes(-1), JobRunResult.Succeeded));

        List<ExecutionHistoryEntry> rows = (await store.QueryExecutions(Query())).Items.ToList();
        rows.Should().HaveCount(3);
        rows.Should().OnlyContain(row => row.Items == null, "the listing leaves ITEMS out, as it leaves the log out");
        rows.Single(row => row.EntryId == "failed-by-items").ItemCount.Should().Be(2000, "the counts are read from this dialect's integer");
        rows.Single(row => row.EntryId == "failed-by-items").FailedItemCount.Should().Be(4);
        rows.Single(row => row.EntryId == "no-items").ItemCount.Should().BeNull("a run with no items writes NULL");

        ExecutionHistoryEntry read = await store.GetExecution(schedulerName, "failed-by-items");
        read.Should().NotBeNull("on Oracle a Varchar2 parameter past 4,000 bytes into the CLOB fails the whole unit");
        read.Items.Should().Equal(recorded.Items!, "the items come back as the recorder kept them, failed first");

        (await store.QueryExecutions(Query() with { HasFailedItems = true })).Items.Select(row => row.EntryId)
            .Should().Equal(["failed-by-items"]);
        (await store.QueryExecutions(Query() with { HasFailedItems = false })).Items.Select(row => row.EntryId)
            .Should().BeEquivalentTo(["all-fine", "no-items"], "a run with none failed, and one with no items, are the others");
    }

    /// <summary>
    /// The status row is inserted by a job's first run and updated by every later one, each kind of run
    /// through its own statement, and ends where <see cref="JobRunStatusFold" /> ends.
    /// </summary>
    [Test]
    public async Task TheStatusIsUpsertedAndFoldsOutOfOrderRunsAsTheFoldDoes()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        JobKey job = new("folded", "outcome");

        ExecutionHistoryEntry[] runs =
        [
            Run(job.Name, "r1", Now.AddMinutes(-10), JobRunResult.Succeeded) with { Summary = "first" },
            Run(job.Name, "r2", Now.AddMinutes(-9), JobRunResult.Failed) with { RetryScheduled = true, ExceptionMessage = "retrying" },
            Run(job.Name, "r3", Now.AddMinutes(-8), JobRunResult.Failed) with { ExceptionMessage = "gave up" },
            Run(job.Name, "r4", Now.AddMinutes(-2), JobRunResult.Skipped) with { SchedulerInstanceId = "node-b" },
            Run(job.Name, "r5", Now.AddMinutes(-5), JobRunResult.Failed) with { ExceptionMessage = "completed late" },
            Run(job.Name, "r6", Now.AddMinutes(-1), JobRunResult.Cancelled),
            Run(job.Name, "r7", Now.AddMinutes(-1), JobRunResult.Failed) with { Summary = "reported, same instant" },
            Run(job.Name, "r8", Now.AddMinutes(-20), JobRunResult.Succeeded) with { Result = null, Summary = "a 4.3 row" }
        ];

        JobRunStatus folded = null;
        foreach (ExecutionHistoryEntry run in runs)
        {
            folded = JobRunStatusFold.Apply(folded, run);
            await store.AddExecution(run);

            (await store.GetJobRunStatus(schedulerName, job)).Should().BeEquivalentTo(folded,
                "the row the database keeps is the fold's, after {0}", run.EntryId);
        }
    }

    /// <summary>
    /// A trigger's 4.9 status row is inserted by its first firing and updated by every later one, ends where
    /// <see cref="TriggerRunStatusFold" /> ends, and leaves out a manual run and a firing that finalized the
    /// trigger; the read binds the named keys, the failing filter and this dialect's paging.
    /// </summary>
    [Test]
    public async Task TheTriggerStatusIsUpsertedAndFoldsAsTheFoldDoesAndIsReadByKey()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        ITriggerStatusHistoryStore recorder = store;

        (ExecutionHistoryEntry Run, bool Finalized)[] runs =
        [
            (Fired("hourly", "h1", Now.AddMinutes(-10), JobRunResult.Succeeded) with { Summary = "first" }, false),
            (Fired("hourly", "h2", Now.AddMinutes(-9), JobRunResult.Failed) with { RetryScheduled = true, ExceptionMessage = "retrying" }, false),
            (Fired("hourly", "h3", Now.AddMinutes(-8), JobRunResult.Failed) with { ExceptionMessage = "gave up" }, false),
            (Fired("nightly", "n1", Now.AddMinutes(-7), JobRunResult.Succeeded), false),
            (Fired("hourly", "h4", Now.AddMinutes(-2), JobRunResult.Failed) with { SchedulerInstanceId = "node-b", ExceptionMessage = "still down" }, false),
            (Fired("hourly", "h5", Now.AddMinutes(-5), JobRunResult.Failed) with { ExceptionMessage = "completed late" }, false),
            (Fired("hourly", "manual", Now.AddMinutes(-1), JobRunResult.Succeeded) with { Manual = true }, false),
            (Fired("one-off", "o1", Now.AddMinutes(-1), JobRunResult.Failed), true),
            (Fired("hourly", "h6", Now.AddMinutes(-20), JobRunResult.Succeeded) with { Result = null, Summary = "a 4.3 row" }, false)
        ];

        Dictionary<string, TriggerRunStatus> folded = [];
        foreach ((ExecutionHistoryEntry run, bool finalized) in runs)
        {
            if (TriggerRunStatusFold.Folds(run, finalized))
            {
                folded[run.TriggerName] = TriggerRunStatusFold.Apply(folded.GetValueOrDefault(run.TriggerName), run);
            }

            await recorder.AddExecution(run, finalized);

            (await TriggerStatus(store, run.TriggerName)).Should().BeEquivalentTo(folded.GetValueOrDefault(run.TriggerName),
                "the trigger row the database keeps is the fold's, after {0}", run.EntryId);
        }

        TriggerRunStatus hourly = folded["hourly"];
        hourly.ConsecutiveFailures.Should().Be(2,
            "the premise: the manual success did not reset the run of failures, and the late failure and the old success did not move it");
        hourly.LastSchedulerInstanceId.Should().Be("node-b");

        (await TriggerNames(store, new TriggerRunStatusQuery { SchedulerName = schedulerName })).Should().Equal(["hourly", "nightly"],
            "the one-off's firing finalized it, so it has no row");
        (await TriggerNames(store, new TriggerRunStatusQuery { SchedulerName = schedulerName, Failing = true })).Should().Equal(["hourly"]);
        (await TriggerNames(store, new TriggerRunStatusQuery { SchedulerName = schedulerName, Failing = false })).Should().Equal(["nightly"]);
        (await TriggerNames(store, new TriggerRunStatusQuery
        {
            SchedulerName = schedulerName,
            Triggers = [new TriggerKey("nightly", "outcome"), new TriggerKey("hourly", "elsewhere"), new TriggerKey("one-off", "outcome")]
        })).Should().Equal(["nightly"], "each named key binds its group and name together");

        PagedResult<TriggerRunStatus> page = await store.QueryTriggerRunStatuses(new TriggerRunStatusQuery
        {
            SchedulerName = schedulerName,
            Triggers = [new TriggerKey("nightly", "outcome"), new TriggerKey("hourly", "outcome")],
            Skip = 1,
            Take = 1,
            IncludeTotalCount = true
        });
        page.Items.Should().ContainSingle().Which.Trigger.Name.Should().Be("nightly", "the page is in group and name order");
        page.TotalCount.Should().Be(2);
        page.HasMore.Should().BeFalse();

        (await store.GetJobRunStatus(schedulerName, new JobKey("report", "outcome"))).RunCount.Should().Be(runs.Length,
            "the job's status counts every run, the manual and the finalizing one too");
    }

    /// <summary>
    /// A database without the 4.9 table, as a store window over one nobody migrated sees it: this dialect's driver
    /// reports the missing table in the words the store recognises, so the read names the script rather than failing
    /// as if the database had gone away.
    /// </summary>
    [Test]
    public async Task AReadOverADatabaseWithoutTheTriggerStatusTableNamesTheScript()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { }, tablePrefix: "QRTZNONE_");

        Func<Task> read = async () => await store.QueryTriggerRunStatuses(new TriggerRunStatusQuery { SchedulerName = schedulerName });

        (await read.Should().ThrowAsync<NotSupportedException>("no table of that prefix exists, and the driver says so in its own words"))
            .WithMessage("*QRTZNONE_TRIGGER_STATUS*4.9/add_trigger_status_*");
    }

    /// <summary>
    /// Every sweep statement runs on this dialect and deletes what it should: the longest window, a
    /// shorter window for its results, the per-job cap, the misfire feed and the statuses of deleted jobs.
    /// </summary>
    [Test]
    public async Task TheSweepTrimsByResultByJobAndForgetsDeletedJobs()
    {
        using AdoExecutionHistoryStore store = await CreateStore(options =>
        {
            options.Retention = TimeSpan.FromHours(1);
            options.RetentionByResult[JobRunResult.Failed] = TimeSpan.FromDays(3);
            options.MisfireRetention = TimeSpan.FromHours(1);
            options.MaxEntriesPerJob = 2;
        });

        await store.AddExecution(Run("tiered", "tier-success", Now.AddDays(-2), JobRunResult.Succeeded));
        await store.AddExecution(Run("tiered", "tier-failure", Now.AddDays(-2), JobRunResult.Failed));
        await store.AddExecution(Run("tiered", "too-old-failure", Now.AddDays(-4), JobRunResult.Failed));
        await store.AddExecution(Run("capped", "cap-failure", Now.AddMinutes(-50), JobRunResult.Failed));

        foreach (int minutes in new[] { 40, 30, 20, 10 })
        {
            await store.AddExecution(Run("capped", "cap-" + minutes, Now.AddMinutes(-minutes), JobRunResult.Succeeded));
        }

        await store.AddExecution(Run("deleted", "deleted-job", Now.AddDays(-4), JobRunResult.Succeeded));
        await store.AddMisfire(new MisfireHistoryEntry(schedulerName, "node-a", "outcome", "missed", null, Now.AddHours(-2), null));

        await store.Sweep();

        (await store.QueryExecutions(Query() with { FiredFrom = DateTimeOffset.UnixEpoch })).Items.Select(row => row.EntryId).Should()
            .BeEquivalentTo(["tier-failure", "cap-failure", "cap-20", "cap-10"],
                "the success is past its hour, the old failure past the longest window, and the capped job keeps its two "
                + "newest successes and every failure");
        (await store.QueryMisfires(new MisfireHistoryQuery { SchedulerName = schedulerName })).Items.Should().BeEmpty(
            "the misfire feed is kept for MisfireRetention");

        (await StatusNames(store, new JobRunStatusQuery { SchedulerName = schedulerName })).Should().Equal(["capped", "tiered"],
            "the deleted job's status is past the longest window with no job behind it, and goes");
        (await StatusNames(store, new JobRunStatusQuery { SchedulerName = schedulerName, Failing = true })).Should().Equal(["tiered"]);
        (await StatusNames(store, new JobRunStatusQuery
        {
            SchedulerName = schedulerName,
            Jobs = [new JobKey("capped", "outcome"), new JobKey("deleted", "outcome")]
        })).Should().Equal(["capped"]);

        (await TriggerNames(store, new TriggerRunStatusQuery { SchedulerName = schedulerName })).Should().Equal(["capped", "tiered"],
            "the deleted trigger's status is past the longest window with no trigger behind it, and goes as its job's does");
    }

    /// <summary>
    /// The sweep's election reads this dialect's check-ins: a live node with a lower instance id sweeps,
    /// and one that stopped checking in does not.
    /// </summary>
    [Test]
    public async Task TheElectionReadsThisDialectsCheckIns()
    {
        using AdoExecutionHistoryStore store = await CreateStore(options => options.MaxEntriesPerScheduler = 1);

        await store.AddExecution(Run("counted", "older", Now.AddMinutes(-2), JobRunResult.Succeeded));
        await store.AddExecution(Run("counted", "newer", Now.AddMinutes(-1), JobRunResult.Succeeded));

        try
        {
            await CheckIn("node-0", Now);
            await store.Sweep();

            (await store.QueryExecutions(Query())).Items.Should().HaveCount(2,
                "node-0 checked in just now and sorts before node-a, so the sweep is node-0's");

            await CheckIn("node-0", Now.AddMinutes(-1));
            await store.Sweep();

            (await store.QueryExecutions(Query())).Items.Should().ContainSingle(
                    "node-0 has missed two check-ins, so node-a sweeps and the count bound keeps one row")
                .Which.EntryId.Should().Be("newer");
        }
        finally
        {
            await WithConnection(conn => driverDelegate.DeleteSchedulerState(conn, "node-0"));
        }
    }

    /// <summary>
    /// The run statistics on this dialect: its bucket expression, its effective result, and its percentiles
    /// — the database's own on PostgreSQL and Oracle, interpolated from ranked rows elsewhere — against the
    /// fixture <c>ExecutionHistoryStoreContractTest</c> works out by hand.
    /// </summary>
    /// <remarks>
    /// Nine o'clock holds 100, 200, 300, 400 and 1,000 ms: a median of 300 and a 95th percentile of
    /// 400 + 0.8 × 600 = 880. Ten holds 50 and 150: 100 and 145. Eleven holds nothing, and the hour now holds
    /// one run of another group.
    /// </remarks>
    [Test]
    public async Task RunsAreCountedByResultAndTimedPerBucket()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });

        DateTimeOffset hour = new(Now.UtcTicks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour, TimeSpan.Zero);
        DateTimeOffset nine = hour.AddHours(-3);

        ExecutionHistoryEntry[] runs =
        [
            Timed("hourly", "s1", nine.AddMinutes(5), 100, JobRunResult.Succeeded),
            Timed("hourly", "s2", nine.AddMinutes(10), 200, JobRunResult.Succeeded),
            Timed("hourly", "k1", nine.AddMinutes(20), 300, JobRunResult.Skipped),
            Timed("hourly", "f1", nine.AddMinutes(30), 400, JobRunResult.Failed),
            Timed("hourly", "c1", nine.AddMinutes(59).AddSeconds(59), 1000, JobRunResult.Cancelled),
            Timed("daily", "f2", nine.AddMinutes(75), 50, JobRunResult.Failed) with { RetryScheduled = true },
            Timed("daily", "s3", nine.AddMinutes(105), 150, JobRunResult.Succeeded) with { SchedulerInstanceId = "node-b" },
            Timed("elsewhere", "k2", hour, 70, JobRunResult.Skipped) with { JobGroup = "other" },
            Timed("legacy", "legacy", nine.AddMinutes(150), 20, JobRunResult.Failed) with { JobGroup = "legacy", Result = null }
        ];

        foreach (ExecutionHistoryEntry run in runs)
        {
            await store.AddExecution(run);
        }

        ExecutionStatistics statistics = await store.QueryExecutionStatistics(Statistics() with { JobGroup = "outcome" });

        statistics.Buckets.Select(bucket => bucket.StartUtc).Should().Equal([nine, nine.AddHours(1)],
            "a bucket starts on the hour, in this dialect's integer division");

        ExecutionStatisticsBucket first = statistics.Buckets[0];
        (first.SucceededCount, first.SkippedCount, first.FailedCount, first.CancelledCount).Should().Be((2L, 1L, 1L, 1L));
        first.P50Duration.Should().Be(TimeSpan.FromMilliseconds(300));
        first.P95Duration.Should().Be(TimeSpan.FromMilliseconds(880), "rank 3.8 lies 0.8 of the way from 400 to 1,000");
        first.MaxDuration.Should().Be(TimeSpan.FromMilliseconds(1000));

        ExecutionStatisticsBucket second = statistics.Buckets[1];
        (second.SucceededCount, second.FailedCount).Should().Be((1L, 1L));
        second.P50Duration.Should().Be(TimeSpan.FromMilliseconds(100));
        second.P95Duration.Should().Be(TimeSpan.FromMilliseconds(145));
        second.MaxDuration.Should().Be(TimeSpan.FromMilliseconds(150));

        ExecutionStatisticsBucket legacy = (await store.QueryExecutionStatistics(Statistics() with { JobGroup = "legacy" }))
            .Buckets.Should().ContainSingle().Subject;
        legacy.FailedCount.Should().Be(1, "a row without a RESULT counts as its SUCCEEDED says, in this dialect's spelling of false");

        (await RunCount(store, Statistics())).Should().Be(9);
        (await RunCount(store, Statistics() with { Job = new JobKey("hourly", "outcome") })).Should().Be(5);
        (await RunCount(store, Statistics() with { JobGroup = "outcome", FiredFrom = nine.AddHours(1), FiredBefore = hour })).Should().Be(2);
        (await RunCount(store, Statistics() with { Results = [JobRunResult.Failed, JobRunResult.Cancelled] })).Should().Be(4);
        (await RunCount(store, Statistics() with { SchedulerInstanceId = "node-b" })).Should().Be(1);
        (await RunCount(store, Statistics() with { JobContains = "daily" })).Should().Be(2);

        ExecutionStatistics daily = await store.QueryExecutionStatistics(Statistics() with { BucketSize = TimeSpan.FromDays(1) });
        daily.Buckets.Sum(bucket => bucket.RunCount).Should().Be(9);
        daily.Buckets.Should().OnlyContain(bucket => bucket.StartUtc.TimeOfDay == TimeSpan.Zero, "a day bucket starts at midnight UTC");
    }

    /// <summary>
    /// The ranking of jobs on this dialect: its sums of ticks, its <c>HAVING</c>, its order by an alias and its paging,
    /// with and without a trigger and its backfills, against the arithmetic of the in-memory store.
    /// </summary>
    [Test]
    public async Task JobsAreRankedByTheirRuns()
    {
        using AdoExecutionHistoryStore store = await CreateStore(_ => { });
        TimeSpan decade = TimeSpan.FromDays(3650);

        ExecutionHistoryEntry[] runs =
        [
            Timed("hourly", "h1", Now.AddMinutes(-9), 100, JobRunResult.Failed),
            Timed("hourly", "h2", Now.AddMinutes(-8), 250, JobRunResult.Failed) with { RetryScheduled = true },
            Timed("hourly", "h3", Now.AddMinutes(-7), 1, JobRunResult.Succeeded) with { SchedulerInstanceId = "node-b" },
            Timed("tied-b", "b1", Now.AddMinutes(-6), 70, JobRunResult.Failed),
            Timed("tied-a", "a1", Now.AddMinutes(-5), 70, JobRunResult.Failed),
            Timed("legacy", "l1", Now.AddMinutes(-4), 20, JobRunResult.Failed) with { Result = null },
            Timed("slot", "k1", Now.AddMinutes(-3), 30, JobRunResult.Skipped) with
            {
                TriggerGroup = SchedulerConstants.BackfillGroupPrefix + "outcome", TriggerName = "hourly@2026-09-19T11:00:00Z"
            },
            Timed("wide", "w1", Now.AddMinutes(-2), 0, JobRunResult.Cancelled) with { Duration = decade, JobGroup = "other" },
            Timed("wide", "w2", Now.AddMinutes(-1), 0, JobRunResult.Succeeded) with { Duration = decade, JobGroup = "other" }
        ];

        foreach (ExecutionHistoryEntry run in runs)
        {
            await store.AddExecution(run);
        }

        JobExecutionStatisticsQuery ranking = new() { SchedulerName = schedulerName };
        TriggerKey trigger = new("hourly", "outcome");

        foreach (JobExecutionStatisticsOrder order in Enum.GetValues<JobExecutionStatisticsOrder>())
        {
            await AssertRanked(store, ranking with { Order = order }, runs);
            await AssertRanked(store, ranking with { Order = order, Take = 2 }, runs);
            await AssertRanked(store, ranking with { Order = order, JobGroup = "outcome", FiredFrom = Now.AddMinutes(-8), FiredBefore = Now.AddMinutes(-4) },
                runs.Where(run => run.FiredAtUtc >= Now.AddMinutes(-8) && run.FiredAtUtc < Now.AddMinutes(-4)));
            await AssertRanked(store, ranking with { Order = order, Trigger = trigger }, runs.Where(run => run.JobName == "hourly"));
            await AssertRanked(store, ranking with { Order = order, Trigger = trigger, IncludeBackfills = true },
                runs.Where(run => run.JobName is "hourly" or "slot"));
            (await store.QueryJobExecutionStatistics(ranking with { Order = order, Results = [] })).Jobs.Should().BeEmpty();
        }

        (await store.QueryJobExecutionStatistics(ranking)).Jobs.Select(job => job.Job.Name)
            .Should().Equal(["hourly", "legacy", "tied-a", "tied-b"], "a tie is broken by name, and a job without a failure is left out");
        (await store.QueryJobExecutionStatistics(ranking with { Order = JobExecutionStatisticsOrder.LongestTotalDuration, Take = 1 }))
            .Jobs.Should().ContainSingle().Which.TotalDuration.Should().Be(decade + decade, "a sum of ticks this wide comes back whole");
    }

    /// <summary>The ranking is the one the in-memory store's arithmetic gives <paramref name="expected" />.</summary>
    private static async Task AssertRanked(AdoExecutionHistoryStore store, JobExecutionStatisticsQuery query, IEnumerable<ExecutionHistoryEntry> expected)
    {
        JobExecutionStatisticsBuilder oracle = new();
        foreach (ExecutionHistoryEntry run in expected)
        {
            oracle.Add(run);
        }

        (await store.QueryJobExecutionStatistics(query)).Jobs.Should().Equal(oracle.Build(query, truncated: false).Jobs, "of {0}", query);
    }

    /// <summary>
    /// With write-behind on, the rows and the status a flush writes on this dialect are the ones the
    /// statements per run write for the same runs: the batched inserts, the status read by key, the guarded
    /// update and the insert of a first status.
    /// </summary>
    /// <remarks>
    /// The same runs go to two scheduler names, one per mode, so the two sets of rows sit side by side. The
    /// runs complete out of order and mix every result, and the write-behind store flushes twice, so the
    /// second flush folds onto statuses the first inserted.
    /// </remarks>
    [Test]
    public async Task WriteBehindWritesTheRowsAndStatusesTheStatementsPerRunWrite()
    {
        string behindScheduler = schedulerName + "_wb";
        using AdoExecutionHistoryStore perRun = await CreateStore(_ => { });
        await using AdoExecutionHistoryStore behind = await CreateStore(options => options.WriteBehindInterval = TimeSpan.FromMinutes(1));

        ExecutionHistoryEntry[] runs =
        [
            Run("folded", "r1", Now.AddMinutes(-10), JobRunResult.Succeeded) with { Summary = "first" },
            Run("other", "o1", Now.AddMinutes(-9), JobRunResult.Skipped),
            Run("folded", "r2", Now.AddMinutes(-9), JobRunResult.Failed) with { TriggerName = "folded-hourly", RetryScheduled = true, ExceptionMessage = "retrying" },
            Run("folded", "r3", Now.AddMinutes(-8), JobRunResult.Failed) with { TriggerName = "folded-hourly", ExceptionMessage = "gave up" },
            Run("folded", "r4", Now.AddMinutes(-2), JobRunResult.Skipped) with { SchedulerInstanceId = "node-b" },
            Run("other", "o2", Now.AddMinutes(-3), JobRunResult.Failed) with { ExceptionMessage = "refused" },
            Run("folded", "r5", Now.AddMinutes(-5), JobRunResult.Failed) with { ExceptionMessage = "completed late" },
            Run("folded", "r6", Now.AddMinutes(-1), JobRunResult.Cancelled) with { TriggerName = "folded-hourly" },
            Run("folded", "r7", Now.AddMinutes(-1), JobRunResult.Failed) with { Summary = "reported, same instant" },
            Run("folded", "r8", Now.AddMinutes(-20), JobRunResult.Succeeded) with { Result = null, Summary = "a 4.3 row" },
            Run("folded", "one-off", Now, JobRunResult.Failed) with { TriggerName = "folded-once" },
            Run("folded", "manual", Now, JobRunResult.Succeeded) with { TriggerName = "MT_folded", Manual = true }
        ];

        for (int i = 0; i < runs.Length; i++)
        {
            bool finalized = runs[i].TriggerName == "folded-once";
            await perRun.AddExecution(runs[i], finalized);
            await behind.AddExecution(runs[i] with { SchedulerName = behindScheduler }, finalized);

            if (i == 2)
            {
                await behind.Flush();
            }
        }

        (await behind.QueryExecutions(Query() with { SchedulerName = behindScheduler, IncludeTotalCount = true })).TotalCount
            .Should().Be(3, "the runs after the first flush are still queued");

        await behind.Flush();

        foreach (string job in new[] { "folded", "other" })
        {
            JobKey key = new(job, "outcome");
            (await behind.GetJobRunStatus(behindScheduler, key)).Should().BeEquivalentTo(
                await perRun.GetJobRunStatus(schedulerName, key),
                options => options.Excluding(status => status.SchedulerName),
                "a flush leaves {0}'s status where the statements per run leave it", job);
        }

        List<TriggerRunStatus> behindTriggers = (await behind.QueryTriggerRunStatuses(new TriggerRunStatusQuery { SchedulerName = behindScheduler })).Items.ToList();
        behindTriggers.Select(status => status.Trigger.Name).Should().Equal(["folded", "folded-hourly", "other"]);
        behindTriggers.Should().BeEquivalentTo(
            (await perRun.QueryTriggerRunStatuses(new TriggerRunStatusQuery { SchedulerName = schedulerName })).Items,
            options => options.Excluding(status => status.SchedulerName).WithStrictOrdering(),
            "a flush leaves each trigger's status where the statements per run leave it, and writes none for a finalizing firing");

        List<ExecutionHistoryEntry> written = (await behind.QueryExecutions(Query() with { SchedulerName = behindScheduler })).Items.ToList();
        written.Should().BeEquivalentTo(
            (await perRun.QueryExecutions(Query())).Items,
            options => options.Excluding(row => row.SchedulerName).WithStrictOrdering(),
            "a batched insert writes every column a single insert writes");
    }

    /// <summary>
    /// Disposing a write-behind store, which is how a container shuts it down, writes what is queued on this
    /// dialect.
    /// </summary>
    [Test]
    public async Task DisposingAWriteBehindStoreWritesWhatIsQueued()
    {
        AdoExecutionHistoryStore behind = await CreateStore(options => options.WriteBehindInterval = TimeSpan.FromMinutes(1));

        await behind.AddExecution(Run("nightly", "first", Now.AddMinutes(-2), JobRunResult.Failed) with { ExceptionMessage = "refused" });
        await behind.AddExecution(Run("nightly", "second", Now.AddMinutes(-1), JobRunResult.Succeeded));
        await behind.AddExecution(Run("other", "third", Now, JobRunResult.Succeeded));

        (await behind.QueryExecutions(Query())).Items.Should().BeEmpty("every run is queued until something flushes it");

        await behind.DisposeAsync();

        using AdoExecutionHistoryStore reader = await CreateStore(_ => { });
        (await reader.QueryExecutions(Query())).Items.Should().HaveCount(3, "disposal flushed the queue");

        JobRunStatus nightly = await reader.GetJobRunStatus(schedulerName, new JobKey("nightly", "outcome"));
        nightly.RunCount.Should().Be(2);
        nightly.FailureCount.Should().Be(1);
        nightly.ConsecutiveFailures.Should().Be(0, "the newer run succeeded");
        (await reader.GetJobRunStatus(schedulerName, new JobKey("other", "outcome"))).RunCount.Should().Be(1);
        (await TriggerStatus(reader, "nightly")).RunCount.Should().Be(2, "and wrote the trigger statuses with them");
    }

    /// <summary>
    /// Two nodes flushing runs of one job at once, on this dialect's locking, count every run exactly once.
    /// </summary>
    /// <remarks>
    /// The first round has both insert the job's first status, and the second insert fails on the key. Every
    /// later round has both read the same <c>RUN_COUNT</c>, and the update of whichever commits second
    /// matches nothing. Both send the flush round again; nothing is counted twice or lost. The retry pause is
    /// short so a dialect that reports the conflict as a transient failure — Firebird's write conflict —
    /// retries quickly.
    /// </remarks>
    [Test]
    public async Task TwoNodesWritingBehindToOneJobCountEveryRun()
    {
        AdoJobStoreOptions retries = new() { MaxTransientRetries = 10, TransientRetryInterval = TimeSpan.FromMilliseconds(100) };
        await using AdoExecutionHistoryStore nodeA = await CreateStore(options => options.WriteBehindInterval = TimeSpan.FromMinutes(1), retries);
        await using AdoExecutionHistoryStore nodeB = await CreateStore(options => options.WriteBehindInterval = TimeSpan.FromMinutes(1), retries);

        const int Rounds = 5;
        const int RunsPerNode = 20;
        int finalFailures = 0;

        for (int round = 0; round < Rounds; round++)
        {
            for (int i = 0; i < RunsPerNode; i++)
            {
                bool failed = i % 4 == 0;
                finalFailures += failed ? 2 : 0;
                JobRunResult result = failed ? JobRunResult.Failed : JobRunResult.Succeeded;
                DateTimeOffset firedAt = Now.AddSeconds(round * RunsPerNode + i - Rounds * RunsPerNode);

                await nodeA.AddExecution(Run("contended", "a-" + round + "-" + i, firedAt, result));
                await nodeB.AddExecution(Run("contended", "b-" + round + "-" + i, firedAt, result) with { SchedulerInstanceId = "node-b" });
            }

            await Task.WhenAll(nodeA.Flush().AsTask(), nodeB.Flush().AsTask());
        }

        JobRunStatus status = await nodeA.GetJobRunStatus(schedulerName, new JobKey("contended", "outcome"));
        status.RunCount.Should().Be(2 * Rounds * RunsPerNode, "each node's runs were counted once, whichever flush committed first");
        status.FailureCount.Should().Be(finalFailures);

        TriggerRunStatus triggerStatus = await TriggerStatus(nodeA, "contended");
        triggerStatus.RunCount.Should().Be(2 * Rounds * RunsPerNode, "the trigger's row is raced for as its job's is, and counts every run once");
        triggerStatus.FailureCount.Should().Be(finalFailures);
        (await nodeA.QueryExecutions(Query() with { IncludeTotalCount = true, Take = 1 })).TotalCount
            .Should().Be(2 * Rounds * RunsPerNode, "a flush that went round again wrote its rows once");
    }

    // ---------------------------------------------------------------------------------------------

    private ExecutionStatisticsQuery Statistics() => new() { SchedulerName = schedulerName };

    private static async Task<long> RunCount(AdoExecutionHistoryStore store, ExecutionStatisticsQuery query)
    {
        return (await store.QueryExecutionStatistics(query)).Buckets.Sum(bucket => bucket.RunCount);
    }

    private ExecutionHistoryEntry Timed(string jobName, string entryId, DateTimeOffset firedAt, int milliseconds, JobRunResult result)
    {
        return Run(jobName, entryId, firedAt, result) with { Duration = TimeSpan.FromMilliseconds(milliseconds) };
    }

    private ExecutionHistoryQuery Query() => new() { SchedulerName = schedulerName };

    private ExecutionHistoryEntry Run(string jobName, string entryId, DateTimeOffset firedAt, JobRunResult result) => new(
        SchedulerName: schedulerName,
        SchedulerInstanceId: "node-a",
        JobGroup: "outcome",
        JobName: jobName,
        TriggerGroup: "outcome",
        TriggerName: jobName,
        FiredAtUtc: firedAt,
        Duration: TimeSpan.FromMilliseconds(1234),
        Succeeded: result is JobRunResult.Succeeded or JobRunResult.Skipped,
        ExceptionMessage: null)
    {
        EntryId = entryId,
        Result = result
    };

    private static async Task<List<string>> StatusNames(AdoExecutionHistoryStore store, JobRunStatusQuery query)
    {
        return (await store.QueryJobRunStatuses(query)).Items.Select(status => status.Job.Name).ToList();
    }

    /// <summary>One run of the job <c>outcome.report</c>, fired by the trigger <paramref name="triggerName" />.</summary>
    private ExecutionHistoryEntry Fired(string triggerName, string entryId, DateTimeOffset firedAt, JobRunResult result) =>
        Run("report", entryId, firedAt, result) with { TriggerName = triggerName };

    private async Task<TriggerRunStatus> TriggerStatus(AdoExecutionHistoryStore store, string triggerName)
    {
        PagedResult<TriggerRunStatus> page = await store.QueryTriggerRunStatuses(new TriggerRunStatusQuery
        {
            SchedulerName = schedulerName,
            Triggers = [new TriggerKey(triggerName, "outcome")]
        });

        return page.Items.Count > 0 ? page.Items[0] : null;
    }

    private static async Task<List<string>> TriggerNames(AdoExecutionHistoryStore store, TriggerRunStatusQuery query)
    {
        return (await store.QueryTriggerRunStatuses(query)).Items.Select(status => status.Trigger.Name).ToList();
    }

    /// <summary>A check-in row for this case's scheduler, replacing any earlier one of the node.</summary>
    private Task CheckIn(string instanceId, DateTimeOffset at)
    {
        return WithConnection(async conn =>
        {
            await driverDelegate.DeleteSchedulerState(conn, instanceId);
            return await driverDelegate.InsertSchedulerState(conn, instanceId, at, TimeSpan.FromSeconds(7.5));
        });
    }

    private async Task WithConnection(Func<ConnectionAndTransactionHolder, ValueTask<int>> action)
    {
        await using DbConnection connection = dbProvider.CreateConnection();
        await connection.OpenAsync();
        await action(new ConnectionAndTransactionHolder(connection, transaction: null, ownsResources: false));
    }

    private async ValueTask<AdoExecutionHistoryStore> CreateStore(
        Action<ExecutionHistoryOptions> configure,
        AdoJobStoreOptions storeOptions = null,
        string tablePrefix = "QRTZ_")
    {
        string connectionString = await PrepareDatabase();
        dbProvider = new DbProvider(DbProviderName, connectionString);

        driverDelegate = CreateDriverDelegate();
        driverDelegate.Initialize(new DriverDelegateContext
        {
            TablePrefix = tablePrefix,
            SchedulerName = schedulerName,
            InstanceId = "node-a",
            DbProvider = dbProvider,
            TypeLoader = new SimpleTypeLoader(),
        });

        ExecutionHistoryOptions options = new();
        configure(options);

        return new AdoExecutionHistoryStore(
            dbProvider,
            driverDelegate,
            Options.Create(options),
            Options.Create(new QuartzSchedulerOptions { InstanceName = schedulerName }),
            new FrozenClock(clock),
            loggerFactory: null,
            storeOptions is null ? null : Options.Create(storeOptions));
    }

    /// <summary>
    /// The case's frozen clock, with no timer that ever fires: the case sweeps where it says so.
    /// </summary>
    private sealed class FrozenClock(FakeTimeProvider inner) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period) => new NeverFiringTimer();

        private sealed class NeverFiringTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    /// <summary>
    /// The connection string the container this assembly started published, as the job store contract
    /// fixtures read it.
    /// </summary>
    protected static string ContainerConnectionString(string variableName)
    {
        string connectionString = Environment.GetEnvironmentVariable(variableName);

        connectionString.Should().NotBeNullOrWhiteSpace(
            "{0} is set by the container this assembly starts, so an empty one means the container for this leg "
            + "never started — run the fixture through its own QUARTZ_TEST_DATABASE leg",
            variableName);

        return connectionString;
    }
}

[TestFixture]
[NonParallelizable]
[Category("db-postgres")]
public sealed class PostgresExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    protected override string DbProviderName => DataSourceOptions.Providers.Npgsql;

    protected override StdAdoDelegate CreateDriverDelegate() => new PostgreSQLDelegate();

    protected override ValueTask<string> PrepareDatabase() => new(ContainerConnectionString("PG_CONNECTION_STRING"));
}

[TestFixture]
[NonParallelizable]
[Category("db-sqlserver")]
public sealed class SqlServerExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    protected override string DbProviderName => DataSourceOptions.Providers.SqlServer;

    protected override StdAdoDelegate CreateDriverDelegate() => new SqlServerDelegate();

    protected override ValueTask<string> PrepareDatabase() => new(ContainerConnectionString("MSSQL_CONNECTION_STRING"));
}

[TestFixture]
[NonParallelizable]
[Category("db-mysql")]
public sealed class MySqlExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    protected override string DbProviderName => DataSourceOptions.Providers.MySqlConnector;

    protected override StdAdoDelegate CreateDriverDelegate() => new MySQLDelegate();

    protected override ValueTask<string> PrepareDatabase() => new(ContainerConnectionString("MYSQL_CONNECTION_STRING"));
}

[TestFixture]
[NonParallelizable]
[Category("db-oracle")]
public sealed class OracleExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    protected override string DbProviderName => DataSourceOptions.Providers.Oracle;

    protected override StdAdoDelegate CreateDriverDelegate() => new OracleDelegate();

    /// <summary>The width <c>tables_oracle.sql</c> declares, which its <c>VARCHAR2</c> counts in bytes.</summary>
    protected override int? TextBytes => 4000;

    protected override ValueTask<string> PrepareDatabase() => new(ContainerConnectionString("ORACLE_CONNECTION_STRING"));
}

[TestFixture]
[NonParallelizable]
[Category("db-firebird")]
public sealed class FirebirdExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    protected override string DbProviderName => DataSourceOptions.Providers.Firebird;

    protected override StdAdoDelegate CreateDriverDelegate() => new FirebirdDelegate();

    /// <summary>
    /// The width <c>tables_firebird.sql</c> declares. The fixture's database has no default character set,
    /// where a <c>VARCHAR</c> counts bytes.
    /// </summary>
    protected override int? TextBytes => 1000;

    protected override ValueTask<string> PrepareDatabase() => new(ContainerConnectionString("FIREBIRD_CONNECTION_STRING"));
}

/// <summary>
/// The SQLite leg, on a file built from the fresh-install script — the one dialect that needs no container.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("db-sqlite")]
public sealed class SqliteExecutionOutcomeRoundTripTest : ExecutionOutcomeRoundTripTest
{
    private SqliteTestDatabase database;

    protected override string DbProviderName => "SQLite-Microsoft";

    protected override StdAdoDelegate CreateDriverDelegate() => new SQLiteDelegate();

    protected override async ValueTask<string> PrepareDatabase()
    {
        if (database is not null)
        {
            return database.ConnectionString;
        }

        database = new SqliteTestDatabase("execution-outcome");

        string path = File.Exists("../../../../database/tables/tables_sqlite.sql")
            ? "../../../../database/tables/tables_sqlite.sql"
            : "../../../../../database/tables/tables_sqlite.sql";

        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = new(await File.ReadAllTextAsync(path), connection);
        await command.ExecuteNonQueryAsync();

        return database.ConnectionString;
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database?.Dispose();
        database = null;
    }
}
