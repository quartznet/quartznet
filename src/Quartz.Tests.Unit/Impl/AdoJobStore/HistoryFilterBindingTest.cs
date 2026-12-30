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

using System.Data.Common;
using System.Text.RegularExpressions;

using FakeItEasy;

using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// The statements a filtered history page, misfire page and chart are read with: which predicates they
/// carry, and the order their parameters are bound in.
/// </summary>
/// <remarks>
/// A provider with <c>BindByName</c> off takes its parameters by position, so every predicate appends its
/// text and its values in step. A predicate whose values were bound out of order is silent on every
/// driver Quartz describes, which all bind by name, and wrong on the one a caller describes themselves.
/// </remarks>
public sealed partial class HistoryFilterBindingTest
{
    /// <summary>The suffix the trigger's own branch of a read with its backfills gives its placeholders.</summary>
    private const string OwnBranch = "Own";

    /// <summary>The suffix the slots' branch gives its placeholders.</summary>
    private const string SlotBranch = "Slot";

    /// <summary>
    /// A trigger and its slots ORed in one predicate, the slots' half opened after the OR: what a read with
    /// backfills must never issue.
    /// </summary>
    private const string OrForm = $" OR ({AdoConstants.ColumnTriggerGroup} = ";

    /// <summary>
    /// The longest name Oracle binds: 30 bytes, and every name here is ASCII. The longest the store binds is
    /// <c>historyStatisticsSucceededSlot</c>, at exactly 30.
    /// </summary>
    private const int OracleBindNameLimit = 30;

    /// <summary>The execution history as a statement with the tests' prefix names it.</summary>
    private const string ExecutionHistoryTable = $"QRTZ_{AdoConstants.TableExecutionHistory}";

    /// <summary>The misfire history as a statement with the tests' prefix names it.</summary>
    private const string MisfireHistoryTable = $"QRTZ_{AdoConstants.TableMisfireHistory}";

    /// <summary>The optimizer hint MySQL opens each block of a count or the run statistics of one trigger's executions with.</summary>
    private const string ExecutionsTriggerIndexHint = $"/*+ INDEX({ExecutionHistoryTable} IDX_QRTZ_EH_TRIG_TIME) */ ";

    /// <summary>The optimizer hint MySQL opens each block of a page of one trigger's misfires with.</summary>
    private const string MisfiresPageHint = $"/*+ NO_ORDER_INDEX({MisfireHistoryTable} IDX_QRTZ_MH_MISFIRE_TIME) */ ";

    /// <summary>The optimizer hint MySQL opens each block of a count of one trigger's misfires with.</summary>
    private const string MisfiresTriggerIndexHint = $"/*+ INDEX({MisfireHistoryTable} IDX_QRTZ_MH_TRIG_TIME) */ ";

    private StdAdoDelegate adoDelegate = null!;
    private FakeCommand command = null!;
    private ConnectionAndTransactionHolder conn = null!;
    private IDbProvider dbProvider = null!;

    [SetUp]
    public void SetUp()
    {
        command = new FakeCommand();

        dbProvider = A.Fake<IDbProvider>();
        A.CallTo(() => dbProvider.Metadata).Returns(new DbMetadata { BindByName = true, ParameterNamePrefix = "@" });
        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        adoDelegate = Initialized(new StdAdoDelegate());

        conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        DbDataReader reader = A.Fake<DbDataReader>();
        A.CallTo(() => reader.ReadAsync(A<CancellationToken>._)).Returns(false);
        command.Reader = reader;
    }

    [TearDown]
    public void TearDown()
    {
        command.Dispose();
        conn.Dispose();
    }

    [Test]
    public async Task ATriggerAndAFiringAreMatchedByEquality()
    {
        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            FireInstanceId = "node-a-17"
        });

        command.CommandText.Should()
            .Contain($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName}")
            .And.Contain($" AND {AdoConstants.ColumnFireInstanceId} = @{SqlParameters.HistoryFireInstanceId}")
            .And.NotContain(" LIKE ", "an exact filter is an equality the database can seek on, never a pattern");
        Bound().Should().Contain([
            (SqlParameters.TriggerGroup, "nightly"),
            (SqlParameters.TriggerName, "at-midnight"),
            (SqlParameters.HistoryFireInstanceId, "node-a-17")
        ]);
    }

    [Test]
    public async Task EveryFilterIsBoundInTheOrderTheStatementNamesIt()
    {
        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            SchedulerInstanceId = "node-a",
            JobContains = "night",
            TriggerContains = "mid",
            FailedFinally = true,
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("at-midnight", "nightly"),
            FireInstanceId = "node-a-17",
            FiredFrom = DateTimeOffset.UnixEpoch,
            FiredBefore = DateTimeOffset.UnixEpoch.AddDays(1),
            Results = [JobRunResult.Failed, JobRunResult.Cancelled]
        });

        AssertBoundInStatementOrder(SqlParameters.TriggerGroup, SqlParameters.TriggerName, SqlParameters.HistoryFireInstanceId);
    }

    [Test]
    public async Task TheMisfireListingBindsItsTriggerInStatementOrder()
    {
        await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            SchedulerInstanceId = "node-a",
            TriggerContains = "mid",
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("at-midnight", "nightly"),
            Reasons = [MisfireReason.Missed, MisfireReason.Vetoed]
        }, DateTimeOffset.UnixEpoch);

        command.CommandText.Should().Contain(StdAdoConstants.SqlHistoryTriggerPredicate);
        AssertBoundInStatementOrder(SqlParameters.TriggerGroup, SqlParameters.TriggerName);
    }

    [Test]
    public async Task TheRunStatisticsBindTheTriggerAndTheFiringInStatementOrder()
    {
        await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery
        {
            SchedulerName = "TESTSCHED",
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("at-midnight", "nightly"),
            FireInstanceId = "node-a-17",
            JobGroup = "reports",
            Results = [JobRunResult.Failed]
        }, DateTimeOffset.UnixEpoch);

        command.CommandText.Should().Contain(StdAdoConstants.SqlHistoryTriggerPredicate)
            .And.Contain(StdAdoConstants.SqlExecutionHistoryFireInstancePredicate)
            .And.NotContain(StdAdoConstants.SqlExecutionStatisticsBetweenBranches, "an exact trigger is one range of the index");
        AssertBoundInStatementOrder(SqlParameters.TriggerGroup, SqlParameters.TriggerName, SqlParameters.HistoryFireInstanceId);
    }

    /// <summary>
    /// A trigger with its backfills is read as two branches of a <c>UNION ALL</c>, the trigger's own rows and its
    /// slots' rows, never as the two halves ORed. Each branch carries every filter, is paged to the outer page's
    /// end and the row after it, and suffixes its placeholders, so the statement names each parameter once.
    /// </summary>
    [Test]
    public async Task ATriggerWithItsBackfillsIsReadAsTwoBranchesThatEachNameEveryFilterOnce()
    {
        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            SchedulerInstanceId = "node-a",
            JobContains = "night",
            TriggerContains = "off",
            FailedFinally = false,
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("50%_off![x]", "nightly"),
            IncludeBackfills = true,
            FireInstanceId = "node-a-17",
            Origin = FiringOrigin.Backfill,
            ExceptionType = "System.TimeoutException",
            FiredFrom = DateTimeOffset.UnixEpoch,
            FiredBefore = DateTimeOffset.UnixEpoch.AddDays(1),
            Results = [JobRunResult.Failed, JobRunResult.Cancelled],
            Skip = 50,
            Take = 25
        });

        command.CommandText.Should().Contain(" UNION ALL ")
            .And.NotContain(OrForm,
                "with the halves ORed, no index hands a database the rows in fire-time order, so it reads and sorts them all");
        command.CommandText.Should().Contain($" AND {AdoConstants.ColumnFiredTime} >= @{SqlParameters.HistoryCutoff}{OwnBranch}",
                "the trigger's own branch bounds the column IDX_QRTZ_EH_TRIG_TIME seeks on")
            .And.Contain($" AND {AdoConstants.ColumnFiredTime} + 0 >= @{SqlParameters.HistoryCutoff}{SlotBranch}",
                "the slots' branch bounds an expression, so that no planner walks IDX_QRTZ_EH_FIRED_TIME for it")
            .And.Contain($" ORDER BY {AdoConstants.ColumnFiredTime} + 0 DESC, {AdoConstants.ColumnEntryId} DESC",
                "and orders by one, for the same reason");

        Bound().Should().Contain([
            (SqlParameters.TriggerGroup + OwnBranch, "nightly"),
            (SqlParameters.TriggerName + OwnBranch, "50%_off![x]"),
            (SqlParameters.HistoryBackfillGroup + SlotBranch, "backfill:nightly"),
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "50!%!_off!![x]@%"),
            (SqlParameters.HistoryBackfillNestedSlot + SlotBranch, "50!%!_off!![x]@%@%"),
            (SqlParameters.PageSkip + OwnBranch, 0),
            (SqlParameters.PageTake + OwnBranch, 76),
            (SqlParameters.PageSkip + SlotBranch, 0),
            (SqlParameters.PageTake + SlotBranch, 76),
            (SqlParameters.PageSkip, 50),
            (SqlParameters.PageTake, 26)
        ], "each branch reads up to the page's last row and the one after it, which the page itself reads");

        List<string> names = Bound().Select(parameter => parameter.Name).ToList();
        names.Should().NotContain(SqlParameters.HistoryBackfillGroup + OwnBranch, "the trigger's own branch is the exact match")
            .And.NotContain(SqlParameters.TriggerName + SlotBranch, "the slots' branch is the slot patterns");
        foreach (string filter in (string[])
                 [
                     SqlParameters.SchedulerName, SqlParameters.HistoryCutoff, SqlParameters.HistoryNode, SqlParameters.HistoryJobContains,
                     SqlParameters.HistoryTriggerContains, SqlParameters.Succeeded, SqlParameters.HistoryRetryScheduled, SqlParameters.JobGroup,
                     SqlParameters.JobName, SqlParameters.HistoryFireInstanceId, SqlParameters.HistoryOrigin, SqlParameters.HistoryExceptionType,
                     SqlParameters.HistoryFiredFrom, SqlParameters.HistoryFiredBefore, SqlParameters.HistoryLegacyFailed
                 ])
        {
            names.Should().Contain([filter + OwnBranch, filter + SlotBranch], "both branches apply {0}", filter);
        }

        AssertBoundInStatementOrder(SqlParameters.TriggerGroup + OwnBranch, SqlParameters.HistoryBackfillSlot + SlotBranch);
    }

    [Test]
    public async Task SqliteBindsTheBranchesPagesInTheOrderItsPagingNamesThem()
    {
        adoDelegate = Initialized(new SQLiteDelegate());

        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            IncludeBackfills = true,
            Skip = 10,
            Take = 5
        });

        command.CommandText.Should().Contain($" LIMIT @{SqlParameters.PageTake}{OwnBranch} OFFSET @{SqlParameters.PageSkip}{OwnBranch}",
            "a branch is paged by the dialect's own clause, its names suffixed");
        AssertBoundInStatementOrder(SqlParameters.PageTake + OwnBranch, SqlParameters.PageSkip + SlotBranch, SqlParameters.PageTake);
    }

    [Test]
    public async Task APageWithNoEndReadsBothBranchesWhole()
    {
        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            IncludeBackfills = true,
            Skip = 3,
            Take = PagedQuery.All
        });

        command.CommandText.Should().Contain(" UNION ALL ")
            .And.NotContain(SqlParameters.PageTake, "nothing bounds the page, so nothing bounds a branch")
            .And.NotContain(SqlParameters.PageSkip + OwnBranch);
        Bound().Should().Contain((SqlParameters.PageSkip, 3));
        AssertBoundInStatementOrder(SqlParameters.TriggerGroup + OwnBranch, SqlParameters.HistoryBackfillGroup + SlotBranch, SqlParameters.PageSkip);
    }

    [Test]
    public async Task TheCountOfATriggerWithItsBackfillsCountsTheTwoBranches()
    {
        Func<Task> count = async () => await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            IncludeBackfills = true,
            Results = [JobRunResult.Failed],
            Take = 0,
            IncludeTotalCount = true
        });

        // The fake command has no scalar to give; the statement is what is asked about.
        await count.Should().ThrowAsync<NotSupportedException>();

        command.CommandText.Should().StartWith("SELECT COUNT(*) FROM (")
            .And.Contain(" UNION ALL ")
            .And.NotContain(OrForm, "the count reads the two ranges the page reads")
            .And.NotContain(" ORDER BY ");
        Bound().Should().Contain([
            (SqlParameters.TriggerName + OwnBranch, "at-midnight"),
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "at-midnight@%")
        ]);
        AssertBoundInStatementOrder(SqlParameters.HistoryLegacyFailed + OwnBranch, SqlParameters.HistoryLegacyFailed + SlotBranch);
    }

    [Test]
    public async Task SqlServerEscapesTheBracketOfATriggerNameInItsSlotPatterns()
    {
        adoDelegate = Initialized(new SqlServerDelegate());

        await Read(new ExecutionHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("[ab]c", "nightly"),
            IncludeBackfills = true
        });

        Bound().Should().Contain([
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "![ab]c@%"),
            (SqlParameters.HistoryBackfillNestedSlot + SlotBranch, "![ab]c@%@%")
        ], "T-SQL reads [ as the start of a character class, so [ab]c@% would match ac@ and a slot");
    }

    /// <summary>
    /// A trigger's misfires with its backfills are read as its executions are: two branches of a <c>UNION ALL</c>,
    /// each with every filter of the listing, paged to the outer page's end and the row after it, its placeholders
    /// suffixed. Each selects <c>ENTRY_ID</c> as well, which the union is ordered by on a tie.
    /// </summary>
    [Test]
    public async Task ATriggersMisfiresWithItsBackfillsAreReadAsTwoBranchesThatEachNameEveryFilterOnce()
    {
        await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            SchedulerInstanceId = "node-a",
            TriggerContains = "off",
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("50%_off![x]", "nightly"),
            IncludeBackfills = true,
            Reasons = [MisfireReason.Missed, MisfireReason.Vetoed],
            Skip = 50,
            Take = 25
        }, DateTimeOffset.UnixEpoch);

        command.CommandText.Should().Contain(" UNION ALL ")
            .And.NotContain(OrForm,
                "with the halves ORed, no index hands a database the misfires in time order, so it reads and sorts them all");
        command.CommandText.Should().Contain($" AND {AdoConstants.ColumnMisfireTime} >= @{SqlParameters.HistoryCutoff}{OwnBranch}",
                "the trigger's own branch bounds the column IDX_QRTZ_MH_TRIG_TIME seeks on")
            .And.Contain($" AND {AdoConstants.ColumnMisfireTime} + 0 >= @{SqlParameters.HistoryCutoff}{SlotBranch}",
                "the slots' branch bounds an expression, so that no planner walks IDX_QRTZ_MH_MISFIRE_TIME for it")
            .And.Contain($" ORDER BY {AdoConstants.ColumnMisfireTime} + 0 DESC, {AdoConstants.ColumnEntryId} DESC",
                "and orders by one, for the same reason")
            .And.EndWith($"{StdAdoConstants.SqlMisfireHistoryAfterBranches}{StdAdoConstants.SqlOrderByMisfireHistory} OFFSET @{SqlParameters.PageSkip} ROWS FETCH NEXT @{SqlParameters.PageTake} ROWS ONLY",
                "the union is ordered and paged once, in the listing's order");

        Bound().Should().Contain([
            (SqlParameters.TriggerGroup + OwnBranch, "nightly"),
            (SqlParameters.TriggerName + OwnBranch, "50%_off![x]"),
            (SqlParameters.HistoryBackfillGroup + SlotBranch, "backfill:nightly"),
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "50!%!_off!![x]@%"),
            (SqlParameters.HistoryBackfillNestedSlot + SlotBranch, "50!%!_off!![x]@%@%"),
            (SqlParameters.PageSkip + OwnBranch, 0),
            (SqlParameters.PageTake + OwnBranch, 76),
            (SqlParameters.PageSkip + SlotBranch, 0),
            (SqlParameters.PageTake + SlotBranch, 76),
            (SqlParameters.PageSkip, 50),
            (SqlParameters.PageTake, 26)
        ], "each branch reads up to the page's last row and the one after it, which the page itself reads");

        List<string> names = Bound().Select(parameter => parameter.Name).ToList();
        names.Should().NotContain(SqlParameters.HistoryBackfillGroup + OwnBranch, "the trigger's own branch is the exact match")
            .And.NotContain(SqlParameters.TriggerName + SlotBranch, "the slots' branch is the slot patterns");
        foreach (string filter in (string[])
                 [
                     SqlParameters.SchedulerName, SqlParameters.HistoryCutoff, SqlParameters.HistoryNode, SqlParameters.HistoryTriggerContains,
                     SqlParameters.JobGroup, SqlParameters.JobName, SqlParameters.HistoryReasonMissed, SqlParameters.HistoryReasonVetoed
                 ])
        {
            names.Should().Contain([filter + OwnBranch, filter + SlotBranch], "both branches apply {0}", filter);
        }

        AssertBoundInStatementOrder(SqlParameters.TriggerGroup + OwnBranch, SqlParameters.HistoryBackfillSlot + SlotBranch);
    }

    [Test]
    public async Task APageOfMisfiresWithNoEndReadsBothBranchesWhole()
    {
        adoDelegate = Initialized(new SQLiteDelegate());

        await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            IncludeBackfills = true,
            Skip = 3,
            Take = PagedQuery.All
        }, DateTimeOffset.UnixEpoch);

        command.CommandText.Should().Contain(" UNION ALL ")
            .And.NotContain(SqlParameters.PageTake, "nothing bounds the page, so nothing bounds a branch")
            .And.NotContain(SqlParameters.PageSkip + OwnBranch);
        Bound().Should().Contain((SqlParameters.PageSkip, 3));
        AssertBoundInStatementOrder(SqlParameters.TriggerGroup + OwnBranch, SqlParameters.HistoryBackfillGroup + SlotBranch, SqlParameters.PageSkip);
    }

    [Test]
    public async Task TheCountOfATriggersMisfiresWithItsBackfillsCountsTheTwoBranches()
    {
        Func<Task> count = async () => await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery
        {
            SchedulerName = "TESTSCHED",
            Trigger = new TriggerKey("at-midnight", "nightly"),
            IncludeBackfills = true,
            Reasons = [MisfireReason.Overlap],
            Take = 0,
            IncludeTotalCount = true
        }, DateTimeOffset.UnixEpoch);

        // The fake command has no scalar to give; the statement is what is asked about.
        await count.Should().ThrowAsync<NotSupportedException>();

        command.CommandText.Should().StartWith("SELECT COUNT(*) FROM (")
            .And.Contain($" FROM QRTZ_{AdoConstants.TableMisfireHistory} WHERE ")
            .And.Contain(" UNION ALL ")
            .And.NotContain(OrForm, "the count reads the two ranges the page reads")
            .And.NotContain(" ORDER BY ");
        Bound().Should().Contain([
            (SqlParameters.TriggerName + OwnBranch, "at-midnight"),
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "at-midnight@%")
        ]);
        AssertBoundInStatementOrder(SqlParameters.HistoryReasonOverlap + OwnBranch, SqlParameters.HistoryReasonOverlap + SlotBranch);
    }

    /// <summary>
    /// The run statistics of a trigger with its backfills read the rows the listing reads, the trigger's own and
    /// its slots', as two branches of a <c>UNION ALL</c> inside the head's derived table, never as the two halves
    /// ORed. Each branch carries every filter and the job group, and suffixes its placeholders, those of its
    /// SELECT list too, so the statement names each parameter once, on every dialect's bucket expression.
    /// </summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task TheRunStatisticsOfATriggerWithItsBackfillsReadTwoBranchesThatEachNameEveryFilterOnce(Func<StdAdoDelegate> dialect)
    {
        adoDelegate = Initialized(dialect());
        TimeSpan bucketSize = TimeSpan.FromMinutes(5);

        await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery
        {
            SchedulerName = "TESTSCHED",
            SchedulerInstanceId = "node-a",
            JobContains = "night",
            TriggerContains = "off",
            FailedFinally = false,
            Job = new JobKey("nightly-report", "reports"),
            Trigger = new TriggerKey("50%_off!", "nightly"),
            IncludeBackfills = true,
            FireInstanceId = "node-a-17",
            JobGroup = "reports",
            FiredFrom = DateTimeOffset.UnixEpoch,
            FiredBefore = DateTimeOffset.UnixEpoch.AddDays(1),
            Results = [JobRunResult.Failed, JobRunResult.Cancelled],
            BucketSize = bucketSize
        }, DateTimeOffset.UnixEpoch);

        bool aggregate = adoDelegate.HistoryHasPercentileAggregate;
        command.CommandText.Should()
            .StartWith(aggregate ? StdAdoConstants.SqlSelectExecutionStatisticsAggregate : StdAdoConstants.SqlSelectExecutionStatisticsRanked)
            .And.EndWith((aggregate ? StdAdoConstants.SqlSelectExecutionStatisticsAggregateTail : StdAdoConstants.SqlSelectExecutionStatisticsRankedTail)
                         + adoDelegate.HistoryTriggerStatisticsHint,
                "the union is the rows the head's derived table holds, which the tail reads as it reads one read's")
            .And.Contain(StdAdoConstants.SqlExecutionStatisticsBetweenBranches)
            .And.NotContain(OrForm,
                "with the halves ORed, SQLite walks every trigger's rows by fire time, a rarely firing trigger's included");
        command.CommandText.Should().Contain($" AND {AdoConstants.ColumnFiredTime} >= @{SqlParameters.HistoryCutoff}{OwnBranch}",
                "the trigger's own branch bounds the column IDX_QRTZ_EH_TRIG_TIME seeks on")
            .And.Contain($" AND {AdoConstants.ColumnFiredTime} + 0 >= @{SqlParameters.HistoryCutoff}{SlotBranch}",
                "the slots' branch bounds an expression, so that no planner walks IDX_QRTZ_EH_FIRED_TIME for it");

        Bound().Should().Contain([
            (SqlParameters.HistoryBucketSize + OwnBranch, bucketSize.Ticks),
            (SqlParameters.TriggerGroup + OwnBranch, "nightly"),
            (SqlParameters.TriggerName + OwnBranch, "50%_off!"),
            (SqlParameters.HistoryJobGroup + OwnBranch, "reports"),
            (SqlParameters.HistoryBucketSize + SlotBranch, bucketSize.Ticks),
            (SqlParameters.HistoryBackfillGroup + SlotBranch, "backfill:nightly"),
            (SqlParameters.HistoryBackfillSlot + SlotBranch, "50!%!_off!!@%"),
            (SqlParameters.HistoryBackfillNestedSlot + SlotBranch, "50!%!_off!!@%@%"),
            (SqlParameters.HistoryJobGroup + SlotBranch, "reports")
        ], "each branch's SELECT list names the bucket size as its WHERE names its filters");

        List<string> names = Bound().Select(parameter => parameter.Name).ToList();
        names.Should().OnlyHaveUniqueItems("a provider that binds by name takes one value per name");
        names.Should().NotContain(SqlParameters.HistoryBackfillGroup + OwnBranch, "the trigger's own branch is the exact match")
            .And.NotContain(SqlParameters.TriggerName + SlotBranch, "the slots' branch is the slot patterns");
        foreach (string filter in (string[])
                 [
                     SqlParameters.SchedulerName, SqlParameters.HistoryCutoff, SqlParameters.HistoryNode, SqlParameters.HistoryJobContains,
                     SqlParameters.HistoryTriggerContains, SqlParameters.Succeeded, SqlParameters.HistoryRetryScheduled, SqlParameters.JobGroup,
                     SqlParameters.JobName, SqlParameters.HistoryFireInstanceId, SqlParameters.HistoryFiredFrom, SqlParameters.HistoryFiredBefore,
                     SqlParameters.HistoryLegacyFailed, SqlParameters.HistoryJobGroup, SqlParameters.HistoryBucketSize,
                     SqlParameters.HistoryStatisticsSucceeded
                 ])
        {
            names.Should().Contain([filter + OwnBranch, filter + SlotBranch], "both branches apply {0}", filter);
        }

        AssertBoundInStatementOrder(
            SqlParameters.HistoryBucketSize + OwnBranch,
            SqlParameters.HistoryStatisticsSucceeded + OwnBranch,
            SqlParameters.SchedulerName + OwnBranch,
            SqlParameters.HistoryBucketSize + SlotBranch,
            SqlParameters.HistoryBackfillSlot + SlotBranch);
        names.IndexOf(SqlParameters.HistoryJobGroup + OwnBranch).Should().BeLessThan(names.IndexOf(SqlParameters.HistoryBucketSize + SlotBranch),
            "the trigger's own branch, its job group last, comes before the slots' branch");
    }

    /// <summary>
    /// The ranking of jobs reads its rows as the run statistics do, two branches for a trigger with its backfills, and
    /// ends with the dialect's paging, whose parameters are bound last. SQL Server's recompile hint follows that.
    /// </summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task TheRankingOfJobsBindsItsFiltersThenItsPage(Func<StdAdoDelegate> dialect)
    {
        adoDelegate = Initialized(dialect());

        foreach (bool includeBackfills in (bool[]) [false, true])
        {
            command.Parameters.Clear();
            await adoDelegate.SelectJobExecutionStatistics(conn, new JobExecutionStatisticsQuery
            {
                SchedulerName = "TESTSCHED",
                SchedulerInstanceId = "node-a",
                Trigger = new TriggerKey("at-midnight", "nightly"),
                IncludeBackfills = includeBackfills,
                JobGroup = "reports",
                Results = [JobRunResult.Failed],
                Take = 7
            }, DateTimeOffset.UnixEpoch);

            command.CommandText.Should().StartWith(StdAdoConstants.SqlSelectJobStatistics)
                .And.Contain(StdAdoConstants.SqlSelectJobStatisticsByFailuresTail)
                .And.NotContain(OrForm);
            command.CommandText.Contains(StdAdoConstants.SqlExecutionStatisticsBetweenBranches, StringComparison.Ordinal).Should().Be(includeBackfills);
            command.CommandText.EndsWith(" OPTION (RECOMPILE)", StringComparison.Ordinal).Should().Be(adoDelegate is SqlServerDelegate);
            command.CommandText.Contains(ExecutionsTriggerIndexHint, StringComparison.Ordinal).Should().Be(adoDelegate is MySQLDelegate);

            Bound().Should().Contain([(SqlParameters.PageSkip, 0), (SqlParameters.PageTake, 7)])
                .And.NotContain(parameter => parameter.Name.StartsWith(SqlParameters.HistoryBucketSize, StringComparison.Ordinal), "a ranking has no bucket");
            AssertBoundInStatementOrder(SqlParameters.PageSkip, SqlParameters.PageTake);
        }

        command.Parameters.Clear();
        await adoDelegate.SelectJobExecutionStatistics(conn, new JobExecutionStatisticsQuery
        {
            SchedulerName = "TESTSCHED",
            Order = JobExecutionStatisticsOrder.LongestTotalDuration
        }, DateTimeOffset.UnixEpoch);
        command.CommandText.Should().Contain(StdAdoConstants.SqlSelectJobStatisticsByDurationTail)
            .And.NotContain(" OPTION (", "a whole scheduler's ranking has no trigger to be planned for");
    }

    /// <summary>
    /// SQL Server compiles a trigger's run statistics for that trigger, with and without its backfills: their
    /// statement ends with <c>OPTION (RECOMPILE)</c>. Every other dialect's ends with the tail, as before. A whole
    /// scheduler's statistics, and a trigger's history page and count, carry no hint on any dialect.
    /// </summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task OnlySqlServerCompilesATriggersRunStatisticsForThatTrigger(Func<StdAdoDelegate> dialect)
    {
        adoDelegate = Initialized(dialect());
        string tail = adoDelegate.HistoryHasPercentileAggregate
            ? StdAdoConstants.SqlSelectExecutionStatisticsAggregateTail
            : StdAdoConstants.SqlSelectExecutionStatisticsRankedTail;
        bool sqlServer = adoDelegate is SqlServerDelegate;
        TriggerKey trigger = new("at-midnight", "nightly");

        foreach (bool includeBackfills in (bool[]) [false, true])
        {
            command.Parameters.Clear();
            await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery
            {
                SchedulerName = "TESTSCHED",
                Trigger = trigger,
                IncludeBackfills = includeBackfills
            }, DateTimeOffset.UnixEpoch);

            if (sqlServer)
            {
                command.CommandText.Should().EndWith(tail + " OPTION (RECOMPILE)",
                    "SQL Server caches one plan for every trigger's statistics, sized for whichever trigger compiled it");
            }
            else
            {
                command.CommandText.Should().EndWith(tail).And.NotContain(" OPTION (", "no other dialect's statement changes");
            }

            AssertBoundInStatementOrder(SqlParameters.HistoryBucketSize + (includeBackfills ? OwnBranch : string.Empty));
        }

        command.Parameters.Clear();
        await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery { SchedulerName = "TESTSCHED" }, DateTimeOffset.UnixEpoch);
        command.CommandText.Should().EndWith(tail, "a whole scheduler's statistics have no trigger to be planned for");

        foreach (bool includeBackfills in (bool[]) [false, true])
        {
            command.Parameters.Clear();
            await Read(new ExecutionHistoryQuery { SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = includeBackfills, Take = 25 });
            command.CommandText.Should().NotContain(" OPTION (", "a page reads a range of the index in its order, whichever trigger compiled it");

            command.Parameters.Clear();
            Func<Task> count = async () => await Read(new ExecutionHistoryQuery
            {
                SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = includeBackfills, Take = 0, IncludeTotalCount = true
            });

            // The fake command has no scalar to give; the statement is what is asked about.
            await count.Should().ThrowAsync<NotSupportedException>();
            command.CommandText.Should().Contain(" COUNT(*) FROM ").And.NotContain(" OPTION (", "so does a count");
        }
    }

    /// <summary>
    /// MySQL reads one trigger's history through the trigger indexes. Every query block of a count, a misfire page or
    /// the run statistics of one trigger opens with an optimizer hint for the table it reads, each branch of a read
    /// with its backfills and each read of rows of the statistics included. A misfire page's keeps the time index from
    /// ordering it, and a count's and the statistics' name the trigger index. An execution page carries none, which
    /// without the optional trigger index would leave it no ordered read. The hint names the table as the block names
    /// it. No other dialect's statement carries a hint.
    /// </summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task OnlyMySqlHintsEveryBlockThatReadsATriggersHistoryToTheTriggerIndex(Func<StdAdoDelegate> dialect)
    {
        adoDelegate = Initialized(dialect());
        bool mySql = adoDelegate is MySQLDelegate;
        string? executions = mySql ? ExecutionsTriggerIndexHint : null;
        string? misfiresPage = mySql ? MisfiresPageHint : null;
        string? misfires = mySql ? MisfiresTriggerIndexHint : null;
        TriggerKey trigger = new("at-midnight", "nightly");

        foreach (bool includeBackfills in (bool[]) [false, true])
        {
            int blocks = includeBackfills ? 2 : 1;
            ExecutionHistoryQuery page = new()
            {
                SchedulerName = "TESTSCHED", SchedulerInstanceId = "node-a", Trigger = trigger, IncludeBackfills = includeBackfills,
                Results = [JobRunResult.Failed], Skip = 50, Take = 25
            };

            command.Parameters.Clear();
            await Read(page);
            AssertEveryBlockHinted(ExecutionHistoryTable, hint: null, blocks);
            AssertBoundInStatementOrder(SqlParameters.TriggerGroup + (includeBackfills ? OwnBranch : string.Empty));

            await CountOf(() => Read(page with { Take = 0, IncludeTotalCount = true }));
            AssertEveryBlockHinted(ExecutionHistoryTable, executions, blocks);

            MisfireHistoryQuery misfirePage = new()
            {
                SchedulerName = "TESTSCHED", SchedulerInstanceId = "node-a", Trigger = trigger, IncludeBackfills = includeBackfills,
                Reasons = [MisfireReason.Missed], Skip = 50, Take = 25
            };

            command.Parameters.Clear();
            await adoDelegate.SelectMisfireHistory(conn, misfirePage, DateTimeOffset.UnixEpoch);
            AssertEveryBlockHinted(MisfireHistoryTable, misfiresPage, blocks);
            AssertBoundInStatementOrder(SqlParameters.TriggerGroup + (includeBackfills ? OwnBranch : string.Empty));

            await CountOf(() => adoDelegate.SelectMisfireHistory(conn, misfirePage with { Take = 0, IncludeTotalCount = true }, DateTimeOffset.UnixEpoch));
            AssertEveryBlockHinted(MisfireHistoryTable, misfires, blocks);

            command.Parameters.Clear();
            await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery
            {
                SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = includeBackfills, JobGroup = "reports"
            }, DateTimeOffset.UnixEpoch);
            AssertEveryBlockHinted(ExecutionHistoryTable, executions, blocks);
            AssertBoundInStatementOrder(SqlParameters.HistoryBucketSize + (includeBackfills ? OwnBranch : string.Empty));
        }
    }

    /// <summary>
    /// A read that names no trigger carries no hint, and neither does a read that names a firing:
    /// <c>IDX_QRTZ_EH_FIRE_INST</c> finds that firing's rows, which the trigger index would find only by walking
    /// every row of a busy trigger.
    /// </summary>
    [Test]
    public async Task MySqlHintsNoReadThatNamesNoTriggerOrNamesAFiring()
    {
        adoDelegate = Initialized(new MySQLDelegate());
        TriggerKey trigger = new("at-midnight", "nightly");

        foreach (bool includeBackfills in (bool[]) [false, true])
        {
            ExecutionHistoryQuery firing = new()
            {
                SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = includeBackfills, FireInstanceId = "node-a-17", Take = 25
            };

            command.Parameters.Clear();
            await Read(firing);
            command.CommandText.Should().Contain(StdAdoConstants.SqlExecutionHistoryFireInstancePredicate)
                .And.NotContain("/*+", "the firing index answers a read of one firing");

            await CountOf(() => Read(firing with { Take = 0, IncludeTotalCount = true }));
            command.CommandText.Should().NotContain("/*+", "and its count");

            command.Parameters.Clear();
            await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery
            {
                SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = includeBackfills, FireInstanceId = "node-a-17"
            }, DateTimeOffset.UnixEpoch);
            command.CommandText.Should().NotContain("/*+", "and the statistics of its runs");
        }

        command.Parameters.Clear();
        await Read(new ExecutionHistoryQuery { SchedulerName = "TESTSCHED", Job = new JobKey("nightly-report", "reports"), IncludeBackfills = true, Take = 25 });
        command.CommandText.Should().NotContain("/*+", "a job's executions are not one trigger's");

        await CountOf(() => Read(new ExecutionHistoryQuery { SchedulerName = "TESTSCHED", Take = 0, IncludeTotalCount = true }));
        command.CommandText.Should().NotContain("/*+", "nor are a whole scheduler's");

        command.Parameters.Clear();
        await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery { SchedulerName = "TESTSCHED", IncludeBackfills = true, Take = 25 }, DateTimeOffset.UnixEpoch);
        command.CommandText.Should().NotContain("/*+", "a whole scheduler's misfires are not one trigger's");

        command.Parameters.Clear();
        await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery { SchedulerName = "TESTSCHED" }, DateTimeOffset.UnixEpoch);
        command.CommandText.Should().NotContain("/*+", "nor are a whole scheduler's run statistics");
    }

    /// <summary>
    /// A table prefix qualified with a database: the statement reads the qualified table, and the hint names the table
    /// and the index without the database, because MySQL takes no schema in a hint's table name.
    /// </summary>
    [Test]
    public async Task MySqlHintsNameTheTableWithoutTheDatabaseOfAQualifiedPrefix()
    {
        adoDelegate = Initialized(new MySQLDelegate(), tablePrefix: "quartz.QRTZ_");
        TriggerKey trigger = new("at-midnight", "nightly");

        await CountOf(() => Read(new ExecutionHistoryQuery { SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = true, Take = 0, IncludeTotalCount = true }));
        AssertEveryBlockHinted("quartz." + ExecutionHistoryTable, ExecutionsTriggerIndexHint, blocks: 2);

        command.Parameters.Clear();
        await adoDelegate.SelectMisfireHistory(conn, new MisfireHistoryQuery { SchedulerName = "TESTSCHED", Trigger = trigger, IncludeBackfills = true, Take = 25 }, DateTimeOffset.UnixEpoch);
        AssertEveryBlockHinted("quartz." + MisfireHistoryTable, MisfiresPageHint, blocks: 2);

        await CountOf(() => adoDelegate.SelectMisfireHistory(
            conn, new MisfireHistoryQuery { SchedulerName = "TESTSCHED", Trigger = trigger, Take = 0, IncludeTotalCount = true }, DateTimeOffset.UnixEpoch));
        AssertEveryBlockHinted("quartz." + MisfireHistoryTable, MisfiresTriggerIndexHint, blocks: 1);
    }

    [Test]
    public async Task IncludeBackfillsWithoutATriggerAddsNothing()
    {
        await Read(new ExecutionHistoryQuery { SchedulerName = "TESTSCHED", IncludeBackfills = true });

        command.CommandText.Should().NotContain("@" + SqlParameters.HistoryBackfillGroup, "with no trigger there is nothing to widen")
            .And.NotContain("@" + SqlParameters.TriggerName);

        command.Parameters.Clear();
        await adoDelegate.SelectExecutionStatistics(conn, new ExecutionStatisticsQuery { SchedulerName = "TESTSCHED", IncludeBackfills = true }, DateTimeOffset.UnixEpoch);

        command.CommandText.Should().NotContain(StdAdoConstants.SqlExecutionStatisticsBetweenBranches, "the run statistics read their rows once")
            .And.NotContain("@" + SqlParameters.HistoryBackfillGroup);
        AssertBoundInStatementOrder(SqlParameters.HistoryBucketSize, SqlParameters.HistoryStatisticsSucceeded, SqlParameters.SchedulerName);
    }

    /// <summary>Each shipped dialect, whose bucket expression and head differ.</summary>
    private static IEnumerable<TestCaseData> Dialects()
    {
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new SQLiteDelegate())).SetArgDisplayNames("SQLite");
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new SqlServerDelegate())).SetArgDisplayNames("SqlServer");
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new PostgreSQLDelegate())).SetArgDisplayNames("PostgreSQL");
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new MySQLDelegate())).SetArgDisplayNames("MySQL");
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new OracleDelegate())).SetArgDisplayNames("Oracle");
        yield return new TestCaseData((Func<StdAdoDelegate>) (() => new FirebirdDelegate())).SetArgDisplayNames("Firebird");
    }

    private StdAdoDelegate Initialized(StdAdoDelegate driverDelegate, string tablePrefix = "QRTZ_")
    {
        driverDelegate.Initialize(new DriverDelegateContext
        {
            TablePrefix = tablePrefix,
            SchedulerName = "TESTSCHED",
            InstanceId = "node-1",
            TypeLoader = new SimpleTypeLoader(),
            DbProvider = dbProvider,
        });

        return driverDelegate;
    }

    /// <summary>
    /// The bound parameters carry <paramref name="expected" />, are bound one per placeholder in the order the
    /// statement names them, and each has a name Oracle can bind.
    /// </summary>
    private void AssertBoundInStatementOrder(params string[] expected)
    {
        List<string> bound = Bound().Select(parameter => parameter.Name).ToList();

        bound.Should().Contain(expected, "the trigger and the firing are filters of their own");
        bound.Should().OnlyContain(name => name.Length <= OracleBindNameLimit,
            "Oracle binds a name of at most 30 bytes, and a branch's suffix lengthens every name it binds");
        bound.Should().Equal(Placeholder().Matches(command.CommandText).Select(match => match.Groups[1].Value),
            "a provider that binds by position takes one value per placeholder, in the statement's order");
    }

    /// <summary>
    /// The statement's every query block that reads <paramref name="table" />, <paramref name="blocks" /> of them, opens
    /// with <paramref name="hint" /> right after its <c>SELECT</c>, and no other block carries one; with no
    /// <paramref name="hint" />, the statement carries none at all.
    /// </summary>
    private void AssertEveryBlockHinted(string table, string? hint, int blocks)
    {
        string statement = command.CommandText;
        List<int> reads = Occurrences(statement, " FROM " + table + " WHERE ");
        reads.Should().HaveCount(blocks, "the statement reads {0} in {1} query block(s)", table, blocks);

        if (hint is null)
        {
            statement.Should().NotContain("/*+", "no other dialect's statement changes");
            return;
        }

        foreach (int read in reads)
        {
            int select = statement.LastIndexOf("SELECT ", read, StringComparison.Ordinal);
            statement.Substring(select).Should().StartWith("SELECT " + hint,
                "MySQL reads a hint right after the SELECT of the query block whose table it names");
        }

        Occurrences(statement, "/*+").Should().HaveCount(blocks, "a block that reads no history table, a union's or a count's, carries none");
    }

    private static List<int> Occurrences(string text, string value)
    {
        List<int> found = [];
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            found.Add(at);
        }

        return found;
    }

    /// <summary>Issues a count, which the fake command cannot answer: the statement is what is asked about.</summary>
    private async Task CountOf<T>(Func<ValueTask<T>> count)
    {
        command.Parameters.Clear();
        Func<Task> read = async () => await count();
        await read.Should().ThrowAsync<NotSupportedException>();
    }

    private ValueTask<PagedResult<ExecutionHistoryEntry>> Read(ExecutionHistoryQuery query)
    {
        return adoDelegate.SelectExecutionHistory(conn, query, DateTimeOffset.UnixEpoch);
    }

    private List<(string Name, object? Value)> Bound()
    {
        List<(string Name, object? Value)> bound = [];
        foreach (DbParameter parameter in command.Parameters)
        {
            bound.Add((parameter.ParameterName.TrimStart('@'), parameter.Value));
        }

        return bound;
    }

    [GeneratedRegex("@([A-Za-z0-9_]+)")]
    private static partial Regex Placeholder();
}
