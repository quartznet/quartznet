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

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// The table, column and state names of the standard Quartz database schema, for
/// <see cref="IDriverDelegate" /> and <see cref="ITriggerPersistenceDelegate" /> implementations
/// that read and write it.
/// </summary>
/// <remarks>
/// These used to be inherited: a delegate declared <c>: AdoConstants</c> and referred to the names
/// unqualified. Inheritance is not how a constant container is consumed — it burns the single base
/// class of every type that wants to name a column — so this is a static class now, named explicitly
/// at the use site.
/// </remarks>
/// <author><a href="mailto:jeff@binaryfeed.org">Jeffrey Wescott</a></author>
/// <author>James House</author>
/// <author>Marko Lahma(.NET)</author>
public static class AdoConstants
{
    /// <summary>
    /// Every table the store reads or writes, in the order the schema scripts create them.
    /// </summary>
    /// <remarks>
    /// This is what <see cref="IDriverDelegate.ValidateSchema" /> probes at startup, so a table
    /// missing from here is a table a database can be missing and still start — the failure moves to
    /// the first statement that names it, which is what validation exists to prevent. Every table
    /// name therefore belongs on this class, whichever delegate writes to it. <c>SchemaScriptTest</c>
    /// holds this list to what each dialect's fresh-install script creates, and
    /// <c>SchemaValidationTest</c> drops each of them from a real database in turn.
    /// </remarks>
    internal static readonly string[] AllTableNames =
    [
        TableJobDetails,
        TableTriggers,
        TableSimpleTriggers,
        TableSimplePropertiesTriggers,
        TableCronTriggers,
        TableBlobTriggers,
        TableFiredTriggers,
        TableCalendars,
        TablePausedTriggers,
        TablePausedJobs,
        TableLocks,
        TableSchedulerState
    ];

    /// <summary>
    /// The migration folder whose scripts a 3.x database needs, and the shape of their file names.
    /// </summary>
    internal const string Migration40 = "4.0/schema_30_to_40_upgrade_{0}.sql";

    /// <summary>
    /// The tables only a feature that is off by default reads or writes, and the migration that
    /// creates each of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately not in <see cref="AllTableNames" />: a table here is one a database may be missing
    /// while every scheduler that does not use the feature runs unchanged, so probing for it at every
    /// startup would turn an optional migration into a required one. The store probes these only when
    /// the feature that needs them is turned on, and names the script when they are absent.
    /// </para>
    /// <para>
    /// <c>SchemaScriptTest</c> holds the union of this and <see cref="AllTableNames" /> to what each
    /// dialect's fresh-install script creates, so an optional table is still a table the scripts and
    /// the provisioning model agree about — it is only the startup probe that is conditional.
    /// </para>
    /// <para>
    /// A table a later migration creates comes after the tables it sits beside, so a database without
    /// the history at all is told about the history's own tables first.
    /// </para>
    /// </remarks>
    internal static readonly (string Table, string Migration, string Feature)[] OptionalTableNames =
    [
        (TableExecutionHistory, Migration42History, ExecutionHistoryFeature),
        (TableMisfireHistory, Migration42History, ExecutionHistoryFeature),
        (TableJobStatus, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableTriggerStatus, Migration49TriggerStatus, ExecutionHistoryFeature)
    ];

    /// <summary>The call that turns on the feature every optional table and column belongs to.</summary>
    private const string ExecutionHistoryFeature = "UsePersistentStore(store => store.UseExecutionHistory())";

    /// <summary>
    /// The migration folder whose scripts a 4.0 or 4.1 database needs, and the shape of their file
    /// names. The first schema move since 4.0.
    /// </summary>
    internal const string Migration42 = "4.2/add_continuations_{0}.sql";

    /// <summary>
    /// The migration that creates the two execution-history tables, and the shape of its file names.
    /// Optional: it is needed by a store configured with <c>UseExecutionHistory()</c> and by nothing
    /// else.
    /// </summary>
    internal const string Migration42History = "4.2/add_execution_history_{0}.sql";

    /// <summary>
    /// The migration that adds a running firing's progress to <see cref="TableFiredTriggers" />, which
    /// a database created by 4.2 or earlier needs.
    /// </summary>
    internal const string Migration43 = "4.3/add_fire_progress_{0}.sql";

    /// <summary>
    /// The migration that adds the captured log to <see cref="TableExecutionHistory" />. Optional, as
    /// the table is: a store configured with <c>UseExecutionHistory()</c> needs it, and nothing else.
    /// </summary>
    internal const string Migration43ExecutionLog = "4.3/add_execution_log_{0}.sql";

    /// <summary>
    /// The migration that adds a trigger's overlap policy to <see cref="TableTriggers" />, which a
    /// database created by 4.2 or earlier needs.
    /// </summary>
    internal const string Migration43OverlapPolicy = "4.3/add_overlap_policy_{0}.sql";

    /// <summary>
    /// The migration that adds why a firing was missed to <see cref="TableMisfireHistory" />. Optional,
    /// as the table is.
    /// </summary>
    internal const string Migration43MisfireReason = "4.3/add_misfire_reason_{0}.sql";

    /// <summary>
    /// The migration that adds why a trigger or a group is paused to <see cref="TableTriggers" />,
    /// <see cref="TablePausedTriggers" /> and <see cref="TablePausedJobs" />, which a database created by
    /// 4.2 or earlier needs.
    /// </summary>
    internal const string Migration43PauseReason = "4.3/add_pause_reason_{0}.sql";

    /// <summary>
    /// The migration that adds what a run reported to <see cref="TableExecutionHistory" />, the index a
    /// job's own history reads, and <see cref="TableJobStatus" />. Optional, as the history is.
    /// </summary>
    internal const string Migration44ExecutionOutcome = "4.4/add_execution_outcome_{0}.sql";

    /// <summary>
    /// The migration that adds the Quartz version a node runs to <see cref="TableSchedulerState" />,
    /// which a database created by 4.5 or earlier needs: a 4.6 node stamps it at every check-in and
    /// reads it to decide whether a firing round may take no lock (#4067).
    /// </summary>
    internal const string Migration46SchedulerVersion = "4.6/add_scheduler_version_{0}.sql";

    /// <summary>
    /// The migration that adds an interrupt requested from another node to
    /// <see cref="TableFiredTriggers" />, which a database created by 4.5 or earlier needs: a 4.6 node
    /// records a request there and reads its own firings' requests at every check-in (#4071).
    /// </summary>
    internal const string Migration46FiredTriggerInterrupt = "4.6/add_fired_trigger_interrupt_{0}.sql";

    /// <summary>
    /// The migration that adds a trigger's own misfire threshold to <see cref="TableTriggers" />, which a
    /// database created by 4.5 or earlier needs: a 4.6 node reads and writes it with every trigger, and
    /// its misfire scan and acquisition compare against it (#4070).
    /// </summary>
    internal const string Migration46TriggerMisfireThreshold = "4.6/add_trigger_misfire_threshold_{0}.sql";

    /// <summary>
    /// The migration that adds whether a simple trigger measures its interval from completion to
    /// <see cref="TableTriggers" />, which a database created by 4.6 or earlier needs: a 4.7 node reads and
    /// writes it with every trigger, and its firing rounds decide from it whether to take the lock (#4140).
    /// </summary>
    internal const string Migration47TriggerFixedDelay = "4.7/add_trigger_fixed_delay_{0}.sql";

    /// <summary>
    /// The migration that creates <see cref="TableTriggerStatus" />, each trigger's rollup beside each job's.
    /// Optional, as the history is (#4243).
    /// </summary>
    internal const string Migration49TriggerStatus = "4.9/add_trigger_status_{0}.sql";

    /// <summary>
    /// The migration that adds the occurrence a firing serves and which attempt at it this is to
    /// <see cref="TableFiredTriggers" />, which a database created by 4.8 or earlier needs: a 4.9 node
    /// writes both columns when a firing starts and reads them when it recovers one (#4272).
    /// </summary>
    internal const string Migration49FiredTriggerOccurrence = "4.9/add_fired_trigger_occurrence_{0}.sql";

    /// <summary>
    /// The migration that adds when a run was due, how late it started and why it ran to
    /// <see cref="TableExecutionHistory" />, which a database created by 4.8 or earlier needs: a 4.9 node
    /// writes these columns with every history row (#4333).
    /// </summary>
    internal const string Migration49ExecutionHistory = "4.9/add_execution_due_delay_origin_{0}.sql";

    /// <summary>
    /// The migration that adds who asked for a manual or backfill run to <see cref="TableExecutionHistory" />,
    /// which a database created by 4.9 or earlier needs: a 4.10 node writes the column with every history row
    /// (#4504).
    /// </summary>
    internal const string Migration410ExecutionHistory = "4.10/add_execution_requested_by_{0}.sql";

    /// <summary>
    /// The migration that adds a run's items and their counts to <see cref="TableExecutionHistory" />, which a
    /// database created by 4.9 or earlier needs: a 4.10 node writes these columns with every history row (#4520).
    /// </summary>
    internal const string Migration410ExecutionItems = "4.10/add_execution_items_{0}.sql";

    /// <summary>
    /// The columns only a feature that is off by default reads or writes, on a table only that feature
    /// reads — probed, like <see cref="OptionalTableNames" />, only when the feature is on.
    /// </summary>
    /// <remarks>
    /// Not in <see cref="MigratedColumnNames" />, which every scheduler probes: a database that never
    /// ran the history's own migration has no such table, and one that did but keeps no history in it
    /// has no reason to take this one either.
    /// </remarks>
    internal static readonly (string Table, string Column, string Migration, string Feature)[] OptionalColumnNames =
    [
        (TableExecutionHistory, ColumnExecutionLog, Migration43ExecutionLog, ExecutionHistoryFeature),
        (TableMisfireHistory, ColumnMisfireReason, Migration43MisfireReason, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnResult, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnSummary, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnMetrics, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnManual, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnFireInstanceId, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnJobInput, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnJobInputTooLarge, Migration44ExecutionOutcome, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnDueTime, Migration49ExecutionHistory, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnStartDelay, Migration49ExecutionHistory, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnOrigin, Migration49ExecutionHistory, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnExceptionType, Migration49ExecutionHistory, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnRequestedBy, Migration410ExecutionHistory, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnItems, Migration410ExecutionItems, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnItemCount, Migration410ExecutionItems, ExecutionHistoryFeature),
        (TableExecutionHistory, ColumnFailedItemCount, Migration410ExecutionItems, ExecutionHistoryFeature)
    ];

    /// <summary>
    /// Every migration <see cref="OptionalTableNames" /> and <see cref="OptionalColumnNames" /> name,
    /// once each, oldest folder first: what a database needs, beyond the required migrations, before a
    /// store keeping its history there will start.
    /// </summary>
    /// <remarks>
    /// Ordered by the folder's version, and by name within a folder, rather than as listed, because the
    /// migrations are cumulative and a later one may alter a table an earlier one created.
    /// </remarks>
    internal static readonly string[] OptionalMigrations =
    [
        .. OptionalTableNames.Select(t => t.Migration)
            .Concat(OptionalColumnNames.Select(c => c.Migration))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(MigrationVersion)
            .ThenBy(m => m, StringComparer.Ordinal)
    ];

    /// <summary>
    /// The version folder a migration's file-name template sits in, as a version, so that folders
    /// order as releases do: <c>4.10</c> after <c>4.9</c>.
    /// </summary>
    internal static Version MigrationVersion(string migration) =>
        Version.Parse(migration.AsSpan(0, migration.IndexOf('/')));

    /// <summary>
    /// Every column 4.x requires on a table an earlier release already had, beside the migration
    /// under <c>database/migrations/</c> that adds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AllTableNames" /> is not enough on its own, and the gap is the one path where it
    /// matters most. A 3.x database is missing one <em>table</em> and six <em>columns</em>, so a
    /// table-level check passes everything but <c>PAUSED_JOB_GRPS</c> — and
    /// <see cref="SchemaProvisioning.CreateIfMissing" /> creates that one table, reports the schema
    /// validated, starts, and then fails every acquisition and every misfire pass for ever on a
    /// column that is not there. These are probed at startup too, so that database is refused before
    /// it can fire nothing.
    /// </para>
    /// <para>
    /// The list is the migrations' column additions and nothing else: a column every release had is
    /// present on any database that can be upgraded at all, and a whole table that is missing is
    /// <see cref="AllTableNames" />' business. <c>MigratedColumnTest</c> derives the same list from
    /// the generated scripts and fails when the two disagree, so a column added to a migration
    /// without being added here is a failing test rather than a silent hole in the check.
    /// </para>
    /// <para>
    /// Each entry names the migration that adds it, so the failure can point at the script the
    /// database in front of the reader actually needs — the 3.x-to-4.0 upgrade, 4.2's continuation
    /// columns, which a database created by 4.0 or 4.1 is missing, or 4.3's progress, overlap policy and
    /// pause columns, which one created by 4.2 is.
    /// </para>
    /// </remarks>
    internal static readonly (string Table, string Column, string Migration)[] MigratedColumnNames =
    [
        (TableTriggers, ColumnMisfireOriginalFireTime, Migration40),
        (TableTriggers, ColumnExecutionGroup, Migration40),
        (TableFiredTriggers, ColumnExecutionGroup, Migration40),
        (TableTriggers, ColumnPreferredNode, Migration40),
        (TableTriggers, ColumnPreferredNodeAuto, Migration40),
        (TableTriggers, ColumnRetryPolicy, Migration40),
        (TableTriggers, ColumnRetryAttempt, Migration40),
        (TableTriggers, ColumnContinuesTriggerName, Migration42),
        (TableTriggers, ColumnContinuesTriggerGroup, Migration42),
        (TableTriggers, ColumnContinuationCondition, Migration42),
        (TableFiredTriggers, ColumnProgress, Migration43),
        (TableFiredTriggers, ColumnProgressMessage, Migration43),
        (TableTriggers, ColumnOverlapPolicy, Migration43OverlapPolicy),
        (TableTriggers, ColumnPauseReason, Migration43PauseReason),
        (TableTriggers, ColumnPausedBy, Migration43PauseReason),
        (TableTriggers, ColumnPausedAt, Migration43PauseReason),
        (TablePausedTriggers, ColumnPauseReason, Migration43PauseReason),
        (TablePausedTriggers, ColumnPausedBy, Migration43PauseReason),
        (TablePausedTriggers, ColumnPausedAt, Migration43PauseReason),
        (TablePausedJobs, ColumnPauseReason, Migration43PauseReason),
        (TablePausedJobs, ColumnPausedBy, Migration43PauseReason),
        (TablePausedJobs, ColumnPausedAt, Migration43PauseReason),
        (TableSchedulerState, ColumnQuartzVersion, Migration46SchedulerVersion),
        (TableFiredTriggers, ColumnInterruptRequestedTime, Migration46FiredTriggerInterrupt),
        (TableTriggers, ColumnMisfireThreshold, Migration46TriggerMisfireThreshold),
        (TableTriggers, ColumnFixedDelay, Migration47TriggerFixedDelay),
        (TableFiredTriggers, ColumnOccurrenceTime, Migration49FiredTriggerOccurrence),
        (TableFiredTriggers, ColumnRetryAttempt, Migration49FiredTriggerOccurrence)
    ];

    // Table names
    /// <summary>
    /// The <c>JOB_DETAILS</c> table, without the table prefix.
    /// </summary>
    public const string TableJobDetails = "JOB_DETAILS";

    /// <summary>
    /// The <c>TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableTriggers = "TRIGGERS";

    /// <summary>
    /// The <c>SIMPLE_TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableSimpleTriggers = "SIMPLE_TRIGGERS";

    /// <summary>
    /// The <c>SIMPROP_TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableSimplePropertiesTriggers = "SIMPROP_TRIGGERS";

    /// <summary>
    /// The <c>CRON_TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableCronTriggers = "CRON_TRIGGERS";

    /// <summary>
    /// The <c>BLOB_TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableBlobTriggers = "BLOB_TRIGGERS";

    /// <summary>
    /// The <c>FIRED_TRIGGERS</c> table, without the table prefix.
    /// </summary>
    public const string TableFiredTriggers = "FIRED_TRIGGERS";

    /// <summary>
    /// The <c>CALENDARS</c> table, without the table prefix.
    /// </summary>
    public const string TableCalendars = "CALENDARS";

    /// <summary>
    /// The <c>PAUSED_TRIGGER_GRPS</c> table, without the table prefix.
    /// </summary>
    public const string TablePausedTriggers = "PAUSED_TRIGGER_GRPS";

    /// <summary>
    /// The <c>PAUSED_JOB_GRPS</c> table, without the table prefix.
    /// </summary>
    public const string TablePausedJobs = "PAUSED_JOB_GRPS";

    /// <summary>
    /// The <c>LOCKS</c> table, without the table prefix.
    /// </summary>
    public const string TableLocks = "LOCKS";

    /// <summary>
    /// The <c>SCHEDULER_STATE</c> table, without the table prefix.
    /// </summary>
    public const string TableSchedulerState = "SCHEDULER_STATE";

    /// <summary>
    /// The <c>EXECUTION_HISTORY</c> table, without the table prefix.
    /// </summary>
    public const string TableExecutionHistory = "EXECUTION_HISTORY";

    /// <summary>
    /// The <c>MISFIRE_HISTORY</c> table, without the table prefix.
    /// </summary>
    public const string TableMisfireHistory = "MISFIRE_HISTORY";

    /// <summary>
    /// The <c>JOB_STATUS</c> table, without the table prefix: one row per job, rolled up from
    /// <see cref="TableExecutionHistory" /> as each row is written.
    /// </summary>
    /// <remarks>
    /// Created by the optional 4.4 migration, and read and written only by a store keeping its
    /// execution history in the database.
    /// </remarks>
    public const string TableJobStatus = "JOB_STATUS";

    /// <summary>
    /// The <c>TRIGGER_STATUS</c> table, without the table prefix: one row per trigger, rolled up as
    /// <see cref="TableJobStatus" /> is, from the firings of that trigger's own key.
    /// </summary>
    /// <remarks>
    /// Created by the optional 4.9 migration, and read and written only by a store keeping its
    /// execution history in the database. Its columns are <see cref="TableJobStatus" />'s, keyed by
    /// <see cref="ColumnTriggerGroup" /> and <see cref="ColumnTriggerName" />.
    /// </remarks>
    public const string TableTriggerStatus = "TRIGGER_STATUS";

    // TableJobDetails columns names
    /// <summary>
    /// The <c>SCHED_NAME</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnSchedulerName = "SCHED_NAME";

    /// <summary>
    /// The <c>JOB_NAME</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnJobName = "JOB_NAME";

    /// <summary>
    /// The <c>JOB_GROUP</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnJobGroup = "JOB_GROUP";

    /// <summary>
    /// The <c>IS_DURABLE</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnIsDurable = "IS_DURABLE";

    /// <summary>
    /// The <c>IS_NONCONCURRENT</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnIsNonConcurrent = "IS_NONCONCURRENT";

    /// <summary>
    /// The <c>IS_UPDATE_DATA</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnIsUpdateData = "IS_UPDATE_DATA";

    /// <summary>
    /// The <c>REQUESTS_RECOVERY</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnRequestsRecovery = "REQUESTS_RECOVERY";

    /// <summary>
    /// The <c>JOB_DATA</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnJobDataMap = "JOB_DATA";

    /// <summary>
    /// The <c>JOB_CLASS_NAME</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnJobClass = "JOB_CLASS_NAME";

    /// <summary>
    /// The <c>DESCRIPTION</c> column of <see cref="TableJobDetails" />.
    /// </summary>
    public const string ColumnDescription = "DESCRIPTION";

    // TableTriggers columns names
    /// <summary>
    /// The <c>TRIGGER_NAME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnTriggerName = "TRIGGER_NAME";

    /// <summary>
    /// The <c>TRIGGER_GROUP</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnTriggerGroup = "TRIGGER_GROUP";

    /// <summary>
    /// The <c>NEXT_FIRE_TIME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnNextFireTime = "NEXT_FIRE_TIME";

    /// <summary>
    /// The <c>PREV_FIRE_TIME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnPreviousFireTime = "PREV_FIRE_TIME";

    /// <summary>
    /// The <c>TRIGGER_STATE</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnTriggerState = "TRIGGER_STATE";

    /// <summary>
    /// The <c>TRIGGER_TYPE</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnTriggerType = "TRIGGER_TYPE";

    /// <summary>
    /// The <c>START_TIME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnStartTime = "START_TIME";

    /// <summary>
    /// The <c>END_TIME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnEndTime = "END_TIME";

    /// <summary>
    /// The <c>MISFIRE_INSTR</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnMisfireInstruction = "MISFIRE_INSTR";

    /// <summary>
    /// The <c>PRIORITY</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnPriority = "PRIORITY";

    /// <summary>
    /// The <c>MISFIRE_ORIG_FIRE_TIME</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnMisfireOriginalFireTime = "MISFIRE_ORIG_FIRE_TIME";

    /// <summary>
    /// The <c>EXECUTION_GROUP</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnExecutionGroup = "EXECUTION_GROUP";

    /// <summary>
    /// The <c>PREFERRED_NODE</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnPreferredNode = "PREFERRED_NODE";

    /// <summary>
    /// The <c>PREFERRED_NODE_AUTO</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnPreferredNodeAuto = "PREFERRED_NODE_AUTO";

    // Retry columns, added by the 4.0 schema so that no later release has to add a column to
    // QRTZ_TRIGGERS. No statement selects or writes them yet (#3520).
    /// <summary>
    /// The <c>RETRY_POLICY</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnRetryPolicy = "RETRY_POLICY";

    /// <summary>
    /// The <c>RETRY_ATTEMPT</c> column of <see cref="TableTriggers" />.
    /// </summary>
    public const string ColumnRetryAttempt = "RETRY_ATTEMPT";

    // The continuation columns, added by the 4.2 schema migration. All three are nullable with no
    // default, which is what lets a 4.1 node keep running against a migrated database (#3805).
    /// <summary>
    /// The <c>CONTINUES_TRIGGER_NAME</c> column of <see cref="TableTriggers" />: the name of the
    /// trigger whose firing this one waits for.
    /// </summary>
    public const string ColumnContinuesTriggerName = "CONTINUES_TRIGGER_NAME";

    /// <summary>
    /// The <c>CONTINUES_TRIGGER_GROUP</c> column of <see cref="TableTriggers" />: the group of the
    /// trigger whose firing this one waits for.
    /// </summary>
    public const string ColumnContinuesTriggerGroup = "CONTINUES_TRIGGER_GROUP";

    /// <summary>
    /// The <c>CONTINUATION_CONDITION</c> column of <see cref="TableTriggers" />: the integer of the
    /// <see cref="Quartz.ContinuationCondition" /> flags that release the wait.
    /// </summary>
    public const string ColumnContinuationCondition = "CONTINUATION_CONDITION";

    /// <summary>
    /// The <c>OVERLAP_POLICY</c> column of <see cref="TableTriggers" />: the integer of the trigger's
    /// <c>OverlapPolicy</c>, where <see langword="null" /> is <c>OverlapPolicy.Default</c>.
    /// </summary>
    public const string ColumnOverlapPolicy = "OVERLAP_POLICY";

    /// <summary>
    /// The <c>MISFIRE_THRESHOLD</c> column of <see cref="TableTriggers" />: the trigger's own
    /// <see cref="ITrigger.MisfireThreshold" /> in milliseconds, where <see langword="null" /> is the
    /// store's (#4070).
    /// </summary>
    public const string ColumnMisfireThreshold = "MISFIRE_THRESHOLD";

    /// <summary>
    /// The <c>FIXED_DELAY</c> column of <see cref="TableTriggers" />: whether a simple trigger
    /// measures its interval from the previous run's completion
    /// (<see cref="ISimpleTrigger.MeasureIntervalFromCompletion" />), where <see langword="null" /> is a
    /// fixed rate (#4140).
    /// </summary>
    public const string ColumnFixedDelay = "FIXED_DELAY";

    /// <summary>
    /// The <c>PAUSE_REASON</c> column of <see cref="TableTriggers" />, <see cref="TablePausedTriggers" />
    /// and <see cref="TablePausedJobs" />: why the row was paused, cut to 250 characters.
    /// </summary>
    public const string ColumnPauseReason = "PAUSE_REASON";

    /// <summary>
    /// The <c>PAUSED_BY</c> column of <see cref="TableTriggers" />, <see cref="TablePausedTriggers" />
    /// and <see cref="TablePausedJobs" />: who asked for the pause, cut to 200 characters.
    /// </summary>
    public const string ColumnPausedBy = "PAUSED_BY";

    /// <summary>
    /// The <c>PAUSED_AT</c> column of <see cref="TableTriggers" />, <see cref="TablePausedTriggers" />
    /// and <see cref="TablePausedJobs" />: when the pause was made, in ticks. <see langword="null" /> on a
    /// row a 4.2 node paused.
    /// </summary>
    public const string ColumnPausedAt = "PAUSED_AT";

    // TableSimpleTriggers columns names
    /// <summary>
    /// The <c>REPEAT_COUNT</c> column of <see cref="TableSimpleTriggers" />.
    /// </summary>
    public const string ColumnRepeatCount = "REPEAT_COUNT";

    /// <summary>
    /// The <c>REPEAT_INTERVAL</c> column of <see cref="TableSimpleTriggers" />.
    /// </summary>
    public const string ColumnRepeatInterval = "REPEAT_INTERVAL";

    /// <summary>
    /// The <c>TIMES_TRIGGERED</c> column of <see cref="TableSimpleTriggers" />.
    /// </summary>
    public const string ColumnTimesTriggered = "TIMES_TRIGGERED";

    // TableCronTriggers columns names
    /// <summary>
    /// The <c>CRON_EXPRESSION</c> column of <see cref="TableCronTriggers" />.
    /// </summary>
    public const string ColumnCronExpression = "CRON_EXPRESSION";

    // TableBlobTriggers columns names
    /// <summary>
    /// The <c>BLOB_DATA</c> column of <see cref="TableBlobTriggers" />.
    /// </summary>
    public const string ColumnBlob = "BLOB_DATA";

    /// <summary>
    /// The <c>TIME_ZONE_ID</c> column of <see cref="TableBlobTriggers" />.
    /// </summary>
    public const string ColumnTimeZoneId = "TIME_ZONE_ID";

    // TableFiredTriggers columns names
    /// <summary>
    /// The <c>INSTANCE_NAME</c> column of <see cref="TableFiredTriggers" />.
    /// </summary>
    public const string ColumnInstanceName = "INSTANCE_NAME";

    /// <summary>
    /// The <c>FIRED_TIME</c> column of <see cref="TableFiredTriggers" />.
    /// </summary>
    public const string ColumnFiredTime = "FIRED_TIME";

    /// <summary>
    /// The <c>SCHED_TIME</c> column of <see cref="TableFiredTriggers" />.
    /// </summary>
    public const string ColumnScheduledTime = "SCHED_TIME";

    /// <summary>
    /// The <c>OCCURRENCE_TIME</c> column of <see cref="TableFiredTriggers" />: the occurrence the
    /// firing serves, in ticks like <see cref="ColumnScheduledTime" />, and <c>NULL</c> on a row a
    /// node older than 4.9 wrote, which reads as the time the attempt was due (#4272).
    /// </summary>
    public const string ColumnOccurrenceTime = "OCCURRENCE_TIME";

    /// <summary>
    /// The <c>ENTRY_ID</c> column of <see cref="TableFiredTriggers" />.
    /// </summary>
    public const string ColumnEntryId = "ENTRY_ID";

    /// <summary>
    /// The <c>STATE</c> column of <see cref="TableFiredTriggers" />.
    /// </summary>
    public const string ColumnEntryState = "STATE";

    // The progress columns, added by the 4.3 schema migration. Both are nullable with no default, so
    // a 4.2 node keeps running against a migrated database and its firings read as having reported
    // nothing (#3874).
    /// <summary>
    /// The <c>PROGRESS</c> column of <see cref="TableFiredTriggers" />: the percentage a running job
    /// last reported through <c>IJobExecutionContext.ReportProgress</c>.
    /// </summary>
    public const string ColumnProgress = "PROGRESS";

    /// <summary>
    /// The <c>PROGRESS_MESSAGE</c> column of <see cref="TableFiredTriggers" />: the message a running
    /// job last reported beside its percentage.
    /// </summary>
    public const string ColumnProgressMessage = "PROGRESS_MESSAGE";

    /// <summary>
    /// The <c>INTERRUPT_REQUESTED_TIME</c> column of <see cref="TableFiredTriggers" />: when an interrupt
    /// of the firing was requested from another node, in ticks, and <c>NULL</c> while nobody has asked.
    /// The node running the firing reads it at every check-in (#4071).
    /// </summary>
    public const string ColumnInterruptRequestedTime = "INTERRUPT_REQUESTED_TIME";

    // TableCalendars columns names
    /// <summary>
    /// The <c>CALENDAR_NAME</c> column of <see cref="TableCalendars" />.
    /// </summary>
    public const string ColumnCalendarName = "CALENDAR_NAME";

    /// <summary>
    /// The <c>CALENDAR</c> column of <see cref="TableCalendars" />.
    /// </summary>
    public const string ColumnCalendar = "CALENDAR";

    // TableLocks columns names
    /// <summary>
    /// The <c>LOCK_NAME</c> column of <see cref="TableLocks" />.
    /// </summary>
    public const string ColumnLockName = "LOCK_NAME";

    // TableSchedulerState columns names
    /// <summary>
    /// The <c>LAST_CHECKIN_TIME</c> column of <see cref="TableSchedulerState" />.
    /// </summary>
    public const string ColumnLastCheckinTime = "LAST_CHECKIN_TIME";

    /// <summary>
    /// The <c>CHECKIN_INTERVAL</c> column of <see cref="TableSchedulerState" />.
    /// </summary>
    public const string ColumnCheckinInterval = "CHECKIN_INTERVAL";

    /// <summary>
    /// The <c>QUARTZ_VERSION</c> column of <see cref="TableSchedulerState" />: the Quartz version the node
    /// runs, as major.minor.patch, stamped at every check-in since 4.6 and <c>NULL</c> on a row an older
    /// node wrote (#4067).
    /// </summary>
    public const string ColumnQuartzVersion = "QUARTZ_VERSION";

    // TableExecutionHistory and TableMisfireHistory columns names
    /// <summary>
    /// The <c>RUN_TIME</c> column of <see cref="TableExecutionHistory" />, in ticks.
    /// </summary>
    /// <remarks>
    /// Ticks rather than the whole milliseconds every other duration here is kept as: a job's run
    /// time is whatever the clock measured, and <see cref="IDbAccessor.GetDbTimeSpanValue" /> refuses
    /// a value that would not survive that round trip.
    /// </remarks>
    public const string ColumnRunTime = "RUN_TIME";

    /// <summary>
    /// The <c>SUCCEEDED</c> column of <see cref="TableExecutionHistory" />.
    /// </summary>
    public const string ColumnSucceeded = "SUCCEEDED";

    /// <summary>
    /// The <c>ERROR_MESSAGE</c> column of <see cref="TableExecutionHistory" />.
    /// </summary>
    public const string ColumnErrorMessage = "ERROR_MESSAGE";

    /// <summary>
    /// The <c>RETRY_SCHEDULED</c> column of <see cref="TableExecutionHistory" />: whether the trigger
    /// answered this failure with another attempt, so the occurrence was not finished.
    /// </summary>
    /// <remarks>
    /// Beside <see cref="ColumnRetryAttempt" />, which this table reuses from
    /// <see cref="TableTriggers" /> for the attempt the row is of. The two together are what lets a
    /// history page tell "failed, retrying" from "failed, and that was the last word" without
    /// reconstructing the occurrence from its rows.
    /// </remarks>
    public const string ColumnRetryScheduled = "RETRY_SCHEDULED";

    /// <summary>
    /// The <c>EXECUTION_LOG</c> column of <see cref="TableExecutionHistory" />: the log lines the job
    /// wrote while it ran, when the scheduler captures them.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.3 migration, and never read by the history listing: only
    /// <c>IExecutionHistoryStore.GetExecution</c> selects it.
    /// </remarks>
    public const string ColumnExecutionLog = "EXECUTION_LOG";

    /// <summary>
    /// The <c>MISFIRE_TIME</c> column of <see cref="TableMisfireHistory" />: when the misfire was
    /// noticed, which is not a firing and so is not <see cref="ColumnFiredTime" />.
    /// </summary>
    public const string ColumnMisfireTime = "MISFIRE_TIME";

    /// <summary>
    /// The <c>REASON</c> column of <see cref="TableMisfireHistory" />: the integer of the
    /// <c>MisfireReason</c> the firing was missed for, where <see langword="null" /> is
    /// <c>MisfireReason.Missed</c>.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.3 migration.
    /// </remarks>
    public const string ColumnMisfireReason = "REASON";

    /// <summary>
    /// The <c>RESULT</c> column of <see cref="TableExecutionHistory" />: the integer of the run's
    /// <c>JobRunResult</c>.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration. <see langword="null" /> on a row a 4.3 node wrote, whose
    /// outcome is <see cref="ColumnSucceeded" />.
    /// </remarks>
    public const string ColumnResult = "RESULT";

    /// <summary>
    /// The <c>SUMMARY</c> column of <see cref="TableExecutionHistory" />: the one line the run reported,
    /// cut as <see cref="ColumnErrorMessage" /> is.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration.
    /// </remarks>
    public const string ColumnSummary = "SUMMARY";

    /// <summary>
    /// The <c>METRICS</c> column of <see cref="TableExecutionHistory" />: the values the run reported,
    /// as JSON.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration.
    /// </remarks>
    public const string ColumnMetrics = "METRICS";

    /// <summary>
    /// The <c>MANUAL</c> column of <see cref="TableExecutionHistory" />: whether <c>TriggerJob</c> fired
    /// the run.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration, nullable as every 4.x migration's column is.
    /// </remarks>
    public const string ColumnManual = "MANUAL";

    /// <summary>
    /// The <c>FIRE_INSTANCE_ID</c> column of <see cref="TableExecutionHistory" />: the firing's id, which
    /// links the row to its span and log scope.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration. Neither unique nor indexed: a fire instance id is not
    /// durable across a restart.
    /// </remarks>
    public const string ColumnFireInstanceId = "FIRE_INSTANCE_ID";

    /// <summary>
    /// The <c>JOB_INPUT</c> column of <see cref="TableExecutionHistory" />: the run's input, the string the
    /// scheduler stored under <see cref="SchedulerConstants.JobInput" />.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration, and written only with
    /// <see cref="ExecutionHistoryOptions.RecordInput" />. Never read by the history listing: only
    /// <c>IExecutionHistoryStore.GetExecution</c> selects it.
    /// </remarks>
    public const string ColumnJobInput = "JOB_INPUT";

    /// <summary>
    /// The <c>JOB_INPUT_TOO_LARGE</c> column of <see cref="TableExecutionHistory" />: whether the run's input
    /// was over <see cref="ExecutionHistoryOptions.MaxInputBytes" />, and so not kept.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.4 migration, nullable as every 4.x migration's column is.
    /// </remarks>
    public const string ColumnJobInputTooLarge = "JOB_INPUT_TOO_LARGE";

    /// <summary>
    /// The <c>DUE_TIME</c> column of <see cref="TableExecutionHistory" />: when the run was due, the
    /// occurrence it serves, in UTC ticks, as the table's <see cref="ColumnFiredTime" /> holds when it fired.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.9 migration. <see langword="null" /> on a row a 4.8 node wrote.
    /// </remarks>
    public const string ColumnDueTime = "DUE_TIME";

    /// <summary>
    /// The <c>START_DELAY</c> column of <see cref="TableExecutionHistory" />: how late the run's job
    /// started, in ticks, as <see cref="ColumnRunTime" /> holds its duration.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.9 migration. <see langword="null" /> on a row a 4.8 node wrote.
    /// </remarks>
    public const string ColumnStartDelay = "START_DELAY";

    /// <summary>
    /// The <c>ORIGIN</c> column of <see cref="TableExecutionHistory" />: the integer of the run's
    /// <c>FiringOrigin</c>.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.9 migration. <see langword="null" /> on a row a 4.8 node wrote.
    /// </remarks>
    public const string ColumnOrigin = "ORIGIN";

    /// <summary>
    /// The <c>EXCEPTION_TYPE</c> column of <see cref="TableExecutionHistory" />: the full name of the type
    /// of what the job threw.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.9 migration. <see langword="null" /> on a row a 4.8 node wrote, and on one
    /// whose job did not throw.
    /// </remarks>
    public const string ColumnExceptionType = "EXCEPTION_TYPE";

    /// <summary>
    /// The <c>REQUESTED_BY</c> column of <see cref="TableExecutionHistory" />: who asked for a manual or
    /// backfill run, cut to <see cref="TriggerJobOptions.MaxRequestedByLength" />.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.10 migration. <see langword="null" /> on a scheduled run, on a manual or
    /// backfill run nobody named, and on a row a 4.9 node wrote.
    /// </remarks>
    public const string ColumnRequestedBy = "REQUESTED_BY";

    /// <summary>
    /// The <c>ITEMS</c> column of <see cref="TableExecutionHistory" />: the items a run reported, as a JSON array
    /// of at most <see cref="JobRunReport.MaxItemsLength" />, failed ones first.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.10 migration, and read only by the single-entry read. <see langword="null" /> on a
    /// run that reported no items and on a row a 4.9 node wrote.
    /// </remarks>
    public const string ColumnItems = "ITEMS";

    /// <summary>
    /// The <c>ITEM_COUNT</c> column of <see cref="TableExecutionHistory" />: how many items a run reported.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.10 migration. <see langword="null" /> as <see cref="ColumnItems" /> is.
    /// </remarks>
    public const string ColumnItemCount = "ITEM_COUNT";

    /// <summary>
    /// The <c>FAILED_ITEM_COUNT</c> column of <see cref="TableExecutionHistory" />: how many of a run's items
    /// failed, which the "with failed items" filter reads.
    /// </summary>
    /// <remarks>
    /// Added by the optional 4.10 migration. <see langword="null" /> as <see cref="ColumnItems" /> is.
    /// </remarks>
    public const string ColumnFailedItemCount = "FAILED_ITEM_COUNT";

    // TableJobStatus columns names
    /// <summary>
    /// The <c>FIRST_FIRED_TIME</c> column of <see cref="TableJobStatus" />: when the job first fired.
    /// </summary>
    public const string ColumnFirstFiredTime = "FIRST_FIRED_TIME";

    /// <summary>
    /// The <c>LAST_FIRED_TIME</c> column of <see cref="TableJobStatus" />: when the last run fired.
    /// </summary>
    public const string ColumnLastFiredTime = "LAST_FIRED_TIME";

    /// <summary>
    /// The <c>LAST_RESULT</c> column of <see cref="TableJobStatus" />: the last run's result, as
    /// <see cref="ColumnResult" /> holds it.
    /// </summary>
    public const string ColumnLastResult = "LAST_RESULT";

    /// <summary>
    /// The <c>LAST_RUN_TIME</c> column of <see cref="TableJobStatus" />: how long the last run took, in
    /// ticks, as <see cref="ColumnRunTime" />.
    /// </summary>
    public const string ColumnLastRunTime = "LAST_RUN_TIME";

    /// <summary>
    /// The <c>LAST_INSTANCE_NAME</c> column of <see cref="TableJobStatus" />: the node that ran it.
    /// </summary>
    public const string ColumnLastInstanceName = "LAST_INSTANCE_NAME";

    /// <summary>
    /// The <c>LAST_ENTRY_ID</c> column of <see cref="TableJobStatus" />: the last run's history row.
    /// </summary>
    public const string ColumnLastEntryId = "LAST_ENTRY_ID";

    /// <summary>
    /// The <c>LAST_SUMMARY</c> column of <see cref="TableJobStatus" />: the last run's
    /// <see cref="ColumnSummary" />.
    /// </summary>
    public const string ColumnLastSummary = "LAST_SUMMARY";

    /// <summary>
    /// The <c>LAST_SUCCESS_TIME</c> column of <see cref="TableJobStatus" />: when a run last succeeded.
    /// </summary>
    public const string ColumnLastSuccessTime = "LAST_SUCCESS_TIME";

    /// <summary>
    /// The <c>LAST_FAILURE_TIME</c> column of <see cref="TableJobStatus" />: when a run last failed.
    /// </summary>
    public const string ColumnLastFailureTime = "LAST_FAILURE_TIME";

    /// <summary>
    /// The <c>LAST_FAILURE_MESSAGE</c> column of <see cref="TableJobStatus" />: what the last failed run
    /// said, as <see cref="ColumnErrorMessage" /> holds it.
    /// </summary>
    public const string ColumnLastFailureMessage = "LAST_FAILURE_MESSAGE";

    /// <summary>
    /// The <c>CONSECUTIVE_FAILURES</c> column of <see cref="TableJobStatus" />: how many runs in a row
    /// have failed.
    /// </summary>
    public const string ColumnConsecutiveFailures = "CONSECUTIVE_FAILURES";

    /// <summary>
    /// The <c>RUN_COUNT</c> column of <see cref="TableJobStatus" />: how many runs the rollup counted.
    /// </summary>
    public const string ColumnRunCount = "RUN_COUNT";

    /// <summary>
    /// The <c>FAILURE_COUNT</c> column of <see cref="TableJobStatus" />: how many of them failed.
    /// </summary>
    public const string ColumnFailureCount = "FAILURE_COUNT";

    // PARAMETER NAMES A DIALECT DELEGATE HAS TO AGREE WITH

    /// <summary>
    /// The name of the parameter carrying how many rows a page skips.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="StdAdoDelegate.ApplyPaging" /> splices these two names into the statement and
    /// <see cref="StdAdoDelegate.AddPagingParameters" /> binds them, and a delegate that overrides one
    /// of those members has to spell the same names in the other — so they are a contract between two
    /// assemblies, not one delegate's private detail. They are here rather than only on the internal
    /// list Quartz's own statements use, because this class is where the names a delegate must agree
    /// with already live.
    /// </para>
    /// <para>
    /// The value is the bare name; the statement carries it prefixed, as <c>"@" + ParameterPageSkip</c>.
    /// </para>
    /// </remarks>
    public const string ParameterPageSkip = "pageSkip";

    /// <summary>
    /// The name of the parameter carrying how many rows a page reads.
    /// </summary>
    /// <remarks>
    /// The other half of the pair <see cref="ParameterPageSkip" /> describes. It is absent from the
    /// statement altogether when the caller asked for an unbounded page.
    /// </remarks>
    public const string ParameterPageTake = "pageTake";

    // MISC CONSTANTS
    /// <summary>
    /// The table prefix a store uses when the configuration names none.
    /// </summary>
    public const string DefaultTablePrefix = "QRTZ_";

    // STATES
    /// <summary>
    /// The stored state of a trigger waiting for its next fire time.
    /// </summary>
    public const string StateWaiting = "WAITING";

    /// <summary>
    /// The stored state of a trigger acquired by a node, which will fire it.
    /// </summary>
    public const string StateAcquired = "ACQUIRED";

    /// <summary>
    /// The stored state of a trigger firing now.
    /// </summary>
    public const string StateExecuting = "EXECUTING";

    /// <summary>
    /// The stored state of a trigger finished and will not fire again.
    /// </summary>
    public const string StateComplete = "COMPLETE";

    /// <summary>
    /// The stored state of a trigger held back because another firing of its non-concurrent job is running.
    /// </summary>
    public const string StateBlocked = "BLOCKED";

    /// <summary>
    /// The stored state of a trigger in error, and will not fire until it is reset.
    /// </summary>
    public const string StateError = "ERROR";

    /// <summary>
    /// The stored state of a trigger paused.
    /// </summary>
    public const string StatePaused = "PAUSED";

    /// <summary>
    /// The stored state of a trigger paused and blocked at once, so resuming it leaves it blocked.
    /// </summary>
    public const string StatePausedBlocked = "PAUSED_BLOCKED";

    /// <summary>
    /// The stored state of a trigger deleted, which is a transient marker rather than a resting state.
    /// </summary>
    public const string StateDeleted = "DELETED";

    /// <summary>
    /// The stored state of a trigger waiting for another trigger's firing to end.
    /// </summary>
    /// <remarks>
    /// No statement of the acquisition, misfire or cluster-recovery paths names it, which is what makes
    /// an awaiting row invisible to a 4.1 node in a mixed cluster: those paths select WAITING, and
    /// recovery touches ACQUIRED and BLOCKED. An unrecognised state string reads as
    /// <see cref="Quartz.Extensibility.StoredTriggerState.Waiting" /> on such a node, so it merely
    /// <em>reports</em> the trigger as normal. What it cannot do is settle one.
    /// </remarks>
    public const string StateAwaiting = "AWAITING";

    /// <summary>
    /// The group name a store records in the paused-groups table to mean that every group is paused,
    /// including the ones added next.
    /// </summary>
    public const string AllGroupsPaused = "_$_ALL_GROUPS_PAUSED_$_";

    // TRIGGER TYPES
    /// <summary>
    /// Simple Trigger type.
    /// </summary>
    public const string TriggerTypeSimple = "SIMPLE";

    /// <summary>
    /// Cron Trigger type.
    /// </summary>
    public const string TriggerTypeCron = "CRON";

    /// <summary>
    /// Calendar Interval Trigger type.
    /// </summary>
    public const string TriggerTypeCalendarInterval = "CAL_INT";

    /// <summary>
    /// Daily Time Interval Trigger type.
    /// </summary>
    public const string TriggerTypeDailyTimeInterval = "DAILY_I";

    /// <summary>
    /// Recurrence (RRULE) Trigger type.
    /// </summary>
    public const string TriggerTypeRecurrence = "RECUR";

    /// <summary>
    /// A general blob Trigger type.
    /// </summary>
    public const string TriggerTypeBlob = "BLOB";
}