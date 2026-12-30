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

using System.Collections.Frozen;
using System.Data.Common;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Quartz.Impl.AdoJobStore;

// The statements AdoExecutionHistoryStore issues against QRTZ_EXECUTION_HISTORY and
// QRTZ_MISFIRE_HISTORY.
//
// Internal rather than public, unlike the rest of this class. Nothing here is a seam: the statements
// are dialect-neutral, and the two things that are not - how a page is limited and how two strings are
// joined - are ApplyPaging and HistoryKeyExpression, which a dialect delegate already overrides or
// inherits. A delegate written outside Quartz gets the history working without implementing anything.
//
// None of it runs inside a job's transaction or under the trigger lock. The store opens its own
// connection for each statement, which is what makes a history write something a firing cannot wait on
// and cannot be failed by.
public partial class StdAdoDelegate
{
    /// <summary>Every result this version writes, in the order a result predicate names them.</summary>
    private static readonly JobRunResult[] knownResults =
        [JobRunResult.Succeeded, JobRunResult.Failed, JobRunResult.Cancelled, JobRunResult.Skipped];

    /// <summary>Every misfire reason this version writes, in the order a reason predicate names them.</summary>
    private static readonly MisfireReason[] knownReasons =
        [MisfireReason.Missed, MisfireReason.Overlap, MisfireReason.Vetoed];

    /// <summary>
    /// A delegate of the same dialect for the execution history to initialize and use on its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The history store can be read before anything has built its scheduler — a dashboard or the HTTP
    /// API resolves it at their first request — and the job store is what initializes the scheduler's
    /// delegate, once, when the scheduler is built. Until then this delegate has no connection helper and
    /// the default table prefix. Initializing <em>this</em> instance from the history store as well would
    /// be a second initialization of an object the job store owns, racing the job store's own with an
    /// instance id only the scheduler's build settles. A copy initialized separately touches none of it.
    /// </para>
    /// <para>
    /// A copy rather than a fresh instance, because the runtime type is the dialect — the paging, the key
    /// expression, the parameter binding, and whatever a delegate derived outside Quartz overrides — and
    /// constructing that type again would take reflection over it or a second registration of every way
    /// a delegate is chosen. The copy is shallow. What it shares with this one are the statement caches,
    /// which are keyed by statement and filled with the one table prefix the scheduler's options name,
    /// and whatever a derived delegate keeps — both of which the history store shared whole until now.
    /// The trigger persistence delegates are not shared: initializing the copy would otherwise point the
    /// ones the job store registered at the copy.
    /// </para>
    /// </remarks>
    internal StdAdoDelegate CopyForHistory()
    {
        StdAdoDelegate copy = (StdAdoDelegate) MemberwiseClone();
        copy.triggerPersistenceDelegates = [];
        copy.triggerPersistenceDelegatesByDiscriminator = FrozenDictionary<string, ITriggerPersistenceDelegate>.Empty;
        return copy;
    }

    /// <summary>
    /// How a dialect writes "this key, as one string": the group, a dot, and the name, lowered so that
    /// a <c>Contains</c> filter reads the way the in-memory history reads it — case-insensitively.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One predicate rather than three, because the three the in-memory store applies collapse into
    /// it: a filter found in the group or in the name is found in <c>group.name</c> too, and only the
    /// joined form matches a filter that spans the dot.
    /// </para>
    /// <para>
    /// <c>||</c> is ANSI and is what PostgreSQL, Oracle, SQLite and Firebird take. SQL Server and
    /// MySQL say it differently and override this.
    /// </para>
    /// </remarks>
    internal virtual string HistoryKeyExpression(string groupColumn, string nameColumn)
    {
        return "LOWER(" + groupColumn + " || '.' || " + nameColumn + ")";
    }

    /// <summary>
    /// The most characters an exception message is stored with. Longer messages are cut, because a
    /// history row is a summary an operator reads rather than the log.
    /// </summary>
    /// <remarks>
    /// The column is declared 1,000 wide everywhere and 4,000 on Oracle, whose <c>VARCHAR2</c> counts
    /// bytes: 1,000 characters is at most 3,000 bytes of UTF-8. Firebird's is 1,000 bytes in a database
    /// created without a character set, so there a message is also cut to that many bytes; see
    /// <see cref="TextColumnByteWidth" />.
    /// </remarks>
    internal const int MaxErrorMessageLength = 1000;

    /// <summary>
    /// The most characters an exception type is stored with. A full type name is a namespace and a name,
    /// occasionally with generic arguments; 200 holds any of them that is not pathological.
    /// </summary>
    internal const int MaxExceptionTypeLength = 200;

    /// <summary>Records one execution.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="entryId">The row's key, which the store mints.</param>
    /// <param name="entry">The execution that finished.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> InsertExecutionHistory(
        ConnectionAndTransactionHolder conn,
        string entryId,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return ExecuteHistoryStatement(conn, DescribeExecutionHistoryInsert(entryId, entry), cancellationToken);
    }

    /// <summary>
    /// The insert of one execution, as data: issued alone by <see cref="InsertExecutionHistory" />, or as one
    /// command of a write-behind flush's batch.
    /// </summary>
    /// <param name="entryId">The row's key, which the store mints.</param>
    /// <param name="entry">The execution that finished.</param>
    private SqlStatement DescribeExecutionHistoryInsert(string entryId, ExecutionHistoryEntry entry)
    {
        Enum? largeText = DbProvider.Metadata.LargeTextParameterType;

        // Its items held to their budget and counted, whoever built the row, as the in-memory store keeps them.
        entry = ExecutionItemsWriter.AsStored(entry);

        // In the order the statement names them, for the providers that bind positionally.
        return new SqlStatement(ReplaceTablePrefix(StdAdoConstants.SqlInsertExecutionHistory),
        [
            new SqlStatementParameter(SqlParameters.SchedulerName, entry.SchedulerName),
            new SqlStatementParameter(SqlParameters.EntryId, entryId),
            new SqlStatementParameter(SqlParameters.InstanceName, entry.SchedulerInstanceId),
            new SqlStatementParameter(SqlParameters.JobName, entry.JobName),
            new SqlStatementParameter(SqlParameters.JobGroup, entry.JobGroup),
            new SqlStatementParameter(SqlParameters.TriggerName, entry.TriggerName),
            new SqlStatementParameter(SqlParameters.TriggerGroup, entry.TriggerGroup),
            new SqlStatementParameter(SqlParameters.FiredTime, GetDbDateTimeValue(entry.FiredAtUtc)),
            new SqlStatementParameter(SqlParameters.RunTime, entry.Duration.Ticks),
            new SqlStatementParameter(SqlParameters.Succeeded, GetDbBooleanValue(entry.Succeeded)),
            new SqlStatementParameter(SqlParameters.ErrorMessage, CutToColumn(entry.ExceptionMessage, AdoConstants.ColumnErrorMessage, MaxErrorMessageLength)),
            new SqlStatementParameter(SqlParameters.HistoryRetryAttempt, entry.RetryAttempt),
            new SqlStatementParameter(SqlParameters.HistoryRetryScheduled, GetDbBooleanValue(entry.RetryScheduled)),

            // Written whole: the capture already bounded it, and the column is a large object on every
            // dialect, so there is no width here to cut it to. Bound as the driver's large-text type where
            // its description names one, which is the managed Oracle driver's Clob: a string it would bind
            // as Varchar2, and more than 4,000 bytes of that into a CLOB fails the whole row.
            new SqlStatementParameter(SqlParameters.ExecutionLog, entry.Log, largeText),

            // The 4.4 outcome. RESULT is written as reported, null included, so a reader tells a row that
            // said nothing from one that said Succeeded. The summary is cut as ERROR_MESSAGE is; the metrics
            // are a large object like the log, already bounded by the recorder.
            new SqlStatementParameter(SqlParameters.HistoryResult, entry.Result is { } result ? (int) result : null),
            new SqlStatementParameter(SqlParameters.HistorySummary, CutToColumn(entry.Summary, AdoConstants.ColumnSummary, JobRunReport.MaxSummaryLength)),
            new SqlStatementParameter(SqlParameters.HistoryMetrics, entry.MetricsJson, largeText),
            new SqlStatementParameter(SqlParameters.HistoryManual, GetDbBooleanValue(entry.Manual)),
            new SqlStatementParameter(SqlParameters.HistoryFireInstanceId, entry.FireInstanceId),

            // The run's input, a large object like the log: the recorder already held it to
            // ExecutionHistoryOptions.MaxInputBytes, and a cut one would be a different input.
            new SqlStatementParameter(SqlParameters.HistoryJobInput, entry.Input, largeText),
            new SqlStatementParameter(SqlParameters.HistoryJobInputTooLarge, GetDbBooleanValue(entry.InputTooLarge)),

            // When the run was due, how late it started and why it ran: the due time as a timestamp like
            // the fire time, the delay in ticks like the run time, the origin as its integer, and the
            // exception type cut to its column. Each is null on a row that has none to record.
            new SqlStatementParameter(SqlParameters.HistoryDueTime, GetDbDateTimeValue(entry.DueTimeUtc)),
            new SqlStatementParameter(SqlParameters.HistoryStartDelay, entry.StartDelay?.Ticks),
            new SqlStatementParameter(SqlParameters.HistoryOrigin, entry.Origin is { } origin ? (int) origin : null),
            new SqlStatementParameter(SqlParameters.HistoryExceptionType, CutToColumn(entry.ExceptionType, AdoConstants.ColumnExceptionType, MaxExceptionTypeLength)),

            // Who asked for a manual or backfill run, cut to its column as PAUSED_BY is; null on a scheduled run.
            new SqlStatementParameter(SqlParameters.HistoryRequestedBy, CutToColumn(entry.RequestedBy, AdoConstants.ColumnRequestedBy, TriggerJobOptions.MaxRequestedByLength)),

            // The run's items, a large object like the metrics, already fitted to JobRunReport.MaxItemsLength and
            // counted above; all three null on a run with no items.
            new SqlStatementParameter(SqlParameters.HistoryItems, ExecutionItemsWriter.Write(entry.Items), largeText),
            new SqlStatementParameter(SqlParameters.HistoryItemCount, entry.ItemCount),
            new SqlStatementParameter(SqlParameters.HistoryFailedItemCount, entry.FailedItemCount),
        ]);
    }

    /// <summary>
    /// Folds one recorded execution into its job's <c>QRTZ_JOB_STATUS</c> row, if the job has one.
    /// </summary>
    /// <remarks>
    /// The update is chosen by what the execution achieved; see <see cref="RunStatusStatement" />. Run in
    /// the transaction that inserted the execution, so the row and the status commit together.
    /// </remarks>
    /// <returns>The rows updated: <c>0</c> on the job's first recorded run.</returns>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="entry">The execution just recorded, its <see cref="ExecutionHistoryEntry.EntryId" /> set.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> UpdateJobRunStatus(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return UpdateRunStatus(conn, RunStatusTable.Job, entry, cancellationToken);
    }

    /// <summary>
    /// Folds one recorded execution into its trigger's <c>QRTZ_TRIGGER_STATUS</c> row, if the trigger has one, as
    /// <see cref="UpdateJobRunStatus" /> folds it into its job's.
    /// </summary>
    /// <returns>The rows updated: <c>0</c> on the trigger's first recorded run.</returns>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="entry">The execution just recorded, its <see cref="ExecutionHistoryEntry.EntryId" /> set.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> UpdateTriggerRunStatus(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return UpdateRunStatus(conn, RunStatusTable.Trigger, entry, cancellationToken);
    }

    private async ValueTask<int> UpdateRunStatus(
        ConnectionAndTransactionHolder conn,
        RunStatusTable table,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken)
    {
        RunStatusStatement statement = StatusUpdate(table, RunStatusStatement.For(entry));

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(statement.Sql));

        // In the order the statement names them: each placeholder is a parameter of its own.
        foreach ((string name, JobStatusValue value) in statement.Parameters)
        {
            AddCommandParameter(cmd, name, RunStatusParameter(entry, table, value));
        }

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The update of <paramref name="table" /> that folds in one kind of execution.</summary>
    private static RunStatusStatement StatusUpdate(RunStatusTable table, JobStatusUpdate kind)
    {
        bool trigger = ReferenceEquals(table, RunStatusTable.Trigger);
        return kind switch
        {
            JobStatusUpdate.Succeeded => trigger ? StdAdoConstants.SqlUpdateTriggerStatusSucceeded : StdAdoConstants.SqlUpdateJobStatusSucceeded,
            JobStatusUpdate.FailedFinally => trigger ? StdAdoConstants.SqlUpdateTriggerStatusFailedFinally : StdAdoConstants.SqlUpdateJobStatusFailedFinally,
            JobStatusUpdate.FailedRetried => trigger ? StdAdoConstants.SqlUpdateTriggerStatusFailedRetried : StdAdoConstants.SqlUpdateJobStatusFailedRetried,
            _ => trigger ? StdAdoConstants.SqlUpdateTriggerStatusOther : StdAdoConstants.SqlUpdateJobStatusOther
        };
    }

    /// <summary>
    /// Creates a job's <c>QRTZ_JOB_STATUS</c> row from its first recorded run.
    /// </summary>
    /// <remarks>
    /// The values are <see cref="JobRunStatusFold" /> of that one run, so the first row is what the fold
    /// says it is. Two nodes recording a job's first run at once both find no row, and the second insert
    /// fails on the key; the store rolls that transaction back and records the run again.
    /// </remarks>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="entry">The execution just recorded, its <see cref="ExecutionHistoryEntry.EntryId" /> set.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> InsertJobRunStatus(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return InsertJobRunStatus(conn, JobRunStatusFold.Apply(current: null, entry), cancellationToken);
    }

    /// <summary>
    /// Creates a job's <c>QRTZ_JOB_STATUS</c> row with the values given: one run's fold, or a write-behind
    /// flush's fold of every run of the job it holds.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="status">The job's status as the fold left it.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> InsertJobRunStatus(
        ConnectionAndTransactionHolder conn,
        JobRunStatus status,
        CancellationToken cancellationToken = default)
    {
        return ExecuteHistoryStatement(conn, DescribeJobRunStatusWrite(status, readRunCount: null), cancellationToken);
    }

    /// <summary>
    /// Creates a trigger's <c>QRTZ_TRIGGER_STATUS</c> row from its first recorded run, as
    /// <see cref="InsertJobRunStatus(ConnectionAndTransactionHolder, ExecutionHistoryEntry, CancellationToken)" />
    /// creates a job's, and lost to another node's insert the same way.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="entry">The execution just recorded, its <see cref="ExecutionHistoryEntry.EntryId" /> set.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> InsertTriggerRunStatus(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        return InsertTriggerRunStatus(conn, TriggerRunStatusFold.Apply(current: null, entry), cancellationToken);
    }

    /// <summary>
    /// Creates a trigger's <c>QRTZ_TRIGGER_STATUS</c> row with the values given: one run's fold, or a write-behind
    /// flush's fold of every run of the trigger it holds.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection and transaction.</param>
    /// <param name="status">The trigger's status as the fold left it.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<int> InsertTriggerRunStatus(
        ConnectionAndTransactionHolder conn,
        TriggerRunStatus status,
        CancellationToken cancellationToken = default)
    {
        return ExecuteHistoryStatement(conn, DescribeTriggerRunStatusWrite(status, readRunCount: null), cancellationToken);
    }

    private SqlStatement DescribeJobRunStatusWrite(JobRunStatus status, long? readRunCount) => DescribeRunStatusWrite(
        RunStatusTable.Job, status.SchedulerName, status.Job.Group, status.Job.Name, JobRunStatusFold.Tally(status), readRunCount);

    private SqlStatement DescribeTriggerRunStatusWrite(TriggerRunStatus status, long? readRunCount) => DescribeRunStatusWrite(
        RunStatusTable.Trigger, status.SchedulerName, status.Trigger.Group, status.Trigger.Name, TriggerRunStatusFold.Tally(status), readRunCount);

    /// <summary>
    /// The insert of a status, or with <paramref name="readRunCount" /> its update guarded by the
    /// <c>RUN_COUNT</c> a flush read, as data.
    /// </summary>
    /// <remarks>
    /// Both bind the whole status, cut as the per-run update cuts it, so a row a flush writes is the row the
    /// per-run statements would have left. The insert names the key first and the update last, each in the
    /// order its statement does.
    /// </remarks>
    private SqlStatement DescribeRunStatusWrite(
        RunStatusTable table,
        string schedulerName,
        string group,
        string name,
        in RunTally status,
        long? readRunCount)
    {
        SqlStatementParameter[] values =
        [
            new(SqlParameters.StatusFirstFiredTime, GetDbDateTimeValue(status.FirstFiredAtUtc)),
            new(SqlParameters.StatusLastFiredTime, GetDbDateTimeValue(status.LastFiredAtUtc)),
            new(SqlParameters.StatusLastResult, (int) status.LastResult),
            new(SqlParameters.StatusLastRunTime, status.LastDuration.Ticks),
            new(SqlParameters.StatusLastInstanceName, status.LastSchedulerInstanceId),
            new(SqlParameters.StatusLastEntryId, status.LastEntryId),
            new(SqlParameters.StatusLastSummary, CutToColumn(status.LastSummary, AdoConstants.ColumnLastSummary, JobRunReport.MaxSummaryLength)),
            new(SqlParameters.StatusLastSuccessTime, GetDbDateTimeValue(status.LastSucceededAtUtc)),
            new(SqlParameters.StatusLastFailureTime, GetDbDateTimeValue(status.LastFailedAtUtc)),
            new(SqlParameters.StatusLastFailureMessage, CutToColumn(status.LastFailureMessage, AdoConstants.ColumnLastFailureMessage, MaxErrorMessageLength)),
            new(SqlParameters.StatusConsecutiveFailures, status.ConsecutiveFailures),
            new(SqlParameters.StatusRunCount, status.RunCount),
            new(SqlParameters.StatusFailureCount, status.FailureCount),
        ];

        SqlStatementParameter[] key =
        [
            new(SqlParameters.SchedulerName, schedulerName),
            new(table.GroupParameter, group),
            new(table.NameParameter, name),
        ];

        bool trigger = ReferenceEquals(table, RunStatusTable.Trigger);
        if (readRunCount is not { } runCount)
        {
            return new SqlStatement(
                ReplaceTablePrefix(trigger ? StdAdoConstants.SqlInsertTriggerStatus : StdAdoConstants.SqlInsertJobStatus),
                [.. key, .. values]);
        }

        return new SqlStatement(
            ReplaceTablePrefix(trigger ? StdAdoConstants.SqlUpdateTriggerStatusIfUnchanged : StdAdoConstants.SqlUpdateJobStatusIfUnchanged),
            [.. values, .. key, new SqlStatementParameter(SqlParameters.StatusReadRunCount, runCount)]);
    }

    /// <summary>Issues one statement described as data, through the delegate's own parameter binding.</summary>
    private async ValueTask<int> ExecuteHistoryStatement(
        ConnectionAndTransactionHolder conn,
        SqlStatement statement,
        CancellationToken cancellationToken)
    {
        DbCommand cmd = PrepareCommand(conn, statement.Sql);
        await using (cmd.ConfigureAwait(false))
        {
            foreach (SqlStatementParameter parameter in statement.Parameters)
            {
                AddCommandParameter(cmd, parameter.Name, parameter.Value, parameter.DataType);
            }

            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What one placeholder of a run status update is bound to.</summary>
    private object? RunStatusParameter(ExecutionHistoryEntry entry, RunStatusTable table, JobStatusValue value)
    {
        bool trigger = ReferenceEquals(table, RunStatusTable.Trigger);
        return value switch
        {
            JobStatusValue.SchedulerName => entry.SchedulerName,
            JobStatusValue.KeyGroup => trigger ? entry.TriggerGroup : entry.JobGroup,
            JobStatusValue.KeyName => trigger ? entry.TriggerName : entry.JobName,
            JobStatusValue.FiredTime => GetDbDateTimeValue(entry.FiredAtUtc),
            JobStatusValue.Result => (int) entry.EffectiveResult,
            JobStatusValue.RunTime => entry.Duration.Ticks,
            JobStatusValue.InstanceName => entry.SchedulerInstanceId,
            JobStatusValue.EntryId => entry.EntryId,
            JobStatusValue.Summary => CutToColumn(entry.Summary, AdoConstants.ColumnLastSummary, JobRunReport.MaxSummaryLength),
            JobStatusValue.FailureMessage => CutToColumn(
                entry.ExceptionMessage ?? entry.Summary, AdoConstants.ColumnLastFailureMessage, MaxErrorMessageLength),
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Not a value a run status update binds.")
        };
    }

    /// <summary>Reads one job's run status, or <see langword="null" /> when no run of it is recorded.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler the job belongs to.</param>
    /// <param name="jobKey">The job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<JobRunStatus?> SelectJobRunStatus(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectJobStatus));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);
        AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await rs.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadJobRunStatus(rs, schedulerName)
            : null;
    }

    /// <summary>Reads one page of a scheduler's job run statuses, by job group and then name.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which statuses to return, and how many.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<PagedResult<JobRunStatus>> SelectJobRunStatuses(
        ConnectionAndTransactionHolder conn,
        JobRunStatusQuery query,
        CancellationToken cancellationToken = default)
    {
        string failing = FailingPredicate(query.Failing);
        string schedulerName = query.SchedulerName;

        if (query.Jobs is { } jobs)
        {
            List<JobRunStatus> found = await ReadJobRunStatusesOf(
                conn, schedulerName, Deduplicate(jobs), failing, cancellationToken).ConfigureAwait(false);

            return PageOfStatuses(found, query, static status => status.Job);
        }

        return await SelectRunStatusPage(
            conn,
            query,
            schedulerName,
            StdAdoConstants.SqlSelectJobStatuses + failing + StdAdoConstants.SqlOrderByJobStatus,
            StdAdoConstants.SqlCountJobStatuses + failing,
            reader => ReadJobRunStatus(reader, schedulerName),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one page of a scheduler's trigger run statuses, by trigger group and then name.</summary>
    /// <remarks>
    /// <see cref="TriggerRunStatusQuery.Triggers" /> is read by key, chunked as every batch read by key is, and
    /// paged here; without it the page is the database's.
    /// </remarks>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which statuses to return, and how many.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<PagedResult<TriggerRunStatus>> SelectTriggerRunStatuses(
        ConnectionAndTransactionHolder conn,
        TriggerRunStatusQuery query,
        CancellationToken cancellationToken = default)
    {
        string failing = FailingPredicate(query.Failing);
        string schedulerName = query.SchedulerName;

        if (query.Triggers is { } triggers)
        {
            List<TriggerRunStatus> found = await ReadTriggerRunStatusesOf(
                conn, schedulerName, Deduplicate(triggers), failing, cancellationToken).ConfigureAwait(false);

            return PageOfStatuses(found, query, static status => status.Trigger);
        }

        return await SelectRunStatusPage(
            conn,
            query,
            schedulerName,
            StdAdoConstants.SqlSelectTriggerStatuses + failing + StdAdoConstants.SqlOrderByTriggerStatus,
            StdAdoConstants.SqlCountTriggerStatuses + failing,
            reader => ReadTriggerRunStatus(reader, schedulerName),
            cancellationToken).ConfigureAwait(false);
    }

    private static string FailingPredicate(bool? failing) => failing switch
    {
        true => StdAdoConstants.SqlRunStatusFailing,
        false => StdAdoConstants.SqlRunStatusNotFailing,
        null => ""
    };

    /// <summary>One page of a status table read by the database's own paging, and the count when asked for.</summary>
    private async ValueTask<PagedResult<T>> SelectRunStatusPage<T>(
        ConnectionAndTransactionHolder conn,
        PagedQuery query,
        string schedulerName,
        string selectSql,
        string countSql,
        Func<DbDataReader, T> read,
        CancellationToken cancellationToken)
    {
        if (IsCountOnly(query))
        {
            return CountOnlyResult<T>(query, await CountHistory(
                conn, countSql, schedulerName, [], cancellationToken).ConfigureAwait(false));
        }

        List<T> items;
        bool hasMore;

        using (DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildPagedSql(selectSql, query))))
        {
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            BindPaging(cmd, query);

            (items, hasMore) = await ReadPage(cmd, query, read, cancellationToken).ConfigureAwait(false);
        }

        int? totalCount = null;
        if (query.IncludeTotalCount)
        {
            totalCount = await CountHistory(conn, countSql, schedulerName, [], cancellationToken).ConfigureAwait(false);
        }

        return new PagedResult<T>(items, hasMore, totalCount);
    }

    /// <summary>
    /// The page a query asks for of statuses read by key, ordered by group and then name here: the rows are at
    /// most one per key asked for, so the page cannot be the database's.
    /// </summary>
    private static PagedResult<T> PageOfStatuses<T, TKey>(List<T> found, PagedQuery query, Func<T, TKey> keyOf)
        where TKey : Key<TKey>
    {
        found.Sort((left, right) =>
        {
            TKey leftKey = keyOf(left);
            TKey rightKey = keyOf(right);
            int byGroup = string.CompareOrdinal(leftKey.Group, rightKey.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(leftKey.Name, rightKey.Name);
        });

        int skip = Math.Min(query.Skip, found.Count);
        int take = Math.Min(query.Take, found.Count - skip);
        List<T> page = found.GetRange(skip, take);

        return new PagedResult<T>(page, skip + page.Count < found.Count, query.IncludeTotalCount ? found.Count : null);
    }

    /// <summary>
    /// The statuses of <paramref name="requested" />, in no order: a key-set predicate, chunked as every
    /// batch read by key is.
    /// </summary>
    /// <param name="conn">The unit of work.</param>
    /// <param name="schedulerName">The scheduler the jobs belong to.</param>
    /// <param name="requested">The jobs, each once.</param>
    /// <param name="failing">A predicate on the failure streak to append, or an empty string.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<List<JobRunStatus>> ReadJobRunStatusesOf(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        List<JobKey> requested,
        string failing,
        CancellationToken cancellationToken)
    {
        List<JobRunStatus> found = [];

        for (int offset = 0; offset < requested.Count; offset += AdoUtil.MaxJobKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxJobKeysPerPredicate, requested.Count - offset);
            int paddedCount = AdoUtil.RoundUpJobKeyCount(length);

            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(
                StdAdoConstants.SqlSelectJobStatuses + failing + " AND " + AdoUtil.BuildJobKeyPredicate(paddedCount)));
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);

            for (int i = 0; i < paddedCount; i++)
            {
                // Padded by repeating the chunk's last key: the predicate is a disjunction.
                JobKey key = requested[offset + Math.Min(i, length - 1)];
                AddCommandParameter(cmd, AdoUtil.JobKeyNameParameter(i), key.Name);
                AddCommandParameter(cmd, AdoUtil.JobKeyGroupParameter(i), key.Group);
            }

            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                found.Add(ReadJobRunStatus(rs, schedulerName));
            }
        }

        return found;
    }

    /// <summary>
    /// The statuses of <paramref name="requested" />, in no order, as <see cref="ReadJobRunStatusesOf" /> reads a
    /// job's: a trigger key-set predicate, chunked.
    /// </summary>
    /// <param name="conn">The unit of work.</param>
    /// <param name="schedulerName">The scheduler the triggers belong to.</param>
    /// <param name="requested">The triggers, each once.</param>
    /// <param name="failing">A predicate on the failure streak to append, or an empty string.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<List<TriggerRunStatus>> ReadTriggerRunStatusesOf(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        List<TriggerKey> requested,
        string failing,
        CancellationToken cancellationToken)
    {
        List<TriggerRunStatus> found = [];

        for (int offset = 0; offset < requested.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, requested.Count - offset);
            int paddedCount = AdoUtil.RoundUpTriggerKeyCount(length);

            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(
                StdAdoConstants.SqlSelectTriggerStatuses + failing + " AND " + AdoUtil.BuildTriggerKeyPredicate(paddedCount)));
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);

            for (int i = 0; i < paddedCount; i++)
            {
                // Padded by repeating the chunk's last key: the predicate is a disjunction.
                TriggerKey key = requested[offset + Math.Min(i, length - 1)];
                AddCommandParameter(cmd, AdoUtil.TriggerKeyNameParameter(i), key.Name);
                AddCommandParameter(cmd, AdoUtil.TriggerKeyGroupParameter(i), key.Group);
            }

            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                found.Add(ReadTriggerRunStatus(rs, schedulerName));
            }
        }

        return found;
    }

    /// <summary>Reads one recorded execution by its key, its captured log, recorded input and items included.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler the execution belongs to.</param>
    /// <param name="entryId">The row's key.</param>
    /// <param name="notBefore">The age bound: a row older than this is not part of the history.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<ExecutionHistoryEntry?> SelectExecutionHistoryEntry(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        string entryId,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectExecutionHistoryEntry));

        // In the order the statement names them, for the providers that bind positionally.
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.EntryId, entryId);
        AddCommandParameter(cmd, SqlParameters.HistoryCutoff, GetDbDateTimeValue(notBefore));

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // Found by name, as the outcome columns are: its position moved when they were added, and a
        // statement written before 4.4 does not select the input.
        return ReadExecutionHistoryEntry(rs, schedulerName, ExecutionHistoryOrdinals.Of(rs)) with
        {
            Log = ReadOptionalString(rs, OptionalOrdinal(rs, AdoConstants.ColumnExecutionLog)),
            Input = ReadOptionalString(rs, OptionalOrdinal(rs, AdoConstants.ColumnJobInput)),
            Items = ExecutionItemsWriter.Read(ReadOptionalString(rs, OptionalOrdinal(rs, AdoConstants.ColumnItems)))
        };
    }

    /// <summary>Records one misfire.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="entryId">The row's key, which the store mints.</param>
    /// <param name="entry">The firing that was missed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> InsertMisfireHistory(
        ConnectionAndTransactionHolder conn,
        string entryId,
        MisfireHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlInsertMisfireHistory));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, entry.SchedulerName);
        AddCommandParameter(cmd, SqlParameters.EntryId, entryId);
        AddCommandParameter(cmd, SqlParameters.InstanceName, entry.SchedulerInstanceId);
        AddCommandParameter(cmd, SqlParameters.TriggerName, entry.TriggerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, entry.TriggerGroup);
        AddCommandParameter(cmd, SqlParameters.JobName, entry.JobKey?.Name);
        AddCommandParameter(cmd, SqlParameters.JobGroup, entry.JobKey?.Group);
        AddCommandParameter(cmd, SqlParameters.MisfireTime, GetDbDateTimeValue(entry.MisfiredAtUtc));
        AddCommandParameter(cmd, SqlParameters.ScheduledTime, GetDbDateTimeValue(entry.ScheduledFireTimeUtc));
        AddCommandParameter(cmd, SqlParameters.MisfireReason, (int) entry.Reason);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one page of the recorded executions, newest first.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which executions to return, and how many.</param>
    /// <param name="notBefore">The age bound: rows older than this are not part of the history.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<PagedResult<ExecutionHistoryEntry>> SelectExecutionHistory(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryQuery query,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken = default)
    {
        if (query.Trigger is not null && query.IncludeBackfills)
        {
            return await SelectExecutionHistoryWithBackfills(conn, query, notBefore, cancellationToken).ConfigureAwait(false);
        }

        StringBuilder predicateBuilder = new();
        List<KeyValuePair<string, object?>> parameters = [];

        // A trigger with its backfills went to the branches above; without a trigger, IncludeBackfills widens nothing.
        AppendExecutionHistoryPredicates(predicateBuilder, parameters, query, notBefore, HistoryTriggerMatch.Exact);

        string predicate = predicateBuilder.ToString();
        string schedulerName = query.SchedulerName;
        string count = WithHint(
            StdAdoConstants.SqlCountExecutionHistory,
            TriggerReadHint(HistoryTriggerRead.ExecutionCount, query.Trigger, query.FireInstanceId)) + predicate;

        if (IsCountOnly(query))
        {
            return CountOnlyResult<ExecutionHistoryEntry>(query, await CountHistory(
                conn, count, schedulerName, parameters, cancellationToken).ConfigureAwait(false));
        }

        List<ExecutionHistoryEntry> items;
        bool hasMore;

        using (DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildPagedSql(
                   WithHint(StdAdoConstants.SqlSelectExecutionHistory, TriggerReadHint(HistoryTriggerRead.ExecutionPage, query.Trigger, query.FireInstanceId))
                   + predicate + StdAdoConstants.SqlOrderByExecutionHistory, query))))
        {
            BindHistoryParameters(cmd, schedulerName, parameters);
            BindPaging(cmd, query);

            // The outcome columns are found once per page, by name, rather than once per row.
            ExecutionHistoryOrdinals? ordinals = null;
            (items, hasMore) = await ReadPage(
                cmd,
                query,
                reader => ReadExecutionHistoryEntry(reader, schedulerName, ordinals ??= ExecutionHistoryOrdinals.Of(reader)),
                cancellationToken).ConfigureAwait(false);
        }

        int? totalCount = null;
        if (query.IncludeTotalCount)
        {
            totalCount = await CountHistory(conn, count, schedulerName, parameters, cancellationToken).ConfigureAwait(false);
        }

        return new PagedResult<ExecutionHistoryEntry>(items, hasMore, totalCount);
    }

    /// <summary>
    /// <see cref="SelectExecutionHistory" /> for a trigger with its backfills. The trigger's own rows and its slots'
    /// rows are read as the two branches of <see cref="StdAdoConstants.SqlSelectExecutionHistoryBranches" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each branch carries every filter of the listing, is read in the listing's order, and stops at the page's
    /// last row and the one after it, which says whether more follow. A page with no end reads its branches
    /// whole. The page is then cut from the branches' rows once, in the same order and tie-break, so it is the
    /// page the two halves ORed in one predicate would give, row for row.
    /// </para>
    /// <para>
    /// The two branches name the same filters. So each renames its placeholders with a suffix of its own, and the
    /// statement still names every parameter once, which a provider that binds by position needs.
    /// </para>
    /// </remarks>
    private ValueTask<PagedResult<ExecutionHistoryEntry>> SelectExecutionHistoryWithBackfills(
        ConnectionAndTransactionHolder conn,
        ExecutionHistoryQuery query,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken)
    {
        string schedulerName = query.SchedulerName;

        // The outcome columns are found once per page, by name, rather than once per row.
        ExecutionHistoryOrdinals? ordinals = null;
        return SelectHistoryWithBackfills(
            conn,
            query,
            schedulerName,
            HistoryBranchShape.Executions,
            TriggerReadHint(HistoryTriggerRead.ExecutionPage, query.Trigger, query.FireInstanceId),
            TriggerReadHint(HistoryTriggerRead.ExecutionCount, query.Trigger, query.FireInstanceId),
            DescribeHistoryBranch(query, notBefore, HistoryTriggerMatch.Exact),
            DescribeHistoryBranch(query, notBefore, HistoryTriggerMatch.BackfillsOnly),
            reader => ReadExecutionHistoryEntry(reader, schedulerName, ordinals ??= ExecutionHistoryOrdinals.Of(reader)),
            cancellationToken);
    }

    /// <summary>
    /// A trigger's listing with its backfills, of executions or of misfires as <paramref name="shape" /> says: its own
    /// rows and its slots' rows read as the two branches of a <c>UNION ALL</c>, and the count of both. Each branch of
    /// the page carries <paramref name="pageHint" /> after its <c>SELECT</c>, and each branch of the count
    /// <paramref name="countHint" />, because each branch is the query block that reads the table.
    /// </summary>
    private async ValueTask<PagedResult<T>> SelectHistoryWithBackfills<T>(
        ConnectionAndTransactionHolder conn,
        PagedQuery query,
        string schedulerName,
        HistoryBranchShape shape,
        string pageHint,
        string countHint,
        HistoryBranch own,
        HistoryBranch slots,
        Func<DbDataReader, T> read,
        CancellationToken cancellationToken)
    {
        if (IsCountOnly(query))
        {
            return CountOnlyResult<T>(query, await CountHistoryBranches(
                conn, shape, countHint, schedulerName, own, slots, cancellationToken).ConfigureAwait(false));
        }

        // The rows up to the page's end and the one after it. Past int.MaxValue, or with no end, a branch is
        // read whole.
        long reach = (long) query.Skip + query.Take + 1;
        int? branchTake = query.Take != int.MaxValue && reach <= int.MaxValue ? (int) reach : null;

        string branch = WithHint(shape.Branch, pageHint);
        List<KeyValuePair<string, object?>> bound = [];
        StringBuilder sql = new(shape.Head);
        AppendHistoryBranch(
            sql, bound, PagedHistoryBranch(branch, own.Predicate, shape.OrderBy, branchTake), OwnBranchSuffix, own.Values(schedulerName, branchTake));
        sql.Append(shape.BetweenBranches);
        AppendHistoryBranch(
            sql, bound, PagedHistoryBranch(branch, slots.Predicate, shape.SlotsOrderBy, branchTake), SlotBranchSuffix, slots.Values(schedulerName, branchTake));
        sql.Append(shape.AfterBranches).Append(shape.OrderBy);

        List<T> items;
        bool hasMore;

        using (DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildPagedSql(sql.ToString(), query))))
        {
            BindHistoryBranches(cmd, bound);
            BindPaging(cmd, query);

            (items, hasMore) = await ReadPage(cmd, query, read, cancellationToken).ConfigureAwait(false);
        }

        int? totalCount = null;
        if (query.IncludeTotalCount)
        {
            totalCount = await CountHistoryBranches(conn, shape, countHint, schedulerName, own, slots, cancellationToken).ConfigureAwait(false);
        }

        return new PagedResult<T>(items, hasMore, totalCount);
    }

    /// <summary>
    /// Counts a trigger's listing with its backfills as <see cref="StdAdoConstants.SqlCountExecutionHistoryBranches" />
    /// does: two ranges of the trigger index rather than one walk of every trigger's rows. <paramref name="hint" />
    /// goes in each branch, which reads the table, and not in the count around them.
    /// </summary>
    private async ValueTask<int> CountHistoryBranches(
        ConnectionAndTransactionHolder conn,
        HistoryBranchShape shape,
        string hint,
        string schedulerName,
        HistoryBranch own,
        HistoryBranch slots,
        CancellationToken cancellationToken)
    {
        string branch = WithHint(shape.CountBranch, hint);
        List<KeyValuePair<string, object?>> bound = [];
        StringBuilder sql = new(StdAdoConstants.SqlCountExecutionHistoryBranches);
        AppendHistoryBranch(sql, bound, branch + own.Predicate, OwnBranchSuffix, own.Values(schedulerName, take: null));
        sql.Append(StdAdoConstants.SqlCountExecutionHistoryBetweenBranches);
        AppendHistoryBranch(sql, bound, branch + slots.Predicate, SlotBranchSuffix, slots.Values(schedulerName, take: null));
        sql.Append(StdAdoConstants.SqlCountExecutionHistoryAfterBranches);

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql.ToString()));
        BindHistoryBranches(cmd, bound);
        return await SelectCount(cmd, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The fragments a listing's read with its backfills is put together from.</summary>
    /// <param name="Head">Opens the union and its first branch.</param>
    /// <param name="Branch">A branch's select, which its predicates follow.</param>
    /// <param name="BetweenBranches">Closes the first branch and opens the second.</param>
    /// <param name="AfterBranches">Closes the second branch and the union.</param>
    /// <param name="OrderBy">The listing's order, which the trigger's own branch and the union are read in.</param>
    /// <param name="SlotsOrderBy">The same order on an expression no index hands over, for the slots' branch.</param>
    /// <param name="CountBranch">A branch of the count, which its predicates follow.</param>
    private sealed record HistoryBranchShape(
        string Head,
        string Branch,
        string BetweenBranches,
        string AfterBranches,
        string OrderBy,
        string SlotsOrderBy,
        string CountBranch)
    {
        /// <summary>The execution listing's.</summary>
        public static readonly HistoryBranchShape Executions = new(
            StdAdoConstants.SqlSelectExecutionHistoryBranches,
            StdAdoConstants.SqlSelectExecutionHistory,
            StdAdoConstants.SqlExecutionHistoryBetweenBranches,
            StdAdoConstants.SqlExecutionHistoryAfterBranches,
            StdAdoConstants.SqlOrderByExecutionHistory,
            StdAdoConstants.SqlOrderByBackfillSlots,
            StdAdoConstants.SqlCountExecutionHistoryBranch);

        /// <summary>The misfire listing's.</summary>
        public static readonly HistoryBranchShape Misfires = new(
            StdAdoConstants.SqlSelectMisfireHistoryBranches,
            StdAdoConstants.SqlSelectMisfireHistoryBranch,
            StdAdoConstants.SqlMisfireHistoryBetweenBranches,
            StdAdoConstants.SqlMisfireHistoryAfterBranches,
            StdAdoConstants.SqlOrderByMisfireHistory,
            StdAdoConstants.SqlOrderByMisfireBackfillSlots,
            StdAdoConstants.SqlCountMisfireHistoryBranch);
    }

    /// <summary>The suffix the trigger's own branch gives its placeholders.</summary>
    private const string OwnBranchSuffix = "Own";

    /// <summary>The suffix the slots' branch gives its placeholders.</summary>
    private const string SlotBranchSuffix = "Slot";

    /// <summary>
    /// One branch's filters: the listing's, with the trigger matched as <paramref name="match" /> says.
    /// </summary>
    private HistoryBranch DescribeHistoryBranch(ExecutionHistoryQuery query, DateTimeOffset notBefore, HistoryTriggerMatch match)
    {
        StringBuilder predicate = new();
        List<KeyValuePair<string, object?>> parameters = [];
        AppendExecutionHistoryPredicates(predicate, parameters, query, notBefore, match);
        return new HistoryBranch(predicate.ToString(), parameters);
    }

    /// <summary>
    /// One branch of the run statistics' rows: the listing's filters, with the trigger matched as
    /// <paramref name="match" /> says, and the statistics' own <see cref="ExecutionStatisticsQuery.JobGroup" />.
    /// </summary>
    private HistoryBranch DescribeStatisticsBranch(ExecutionStatisticsQuery query, DateTimeOffset notBefore, HistoryTriggerMatch match)
    {
        HistoryBranch branch = DescribeHistoryBranch(query.AsHistoryQuery(skip: 0, take: 0), notBefore, match);
        if (query.JobGroup is not { } jobGroup)
        {
            return branch;
        }

        branch.Parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryJobGroup, jobGroup));
        return branch with { Predicate = branch.Predicate + StdAdoConstants.SqlHistoryJobGroupPredicate };
    }

    /// <summary>
    /// The value each placeholder of a run statistics branch takes: its filters', and the bucket size and the
    /// success flag its SELECT list names.
    /// </summary>
    private Dictionary<string, object?> StatisticsValues(HistoryBranch branch, ExecutionStatisticsQuery query)
    {
        Dictionary<string, object?> values = branch.Values(query.SchedulerName, take: null);
        values.Add(SqlParameters.HistoryBucketSize, query.BucketSize.Ticks);
        values.Add(SqlParameters.HistoryStatisticsSucceeded, GetDbBooleanValue(true));
        return values;
    }

    /// <summary>
    /// One branch's filters of the misfire listing, with the trigger matched as <paramref name="match" /> says.
    /// </summary>
    private HistoryBranch DescribeMisfireHistoryBranch(MisfireHistoryQuery query, DateTimeOffset notBefore, HistoryTriggerMatch match)
    {
        StringBuilder predicate = new();
        List<KeyValuePair<string, object?>> parameters = [];
        AppendMisfireHistoryPredicates(predicate, parameters, query, notBefore, match);
        return new HistoryBranch(predicate.ToString(), parameters);
    }

    /// <summary>
    /// A branch of the listing, <paramref name="select" /> and its <paramref name="predicate" />, read in
    /// <paramref name="orderBy" /> and paged to its first <paramref name="take" /> rows by the dialect's own paging, or
    /// read whole and unordered when there is no <paramref name="take" />.
    /// </summary>
    private string PagedHistoryBranch(string select, string predicate, string orderBy, int? take)
    {
        return take is null
            ? select + predicate
            : ApplyPaging(select + predicate + orderBy, takeLimited: true);
    }

    /// <summary>
    /// Appends <paramref name="branch" /> with <paramref name="suffix" /> after each of its placeholders, and
    /// records the value each of them takes in <paramref name="bound" />, in the order the statement names them.
    /// An empty <paramref name="suffix" /> keeps the names, for a read of one branch.
    /// </summary>
    /// <remarks>
    /// A placeholder is <c>@</c> and one or more letters, digits or underscores, as <c>AdoUtil</c> reads it. The
    /// branch is built from the store's fragments and the dialect's paging or bucket expression, which name no
    /// <c>@</c> otherwise, and every name in it is one of <paramref name="values" />.
    /// </remarks>
    private static void AppendHistoryBranch(
        StringBuilder sql,
        List<KeyValuePair<string, object?>> bound,
        string branch,
        string suffix,
        Dictionary<string, object?> values)
    {
        int copied = 0;
        int at = branch.IndexOf('@', StringComparison.Ordinal);
        while (at >= 0)
        {
            int end = at + 1;
            while (end < branch.Length && (char.IsAsciiLetterOrDigit(branch[end]) || branch[end] == '_'))
            {
                end++;
            }

            string name = branch.Substring(at + 1, end - at - 1);
            sql.Append(branch, copied, end - copied).Append(suffix);
            bound.Add(new KeyValuePair<string, object?>(name + suffix, values[name]));

            copied = end;
            at = branch.IndexOf('@', end);
        }

        sql.Append(branch, copied, branch.Length - copied);
    }

    private void BindHistoryBranches(DbCommand cmd, List<KeyValuePair<string, object?>> bound)
    {
        foreach (KeyValuePair<string, object?> parameter in bound)
        {
            AddCommandParameter(cmd, parameter.Key, parameter.Value);
        }
    }

    /// <summary>
    /// How a history read matches its trigger. A read with its backfills is two branches, one of each, never the
    /// two ORed in one predicate.
    /// </summary>
    private enum HistoryTriggerMatch
    {
        /// <summary>The trigger's key, exactly.</summary>
        Exact,

        /// <summary>A slot a backfill of the trigger scheduled, and not the trigger's own rows.</summary>
        BackfillsOnly
    }

    /// <summary>One branch of a trigger's history with its backfills: its filters, and their values in order.</summary>
    private readonly record struct HistoryBranch(string Predicate, List<KeyValuePair<string, object?>> Parameters)
    {
        /// <summary>
        /// The value each placeholder of the branch takes: the scheduler, the filters, and the branch's own page,
        /// which starts at its first row.
        /// </summary>
        public Dictionary<string, object?> Values(string schedulerName, int? take)
        {
            Dictionary<string, object?> values = new(Parameters.Count + 3, StringComparer.Ordinal)
            {
                [SqlParameters.SchedulerName] = schedulerName
            };

            foreach (KeyValuePair<string, object?> parameter in Parameters)
            {
                values.Add(parameter.Key, parameter.Value);
            }

            if (take is { } rows)
            {
                values.Add(SqlParameters.PageSkip, 0);
                values.Add(SqlParameters.PageTake, rows);
            }

            return values;
        }
    }

    /// <summary>
    /// How a dialect writes the bucket a row falls in: its fire time's ticks divided by the bucket size's,
    /// as an integer.
    /// </summary>
    /// <remarks>
    /// <c>/</c> divides two integers as integers in PostgreSQL, SQL Server, SQLite and Firebird. MySQL and
    /// Oracle divide exactly, and override this; Firebird overrides it to cast the bucket size.
    /// </remarks>
    internal virtual string HistoryStatisticsBucketExpression => StdAdoConstants.SqlStatisticsBucketByDivision;

    /// <summary>
    /// Whether the dialect has <c>PERCENTILE_CONT</c> as an aggregate that a <c>GROUP BY</c> can carry, as
    /// PostgreSQL and Oracle do.
    /// </summary>
    /// <remarks>
    /// Without it the run statistics read the runs either side of each percentile's rank, ranked by
    /// <c>ROW_NUMBER</c>, and interpolate between them here — the same arithmetic, so the same answer. SQL
    /// Server has <c>PERCENTILE_CONT</c> only as a window function, which sorts every row of the window
    /// once more for each percentile; the ranked read sorts them once.
    /// </remarks>
    internal virtual bool HistoryHasPercentileAggregate => false;

    /// <summary>
    /// What the dialect appends to the run statistics of one trigger, so that they are planned for that trigger
    /// rather than for whichever trigger compiled the cached plan. Empty: only SQL Server overrides it.
    /// </summary>
    internal virtual string HistoryTriggerStatisticsHint => string.Empty;

    /// <summary>A read of one trigger's history that a dialect can hint: which table it reads, and what for.</summary>
    internal enum HistoryTriggerRead
    {
        /// <summary>A page of the trigger's executions, newest first.</summary>
        ExecutionPage,

        /// <summary>The count of the trigger's executions.</summary>
        ExecutionCount,

        /// <summary>The rows of the trigger's run statistics.</summary>
        ExecutionStatistics,

        /// <summary>A page of the trigger's misfires, newest first.</summary>
        MisfirePage,

        /// <summary>The count of the trigger's misfires.</summary>
        MisfireCount
    }

    /// <summary>
    /// What the dialect writes right after the <c>SELECT</c> of each query block that makes <paramref name="read" />
    /// of one trigger's history. Empty: only MySQL overrides it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A read with the trigger's backfills carries it in both branches, and the run statistics in each read of rows.
    /// It goes through the table prefix substitution with the rest of the statement, so it names the table and the
    /// index with <c>{1}</c>, the prefix without its schema.
    /// </para>
    /// <para>
    /// A read that names a firing is not asked: <c>IDX_QRTZ_EH_FIRE_INST</c> finds that firing's rows without walking
    /// the trigger's.
    /// </para>
    /// </remarks>
    internal virtual string HistoryTriggerReadHint(HistoryTriggerRead read) => string.Empty;

    /// <summary>
    /// <see cref="HistoryTriggerReadHint" /> for <paramref name="read" /> of <paramref name="trigger" />'s history, or
    /// nothing when the read names no trigger, or names a firing.
    /// </summary>
    private string TriggerReadHint(HistoryTriggerRead read, TriggerKey? trigger, string? fireInstanceId = null)
    {
        return trigger is null || !string.IsNullOrWhiteSpace(fireInstanceId) ? string.Empty : HistoryTriggerReadHint(read);
    }

    /// <summary>The keyword every statement <see cref="WithHint" /> is given starts with.</summary>
    private const string SelectKeyword = "SELECT ";

    /// <summary>
    /// <paramref name="select" />, a statement that starts with <c>SELECT </c>, with <paramref name="hint" /> right
    /// after the keyword, which is where MySQL reads an optimizer hint; <paramref name="select" /> itself, the same
    /// string, when there is no hint, so every other dialect issues the statement it issued before.
    /// </summary>
    private static string WithHint(string select, string hint)
    {
        return hint.Length == 0 ? select : string.Concat(SelectKeyword, hint, select.AsSpan(SelectKeyword.Length));
    }

    /// <summary>Counts and times the recorded executions in buckets of fire time.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which executions to count, and the bucket size.</param>
    /// <param name="notBefore">The age bound: rows older than this are not part of the history.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <remarks>
    /// A trigger with its backfills reads its rows as the listing reads them: the trigger's own and its slots',
    /// as the two branches of a <c>UNION ALL</c>, each a range of <c>IDX_QRTZ_EH_TRIG_TIME</c>. With the two
    /// halves ORed, SQLite walked every trigger's rows by fire time, a rarely firing trigger's included. Each
    /// branch carries every filter and suffixes its placeholders, those of its SELECT list too, so the statement
    /// still names every parameter once and they are bound in the order it names them.
    /// </remarks>
    internal virtual async ValueTask<ExecutionStatistics> SelectExecutionStatistics(
        ConnectionAndTransactionHolder conn,
        ExecutionStatisticsQuery query,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken = default)
    {
        bool aggregate = HistoryHasPercentileAggregate;

        // The rows the head reads: the bucket and the effective result in their SELECT list, then their WHERE. The
        // head and the separator end with each read's SELECT, so the hint opens each read's list.
        string rows = TriggerReadHint(HistoryTriggerRead.ExecutionStatistics, query.Trigger, query.FireInstanceId)
                      + HistoryStatisticsBucketExpression
                      + StdAdoConstants.SqlSelectExecutionStatisticsRows;

        List<KeyValuePair<string, object?>> bound = [];
        StringBuilder sql = new(aggregate ? StdAdoConstants.SqlSelectExecutionStatisticsAggregate : StdAdoConstants.SqlSelectExecutionStatisticsRanked);
        AppendStatisticsRows(sql, bound, rows, query, notBefore);

        sql.Append(aggregate ? StdAdoConstants.SqlSelectExecutionStatisticsAggregateTail : StdAdoConstants.SqlSelectExecutionStatisticsRankedTail);
        if (query.Trigger is not null)
        {
            sql.Append(HistoryTriggerStatisticsHint);
        }

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql.ToString()));
        BindHistoryBranches(cmd, bound);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<ExecutionStatisticsBucket> buckets = aggregate
            ? await ReadAggregatedBuckets(rs, query.BucketSize, cancellationToken).ConfigureAwait(false)
            : await ReadRankedBuckets(rs, query.BucketSize, cancellationToken).ConfigureAwait(false);

        return new ExecutionStatistics { BucketSize = query.BucketSize, Buckets = buckets };
    }

    /// <summary>Ranks the jobs behind the rows <see cref="SelectExecutionStatistics" /> counts.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which executions to count, the order, and how many jobs.</param>
    /// <param name="notBefore">The age bound: rows older than this are not part of the history.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <remarks>
    /// The same reads of rows under the same filters, a trigger with its backfills as two branches included, with
    /// the job in place of the bucket. The dialect's paging limits the ranking.
    /// </remarks>
    internal virtual async ValueTask<JobExecutionStatistics> SelectJobExecutionStatistics(
        ConnectionAndTransactionHolder conn,
        JobExecutionStatisticsQuery query,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken = default)
    {
        string rows = TriggerReadHint(HistoryTriggerRead.ExecutionStatistics, query.Trigger, query.FireInstanceId)
                      + StdAdoConstants.SqlSelectJobStatisticsRows;

        List<KeyValuePair<string, object?>> bound = [];
        StringBuilder sql = new(StdAdoConstants.SqlSelectJobStatistics);
        AppendStatisticsRows(sql, bound, rows, query.AsStatisticsQuery(), notBefore);
        sql.Append(query.Order == JobExecutionStatisticsOrder.LongestTotalDuration
            ? StdAdoConstants.SqlSelectJobStatisticsByDurationTail
            : StdAdoConstants.SqlSelectJobStatisticsByFailuresTail);

        string ranking = ApplyPaging(sql.ToString(), takeLimited: true);
        if (query.Trigger is not null)
        {
            ranking += HistoryTriggerStatisticsHint;
        }

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(ranking));
        BindHistoryBranches(cmd, bound);
        AddPagingParameters(cmd, skip: 0, query.Take, takeLimited: true);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<JobExecutionStatisticsEntry> jobs = await ReadRankedJobs(rs, cancellationToken).ConfigureAwait(false);

        // The database broke the ties by its collation; the other stores break them ordinally.
        JobExecutionStatisticsBuilder.Sort(jobs, query.Order);
        return new JobExecutionStatistics { Jobs = jobs };
    }

    /// <summary>One job a row: its key, its runs, its failures, and their total and longest duration.</summary>
    internal static async ValueTask<List<JobExecutionStatisticsEntry>> ReadRankedJobs(DbDataReader rs, CancellationToken cancellationToken)
    {
        List<JobExecutionStatisticsEntry> jobs = [];
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add(new JobExecutionStatisticsEntry(new JobKey(rs.GetString(1), rs.GetString(0)))
            {
                RunCount = ReadLong(rs, 2),
                FailedCount = ReadLong(rs, 3),
                TotalDuration = TimeSpan.FromTicks(ReadLong(rs, 4)),
                MaxDuration = TimeSpan.FromTicks(ReadLong(rs, 5))
            });
        }

        return jobs;
    }

    /// <summary>
    /// Appends the reads of rows a statistics statement counts, <paramref name="rows" /> under the query's filters:
    /// one, or for a trigger with its backfills two, its own and its slots'.
    /// </summary>
    private void AppendStatisticsRows(
        StringBuilder sql,
        List<KeyValuePair<string, object?>> bound,
        string rows,
        ExecutionStatisticsQuery query,
        DateTimeOffset notBefore)
    {
        if (query.IncludeBackfills && query.Trigger is not null)
        {
            HistoryBranch own = DescribeStatisticsBranch(query, notBefore, HistoryTriggerMatch.Exact);
            HistoryBranch slots = DescribeStatisticsBranch(query, notBefore, HistoryTriggerMatch.BackfillsOnly);
            AppendHistoryBranch(sql, bound, rows + own.Predicate, OwnBranchSuffix, StatisticsValues(own, query));
            sql.Append(StdAdoConstants.SqlExecutionStatisticsBetweenBranches);
            AppendHistoryBranch(sql, bound, rows + slots.Predicate, SlotBranchSuffix, StatisticsValues(slots, query));
        }
        else
        {
            // One read, its placeholders named as they are.
            HistoryBranch matching = DescribeStatisticsBranch(query, notBefore, HistoryTriggerMatch.Exact);
            AppendHistoryBranch(sql, bound, rows + matching.Predicate, suffix: string.Empty, StatisticsValues(matching, query));
        }
    }

    /// <summary>One bucket a row, its percentiles already the database's.</summary>
    internal static async ValueTask<List<ExecutionStatisticsBucket>> ReadAggregatedBuckets(
        DbDataReader rs,
        TimeSpan bucketSize,
        CancellationToken cancellationToken)
    {
        List<ExecutionStatisticsBucket> buckets = [];
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            buckets.Add(new ExecutionStatisticsBucket(ExecutionStatisticsBuilder.StartOf(ReadLong(rs, 0), bucketSize))
            {
                SucceededCount = ReadLong(rs, 1),
                FailedCount = ReadLong(rs, 2),
                CancelledCount = ReadLong(rs, 3),
                SkippedCount = ReadLong(rs, 4),
                MaxDuration = TimeSpan.FromTicks(ReadLong(rs, 5)),
                P50Duration = TimeSpan.FromTicks(ReadLong(rs, 6)),
                P95Duration = TimeSpan.FromTicks(ReadLong(rs, 7))
            });
        }

        return buckets;
    }

    /// <summary>
    /// Up to five rows a bucket, by bucket and then rank: the runs either side of each percentile's rank and
    /// the longest, each carrying the bucket's counts.
    /// </summary>
    internal static async ValueTask<List<ExecutionStatisticsBucket>> ReadRankedBuckets(
        DbDataReader rs,
        TimeSpan bucketSize,
        CancellationToken cancellationToken)
    {
        List<ExecutionStatisticsBucket> buckets = [];
        Dictionary<long, long> durationByRank = [];
        long? current = null;
        ExecutionStatisticsBucket? counts = null;
        long runs = 0;

        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            long bucket = ReadLong(rs, 0);
            if (bucket != current)
            {
                if (counts is not null)
                {
                    buckets.Add(Timed(counts, durationByRank, runs));
                }

                current = bucket;
                durationByRank.Clear();
                runs = ReadLong(rs, 3);
                counts = new ExecutionStatisticsBucket(ExecutionStatisticsBuilder.StartOf(bucket, bucketSize))
                {
                    SucceededCount = ReadLong(rs, 4),
                    FailedCount = ReadLong(rs, 5),
                    CancelledCount = ReadLong(rs, 6),
                    SkippedCount = ReadLong(rs, 7)
                };
            }

            durationByRank[ReadLong(rs, 2)] = ReadLong(rs, 1);
        }

        if (counts is not null)
        {
            buckets.Add(Timed(counts, durationByRank, runs));
        }

        return buckets;

        static ExecutionStatisticsBucket Timed(ExecutionStatisticsBucket counts, Dictionary<long, long> durationByRank, long runs) => counts with
        {
            P50Duration = PercentileOfRanks(durationByRank, runs, ExecutionStatisticsBuilder.Median),
            P95Duration = PercentileOfRanks(durationByRank, runs, ExecutionStatisticsBuilder.NinetyFifth),
            MaxDuration = TimeSpan.FromTicks(durationByRank[runs])
        };
    }

    /// <summary>
    /// A percentile from the durations at the ranks either side of it, ranks counted from one as
    /// <c>ROW_NUMBER</c> counts them.
    /// </summary>
    private static TimeSpan PercentileOfRanks(Dictionary<long, long> durationByRank, long runs, int hundredths)
    {
        (int lower, int remainder) = ExecutionStatisticsBuilder.Rank(runs, hundredths);
        long below = durationByRank[lower + 1];
        long above = remainder == 0 ? below : durationByRank[lower + 2];
        return ExecutionStatisticsBuilder.Interpolate(below, above, remainder);
    }

    /// <summary>
    /// An integer column: not <c>GetInt64</c>, because Oracle hands back a decimal for a <c>NUMBER</c> and a
    /// floored quotient, and Firebird 4 an <c>INT128</c>, as a <see cref="BigInteger" />, for a <c>SUM</c> of
    /// <c>BIGINT</c>s.
    /// </summary>
    private static long ReadLong(DbDataReader rs, int ordinal) => rs.GetValue(ordinal) switch
    {
        BigInteger wide => (long) wide,
        object value => Convert.ToInt64(value, CultureInfo.InvariantCulture)
    };

    /// <summary>Reads one page of the recorded misfires, newest first.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="query">Which misfires to return, and how many.</param>
    /// <param name="notBefore">The age bound: rows older than this are not part of the history.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<PagedResult<MisfireHistoryEntry>> SelectMisfireHistory(
        ConnectionAndTransactionHolder conn,
        MisfireHistoryQuery query,
        DateTimeOffset notBefore,
        CancellationToken cancellationToken = default)
    {
        string schedulerName = query.SchedulerName;

        if (query.Trigger is not null && query.IncludeBackfills)
        {
            // The trigger's own misfires and its slots' as two branches, as the execution listing reads them.
            return await SelectHistoryWithBackfills(
                conn,
                query,
                schedulerName,
                HistoryBranchShape.Misfires,
                HistoryTriggerReadHint(HistoryTriggerRead.MisfirePage),
                HistoryTriggerReadHint(HistoryTriggerRead.MisfireCount),
                DescribeMisfireHistoryBranch(query, notBefore, HistoryTriggerMatch.Exact),
                DescribeMisfireHistoryBranch(query, notBefore, HistoryTriggerMatch.BackfillsOnly),
                reader => ReadMisfireHistoryEntry(reader, schedulerName),
                cancellationToken).ConfigureAwait(false);
        }

        StringBuilder predicateBuilder = new();
        List<KeyValuePair<string, object?>> parameters = [];

        // As SelectExecutionHistory: a trigger with its backfills went to the branches above.
        AppendMisfireHistoryPredicates(predicateBuilder, parameters, query, notBefore, HistoryTriggerMatch.Exact);

        string predicate = predicateBuilder.ToString();
        string count = WithHint(StdAdoConstants.SqlCountMisfireHistory, TriggerReadHint(HistoryTriggerRead.MisfireCount, query.Trigger)) + predicate;

        if (IsCountOnly(query))
        {
            return CountOnlyResult<MisfireHistoryEntry>(query, await CountHistory(
                conn, count, schedulerName, parameters, cancellationToken).ConfigureAwait(false));
        }

        List<MisfireHistoryEntry> items;
        bool hasMore;

        using (DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildPagedSql(
                   WithHint(StdAdoConstants.SqlSelectMisfireHistory, TriggerReadHint(HistoryTriggerRead.MisfirePage, query.Trigger))
                   + predicate + StdAdoConstants.SqlOrderByMisfireHistory, query))))
        {
            BindHistoryParameters(cmd, schedulerName, parameters);
            BindPaging(cmd, query);

            (items, hasMore) = await ReadPage(
                cmd, query, reader => ReadMisfireHistoryEntry(reader, schedulerName), cancellationToken).ConfigureAwait(false);
        }

        int? totalCount = null;
        if (query.IncludeTotalCount)
        {
            totalCount = await CountHistory(conn, count, schedulerName, parameters, cancellationToken).ConfigureAwait(false);
        }

        return new PagedResult<MisfireHistoryEntry>(items, hasMore, totalCount);
    }

    /// <summary>Counts the misfires recorded since an instant.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose misfires to count.</param>
    /// <param name="since">The instant to count from.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> CountMisfireHistorySince(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlCountMisfiresSince));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.HistorySince, GetDbDateTimeValue(since));

        return await SelectCount(cmd, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The instant the count bound falls on, or <see langword="null" /> when the feed holds no more
    /// rows than the bound allows.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="misfires">Whether the misfire feed is being trimmed rather than the execution one.</param>
    /// <param name="schedulerName">The scheduler whose rows to bound.</param>
    /// <param name="keep">How many rows the bound keeps.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<DateTimeOffset?> SelectHistoryCountBoundary(
        ConnectionAndTransactionHolder conn,
        bool misfires,
        string schedulerName,
        int keep,
        CancellationToken cancellationToken = default)
    {
        string sql = misfires
            ? StdAdoConstants.SqlSelectMisfireHistoryCountBoundary
            : StdAdoConstants.SqlSelectExecutionHistoryCountBoundary;

        return SelectHistoryBoundary(conn, sql, schedulerName, cutoff: null, skip: keep, cancellationToken);
    }

    /// <summary>
    /// The instant one sweep batch of expired rows ends at, or <see langword="null" /> when fewer than
    /// a batch have expired — which is what tells the sweep it can finish in one statement.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="misfires">Whether the misfire feed is being swept rather than the execution one.</param>
    /// <param name="schedulerName">The scheduler whose rows to bound.</param>
    /// <param name="cutoff">The instant rows expire below.</param>
    /// <param name="batchSize">How many rows one statement should delete.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<DateTimeOffset?> SelectHistoryBatchBoundary(
        ConnectionAndTransactionHolder conn,
        bool misfires,
        string schedulerName,
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        string sql = misfires
            ? StdAdoConstants.SqlSelectMisfireHistoryBatchBoundary
            : StdAdoConstants.SqlSelectExecutionHistoryBatchBoundary;

        return SelectHistoryBoundary(conn, sql, schedulerName, cutoff, skip: batchSize, cancellationToken);
    }

    /// <summary>Deletes the rows of one feed that fall below an instant.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="misfires">Whether the misfire feed is being swept rather than the execution one.</param>
    /// <param name="schedulerName">The scheduler whose rows to delete.</param>
    /// <param name="cutoff">The instant to delete below, which the caller has bounded.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> DeleteHistoryBefore(
        ConnectionAndTransactionHolder conn,
        bool misfires,
        string schedulerName,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        string sql = misfires
            ? StdAdoConstants.SqlDeleteMisfireHistoryBefore
            : StdAdoConstants.SqlDeleteExecutionHistoryBefore;

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.HistoryCutoff, GetDbDateTimeValue(cutoff));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The instant one sweep batch of a slice's expired executions ends at, or <see langword="null" />
    /// when fewer than a batch have expired.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose rows to bound.</param>
    /// <param name="slice">A retention tier's results, or the capped job.</param>
    /// <param name="cutoff">The instant the slice's rows expire below.</param>
    /// <param name="batchSize">How many rows one statement should delete.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<DateTimeOffset?> SelectExecutionHistorySliceBoundary(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        ExecutionHistorySlice slice,
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        StringBuilder sql = new(StdAdoConstants.SqlSelectExecutionHistoryFiredTimeBefore);
        List<KeyValuePair<string, object?>> parameters = [new(SqlParameters.HistoryCutoff, GetDbDateTimeValue(cutoff))];

        AppendSlicePredicate(sql, parameters, slice);
        sql.Append(StdAdoConstants.SqlOrderByFiredTime);

        return SelectHistoryBoundary(conn, sql.ToString(), schedulerName, parameters, skip: batchSize, cancellationToken);
    }

    /// <summary>Deletes a slice's executions that fall below an instant.</summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose rows to delete.</param>
    /// <param name="slice">A retention tier's results, or the capped job.</param>
    /// <param name="cutoff">The instant to delete below, which the caller has bounded.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> DeleteExecutionHistorySlice(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        ExecutionHistorySlice slice,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        StringBuilder sql = new(StdAdoConstants.SqlDeleteExecutionHistoryBefore);
        List<KeyValuePair<string, object?>> parameters = [new(SqlParameters.HistoryCutoff, GetDbDateTimeValue(cutoff))];

        AppendSlicePredicate(sql, parameters, slice);

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql.ToString()));
        BindHistoryParameters(cmd, schedulerName, parameters);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The jobs with more executions that did not fail than <paramref name="cap" />, by group and then
    /// name, at most <paramref name="take" /> of them.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose jobs to count.</param>
    /// <param name="cap">How many rows of a job the cap keeps.</param>
    /// <param name="take">How many jobs to return.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<List<JobKey>> SelectJobsOverHistoryCap(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        int cap,
        int take,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(ApplyPaging(StdAdoConstants.SqlSelectJobsOverHistoryCap, takeLimited: true)));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.HistoryNotFailedSucceeded, GetDbBooleanValue(true));
        AddCommandParameter(cmd, SqlParameters.HistoryJobCap, cap);
        AddPagingParameters(cmd, skip: 0, take, takeLimited: true);

        List<JobKey> jobs = [];
        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add(new JobKey(rs.GetString(1), rs.GetString(0)));
        }

        return jobs;
    }

    /// <summary>
    /// The fire time of the newest execution of a job the per-job cap removes, or <see langword="null" />
    /// when the job is within the cap. Its failures are neither counted nor removed.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler the job belongs to.</param>
    /// <param name="job">The job.</param>
    /// <param name="keep">How many rows the cap keeps.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual ValueTask<DateTimeOffset?> SelectJobHistoryCapBoundary(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        JobKey job,
        int keep,
        CancellationToken cancellationToken = default)
    {
        StringBuilder sql = new(StdAdoConstants.SqlSelectExecutionHistoryFiredTime);
        List<KeyValuePair<string, object?>> parameters = [];

        AppendSlicePredicate(sql, parameters, new ExecutionHistorySlice { CappedJob = job });
        sql.Append(StdAdoConstants.SqlOrderByFiredTimeDescending);

        return SelectHistoryBoundary(conn, sql.ToString(), schedulerName, parameters, skip: keep, cancellationToken);
    }

    /// <summary>
    /// Deletes the run statuses of jobs that no longer exist and last fired before an instant.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose statuses to delete.</param>
    /// <param name="cutoff">The longest retention window's cutoff.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> DeleteOrphanedJobRunStatuses(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlDeleteOrphanedJobStatuses));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.HistoryCutoff, GetDbDateTimeValue(cutoff));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the database has <c>QRTZ_TRIGGER_STATUS</c>: asked only after a status read failed saying a table does
    /// not exist, by a store whose database was never validated, a store window's.
    /// </summary>
    /// <remarks>
    /// Only the dialect's "no such table" answers <see langword="false" />. Any other failure of the probe, a
    /// connection lost since the read, propagates, so it reads as the failed read it is rather than as a database
    /// nobody migrated.
    /// </remarks>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<bool> HasTriggerRunStatusTable(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlProbeTriggerStatus));

        try
        {
            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbException failure) when (UndefinedTableDetector.IsUndefinedTable(failure))
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes the run statuses of triggers that no longer exist and last fired before an instant.
    /// </summary>
    /// <param name="conn">The unit of work, which is the history store's own connection.</param>
    /// <param name="schedulerName">The scheduler whose statuses to delete.</param>
    /// <param name="cutoff">The longest retention window's cutoff.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<int> DeleteOrphanedTriggerRunStatuses(
        ConnectionAndTransactionHolder conn,
        string schedulerName,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlDeleteOrphanedTriggerStatuses));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.HistoryCutoff, GetDbDateTimeValue(cutoff));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------
    // Building the reads
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The age bound and every filter of a history listing, which the run statistics apply too, so a chart
    /// counts the rows its page lists. <paramref name="triggerMatch" /> says how its trigger is matched.
    /// </summary>
    private void AppendExecutionHistoryPredicates(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        ExecutionHistoryQuery query,
        DateTimeOffset notBefore,
        HistoryTriggerMatch triggerMatch)
    {
        // The slots' branch bounds fire time on an expression no index answers: see SqlBackfillSlotsNotBefore.
        bool slots = triggerMatch == HistoryTriggerMatch.BackfillsOnly;

        predicate.Append(slots ? StdAdoConstants.SqlBackfillSlotsNotBefore : StdAdoConstants.SqlExecutionHistoryNotBefore);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryCutoff, GetDbDateTimeValue(notBefore)));

        AppendNodePredicate(predicate, parameters, query.SchedulerInstanceId);
        AppendContainsPredicate(
            predicate,
            parameters,
            SqlParameters.HistoryJobContains,
            HistoryKeyExpression(AdoConstants.ColumnJobGroup, AdoConstants.ColumnJobName),
            query.JobContains);
        AppendContainsPredicate(
            predicate,
            parameters,
            SqlParameters.HistoryTriggerContains,
            HistoryKeyExpression(AdoConstants.ColumnTriggerGroup, AdoConstants.ColumnTriggerName),
            query.TriggerContains);
        AppendFailedFinallyPredicate(predicate, parameters, query.FailedFinally);
        AppendJobPredicate(predicate, parameters, query.Job);
        AppendTriggerPredicate(predicate, parameters, query.Trigger, triggerMatch);
        AppendFireInstancePredicate(predicate, parameters, query.FireInstanceId);
        AppendOriginPredicate(predicate, parameters, query.Origin);
        AppendExceptionTypePredicate(predicate, parameters, query.ExceptionType);
        AppendFailedItemsPredicate(predicate, query.HasFailedItems);
        AppendInstantPredicate(
            predicate,
            parameters,
            slots ? StdAdoConstants.SqlBackfillSlotsFiredFrom : StdAdoConstants.SqlExecutionHistoryFiredFrom,
            SqlParameters.HistoryFiredFrom,
            query.FiredFrom);
        AppendInstantPredicate(
            predicate,
            parameters,
            slots ? StdAdoConstants.SqlBackfillSlotsFiredBefore : StdAdoConstants.SqlExecutionHistoryFiredBefore,
            SqlParameters.HistoryFiredBefore,
            query.FiredBefore);

        if (query.Results is { } results)
        {
            AppendResultsPredicate(predicate, parameters, results);
        }
    }

    /// <summary>
    /// The age bound and every filter of a misfire listing. <paramref name="triggerMatch" /> says how its trigger is
    /// matched.
    /// </summary>
    private void AppendMisfireHistoryPredicates(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        MisfireHistoryQuery query,
        DateTimeOffset notBefore,
        HistoryTriggerMatch triggerMatch)
    {
        // The slots' branch bounds the misfire time on an expression no index answers: see SqlMisfireBackfillSlotsNotBefore.
        predicate.Append(triggerMatch == HistoryTriggerMatch.BackfillsOnly
            ? StdAdoConstants.SqlMisfireBackfillSlotsNotBefore
            : StdAdoConstants.SqlMisfireHistoryNotBefore);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryCutoff, GetDbDateTimeValue(notBefore)));

        AppendNodePredicate(predicate, parameters, query.SchedulerInstanceId);
        AppendContainsPredicate(
            predicate,
            parameters,
            SqlParameters.HistoryTriggerContains,
            HistoryKeyExpression(AdoConstants.ColumnTriggerGroup, AdoConstants.ColumnTriggerName),
            query.TriggerContains);
        AppendJobPredicate(predicate, parameters, query.Job);
        AppendTriggerPredicate(predicate, parameters, query.Trigger, triggerMatch);

        if (query.Reasons is { } reasons)
        {
            AppendReasonsPredicate(predicate, parameters, reasons);
        }
    }

    private async ValueTask<DateTimeOffset?> SelectHistoryBoundary(
        ConnectionAndTransactionHolder conn,
        string sql,
        string schedulerName,
        DateTimeOffset? cutoff,
        int skip,
        CancellationToken cancellationToken)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(ApplyPaging(sql, takeLimited: true)));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        if (cutoff is { } expiry)
        {
            AddCommandParameter(cmd, SqlParameters.HistoryCutoff, GetDbDateTimeValue(expiry));
        }

        AddPagingParameters(cmd, skip, take: 1, takeLimited: true);

        object? boundary = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return boundary is null ? null : GetDateTimeFromDbValue(boundary);
    }

    /// <summary>
    /// <see cref="SelectHistoryBoundary(ConnectionAndTransactionHolder, string, string, DateTimeOffset?, int, CancellationToken)" />
    /// for a statement whose predicates the caller composed: the scheduler, then
    /// <paramref name="parameters" /> in the order the statement names them, then the page.
    /// </summary>
    private async ValueTask<DateTimeOffset?> SelectHistoryBoundary(
        ConnectionAndTransactionHolder conn,
        string sql,
        string schedulerName,
        List<KeyValuePair<string, object?>> parameters,
        int skip,
        CancellationToken cancellationToken)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(ApplyPaging(sql, takeLimited: true)));

        BindHistoryParameters(cmd, schedulerName, parameters);
        AddPagingParameters(cmd, skip, take: 1, takeLimited: true);

        object? boundary = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return boundary is null ? null : GetDateTimeFromDbValue(boundary);
    }

    /// <summary>
    /// Narrows a sweep statement to a slice: a capped job's rows that did not fail, then a tier's results.
    /// </summary>
    private void AppendSlicePredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        ExecutionHistorySlice slice)
    {
        if (slice.CappedJob is { } job)
        {
            AppendJobPredicate(predicate, parameters, job);
            predicate.Append(StdAdoConstants.SqlExecutionHistoryNotFailed);
            parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryNotFailedSucceeded, GetDbBooleanValue(true)));
        }

        if (slice.Results is { } results)
        {
            AppendResultsPredicate(predicate, parameters, results);
        }
    }

    /// <summary>Narrows a history read to one job, matched exactly.</summary>
    private static void AppendJobPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        JobKey? job)
    {
        if (job is null)
        {
            return;
        }

        predicate.Append(StdAdoConstants.SqlHistoryJobPredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.JobGroup, job.Group));
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.JobName, job.Name));
    }

    /// <summary>
    /// Narrows a history read to one trigger, matched exactly, or to the slots a backfill of it scheduled, as
    /// <paramref name="match" /> says.
    /// </summary>
    private void AppendTriggerPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        TriggerKey? trigger,
        HistoryTriggerMatch match)
    {
        if (trigger is null)
        {
            return;
        }

        if (match == HistoryTriggerMatch.Exact)
        {
            predicate.Append(StdAdoConstants.SqlHistoryTriggerPredicate);
            parameters.Add(new KeyValuePair<string, object?>(SqlParameters.TriggerGroup, trigger.Group));
            parameters.Add(new KeyValuePair<string, object?>(SqlParameters.TriggerName, trigger.Name));
            return;
        }

        // The name is matched literally: %, _, the escape character and the dialect's own wildcards in it are
        // escaped. "@" is no wildcard anywhere.
        string slot = EscapeSqlLikeWildcards(trigger.Name, AdditionalLikeWildcards) + "@%";
        predicate.Append(StdAdoConstants.SqlHistoryBackfillSlotsPredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryBackfillGroup, SchedulerConstants.BackfillGroupPrefix + trigger.Group));
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryBackfillSlot, slot));
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryBackfillNestedSlot, slot + "@%"));
    }

    /// <summary>Narrows an execution read to one firing, matched exactly.</summary>
    private static void AppendFireInstancePredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        string? fireInstanceId)
    {
        if (string.IsNullOrWhiteSpace(fireInstanceId))
        {
            return;
        }

        predicate.Append(StdAdoConstants.SqlExecutionHistoryFireInstancePredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryFireInstanceId, fireInstanceId));
    }

    /// <summary>Narrows an execution read to the runs that ran for one reason.</summary>
    private static void AppendOriginPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        FiringOrigin? origin)
    {
        if (origin is null)
        {
            return;
        }

        predicate.Append(StdAdoConstants.SqlExecutionHistoryOriginPredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryOrigin, (int) origin.Value));
    }

    /// <summary>Narrows an execution read to the runs that failed with one exception type, matched exactly.</summary>
    private static void AppendExceptionTypePredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        string? exceptionType)
    {
        if (string.IsNullOrWhiteSpace(exceptionType))
        {
            return;
        }

        predicate.Append(StdAdoConstants.SqlExecutionHistoryExceptionTypePredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryExceptionType, exceptionType));
    }

    /// <summary>
    /// Narrows an execution read to the runs with a failed item, or to the others. A literal comparison with zero
    /// rather than a parameter: the count is an integer on every dialect.
    /// </summary>
    private static void AppendFailedItemsPredicate(StringBuilder predicate, bool? hasFailedItems)
    {
        if (hasFailedItems is not { } wanted)
        {
            return;
        }

        predicate.Append(wanted
            ? StdAdoConstants.SqlExecutionHistoryWithFailedItemsPredicate
            : StdAdoConstants.SqlExecutionHistoryWithoutFailedItemsPredicate);
    }

    /// <summary>Narrows a history read to the rows on one side of an instant.</summary>
    private void AppendInstantPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        string fragment,
        string parameterName,
        DateTimeOffset? instant)
    {
        if (instant is not { } value)
        {
            return;
        }

        predicate.Append(fragment);
        parameters.Add(new KeyValuePair<string, object?>(parameterName, GetDbDateTimeValue(value)));
    }

    /// <summary>
    /// Narrows a history statement to the rows whose effective result is one of <paramref name="results" />.
    /// </summary>
    /// <remarks>
    /// One fragment per result, in the enumeration's order and each once, whatever order and repeats the
    /// caller used, so the statement texts stay few. A set that names no result this version knows —
    /// the empty one included — matches nothing, rather than being read as no filter.
    /// </remarks>
    private void AppendResultsPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        IReadOnlyCollection<JobRunResult> results)
    {
        bool any = false;
        foreach (JobRunResult result in knownResults)
        {
            if (!results.Contains(result))
            {
                continue;
            }

            predicate.Append(any ? " OR " : " AND (");
            any = true;

            switch (result)
            {
                case JobRunResult.Succeeded:
                    predicate.Append(StdAdoConstants.SqlExecutionHistoryResultSucceeded);
                    parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryLegacySucceeded, GetDbBooleanValue(true)));
                    break;
                case JobRunResult.Failed:
                    predicate.Append(StdAdoConstants.SqlExecutionHistoryResultFailed);
                    parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryLegacyFailed, GetDbBooleanValue(false)));
                    break;
                case JobRunResult.Cancelled:
                    predicate.Append(StdAdoConstants.SqlExecutionHistoryResultCancelled);
                    break;
                default:
                    predicate.Append(StdAdoConstants.SqlExecutionHistoryResultSkipped);
                    break;
            }
        }

        predicate.Append(any ? ")" : StdAdoConstants.SqlMatchesNothing);
    }

    /// <summary>
    /// Narrows a misfire read to the rows whose reason is one of <paramref name="reasons" />.
    /// </summary>
    /// <remarks>
    /// As the result filter is built: a fragment per reason in the enumeration's order, each bound once, and
    /// a set naming no reason this version knows matches nothing. A row a 4.2 node wrote has no reason and
    /// is matched as <see cref="MisfireReason.Missed" />, as it reads.
    /// </remarks>
    private static void AppendReasonsPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        IReadOnlyCollection<MisfireReason> reasons)
    {
        bool any = false;
        foreach (MisfireReason reason in knownReasons)
        {
            if (!reasons.Contains(reason))
            {
                continue;
            }

            predicate.Append(any ? " OR " : " AND (");
            any = true;

            (string fragment, string parameterName) = reason switch
            {
                MisfireReason.Missed => (StdAdoConstants.SqlMisfireHistoryReasonMissed, SqlParameters.HistoryReasonMissed),
                MisfireReason.Overlap => (StdAdoConstants.SqlMisfireHistoryReasonOverlap, SqlParameters.HistoryReasonOverlap),
                _ => (StdAdoConstants.SqlMisfireHistoryReasonVetoed, SqlParameters.HistoryReasonVetoed)
            };

            predicate.Append(fragment);
            parameters.Add(new KeyValuePair<string, object?>(parameterName, (int) reason));
        }

        predicate.Append(any ? ")" : StdAdoConstants.SqlMatchesNothing);
    }

    private static void AppendNodePredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        string? schedulerInstanceId)
    {
        if (string.IsNullOrWhiteSpace(schedulerInstanceId))
        {
            return;
        }

        // Compared as it was written, which is what lets IDX_*_EH_INST answer the dashboard's node
        // filter with a seek. The database's collation decides case here, as it does for every other
        // key this store compares - an instance id is generated rather than typed.
        predicate.Append(StdAdoConstants.SqlHistoryNodePredicate);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryNode, schedulerInstanceId.Trim()));
    }

    /// <summary>
    /// Narrows a history read to the occurrences that gave up, or to everything else.
    /// </summary>
    /// <remarks>
    /// The <see langword="true" /> and <see langword="false" /> are bound once each and named by both
    /// forms of the predicate, so a dialect that stores a boolean as something other than a bit gets
    /// its own spelling of them from <c>GetDbBooleanValue</c> rather than from the statement text.
    /// </remarks>
    private void AppendFailedFinallyPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        bool? failedFinally)
    {
        if (failedFinally is not { } wanted)
        {
            return;
        }

        predicate.Append(wanted
            ? StdAdoConstants.SqlExecutionHistoryFailedFinally
            : StdAdoConstants.SqlExecutionHistoryNotFailedFinally);

        // "Gave up" is two falses ANDed; "everything else" is the De Morgan of it, two trues ORed.
        object? comparand = GetDbBooleanValue(!wanted);
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.Succeeded, comparand));
        parameters.Add(new KeyValuePair<string, object?>(SqlParameters.HistoryRetryScheduled, comparand));
    }

    private void AppendContainsPredicate(
        StringBuilder predicate,
        List<KeyValuePair<string, object?>> parameters,
        string parameterName,
        string keyExpression,
        string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return;
        }

        predicate.Append(" AND ").Append(keyExpression).Append(" LIKE @").Append(parameterName)
            .Append(StdAdoConstants.SqlLikeEscapeClause);

        string pattern = "%" + EscapeSqlLikeWildcards(filter.Trim(), AdditionalLikeWildcards).ToLowerInvariant() + "%";
        parameters.Add(new KeyValuePair<string, object?>(parameterName, pattern));
    }

    private async ValueTask<int> CountHistory(
        ConnectionAndTransactionHolder conn,
        string sql,
        string schedulerName,
        List<KeyValuePair<string, object?>> parameters,
        CancellationToken cancellationToken)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        BindHistoryParameters(cmd, schedulerName, parameters);
        return await SelectCount(cmd, cancellationToken).ConfigureAwait(false);
    }

    private void BindHistoryParameters(
        DbCommand cmd,
        string schedulerName,
        List<KeyValuePair<string, object?>> parameters)
    {
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        foreach (KeyValuePair<string, object?> parameter in parameters)
        {
            AddCommandParameter(cmd, parameter.Key, parameter.Value);
        }
    }

    private ExecutionHistoryEntry ReadExecutionHistoryEntry(DbDataReader rs, string schedulerName, ExecutionHistoryOrdinals outcome)
    {
        return new ExecutionHistoryEntry(
            SchedulerName: schedulerName,
            SchedulerInstanceId: rs.GetString(0),
            JobGroup: rs.GetString(2),
            JobName: rs.GetString(1),
            TriggerGroup: rs.GetString(4),
            TriggerName: rs.GetString(3),
            FiredAtUtc: GetDateTimeFromDbValue(rs.GetValue(5)) ?? DateTimeOffset.MinValue,
            Duration: TimeSpan.FromTicks(Convert.ToInt64(rs.GetValue(6), CultureInfo.InvariantCulture)),
            Succeeded: GetBooleanFromDbValue(rs.GetValue(7)),
            ExceptionMessage: rs.IsDBNull(8) ? null : rs.GetString(8))
        {
            RetryAttempt = Convert.ToInt32(rs.GetValue(9), CultureInfo.InvariantCulture),
            RetryScheduled = GetBooleanFromDbValue(rs.GetValue(10)),
            EntryId = rs.GetString(11),
            Result = ReadResult(rs, outcome.Result),
            Summary = ReadOptionalString(rs, outcome.Summary),
            MetricsJson = ReadOptionalString(rs, outcome.Metrics),
            Manual = ReadOptionalFlag(rs, outcome.Manual),
            FireInstanceId = ReadOptionalString(rs, outcome.FireInstanceId),
            InputTooLarge = ReadOptionalFlag(rs, outcome.InputTooLarge),
            DueTimeUtc = ReadOptionalInstant(rs, outcome.DueTime),
            StartDelay = ReadOptionalDelay(rs, outcome.StartDelay),
            Origin = ReadOrigin(rs, outcome.Origin),
            ExceptionType = ReadOptionalString(rs, outcome.ExceptionType),
            RequestedBy = ReadOptionalString(rs, outcome.RequestedBy),
            ItemCount = ReadOptionalInt(rs, outcome.ItemCount),
            FailedItemCount = ReadOptionalInt(rs, outcome.FailedItemCount)
        };
    }

    /// <summary>
    /// A flag column's value, or <see langword="false" /> when it is null or not in the result set.
    /// </summary>
    private bool ReadOptionalFlag(DbDataReader rs, int ordinal)
    {
        return ordinal >= 0 && !rs.IsDBNull(ordinal) && GetBooleanFromDbValue(rs.GetValue(ordinal));
    }

    private JobRunStatus ReadJobRunStatus(DbDataReader rs, string schedulerName)
    {
        return JobRunStatusFold.Status(schedulerName, new JobKey(rs.GetString(1), rs.GetString(0)), ReadRunTally(rs));
    }

    private TriggerRunStatus ReadTriggerRunStatus(DbDataReader rs, string schedulerName)
    {
        return TriggerRunStatusFold.Status(schedulerName, new TriggerKey(rs.GetString(1), rs.GetString(0)), ReadRunTally(rs));
    }

    /// <summary>The run fields of a status row, which every status read selects after the key's group and name.</summary>
    private RunTally ReadRunTally(DbDataReader rs)
    {
        return new RunTally
        {
            FirstFiredAtUtc = GetDateTimeFromDbValue(rs.GetValue(2)) ?? DateTimeOffset.MinValue,
            LastFiredAtUtc = GetDateTimeFromDbValue(rs.GetValue(3)) ?? DateTimeOffset.MinValue,
            // Not GetInt32: Oracle hands back a decimal for a NUMBER column.
            LastResult = (JobRunResult) Convert.ToInt32(rs.GetValue(4), CultureInfo.InvariantCulture),
            LastDuration = TimeSpan.FromTicks(Convert.ToInt64(rs.GetValue(5), CultureInfo.InvariantCulture)),
            LastSchedulerInstanceId = rs.GetString(6),
            LastEntryId = ReadOptionalString(rs, 7),
            LastSummary = ReadOptionalString(rs, 8),
            LastSucceededAtUtc = GetDateTimeFromDbValue(rs.GetValue(9)),
            LastFailedAtUtc = GetDateTimeFromDbValue(rs.GetValue(10)),
            LastFailureMessage = ReadOptionalString(rs, 11),
            ConsecutiveFailures = Convert.ToInt32(rs.GetValue(12), CultureInfo.InvariantCulture),
            RunCount = Convert.ToInt64(rs.GetValue(13), CultureInfo.InvariantCulture),
            FailureCount = Convert.ToInt64(rs.GetValue(14), CultureInfo.InvariantCulture)
        };
    }

    /// <summary>A text column's value, or <see langword="null" /> when it is null or not in the result set.</summary>
    private static string? ReadOptionalString(DbDataReader rs, int ordinal)
    {
        return ordinal < 0 || rs.IsDBNull(ordinal) ? null : rs.GetString(ordinal);
    }

    /// <summary>
    /// A row's <c>RESULT</c>: <see langword="null" /> on a row a 4.3 node wrote, and for a value a newer
    /// node wrote that this one does not know, so that <see cref="ExecutionHistoryEntry.EffectiveResult" />
    /// reads it from <c>SUCCEEDED</c>.
    /// </summary>
    private static JobRunResult? ReadResult(DbDataReader rs, int ordinal)
    {
        if (ordinal < 0 || rs.IsDBNull(ordinal))
        {
            return null;
        }

        JobRunResult result = (JobRunResult) Convert.ToInt32(rs.GetValue(ordinal), CultureInfo.InvariantCulture);
        return Enum.IsDefined(result) ? result : null;
    }

    /// <summary>A timestamp column's value, or <see langword="null" /> when it is null or not in the result set.</summary>
    private DateTimeOffset? ReadOptionalInstant(DbDataReader rs, int ordinal)
    {
        return ordinal < 0 || rs.IsDBNull(ordinal) ? null : GetDateTimeFromDbValue(rs.GetValue(ordinal));
    }

    /// <summary>An integer column's value, or <see langword="null" /> when it is null or not in the result set.</summary>
    /// <remarks>Not <c>GetInt32</c>: Oracle hands back a decimal for a <c>NUMBER</c> column.</remarks>
    private static int? ReadOptionalInt(DbDataReader rs, int ordinal)
    {
        return ordinal < 0 || rs.IsDBNull(ordinal) ? null : Convert.ToInt32(rs.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    /// <summary>A ticks column's value as a <see cref="TimeSpan" />, or <see langword="null" /> when it is null or not in the result set.</summary>
    private static TimeSpan? ReadOptionalDelay(DbDataReader rs, int ordinal)
    {
        return ordinal < 0 || rs.IsDBNull(ordinal)
            ? null
            : TimeSpan.FromTicks(Convert.ToInt64(rs.GetValue(ordinal), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A row's <c>ORIGIN</c>: <see langword="null" /> on a row a 4.8 node wrote, and for a value a newer
    /// node wrote that this one does not know.
    /// </summary>
    private static FiringOrigin? ReadOrigin(DbDataReader rs, int ordinal)
    {
        if (ordinal < 0 || rs.IsDBNull(ordinal))
        {
            return null;
        }

        // Not GetInt32: Oracle hands back a decimal for a NUMBER column.
        FiringOrigin origin = (FiringOrigin) Convert.ToInt32(rs.GetValue(ordinal), CultureInfo.InvariantCulture);
        return Enum.IsDefined(origin) ? origin : null;
    }

    /// <summary>
    /// Where the 4.4 outcome columns stand in a history read, or <c>-1</c> for one it does not carry.
    /// </summary>
    /// <remarks>
    /// Found by name, once per read, as the acquisition's non-concurrency flag is: a statement written
    /// before 4.4 does not project them, and its rows still read, with no outcome. The 4.9 columns are
    /// found the same way, so a statement written before 4.9 reads with no due time, delay, origin or
    /// exception type, and so are the 4.10 requester and item counts.
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ExecutionHistoryOrdinals(int Result, int Summary, int Metrics, int Manual, int FireInstanceId, int InputTooLarge, int DueTime, int StartDelay, int Origin, int ExceptionType, int RequestedBy, int ItemCount, int FailedItemCount)
    {
        public static ExecutionHistoryOrdinals Of(DbDataReader rs) => new(
            OptionalOrdinal(rs, AdoConstants.ColumnResult),
            OptionalOrdinal(rs, AdoConstants.ColumnSummary),
            OptionalOrdinal(rs, AdoConstants.ColumnMetrics),
            OptionalOrdinal(rs, AdoConstants.ColumnManual),
            OptionalOrdinal(rs, AdoConstants.ColumnFireInstanceId),
            OptionalOrdinal(rs, AdoConstants.ColumnJobInputTooLarge),
            OptionalOrdinal(rs, AdoConstants.ColumnDueTime),
            OptionalOrdinal(rs, AdoConstants.ColumnStartDelay),
            OptionalOrdinal(rs, AdoConstants.ColumnOrigin),
            OptionalOrdinal(rs, AdoConstants.ColumnExceptionType),
            OptionalOrdinal(rs, AdoConstants.ColumnRequestedBy),
            OptionalOrdinal(rs, AdoConstants.ColumnItemCount),
            OptionalOrdinal(rs, AdoConstants.ColumnFailedItemCount));
    }

    private MisfireHistoryEntry ReadMisfireHistoryEntry(DbDataReader rs, string schedulerName)
    {
        // A trigger need not name a job, so both key halves are read before either is used.
        string? jobName = rs.IsDBNull(3) ? null : rs.GetString(3);
        string? jobGroup = rs.IsDBNull(4) ? null : rs.GetString(4);

        return new MisfireHistoryEntry(
            SchedulerName: schedulerName,
            SchedulerInstanceId: rs.GetString(0),
            TriggerGroup: rs.GetString(2),
            TriggerName: rs.GetString(1),
            JobKey: jobName is null || jobGroup is null ? null : new JobKey(jobName, jobGroup),
            MisfiredAtUtc: GetDateTimeFromDbValue(rs.GetValue(5)) ?? DateTimeOffset.MinValue,
            ScheduledFireTimeUtc: rs.IsDBNull(6) ? null : GetDateTimeFromDbValue(rs.GetValue(6)))
        {
            Reason = ReadMisfireReason(rs, 7)
        };
    }

    /// <summary>
    /// A row's reason: <see cref="MisfireReason.Missed" /> for one a 4.2 node wrote, which has none, and
    /// for a value a newer node wrote that this one does not know.
    /// </summary>
    private static MisfireReason ReadMisfireReason(DbDataReader rs, int ordinal)
    {
        if (rs.IsDBNull(ordinal))
        {
            return MisfireReason.Missed;
        }

        // Not GetInt32: Oracle hands back a decimal for a NUMBER column.
        MisfireReason reason = (MisfireReason) Convert.ToInt32(rs.GetValue(ordinal), CultureInfo.InvariantCulture);
        return Enum.IsDefined(reason) ? reason : MisfireReason.Missed;
    }
}
