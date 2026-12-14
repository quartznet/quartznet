using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.Matchers;
using Quartz.Impl.Triggers;
using Quartz.Logging;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Impl.AdoJobStore;

public partial class StdAdoDelegate
{
    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerStatesFromOtherStates(
        ConnectionAndTransactionHolder conn,
        string newState,
        string oldState1,
        string oldState2,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerStatesFromOtherStates));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "oldState1", oldState1);
        AddCommandParameter(cmd, "oldState2", oldState2);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerKey>> SelectMisfiredTriggers(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectMisfiredTriggers));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = new List<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string triggerName = rs.GetString(ColumnTriggerName)!;
            string groupName = rs.GetString(ColumnTriggerGroup)!;
            list.Add(new TriggerKey(triggerName, groupName));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerKey>> SelectTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggersInState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", state);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = new List<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerKey>> HasMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectMisfiredTriggersInState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        AddCommandParameter(cmd, "state", state);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = new List<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string triggerName = rs.GetString(ColumnTriggerName)!;
            string groupName = rs.GetString(ColumnTriggerGroup)!;
            list.Add(new TriggerKey(triggerName, groupName));
        }

        return list;
    }

    /// <inheritdoc />
    async Task<List<TriggerKey>> INextVersionDelegate.SelectMisfiredTriggersOfJobInState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        string state,
        DateTimeOffset ts,
        CancellationToken cancellationToken)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectMisfiredTriggersOfJobInState));

        // In the order the statement names them, for a provider that binds by position.
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        AddCommandParameter(cmd, "state", state);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = new List<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string triggerName = rs.GetString(ColumnTriggerName)!;
            string groupName = rs.GetString(ColumnTriggerGroup)!;
            list.Add(new TriggerKey(triggerName, groupName));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<bool> HasMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state1,
        DateTimeOffset ts,
        int count,
        ICollection<TriggerKey> resultList,
        CancellationToken cancellationToken = default)
    {
        // always take one more than count so that hasReachedLimit will work properly
        var sql = ReplaceTablePrefix(GetSelectNextMisfiredTriggersInStateToAcquireSql(count != -1 ? count + 1 : count));
        using var cmd = PrepareCommand(conn, sql);
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        AddCommandParameter(cmd, "state1", state1);

        DbDataReader rs;
        using (rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            bool hasReachedLimit = false;
            while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false) && !hasReachedLimit)
            {
                if (resultList.Count == count)
                {
                    hasReachedLimit = true;
                }
                else
                {
                    string triggerName = rs.GetString(ColumnTriggerName)!;
                    string groupName = rs.GetString(ColumnTriggerGroup)!;
                    resultList.Add(new TriggerKey(triggerName, groupName));
                }
            }

            return hasReachedLimit;
        }
    }

    protected virtual string GetSelectNextMisfiredTriggersInStateToAcquireSql(int count)
    {
        // by default we don't support limits, this is db specific
        return SqlSelectHasMisfiredTriggersInState;
    }

    /// <inheritdoc />
    public virtual async Task<int> CountMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state1,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(GetCountMisfiredTriggersInStateSql()));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        AddCommandParameter(cmd, "state1", state1);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerKey>> SelectMisfiredTriggersInGroupInState(
        ConnectionAndTransactionHolder conn,
        string groupName,
        string state,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectMisfiredTriggersInGroupInState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(ts));
        AddCommandParameter(cmd, "triggerGroup", groupName);
        AddCommandParameter(cmd, "state", state);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TriggerKey> list = new List<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string triggerName = rs.GetString(ColumnTriggerName)!;
            list.Add(new TriggerKey(triggerName, groupName));
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForRecoveringJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        List<IOperableTrigger> triggers = new List<IOperableTrigger>();
        List<FiredTriggerRecord> triggerData = new List<FiredTriggerRecord>();
        List<TriggerKey> keys = new List<TriggerKey>();

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectInstancesRecoverableFiredTriggers)))
        {
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "instanceName", instanceId);
            AddCommandParameter(cmd, "requestsRecovery", GetDbBooleanValue(true));

            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                long dumId = SystemTime.UtcNow().Ticks;

                while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    string jobName = rs.GetString(ColumnJobName)!;
                    string jobGroup = rs.GetString(ColumnJobGroup)!;
                    string trigName = rs.GetString(ColumnTriggerName)!;
                    string trigGroup = rs.GetString(ColumnTriggerGroup)!;
                    int priority = Convert.ToInt32(rs[ColumnPriority], CultureInfo.InvariantCulture);
                    DateTimeOffset firedTime = GetDateTimeFromDbValue(rs[ColumnFiredTime]) ?? DateTimeOffset.MinValue;
                    DateTimeOffset scheduledTime = GetDateTimeFromDbValue(rs[ColumnScheduledTime]) ?? DateTimeOffset.MinValue;
                    SimpleTriggerImpl rcvryTrig = new SimpleTriggerImpl("recover_" + instanceId + "_" + Convert.ToString(dumId++, CultureInfo.InvariantCulture),
                        SchedulerConstants.DefaultRecoveryGroup, scheduledTime);
                    rcvryTrig.JobName = jobName;
                    rcvryTrig.JobGroup = jobGroup;
                    rcvryTrig.Priority = priority;
                    rcvryTrig.MisfireInstruction = MisfireInstruction.IgnoreMisfirePolicy;

                    var dataHolder = new FiredTriggerRecord
                    {
                        ScheduleTimestamp = scheduledTime,
                        FireTimestamp = firedTime
                    };

                    triggerData.Add(dataHolder);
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
            FiredTriggerRecord dataHolder = triggerData[i];

            // load job data map and transfer information
            JobDataMap jd = await SelectTriggerJobDataMap(conn, key, cancellationToken).ConfigureAwait(false);

            // A replay of a replay keeps the original firing's markers, as cluster recovery's does.
            if (!RecoveryMarkers.ReplaysARecovery(key, jd))
            {
                jd.Put(SchedulerConstants.FailedJobOriginalTriggerName, key.Name);
                jd.Put(SchedulerConstants.FailedJobOriginalTriggerGroup, key.Group);
                jd.Put(SchedulerConstants.FailedJobOriginalTriggerFiretime, Convert.ToString(dataHolder.FireTimestamp, CultureInfo.InvariantCulture)!);
                jd.Put(SchedulerConstants.FailedJobOriginalTriggerScheduledFiretime, Convert.ToString(dataHolder.ScheduleTimestamp, CultureInfo.InvariantCulture)!);
            }

            trigger.JobDataMap = jd;

            // The replay is limited as the firing it stands in for was (#4081). 3.x writes no group to
            // FIRED_TRIGGERS, so it is read from the original trigger, as the job data map is.
            if (HasExecutionGroupColumn && trigger is INextVersionTrigger nextVersionTrigger)
            {
                nextVersionTrigger.ExecutionGroup = await ReadTriggerExecutionGroup(conn, key, cancellationToken).ConfigureAwait(false);
            }
        }

        return triggers;
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteFiredTriggers));
        AddCommandParameter(cmd, "schedulerName", schedName);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        string instanceName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteInstancesFiredTriggers));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "instanceName", instanceName);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteFiredTriggersForTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteFiredTriggersForJob));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<bool> IsJobCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        string jobName,
        string jobGroup,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectCountExecutingFiredTriggersOfJob));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobName", jobName);
        AddCommandParameter(cmd, "jobGroup", jobGroup);
        AddCommandParameter(cmd, "executingState", AdoConstants.StateExecuting);

        object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    /// <inheritdoc />
    public virtual async Task<bool> IsTriggerCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        string triggerName,
        string triggerGroup,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectCountExecutingFiredTriggersOfTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerName);
        AddCommandParameter(cmd, "triggerGroup", triggerGroup);
        AddCommandParameter(cmd, "executingState", AdoConstants.StateExecuting);

        object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    // Cached INSERT template with the probed optional columns injected, along with the flag values
    // it was built for. Optional-column probing normally completes before the first insert, but a
    // probe deferred by a transient DB failure can flip HasExecutionGroupColumn/HasPreferredNodeColumn
    // from false to true AFTER an early insert already ran — so the cache is keyed on those flags and
    // rebuilt when they change, never serving a template that omits a now-present column. (Trigger
    // inserts run under the TRIGGER_ACCESS lock, so these fields are not accessed concurrently.)
    private string? cachedInsertTriggerSql;
    private bool cachedInsertHadExecutionGroup;
    private bool cachedInsertHadPreferredNode;

    private string GetInsertTriggerSql()
    {
        if (cachedInsertTriggerSql is null
            || cachedInsertHadExecutionGroup != HasExecutionGroupColumn
            || cachedInsertHadPreferredNode != HasPreferredNodeColumn)
        {
            cachedInsertHadExecutionGroup = HasExecutionGroupColumn;
            cachedInsertHadPreferredNode = HasPreferredNodeColumn;
            cachedInsertTriggerSql = BuildInsertTriggerSql();
        }

        return cachedInsertTriggerSql;
    }

    // Injects the optional EXECUTION_GROUP / PREFERRED_NODE columns into the base INSERT. Each
    // replace targets the *current* last column so they chain correctly.
    private string BuildInsertTriggerSql()
    {
        string insertSql = SqlInsertTrigger;
        string lastColumn = ColumnPriority;
        string lastParam = "@triggerPriority";
        if (HasExecutionGroupColumn)
        {
            insertSql = insertSql
                .Replace($"{lastColumn})", $"{lastColumn}, {ColumnExecutionGroup})")
                .Replace($"{lastParam})", $"{lastParam}, @triggerExecutionGroup)");
            lastColumn = ColumnExecutionGroup;
            lastParam = "@triggerExecutionGroup";
        }
        if (HasPreferredNodeColumn)
        {
            insertSql = insertSql
                .Replace($"{lastColumn})", $"{lastColumn}, {ColumnPreferredNode}, {ColumnPreferredNodeAuto})")
                .Replace($"{lastParam})", $"{lastParam}, @triggerPreferredNode, @triggerPreferredNodeAuto)");
        }

        return insertSql;
    }

    /// <inheritdoc />
    public virtual async Task<int> InsertTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        var jobData = SerializeJobData(trigger.JobDataMap);

        // Reuse the cached column-injected INSERT template (rebuilt only if the probed optional-column
        // flags changed since it was built); ReplaceTablePrefix still runs per call, as for every
        // other statement.
        string insertSql = GetInsertTriggerSql();

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(insertSql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
        AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        AddCommandParameter(cmd, "triggerJobName", trigger.JobKey.Name);
        AddCommandParameter(cmd, "triggerJobGroup", trigger.JobKey.Group);
        AddCommandParameter(cmd, "triggerDescription", trigger.Description);
        AddCommandParameter(cmd, "triggerNextFireTime", GetDbDateTimeValue(trigger.GetNextFireTimeUtc()));
        AddCommandParameter(cmd, "triggerPreviousFireTime", GetDbDateTimeValue(trigger.GetPreviousFireTimeUtc()));
        AddCommandParameter(cmd, "triggerState", state);

        var tDel = FindTriggerPersistenceDelegate(trigger);
        string type = TriggerTypeBlob;
        if (tDel != null)
        {
            type = tDel.GetHandledTriggerTypeDiscriminator();
        }

        AddCommandParameter(cmd, "triggerType", type);
        AddCommandParameter(cmd, "triggerStartTime", GetDbDateTimeValue(trigger.StartTimeUtc));
        AddCommandParameter(cmd, "triggerEndTime", GetDbDateTimeValue(trigger.EndTimeUtc));
        AddCommandParameter(cmd, "triggerCalendarName", trigger.CalendarName);
        AddCommandParameter(cmd, "triggerMisfireInstruction", trigger.MisfireInstruction);
        AddCommandParameter(cmd, "triggerJobJobDataMap", jobData, DbProvider.Metadata.DbBinaryType);

        AddCommandParameter(cmd, "triggerPriority", trigger.Priority);

        if (HasExecutionGroupColumn)
        {
            string? execGroup = (trigger as INextVersionTrigger)?.ExecutionGroup;
            AddCommandParameter(cmd, "triggerExecutionGroup", (object?) execGroup ?? DBNull.Value);
        }
        if (HasPreferredNodeColumn)
        {
            var nvtPrefNode = trigger as INextVersionTrigger;
            string? prefNode = nvtPrefNode?.PreferredNode;
            AddCommandParameter(cmd, "triggerPreferredNode", (object?) prefNode ?? DBNull.Value);
            AddCommandParameter(cmd, "triggerPreferredNodeAuto", GetDbBooleanValue(prefNode != null && nvtPrefNode!.IsPreferredNodeAuto));
        }

        int insertResult = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (tDel == null)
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
    public virtual async Task<int> InsertBlobTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlInsertBlobTrigger));
        // update the blob
        byte[]? buf = SerializeObject(trigger);
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
        AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        AddCommandParameter(cmd, "blob", buf, DbProvider.Metadata.DbBinaryType);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        var existingType = await SelectTriggerType(conn, trigger.Key, cancellationToken).ConfigureAwait(false);

        // No need to continue if the trigger type is not found - there's nothing to update.
        if (existingType == null) return 0;

        // save some clock cycles by unnecessarily writing job data blob ...
        var updateJobData = trigger.JobDataMap.Dirty;
        var jobData = updateJobData ? SerializeJobData(trigger.JobDataMap) : null;

        var sqlUpdate = updateJobData ? SqlUpdateTrigger : SqlUpdateTriggerSkipData;
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sqlUpdate));

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerJobName", trigger.JobKey.Name);
        AddCommandParameter(cmd, "triggerJobGroup", trigger.JobKey.Group);
        AddCommandParameter(cmd, "triggerDescription", trigger.Description);
        AddCommandParameter(cmd, "triggerNextFireTime", GetDbDateTimeValue(trigger.GetNextFireTimeUtc()));
        AddCommandParameter(cmd, "triggerPreviousFireTime", GetDbDateTimeValue(trigger.GetPreviousFireTimeUtc()));

        AddCommandParameter(cmd, "triggerState", state);

        var tDel = FindTriggerPersistenceDelegate(trigger);

        string type = TriggerTypeBlob;
        if (tDel != null)
        {
            type = tDel.GetHandledTriggerTypeDiscriminator();
        }

        AddCommandParameter(cmd, "triggerType", type);

        AddCommandParameter(cmd, "triggerStartTime", GetDbDateTimeValue(trigger.StartTimeUtc));
        AddCommandParameter(cmd, "triggerEndTime", GetDbDateTimeValue(trigger.EndTimeUtc));
        AddCommandParameter(cmd, "triggerCalendarName", trigger.CalendarName);
        AddCommandParameter(cmd, "triggerMisfireInstruction", trigger.MisfireInstruction);
        AddCommandParameter(cmd, "triggerPriority", trigger.Priority);

        const string JobDataMapParameter = "triggerJobJobDataMap";
        if (updateJobData)
        {
            AddCommandParameter(cmd, JobDataMapParameter, jobData, DbProvider.Metadata.DbBinaryType);
            AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
            AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        }
        else
        {
            AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
            AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        }

        var updateResult = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        // Update execution group and preferred node in separate statements (columns are optional)
        if (HasExecutionGroupColumn)
        {
            await UpdateTriggerExecutionGroup(conn, trigger, cancellationToken).ConfigureAwait(false);
        }
        // Only write PREFERRED_NODE when it was actually changed on this instance (user
        // setter, builder, deserialization, or auto-pin claim). Triggers on the fire path
        // carry the value loaded at acquire time — blindly writing it back would clobber
        // concurrent updates (ClusterRecover's failover reset, UpdateTriggerDetails re-pins).
        if (HasPreferredNodeColumn && trigger is INextVersionTrigger { PreferredNodeDirty: true })
        {
            await UpdateTriggerPreferredNode(conn, trigger, cancellationToken).ConfigureAwait(false);
        }

        if (type == existingType)
        {
            if (tDel == null)
            {
                await UpdateBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await tDel.UpdateExtendedTriggerProperties(conn, trigger, state, jobDetail, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var existingDel = FindTriggerPersistenceDelegate(existingType);

            if (existingDel == null)
            {
                await DeleteBlobTrigger(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await existingDel.DeleteExtendedTriggerProperties(conn, trigger.Key, cancellationToken).ConfigureAwait(false);
            }

            if (tDel == null)
            {
                await InsertBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await tDel.InsertExtendedTriggerProperties(conn, trigger, state, jobDetail, cancellationToken).ConfigureAwait(false);
            }
        }

        return updateResult;
    }

    /// <inheritdoc />
    Task<string?> INextVersionDelegate.SelectTriggerExecutionGroup(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        return HasExecutionGroupColumn
            ? ReadTriggerExecutionGroup(conn, triggerKey, cancellationToken)
            : Task.FromResult<string?>(null);
    }

    /// <inheritdoc />
    async Task<string?> INextVersionDelegate.SelectSharedExecutionGroup(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        // Without the column no group is stored, so none is shared, and the manual firing's own row could
        // not keep one either.
        if (!HasExecutionGroupColumn)
        {
            return null;
        }

        using DbCommand cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectExecutionGroupsOfJob));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);

        using DbDataReader rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        string? shared = null;
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // As SelectTrigger gives the column to the trigger it loads: a blank name is no group, and a
            // name is trimmed.
            string? group = AbstractTrigger.NormalizeExecutionGroup(rs.IsDBNull(0) ? null : rs.GetString(0));
            if (!Core.ManualFiringExecutionGroup.Shares(ref shared, group))
            {
                return null;
            }
        }

        return shared;
    }

    private async Task<string?> ReadTriggerExecutionGroup(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerExecutionGroup));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result == null || result == DBNull.Value ? null : (string) result;
    }

    private async Task UpdateTriggerExecutionGroup(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerExecutionGroup));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
        AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        string? execGroup = (trigger as INextVersionTrigger)?.ExecutionGroup;
        AddCommandParameter(cmd, "triggerExecutionGroup", (object?) execGroup ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool HasPreferredNodeColumn { get; private set; }

    /// <inheritdoc />
    public virtual async Task<bool> SupportsPreferredNodeColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlProbePreferredNodeColumn));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            HasPreferredNodeColumn = true;
            return true;
        }
        catch (Exception ex)
        {
            logger.DebugException("Probe for PREFERRED_NODE column failed", ex);
            HasPreferredNodeColumn = false;
            return false;
        }
    }

    /// <inheritdoc />
    public virtual async Task VerifyTriggersTableReachable(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        // Intentionally not wrapped in try/catch — a failure signals connectivity/transient
        // trouble, which must propagate so column probing is not latched as "column missing".
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlProbeTriggersTableReachable));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string? PreferredNode, bool Auto)> ReadTriggerPreferredNode(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerPreferredNode));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (null, false);
        }

        int nodeOrdinal = rs.GetOrdinal(ColumnPreferredNode);
        string? preferredNode = rs.IsDBNull(nodeOrdinal) ? null : rs.GetString(nodeOrdinal);
        int autoOrdinal = rs.GetOrdinal(ColumnPreferredNodeAuto);
        bool auto = !rs.IsDBNull(autoOrdinal) && GetBooleanFromDbValue(rs.GetValue(autoOrdinal));
        return (preferredNode, auto);
    }

    private Task UpdateTriggerPreferredNode(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        var nvt = trigger as INextVersionTrigger;
        return UpdateTriggerPreferredNode(conn, trigger.Key, nvt?.PreferredNode, nvt?.IsPreferredNodeAuto ?? false, cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task UpdateTriggerPreferredNode(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string? preferredNode,
        bool preferredNodeAuto,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerPreferredNode));
        // Parameters are added in SQL token order for providers with positional binding
        AddCommandParameter(cmd, "triggerPreferredNode", (object?) preferredNode ?? DBNull.Value);
        AddCommandParameter(cmd, "triggerPreferredNodeAuto", GetDbBooleanValue(preferredNode != null && preferredNodeAuto));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerPreferredNodeConditional(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string preferredNode,
        bool preferredNodeAuto,
        string expectedPreferredNode,
        bool expectedPreferredNodeAuto,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerPreferredNodeConditional));
        // Parameters are added in SQL token order for providers with positional binding
        AddCommandParameter(cmd, "triggerPreferredNode", preferredNode);
        AddCommandParameter(cmd, "triggerPreferredNodeAuto", GetDbBooleanValue(preferredNodeAuto));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "expectedPreferredNode", expectedPreferredNode);
        AddCommandParameter(cmd, "expectedPreferredNodeAuto", GetDbBooleanValue(expectedPreferredNodeAuto));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> RepinTriggersFromDeadNode(
        ConnectionAndTransactionHolder conn,
        string oldPreferredNode,
        string newPreferredNode,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlRepinTriggersFromDeadNode));
        // Parameters are added in SQL token order for providers with positional binding.
        // Only auto-claimed pins are released; the reset value ("*") is not itself auto-claimed.
        AddCommandParameter(cmd, "newPreferredNode", newPreferredNode);
        AddCommandParameter(cmd, "newPreferredNodeAuto", GetDbBooleanValue(false));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "oldPreferredNode", oldPreferredNode);
        AddCommandParameter(cmd, "oldPreferredNodeAuto", GetDbBooleanValue(true));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<List<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        DateTimeOffset noEarlierThan,
        int maxCount,
        Dictionary<string, int?>? executionLimits,
        string? instanceId,
        long liveNodeCutoff,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            maxCount = 1;
        }

        bool hasExecGroup = HasExecutionGroupColumn;
        bool hasPrefNode = HasPreferredNodeColumn && instanceId != null;

        // No over-fetch for execution limits: a row of a group at its limit is returned flagged and counts
        // toward maxCount, and the store reads past it (#3928). Reading four times the count here only hid
        // the problem until the saturated rows outnumbered it.
        string sql;
        if (hasPrefNode && hasExecGroup)
        {
            sql = GetSelectNextTriggerToAcquireWithPreferredNodeSql(maxCount);
        }
        else if (hasPrefNode)
        {
            sql = GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql(maxCount);
        }
        else if (hasExecGroup)
        {
            sql = GetSelectNextTriggerToAcquireWithExecutionGroupSql(maxCount);
        }
        else
        {
            sql = GetSelectNextTriggerToAcquireSql(maxCount);
        }

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        List<TriggerAcquireResult> nextTriggers = new();

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", StateWaiting);
        AddCommandParameter(cmd, "noLaterThan", GetDbDateTimeValue(noLaterThan));
        AddCommandParameter(cmd, "noEarlierThan", GetDbDateTimeValue(noEarlierThan));

        if (hasPrefNode)
        {
            AddCommandParameter(cmd, "instanceId", instanceId!);
            AddCommandParameter(cmd, "autoPinSentinel", StdAdoConstants.AutoPinSentinel);
            AddCommandParameter(cmd, "liveNodeCutoff", liveNodeCutoff);
        }

        // Create a working copy to decrement during iteration
        Dictionary<string, int?>? limitsWorkingCopy = executionLimits != null
            ? new Dictionary<string, int?>(executionLimits, StringComparer.Ordinal)
            : null;

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        int nonConcurrentOrdinal = NonConcurrentOrdinal(rs);

        // Only EXECUTION_GROUP is projected as an optional column; PREFERRED_NODE is filtered
        // in the WHERE clause and never read back here.
        int execGroupOrdinal = -1;
        bool hasFirstRow = await rs.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (hasFirstRow && hasExecGroup)
        {
            execGroupOrdinal = rs.GetOrdinal(ColumnExecutionGroup);
        }

        var shouldStop = false;
        for (bool hasRow = hasFirstRow; hasRow; hasRow = await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (shouldStop)
            {
                cmd.Cancel();
                break;
            }

            if (nextTriggers.Count < maxCount)
            {
                string? executionGroup = null;
                if (execGroupOrdinal >= 0)
                {
                    executionGroup = rs.IsDBNull(execGroupOrdinal) ? null : rs.GetString(execGroupOrdinal);
                }

                // A row whose group has no slot left is returned flagged rather than dropped: the statement
                // limited the rows it returns, so a row dropped here would be one the store never learns it
                // read, and could not read past (#3928). It counts toward the row cap for the same reason - it
                // is a row this read returned.
                bool executionGroupAtLimit = limitsWorkingCopy != null && !ExecutionLimits.CheckExecutionLimits(executionGroup, limitsWorkingCopy);

                var result = new TriggerAcquireResult(
                    (string) rs[ColumnTriggerName],
                    (string) rs[ColumnTriggerGroup],
                    (string) rs[ColumnJobClass],
                    executionGroup)
                {
                    ConcurrentExecutionDisallowed = ReadNonConcurrent(rs, nonConcurrentOrdinal),
                    ExecutionGroupAtLimit = executionGroupAtLimit,
                };
                nextTriggers.Add(result);
            }
            else
            {
                shouldStop = true;
            }
        }

        return nextTriggers;
    }

    protected virtual string GetSelectNextTriggerToAcquireWithPreferredNodeSql(int maxCount)
    {
        // by default we don't support limits, this is db specific
        return SqlSelectNextTriggerToAcquireWithPreferredNode;
    }

    protected virtual string GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql(int maxCount)
    {
        // by default we don't support limits, this is db specific
        return SqlSelectNextTriggerToAcquireWithPreferredNodeOnly;
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateBlobTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateBlobTrigger));
        // update the blob
        byte[]? os = SerializeObject(trigger);

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "blob", os, DbProvider.Metadata.DbBinaryType);
        AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
        AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string state,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", state);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerStateFromOtherStates(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newState,
        string oldState1,
        string oldState2,
        string oldState3,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerStateFromStates));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "oldState1", oldState1);
        AddCommandParameter(cmd, "oldState2", oldState2);
        AddCommandParameter(cmd, "oldState3", oldState3);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerGroupStateFromOtherStates(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        string newState,
        string oldState1,
        string oldState2,
        string oldState3,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlUpdateTriggerGroupStateFromStatesEquals, SqlUpdateTriggerGroupStateFromStates);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "groupName", parameter);
        AddCommandParameter(cmd, "oldState1", oldState1);
        AddCommandParameter(cmd, "oldState2", oldState2);
        AddCommandParameter(cmd, "oldState3", oldState3);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerStateFromOtherState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newState,
        string oldState,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerStateFromState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "oldState", oldState);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> UpdateTriggerStateFromOtherStateWithNextFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newState,
        string oldState,
        DateTimeOffset nextFireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateTriggerStateFromStateWithNextFireTime));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "oldState", oldState);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(nextFireTime));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerGroupStateFromOtherState(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        string newState,
        string oldState,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlUpdateTriggerGroupStateFromStateEquals, SqlUpdateTriggerGroupStateFromState);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "newState", newState);
        AddCommandParameter(cmd, "triggerGroup", parameter);
        AddCommandParameter(cmd, "oldState", oldState);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerStatesForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        string state,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateJobTriggerStates));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", state);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> UpdateTriggerStatesForJobFromOtherState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        string state,
        string oldState,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateJobTriggerStatesFromOtherState));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", state);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);
        AddCommandParameter(cmd, "oldState", oldState);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteBlobTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteBlobTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        await DeleteTriggerExtension(conn, triggerKey, cancellationToken).ConfigureAwait(false);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    protected virtual async Task DeleteTriggerExtension(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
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

    /// <inheritdoc />
    public virtual async Task<IOperableTrigger?> SelectTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        string jobName;
        string jobGroup;
        string? description;
        string triggerType;
        string? calendarName;
        int misFireInstr;
        int priority;

        IDictionary? map;

        DateTimeOffset? nextFireTimeUtc;
        DateTimeOffset? previousFireTimeUtc;
        DateTimeOffset startTimeUtc;
        DateTimeOffset? endTimeUtc;

        ITriggerPersistenceDelegate? tDel = null;
        TriggerPropertyBundle? triggerProps = null;

        var selectSql = HasMisfireOriginalFireTimeColumn
            ? SqlSelectTriggerWithMisfireOrigFireTime
            : SqlSelectTrigger;

        DateTimeOffset? misfireOrigFireTime = null;

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(selectSql)))
        {
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "triggerName", triggerKey.Name);
            AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                jobName = rs.GetString(ColumnJobName)!;
                jobGroup = rs.GetString(ColumnJobGroup)!;
                description = rs.GetString(ColumnDescription);
                triggerType = rs.GetString(ColumnTriggerType)!;
                calendarName = rs.GetString(ColumnCalendarName);
                misFireInstr = rs.GetInt32(ColumnMifireInstruction);
                priority = rs.GetInt32(ColumnPriority);

                map = await ReadMapFromReader(rs, 11).ConfigureAwait(false);

                nextFireTimeUtc = GetDateTimeFromDbValue(rs[ColumnNextFireTime]);
                previousFireTimeUtc = GetDateTimeFromDbValue(rs[ColumnPreviousFireTime]);
                startTimeUtc = GetDateTimeFromDbValue(rs[ColumnStartTime]) ?? DateTimeOffset.MinValue;
                endTimeUtc = GetDateTimeFromDbValue(rs[ColumnEndTime]);

                // The fast path: SIMPLE and CRON come back with their type row joined. A type row the join did not
                // find reads as nulls, and is left to the read of the row from its own table, which says whose row is
                // missing, as for every other type (#4603).
                if ((triggerType.Equals(TriggerTypeCron) || triggerType.Equals(TriggerTypeSimple)) && HasJoinedTypeRow(rs, triggerType))
                {
                    tDel = FindTriggerPersistenceDelegate(triggerType);
                    triggerProps = tDel!.ReadTriggerPropertyBundle(rs);
                }

                if (HasMisfireOriginalFireTimeColumn)
                {
                    misfireOrigFireTime = GetDateTimeFromDbValue(rs[ColumnMisfireOriginalFireTime]);
                }
            }
        }

        IOperableTrigger? trigger = null;
        if (triggerType.Equals(TriggerTypeBlob))
        {
            using (var cmd2 = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectBlobTrigger)))
            {
                AddCommandParameter(cmd2, "schedulerName", schedName);
                AddCommandParameter(cmd2, "triggerName", triggerKey.Name);
                AddCommandParameter(cmd2, "triggerGroup", triggerKey.Group);
                using var rs2 = await cmd2.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
                if (await rs2.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    trigger = await GetObjectFromBlob<IOperableTrigger>(rs2, 0, cancellationToken).ConfigureAwait(false);
                }
            }

            if (trigger is null)
            {
                if (await IsTriggerStillPresent(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                {
                    throw TypeRowMissing(triggerKey, triggerType);
                }

                // Deleted between the two reads, as below
                return null;
            }

            trigger.MisfireInstruction = misFireInstr;
            trigger.SetNextFireTimeUtc(nextFireTimeUtc);
            trigger.SetPreviousFireTimeUtc(previousFireTimeUtc);

            if (misfireOrigFireTime.HasValue && trigger is AbstractTrigger at)
            {
                at.MisfiredFromFireTimeUtc = misfireOrigFireTime;
            }
        }
        else
        {
            if (triggerProps is null)
            {
                // fast path didn't succeed
                tDel ??= FindTriggerPersistenceDelegate(triggerType);

                if (tDel == null)
                {
                    throw new JobPersistenceException("No TriggerPersistenceDelegate for trigger discriminator type: " + triggerType);
                }

                try
                {
                    triggerProps = await tDel.LoadExtendedTriggerProperties(conn, triggerKey, cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidOperationException e)
                {
                    if (await IsTriggerStillPresent(conn, triggerKey, cancellationToken).ConfigureAwait(false))
                    {
                        throw TypeRowMissing(triggerKey, triggerType, e);
                    }

                    // QTZ-386 Trigger has been deleted
                    return null;
                }
            }

            TriggerBuilder tb = TriggerBuilder.Create()
                .WithDescription(description)
                .WithPriority(priority)
                .StartAt(startTimeUtc)
                .EndAt(endTimeUtc)
                .WithIdentity(triggerKey)
                .ModifiedByCalendar(calendarName)
                .WithSchedule(triggerProps.ScheduleBuilder)
                .ForJob(new JobKey(jobName, jobGroup));

            if (map != null)
            {
                bool clearDirtyFlag = !map.Contains(SchedulerConstants.ForceJobDataMapDirty);
                tb.UsingJobData(new JobDataMap(map));
                if (clearDirtyFlag)
                {
                    tb.ClearDirty();
                }
            }

            trigger = (IOperableTrigger) tb.Build();

            trigger.MisfireInstruction = misFireInstr;
            trigger.SetNextFireTimeUtc(nextFireTimeUtc);
            trigger.SetPreviousFireTimeUtc(previousFireTimeUtc);

            if (misfireOrigFireTime.HasValue && trigger is AbstractTrigger at)
            {
                at.MisfiredFromFireTimeUtc = misfireOrigFireTime;
            }

            SetTriggerStateProperties(trigger, triggerProps);
        }

        // Read execution group and preferred node from SQL when columns exist. When a column
        // is absent, leave any blob-deserialized value intact: the guarded write/acquisition
        // paths ignore it, and scrubbing it here would permanently erase it from the blob on
        // the next re-serialization (fire path rewrites the blob).
        if (trigger is INextVersionTrigger nvTrigger)
        {
            if (HasExecutionGroupColumn)
            {
                nvTrigger.ExecutionGroup = await ReadTriggerExecutionGroup(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            }

            if (HasPreferredNodeColumn)
            {
                // Populating from the trigger's own row — not a change, must not mark dirty
                var (preferredNode, preferredNodeAuto) = await ReadTriggerPreferredNode(conn, triggerKey, cancellationToken).ConfigureAwait(false);
                nvTrigger.SetPreferredNodeRaw(preferredNode, preferredNodeAuto, markDirty: false);
            }
        }

        return trigger;
    }

    private async Task<bool> IsTriggerStillPresent(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await rs.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the fast-path statement found the SIMPLE or CRON row of the trigger it read: a column that type's
    /// table never leaves null reads null where the join found no row.
    /// </summary>
    private static bool HasJoinedTypeRow(DbDataReader rs, string triggerType)
        => rs[triggerType == TriggerTypeSimple ? ColumnRepeatCount : ColumnCronExpression] is not (null or DBNull);

    /// <summary>
    /// The failure of a read that found a trigger's row but not its row in its type table, and found the trigger
    /// still stored: a store left inconsistent, by a damaged file or a hand edit, which no read can turn back into
    /// a trigger (#4603).
    /// </summary>
    /// <remarks>
    /// Not a <see cref="DbException" />, so a read on the scheduler's own path stores the trigger
    /// <c>ERROR</c>, as it does any row it cannot read. Deleting the trigger, or its job, deletes by key and reads
    /// neither row.
    /// </remarks>
    /// <param name="triggerKey">The trigger.</param>
    /// <param name="storedType">The discriminator its row holds.</param>
    /// <param name="innerException">The type's own failure to find the row, where it had one.</param>
    private InvalidOperationException TypeRowMissing(TriggerKey triggerKey, string storedType, Exception? innerException = null)
    {
        // A blob row that is there but whose data deserializes to no trigger reads as no row at all, so the message
        // says either.
        string state = storedType == TriggerTypeBlob ? "is missing or holds no trigger" : "is missing";

        return new InvalidOperationException(
            $"Trigger '{triggerKey}' is stored as {storedType}, but its row in {TypeTableOf(storedType)} {state}, so it cannot be read. "
            + "Unschedule the trigger, or restore the row.",
            innerException);
    }

    /// <summary>The table the type-specific row of a trigger stored as <paramref name="storedType" /> is in.</summary>
    private string TypeTableOf(string storedType) => storedType switch
    {
        TriggerTypeSimple => tablePrefix + TableSimpleTriggers,
        TriggerTypeCron => tablePrefix + TableCronTriggers,
        TriggerTypeBlob => tablePrefix + TableBlobTriggers,
        _ => FindTriggerPersistenceDelegate(storedType) switch
        {
            SimplePropertiesTriggerPersistenceDelegateSupport => tablePrefix + TableSimplePropertiesTriggers,
            { } own => $"the table {own.GetType().Name} reads",
            null => "its type table",
        },
    };

    private static void SetTriggerStateProperties(IOperableTrigger trigger, TriggerPropertyBundle props)
    {
        if (props.StatePropertyNames == null)
        {
            return;
        }

        ObjectUtils.SetObjectProperties(trigger, props.StatePropertyNames, props.StatePropertyValues);
    }

    /// <inheritdoc />
    public virtual async Task<JobDataMap> SelectTriggerJobDataMap(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerData));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var map = await ReadMapFromReader(rs, 0).ConfigureAwait(false);
            if (map != null)
            {
                return map as JobDataMap ?? new JobDataMap(map);
            }
        }

        return new JobDataMap();
    }

    /// <inheritdoc />
    public virtual async Task<string> SelectTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerState));

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        var state = (string?) await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return state ?? StateDeleted;
    }

    /// <inheritdoc />
    public virtual async Task<TriggerStatus?> SelectTriggerStatus(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerStatus));
        TriggerStatus? status = null;

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string state = rs.GetString(ColumnTriggerState)!;
            object nextFireTime = rs[ColumnNextFireTime];
            string jobName = rs.GetString(ColumnJobName)!;
            string jobGroup = rs.GetString(ColumnJobGroup)!;

            var nft = GetDateTimeFromDbValue(nextFireTime);

            status = new TriggerStatus(state, nft, triggerKey, new JobKey(jobName, jobGroup));
        }

        return status;
    }

    private async Task<string?> SelectTriggerType(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerType));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return rs.GetString(ColumnTriggerType)!;
        }
        return null;
    }

    /// <inheritdoc />
    public virtual async Task<int> SelectNumTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectNumTriggers));
        AddCommandParameter(cmd, "schedulerName", schedName);

        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        return count;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<string>> SelectTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerGroups));
        AddCommandParameter(cmd, "schedulerName", schedName);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<string> list = new List<string>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add((string) rs[0]);
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<string>> SelectTriggerGroups(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlSelectTriggerGroupsEquals, SqlSelectTriggerGroupsFiltered);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", parameter);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<string> list = new List<string>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add((string) rs[0]);
        }

        return list;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerKey>> SelectTriggersInGroup(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlSelectTriggersInGroup, SqlSelectTriggersInGroupLike);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", parameter);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var keys = new HashSet<TriggerKey>();
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            keys.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
        }

        return keys;
    }

    /// <inheritdoc />
    public virtual async Task<int> InsertPausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlInsertPausedTriggerGroup));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", groupName);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return rows;
    }

    /// <inheritdoc />
    public virtual async Task<int> DeletePausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        // A bare group name is a literal, not a pattern — notably AllGroupsPaused, whose underscores
        // would otherwise be wildcards.
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeletePausedTriggerGroupEquals));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", groupName);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return rows;
    }

    /// <inheritdoc />
    public virtual async Task<int> DeletePausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default)
    {
        var (sql, parameter) = MatchGroup(matcher, SqlDeletePausedTriggerGroupEquals, SqlDeletePausedTriggerGroup);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", parameter);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return rows;
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteAllPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeletePausedTriggerGroups));
        AddCommandParameter(cmd, "schedulerName", schedName);
        int rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return rows;
    }

    /// <inheritdoc />
    public virtual async Task<bool> IsTriggerGroupPaused(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectPausedTriggerGroup));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", groupName);

        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) != null;
    }

    /// <inheritdoc />
    public virtual async Task<bool> IsExistingTriggerGroup(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectNumTriggersInGroup));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerGroup", groupName);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) > 0;
    }

    /// <inheritdoc />
    public virtual async Task<TriggerKey?> SelectTriggerForFireTime(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset fireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerForFireTime));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", StateWaiting);
        AddCommandParameter(cmd, "nextFireTime", GetDbDateTimeValue(fireTime));

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new TriggerKey(rs.GetString(ColumnTriggerName)!, rs.GetString(ColumnTriggerGroup)!);
        }

        return null;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        DateTimeOffset noEarlierThan,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            maxCount = 1; // we want at least one trigger back.
        }

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(GetSelectNextTriggerToAcquireSql(maxCount)));
        List<TriggerAcquireResult> nextTriggers = new();

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", StateWaiting);
        AddCommandParameter(cmd, "noLaterThan", GetDbDateTimeValue(noLaterThan));
        AddCommandParameter(cmd, "noEarlierThan", GetDbDateTimeValue(noEarlierThan));

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        int nonConcurrentOrdinal = NonConcurrentOrdinal(rs);

        // signal cancel, otherwise ADO.NET might have trouble handling partial reads from open reader
        var shouldStop = false;
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (shouldStop)
            {
                cmd.Cancel();
                break;
            }

            if (nextTriggers.Count < maxCount)
            {
                var result = new TriggerAcquireResult(
                    (string) rs[ColumnTriggerName],
                    (string) rs[ColumnTriggerGroup],
                    (string) rs[ColumnJobClass])
                {
                    ConcurrentExecutionDisallowed = ReadNonConcurrent(rs, nonConcurrentOrdinal),
                };
                nextTriggers.Add(result);
            }
            else
            {
                shouldStop = true;
            }
        }

        return nextTriggers;
    }

    /// <inheritdoc />
    public bool HasExecutionGroupColumn { get; private set; }

    /// <inheritdoc />
    public virtual async Task<bool> SupportsExecutionGroupColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlProbeExecutionGroupColumn));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            HasExecutionGroupColumn = true;
            return true;
        }
        catch (Exception ex)
        {
            logger.DebugException("Probe for EXECUTION_GROUP column failed", ex);
            HasExecutionGroupColumn = false;
            return false;
        }
    }

    /// <inheritdoc />
    public virtual async Task<List<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        DateTimeOffset noEarlierThan,
        int maxCount,
        Dictionary<string, int?> executionLimits,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            maxCount = 1;
        }

        // Use the wider query when the EXECUTION_GROUP column exists,
        // otherwise fall back to the standard query with in-memory-only filtering
        bool hasColumn = HasExecutionGroupColumn;
        string sql = hasColumn
            ? GetSelectNextTriggerToAcquireWithExecutionGroupSql(maxCount)
            : GetSelectNextTriggerToAcquireSql(maxCount);

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql));
        List<TriggerAcquireResult> nextTriggers = new();

        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "state", StateWaiting);
        AddCommandParameter(cmd, "noLaterThan", GetDbDateTimeValue(noLaterThan));
        AddCommandParameter(cmd, "noEarlierThan", GetDbDateTimeValue(noEarlierThan));

        // Create a working copy to decrement during iteration
        Dictionary<string, int?> limitsWorkingCopy = new(executionLimits, StringComparer.Ordinal);

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        int nonConcurrentOrdinal = NonConcurrentOrdinal(rs);
        int execGroupOrdinal = hasColumn && await rs.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? rs.GetOrdinal(ColumnExecutionGroup)
            : -1;

        // If we consumed a row during ordinal lookup, process it before looping
        bool hasFirstRow = execGroupOrdinal >= 0;
        if (!hasColumn)
        {
            hasFirstRow = await rs.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        var shouldStop = false;
        for (bool hasRow = hasFirstRow; hasRow; hasRow = await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (shouldStop)
            {
                cmd.Cancel();
                break;
            }

            if (nextTriggers.Count < maxCount)
            {
                string? executionGroup = null;
                if (execGroupOrdinal >= 0)
                {
                    executionGroup = rs.IsDBNull(execGroupOrdinal) ? null : rs.GetString(execGroupOrdinal);
                }

                // Flagged rather than dropped, as in the preferred-node read above (#3928).
                bool executionGroupAtLimit = !ExecutionLimits.CheckExecutionLimits(executionGroup, limitsWorkingCopy);

                var result = new TriggerAcquireResult(
                    (string) rs[ColumnTriggerName],
                    (string) rs[ColumnTriggerGroup],
                    (string) rs[ColumnJobClass],
                    executionGroup)
                {
                    ConcurrentExecutionDisallowed = ReadNonConcurrent(rs, nonConcurrentOrdinal),
                    ExecutionGroupAtLimit = executionGroupAtLimit,
                };
                nextTriggers.Add(result);
            }
            else
            {
                shouldStop = true;
            }
        }

        return nextTriggers;
    }

    /// <summary>
    /// The ordinal of the job row's <c>IS_NONCONCURRENT</c> in an acquisition read, or -1 when the
    /// statement does not project it.
    /// </summary>
    /// <remarks>
    /// Every acquisition statement Quartz ships projects it. A delegate's own
    /// <c>GetSelectNextTriggerToAcquire*Sql</c> may name only the columns the statement had before, and
    /// acquisition answers such a row from the job type's attribute, as it always did.
    /// </remarks>
    private static int NonConcurrentOrdinal(DbDataReader rs)
    {
        for (int i = 0; i < rs.FieldCount; i++)
        {
            if (string.Equals(rs.GetName(i), ColumnIsNonConcurrent, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private bool? ReadNonConcurrent(DbDataReader rs, int ordinal)
    {
        return ordinal < 0 ? null : GetBooleanFromDbValue(rs.GetValue(ordinal));
    }

    protected virtual string GetCountMisfiredTriggersInStateSql()
    {
        return SqlCountMisfiredTriggersInStates;
    }

    protected virtual string GetSelectNextTriggerToAcquireSql(int maxCount)
    {
        // by default we don't support limits, this is db specific
        return SqlSelectNextTriggerToAcquire;
    }

    /// <summary>
    /// Gets the SQL to select the next triggers including the EXECUTION_GROUP column.
    /// Used when the column has been probed and exists.
    /// </summary>
    protected virtual string GetSelectNextTriggerToAcquireWithExecutionGroupSql(int maxCount)
    {
        // by default we don't support limits, this is db specific
        return SqlSelectNextTriggerToAcquireWithExecutionGroup;
    }

    /// <inheritdoc />
    public virtual async Task<int> InsertFiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string state,
        IJobDetail? job,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlInsertFiredTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerEntryId", trigger.FireInstanceId);
        AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
        AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);
        AddCommandParameter(cmd, "triggerInstanceName", instanceId);
        AddCommandParameter(cmd, "triggerFireTime", GetDbDateTimeValue(SystemTime.UtcNow()));
        AddCommandParameter(cmd, "triggerScheduledTime", GetDbDateTimeValue(trigger.GetNextFireTimeUtc()));
        AddCommandParameter(cmd, "triggerState", state);
        if (job != null)
        {
            AddCommandParameter(cmd, "triggerJobName", trigger.JobKey.Name);
            AddCommandParameter(cmd, "triggerJobGroup", trigger.JobKey.Group);
            AddCommandParameter(cmd, "triggerJobStateful", GetDbBooleanValue(job.ConcurrentExecutionDisallowed));
            AddCommandParameter(cmd, "triggerJobRequestsRecovery", GetDbBooleanValue(job.RequestsRecovery));
        }
        else
        {
            AddCommandParameter(cmd, "triggerJobName", null);
            AddCommandParameter(cmd, "triggerJobGroup", null);
            AddCommandParameter(cmd, "triggerJobStateful", GetDbBooleanValue(false));
            AddCommandParameter(cmd, "triggerJobRequestsRecovery", GetDbBooleanValue(false));
        }

        AddCommandParameter(cmd, "triggerPriority", trigger.Priority);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual Task<int> UpdateFiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string state,
        IJobDetail job,
        CancellationToken cancellationToken = default)
    {
        var ps = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateFiredTrigger));
        AddCommandParameter(ps, "schedulerName", schedName);
        AddCommandParameter(ps, "instanceName", instanceId);
        AddCommandParameter(ps, "firedTime", GetDbDateTimeValue(SystemTime.UtcNow()));
        AddCommandParameter(ps, "scheduledTime", GetDbDateTimeValue(trigger.GetNextFireTimeUtc()));
        AddCommandParameter(ps, "entryState", state);
        AddCommandParameter(ps, "jobName", trigger.JobKey.Name);
        AddCommandParameter(ps, "jobGroup", trigger.JobKey.Group);
        AddCommandParameter(ps, "isNonConcurrent", GetDbBooleanValue(job.ConcurrentExecutionDisallowed));
        AddCommandParameter(ps, "requestsRecover", GetDbBooleanValue(job.RequestsRecovery));
        AddCommandParameter(ps, "entryId", trigger.FireInstanceId);

        return ps.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<FiredTriggerRecord>> SelectFiredTriggerRecords(
        ConnectionAndTransactionHolder conn,
        string triggerName,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        DbCommand cmd;

        List<FiredTriggerRecord> lst = new List<FiredTriggerRecord>();

        if (triggerName != null)
        {
            cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectFiredTrigger));
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "triggerName", triggerName);
            AddCommandParameter(cmd, "triggerGroup", groupName);
        }
        else
        {
            cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectFiredTriggerGroup));
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "triggerGroup", groupName);
        }

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            FiredTriggerRecord rec = new FiredTriggerRecord();

            rec.FireInstanceId = rs.GetString(ColumnEntryId)!;
            rec.FireInstanceState = rs.GetString(ColumnEntryState)!;
            rec.FireTimestamp = GetDateTimeFromDbValue(rs[ColumnFiredTime]) ?? DateTimeOffset.MinValue;
            rec.ScheduleTimestamp = GetDateTimeFromDbValue(rs[ColumnScheduledTime]) ?? DateTimeOffset.MinValue;
            rec.Priority = Convert.ToInt32(rs[ColumnPriority], CultureInfo.InvariantCulture);
            rec.SchedulerInstanceId = rs.GetString(ColumnInstanceName)!;
            rec.TriggerKey = new TriggerKey(rs.GetString(ColumnTriggerName)!, rs.GetString(ColumnTriggerGroup)!);
            if (!rec.FireInstanceState.Equals(StateAcquired))
            {
                rec.JobDisallowsConcurrentExecution = GetBooleanFromDbValue(rs[ColumnIsNonConcurrent]);
                rec.JobRequestsRecovery = GetBooleanFromDbValue(rs[ColumnRequestsRecovery]);
                rec.JobKey = new JobKey(rs.GetString(ColumnJobName)!, rs.GetString(ColumnJobGroup)!);
            }

            lst.Add(rec);
        }

        return lst;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<FiredTriggerRecord>> SelectFiredTriggerRecordsByJob(
        ConnectionAndTransactionHolder conn,
        string jobName,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        List<FiredTriggerRecord> lst = new List<FiredTriggerRecord>();

        DbCommand cmd;
        if (jobName != null)
        {
            cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectFiredTriggersOfJob));
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "jobName", jobName);
            AddCommandParameter(cmd, "jobGroup", groupName);
        }
        else
        {
            cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectFiredTriggersOfJobGroup));
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "jobGroup", groupName);
        }

        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            FiredTriggerRecord rec = new FiredTriggerRecord();

            rec.FireInstanceId = rs.GetString(ColumnEntryId)!;
            rec.FireInstanceState = rs.GetString(ColumnEntryState)!;
            rec.FireTimestamp = GetDateTimeFromDbValue(rs[ColumnFiredTime]) ?? DateTimeOffset.MinValue;
            rec.ScheduleTimestamp = GetDateTimeFromDbValue(rs[ColumnScheduledTime]) ?? DateTimeOffset.MinValue;
            rec.Priority = Convert.ToInt32(rs[ColumnPriority], CultureInfo.InvariantCulture);
            rec.SchedulerInstanceId = rs.GetString(ColumnInstanceName)!;
            rec.TriggerKey = new TriggerKey(rs.GetString(ColumnTriggerName)!, rs.GetString(ColumnTriggerGroup)!);
            if (!rec.FireInstanceState.Equals(StateAcquired))
            {
                rec.JobDisallowsConcurrentExecution = GetBooleanFromDbValue(rs[ColumnIsNonConcurrent]);
                rec.JobRequestsRecovery = GetBooleanFromDbValue(rs[ColumnRequestsRecovery]);
                rec.JobKey = new JobKey(rs.GetString(ColumnJobName)!, rs.GetString(ColumnJobGroup)!);
            }

            lst.Add(rec);
        }

        return lst;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<FiredTriggerRecord>> SelectInstancesFiredTriggerRecords(
        ConnectionAndTransactionHolder conn,
        string instanceName,
        CancellationToken cancellationToken = default)
    {
        List<FiredTriggerRecord> lst = new List<FiredTriggerRecord>();

        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectInstancesFiredTriggers));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "instanceName", instanceName);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            FiredTriggerRecord rec = new FiredTriggerRecord();

            rec.FireInstanceId = rs.GetString(ColumnEntryId)!;
            rec.FireInstanceState = rs.GetString(ColumnEntryState)!;
            rec.FireTimestamp = GetDateTimeFromDbValue(rs[ColumnFiredTime]) ?? DateTimeOffset.MinValue;
            rec.ScheduleTimestamp = GetDateTimeFromDbValue(rs[ColumnScheduledTime]) ?? DateTimeOffset.MinValue;
            rec.Priority = Convert.ToInt32(rs[ColumnPriority], CultureInfo.InvariantCulture);
            rec.SchedulerInstanceId = rs.GetString(ColumnInstanceName)!;
            rec.TriggerKey = new TriggerKey(rs.GetString(ColumnTriggerName)!, rs.GetString(ColumnTriggerGroup)!);
            if (!rec.FireInstanceState.Equals(StateAcquired))
            {
                rec.JobDisallowsConcurrentExecution = GetBooleanFromDbValue(rs[ColumnIsNonConcurrent]);
                rec.JobRequestsRecovery = GetBooleanFromDbValue(rs[ColumnRequestsRecovery]);
                rec.JobKey = new JobKey(rs.GetString(ColumnJobName)!, rs.GetString(ColumnJobGroup)!);
            }

            lst.Add(rec);
        }

        return lst;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<string>> SelectFiredTriggerInstanceNames(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        var instanceNames = new HashSet<string>();
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectFiredTriggerInstanceNames));
        AddCommandParameter(cmd, "schedulerName", schedName);
        using var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            instanceNames.Add(rs.GetString(ColumnInstanceName)!);
        }

        return instanceNames;
    }

    /// <inheritdoc />
    public virtual async Task<int> DeleteFiredTrigger(
        ConnectionAndTransactionHolder conn,
        string entryId,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlDeleteFiredTrigger));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerEntryId", entryId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public virtual void AddTriggerPersistenceDelegate(ITriggerPersistenceDelegate del)
    {
        logger.Debug("Adding TriggerPersistenceDelegate of type: " + del.GetType());
        del.Initialize(tablePrefix, schedName, this);
        triggerPersistenceDelegates.Add(del);
    }

    protected virtual ITriggerPersistenceDelegate? FindTriggerPersistenceDelegate(IOperableTrigger trigger)
    {
        foreach (var del in triggerPersistenceDelegates)
        {
            if (del.CanHandleTriggerType(trigger))
            {
                return del;
            }
        }

        return null;
    }

    protected virtual ITriggerPersistenceDelegate? FindTriggerPersistenceDelegate(string discriminator)
    {
        foreach (var del in triggerPersistenceDelegates)
        {
            if (del.GetHandledTriggerTypeDiscriminator() == discriminator)
            {
                return del;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public virtual async Task<bool> TriggerExists(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggerExistence));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        using var dr = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await dr.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return true;
        }
        return false;
    }

    /// <inheritdoc />
    public virtual async Task<int> SelectNumTriggersForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectNumTriggersForJob));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "jobName", jobKey.Name);
        AddCommandParameter(cmd, "jobGroup", jobKey.Group);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForJob(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default)
    {
        List<IOperableTrigger> trigList = new List<IOperableTrigger>();
        List<TriggerKey> keys = new List<TriggerKey>();

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggersForJob)))
        {
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "jobName", jobKey.Name);
            AddCommandParameter(cmd, "jobGroup", jobKey.Group);

            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    keys.Add(new TriggerKey(rs.GetString(0), rs.GetString(1)));
                }
            }
        }

        foreach (TriggerKey triggerKey in keys)
        {
            var t = await SelectTrigger(conn, triggerKey, cancellationToken).ConfigureAwait(false);
            if (t != null)
            {
                trigList.Add(t);
            }
        }

        return trigList;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForCalendar(
        ConnectionAndTransactionHolder conn,
        string calName,
        CancellationToken cancellationToken = default)
    {
        List<TriggerKey> keys = new List<TriggerKey>();
        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectTriggersForCalendar)))
        {
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "calendarName", calName);
            using (var rs = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await rs.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    keys.Add(new TriggerKey(rs.GetString(ColumnTriggerName)!, rs.GetString(ColumnTriggerGroup)!));
                }
            }
        }

        var triggers = new List<IOperableTrigger>();
        foreach (var key in keys)
        {
            var trigger = await SelectTrigger(conn, key, cancellationToken).ConfigureAwait(false);
            if (trigger != null)
            {
                triggers.Add(trigger);
            }
        }
        return triggers;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<string>> SelectPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        var retValue = new HashSet<string>();
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlSelectPausedTriggerGroups));
        AddCommandParameter(cmd, "schedulerName", schedName);
        using var dr = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await dr.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string groupName = (string) dr[ColumnTriggerGroup];
            retValue.Add(groupName);
        }

        return retValue;
    }

    /// <inheritdoc />
    public bool HasMisfireOriginalFireTimeColumn { get; private set; }

    /// <inheritdoc />
    public virtual async Task<bool> SupportsMisfireOriginalFireTimeColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlProbeMisfireOrigFireTimeColumn));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            HasMisfireOriginalFireTimeColumn = true;
            return true;
        }
        catch (Exception ex)
        {
            logger.DebugException("Probe for MISFIRE_ORIG_FIRE_TIME column failed", ex);
            HasMisfireOriginalFireTimeColumn = false;
            return false;
        }
    }

    /// <inheritdoc />
    public virtual async Task UpdateMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        DateTimeOffset? fireTime,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateMisfireOrigFireTime));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "misfireOrigFireTime", GetDbDateTimeValue(fireTime));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task ClearMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using var cmd = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateMisfireOrigFireTime));
        AddCommandParameter(cmd, "schedulerName", schedName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
        AddCommandParameter(cmd, "misfireOrigFireTime", null);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual async Task UpdateMisfiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string newState,
        DateTimeOffset? misfireOriginalFireTime,
        CancellationToken cancellationToken = default)
    {
        // Narrow UPDATE: only columns that change during misfire recovery.
        // Only include MISFIRE_ORIG_FIRE_TIME when we have a value to write;
        // null means "leave unchanged" (matches original DoUpdateOfMisfiredTrigger
        // which only called UpdateMisfireOriginalFireTime on fire-now detection).
        bool writeMisfireOrigFireTime = HasMisfireOriginalFireTimeColumn && misfireOriginalFireTime.HasValue;
        string sql = writeMisfireOrigFireTime
            ? SqlUpdateTriggerMisfireWithOrigFireTime
            : SqlUpdateTriggerMisfire;

        using (var cmd = PrepareCommand(conn, ReplaceTablePrefix(sql)))
        {
            AddCommandParameter(cmd, "schedulerName", schedName);
            AddCommandParameter(cmd, "triggerNextFireTime", GetDbDateTimeValue(trigger.GetNextFireTimeUtc()));
            AddCommandParameter(cmd, "triggerPreviousFireTime", GetDbDateTimeValue(trigger.GetPreviousFireTimeUtc()));
            AddCommandParameter(cmd, "triggerState", newState);
            AddCommandParameter(cmd, "triggerStartTime", GetDbDateTimeValue(trigger.StartTimeUtc));
            if (writeMisfireOrigFireTime)
            {
                AddCommandParameter(cmd, "triggerMisfireOrigFireTime", GetDbDateTimeValue(misfireOriginalFireTime));
            }
            AddCommandParameter(cmd, "triggerName", trigger.Key.Name);
            AddCommandParameter(cmd, "triggerGroup", trigger.Key.Group);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Update type-specific table: SimpleTrigger may have modified RepeatCount/TimesTriggered
        // via RescheduleNowWith* policies; blob triggers need re-serialization to persist all
        // in-memory changes. Other built-in types (Cron, CalendarInterval, DailyTimeInterval)
        // do not change extended properties during misfire.
        if (trigger is ISimpleTrigger simpleTrigger && FindTriggerPersistenceDelegate(trigger) is not null)
        {
            AdoJobStoreUtil.RequireStorableDuration(simpleTrigger.RepeatInterval, ColumnRepeatInterval, trigger.Key);

            using var cmd2 = PrepareCommand(conn, ReplaceTablePrefix(SqlUpdateSimpleTrigger));
            AddCommandParameter(cmd2, "schedulerName", schedName);
            AddCommandParameter(cmd2, "triggerRepeatCount", simpleTrigger.RepeatCount);
            AddCommandParameter(cmd2, "triggerRepeatInterval", GetDbTimeSpanValue(simpleTrigger.RepeatInterval));
            AddCommandParameter(cmd2, "triggerTimesTriggered", simpleTrigger.TimesTriggered);
            AddCommandParameter(cmd2, "triggerName", trigger.Key.Name);
            AddCommandParameter(cmd2, "triggerGroup", trigger.Key.Group);

            await cmd2.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (FindTriggerPersistenceDelegate(trigger) is null)
        {
            // Blob-stored trigger: re-serialize to persist all in-memory misfire changes.
            await UpdateBlobTrigger(conn, trigger, cancellationToken).ConfigureAwait(false);
        }
    }
}
