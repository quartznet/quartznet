using System.Data.Common;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;

namespace Quartz.Documentation.Samples.Extend;

// No page shows this file. Quartz grants this assembly no InternalsVisibleTo, so what compiles here is
// what anyone can write: when it stops compiling, the public kit for writing driver and trigger
// persistence delegates has lost a type or a member. ConfiguredTypeNamesResolveTest asserts that the
// grant is absent, so that the proof cannot be lost by accident.

/// <summary>
/// One override per category of statement hook.
/// </summary>
internal sealed class DialectDelegateOverrides : StdAdoDelegate
{
    /// <summary>
    /// The acquisition statement, for a dialect that needs something a row limit cannot express — an
    /// index hint, say. Derive from the base rather than composing the statement, as MySQL does.
    /// </summary>
    protected override string GetSelectNextTriggerToAcquireSql(TriggerAcquisitionSqlShape shape)
        => base.GetSelectNextTriggerToAcquireSql(shape).Replace("{0}TRIGGERS t", "{0}TRIGGERS t /*+ index */");

    /// <inheritdoc cref="GetSelectNextTriggerToAcquireSql" />
    protected override string GetSelectMisfiredTriggersToRecoverSql(int count)
        => base.GetSelectMisfiredTriggersToRecoverSql(count).Replace("{0}TRIGGERS t", "{0}TRIGGERS t /*+ index */");

    /// <inheritdoc cref="GetSelectNextTriggerToAcquireSql" />
    protected override string GetCountMisfiredTriggersInStateSql()
        => base.GetCountMisfiredTriggersInStateSql().Replace("{0}TRIGGERS WHERE", "{0}TRIGGERS /*+ index */ WHERE");

    /// <summary>
    /// The lock-free acquisition path's claim on a trigger, wrapped rather than replaced. It is the
    /// statement a dialect is likeliest to need to reshape, and the base's work is still reachable
    /// through <see langword="base" />.
    /// </summary>
    public override ValueTask<int> UpdateTriggerStateFromOtherStateWithNextFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState newState,
        StoredTriggerState oldState,
        DateTimeOffset nextFireTime,
        CancellationToken cancellationToken = default)
    {
        return base.UpdateTriggerStateFromOtherStateWithNextFireTime(
            conn, triggerKey, newState, oldState, nextFireTime, cancellationToken);
    }

    /// <summary>
    /// A whole <see cref="IDriverDelegate" /> member written out, rather than a statement handed back to
    /// the base. Everything it needs is reachable: the connection holder, the command preparation, the
    /// parameter binding, the table-prefix substitution, the column names, the scheduler name every
    /// statement is scoped by, and the mapping from the stored string back to a state.
    /// </summary>
    public override async ValueTask<StoredTriggerState> SelectTriggerState(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        string sql = ReplaceTablePrefix(
            $"SELECT {AdoConstants.ColumnTriggerState} FROM {{0}}{AdoConstants.TableTriggers} "
            + $"WHERE {AdoConstants.ColumnSchedulerName} = @schedulerName "
            + $"AND {AdoConstants.ColumnTriggerName} = @triggerName "
            + $"AND {AdoConstants.ColumnTriggerGroup} = @triggerGroup");

        using DbCommand cmd = PrepareCommand(conn, sql);
        AddCommandParameter(cmd, "schedulerName", SchedulerName);
        AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);

        object? state = await cmd.ExecuteScalarAsync(cancellationToken);

        return StoredTriggerStates.FromStoredValue(state as string);
    }
}

/// <summary>
/// An <see cref="ITriggerPersistenceDelegate" /> for a trigger whose state needs a table of its own: the
/// context and its <see cref="IDbAccessor" />, and the batching form that describes an update as a
/// <see cref="SqlStatement" /> rather than issuing it.
/// </summary>
internal sealed class OwnTableTriggerPersistenceDelegate : ITriggerPersistenceDelegate
{
    private const string Table = "MY_BUSDAY_TRIGGERS";

    private const string KeyPredicate =
        "WHERE SCHED_NAME = @schedulerName AND TRIGGER_NAME = @triggerName AND TRIGGER_GROUP = @triggerGroup";

    private IDbAccessor accessor = null!;
    private string schedulerName = "";
    private string tablePrefix = "";

    public void Initialize(TriggerPersistenceDelegateContext context)
    {
        accessor = context.DbAccessor;
        schedulerName = context.SchedulerName;
        tablePrefix = context.TablePrefix;
    }

    public string GetHandledTriggerTypeDiscriminator() => "BUSDAY2";

    public bool CanHandleTriggerType(IOperableTrigger trigger) => trigger is BusinessDayTriggerImpl;

    public async ValueTask<int> InsertExtendedTriggerProperties(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = accessor.PrepareCommand(
            conn,
            $"INSERT INTO {tablePrefix}{Table} (SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP, SKIP_COUNT) "
            + "VALUES (@schedulerName, @triggerName, @triggerGroup, @skipCount)");

        BindKey(cmd, trigger.Key);
        accessor.AddCommandParameter(cmd, "skipCount", ((BusinessDayTriggerImpl) trigger).SkipCount);

        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<int> UpdateExtendedTriggerProperties(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = accessor.PrepareCommand(
            conn, $"UPDATE {tablePrefix}{Table} SET SKIP_COUNT = @skipCount " + KeyPredicate);

        BindKey(cmd, trigger.Key);
        accessor.AddCommandParameter(cmd, "skipCount", ((BusinessDayTriggerImpl) trigger).SkipCount);

        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// The batching form. Describing the statement rather than issuing it lets the store send a
    /// trigger's rows in one round trip; <see langword="false" />, which is the interface's own default,
    /// means "issue it the ordinary way".
    /// </summary>
    public bool TryDescribeUpdateExtendedTriggerProperties(
        IOperableTrigger trigger,
        StoredTriggerState state,
        IJobDetail jobDetail,
        ICollection<SqlStatement> statements)
    {
        statements.Add(new SqlStatement(
            $"UPDATE {tablePrefix}{Table} SET SKIP_COUNT = @skipCount " + KeyPredicate,
            [
                new SqlStatementParameter("skipCount", ((BusinessDayTriggerImpl) trigger).SkipCount),
                new SqlStatementParameter("schedulerName", schedulerName),
                new SqlStatementParameter("triggerName", trigger.Key.Name),
                new SqlStatementParameter("triggerGroup", trigger.Key.Group)
            ]));

        return true;
    }

    public async ValueTask<int> DeleteExtendedTriggerProperties(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = accessor.PrepareCommand(
            conn, $"DELETE FROM {tablePrefix}{Table} " + KeyPredicate);

        BindKey(cmd, triggerKey);

        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<TriggerPropertyBundle> LoadExtendedTriggerProperties(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default)
    {
        using DbCommand cmd = accessor.PrepareCommand(
            conn, $"SELECT SKIP_COUNT FROM {tablePrefix}{Table} " + KeyPredicate);

        BindKey(cmd, triggerKey);

        await using DbDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException($"No {Table} row for {triggerKey}.");
        }

        return ReadTriggerPropertyBundle(reader);
    }

    public async ValueTask<Dictionary<TriggerKey, TriggerPropertyBundle>> LoadExtendedTriggerProperties(
        ConnectionAndTransactionHolder conn,
        IReadOnlyCollection<TriggerKey> triggerKeys,
        CancellationToken cancellationToken = default)
    {
        Dictionary<TriggerKey, TriggerPropertyBundle> bundles = [];
        foreach (TriggerKey triggerKey in triggerKeys)
        {
            bundles[triggerKey] = await LoadExtendedTriggerProperties(conn, triggerKey, cancellationToken);
        }

        return bundles;
    }

    public TriggerPropertyBundle ReadTriggerPropertyBundle(DbDataReader rs)
    {
        int skipCount = Convert.ToInt32(rs["SKIP_COUNT"]);

        return new TriggerPropertyBundle(BusinessDayScheduleBuilder.Create().SkippingDays(skipCount));
    }

    private void BindKey(DbCommand cmd, TriggerKey triggerKey)
    {
        accessor.AddCommandParameter(cmd, "schedulerName", schedulerName);
        accessor.AddCommandParameter(cmd, "triggerName", triggerKey.Name);
        accessor.AddCommandParameter(cmd, "triggerGroup", triggerKey.Group);
    }
}
