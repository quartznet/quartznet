using System.Collections;
using System.Collections.Frozen;
using System.Data.Common;
using System.Globalization;

using Microsoft.Extensions.Logging;

using Quartz.Impl.Triggers;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

public partial class StdAdoDelegate
{
    /// <summary>
    /// Reduces an old-state set to the distinct states it names, which is what the generated predicate
    /// is built and bound for. A disjunction cannot tell a repeated term apart from a single one, so
    /// folding duplicates away only keeps the number of distinct statement texts down.
    /// </summary>
    /// <exception cref="ArgumentException">The set is empty, which would match no trigger at all.</exception>
    private static List<StoredTriggerState> DistinctStates(IReadOnlyCollection<StoredTriggerState> oldStates, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(oldStates, parameterName);

        List<StoredTriggerState> distinct = new(oldStates.Count);
        foreach (StoredTriggerState state in oldStates)
        {
            if (!distinct.Contains(state))
            {
                distinct.Add(state);
            }
        }

        if (distinct.Count == 0)
        {
            Throw.ArgumentException("At least one old state is required.", parameterName);
        }

        return distinct;
    }

    /// <summary>
    /// Binds the parameters of the predicate <see cref="AdoUtil.BuildTriggerStatePredicate" /> built for
    /// the same states, in the same order.
    /// </summary>
    private void AddOldStateParameters(DbCommand cmd, List<StoredTriggerState> oldStates)
    {
        for (int i = 0; i < oldStates.Count; i++)
        {
            AddCommandParameter(cmd, AdoUtil.TriggerStateParameter(i), StoredTriggerStates.ToStoredValue(oldStates[i]));
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerStatesFromOtherStates(
        ConnectionAndTransactionHolder conn,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        CancellationToken cancellationToken = default)
    {
        List<StoredTriggerState> states = DistinctStates(oldStates, nameof(oldStates));

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerStatesFromOtherStatesPrefix + AdoUtil.BuildTriggerStatePredicate(states.Count)));
        // Bound in the order the statement names them, as every other binder in this file is: a provider
        // that binds by name does not care, but one configured to bind by position would take
        // @newState and @schedulerName the other way round.
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddOldStateParameters(cmd, states);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<TriggerKey>> SelectTriggersInState(ConnectionAndTransactionHolder conn, StoredTriggerState state, CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggersInState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = [];
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<TriggerKey>> SelectTriggerKeysInState(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        StoredTriggerState state,
        CancellationToken cancellationToken = default)
    {
        if (triggerKeys.Count == 0)
        {
            return [];
        }

        // A repeated key would come back as a repeated row, and the predicate is a disjunction that
        // cannot tell the difference, so fold duplicates away before building it.
        List<TriggerKey> requested = Deduplicate(triggerKeys);
        List<TriggerKey> matched = [];

        for (int offset = 0; offset < requested.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, requested.Count - offset);
            int paddedCount = AdoUtil.RoundUpTriggerKeyCount(length);

            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(
                StdAdoConstants.SqlSelectTriggerKeysInStatePrefix + AdoUtil.BuildTriggerKeyPredicate(paddedCount)));

            // In the order the statement names them, so that a provider binding positionally does not
            // read the state where the scheduler name goes.
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));

            for (int i = 0; i < paddedCount; i++)
            {
                // Pad up to the bucket size by repeating the chunk's last key. The predicate is a
                // disjunction, so a repeated term cannot change which rows match.
                TriggerKey key = requested[offset + Math.Min(i, length - 1)];
                AddCommandParameter(cmd, AdoUtil.TriggerKeyNameParameter(i), key.Name);
                AddCommandParameter(cmd, AdoUtil.TriggerKeyGroupParameter(i), key.Group);
            }

            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                matched.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
            }
        }

        return matched;
    }

    /// <summary>
    /// The count a caller passes when it wants every row, rather than a batch of them.
    /// </summary>
    internal const int NoRowLimit = -1;

    /// <summary>
    /// Where this dialect's row-limiting clause goes, and what it says. The one thing a dialect has
    /// to declare in order to limit a row-limited statement: both statements that carry a limit ask
    /// here, so a dialect says it once and neither statement is rewritten by hand.
    /// </summary>
    /// <remarks>
    /// The default limits nothing, because there is no ANSI way to. The sentinel that asks for no
    /// limit at all is dealt with before this is called, so an override never sees it.
    /// </remarks>
    /// <param name="count">The most rows the statement may return, always at least one.</param>
    protected virtual SqlRowLimit GetRowLimit(int count) => SqlRowLimit.Unlimited;

    /// <summary>
    /// The row limit for a batch size, with <see cref="NoRowLimit" /> taken out of every dialect's
    /// hands: an unlimited statement is unlimited on every database, and each dialect used to spell
    /// that check for itself.
    /// </summary>
    private SqlRowLimit RowLimitFor(int count) => count == NoRowLimit ? SqlRowLimit.Unlimited : GetRowLimit(count);

    /// <summary>
    /// The statement selecting the misfired triggers to recover, limited to <paramref name="count" />
    /// rows.
    /// </summary>
    /// <remarks>
    /// The row limit is expressed through <c>GetRowLimit</c>, which is the member a dialect overrides;
    /// overriding this one is for a dialect whose whole statement differs.
    /// </remarks>
    /// <param name="count">The most rows to read, or no limit.</param>
    protected virtual string GetSelectMisfiredTriggersToRecoverSql(int count)
    {
        return StdAdoConstants.BuildSqlSelectMisfiredTriggersToRecover(RowLimitFor(count), routedShape);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> CountMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        StoredTriggerState state,
        DateTimeOffset misfireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(GetCountMisfiredTriggersInStateSql()));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddMisfireParameters(cmd, misfireTime);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
        AddExecutionGroupParameters(cmd, routedShape, routedGroups);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// How many <c>WAITING</c> triggers have misfired in the execution groups this node does <em>not</em>
    /// serve, and the earliest fire time among them (#4069).
    /// </summary>
    /// <remarks>
    /// Internal rather than a member of <see cref="IDriverDelegate" />, as
    /// <see cref="SelectPinnedTriggersBlockedElsewhere" /> is: a node that routes asks it after each
    /// misfire pass so it can say, once, that nobody is serving those groups, and a delegate without it
    /// costs a node nothing but that line. The statement is the sweep's count with the complementary
    /// clause, so it is only asked of a node that routes, where the clause exists.
    /// </remarks>
    /// <param name="conn">The sweep's connection.</param>
    /// <param name="misfireTime">The instant before which a fire time counts as missed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal async ValueTask<UnservedMisfires> CountUnservedMisfiredTriggers(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset misfireTime,
        CancellationToken cancellationToken = default)
    {
        if (!routedShape.HasClause)
        {
            return UnservedMisfires.None;
        }

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.BuildSqlCountUnservedMisfiredTriggers(routedShape)));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddMisfireParameters(cmd, misfireTime);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(StoredTriggerState.Waiting));

        // The complement binds the same names under the other prefix: a serve-list's complement is a
        // refuse-list over the same groups, and the other way round.
        AddExecutionGroupParameters(cmd, routedShape.Complement, routedGroups);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return UnservedMisfires.None;
        }

        // Read through the boxed values: the count is a NUMBER on Oracle and a BIGINT elsewhere, and
        // MIN over no rows is NULL.
        int count = Convert.ToInt32(rs.GetValue(0), CultureInfo.InvariantCulture);
        return new UnservedMisfires(count, count > 0 ? GetDateTimeFromDbValue(rs.GetValue(1)) : null);
    }

    /// <summary>
    /// The scheduler's <c>WAITING</c> triggers due by <paramref name="now" />, counted per execution group
    /// with the earliest fire time of each (#4401).
    /// </summary>
    /// <remarks>
    /// Internal rather than a member of <see cref="IDriverDelegate" />, as
    /// <see cref="CountUnservedMisfiredTriggers" /> is: the store asks it only while something collects the
    /// due-trigger gauges, and a delegate without it reports nothing. Virtual so a test can count the calls.
    /// </remarks>
    /// <param name="conn">The misfire pass's connection.</param>
    /// <param name="now">The instant a fire time has to have reached to count as due.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<List<DueTriggers>> SelectDueTriggersByExecutionGroup(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectDueTriggersByExecutionGroup));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(StoredTriggerState.Waiting));
        AddCommandParameter(cmd, SqlParameters.NoLaterThan, GetDbDateTimeValue(now));

        List<DueTriggers> due = [];

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // The count is a NUMBER on Oracle and an Int32 on SQL Server, hence the conversion. A fire
            // time stored as zero or less reads as none, and is taken as due now.
            due.Add(new DueTriggers(
                rs.IsDBNull(0) ? null : rs.GetString(0),
                Convert.ToInt64(rs.GetValue(1), CultureInfo.InvariantCulture),
                GetDateTimeFromDbValue(rs.GetValue(2)) ?? now));
        }

        return due;
    }

    /// <summary>
    /// Binds the routed groups' parameters — <c>@servedGroup0000…</c> or <c>@refusedGroup0000…</c>, in
    /// the order the clause numbers them — after the statement's own parameters, for providers that bind
    /// positionally. Nothing is bound for a shape with no clause.
    /// </summary>
    /// <param name="cmd">The command carrying a clause of <paramref name="shape" />.</param>
    /// <param name="shape">The clause's shape, whose list decides the parameter prefix.</param>
    /// <param name="groups">The scopes the clause names; the default bucket among them binds nothing.</param>
    protected void AddExecutionGroupParameters(DbCommand cmd, ExecutionGroupClauseShape shape, IReadOnlyCollection<ExecutionGroupScope>? groups)
    {
        if (shape.NamedCount == 0 || groups is null)
        {
            return;
        }

        int index = 0;
        foreach (ExecutionGroupScope scope in groups)
        {
            if (scope.Name is { } name)
            {
                AddCommandParameter(cmd, StdAdoConstants.ExecutionGroupParameter(shape.IsServeList, index++), name);
            }
        }
    }

    /// <summary>
    /// The triggers pinned to this node and due by <paramref name="noLaterThan" /> that a firing on another
    /// node holds <c>BLOCKED</c>, and when the latest such firing of a job that disallows concurrent
    /// execution was fired (#3988).
    /// </summary>
    /// <remarks>
    /// Internal rather than a member of <see cref="IDriverDelegate" />: it is a hint for how soon the
    /// scheduler looks again, and a delegate without it costs a node nothing but that hint. The statement
    /// is <see cref="StdAdoConstants.SqlSelectPinnedTriggersBlockedElsewhere" />, plain SQL every dialect
    /// Quartz ships reads as it is; the store asks it only of those dialects, not of a subclass, whose SQL
    /// it cannot vouch for.
    /// </remarks>
    /// <param name="conn">The acquisition's connection.</param>
    /// <param name="noLaterThan">The end of the acquisition's window.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal async ValueTask<PinnedTriggersBlocked> SelectPinnedTriggersBlockedElsewhere(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        CancellationToken cancellationToken = default)
    {
        // In the statement's token order, for providers that bind positionally.
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.BuildSqlSelectPinnedTriggersBlockedElsewhere(routedShape)));
        AddCommandParameter(cmd, SqlParameters.IsNonConcurrent, GetDbBooleanValue(true));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(StoredTriggerState.Blocked));
        AddCommandParameter(cmd, SqlParameters.NoLaterThan, GetDbDateTimeValue(noLaterThan));
        AddCommandParameter(cmd, SqlParameters.InstanceId, instanceId);
        AddCommandParameter(cmd, SqlParameters.InstanceName, instanceId);
        AddExecutionGroupParameters(cmd, routedShape, routedGroups);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return PinnedTriggersBlocked.None;
        }

        // Read through the boxed values: the count is a NUMBER on Oracle and a BIGINT elsewhere.
        return new PinnedTriggersBlocked(
            Convert.ToInt32(rs.GetValue(0), CultureInfo.InvariantCulture),
            GetDateTimeFromDbValue(rs.GetValue(1)));
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<IOperableTrigger>> SelectTriggersForRecoveringJobs(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken = default)
    {
        List<IOperableTrigger> triggers = [];

        // Only the firing's occurrence, due time and fired time are carried over to the recovery
        // trigger's job data, so there is no reason to build a whole record for them. The attempt is
        // set on the trigger as it is built, below.
        List<(DateTimeOffset OccurrenceTimestamp, DateTimeOffset ScheduleTimestamp, DateTimeOffset FireTimestamp)> triggerData = [];
        List<TriggerKey> keys = [];

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectInstancesRecoverableFiredTriggers)))
        {
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddCommandParameter(cmd, SqlParameters.InstanceName, instanceId);
            AddCommandParameter(cmd, SqlParameters.RequestsRecovery, GetDbBooleanValue(true));

            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                long dumId = timeProvider.GetTimestamp();

                // Looked for rather than demanded, as IS_NONCONCURRENT is on acquisition: -1 leaves the
                // recovery trigger ungrouped, which is what it was before the column was projected.
                int executionGroupOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnExecutionGroup);

                // Looked for rather than demanded, as the columns are: a row a 4.8 node wrote has
                // neither, and reads as the time the attempt was due with attempt 0 (#4272).
                int occurrenceOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnOccurrenceTime);
                int retryAttemptOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnRetryAttempt);

                while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    string jobName = rs.GetString(AdoConstants.ColumnJobName)!;
                    string jobGroup = rs.GetString(AdoConstants.ColumnJobGroup)!;
                    string trigName = rs.GetString(AdoConstants.ColumnTriggerName)!;
                    string trigGroup = rs.GetString(AdoConstants.ColumnTriggerGroup)!;
                    int priority = Convert.ToInt32(rs[AdoConstants.ColumnPriority], CultureInfo.InvariantCulture);
                    DateTimeOffset firedTime = GetDateTimeFromDbValue(rs[AdoConstants.ColumnFiredTime]) ?? DateTimeOffset.MinValue;
                    DateTimeOffset scheduledTime = GetDateTimeFromDbValue(rs[AdoConstants.ColumnScheduledTime]) ?? DateTimeOffset.MinValue;
                    DateTimeOffset occurrence = occurrenceOrdinal < 0 || rs.IsDBNull(occurrenceOrdinal)
                        ? scheduledTime
                        : GetDateTimeFromDbValue(rs.GetValue(occurrenceOrdinal)) ?? scheduledTime;
                    int retryAttempt = retryAttemptOrdinal < 0 || rs.IsDBNull(retryAttemptOrdinal)
                        ? 0
                        : Convert.ToInt32(rs.GetValue(retryAttemptOrdinal), CultureInfo.InvariantCulture);
                    SimpleTriggerImpl rcvryTrig = new SimpleTriggerImpl(timeProvider)
                    {
                        Key = new TriggerKey("recover_" + instanceId + "_" + Convert.ToString(dumId++, CultureInfo.InvariantCulture), SchedulerConstants.DefaultRecoveryGroup),
                        StartTimeUtc = occurrence,
                        JobKey = new JobKey(jobName, jobGroup),
                        Priority = priority,
                        MisfireInstructionCode = MisfireInstruction.IgnoreMisfirePolicy,

                        // A replay stands in for the firing the row records. A retry's fire leaves its
                        // previous fire time unset on a fresh trigger, so a retry's replay takes that
                        // firing's occurrence for it — without it the replay would report when it fired
                        // instead of the occurrence it stands in for (#4272). A plain firing's replay
                        // leaves it unset: Triggered sets it when the replay fires. And the firing may
                        // itself have been a retry: the row records the attempt it was, so the replay
                        // counts it too, without a read of the trigger's row — misfire handling may
                        // have zeroed that count since.
                        PreviousFireTimeUtc = retryAttempt > 0 ? occurrence : null,
                        RetryAttempt = retryAttempt,

                        // The replay is limited as the firing it stands in for was (#4081).
                        ExecutionGroup = ReadOptionalString(rs, executionGroupOrdinal)
                    };

                    triggerData.Add((occurrence, scheduledTime, firedTime));
                    triggers.Add(rcvryTrig);
                    keys.Add(new TriggerKey(trigName, trigGroup));
                }
            }
        }

        // read JobDataMaps with different reader..
        for (int i = 0; i < triggers.Count; i++)
        {
            IOperableTrigger trigger = triggers[i];
            TriggerKey key = keys[i];
            (DateTimeOffset OccurrenceTimestamp, DateTimeOffset ScheduleTimestamp, DateTimeOffset FireTimestamp) dataHolder = triggerData[i];

            // load job data map and transfer information
            JobDataMap jd = await SelectTriggerJobDataMap(conn, key, cancellationToken).ConfigureAwait(false);

            // A replay of a replay keeps the original firing's markers, as cluster recovery's does: the
            // recovery trigger's own key would lose the original group, and the execution limit it names.
            bool replaysARecovery = key.Group == SchedulerConstants.DefaultRecoveryGroup
                                    && jd.ContainsKey(SchedulerConstants.FailedJobOriginalTriggerName);
            if (!replaysARecovery)
            {
                jd[SchedulerConstants.FailedJobOriginalTriggerName] = key.Name;
                jd[SchedulerConstants.FailedJobOriginalTriggerGroup] = key.Group;
                jd[SchedulerConstants.FailedJobOriginalTriggerFireTime] = Convert.ToString(dataHolder.FireTimestamp, CultureInfo.InvariantCulture)!;
                jd[SchedulerConstants.FailedJobOriginalTriggerScheduledFireTime] = Convert.ToString(dataHolder.OccurrenceTimestamp, CultureInfo.InvariantCulture)!;

                // The trigger starts at the occurrence, and the attempt was due at SCHED_TIME: a retry's
                // after its backoff, a catch-up's when its misfire policy moved it. A late start is
                // measured from that.
                RecoveredDueTime.Record(jd, dataHolder.ScheduleTimestamp);
            }

            trigger.JobDataMap = jd;

            // The policy of the trigger that fired, so a failing replay is retried as that firing would
            // have been rather than under the job type's or the scheduler's.
            trigger.RetryPolicy = await SelectTriggerRetryPolicy(conn, key, cancellationToken).ConfigureAwait(false);
        }

        return triggers;
    }

    /// <summary>
    /// Appends the predicates a <see cref="FiredTriggerQuery" /> asks for to a FIRED_TRIGGERS statement.
    /// </summary>
    /// <remarks>
    /// The order the predicates are appended in is the order
    /// <see cref="BindFiredTriggerQuery" /> binds them in, which matters to providers that adapt named
    /// parameters positionally.
    /// </remarks>
    private static string BuildFiredTriggerQuerySql(string sql, FiredTriggerQuery query)
    {
        if (query.Trigger is not null)
        {
            sql += StdAdoConstants.SqlFiredTriggerTriggerPredicate;
        }

        if (query.Job is not null)
        {
            sql += StdAdoConstants.SqlFiredTriggerJobPredicate;
        }

        if (query.InstanceId is not null)
        {
            sql += StdAdoConstants.SqlFiredTriggerInstancePredicate;
        }

        return sql;
    }

    /// <summary>
    /// Binds the scheduler name and whatever predicates
    /// <see cref="BuildFiredTriggerQuerySql" /> appended, in the same order.
    /// </summary>
    private void BindFiredTriggerQuery(DbCommand cmd, FiredTriggerQuery query)
    {
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);

        if (query.Trigger is not null)
        {
            AddCommandParameter(cmd, SqlParameters.TriggerName, query.Trigger.Name);
            AddCommandParameter(cmd, SqlParameters.TriggerGroup, query.Trigger.Group);
        }

        if (query.Job is not null)
        {
            AddCommandParameter(cmd, SqlParameters.JobName, query.Job.Name);
            AddCommandParameter(cmd, SqlParameters.JobGroup, query.Job.Group);
        }

        if (query.InstanceId is not null)
        {
            AddCommandParameter(cmd, SqlParameters.InstanceName, query.InstanceId);
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        FiredTriggerQuery query,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildFiredTriggerQuerySql(StdAdoConstants.SqlDeleteFiredTriggers, query)));
        BindFiredTriggerQuery(cmd, query);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<bool> IsJobCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectCountExecutingFiredTriggersOfJob));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);
        AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);
        AddCommandParameter(cmd, SqlParameters.ExecutingState, StoredTriggerStates.ToStoredValue(StoredTriggerState.Executing));

        object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    /// <inheritdoc />
    public virtual async ValueTask<bool> IsTriggerCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectCountExecutingFiredTriggersOfTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.ExecutingState, StoredTriggerStates.ToStoredValue(StoredTriggerState.Executing));

        object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture) > 0;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> InsertTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        var jobData = SerializeJobData(trigger.JobDataMap);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlInsertTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, trigger.Key.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, trigger.Key.Group);
        AddCommandParameter(cmd, SqlParameters.TriggerJobName, trigger.JobKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerJobGroup, trigger.JobKey.Group);
        AddCommandParameter(cmd, SqlParameters.TriggerDescription, trigger.Description);
        AddCommandParameter(cmd, SqlParameters.TriggerNextFireTime, GetDbDateTimeValue(trigger.NextFireTimeUtc));
        AddCommandParameter(cmd, SqlParameters.TriggerPreviousFireTime, GetDbDateTimeValue(trigger.PreviousFireTimeUtc));
        AddCommandParameter(cmd, SqlParameters.TriggerState, StoredTriggerStates.ToStoredValue(state));

        var tDel = FindTriggerPersistenceDelegate(trigger);
        string type = AdoConstants.TriggerTypeBlob;
        if (tDel is not null)
        {
            type = tDel.GetHandledTriggerTypeDiscriminator();
        }

        AddCommandParameter(cmd, SqlParameters.TriggerType, type);
        AddCommandParameter(cmd, SqlParameters.TriggerStartTime, GetDbDateTimeValue(trigger.StartTimeUtc));
        AddCommandParameter(cmd, SqlParameters.TriggerEndTime, GetDbDateTimeValue(trigger.EndTimeUtc));
        AddCommandParameter(cmd, SqlParameters.TriggerCalendarName, trigger.CalendarName);
        AddCommandParameter(cmd, SqlParameters.TriggerMisfireInstruction, trigger.MisfireInstructionCode);
        AddCommandParameter(cmd, SqlParameters.TriggerJobJobDataMap, jobData, DbProvider.Metadata.BinaryParameterType);

        AddCommandParameter(cmd, SqlParameters.TriggerPriority, trigger.Priority);

        string? execGroup = trigger.ExecutionGroup;
        AddCommandParameter(cmd, SqlParameters.TriggerExecutionGroup, (object?) execGroup ?? DBNull.Value);

        PreferredNode preferredNode = trigger.PreferredNode;
        AddCommandParameter(cmd, SqlParameters.TriggerPreferredNode, (object?) preferredNode.StoredNode ?? DBNull.Value);
        AddCommandParameter(cmd, SqlParameters.TriggerPreferredNodeAuto, GetDbBooleanValue(preferredNode.StoredAutomatic));

        AddCommandParameter(cmd, SqlParameters.TriggerRetryPolicy, (object?) trigger.RetryPolicy?.ToStoredString() ?? DBNull.Value);
        AddCommandParameter(cmd, SqlParameters.TriggerRetryAttempt, trigger.RetryAttempt);

        Continuation continuation = trigger.Continuation;
        AddCommandParameter(cmd, SqlParameters.TriggerContinuesName, (object?) continuation.Parent?.Name ?? DBNull.Value);
        AddCommandParameter(cmd, SqlParameters.TriggerContinuesGroup, (object?) continuation.Parent?.Group ?? DBNull.Value);
        AddCommandParameter(cmd, SqlParameters.TriggerContinuationCondition, (object?) continuation.StoredCondition ?? DBNull.Value);
        AddCommandParameter(cmd, SqlParameters.TriggerOverlapPolicy, OverlapPolicyColumn.ToDbValue(trigger));
        AddCommandParameter(cmd, SqlParameters.TriggerMisfireThreshold, MisfireThresholdValue(trigger));
        AddCommandParameter(cmd, SqlParameters.TriggerFixedDelay, FixedDelayValue(trigger));

        int insertResult = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (tDel is null)
        {
            await InsertBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await tDel.InsertExtendedTriggerProperties(conn, trigger, state, jobDetail, cancellationToken).ConfigureAwait(false);
        }

        return insertResult;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> InsertBlobTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlInsertBlobTrigger));
        // update the blob
        byte[]? buf = SerializeObject(trigger);
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, trigger.Key.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, trigger.Key.Group);
        AddCommandParameter(cmd, SqlParameters.Blob, buf, DbProvider.Metadata.BinaryParameterType);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual ValueTask<int> UpdateTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        return WriteTrigger(conn, trigger, state, jobDetail, guard: null, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The same statement <see cref="UpdateTrigger" /> issues, with the row held to the fire time it was
    /// read with (<c>AND NEXT_FIRE_TIME = @expectedNextFireTime</c>, or <c>IS NULL</c> for a row read
    /// with none). The trigger's own table is written only when the row took the update: a schedule row
    /// written under a row that moved would put the edit's repeat count over the fire's.
    /// </remarks>
    public virtual ValueTask<int> UpdateTriggerIfUnchanged(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        DateTimeOffset? expectedNextFireTimeUtc,
        CancellationToken cancellationToken = default)
    {
        return WriteTrigger(conn, trigger, state, jobDetail, new FireTimeGuard(expectedNextFireTimeUtc), cancellationToken);
    }

    /// <summary>
    /// The fire time a guarded trigger write holds the row to, <see langword="null" /> for a row read with
    /// none (#4067).
    /// </summary>
    private readonly record struct FireTimeGuard(DateTimeOffset? ExpectedNextFireTimeUtc);

    /// <summary>
    /// The trigger <c>UPDATE</c> and its own table's write, by key or — with <paramref name="guard" /> —
    /// only while the row holds the fire time it was read with.
    /// </summary>
    private async ValueTask<int> WriteTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        FireTimeGuard? guard,
        CancellationToken cancellationToken)
    {
        string? existingType = await SelectTriggerType(conn, trigger.Key, cancellationToken).ConfigureAwait(false);

        // No need to continue if the trigger type is not found - there's nothing to update.
        if (existingType is null)
        {
            return 0;
        }

        ITriggerPersistenceDelegate? tDel = FindTriggerPersistenceDelegate(trigger);
        string type = tDel?.GetHandledTriggerTypeDiscriminator() ?? AdoConstants.TriggerTypeBlob;

        string sql = BuildUpdateTriggerSql(trigger, ClearsPause(state), out bool updateJobData, out bool writePreferredNode);
        if (guard is { } held)
        {
            sql += held.ExpectedNextFireTimeUtc.HasValue
                ? StdAdoConstants.NextFireTimeUnchangedPredicate
                : StdAdoConstants.NextFireTimeStillNullPredicate;
        }

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        BindUpdateTrigger(cmd, trigger, state, type, updateJobData, writePreferredNode);
        if (guard?.ExpectedNextFireTimeUtc is { } expected)
        {
            // Last, as the predicate is the last thing the statement names.
            AddCommandParameter(cmd, SqlParameters.ExpectedNextFireTime, GetDbDateTimeValue(expected));
        }

        int updated = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (updated == 0 && guard is not null)
        {
            // The row moved, or went, between the editor's read and this write: nothing of the edit is
            // written, and the editor decides what to do with the row as it is now.
            return 0;
        }

        await WriteTriggerTypeTable(conn, trigger, state, jobDetail, existingType, type, tDel, cancellationToken).ConfigureAwait(false);

        return updated;
    }

    /// <summary>
    /// Picks the flavour of the trigger UPDATE this write needs, and reports the two decisions that
    /// picked it, because the parameter binding has to make exactly the same ones.
    /// </summary>
    /// <param name="trigger">The trigger being written.</param>
    /// <param name="clearPause">
    /// Whether the statement also clears the pause's record; see <see cref="ClearsPause" />.
    /// </param>
    /// <param name="updateJobData">
    /// Whether the job data map goes into the statement. Skipped when the map is not dirty, which saves
    /// serializing and shipping a blob that has not changed.
    /// </param>
    /// <param name="writePreferredNode">
    /// Whether the preferred node columns go into the statement. Only written when the pin was actually
    /// changed on this instance: a trigger on the fire path carries the value loaded at acquire time, and
    /// writing that back would clobber a concurrent re-pin (ClusterRecover's failover reset, an
    /// <c>UpdateTriggerDetails</c> re-pin).
    /// </param>
    private static string BuildUpdateTriggerSql(IOperableTrigger trigger, bool clearPause, out bool updateJobData, out bool writePreferredNode)
    {
        updateJobData = trigger.JobDataMap.Dirty;
        writePreferredNode = (trigger as TriggerBase)?.PreferredNodeDirty == true;

        return (updateJobData, writePreferredNode, clearPause) switch
        {
            (true, true, false) => StdAdoConstants.SqlUpdateTriggerWithPreferredNode,
            (true, false, false) => StdAdoConstants.SqlUpdateTrigger,
            (false, true, false) => StdAdoConstants.SqlUpdateTriggerSkipDataWithPreferredNode,
            (false, false, false) => StdAdoConstants.SqlUpdateTriggerSkipData,
            (true, true, true) => StdAdoConstants.SqlUpdateTriggerWithPreferredNodeClearingPause,
            (true, false, true) => StdAdoConstants.SqlUpdateTriggerClearingPause,
            (false, true, true) => StdAdoConstants.SqlUpdateTriggerSkipDataWithPreferredNodeClearingPause,
            (false, false, true) => StdAdoConstants.SqlUpdateTriggerSkipDataClearingPause,
        };
    }

    /// <summary>
    /// Binds the trigger UPDATE onto a command. Parameters are added in SQL token order, for providers
    /// with positional binding.
    /// </summary>
    private void BindUpdateTrigger(
        DbCommand cmd,
        IOperableTrigger trigger,
        StoredTriggerState state,
        string type,
        bool updateJobData,
        bool writePreferredNode)
    {
        foreach (SqlStatementParameter parameter in BuildUpdateTriggerParameters(trigger, state, type, updateJobData, writePreferredNode))
        {
            AddCommandParameter(cmd, parameter.Name, parameter.Value, parameter.DataType);
        }
    }

    /// <summary>
    /// Whether a trigger row written in <paramref name="state" /> forgets the record of the pause it may
    /// have had: in any state but paused, since only a paused row carries one. A row that stays paused —
    /// a replace inside a paused group, say — keeps the record it has.
    /// </summary>
    private static bool ClearsPause(StoredTriggerState state)
    {
        return state is not (StoredTriggerState.Paused or StoredTriggerState.PausedBlocked);
    }

    /// <summary>
    /// The trigger UPDATE as data, for the paths that send it inside a batch rather than on a command of
    /// its own. Same statement and same binding as <see cref="UpdateTrigger" /> — deliberately so, since
    /// two spellings of this statement would be two things to keep in step.
    /// </summary>
    /// <remarks>
    /// Without the pause clearing, which is the one difference: the only batch is a round's fire writes,
    /// whose rows were claimed from <c>WAITING</c> and so carry no record, and the round's batches are
    /// sized by the bytes they send, so three more assignments on every fire would be fewer fires a batch.
    /// </remarks>
    private SqlStatement BuildUpdateTriggerStatement(IOperableTrigger trigger, StoredTriggerState state, string type)
    {
        string sql = BuildUpdateTriggerSql(trigger, clearPause: false, out bool updateJobData, out bool writePreferredNode);
        return new SqlStatement(
            ReplaceTablePrefix(sql),
            BuildUpdateTriggerParameters(trigger, state, type, updateJobData, writePreferredNode));
    }

    private List<SqlStatementParameter> BuildUpdateTriggerParameters(
        IOperableTrigger trigger,
        StoredTriggerState state,
        string type,
        bool updateJobData,
        bool writePreferredNode)
    {
        List<SqlStatementParameter> parameters =
        [
            new(SqlParameters.SchedulerName, schedulerName),
            new(SqlParameters.TriggerJobName, trigger.JobKey.Name),
            new(SqlParameters.TriggerJobGroup, trigger.JobKey.Group),
            new(SqlParameters.TriggerDescription, trigger.Description),
            new(SqlParameters.TriggerNextFireTime, GetDbDateTimeValue(trigger.NextFireTimeUtc)),
            new(SqlParameters.TriggerPreviousFireTime, GetDbDateTimeValue(trigger.PreviousFireTimeUtc)),
            new(SqlParameters.TriggerState, StoredTriggerStates.ToStoredValue(state)),
            new(SqlParameters.TriggerType, type),
            new(SqlParameters.TriggerStartTime, GetDbDateTimeValue(trigger.StartTimeUtc)),
            new(SqlParameters.TriggerEndTime, GetDbDateTimeValue(trigger.EndTimeUtc)),
            new(SqlParameters.TriggerCalendarName, trigger.CalendarName),
            new(SqlParameters.TriggerMisfireInstruction, trigger.MisfireInstructionCode),
            new(SqlParameters.TriggerPriority, trigger.Priority)
        ];

        if (updateJobData)
        {
            parameters.Add(new SqlStatementParameter(SqlParameters.TriggerJobJobDataMap, SerializeJobData(trigger.JobDataMap), DbProvider.Metadata.BinaryParameterType));
        }

        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerExecutionGroup, (object?) trigger.ExecutionGroup ?? DBNull.Value));

        // Statement order: the retry clause sits between EXECUTION_GROUP and the optional pin in
        // every flavour of the UPDATE, so these two are added here whichever one was picked.
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerRetryPolicy, (object?) trigger.RetryPolicy?.ToStoredString() ?? DBNull.Value));
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerRetryAttempt, trigger.RetryAttempt));

        // And the continuation, between the retry clause and the optional pin in every flavour.
        Continuation continuation = trigger.Continuation;
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerContinuesName, (object?) continuation.Parent?.Name ?? DBNull.Value));
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerContinuesGroup, (object?) continuation.Parent?.Group ?? DBNull.Value));
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerContinuationCondition, (object?) continuation.StoredCondition ?? DBNull.Value));

        // And the overlap policy, after the continuation and before the optional pin in every flavour.
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerOverlapPolicy, OverlapPolicyColumn.ToDbValue(trigger)));

        // And the misfire threshold, after the overlap policy and before the optional pin in every flavour.
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerMisfireThreshold, MisfireThresholdValue(trigger)));

        // And whether it measures from completion, after the misfire threshold and before the optional pin
        // in every flavour.
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerFixedDelay, FixedDelayValue(trigger)));

        if (writePreferredNode)
        {
            PreferredNode preferredNode = trigger.PreferredNode;
            parameters.Add(new SqlStatementParameter(SqlParameters.TriggerPreferredNode, (object?) preferredNode.StoredNode ?? DBNull.Value));
            parameters.Add(new SqlStatementParameter(SqlParameters.TriggerPreferredNodeAuto, GetDbBooleanValue(preferredNode.StoredAutomatic)));
        }

        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerName, trigger.Key.Name));
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerGroup, trigger.Key.Group));

        return parameters;
    }

    /// <summary>
    /// Writes the trigger's schedule into whichever type table now holds it, moving it between tables
    /// when the trigger's type changed since it was stored.
    /// </summary>
    /// <param name="conn">The DB connection.</param>
    /// <param name="trigger">The trigger being written.</param>
    /// <param name="state">The state written on the trigger's own row.</param>
    /// <param name="jobDetail">The job the trigger fires.</param>
    /// <param name="existingType">The discriminator the trigger's row held before this write.</param>
    /// <param name="type">The discriminator it holds now.</param>
    /// <param name="tDel">The delegate handling <paramref name="type" />, or null for a blob trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask WriteTriggerTypeTable(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        string existingType,
        string type,
        ITriggerPersistenceDelegate? tDel,
        CancellationToken cancellationToken)
    {
        if (type == existingType)
        {
            if (tDel is null)
            {
                await UpdateBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await tDel.UpdateExtendedTriggerProperties(conn, trigger, state, jobDetail, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var existingDel = FindTriggerPersistenceDelegate(existingType);

        if (existingDel is null)
        {
            await DeleteBlobTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await existingDel.DeleteExtendedTriggerProperties(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
        }

        if (tDel is null)
        {
            await InsertBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await tDel.InsertExtendedTriggerProperties(conn, trigger, state, jobDetail, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateBlobTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateBlobTrigger));
        // update the blob
        byte[]? os = SerializeObject(trigger);

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.Blob, os, DbProvider.Metadata.BinaryParameterType);
        AddCommandParameter(cmd, SqlParameters.TriggerName, trigger.Key.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, trigger.Key.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState state,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerStateFromOtherStates(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        CancellationToken cancellationToken = default)
    {
        List<StoredTriggerState> states = DistinctStates(oldStates, nameof(oldStates));

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerStateFromStatesPrefix + AdoUtil.BuildTriggerStatePredicate(states.Count)));
        // Bound in the order the statement names them, as every other binder in this file is: a provider
        // that binds by name does not care, but one configured to bind by position would take
        // @newState and @schedulerName the other way round.
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddOldStateParameters(cmd, states);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual ValueTask<int> UpdateTriggerStatesFromOtherStates(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        CancellationToken cancellationToken = default)
    {
        return UpdateTriggerKeyStates(
            conn, triggerKeys, newState, oldStates, StdAdoConstants.SqlUpdateTriggerStatesFromOtherStatesPrefix, pause: null, cancellationToken);
    }

    /// <summary>
    /// The key-set state update behind <see cref="UpdateTriggerStatesFromOtherStates(ConnectionAndTransactionHolder, IReadOnlyCollection{TriggerKey}, StoredTriggerState, IReadOnlyCollection{StoredTriggerState}, CancellationToken)" />
    /// and <see cref="PauseTriggerStates" />: the set in chunks of at most
    /// <see cref="AdoUtil.MaxTriggerKeysPerPredicate" /> keys, with the pause's columns bound only when
    /// <paramref name="sqlPrefix" /> names them.
    /// </summary>
    private async ValueTask<int> UpdateTriggerKeyStates(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        string sqlPrefix,
        PauseInfo? pause,
        CancellationToken cancellationToken)
    {
        if (triggerKeys.Count == 0)
        {
            return 0;
        }

        List<StoredTriggerState> states = DistinctStates(oldStates, nameof(oldStates));
        // A repeated key cannot be updated twice, but it would enlarge the predicate for nothing.
        List<TriggerKey> keys = Deduplicate(triggerKeys);
        string statePredicate = AdoUtil.BuildTriggerStatePredicate(states.Count);
        int updated = 0;

        for (int offset = 0; offset < keys.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, keys.Count - offset);
            int paddedCount = AdoUtil.RoundUpTriggerKeyCount(length);

            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(
                sqlPrefix + statePredicate + " AND " + AdoUtil.BuildTriggerKeyPredicate(paddedCount)));
            // Parameters are added in SQL token order for providers with positional binding: the
            // pause's columns follow the new state in the SET clause.
            AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
            if (pause is not null)
            {
                AddPauseParameters(cmd, pause);
            }

            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddOldStateParameters(cmd, states);
            AddTriggerKeyParameters(cmd, keys, offset, length, paddedCount);

            updated += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return updated;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerGroupStateFromOtherStates(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        CancellationToken cancellationToken = default)
    {
        List<StoredTriggerState> states = DistinctStates(oldStates, nameof(oldStates));
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlUpdateTriggerGroupStateFromStatesEqualsPrefix, StdAdoConstants.SqlUpdateTriggerGroupStateFromStatesLikePrefix);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql + AdoUtil.BuildTriggerStatePredicate(states.Count)));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.GroupName, parameter);
        AddOldStateParameters(cmd, states);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerStateFromOtherState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerStateFromState));
        // Bound in the order the statement names them, as every other binder in this file is: a provider
        // that binds by name does not care, but one configured to bind by position would take
        // @newState and @schedulerName the other way round.
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.OldState, StoredTriggerStates.ToStoredValue(oldState));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Virtual like every other statement-issuing member on this class, and worth saying why on this
    /// one: it is the lock-free acquisition path's claim on a trigger, so it is the statement a dialect
    /// is most likely to need to reshape — an index hint, a different way of spelling the conditional
    /// update. It was the one <see cref="IDriverDelegate" /> member <see cref="StdAdoDelegate" />
    /// implemented non-virtually, which was an oversight rather than a decision; the value conversions
    /// that are deliberately not virtual say so on themselves.
    /// </remarks>
    public virtual async ValueTask<int> UpdateTriggerStateFromOtherStateWithNextFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        DateTimeOffset nextFireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerStateFromStateWithNextFireTime));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.OldState, StoredTriggerStates.ToStoredValue(oldState));
        AddCommandParameter(cmd, SqlParameters.NextFireTime, GetDbDateTimeValue(nextFireTime));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerGroupStateFromOtherState(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        CancellationToken cancellationToken = default)
    {
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlUpdateTriggerGroupStateFromStateEquals, StdAdoConstants.SqlUpdateTriggerGroupStateFromStateLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, parameter);
        AddCommandParameter(cmd, SqlParameters.OldState, StoredTriggerStates.ToStoredValue(oldState));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerStatesForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        StoredTriggerState state,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateJobTriggerStates));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
        AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);
        AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerStatesForJobFromOtherState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateJobTriggerStatesFromOtherState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);
        AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);
        AddCommandParameter(cmd, SqlParameters.OldState, StoredTriggerStates.ToStoredValue(oldState));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual ValueTask UpdateTriggerStatesForJobsFromOtherState(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<JobKey> jobKeys,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        CancellationToken cancellationToken = default)
    {
        if (jobKeys.Count == 0)
        {
            return default;
        }

        TriggerStateTransition[] transition = [new TriggerStateTransition(oldState, newState)];
        List<SqlStatement> statements = new(jobKeys.Count);
        foreach (JobKey jobKey in jobKeys)
        {
            AddJobTriggerStateTransitions(statements, jobKey, transition);
        }

        return ExecuteStatements(conn, statements, cancellationToken);
    }

    /// <inheritdoc />
    public virtual ValueTask UpdateTriggerStatesForJobFromOtherState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        IReadOnlyList<TriggerStateTransition> transitions,
        CancellationToken cancellationToken = default)
    {
        if (transitions.Count == 0)
        {
            return default;
        }

        List<SqlStatement> statements = new(transitions.Count);
        AddJobTriggerStateTransitions(statements, jobKey, transitions);
        return ExecuteStatements(conn, statements, cancellationToken);
    }

    private void AddJobTriggerStateTransitions(
        List<SqlStatement> into,
        JobKey jobKey,
        IReadOnlyList<TriggerStateTransition> transitions)
    {
        string sql = ReplaceTablePrefix(StdAdoConstants.SqlUpdateJobTriggerStatesFromOtherState);
        for (int i = 0; i < transitions.Count; i++)
        {
            TriggerStateTransition transition = transitions[i];
            into.Add(new SqlStatement(sql,
            [
                new SqlStatementParameter(SqlParameters.SchedulerName, schedulerName),
                new SqlStatementParameter(SqlParameters.State, StoredTriggerStates.ToStoredValue(transition.To)),
                new SqlStatementParameter(SqlParameters.JobName, jobKey.Name),
                new SqlStatementParameter(SqlParameters.JobGroup, jobKey.Group),
                new SqlStatementParameter(SqlParameters.OldState, StoredTriggerStates.ToStoredValue(transition.From))
            ]));
        }
    }

    /// <summary>
    /// The transitions a fire applies to the other triggers of a job that disallows concurrent
    /// execution: everything that could still be picked up is parked until the job is done with.
    /// </summary>
    private static readonly TriggerStateTransition[] blockJobTriggersTransitions =
    [
        new(StoredTriggerState.Waiting, StoredTriggerState.Blocked),
        new(StoredTriggerState.Acquired, StoredTriggerState.Blocked),
        new(StoredTriggerState.Paused, StoredTriggerState.PausedBlocked)
    ];

    /// <inheritdoc />
    public virtual async ValueTask ApplyTriggerFired(
        ConnectionAndTransactionHolder conn,
        TriggerFiredUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        List<SqlStatement> statements = [];
        TriggerTypeTableWrite? typeTableWrite = DescribeTriggerFired(update, statements);

        await ExecuteStatements(conn, statements, cancellationToken).ConfigureAwait(false);

        if (typeTableWrite is { } write)
        {
            await WriteTriggerTypeTable(conn, update.Trigger, update.NewState, update.JobDetail, update.StoredTriggerType, write.Type, write.PersistenceDelegate, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Adds the statements one fire makes to <paramref name="statements" />, in the order they have to run.
    /// </summary>
    /// <returns>
    /// The type-table write that could not be described as a statement, to be issued once the statements
    /// have run; <see langword="null" /> when the type table's write is among them.
    /// </returns>
    private TriggerTypeTableWrite? DescribeTriggerFired(TriggerFiredUpdate update, List<SqlStatement> statements)
    {
        IOperableTrigger trigger = update.Trigger;

        if (update.FiredOnAcquire)
        {
            // Acquired in this very transaction, with no reservation row written for it: the row goes in
            // as the update below would have left it, rather than being inserted and then updated.
            statements.Add(BuildInsertFiredTriggerStatement(trigger, StoredTriggerState.Executing, update.JobDetail, update.ScheduledFireTimeUtc, update.OccurrenceTimeUtc, update.RetryAttempt));
        }
        else
        {
            statements.Add(new SqlStatement(ReplaceTablePrefix(StdAdoConstants.SqlUpdateFiredTrigger),
            [
                new SqlStatementParameter(SqlParameters.SchedulerName, schedulerName),
                new SqlStatementParameter(SqlParameters.InstanceName, instanceId),
                new SqlStatementParameter(SqlParameters.FiredTime, GetDbDateTimeValue(timeProvider.GetUtcNow())),
                new SqlStatementParameter(SqlParameters.ScheduledTime, GetDbDateTimeValue(update.ScheduledFireTimeUtc)),
                new SqlStatementParameter(SqlParameters.EntryState, StoredTriggerStates.ToStoredValue(StoredTriggerState.Executing)),
                new SqlStatementParameter(SqlParameters.JobName, trigger.JobKey.Name),
                new SqlStatementParameter(SqlParameters.JobGroup, trigger.JobKey.Group),
                new SqlStatementParameter(SqlParameters.IsNonConcurrent, GetDbBooleanValue(update.JobDetail.ConcurrentExecutionDisallowed)),
                new SqlStatementParameter(SqlParameters.RequestsRecover, GetDbBooleanValue(update.JobDetail.RequestsRecovery)),
                new SqlStatementParameter(SqlParameters.ExecutionGroup, (object?) trigger.ExecutionGroup ?? DBNull.Value),
                new SqlStatementParameter(SqlParameters.OccurrenceTime, GetDbDateTimeValue(update.OccurrenceTimeUtc)),
                new SqlStatementParameter(SqlParameters.FiredRetryAttempt, update.RetryAttempt),
                new SqlStatementParameter(SqlParameters.EntryId, trigger.FireInstanceId)
            ]));
        }

        if (update.ClearMisfireOriginalFireTime)
        {
            statements.Add(new SqlStatement(ReplaceTablePrefix(StdAdoConstants.SqlUpdateMisfireOrigFireTime),
            [
                new SqlStatementParameter(SqlParameters.SchedulerName, schedulerName),
                new SqlStatementParameter(SqlParameters.TriggerName, trigger.Key.Name),
                new SqlStatementParameter(SqlParameters.TriggerGroup, trigger.Key.Group),
                new SqlStatementParameter(SqlParameters.MisfireOrigFireTime, null)
            ]));
        }

        if (update.BlockJobTriggers)
        {
            // Before the trigger's own row is written, exactly as when these were separate round trips:
            // the trigger is still ACQUIRED at this point, so it is one of the rows this moves to
            // BLOCKED, and its own UPDATE then writes the state the store decided on over the top.
            AddJobTriggerStateTransitions(statements, update.JobDetail.Key, blockJobTriggersTransitions);
        }

        ITriggerPersistenceDelegate? tDel = FindTriggerPersistenceDelegate(trigger);
        string type = tDel?.GetHandledTriggerTypeDiscriminator() ?? AdoConstants.TriggerTypeBlob;

        statements.Add(BuildUpdateTriggerStatement(trigger, update.NewState, type));

        // A trigger that still has the type it was stored with — which is every trigger the fire path
        // sees, since it was rebuilt from that very row — can have its schedule written in the same
        // round trip, provided its persistence delegate can describe the statement rather than issue it.
        bool typeUnchanged = type == update.StoredTriggerType;
        bool describedTypeTable = typeUnchanged
            && tDel is not null
            && tDel.TryDescribeUpdateExtendedTriggerProperties(trigger, update.NewState, update.JobDetail, statements);

        return describedTypeTable ? null : new TriggerTypeTableWrite(tDel, type);
    }

    /// <summary>
    /// A fire's write to its trigger's type table that has to be issued on its own, after the fire's
    /// statements: the persistence delegate cannot describe it, or the trigger changed type.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct TriggerTypeTableWrite(ITriggerPersistenceDelegate? PersistenceDelegate, string Type);

    /// <inheritdoc />
    public virtual async ValueTask<int> DeleteBlobTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlDeleteBlobTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Takes the trigger's row first, with a write that changes nothing (<c>SET TRIGGER_STATE = TRIGGER_STATE</c>),
    /// and then deletes the type table's row and the trigger's: the type row has to go first where the foreign
    /// key does not cascade, and every other write of a trigger's rows takes the trigger's row first. A
    /// deletion that took the type row first could wait for a completion that holds the trigger's row and
    /// wants the type row, while the completion waits for it (#4399).
    /// </remarks>
    public virtual async ValueTask<int> DeleteTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using (DbCommand lockRow = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlLockTriggerRow)))
        {
            AddCommandParameter(lockRow, SqlParameters.SchedulerName, schedulerName);
            AddCommandParameter(lockRow, SqlParameters.TriggerName, triggerKey.Name);
            AddCommandParameter(lockRow, SqlParameters.TriggerGroup, triggerKey.Group);
            await lockRow.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await DeleteTriggerExtension(conn, triggerKey, cancellationToken).ConfigureAwait(false);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlDeleteTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes whatever the registered persistence delegates hold for a trigger, beside its row in the
    /// triggers table.
    /// </summary>
    /// <remarks>
    /// Stops at the first delegate that deleted a row: a trigger belongs to one family, so no second
    /// delegate has anything of its own to remove.
    /// </remarks>
    /// <param name="conn">The unit of work.</param>
    /// <param name="triggerKey">The trigger being deleted.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    protected virtual async ValueTask DeleteTriggerExtension(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        foreach (ITriggerPersistenceDelegate tDel in triggerPersistenceDelegates)
        {
            if (await tDel.DeleteExtendedTriggerProperties(conn, triggerKey, cancellationToken).ConfigureAwait(false) > 0)
            {
                return; // as soon as one affects a row, we're done.
            }
        }

        await DeleteBlobTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Everything read from one row of the trigger select. That select left-joins the SIMPLE and CRON
    /// type tables, so for those two types <see cref="Props" /> comes back populated from the same row
    /// and no follow-up query is needed.
    /// </summary>
    private sealed class TriggerRow
    {
        public string JobName = null!;
        public string JobGroup = null!;
        public string? Description;
        public string TriggerType = null!;
        public string? CalendarName;
        public int MisfireInstruction;
        public int Priority;
        public JobDataMap? JobDataMap;
        public DateTimeOffset? NextFireTimeUtc;
        public DateTimeOffset? PreviousFireTimeUtc;
        public DateTimeOffset StartTimeUtc;
        public DateTimeOffset? EndTimeUtc;
        public DateTimeOffset? MisfireOriginalFireTime;
        public string? ExecutionGroup;
        public string? PreferredNode;
        public bool PreferredNodeAuto;
        public string? RetryPolicy;
        public int RetryAttempt;
        public string? ContinuesTriggerName;
        public string? ContinuesTriggerGroup;
        public int? ContinuationCondition;
        public int? OverlapPolicy;
        public TimeSpan? MisfireThreshold;
        public bool FixedDelay;

        /// <summary>Populated from the joined row for SIMPLE and CRON triggers, <c>null</c> otherwise.</summary>
        public TriggerPropertyBundle? Props;
    }

    /// <summary>
    /// Where each column of a trigger select sits, worked out once for a reader instead of once per
    /// column per row.
    /// </summary>
    /// <remarks>
    /// Reading a column by name asks the provider for its position first, and the trigger row has
    /// sixteen of them. Every statement <see cref="ReadTriggerRow" /> serves projects the same columns,
    /// so a reader's layout is fixed for as long as it is open.
    /// </remarks>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct TriggerRowOrdinals
    {
        /// <param name="rs">The reader whose layout to record.</param>
        /// <param name="includesKey">
        /// Whether the statement projects the trigger key as well. The batch statements append it — they
        /// have to, since the row is all the caller has to tell one trigger from another — while the
        /// single-trigger select already knows which key it asked for and leaves the columns out.
        /// </param>
        public TriggerRowOrdinals(DbDataReader rs, bool includesKey)
        {
            TriggerName = includesKey ? rs.GetOrdinal(AdoConstants.ColumnTriggerName) : -1;
            TriggerGroup = includesKey ? rs.GetOrdinal(AdoConstants.ColumnTriggerGroup) : -1;
            JobName = rs.GetOrdinal(AdoConstants.ColumnJobName);
            JobGroup = rs.GetOrdinal(AdoConstants.ColumnJobGroup);
            Description = rs.GetOrdinal(AdoConstants.ColumnDescription);
            TriggerType = rs.GetOrdinal(AdoConstants.ColumnTriggerType);
            CalendarName = rs.GetOrdinal(AdoConstants.ColumnCalendarName);
            MisfireInstruction = rs.GetOrdinal(AdoConstants.ColumnMisfireInstruction);
            Priority = rs.GetOrdinal(AdoConstants.ColumnPriority);
            NextFireTime = rs.GetOrdinal(AdoConstants.ColumnNextFireTime);
            PreviousFireTime = rs.GetOrdinal(AdoConstants.ColumnPreviousFireTime);
            StartTime = rs.GetOrdinal(AdoConstants.ColumnStartTime);
            EndTime = rs.GetOrdinal(AdoConstants.ColumnEndTime);
            MisfireOriginalFireTime = rs.GetOrdinal(AdoConstants.ColumnMisfireOriginalFireTime);
            ExecutionGroup = rs.GetOrdinal(AdoConstants.ColumnExecutionGroup);
            PreferredNode = rs.GetOrdinal(AdoConstants.ColumnPreferredNode);
            PreferredNodeAuto = rs.GetOrdinal(AdoConstants.ColumnPreferredNodeAuto);
            RetryPolicy = rs.GetOrdinal(AdoConstants.ColumnRetryPolicy);
            RetryAttempt = rs.GetOrdinal(AdoConstants.ColumnRetryAttempt);
            ContinuesTriggerName = rs.GetOrdinal(AdoConstants.ColumnContinuesTriggerName);
            ContinuesTriggerGroup = rs.GetOrdinal(AdoConstants.ColumnContinuesTriggerGroup);
            ContinuationCondition = rs.GetOrdinal(AdoConstants.ColumnContinuationCondition);
            OverlapPolicy = rs.GetOrdinal(AdoConstants.ColumnOverlapPolicy);
            MisfireThreshold = rs.GetOrdinal(AdoConstants.ColumnMisfireThreshold);
            FixedDelay = rs.GetOrdinal(AdoConstants.ColumnFixedDelay);
            RepeatCount = rs.GetOrdinal(AdoConstants.ColumnRepeatCount);
            CronExpression = rs.GetOrdinal(AdoConstants.ColumnCronExpression);
        }

        public int TriggerName { get; }
        public int TriggerGroup { get; }
        public int JobName { get; }
        public int JobGroup { get; }
        public int Description { get; }
        public int TriggerType { get; }
        public int CalendarName { get; }
        public int MisfireInstruction { get; }
        public int Priority { get; }
        public int NextFireTime { get; }
        public int PreviousFireTime { get; }
        public int StartTime { get; }
        public int EndTime { get; }
        public int MisfireOriginalFireTime { get; }
        public int ExecutionGroup { get; }
        public int PreferredNode { get; }
        public int PreferredNodeAuto { get; }
        public int RetryPolicy { get; }
        public int RetryAttempt { get; }
        public int ContinuesTriggerName { get; }
        public int ContinuesTriggerGroup { get; }
        public int ContinuationCondition { get; }
        public int OverlapPolicy { get; }
        public int MisfireThreshold { get; }
        public int FixedDelay { get; }

        /// <summary>A column of the joined SIMPLE row that is never null where the row is there.</summary>
        public int RepeatCount { get; }

        /// <summary>A column of the joined CRON row that is never null where the row is there.</summary>
        public int CronExpression { get; }

        public TriggerKey ReadKey(DbDataReader rs) => new(rs.GetString(TriggerName), rs.GetString(TriggerGroup));
    }

    /// <summary>
    /// Reads the current row of a trigger select. Shared by the single-trigger and batch read paths so
    /// the two cannot drift apart.
    /// </summary>
    private async ValueTask<TriggerRow> ReadTriggerRow(DbDataReader rs, TriggerRowOrdinals ordinals)
    {
        var row = new TriggerRow
        {
            JobName = rs.GetString(ordinals.JobName),
            JobGroup = rs.GetString(ordinals.JobGroup),
            Description = ReadNullableString(rs, ordinals.Description),
            TriggerType = rs.GetString(ordinals.TriggerType),
            CalendarName = ReadNullableString(rs, ordinals.CalendarName),
            // Not GetInt32: Oracle hands back a decimal for a NUMBER column.
            MisfireInstruction = Convert.ToInt32(rs.GetValue(ordinals.MisfireInstruction), CultureInfo.InvariantCulture),
            Priority = Convert.ToInt32(rs.GetValue(ordinals.Priority), CultureInfo.InvariantCulture)
        };

        row.JobDataMap = await ReadMapFromReader(rs, 11).ConfigureAwait(false);

        row.NextFireTimeUtc = GetDateTimeFromDbValue(rs.GetValue(ordinals.NextFireTime));
        row.PreviousFireTimeUtc = GetDateTimeFromDbValue(rs.GetValue(ordinals.PreviousFireTime));
        row.StartTimeUtc = GetDateTimeFromDbValue(rs.GetValue(ordinals.StartTime)) ?? DateTimeOffset.MinValue;
        row.EndTimeUtc = GetDateTimeFromDbValue(rs.GetValue(ordinals.EndTime));

        // The fast path: SIMPLE and CRON come back with their type row joined. A type row the join did not
        // find reads as nulls, and is left to the read of the row from its own table, which says whose row is
        // missing, as for every other type (#4603).
        if (row.TriggerType is AdoConstants.TriggerTypeCron or AdoConstants.TriggerTypeSimple && HasJoinedTypeRow(rs, ordinals, row.TriggerType))
        {
            row.Props = FindTriggerPersistenceDelegate(row.TriggerType)!.ReadTriggerPropertyBundle(rs);
        }

        row.MisfireOriginalFireTime = GetDateTimeFromDbValue(rs.GetValue(ordinals.MisfireOriginalFireTime));

        row.ExecutionGroup = ReadNullableString(rs, ordinals.ExecutionGroup);
        row.PreferredNode = ReadNullableString(rs, ordinals.PreferredNode);
        row.PreferredNodeAuto = !rs.IsDBNull(ordinals.PreferredNodeAuto) && GetBooleanFromDbValue(rs.GetValue(ordinals.PreferredNodeAuto));

        row.RetryPolicy = ReadNullableString(rs, ordinals.RetryPolicy);
        // Not GetInt32: Oracle hands back a decimal for a NUMBER column, and the column is nullable
        // on every dialect - a row migrated from 3.x has never been written by anything that fills it.
        row.RetryAttempt = rs.IsDBNull(ordinals.RetryAttempt) ? 0 : Convert.ToInt32(rs.GetValue(ordinals.RetryAttempt), CultureInfo.InvariantCulture);

        row.ContinuesTriggerName = ReadNullableString(rs, ordinals.ContinuesTriggerName);
        row.ContinuesTriggerGroup = ReadNullableString(rs, ordinals.ContinuesTriggerGroup);
        // Not GetInt32, for the reason the retry attempt is not: Oracle answers a NUMBER column with
        // a decimal, and every row written before 4.2 has this column null.
        row.ContinuationCondition = rs.IsDBNull(ordinals.ContinuationCondition)
            ? null
            : Convert.ToInt32(rs.GetValue(ordinals.ContinuationCondition), CultureInfo.InvariantCulture);
        row.OverlapPolicy = OverlapPolicyColumn.Read(rs, ordinals.OverlapPolicy);

        // Whole milliseconds, NULL on every row a node older than 4.6 wrote, which is the store's (#4070).
        row.MisfireThreshold = GetTimeSpanFromDbValue(rs.GetValue(ordinals.MisfireThreshold));

        // NULL on every row a node older than 4.7 wrote, and on every trigger that runs at a fixed rate (#4140).
        row.FixedDelay = ReadFixedDelay(rs, ordinals.FixedDelay);

        return row;
    }

    /// <summary>
    /// What the <c>MISFIRE_THRESHOLD</c> column holds for <paramref name="trigger" />: its own threshold in
    /// whole milliseconds, or <c>NULL</c> for the store's (#4070).
    /// </summary>
    private object MisfireThresholdValue(ITrigger trigger) => GetDbTimeSpanValue(trigger.MisfireThreshold) ?? DBNull.Value;

    /// <summary>
    /// What the <c>FIXED_DELAY</c> column holds for <paramref name="trigger" />: true for a
    /// simple trigger that measures its interval from completion, and <c>NULL</c> for every other trigger,
    /// which is what a row a node older than 4.7 writes holds (#4140).
    /// </summary>
    private object FixedDelayValue(ITrigger trigger) => FixedDelaySchedule.Applies(trigger) ? GetDbBooleanValue(true) : DBNull.Value;

    /// <summary>
    /// Whether the <c>FIXED_DELAY</c> column at <paramref name="ordinal" /> says the trigger
    /// measures from completion: <c>NULL</c> says it does not (#4140).
    /// </summary>
    private bool ReadFixedDelay(DbDataReader rs, int ordinal) => !rs.IsDBNull(ordinal) && GetBooleanFromDbValue(rs.GetValue(ordinal));

    private static string? ReadNullableString(DbDataReader rs, int ordinal)
        => rs.IsDBNull(ordinal) ? null : rs.GetString(ordinal);

    /// <summary>
    /// Whether the fast-path statement found the SIMPLE or CRON row of the trigger it read: a column that type's
    /// table never leaves null reads null where the join found no row.
    /// </summary>
    private static bool HasJoinedTypeRow(DbDataReader rs, TriggerRowOrdinals ordinals, string triggerType)
        => !rs.IsDBNull(triggerType == AdoConstants.TriggerTypeSimple ? ordinals.RepeatCount : ordinals.CronExpression);

    /// <summary>
    /// The failure of a read that found a trigger's row but not its row in its type table, and found the trigger
    /// still stored: a store left inconsistent, by a damaged file or a hand edit, which no read can turn back into
    /// a trigger (#4603).
    /// </summary>
    /// <remarks>
    /// Not a <see cref="System.Data.Common.DbException" />, so a read on the scheduler's own path stores the trigger
    /// <c>ERROR</c>, as it does any row it cannot read. Deleting the trigger, or its job, deletes by key and reads
    /// neither row.
    /// </remarks>
    /// <param name="triggerKey">The trigger.</param>
    /// <param name="storedType">The discriminator its row holds.</param>
    /// <param name="innerException">The type's own failure to find the row, where it had one.</param>
    private InvalidOperationException TypeRowMissing(TriggerKey triggerKey, string storedType, Exception? innerException = null)
    {
        // A blob row that is there but whose data deserializes to no trigger reads as no row at all, in the single
        // read and in the batch alike, so the message says either.
        string state = storedType == AdoConstants.TriggerTypeBlob ? "is missing or holds no trigger" : "is missing";

        return new InvalidOperationException(
            $"Trigger '{triggerKey}' is stored as {storedType}, but its row in {TypeTableOf(storedType)} {state}, so it cannot be read. "
            + "Unschedule the trigger, or restore the row.",
            innerException);
    }

    /// <summary>The table the type-specific row of a trigger stored as <paramref name="storedType" /> is in.</summary>
    private string TypeTableOf(string storedType) => storedType switch
    {
        AdoConstants.TriggerTypeSimple => tablePrefix + AdoConstants.TableSimpleTriggers,
        AdoConstants.TriggerTypeCron => tablePrefix + AdoConstants.TableCronTriggers,
        AdoConstants.TriggerTypeBlob => tablePrefix + AdoConstants.TableBlobTriggers,
        _ => FindTriggerPersistenceDelegate(storedType) switch
        {
            SimplePropertiesTriggerPersistenceDelegateBase => tablePrefix + AdoConstants.TableSimplePropertiesTriggers,
            { } own => $"the table {own.GetType().Name} reads",
            null => "its type table",
        },
    };

    /// <summary>
    /// Applies the fire-time state carried on the TRIGGERS row. Applies to blob-deserialized triggers
    /// just as much as to built ones.
    /// </summary>
    private static void ApplyTriggerFireState(IOperableTrigger trigger, TriggerRow row)
    {
        trigger.MisfireInstructionCode = row.MisfireInstruction;
        trigger.NextFireTimeUtc = row.NextFireTimeUtc;
        trigger.PreviousFireTimeUtc = row.PreviousFireTimeUtc;

        if (trigger is TriggerBase at)
        {
            // The zone the trigger was stored with, as the instruction above is, even off a row whose
            // zone column is empty: a stored trigger keeps its zone wherever it is scheduled next.
            at.TimeZoneStated = true;

            if (row.MisfireOriginalFireTime.HasValue)
            {
                at.MisfiredFromFireTimeUtc = row.MisfireOriginalFireTime;
            }
        }
    }

    /// <summary>
    /// Applies the routing and retry state carried on the TRIGGERS row. Applied last, so that it
    /// cannot be overwritten by a persistence delegate's state properties.
    /// </summary>
    private static void ApplyTriggerRoutingState(IOperableTrigger trigger, TriggerRow row)
    {
        trigger.ExecutionGroup = row.ExecutionGroup;

        // A policy string the current code cannot read is treated as no policy rather than failing
        // the whole read: the row is still a schedule, and refusing to materialize the trigger would
        // take a job out of service over a column nothing else depends on.
        trigger.RetryPolicy = RetryPolicy.TryParse(row.RetryPolicy, out RetryPolicy? retryPolicy) ? retryPolicy : null;
        trigger.RetryAttempt = row.RetryAttempt;

        // Populating from the trigger's own row — not a change, so it must not mark the pin
        // dirty (that would make the next store write it back and clobber concurrent re-pins).
        if (trigger is TriggerBase triggerBase)
        {
            triggerBase.SetPreferredNode(PreferredNode.FromStored(row.PreferredNode, row.PreferredNodeAuto), markDirty: false);
            triggerBase.Continuation = Continuation.FromStored(row.ContinuesTriggerName, row.ContinuesTriggerGroup, row.ContinuationCondition);
            OverlapPolicyColumn.Apply(triggerBase, row.OverlapPolicy);
            triggerBase.MisfireThreshold = row.MisfireThreshold;
        }

        if (trigger is SimpleTriggerImpl simple)
        {
            simple.MeasureIntervalFromCompletion = row.FixedDelay;
        }
    }

    /// <summary>
    /// Applies the TRIGGERS row state onto a trigger deserialized from BLOB_TRIGGERS. The schedule
    /// itself came out of the blob, so there are no extended properties to apply in between.
    /// </summary>
    private void ApplyBlobTriggerRowState(IOperableTrigger trigger, TriggerRow row)
    {
        ApplyStoreClock(trigger);
        ApplyTriggerFireState(trigger, row);
        ApplyTriggerRoutingState(trigger, row);
    }

    /// <summary>
    /// Hands a materialized trigger the clock this store runs on, so that the misfire arithmetic the
    /// store is about to ask it for is done against the same reading of "now" the store decided it
    /// had misfired by.
    /// </summary>
    /// <remarks>
    /// A trigger out of a blob carries no clock at all — the field does not serialize — and one out of
    /// a schedule builder only carries whatever built it, which is this store only because
    /// <see cref="BuildTrigger" /> creates the builder with the store's clock.
    /// </remarks>
    private void ApplyStoreClock(IOperableTrigger trigger)
    {
        if (trigger is TriggerBase triggerBase)
        {
            triggerBase.TimeProvider = timeProvider;
        }
    }

    /// <summary>
    /// Builds a non-blob trigger from its TRIGGERS row and its type-specific extended properties.
    /// </summary>
    private IOperableTrigger BuildTrigger(TriggerKey triggerKey, TriggerRow row, TriggerPropertyBundle triggerProps)
    {
        // The store's clock, not the machine's: TriggerBuilder gives it to the trigger it builds, so
        // everything the trigger reads as "now" from here on is the scheduler's reading.
        var tb = TriggerBuilder.Create(timeProvider)
            .WithDescription(row.Description)
            .WithPriority(row.Priority)
            .StartAt(row.StartTimeUtc)
            .EndAt(row.EndTimeUtc)
            .WithIdentity(triggerKey)
            .WithCalendarName(row.CalendarName)
            .WithSchedule(triggerProps.ScheduleBuilder)
            .ForJob(new JobKey(row.JobName, row.JobGroup));

        if (row.JobDataMap is not null)
        {
            bool clearDirtyFlag = !row.JobDataMap.ContainsKey(SchedulerConstants.ForceJobDataMapDirty);
            tb.UsingJobData(new JobDataMap(row.JobDataMap));
            if (clearDirtyFlag)
            {
                tb.ClearDirty();
            }
        }

        var trigger = (IOperableTrigger) tb.Build();

        ApplyTriggerFireState(trigger, row);
        // The applier is null when the delegate carries no state beyond the schedule (Cron does not).
        triggerProps.ApplyState?.Invoke(trigger);
        ApplyTriggerRoutingState(trigger, row);

        return trigger;
    }

    /// <inheritdoc />
    public virtual async ValueTask<IOperableTrigger?> SelectTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        (IOperableTrigger? trigger, string? _) = await SelectTriggerWithStoredType(conn, triggerKey, cancellationToken).ConfigureAwait(false);
        return trigger;
    }

    /// <summary>
    /// <see cref="SelectTrigger" />, keeping the discriminator the row was stored under beside the trigger
    /// it built, for a round that writes the trigger's rows later and compares its type with it (#4066).
    /// </summary>
    /// <returns>The trigger and its stored discriminator, or two nulls when there is no such trigger.</returns>
    private async ValueTask<(IOperableTrigger? Trigger, string? StoredType)> SelectTriggerWithStoredType(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        TriggerRow row;

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTrigger)))
        {
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
            AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

            using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (null, null);
            }

            row = await ReadTriggerRow(rs, new TriggerRowOrdinals(rs, includesKey: false)).ConfigureAwait(false);
        }

        if (row.TriggerType == AdoConstants.TriggerTypeBlob)
        {
            IOperableTrigger? blobTrigger = null;

            using (var cmd2 = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectBlobTrigger)))
            {
                AddCommandParameter(cmd2, "schedulerName", schedulerName);
                AddCommandParameter(cmd2, "triggerName", triggerKey.Name);
                AddCommandParameter(cmd2, "triggerGroup", triggerKey.Group);
                using var rs2 = await cmd2.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
                if (await rs2.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    blobTrigger = await GetObjectFromBlob<IOperableTrigger>(rs2, 0, cancellationToken).ConfigureAwait(false);
                }
            }

            if (blobTrigger is null)
            {
                if (await IsTriggerStillPresent(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                {
                    throw TypeRowMissing(triggerKey, row.TriggerType);
                }

                // Deleted between the two reads, as below
                return (null, null);
            }

            ApplyBlobTriggerRowState(blobTrigger, row);
            return (blobTrigger, row.TriggerType);
        }

        TriggerPropertyBundle? triggerProps = row.Props;
        if (triggerProps is null)
        {
            // fast path didn't succeed
            var tDel = FindTriggerPersistenceDelegate(row.TriggerType);

            if (tDel is null)
            {
                Throw.JobPersistenceException("No TriggerPersistenceDelegate for trigger discriminator type: " + row.TriggerType);
            }

            try
            {
                triggerProps = await tDel.LoadExtendedTriggerProperties(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException e)
            {
                if (await IsTriggerStillPresent(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                {
                    throw TypeRowMissing(triggerKey, row.TriggerType, e);
                }

                // QTZ-386 Trigger has been deleted
                return (null, null);
            }
        }

        return (BuildTrigger(triggerKey, row, triggerProps), row.TriggerType);
    }

    private async ValueTask<bool> IsTriggerStillPresent(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await rs.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<JobDataMap> SelectTriggerJobDataMap(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerData));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var map = await ReadMapFromReader(rs, 0).ConfigureAwait(false);
            if (map is not null)
            {
                return map;
            }
        }

        return new JobDataMap();
    }

    /// <summary>
    /// The retry policy a trigger's row stores, which a recovery trigger standing in for one of its
    /// firings carries.
    /// </summary>
    /// <remarks>
    /// Internal rather than a member of <see cref="IDriverDelegate" />: under a delegate of another lineage
    /// a replay has no policy of its own and answers to the job type's or the scheduler's, as before 4.10.
    /// A row that is gone, or a policy this version cannot read, answers <see langword="null" />, as the
    /// trigger's own read does.
    /// </remarks>
    /// <param name="conn">The unit of work.</param>
    /// <param name="triggerKey">The trigger that fired.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal async ValueTask<RetryPolicy?> SelectTriggerRetryPolicy(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerRetryPolicy));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        object? stored = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return RetryPolicy.TryParse(stored as string, out RetryPolicy? retryPolicy) ? retryPolicy : null;
    }

    /// <inheritdoc />
    public virtual async ValueTask<StoredTriggerState> SelectTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerState));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        var state = (string?) await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        // No row means no trigger, which is what FromStoredValue reads a null as.
        return StoredTriggerStates.FromStoredValue(state);
    }

    /// <inheritdoc />
    public virtual async ValueTask<TriggerExecutionState> SelectTriggerStateWithExecuting(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerStateWithExecuting));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return TriggerExecutionState.NotFound;
        }

        // Providers disagree on the CLR type of a CASE expression, so go through Convert.
        return new TriggerExecutionState(
            StoredTriggerStates.FromStoredValue(rs.GetString(0)),
            Convert.ToInt32(rs.GetValue(1), CultureInfo.InvariantCulture) != 0);
    }

    /// <inheritdoc />
    public virtual async ValueTask<StoredTriggerHeader?> SelectTriggerHeader(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerHeader));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        StoredTriggerState state = StoredTriggerStates.FromStoredValue(rs.GetString(AdoConstants.ColumnTriggerState));
        object nextFireTime = rs[AdoConstants.ColumnNextFireTime];
        string jobName = rs.GetString(AdoConstants.ColumnJobName)!;
        string jobGroup = rs.GetString(AdoConstants.ColumnJobGroup)!;
        string triggerType = rs.GetString(AdoConstants.ColumnTriggerType)!;

        return new StoredTriggerHeader(
            triggerKey,
            new JobKey(jobName, jobGroup),
            state,
            GetDateTimeFromDbValue(nextFireTime),
            triggerType);
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<StoredTriggerHeader>> SelectStoredTriggerHeaders(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        if (triggerKeys.Count == 0)
        {
            return [];
        }

        // A repeated key would come back as a repeated row, and the predicate is a disjunction that
        // cannot tell the difference, so fold duplicates away before building it.
        List<TriggerKey> requested = Deduplicate(triggerKeys);
        List<StoredTriggerHeader> headers = new(requested.Count);

        for (int offset = 0; offset < requested.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, requested.Count - offset);

            using DbCommand cmd = PrepareTriggerKeySetCommand(conn, StdAdoConstants.SqlSelectTriggerHeadersByKeysPrefix, requested, offset, length);
            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                headers.Add(new StoredTriggerHeader(
                    new TriggerKey(rs.GetString(AdoConstants.ColumnTriggerName)!, rs.GetString(AdoConstants.ColumnTriggerGroup)!),
                    new JobKey(rs.GetString(AdoConstants.ColumnJobName)!, rs.GetString(AdoConstants.ColumnJobGroup)!),
                    StoredTriggerStates.FromStoredValue(rs.GetString(AdoConstants.ColumnTriggerState)),
                    GetDateTimeFromDbValue(rs[AdoConstants.ColumnNextFireTime]),
                    rs.GetString(AdoConstants.ColumnTriggerType)!));
            }
        }

        return headers;
    }

    private async ValueTask<string?> SelectTriggerType(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerType));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return rs.GetString(AdoConstants.ColumnTriggerType)!;
        }
        return null;
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<string>> SelectTriggerGroupNames(ConnectionAndTransactionHolder conn, GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlSelectTriggerGroupsEquals, StdAdoConstants.SqlSelectTriggerGroupsLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, parameter);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<string> list = [];
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(rs.GetString(0));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<TriggerKey>> SelectTriggerKeysInGroup(ConnectionAndTransactionHolder conn, GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlSelectTriggersInGroup, StdAdoConstants.SqlSelectTriggersInGroupLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, parameter);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> keys = [];
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            keys.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
        }

        return keys;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> InsertPausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlInsertPausedTriggerGroup));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, groupName);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return rows;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> DeletePausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlDeletePausedTriggerGroupEquals, StdAdoConstants.SqlDeletePausedTriggerGroupLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, parameter);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return rows;
    }

    /// <inheritdoc />
    public virtual async ValueTask<bool> IsTriggerGroupPaused(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectPausedTriggerGroup));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, groupName);

        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc />
    public virtual ValueTask<int> PauseTriggerStates(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        PauseInfo pause,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pause);

        return UpdateTriggerKeyStates(
            conn, triggerKeys, newState, oldStates, StdAdoConstants.SqlPauseTriggerStatesPrefix, pause, cancellationToken);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> PauseTriggerGroupStates(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        StoredTriggerState newState,
        IReadOnlyCollection<StoredTriggerState> oldStates,
        PauseInfo pause,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pause);

        List<StoredTriggerState> states = DistinctStates(oldStates, nameof(oldStates));
        (string sql, string parameter) = MatchGroup(matcher, StdAdoConstants.SqlPauseTriggerGroupStatesEqualsPrefix, StdAdoConstants.SqlPauseTriggerGroupStatesLikePrefix);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql + AdoUtil.BuildTriggerStatePredicate(states.Count)));
        // In SQL token order, for providers with positional binding.
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddPauseParameters(cmd, pause);
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.GroupName, parameter);
        AddOldStateParameters(cmd, states);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask ClearTriggerPauses(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        if (triggerKeys.Count == 0)
        {
            return;
        }

        List<TriggerKey> keys = Deduplicate(triggerKeys);

        for (int offset = 0; offset < keys.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, keys.Count - offset);
            int paddedCount = AdoUtil.RoundUpTriggerKeyCount(length);

            using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(
                StdAdoConstants.SqlClearTriggerPausesPrefix + AdoUtil.BuildTriggerKeyPredicate(paddedCount)));
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddTriggerKeyParameters(cmd, keys, offset, length, paddedCount);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> InsertTriggerGroupPause(
        ConnectionAndTransactionHolder conn,
        string groupName,
        PauseInfo pause,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pause);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlInsertPausedTriggerGroupWithPause));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, groupName);
        AddPauseParameters(cmd, pause);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<PauseInfo?> SelectTriggerPause(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerPause));
        // In SQL token order, for providers with positional binding: the marker's join comes first.
        AddCommandParameter(cmd, SqlParameters.AllGroupsPaused, AdoConstants.AllGroupsPaused);
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false) || !IsPausedState(rs.GetString(0)))
        {
            return null;
        }

        // The trigger's own record, then its trigger group's — or, for a group row the pause-all
        // marker wrote with no record of its own, the marker's — then its job group's. The group
        // records are what a trigger stored into a group that was already paused has instead of one.
        bool triggerGroupPaused = !await rs.IsDBNullAsync(10, cancellationToken).ConfigureAwait(false);
        return ReadPause(rs, 1)
               ?? ReadPause(rs, 4)
               ?? (triggerGroupPaused ? ReadPause(rs, 11) : null)
               ?? ReadPause(rs, 7);
    }

    /// <inheritdoc />
    public virtual async ValueTask<PauseInfo?> SelectTriggerGroupPause(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerGroupPause));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, groupName);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await rs.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPause(rs, 0) : null;
    }

    /// <summary>
    /// Binds what a pause records, in the order <c>PauseSetClause</c> and the group inserts name it.
    /// </summary>
    private void AddPauseParameters(DbCommand cmd, PauseInfo pause)
    {
        AddCommandParameter(cmd, SqlParameters.PauseReason, CutToColumn(pause.Reason, AdoConstants.ColumnPauseReason, PauseDetails.MaxReasonLength));
        AddCommandParameter(cmd, SqlParameters.PausedBy, CutToColumn(pause.RequestedBy, AdoConstants.ColumnPausedBy, PauseDetails.MaxRequestedByLength));
        AddCommandParameter(cmd, SqlParameters.PausedAt, GetDbDateTimeValue(pause.PausedAtUtc));
    }

    /// <summary>
    /// Builds the acquisition statement for one shape. A dialect that overrides this and stops
    /// splicing in <see cref="TriggerAcquisitionSqlShape.ExcludedJobTypeBucket" /> terms must also
    /// override <see cref="FiltersAcquisitionJobTypeExclusions" /> to <see langword="false" />, so
    /// that the store's backstop takes over; one that drops the
    /// <see cref="TriggerAcquisitionSqlShape.ExecutionGroups" /> clause must do the same with
    /// <see cref="FiltersAcquisitionExecutionGroups" />.
    /// </summary>
    protected virtual string GetSelectNextTriggerToAcquireSql(TriggerAcquisitionSqlShape shape)
    {
        return StdAdoConstants.BuildSqlSelectNextTriggerToAcquire(shape.ExcludedJobTypeBucket, shape.ExecutionGroups, RowLimitFor(shape.MaxCount));
    }

    /// <inheritdoc />
    /// <remarks>
    /// True, because <see cref="GetSelectNextTriggerToAcquireSql" /> puts the exclusions into the
    /// statement as a <c>NOT IN</c> clause and every dialect Quartz ships builds its statement from
    /// that one — the dialects only splice in a row limit and, for MySQL, an index hint. A subclass
    /// that replaces the statement with one carrying no such clause overrides this back to
    /// <see langword="false" />.
    /// </remarks>
    public virtual bool FiltersAcquisitionJobTypeExclusions => true;

    /// <inheritdoc />
    /// <remarks>
    /// True, for the reason <see cref="FiltersAcquisitionJobTypeExclusions" /> is: the routing clause
    /// is in the one statement every shipped dialect builds from, on <c>EXECUTION_GROUP</c>.
    /// </remarks>
    public virtual bool FiltersAcquisitionExecutionGroups => true;

    /// <summary>
    /// Binds the preferred node (node affinity) parameters of the acquisition SQL. Parameters are
    /// added in SQL token order for providers with positional binding.
    /// </summary>
    /// <param name="cmd">The acquisition command.</param>
    /// <param name="liveNodeCutoff">
    /// Instant before which a node's last check-in is considered stale, releasing its pinned
    /// triggers to other nodes. Bound through <see cref="StdAdoDelegate.GetDbDateTimeValue" />, so
    /// the raw ticks the liveness SQL compares stay inside this binder.
    /// </param>
    protected void AddPreferredNodeParameters(DbCommand cmd, DateTimeOffset liveNodeCutoff)
    {
        AddCommandParameter(cmd, SqlParameters.InstanceId, instanceId);
        AddCommandParameter(cmd, SqlParameters.AutoPinSentinel, StdAdoConstants.AutoPinSentinel);
        AddCommandParameter(cmd, SqlParameters.LiveNodeCutoff, GetDbDateTimeValue(liveNodeCutoff));
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerPreferredNodeConditional(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        PreferredNodeTransition transition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transition);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerPreferredNodeConditional));
        // Parameters are added in SQL token order for providers with positional binding.
        // The expected pin is compared with '=', so a transition expecting PreferredNode.None matches
        // no row: SQL equality against NULL is never true. The claim paths never expect one.
        AddCommandParameter(cmd, SqlParameters.TriggerPreferredNode, transition.New.StoredNode);
        AddCommandParameter(cmd, SqlParameters.TriggerPreferredNodeAuto, GetDbBooleanValue(transition.New.StoredAutomatic));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.ExpectedPreferredNode, transition.Expected.StoredNode);
        AddCommandParameter(cmd, SqlParameters.ExpectedPreferredNodeAuto, GetDbBooleanValue(transition.Expected.StoredAutomatic));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> RepinTriggersFromDeadNode(
        ConnectionAndTransactionHolder conn,
        string oldPreferredNode,
        string newPreferredNode,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlRepinTriggersFromDeadNode));
        // Parameters are added in SQL token order for providers with positional binding.
        // Only auto-claimed pins are released; the reset value ("*") is not itself auto-claimed.
        AddCommandParameter(cmd, SqlParameters.NewPreferredNode, newPreferredNode);
        AddCommandParameter(cmd, SqlParameters.NewPreferredNodeAuto, GetDbBooleanValue(false));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.OldPreferredNode, oldPreferredNode);
        AddCommandParameter(cmd, SqlParameters.OldPreferredNodeAuto, GetDbBooleanValue(true));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Binds what <c>StdAdoConstants.MisfiredPredicate</c> compares against, in the order it names them:
    /// the scan's upper bound, <paramref name="misfireTime" /> for a row with no threshold of its own, and
    /// the instant a row's own <c>MISFIRE_THRESHOLD</c> counts back from (#4070).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The instant is this delegate's now, from the store's own clock: the caller's
    /// <paramref name="misfireTime" /> is now less the store's threshold, and a trigger with a threshold of
    /// its own is late once its fire time is at or before now less that.
    /// </para>
    /// <para>
    /// The bound is the later of now and <paramref name="misfireTime" />, so that a caller asking about a
    /// misfire time ahead of the clock is answered for every row it always was.
    /// </para>
    /// </remarks>
    private void AddMisfireParameters(DbCommand cmd, DateTimeOffset misfireTime)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        AddCommandParameter(cmd, SqlParameters.MisfireScanBound, GetDbDateTimeValue(misfireTime > now ? misfireTime : now));
        AddCommandParameter(cmd, SqlParameters.NextFireTime, GetDbDateTimeValue(misfireTime));
        AddCommandParameter(cmd, SqlParameters.MisfireCountedFrom, GetDbDateTimeValue(now));
    }

    /// <summary>
    /// The statement counting the triggers in the given states that have misfired.
    /// </summary>
    protected virtual string GetCountMisfiredTriggersInStateSql()
    {
        return StdAdoConstants.BuildSqlCountMisfiredTriggersInStates(routedShape);
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<TriggerAcquireResult>> SelectTriggersToAcquire(
        ConnectionAndTransactionHolder conn,
        TriggerAcquisitionCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        // we want at least one trigger back
        int maxCount = criteria.MaxCount < 1 ? 1 : criteria.MaxCount;
        List<string>? excludedJobTypeNames = criteria.ExcludedJobTypeNames is { Count: > 0 } names
            ? [.. names]
            : null;
        int excludedJobTypeBucket = StdAdoConstants.RoundUpExcludedJobTypeCount(excludedJobTypeNames?.Count ?? 0);

        // The routing clause is exact rather than bucketed: it is fixed for the node's lifetime, so
        // there is one shape per node however many groups it names.
        ExecutionGroupClauseShape executionGroups = ExecutionGroupClauseShape.Of(criteria.ServedExecutionGroups, criteria.RefusedExecutionGroups);

        string sql = acquisitionSqlByShape.GetOrAdd(
            new TriggerAcquisitionSqlShape(maxCount, excludedJobTypeBucket) { ExecutionGroups = executionGroups },
            static (shape, self) => self.ReplaceTablePrefix(self.GetSelectNextTriggerToAcquireSql(shape)),
            this);

        List<TriggerAcquireResult> nextTriggers;
        using (DbCommand cmd = PrepareCommand(conn, sql))
        {
            BindTriggersToAcquireParameters(cmd, criteria, excludedJobTypeNames, excludedJobTypeBucket, executionGroups);
            nextTriggers = await ReadTriggersToAcquire(cmd, maxCount, cancellationToken).ConfigureAwait(false);
        }

        // Work on a copy: the slots are decremented as rows are taken, and the caller may reuse the
        // criteria across retries. Cluster-scoped limits arrive already lowered by what the cluster
        // holds in flight; node-scoped ones were lowered by the scheduler thread before the request.
        if (criteria.ExecutionLimits is { } limits)
        {
            await TakeExecutionSlots(conn, nextTriggers, limits.CreateSlots(criteria.ClusterInFlight), limits.UsesTriggerGroupWhenUnset, cancellationToken).ConfigureAwait(false);
        }

        return nextTriggers;
    }

    /// <summary>
    /// Binds the acquisition statement's parameters, in the order the statement names them.
    /// </summary>
    private void BindTriggersToAcquireParameters(
        DbCommand cmd,
        TriggerAcquisitionCriteria criteria,
        List<string>? excludedJobTypeNames,
        int excludedJobTypeBucket,
        ExecutionGroupClauseShape executionGroups)
    {
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(StoredTriggerState.Waiting));
        AddCommandParameter(cmd, SqlParameters.NoLaterThan, GetDbDateTimeValue(criteria.NoLaterThan));
        AddCommandParameter(cmd, SqlParameters.NoEarlierThan, GetDbDateTimeValue(criteria.NoEarlierThan));
        AddCommandParameter(cmd, SqlParameters.MisfireCountedFrom, GetDbDateTimeValue(timeProvider.GetUtcNow()));
        AddPreferredNodeParameters(cmd, criteria.LiveNodeCutoff);

        if (excludedJobTypeNames is not null)
        {
            for (int i = 0; i < excludedJobTypeBucket; i++)
            {
                // Pad to the bucket size by repeating the last name. A duplicate NOT IN term cannot
                // change which rows match.
                string jobTypeName = excludedJobTypeNames[Math.Min(i, excludedJobTypeNames.Count - 1)];
                AddCommandParameter(cmd, StdAdoConstants.ExcludedJobTypeParameter(i), jobTypeName);
            }
        }

        // After the exclusions, which is where the template splices the clause.
        AddExecutionGroupParameters(cmd, executionGroups, criteria.ServedExecutionGroups ?? criteria.RefusedExecutionGroups);
    }

    /// <summary>
    /// Reads the acquisition statement's rows, up to <paramref name="maxCount" />, with no slot taken yet.
    /// </summary>
    private async ValueTask<List<TriggerAcquireResult>> ReadTriggersToAcquire(DbCommand cmd, int maxCount, CancellationToken cancellationToken)
    {
        List<TriggerAcquireResult> nextTriggers = new();

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        int execGroupOrdinal = -1;
        int triggerNameOrdinal = -1;
        int triggerGroupOrdinal = -1;
        int jobClassOrdinal = -1;
        int nonConcurrentOrdinal = -1;
        int nextFireTimeOrdinal = -1;
        int overlapPolicyOrdinal = -1;
        int fixedDelayOrdinal = -1;
        int jobNameOrdinal = -1;
        int jobGroupOrdinal = -1;
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (nextTriggers.Count >= maxCount)
            {
                // Every dialect Quartz ships puts the batch size into the statement itself, so a row
                // beyond the batch only turns up on a delegate whose SQL cannot be row-limited - the
                // base one, or a driver delegate of somebody's own. There the result set is every
                // waiting trigger, and simply disposing the reader would make the provider drain all
                // of it off the wire. Cancelling abandons it instead.
                cmd.Cancel();
                break;
            }

            if (execGroupOrdinal < 0)
            {
                execGroupOrdinal = rs.GetOrdinal(AdoConstants.ColumnExecutionGroup);
                triggerNameOrdinal = rs.GetOrdinal(AdoConstants.ColumnTriggerName);
                triggerGroupOrdinal = rs.GetOrdinal(AdoConstants.ColumnTriggerGroup);
                jobClassOrdinal = rs.GetOrdinal(AdoConstants.ColumnJobClass);

                // Looked for rather than demanded. GetSelectNextTriggerToAcquireSql is an extension
                // point, and a statement written for 4.2 does not project the column: its delegate must
                // go on acquiring, with the flag left unread for the store to answer from the type.
                nonConcurrentOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnIsNonConcurrent);

                // Likewise the two a lock-free round decides and claims by (#4067): a statement written
                // for 4.5 does not project them, and its delegate's rounds take the lock, as they did.
                nextFireTimeOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnNextFireTime);
                overlapPolicyOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnOverlapPolicy);

                // And whether the trigger is held while it runs (#4140): a statement written for 4.6 does
                // not project it, and a fixed-delay trigger it claims without the lock rolls its round back
                // at the fire.
                fixedDelayOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnFixedDelay);

                // And the job, which a serial job's later candidates are refused on unread (#4173): a statement
                // written for 4.8 does not project it, and its candidates' rows are all read, as they were.
                jobNameOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnJobName);
                jobGroupOrdinal = OptionalOrdinal(rs, AdoConstants.ColumnJobGroup);
            }

            string? executionGroup = rs.IsDBNull(execGroupOrdinal)
                ? null
                : rs.GetString(execGroupOrdinal);

            // Carried for the limit check after the read: the limits may be configured to stand in the
            // trigger group for an execution group the trigger does not carry.
            TriggerKey triggerKey = new(
                rs.GetString(triggerNameOrdinal),
                rs.GetString(triggerGroupOrdinal));

            nextTriggers.Add(new TriggerAcquireResult(
                triggerKey,
                rs.GetString(jobClassOrdinal),
                executionGroup)
            {
                ConcurrentExecutionDisallowed = nonConcurrentOrdinal < 0
                    ? null
                    : GetBooleanFromDbValue(rs.GetValue(nonConcurrentOrdinal)),
                NextFireTimeUtc = nextFireTimeOrdinal < 0
                    ? null
                    : GetDateTimeFromDbValue(rs.GetValue(nextFireTimeOrdinal)),
                OverlapPolicy = overlapPolicyOrdinal < 0
                    ? null
                    : OverlapPolicyColumn.Decode(OverlapPolicyColumn.Read(rs, overlapPolicyOrdinal)).Policy,
                MeasureIntervalFromCompletion = fixedDelayOrdinal >= 0 && ReadFixedDelay(rs, fixedDelayOrdinal),
                JobKey = jobNameOrdinal < 0 || jobGroupOrdinal < 0
                    ? null
                    : new JobKey(rs.GetString(jobNameOrdinal), rs.GetString(jobGroupOrdinal)),
            });
        }

        return nextTriggers;
    }

    /// <summary>
    /// Takes a slot of the execution limits for each candidate, in the order the statement returned them,
    /// and flags each one whose group has none left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row whose group has no slot left is returned flagged rather than dropped: the statement already
    /// limited the rows to the count asked for, so a row dropped here would be one the store never learns
    /// it read, and could not read past (#3928). It counted toward the row cap for the same reason - it is
    /// a row the read returned.
    /// </para>
    /// <para>
    /// After the read rather than during it, because a recovery trigger is limited under the group of the
    /// trigger it replays, which only its data map says (#4142), and an open reader is in the way of a
    /// second statement. Only an ungrouped candidate in the recovery group, under limits that derive a
    /// group from the trigger group, costs that read.
    /// </para>
    /// </remarks>
    private async ValueTask TakeExecutionSlots(
        ConnectionAndTransactionHolder conn,
        List<TriggerAcquireResult> candidates,
        ExecutionSlots slots,
        bool useTriggerGroupWhenUnset,
        CancellationToken cancellationToken)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            TriggerAcquireResult candidate = candidates[i];
            string? limitTriggerGroup = null;
            if (ExecutionLimits.NeedsOriginalTriggerGroup(candidate.ExecutionGroup, candidate.TriggerKey.Group, useTriggerGroupWhenUnset))
            {
                JobDataMap jobDataMap = await SelectTriggerJobDataMap(conn, candidate.TriggerKey, cancellationToken).ConfigureAwait(false);
                limitTriggerGroup = ExecutionLimits.LimitTriggerGroup(candidate.TriggerKey, jobDataMap);
            }

            candidates[i] = candidate with
            {
                ExecutionGroupAtLimit = !slots.TryTake(candidate.ExecutionGroup, limitTriggerGroup ?? candidate.TriggerKey.Group),
                LimitTriggerGroup = limitTriggerGroup,
            };
        }
    }

    /// <summary>
    /// The ordinal of a column the result set may not carry, or <c>-1</c> when it carries none.
    /// </summary>
    /// <remarks>
    /// <see cref="DbDataReader.GetOrdinal" /> throws for a missing column, and providers disagree on
    /// whether it matches case-insensitively, so the names are compared here, ignoring case.
    /// </remarks>
    private static int OptionalOrdinal(DbDataReader rs, string columnName)
    {
        for (int i = 0; i < rs.FieldCount; i++)
        {
            if (string.Equals(rs.GetName(i), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<ExecutionGroupInFlight>> SelectExecutionGroupsInFlight(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectExecutionGroupsInFlight));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);

        List<ExecutionGroupInFlight> counts = [];

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Read positionally: the projection is this statement's own and COUNT(*) has no column name
            // to ask for. Its type is provider-dependent - Int32 on SQL Server, Int64 on PostgreSQL,
            // MySQL and SQLite - so it is converted rather than read as either.
            counts.Add(new ExecutionGroupInFlight(
                rs.IsDBNull(0) ? null : rs.GetString(0),
                rs.GetString(1),
                Convert.ToInt32(rs.GetValue(2), CultureInfo.InvariantCulture)));
        }

        return counts;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> InsertFiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail? job,
        CancellationToken cancellationToken = default)
    {
        SqlStatement statement = BuildInsertFiredTriggerStatement(trigger, state, job);

        using var cmd = PrepareCommand(conn, statement.Sql);
        foreach (SqlStatementParameter parameter in statement.Parameters)
        {
            AddCommandParameter(cmd, parameter.Name, parameter.Value, parameter.DataType);
        }

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// One <see cref="System.Data.Common.DbBatch" /> for the whole round where the provider can batch,
    /// and the statement-per-row loop where it cannot, decided per call exactly as it is for misfire
    /// recovery. A subclass gets <see cref="InsertFiredTrigger" /> for each row instead, so that an override
    /// of it is called for every row, as it was before rows were batched.
    /// </remarks>
    public virtual async ValueTask InsertFiredTriggers(
        ConnectionAndTransactionHolder conn,
        IReadOnlyList<IOperableTrigger> triggers,
        StoredTriggerState state,
        IJobDetail? jobDetail,
        CancellationToken cancellationToken = default)
    {
        if (triggers.Count == 0)
        {
            return;
        }

        if (triggers.Count == 1)
        {
            // A batch of one is one round trip either way, and assembling it costs more than issuing
            // the command. The scheduler's default batch size is one, so this is the common round.
            await InsertFiredTrigger(conn, triggers[0], state, jobDetail, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!IsShipped)
        {
            for (int i = 0; i < triggers.Count; i++)
            {
                await InsertFiredTrigger(conn, triggers[i], state, jobDetail, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        List<SqlStatement> statements = new(triggers.Count);
        for (int i = 0; i < triggers.Count; i++)
        {
            statements.Add(BuildInsertFiredTriggerStatement(triggers[i], state, jobDetail));
        }

        await ExecuteStatements(conn, statements, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The one fired-trigger insert, as data. Single source of truth for
    /// <see cref="InsertFiredTrigger" /> and <see cref="InsertFiredTriggers" />, so the row a batched
    /// round writes cannot drift from the row a single insert writes.
    /// </summary>
    private SqlStatement BuildInsertFiredTriggerStatement(
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail? job)
    {
        // A reservation names no occurrence and no attempt yet: the fire writes both when it starts.
        return BuildInsertFiredTriggerStatement(trigger, state, job, trigger.NextFireTimeUtc, occurrenceTimeUtc: null, retryAttempt: null);
    }

    /// <summary>
    /// The fired-trigger insert for a fire time the trigger no longer carries: a trigger fired in the
    /// transaction that acquired it has been moved on to its next fire time by the time its row is
    /// written, and the row records the one it fired for.
    /// </summary>
    private SqlStatement BuildInsertFiredTriggerStatement(
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail? job,
        DateTimeOffset? scheduledFireTimeUtc,
        DateTimeOffset? occurrenceTimeUtc,
        int? retryAttempt)
    {
        // In the order the statement mentions them, for providers that bind positionally.
        return new SqlStatement(ReplaceTablePrefix(StdAdoConstants.SqlInsertFiredTrigger),
        [
            new SqlStatementParameter(SqlParameters.SchedulerName, schedulerName),
            new SqlStatementParameter(SqlParameters.TriggerEntryId, trigger.FireInstanceId),
            new SqlStatementParameter(SqlParameters.TriggerName, trigger.Key.Name),
            new SqlStatementParameter(SqlParameters.TriggerGroup, trigger.Key.Group),
            new SqlStatementParameter(SqlParameters.TriggerInstanceName, instanceId),
            new SqlStatementParameter(SqlParameters.TriggerFireTime, GetDbDateTimeValue(timeProvider.GetUtcNow())),
            new SqlStatementParameter(SqlParameters.TriggerScheduledTime, GetDbDateTimeValue(scheduledFireTimeUtc)),
            new SqlStatementParameter(SqlParameters.TriggerState, StoredTriggerStates.ToStoredValue(state)),
            // No job named yet is what an acquired row looks like, and it is what keeps the row out of
            // IsJobCurrentlyExecuting until the trigger actually fires.
            new SqlStatementParameter(SqlParameters.TriggerJobName, job is not null ? trigger.JobKey.Name : null),
            new SqlStatementParameter(SqlParameters.TriggerJobGroup, job is not null ? trigger.JobKey.Group : null),
            new SqlStatementParameter(SqlParameters.TriggerJobStateful, GetDbBooleanValue(job?.ConcurrentExecutionDisallowed ?? false)),
            new SqlStatementParameter(SqlParameters.TriggerJobRequestsRecovery, GetDbBooleanValue(job?.RequestsRecovery ?? false)),
            new SqlStatementParameter(SqlParameters.TriggerPriority, trigger.Priority),
            new SqlStatementParameter(SqlParameters.TriggerExecutionGroup, trigger.ExecutionGroup),
            new SqlStatementParameter(SqlParameters.TriggerOccurrenceTime, GetDbDateTimeValue(occurrenceTimeUtc)),
            new SqlStatementParameter(SqlParameters.TriggerFiredRetryAttempt, (object?) retryAttempt ?? DBNull.Value)
        ]);
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<FiredTriggerRecord>> SelectFiredTriggerRecords(
        ConnectionAndTransactionHolder conn,
        FiredTriggerQuery query,
        CancellationToken cancellationToken = default)
    {
        List<FiredTriggerRecord> records = [];

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(BuildFiredTriggerQuerySql(StdAdoConstants.SqlSelectFiredTriggers, query)));
        BindFiredTriggerQuery(cmd, query);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        FiredTriggerRowOrdinals? ordinals = null;
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ordinals ??= new FiredTriggerRowOrdinals(rs);
            records.Add(ReadFiredTriggerRecord(rs, ordinals.Value));
        }

        return records;
    }

    /// <summary>
    /// Where each column of the fired-trigger select sits. Same reasoning as
    /// <see cref="TriggerRowOrdinals" />: a cluster recovery reads every fired-trigger row there is.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct FiredTriggerRowOrdinals
    {
        public FiredTriggerRowOrdinals(DbDataReader rs)
        {
            EntryState = rs.GetOrdinal(AdoConstants.ColumnEntryState);
            EntryId = rs.GetOrdinal(AdoConstants.ColumnEntryId);
            FiredTime = rs.GetOrdinal(AdoConstants.ColumnFiredTime);
            ScheduledTime = rs.GetOrdinal(AdoConstants.ColumnScheduledTime);
            Priority = rs.GetOrdinal(AdoConstants.ColumnPriority);
            InstanceName = rs.GetOrdinal(AdoConstants.ColumnInstanceName);
            TriggerName = rs.GetOrdinal(AdoConstants.ColumnTriggerName);
            TriggerGroup = rs.GetOrdinal(AdoConstants.ColumnTriggerGroup);
            IsNonConcurrent = rs.GetOrdinal(AdoConstants.ColumnIsNonConcurrent);
            RequestsRecovery = rs.GetOrdinal(AdoConstants.ColumnRequestsRecovery);
            JobName = rs.GetOrdinal(AdoConstants.ColumnJobName);
            JobGroup = rs.GetOrdinal(AdoConstants.ColumnJobGroup);

            // Looked for rather than demanded, as IS_NONCONCURRENT is on acquisition: -1 reads as no
            // execution group, which is what the record said before the column was projected.
            ExecutionGroup = OptionalOrdinal(rs, AdoConstants.ColumnExecutionGroup);

            // Looked for rather than demanded, as the columns are: a row a 4.8 node wrote has
            // neither, and the occurrence reads as null with the attempt as 0 (#4272).
            OccurrenceTime = OptionalOrdinal(rs, AdoConstants.ColumnOccurrenceTime);
            RetryAttempt = OptionalOrdinal(rs, AdoConstants.ColumnRetryAttempt);
        }

        public int EntryState { get; }
        public int EntryId { get; }
        public int FiredTime { get; }
        public int ScheduledTime { get; }
        public int Priority { get; }
        public int InstanceName { get; }
        public int TriggerName { get; }
        public int TriggerGroup { get; }
        public int IsNonConcurrent { get; }
        public int RequestsRecovery { get; }
        public int JobName { get; }
        public int JobGroup { get; }
        public int ExecutionGroup { get; }
        public int OccurrenceTime { get; }
        public int RetryAttempt { get; }
    }

    private FiredTriggerRecord ReadFiredTriggerRecord(DbDataReader rs, FiredTriggerRowOrdinals ordinals)
    {
        StoredTriggerState state = StoredTriggerStates.FromStoredValue(ReadNullableString(rs, ordinals.EntryState));

        // An ACQUIRED row is written before the job has been loaded, so its job columns hold nothing yet.
        bool hasJob = state != StoredTriggerState.Acquired;

        DateTimeOffset scheduledTime = GetDateTimeFromDbValue(rs.GetValue(ordinals.ScheduledTime)) ?? DateTimeOffset.MinValue;

        return new FiredTriggerRecord
        {
            FireInstanceId = rs.GetString(ordinals.EntryId),
            FireInstanceState = state,
            FireTimestamp = GetDateTimeFromDbValue(rs.GetValue(ordinals.FiredTime)) ?? DateTimeOffset.MinValue,
            ScheduleTimestamp = scheduledTime,
            OccurrenceTimestamp = ordinals.OccurrenceTime < 0 || rs.IsDBNull(ordinals.OccurrenceTime)
                ? null
                : GetDateTimeFromDbValue(rs.GetValue(ordinals.OccurrenceTime)),
            RetryAttempt = ordinals.RetryAttempt < 0 || rs.IsDBNull(ordinals.RetryAttempt)
                ? 0
                : Convert.ToInt32(rs.GetValue(ordinals.RetryAttempt), CultureInfo.InvariantCulture),
            Priority = Convert.ToInt32(rs.GetValue(ordinals.Priority), CultureInfo.InvariantCulture),
            SchedulerInstanceId = rs.GetString(ordinals.InstanceName),
            TriggerKey = new TriggerKey(rs.GetString(ordinals.TriggerName), rs.GetString(ordinals.TriggerGroup)),
            JobDisallowsConcurrentExecution = hasJob && GetBooleanFromDbValue(rs.GetValue(ordinals.IsNonConcurrent)),
            JobRequestsRecovery = hasJob && GetBooleanFromDbValue(rs.GetValue(ordinals.RequestsRecovery)),
            JobKey = hasJob ? new JobKey(rs.GetString(ordinals.JobName), rs.GetString(ordinals.JobGroup)) : null,

            // Written with the trigger at acquisition, so unlike the job columns it is there in every state.
            ExecutionGroup = ReadOptionalString(rs, ordinals.ExecutionGroup)
        };
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<string>> SelectFiredTriggerInstanceNames(ConnectionAndTransactionHolder conn, CancellationToken cancellationToken = default)
    {
        List<string> instanceNames = [];
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectFiredTriggerInstanceNames));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            instanceNames.Add(rs.GetString(AdoConstants.ColumnInstanceName)!);
        }

        return instanceNames;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> DeleteFiredTrigger(
        ConnectionAndTransactionHolder conn,
        string entryId,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlDeleteFiredTrigger));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerEntryId, entryId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual ValueTask DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<string> entryIds,
        CancellationToken cancellationToken = default)
    {
        if (entryIds.Count == 0)
        {
            return default;
        }

        string sql = ReplaceTablePrefix(StdAdoConstants.SqlDeleteFiredTrigger);
        List<SqlStatement> statements = new(entryIds.Count);
        foreach (string entryId in entryIds)
        {
            statements.Add(new SqlStatement(sql,
            [
                new SqlStatementParameter("schedulerName", schedulerName),
                new SqlStatementParameter("triggerEntryId", entryId)
            ]));
        }

        return ExecuteStatements(conn, statements, cancellationToken);
    }

    /// <summary>
    /// Registers a persistence delegate, initialising it with this delegate's scheduler name, table
    /// prefix and value binding.
    /// </summary>
    /// <remarks>
    /// The first registration of a discriminator wins, and the built-in delegates are registered first,
    /// so a delegate of one's own overrides a built-in family only by being registered before them.
    /// </remarks>
    /// <param name="persistenceDelegate">The delegate to register.</param>
    public virtual void AddTriggerPersistenceDelegate(ITriggerPersistenceDelegate persistenceDelegate)
    {
        logger.TriggerPersistenceDelegateAdded(persistenceDelegate.GetType());
        persistenceDelegate.Initialize(new TriggerPersistenceDelegateContext
        {
            SchedulerName = schedulerName,
            TablePrefix = tablePrefix,
            DbAccessor = this,
        });

        lock (triggerPersistenceDelegateLock)
        {
            ITriggerPersistenceDelegate[] registered = [.. triggerPersistenceDelegates, persistenceDelegate];

            // First registration of a discriminator wins, which is what the scan this replaces did: the
            // built-in delegates are added before the ones the container supplies.
            Dictionary<string, ITriggerPersistenceDelegate> byDiscriminator = new(registered.Length, StringComparer.Ordinal);
            foreach (ITriggerPersistenceDelegate registration in registered)
            {
                byDiscriminator.TryAdd(registration.GetHandledTriggerTypeDiscriminator(), registration);
            }

            triggerPersistenceDelegates = registered;
            triggerPersistenceDelegatesByDiscriminator = byDiscriminator.ToFrozenDictionary(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// The registered delegate that handles <paramref name="trigger" />'s family, or
    /// <see langword="null" /> when none does — which is what makes a trigger stored as a blob.
    /// </summary>
    /// <param name="trigger">The trigger being written.</param>
    protected virtual ITriggerPersistenceDelegate? FindTriggerPersistenceDelegate(IOperableTrigger trigger)
    {
        foreach (var persistenceDelegate in triggerPersistenceDelegates)
        {
            if (persistenceDelegate.CanHandleTriggerType(trigger))
            {
                return persistenceDelegate;
            }
        }

        return null;
    }

    /// <summary>
    /// The registered delegate that reads the given trigger-type discriminator back, or
    /// <see langword="null" /> when none does.
    /// </summary>
    /// <param name="discriminator">The value read from the trigger's type column.</param>
    protected virtual ITriggerPersistenceDelegate? FindTriggerPersistenceDelegate(string discriminator)
    {
        triggerPersistenceDelegatesByDiscriminator.TryGetValue(discriminator, out ITriggerPersistenceDelegate? persistenceDelegate);
        return persistenceDelegate;
    }

    /// <inheritdoc />
    public virtual async ValueTask<bool> TriggerExists(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggerExistence));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        using var dr = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await dr.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return true;
        }
        return false;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> CountTriggersForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectNumTriggersForJob));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);
        AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    /// <remarks>
    /// The job's trigger keys, then the whole set in one read. Reading them back one at a time was a
    /// round trip per trigger for what <see cref="SelectTriggers" /> answers in one (#3424).
    /// </remarks>
    public virtual async ValueTask<List<IOperableTrigger>> SelectTriggersForJob(ConnectionAndTransactionHolder conn, JobKey jobKey, CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = await SelectTriggerKeysForJob(conn, jobKey, cancellationToken).ConfigureAwait(false);

        return await SelectTriggers(conn, keys, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<IOperableTrigger>> SelectTriggersForCalendar(ConnectionAndTransactionHolder conn, string calendarName, CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = [];
        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectTriggersForCalendar)))
        {
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddCommandParameter(cmd, SqlParameters.CalendarName, calendarName);
            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    keys.Add(new TriggerKey(rs.GetString(AdoConstants.ColumnTriggerName)!, rs.GetString(AdoConstants.ColumnTriggerGroup)!));
                }
            }
        }

        List<IOperableTrigger> triggers = [];
        foreach (var key in keys)
        {
            var trigger = await SelectTrigger(conn, key, cancellationToken).ConfigureAwait(false);
            if (trigger is not null)
            {
                triggers.Add(trigger);
            }
        }
        return triggers;
    }

    /// <inheritdoc />
    public virtual async ValueTask UpdateMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        DateTimeOffset? fireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateMisfireOrigFireTime));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.MisfireOrigFireTime, GetDbDateTimeValue(fireTime));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask ClearMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateMisfireOrigFireTime));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.MisfireOrigFireTime, null);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask UpdateMisfiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState newState,
        DateTimeOffset? misfireOriginalFireTime,
        CancellationToken cancellationToken = default)
    {
        List<SqlStatement> statements = [];
        List<IOperableTrigger> blobTriggers = [];
        BuildMisfireUpdateStatements(new MisfiredTriggerUpdate(trigger, newState, misfireOriginalFireTime), statements, blobTriggers);

        await ExecuteStatements(conn, statements, cancellationToken).ConfigureAwait(false);

        foreach (var blobTrigger in blobTriggers)
        {
            await UpdateBlobTrigger(conn, blobTrigger, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> UpdateTriggerForRetry(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState newState,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlUpdateTriggerForRetry));

        // Statement order.
        AddCommandParameter(cmd, SqlParameters.TriggerNextFireTime, GetDbDateTimeValue(trigger.NextFireTimeUtc));
        AddCommandParameter(cmd, SqlParameters.TriggerRetryAttempt, trigger.RetryAttempt);
        AddCommandParameter(cmd, SqlParameters.TriggerState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, trigger.Key.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, trigger.Key.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> ClearTriggerRetryAttempt(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlClearTriggerRetryAttempt));

        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    //---------------------------------------------------------------------------
    // continuations
    //---------------------------------------------------------------------------

    /// <inheritdoc />
    public virtual async ValueTask<List<AwaitingContinuation>> SelectAwaitingContinuations(
        ConnectionAndTransactionHolder conn,
        TriggerKey parent,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectAwaitingContinuations));

        // Statement order.
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(StoredTriggerState.Awaiting));
        AddCommandParameter(cmd, SqlParameters.TriggerContinuesName, parent.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerContinuesGroup, parent.Group);

        List<AwaitingContinuation> awaiting = [];

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            int? condition = rs.IsDBNull(2) ? null : Convert.ToInt32(rs.GetValue(2), CultureInfo.InvariantCulture);

            // Through Continuation, so the reading of an absent or unreadable condition is the one
            // the rest of the store makes: "however it ends" rather than a row nothing can release.
            Continuation continuation = Continuation.FromStored(rs.GetString(0), rs.GetString(1), condition);
            awaiting.Add(new AwaitingContinuation(continuation.Parent!, continuation.When));
        }

        return awaiting;
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> ReleaseContinuation(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        DateTimeOffset fireTime,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlReleaseContinuation));

        // Statement order.
        AddCommandParameter(cmd, SqlParameters.NewState, StoredTriggerStates.ToStoredValue(newState));
        AddCommandParameter(cmd, SqlParameters.ReleaseTime, GetDbDateTimeValue(fireTime));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);
        AddCommandParameter(cmd, SqlParameters.OldState, StoredTriggerStates.ToStoredValue(StoredTriggerState.Awaiting));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async ValueTask<int> ResetContinuationFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlResetContinuationFireTime));

        // Statement order; "now" twice, as above.
        AddCommandParameter(cmd, SqlParameters.ReleaseTimeCompare, GetDbDateTimeValue(now));
        AddCommandParameter(cmd, SqlParameters.ReleaseTime, GetDbDateTimeValue(now));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddCommandParameter(cmd, SqlParameters.TriggerName, triggerKey.Name);
        AddCommandParameter(cmd, SqlParameters.TriggerGroup, triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    //---------------------------------------------------------------------------
    // batched misfire recovery
    //---------------------------------------------------------------------------

    /// <inheritdoc />
    public virtual async ValueTask<MisfiredTriggerBatch> SelectMisfiredTriggersToRecover(
        ConnectionAndTransactionHolder conn,
        StoredTriggerState state,
        DateTimeOffset misfireTime,
        int count,
        CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = [];
        List<TriggerRow> rows = [];
        bool hasMore = false;

        using (var cmd = PrepareMisfireRecoveryCommand(conn, state, misfireTime, count))
        {
            using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            TriggerRowOrdinals? ordinals = null;
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (count != -1 && keys.Count == count)
                {
                    hasMore = true;
                    break;
                }

                ordinals ??= new TriggerRowOrdinals(rs, includesKey: true);
                keys.Add(ordinals.Value.ReadKey(rs));
                rows.Add(await ReadTriggerRow(rs, ordinals.Value).ConfigureAwait(false));
            }
        }

        List<IOperableTrigger> triggers = await MaterializeMisfiredTriggers(conn, keys, rows, cancellationToken).ConfigureAwait(false);
        return new MisfiredTriggerBatch(triggers, hasMore);
    }

    /// <summary>
    /// The keys of the rows <see cref="SelectMisfiredTriggersToRecover" /> would read, in its order and to its
    /// limit, without turning a single row into a trigger.
    /// </summary>
    /// <remarks>
    /// What the misfire pass falls back on when that read fails on a row that cannot be turned back into a
    /// trigger: it reads the triggers one at a time and stores <c>ERROR</c> the one that fails, where the read
    /// of the batch would fail on it every pass. Internal, as the store asks it only of a delegate Quartz
    /// ships.
    /// </remarks>
    /// <returns>The keys, and whether more rows matched than <paramref name="count" />.</returns>
    internal async ValueTask<(List<TriggerKey> Keys, bool HasMore)> SelectMisfiredTriggerKeysToRecover(
        ConnectionAndTransactionHolder conn,
        StoredTriggerState state,
        DateTimeOffset misfireTime,
        int count,
        CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = [];
        bool hasMore = false;

        using var cmd = PrepareMisfireRecoveryCommand(conn, state, misfireTime, count);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        TriggerRowOrdinals? ordinals = null;
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (count != -1 && keys.Count == count)
            {
                hasMore = true;
                break;
            }

            ordinals ??= new TriggerRowOrdinals(rs, includesKey: true);
            keys.Add(ordinals.Value.ReadKey(rs));
        }

        return (keys, hasMore);
    }

    /// <summary>
    /// The misfire sweep's statement, bound: <see cref="SelectMisfiredTriggersToRecover" /> and
    /// <see cref="SelectMisfiredTriggerKeysToRecover" /> read the same rows.
    /// </summary>
    private DbCommand PrepareMisfireRecoveryCommand(
        ConnectionAndTransactionHolder conn,
        StoredTriggerState state,
        DateTimeOffset misfireTime,
        int count)
    {
        // Always read one past the limit so we can tell the caller whether the limit truncated the result.
        var sql = misfireRecoverySqlByCount.GetOrAdd(
            count,
            static (limit, self) => self.ReplaceTablePrefix(self.GetSelectMisfiredTriggersToRecoverSql(limit != -1 ? limit + 1 : limit)),
            this);

        var cmd = PrepareCommand(conn, sql);
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddMisfireParameters(cmd, misfireTime);
        AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
        AddExecutionGroupParameters(cmd, routedShape, routedGroups);
        return cmd;
    }

    /// <summary>
    /// The misfired triggers of <paramref name="jobKey" /> in <paramref name="state" />, fully populated, read
    /// with the misfire sweep's own predicate (#4167).
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the completion of a firing of a job that disallows concurrent execution reads once it has let go
    /// of the job's other triggers. A backlog that is on time costs one statement that returns no row, where
    /// reading the job's waiting triggers in full cost every one of them on every completion.
    /// </para>
    /// <para>
    /// Internal rather than a member of <see cref="IDriverDelegate" />, as
    /// <see cref="CountUnservedMisfiredTriggers" /> is: the store asks it only of a delegate Quartz ships, and
    /// any other keeps the read it always made, so an override of that read still runs. A trigger deleted while
    /// it was read is logged and left out, as the sweep's read leaves it out, and one still stored without its
    /// type row fails the read, as the sweep's does (#4603).
    /// </para>
    /// </remarks>
    /// <param name="conn">The completion's connection.</param>
    /// <param name="jobKey">The job whose triggers were let go of.</param>
    /// <param name="state">The state they were let go into.</param>
    /// <param name="misfireTime">Now less the store's threshold, as the sweep is given it.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    internal virtual async ValueTask<List<IOperableTrigger>> SelectMisfiredTriggersOfJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        StoredTriggerState state,
        DateTimeOffset misfireTime,
        CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = [];
        List<TriggerRow> rows = [];

        using (DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(StdAdoConstants.SqlSelectMisfiredTriggersOfJobInState)))
        {
            // In the order the statement names them, for providers that bind positionally.
            AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
            AddMisfireParameters(cmd, misfireTime);
            AddCommandParameter(cmd, SqlParameters.State, StoredTriggerStates.ToStoredValue(state));
            AddCommandParameter(cmd, SqlParameters.JobName, jobKey.Name);
            AddCommandParameter(cmd, SqlParameters.JobGroup, jobKey.Group);

            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            TriggerRowOrdinals? ordinals = null;
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ordinals ??= new TriggerRowOrdinals(rs, includesKey: true);
                keys.Add(ordinals.Value.ReadKey(rs));
                rows.Add(await ReadTriggerRow(rs, ordinals.Value).ConfigureAwait(false));
            }
        }

        return await MaterializeMisfiredTriggers(conn, keys, rows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the triggers of a misfire read, logging and leaving out a trigger deleted while it was being read.
    /// </summary>
    private async ValueTask<List<IOperableTrigger>> MaterializeMisfiredTriggers(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        List<TriggerRow> rows,
        CancellationToken cancellationToken)
    {
        IOperableTrigger?[] built = await MaterializeTriggers(conn, keys, rows, cancellationToken).ConfigureAwait(false);

        List<IOperableTrigger> triggers = new(rows.Count);
        for (int i = 0; i < built.Length; i++)
        {
            if (built[i] is { } trigger)
            {
                triggers.Add(trigger);
            }
            else
            {
                logger.MisfiredTriggerHasNoTypeRow(keys[i], rows[i].TriggerType);
            }
        }

        return triggers;
    }

    /// <inheritdoc />
    public virtual async ValueTask<List<IOperableTrigger>> SelectTriggers(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        if (triggerKeys.Count == 0)
        {
            return [];
        }

        if (triggerKeys.Count == 1)
        {
            // One key is one statement either way, and the set read pays for a key-set predicate, a
            // deduplication and a re-sort to answer what the single read answers directly. The
            // scheduler's default acquisition batch size is one, so this is the common round.
            IOperableTrigger? only = await SelectTrigger(conn, triggerKeys.First(), cancellationToken).ConfigureAwait(false);
            return only is null ? [] : [only];
        }

        // A repeated key would come back as a repeated row, and the predicate is a disjunction that
        // cannot tell the difference, so fold duplicates away before building it.
        List<StoredTriggerRead> stored = await SelectStoredTriggersByKeys(conn, Deduplicate(triggerKeys), cancellationToken).ConfigureAwait(false);

        List<IOperableTrigger> triggers = new(stored.Count);
        foreach (StoredTriggerRead read in stored)
        {
            triggers.Add(read.Trigger);
        }

        return triggers;
    }

    /// <summary>
    /// The set read behind <see cref="SelectTriggers" /> and <see cref="SelectStoredTriggers" />: one
    /// statement per chunk of the provider's parameter ceiling, the type-specific rows resolved in as few
    /// reads as each type's storage allows, and the discriminator each row was stored under kept beside
    /// the trigger built from it.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="requested">The keys, already deduplicated, and at least two of them.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<List<StoredTriggerRead>> SelectStoredTriggersByKeys(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> requested,
        CancellationToken cancellationToken)
    {
        List<TriggerKey> keys = new(requested.Count);
        List<TriggerRow> rows = new(requested.Count);

        for (int offset = 0; offset < requested.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            int length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, requested.Count - offset);

            using DbCommand cmd = PrepareTriggerKeySetCommand(conn, StdAdoConstants.SqlSelectTriggersByKeysPrefix, requested, offset, length, qualified: true);
            using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            TriggerRowOrdinals? ordinals = null;
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ordinals ??= new TriggerRowOrdinals(rs, includesKey: true);
                keys.Add(ordinals.Value.ReadKey(rs));
                rows.Add(await ReadTriggerRow(rs, ordinals.Value).ConfigureAwait(false));
            }
        }

        IOperableTrigger?[] built = await MaterializeTriggers(conn, keys, rows, cancellationToken).ConfigureAwait(false);

        List<StoredTriggerRead> triggers = new(built.Length);
        for (int i = 0; i < built.Length; i++)
        {
            // A null slot is a trigger deleted while it was being read, so it no longer exists as far as
            // this read is concerned — the same as a key that matched no TRIGGERS row at all.
            if (built[i] is { } trigger)
            {
                triggers.Add(new StoredTriggerRead(trigger, rows[i].TriggerType));
            }
        }

        SortByRequestedOrder(triggers, requested, static read => read.Trigger.Key);
        return triggers;
    }

    /// <summary>
    /// Turns a batch of trigger rows into triggers, resolving the extended properties of each trigger
    /// type in as few queries as that type's storage allows.
    /// </summary>
    /// <returns>
    /// Triggers index-aligned with <paramref name="rows" />. A null slot means the trigger was deleted
    /// concurrently (QTZ-386), and the caller decides what to do about it. A trigger still stored without
    /// its type-specific row fails the read (#4603).
    /// </returns>
    private async ValueTask<IOperableTrigger?[]> MaterializeTriggers(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        List<TriggerRow> rows,
        CancellationToken cancellationToken)
    {
        // Slots stay index-aligned with keys/rows while the follow-up queries fill them in.
        var built = new IOperableTrigger?[rows.Count];
        List<TriggerKey>? blobKeys = null;
        List<TriggerKey>? simpropKeys = null;
        Dictionary<ITriggerPersistenceDelegate, List<TriggerKey>>? customKeys = null;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];

            // SIMPLE and CRON triggers came back complete from the joined row.
            if (row.Props is not null)
            {
                built[i] = BuildTrigger(keys[i], row, row.Props);
                continue;
            }

            if (row.TriggerType == AdoConstants.TriggerTypeBlob)
            {
                (blobKeys ??= []).Add(keys[i]);
                continue;
            }

            var tDel = FindTriggerPersistenceDelegate(row.TriggerType);
            if (tDel is null)
            {
                Throw.JobPersistenceException("No TriggerPersistenceDelegate for trigger discriminator type: " + row.TriggerType);
            }

            if (tDel is SimplePropertiesTriggerPersistenceDelegateBase)
            {
                (simpropKeys ??= []).Add(keys[i]);
                continue;
            }

            // A custom persistence delegate storing into its own table. It decides how well it batches;
            // the default is one read per key.
            customKeys ??= new Dictionary<ITriggerPersistenceDelegate, List<TriggerKey>>();
            if (!customKeys.TryGetValue(tDel!, out var keysForDelegate))
            {
                keysForDelegate = [];
                customKeys[tDel!] = keysForDelegate;
            }

            keysForDelegate.Add(keys[i]);
        }

        if (blobKeys is not null)
        {
            await SelectBlobTriggersForBatch(conn, keys, rows, built, blobKeys, cancellationToken).ConfigureAwait(false);
        }

        if (simpropKeys is not null)
        {
            await SelectSimpropTriggersForBatch(conn, keys, rows, built, simpropKeys, cancellationToken).ConfigureAwait(false);
        }

        if (customKeys is not null)
        {
            var slotByKey = BuildSlotLookup(keys);
            foreach (var entry in customKeys)
            {
                var bundles = await entry.Key.LoadExtendedTriggerProperties(conn, entry.Value, cancellationToken).ConfigureAwait(false);
                foreach (var bundle in bundles)
                {
                    if (slotByKey.TryGetValue(bundle.Key, out var slot))
                    {
                        built[slot] = BuildTrigger(bundle.Key, rows[slot], bundle.Value);
                    }
                }
            }
        }

        // A slot still empty is a trigger whose type row the reads above did not find. Read apart from its
        // trigger's row, that is what a trigger deleted meanwhile looks like (QTZ-386), and the caller leaves it
        // out. A trigger still stored has lost its type row, and the read fails on it rather than leave it out
        // (#4603).
        for (int i = 0; i < built.Length; i++)
        {
            if (built[i] is null && await IsTriggerStillPresent(conn, keys[i], cancellationToken).ConfigureAwait(false))
            {
                throw TypeRowMissing(keys[i], rows[i].TriggerType);
            }
        }

        return built;
    }

    /// <summary>
    /// Prepares a statement matching a chunk of trigger keys, by appending the parameterized key-set
    /// predicate to <paramref name="sqlPrefix" />.
    /// </summary>
    private DbCommand PrepareTriggerKeySetCommand(
        ConnectionAndTransactionHolder conn,
        string sqlPrefix,
        List<TriggerKey> keys,
        int offset,
        int length,
        bool qualified = false)
    {
        var paddedCount = AdoUtil.RoundUpTriggerKeyCount(length);
        var cmd = PrepareCommand(conn, ReplaceTablePrefix(sqlPrefix + AdoUtil.BuildTriggerKeyPredicate(paddedCount, qualified)));
        AddCommandParameter(cmd, SqlParameters.SchedulerName, schedulerName);
        AddTriggerKeyParameters(cmd, keys, offset, length, paddedCount);

        return cmd;
    }

    /// <summary>
    /// Binds one chunk of a key-set predicate's parameters, padding it up to the bucket size the
    /// predicate was built for.
    /// </summary>
    private void AddTriggerKeyParameters(DbCommand cmd, List<TriggerKey> keys, int offset, int length, int paddedCount)
    {
        for (var i = 0; i < paddedCount; i++)
        {
            // Pad up to the bucket size by repeating the chunk's last key. The predicate is a
            // disjunction, so a repeated term cannot change which rows match.
            var key = keys[offset + Math.Min(i, length - 1)];
            AddCommandParameter(cmd, AdoUtil.TriggerKeyNameParameter(i), key.Name);
            AddCommandParameter(cmd, AdoUtil.TriggerKeyGroupParameter(i), key.Group);
        }
    }

    private async ValueTask SelectBlobTriggersForBatch(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        List<TriggerRow> rows,
        IOperableTrigger?[] built,
        List<TriggerKey> blobKeys,
        CancellationToken cancellationToken)
    {
        var slotByKey = BuildSlotLookup(keys);

        for (var offset = 0; offset < blobKeys.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            var length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, blobKeys.Count - offset);

            using var cmd = PrepareTriggerKeySetCommand(conn, StdAdoConstants.SqlSelectBlobTriggersByKeysPrefix, blobKeys, offset, length);
            using var rs = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                // Sequential access: the blob is selected first, the key columns after it.
                var trigger = await GetObjectFromBlob<IOperableTrigger>(rs, 0, cancellationToken).ConfigureAwait(false);
                var key = new TriggerKey(rs.GetString(1), rs.GetString(2));

                if (trigger is not null && slotByKey.TryGetValue(key, out var slot))
                {
                    ApplyBlobTriggerRowState(trigger, rows[slot]);
                    built[slot] = trigger;
                }
            }
        }
    }

    private async ValueTask SelectSimpropTriggersForBatch(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        List<TriggerRow> rows,
        IOperableTrigger?[] built,
        List<TriggerKey> simpropKeys,
        CancellationToken cancellationToken)
    {
        var slotByKey = BuildSlotLookup(keys);

        for (var offset = 0; offset < simpropKeys.Count; offset += AdoUtil.MaxTriggerKeysPerPredicate)
        {
            var length = Math.Min(AdoUtil.MaxTriggerKeysPerPredicate, simpropKeys.Count - offset);

            using var cmd = PrepareTriggerKeySetCommand(conn, StdAdoConstants.SqlSelectSimpropTriggersByKeysPrefix, simpropKeys, offset, length);
            using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = new TriggerKey(rs.GetString(AdoConstants.ColumnTriggerName)!, rs.GetString(AdoConstants.ColumnTriggerGroup)!);
                if (!slotByKey.TryGetValue(key, out var slot))
                {
                    continue;
                }

                // All simple-properties types share this table, so the delegate to read the row with is
                // the one matching that trigger's own discriminator.
                var tDel = FindTriggerPersistenceDelegate(rows[slot].TriggerType)!;
                built[slot] = BuildTrigger(key, rows[slot], tDel.ReadTriggerPropertyBundle(rs));
            }
        }
    }

    private static Dictionary<TriggerKey, int> BuildSlotLookup(List<TriggerKey> keys)
    {
        var slotByKey = new Dictionary<TriggerKey, int>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            slotByKey[keys[i]] = i;
        }

        return slotByKey;
    }

    /// <summary>
    /// Builds the statements one misfire update needs. Single source of truth for
    /// <see cref="UpdateMisfiredTrigger" /> and <see cref="UpdateMisfiredTriggers" />.
    /// </summary>
    /// <param name="update">The pending update.</param>
    /// <param name="into">Statements to execute, appended to.</param>
    /// <param name="blobTriggers">
    /// Blob-stored triggers needing re-serialization, appended to. Those are written through the
    /// <see cref="UpdateBlobTrigger" /> virtual rather than inlined as a statement here, so that
    /// subclasses overriding it keep control of how blobs are persisted.
    /// </param>
    private void BuildMisfireUpdateStatements(
        in MisfiredTriggerUpdate update,
        List<SqlStatement> into,
        List<IOperableTrigger> blobTriggers)
    {
        into.Add(MisfireRowStatement(update, guarded: false));
        AppendMisfireTypeTableWrite(update, into, blobTriggers);
    }

    /// <summary>
    /// The narrow <c>UPDATE</c> of a misfired trigger's own row: only the columns misfire recovery
    /// changes, and — <paramref name="guarded" /> — only while the row still holds the fire time the
    /// misfire was decided from.
    /// </summary>
    /// <param name="update">The pending update.</param>
    /// <param name="guarded">
    /// Whether to hold the write to <see cref="MisfiredTriggerUpdate.ExpectedNextFireTimeUtc" />. An
    /// update with no expectation is written unguarded whatever this says.
    /// </param>
    private SqlStatement MisfireRowStatement(in MisfiredTriggerUpdate update, bool guarded)
    {
        IOperableTrigger trigger = update.Trigger;

        // Narrow UPDATE: only columns that change during misfire recovery.
        // Only include MISFIRE_ORIG_FIRE_TIME when we have a value to write;
        // null means "leave unchanged" (matching the store, which only records an original
        // fire time when it detects a fire-now policy).
        bool writeMisfireOrigFireTime = update.MisfireOriginalFireTime.HasValue;
        bool holdToFireTime = guarded && update.ExpectedNextFireTimeUtc.HasValue;

        List<SqlStatementParameter> parameters =
        [
            new(SqlParameters.SchedulerName, schedulerName),
            new(SqlParameters.TriggerNextFireTime, GetDbDateTimeValue(trigger.NextFireTimeUtc)),
            new(SqlParameters.TriggerPreviousFireTime, GetDbDateTimeValue(trigger.PreviousFireTimeUtc)),
            new(SqlParameters.TriggerState, StoredTriggerStates.ToStoredValue(update.NewState)),
            new(SqlParameters.TriggerStartTime, GetDbDateTimeValue(trigger.StartTimeUtc)),
            // Misfire handling recomputed the trigger from its schedule, so the occurrence that was
            // waiting to be retried is gone and the attempt goes with it.
            new(SqlParameters.TriggerRetryAttempt, trigger.RetryAttempt)
        ];

        if (writeMisfireOrigFireTime)
        {
            parameters.Add(new SqlStatementParameter(SqlParameters.TriggerMisfireOrigFireTime, GetDbDateTimeValue(update.MisfireOriginalFireTime)));
        }

        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerName, trigger.Key.Name));
        parameters.Add(new SqlStatementParameter(SqlParameters.TriggerGroup, trigger.Key.Group));

        string sql = (writeMisfireOrigFireTime, holdToFireTime) switch
        {
            (true, true) => StdAdoConstants.SqlUpdateTriggerMisfireWithOrigFireTimeIfUnchanged,
            (true, false) => StdAdoConstants.SqlUpdateTriggerMisfireWithOrigFireTime,
            (false, true) => StdAdoConstants.SqlUpdateTriggerMisfireIfUnchanged,
            (false, false) => StdAdoConstants.SqlUpdateTriggerMisfire,
        };

        if (holdToFireTime)
        {
            // Last, as the predicate is the last thing the statement names.
            parameters.Add(new SqlStatementParameter(SqlParameters.ExpectedNextFireTime, GetDbDateTimeValue(update.ExpectedNextFireTimeUtc)));
        }

        return new SqlStatement(ReplaceTablePrefix(sql), parameters);
    }

    /// <summary>
    /// The write a misfired trigger's own table needs beside its row's, if any: a statement for a simple
    /// trigger, a re-serialization for one stored as a blob, nothing for the rest.
    /// </summary>
    private void AppendMisfireTypeTableWrite(
        in MisfiredTriggerUpdate update,
        List<SqlStatement> into,
        List<IOperableTrigger> blobTriggers)
    {
        IOperableTrigger trigger = update.Trigger;

        // Update type-specific table: SimpleTrigger may have modified RepeatCount/TimesTriggered
        // via RescheduleNowWith* policies; blob triggers need re-serialization to persist all
        // in-memory changes. Other built-in types (Cron, CalendarInterval, DailyTimeInterval)
        // do not change extended properties during misfire.
        var persistenceDelegate = FindTriggerPersistenceDelegate(trigger);
        if (trigger is ISimpleTrigger simpleTrigger && persistenceDelegate is not null)
        {
            AdoJobStoreUtil.RequireStorableDuration(simpleTrigger.RepeatInterval, AdoConstants.ColumnRepeatInterval, trigger.Key);

            into.Add(new SqlStatement(ReplaceTablePrefix(StdAdoConstants.SqlUpdateSimpleTrigger),
            [
                new SqlStatementParameter(SqlParameters.SchedulerName, schedulerName),
                new SqlStatementParameter(SqlParameters.TriggerRepeatCount, simpleTrigger.RepeatCount),
                new SqlStatementParameter(SqlParameters.TriggerRepeatInterval, GetDbTimeSpanValue(simpleTrigger.RepeatInterval)),
                new SqlStatementParameter(SqlParameters.TriggerTimesTriggered, simpleTrigger.TimesTriggered),
                new SqlStatementParameter(SqlParameters.TriggerName, trigger.Key.Name),
                new SqlStatementParameter(SqlParameters.TriggerGroup, trigger.Key.Group)
            ]));
        }
        else if (persistenceDelegate is null)
        {
            // Blob-stored trigger: re-serialize to persist all in-memory misfire changes.
            blobTriggers.Add(trigger);
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask UpdateMisfiredTriggers(
        ConnectionAndTransactionHolder conn,
        IReadOnlyList<MisfiredTriggerUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        if (updates.Count == 0)
        {
            return;
        }

        List<SqlStatement> statements = [];
        List<IOperableTrigger> blobTriggers = [];
        foreach (var update in updates)
        {
            BuildMisfireUpdateStatements(update, statements, blobTriggers);
        }

        await ExecuteStatements(conn, statements, cancellationToken).ConfigureAwait(false);

        foreach (var blobTrigger in blobTriggers)
        {
            await UpdateBlobTrigger(conn, blobTrigger, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Two rounds where <see cref="UpdateMisfiredTriggers" /> makes one: the rows first, each held to
    /// the fire time it was read with, and then the schedule rows and blobs of the triggers whose row
    /// took the write. A simple trigger's <c>TIMES_TRIGGERED</c> written under a row the round had fired
    /// would put the misfire's count over the fire's, so the second round is what the first one's counts
    /// decide. A batch of cron triggers, which have no schedule row to write, is one round as before.
    /// </para>
    /// <para>
    /// Which rows took is read from each statement's own count. A provider that batches without
    /// reporting one — none Quartz ships — has its rows counted as written, which is the answer
    /// <see cref="UpdateMisfiredTriggers" /> always gave.
    /// </para>
    /// </remarks>
    public virtual async ValueTask<List<TriggerKey>> UpdateMisfiredTriggersIfUnchanged(
        ConnectionAndTransactionHolder conn,
        IReadOnlyList<MisfiredTriggerUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);

        List<TriggerKey> written = new(updates.Count);
        if (updates.Count == 0)
        {
            return written;
        }

        List<SqlStatement> rows = new(updates.Count);
        foreach (MisfiredTriggerUpdate update in updates)
        {
            rows.Add(MisfireRowStatement(update, guarded: true));
        }

        int[] affected = await ExecuteStatementsCounting(conn, rows, cancellationToken).ConfigureAwait(false);

        List<SqlStatement> typeTable = [];
        List<IOperableTrigger> blobTriggers = [];
        for (int i = 0; i < updates.Count; i++)
        {
            if (affected[i] == 0)
            {
                continue;
            }

            written.Add(updates[i].Trigger.Key);
            AppendMisfireTypeTableWrite(updates[i], typeTable, blobTriggers);
        }

        if (typeTable.Count > 0)
        {
            await ExecuteStatements(conn, typeTable, cancellationToken).ConfigureAwait(false);
        }

        foreach (IOperableTrigger blobTrigger in blobTriggers)
        {
            await UpdateBlobTrigger(conn, blobTrigger, cancellationToken).ConfigureAwait(false);
        }

        return written;
    }

    /// <summary>
    /// Issues a list of statements as <see cref="ExecuteStatements(ConnectionAndTransactionHolder, List{SqlStatement}, CancellationToken)" />
    /// does, and says how many rows each one changed: the provider's count, or <c>-1</c> for a batched
    /// statement whose provider reports none when the batch's total says not every statement took.
    /// </summary>
    private async ValueTask<int[]> ExecuteStatementsCounting(
        ConnectionAndTransactionHolder conn,
        List<SqlStatement> statements,
        CancellationToken cancellationToken)
    {
        int[] affected = new int[statements.Count];
        await ExecuteStatements(conn, statements, affected, cancellationToken).ConfigureAwait(false);
        return affected;
    }

    /// <summary>
    /// Issues a list of statements in as few round trips as the provider allows.
    /// </summary>
    /// <remarks>
    /// Providers that cannot batch report <see cref="ConnectionAndTransactionHolder.CanCreateBatch" />
    /// as <see langword="false" /> (the <see cref="DbConnection" /> default) and get exactly the
    /// behaviour they had before batching existed: one command per statement.
    /// </remarks>
    private ValueTask ExecuteStatements(
        ConnectionAndTransactionHolder conn,
        List<SqlStatement> statements,
        CancellationToken cancellationToken)
    {
        return ExecuteStatements(conn, statements, affected: null, cancellationToken);
    }

    /// <param name="conn">The unit of work.</param>
    /// <param name="statements">The statements.</param>
    /// <param name="affected">
    /// Where each statement's count of changed rows goes, index-aligned with
    /// <paramref name="statements" />; <see langword="null" /> when nobody asks.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask ExecuteStatements(
        ConnectionAndTransactionHolder conn,
        List<SqlStatement> statements,
        int[]? affected,
        CancellationToken cancellationToken)
    {
        if (!conn.CanCreateBatch)
        {
            await ExecuteStatementsIndividually(conn, statements, 0, statements.Count, affected, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Callers can hand this an unbounded list — misfire recovery runs with no limit when
        // maxMisfiresToHandleAtATime is -1 — so cap how much goes into one batch rather than handing
        // the provider an arbitrarily large one.
        for (var offset = 0; offset < statements.Count; offset += MaxStatementsPerBatch)
        {
            var length = Math.Min(MaxStatementsPerBatch, statements.Count - offset);
            await ExecuteStatementBatch(conn, statements, offset, length, affected, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Statements put into a single <see cref="DbBatch" />. Keeps one batch's size — and the amount
    /// re-run individually if it fails — bounded.
    /// </summary>
    private const int MaxStatementsPerBatch = 100;

    private async ValueTask ExecuteStatementBatch(
        ConnectionAndTransactionHolder conn,
        List<SqlStatement> statements,
        int offset,
        int length,
        int[]? affected,
        CancellationToken cancellationToken)
    {
        try
        {
            // Providers are not required to implement DbBatchCommand.CreateParameter, so keep one
            // throwaway command around to mint parameter instances for those that do not. Asked of the
            // connection rather than of the provider, because a driver reached through a factory or a
            // data source describes no command type for the provider to construct one from.
            using var parameterFactory = conn.Connection.CreateCommand();
            using var batch = CreateStatementBatch(conn, parameterFactory, statements, offset, length);

            int total = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected is not null)
            {
                CopyRecordsAffected(batch, total, affected, offset);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException && !TransientErrorDetector.IsTransient(e))
        {
            // A batch fails as a unit, which would let one bad statement block the whole pass. Retry
            // statement by statement so the others still get through, and so the exception that
            // surfaces names the statement that actually failed.
            //
            // Not for a transient failure, though. The caller's retry is the answer to those, and it
            // only recognises them from the exception it is handed: replaying against a connection that
            // just dropped — or a transaction the server has already doomed, which is what Postgres does
            // to every statement after the first error — surfaces some later, unrecognisable failure
            // instead, and a retryable operation stops being retried.
            logger.BatchedStatementExecutionFailed(length, e);
            await ExecuteStatementsIndividually(conn, statements, offset, length, affected, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Copies what a batch changed into <paramref name="affected" /> from <paramref name="offset" />: one
    /// row each when the total says every statement changed its row, whether or not the provider says so
    /// per command, and each command's own count otherwise.
    /// </summary>
    private static void CopyRecordsAffected(DbBatch batch, int total, int[] affected, int offset)
    {
        int length = batch.BatchCommands.Count;
        if (total == length)
        {
            Array.Fill(affected, 1, offset, length);
            return;
        }

        for (int i = 0; i < length; i++)
        {
            affected[offset + i] = batch.BatchCommands[i].RecordsAffected;
        }
    }

    /// <summary>
    /// A <see cref="DbBatch" /> of <paramref name="length" /> statements from <paramref name="offset" />,
    /// enlisted in the unit of work.
    /// </summary>
    /// <param name="conn">The unit of work.</param>
    /// <param name="parameterFactory">
    /// A command to mint parameters with, for a provider whose batch commands do not.
    /// </param>
    /// <param name="statements">The statements.</param>
    /// <param name="offset">The first statement to add.</param>
    /// <param name="length">How many to add.</param>
    private DbBatch CreateStatementBatch(
        ConnectionAndTransactionHolder conn,
        DbCommand parameterFactory,
        List<SqlStatement> statements,
        int offset,
        int length)
    {
        DbBatch batch = conn.CreateBatch();

        // A batch is not prepared through AdoUtil, so the configured command timeout has to be applied
        // here as well; otherwise this one round-trip would be the only statement the store issues that
        // can outlive it.
        if (adoUtil.CommandTimeoutSeconds is { } timeoutSeconds)
        {
            batch.Timeout = timeoutSeconds;
        }

        for (var i = offset; i < offset + length; i++)
        {
            var statement = statements[i];
            var batchCommand = batch.CreateBatchCommand();
            // A batch command never passes through PrepareCommand, so the driver's parameter spelling has
            // to be applied to its text here.
            batchCommand.CommandText = adoUtil.RewriteParameterNames(statement.Sql);
            foreach (var parameter in statement.Parameters)
            {
                adoUtil.AddCommandParameter(batchCommand, parameterFactory, parameter.Name, parameter.Value, parameter.DataType);
            }

            batch.BatchCommands.Add(batchCommand);
        }

        return batch;
    }

    private async ValueTask ExecuteStatementsIndividually(
        ConnectionAndTransactionHolder conn,
        List<SqlStatement> statements,
        int offset,
        int length,
        int[]? affected,
        CancellationToken cancellationToken)
    {
        for (var i = offset; i < offset + length; i++)
        {
            var statement = statements[i];
            using var cmd = PrepareCommand(conn, statement.Sql);
            foreach (var parameter in statement.Parameters)
            {
                AddCommandParameter(cmd, parameter.Name, parameter.Value, parameter.DataType);
            }

            int changed = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected is not null)
            {
                affected[i] = changed;
            }
        }
    }
}
