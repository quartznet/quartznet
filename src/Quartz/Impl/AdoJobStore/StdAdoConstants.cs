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

using System.Globalization;
using System.Text;

using Quartz.Extensibility;

using static System.FormattableString;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// The SQL statement templates <see cref="StdAdoDelegate" /> and the dialect delegates issue.
/// </summary>
/// <remarks>
/// Internal on purpose: the exact text of a statement is not a contract. The schema it addresses is,
/// and that lives in <see cref="AdoConstants" />, which stays public.
/// </remarks>
/// <author><a href="mailto:jeff@binaryfeed.org">Jeffrey Wescott</a></author>
/// <author>Marko Lahma (.NET)</author>
internal static class StdAdoConstants
{
    public const string TablePrefixSubst = "{0}";

    /// <summary>
    /// The statements that ask whether the schema is there: one for each table, and for each column
    /// 4.x added to a table 3.x already had, one for its table and one for the column.
    /// </summary>
    /// <remarks>
    /// <c>WHERE 1 = 0</c> on every one, a syntax every dialect takes and a plan every one of them
    /// answers without reading a row: what is being asked is whether the name resolves, not what is
    /// under it. A table probe that read the table used to wait behind any row another node held
    /// locked, and on a clustered SQL Server without READ_COMMITTED_SNAPSHOT it timed out and refused
    /// to start a node whose schema was complete (#4609). Schema validation sends them, and so does
    /// provisioning when it asks whose schema it has found.
    /// </remarks>
    internal static readonly (string Table, string Probe)[] SchemaTableProbes =
    [
        .. AdoConstants.AllTableNames.Select(t => (t, Invariant($"SELECT 1 FROM {TablePrefixSubst}{t} WHERE 1 = 0")))
    ];

    /// <inheritdoc cref="SchemaTableProbes" />
    internal static readonly (string Table, string Column, string Migration, string TableProbe, string ColumnProbe)[] MigratedColumnProbes =
    [
        .. AdoConstants.MigratedColumnNames.Select(c =>
        (
            c.Table,
            c.Column,
            c.Migration,
            Invariant($"SELECT 1 FROM {TablePrefixSubst}{c.Table} WHERE 1 = 0"),
            Invariant($"SELECT {c.Column} FROM {TablePrefixSubst}{c.Table} WHERE 1 = 0")
        ))
    ];

    /// <summary>
    /// Escape character for the group-name patterns <c>StdAdoDelegate.ToSqlLikeClause</c> produces, so
    /// that a group literally named <c>50%</c> or <c>a_b</c> matches itself instead of acting as a
    /// wildcard.
    /// </summary>
    /// <remarks>
    /// Deliberately not the conventional backslash: MySQL applies C-style escaping inside string
    /// literals, where <c>ESCAPE '\'</c> is a syntax error (it would need <c>ESCAPE '\\'</c>, which in
    /// turn is wrong everywhere else). <c>!</c> is an ordinary character in a string literal on every
    /// supported dialect, so one statement text serves them all.
    /// </remarks>
    public const char SqlLikeEscapeCharacter = '!';

    /// <summary>
    /// The ANSI <c>ESCAPE</c> clause naming <see cref="SqlLikeEscapeCharacter" />. Every statement that
    /// binds a pattern from <c>StdAdoDelegate.ToSqlLikeClause</c> ends its LIKE with this.
    /// </summary>
    /// <remarks>
    /// <c>ESCAPE</c> is ANSI SQL and is accepted by SQL Server, PostgreSQL, MySQL, SQLite, Oracle and
    /// Firebird alike.
    /// </remarks>
    public static readonly string SqlLikeEscapeClause = Invariant($" ESCAPE '{SqlLikeEscapeCharacter}'");

    // DELETE
    public static readonly string SqlDeleteBlobTrigger =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableBlobTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlDeleteCalendar =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    public static readonly string SqlDeleteCronTrigger =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableCronTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlDeleteFiredTrigger =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.TriggerEntryId}");

    /// <summary>
    /// Deletes every fired trigger of the scheduler; the caller appends the predicates of a
    /// <see cref="FiredTriggerQuery" /> to narrow it.
    /// </summary>
    public static readonly string SqlDeleteFiredTriggers =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlDeleteJobDetail =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlDeletePausedTriggerGroupEquals =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlDeletePausedTriggerGroupLike =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlDeletePausedJobGroupEquals =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlDeletePausedJobGroupLike =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} LIKE @{SqlParameters.JobGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlDeleteSchedulerState =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableSchedulerState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}");

    public static readonly string SqlDeleteSimpleTrigger =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlDeleteTrigger =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// <see cref="SqlDeleteTrigger" /> narrowed to the discriminator a read found (#4066): the base of
    /// <see cref="SqlDeleteTriggerAsRead" />, which holds it to the read's fire time as well, since a
    /// replacement of the same type carries the same discriminator (#4399). Binds the key, then the
    /// discriminator.
    /// </summary>
    public static readonly string SqlDeleteTriggerOfType =
        SqlDeleteTrigger + Invariant($" AND {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}");

    /// <summary>
    /// The fired rows of a trigger whose row is gone: what a deletion sweeps after deleting the row, as
    /// one statement that sweeps nothing while a row — the one read, or a replacement — is still there,
    /// so that another node's firing of the replacement keeps its row (#4066).
    /// </summary>
    public static readonly string SqlDeleteFiredTriggersOfDeletedTrigger =
        SqlDeleteFiredTriggers
        + Invariant($" AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}")
        + Invariant($" AND NOT EXISTS (SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = {TablePrefixSubst}{AdoConstants.TableFiredTriggers}.{AdoConstants.ColumnSchedulerName} AND t.{AdoConstants.ColumnTriggerName} = {TablePrefixSubst}{AdoConstants.TableFiredTriggers}.{AdoConstants.ColumnTriggerName} AND t.{AdoConstants.ColumnTriggerGroup} = {TablePrefixSubst}{AdoConstants.TableFiredTriggers}.{AdoConstants.ColumnTriggerGroup})");

    public static readonly string SqlDeleteAllSimpleTriggers = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllSimpropTriggers = Invariant($"DELETE FROM {TablePrefixSubst}SIMPROP_TRIGGERS WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllCronTriggers = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableCronTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllBlobTriggers = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableBlobTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllTriggers = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllJobDetails = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllCalendars = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllPausedTriggerGrps = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");
    public static readonly string SqlDeleteAllPausedJobGrps = Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    // INSERT

    public static readonly string SqlInsertBlobTrigger =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableBlobTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnBlob})  VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.Blob})");

    public static readonly string SqlInsertCalendar =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableCalendars} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnCalendarName}, {AdoConstants.ColumnCalendar})  VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.CalendarName}, @{SqlParameters.Calendar})");

    public static readonly string SqlInsertCronTrigger =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableCronTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnCronExpression}, {AdoConstants.ColumnTimeZoneId}) VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.TriggerCronExpression}, @{SqlParameters.TriggerTimeZone})");

    public static readonly string SqlInsertFiredTrigger =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableFiredTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnEntryId}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnEntryState}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnIsNonConcurrent}, {AdoConstants.ColumnRequestsRecovery}, {AdoConstants.ColumnPriority}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnOccurrenceTime}, {AdoConstants.ColumnRetryAttempt}) VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerEntryId}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.TriggerInstanceName}, @{SqlParameters.TriggerFireTime}, @{SqlParameters.TriggerScheduledTime}, @{SqlParameters.TriggerState}, @{SqlParameters.TriggerJobName}, @{SqlParameters.TriggerJobGroup}, @{SqlParameters.TriggerJobStateful}, @{SqlParameters.TriggerJobRequestsRecovery}, @{SqlParameters.TriggerPriority}, @{SqlParameters.TriggerExecutionGroup}, @{SqlParameters.TriggerOccurrenceTime}, @{SqlParameters.TriggerFiredRetryAttempt})");

    public static readonly string SqlInsertJobDetail =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableJobDetails} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnDescription}, {AdoConstants.ColumnJobClass}, {AdoConstants.ColumnIsDurable}, {AdoConstants.ColumnIsNonConcurrent}, {AdoConstants.ColumnIsUpdateData}, {AdoConstants.ColumnRequestsRecovery}, {AdoConstants.ColumnJobDataMap})  VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.JobName}, @{SqlParameters.JobGroup}, @{SqlParameters.JobDescription}, @{SqlParameters.JobType}, @{SqlParameters.JobDurable}, @{SqlParameters.JobVolatile}, @{SqlParameters.JobStateful}, @{SqlParameters.JobRequestsRecovery}, @{SqlParameters.JobDataMap})");

    public static readonly string SqlInsertPausedTriggerGroup =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TablePausedTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerGroup}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerGroup})");

    public static readonly string SqlInsertPausedJobGroup =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TablePausedJobs} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnJobGroup}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.JobGroup})");

    public static readonly string SqlInsertSchedulerState =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableSchedulerState} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnLastCheckinTime}, {AdoConstants.ColumnCheckinInterval}, {AdoConstants.ColumnQuartzVersion}) VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.InstanceName}, @{SqlParameters.LastCheckinTime}, @{SqlParameters.CheckinInterval}, @{SqlParameters.QuartzVersion})");

    public static readonly string SqlInsertSimpleTrigger =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnRepeatCount}, {AdoConstants.ColumnRepeatInterval}, {AdoConstants.ColumnTimesTriggered})  VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.TriggerRepeatCount}, @{SqlParameters.TriggerRepeatInterval}, @{SqlParameters.TriggerTimesTriggered})");

    public static readonly string SqlInsertTrigger =
        Invariant($@"INSERT INTO {TablePrefixSubst}{AdoConstants.TableTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnDescription}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnPreviousFireTime}, {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnTriggerType}, {AdoConstants.ColumnStartTime}, {AdoConstants.ColumnEndTime}, {AdoConstants.ColumnCalendarName}, {AdoConstants.ColumnMisfireInstruction}, {AdoConstants.ColumnJobDataMap}, {AdoConstants.ColumnPriority}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnPreferredNode}, {AdoConstants.ColumnPreferredNodeAuto}, {AdoConstants.ColumnRetryPolicy}, {AdoConstants.ColumnRetryAttempt}, {AdoConstants.ColumnContinuesTriggerName}, {AdoConstants.ColumnContinuesTriggerGroup}, {AdoConstants.ColumnContinuationCondition}, {AdoConstants.ColumnOverlapPolicy}, {AdoConstants.ColumnMisfireThreshold}, {AdoConstants.ColumnFixedDelay})
                        VALUES(@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.TriggerJobName}, @{SqlParameters.TriggerJobGroup}, @{SqlParameters.TriggerDescription}, @{SqlParameters.TriggerNextFireTime}, @{SqlParameters.TriggerPreviousFireTime}, @{SqlParameters.TriggerState}, @{SqlParameters.TriggerType}, @{SqlParameters.TriggerStartTime}, @{SqlParameters.TriggerEndTime}, @{SqlParameters.TriggerCalendarName}, @{SqlParameters.TriggerMisfireInstruction}, @{SqlParameters.TriggerJobJobDataMap}, @{SqlParameters.TriggerPriority}, @{SqlParameters.TriggerExecutionGroup}, @{SqlParameters.TriggerPreferredNode}, @{SqlParameters.TriggerPreferredNodeAuto}, @{SqlParameters.TriggerRetryPolicy}, @{SqlParameters.TriggerRetryAttempt}, @{SqlParameters.TriggerContinuesName}, @{SqlParameters.TriggerContinuesGroup}, @{SqlParameters.TriggerContinuationCondition}, @{SqlParameters.TriggerOverlapPolicy}, @{SqlParameters.TriggerMisfireThreshold}, @{SqlParameters.TriggerFixedDelay})");

    // SELECT

    public static readonly string SqlSelectBlobTrigger =
        Invariant($"SELECT {AdoConstants.ColumnBlob} FROM {TablePrefixSubst}{AdoConstants.TableBlobTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Prefix of the batch blob-trigger lookup; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>. The key columns follow the blob so the reader
    /// can stay in sequential-access mode.
    /// </summary>
    public static readonly string SqlSelectBlobTriggersByKeysPrefix =
        Invariant($"SELECT {AdoConstants.ColumnBlob}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableBlobTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    /// <summary>
    /// The key columns a batch lookup projects beside the row's own, so that the caller can match each
    /// row back to the key it asked for.
    /// </summary>
    private const string TriggerKeySelectColumns = $"{AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}";

    /// <summary>
    /// Prefix of the batch simple-properties trigger lookup; the caller appends a key-set predicate built
    /// by <c>AdoUtil.BuildTriggerKeyPredicate</c>. All simple-properties trigger types
    /// (calendar-interval, daily-time-interval, recurrence, and any custom ones) share this one table, so a
    /// single query covers them all — the per-row discriminator comes from TRIGGERS.TRIGGER_TYPE.
    /// </summary>
    public static readonly string SqlSelectSimpropTriggersByKeysPrefix =
        Invariant($"SELECT {SimplePropertiesTriggerPersistenceDelegateBase.SelectColumns}, {TriggerKeySelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableSimplePropertiesTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    public static readonly string SqlSelectCalendar =
        Invariant($"SELECT {AdoConstants.ColumnCalendar} FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    public static readonly string SqlSelectCalendarExistence =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    /// <summary>
    /// Every column <c>CronTriggerPersistenceDelegate.ReadTriggerPropertyBundle</c> reads, and only
    /// those. Shared by the single-key and batch lookups so the two cannot drift apart.
    /// </summary>
    private const string CronTriggerSelectColumns = $"{AdoConstants.ColumnCronExpression}, {AdoConstants.ColumnTimeZoneId}";

    public static readonly string SqlSelectCronTriggers =
        Invariant($"SELECT {CronTriggerSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableCronTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Every column <c>StdAdoDelegate.ReadFiredTriggerRecord</c> reads, and only those. EXECUTION_GROUP
    /// is among them because a recovery trigger built from the row keeps the firing's group (#4081), and
    /// OCCURRENCE_TIME and RETRY_ATTEMPT because a recovery of a retry or a misfire catch-up serves the
    /// occurrence and keeps the attempt (#4272). Appended at the end, as the reader asks by name.
    /// </summary>
    private const string FiredTriggerSelectColumns =
        $"{AdoConstants.ColumnEntryId}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnEntryState}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnIsNonConcurrent}, {AdoConstants.ColumnRequestsRecovery}, {AdoConstants.ColumnPriority}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnOccurrenceTime}, {AdoConstants.ColumnRetryAttempt}";

    /// <summary>
    /// Selects every fired trigger of the scheduler; the caller appends the predicates of a
    /// <see cref="FiredTriggerQuery" /> to narrow it.
    /// </summary>
    public static readonly string SqlSelectFiredTriggers =
        Invariant($"SELECT {FiredTriggerSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    // FIRED_TRIGGERS predicates, shared by the select and the delete so the two cannot filter
    // differently. They are appended — and their parameters bound — in the order declared here,
    // because providers with bindByName = false adapt named parameters positionally.

    public static readonly string SqlFiredTriggerTriggerPredicate =
        Invariant($" AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlFiredTriggerJobPredicate =
        Invariant($" AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlFiredTriggerInstancePredicate =
        Invariant($" AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}");

    public static readonly string SqlSelectFiredTriggerInstanceNames =
        Invariant($"SELECT DISTINCT {AdoConstants.ColumnInstanceName} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// Whether a trigger has a firing running anywhere in the cluster: what its overlap policy asks, on
    /// <c>IDX_QRTZ_FT_T_G</c>.
    /// </summary>
    public static readonly string SqlSelectCountExecutingFiredTriggersOfTrigger =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnEntryState} = @{SqlParameters.ExecutingState}");

    public static readonly string SqlSelectCountExecutingFiredTriggersOfJob =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup} AND {AdoConstants.ColumnEntryState} = @{SqlParameters.ExecutingState}");

    /// <summary>
    /// Prefix of the read that asks which of a set of jobs has a firing <c>EXECUTING</c> anywhere: the set
    /// form of <see cref="SqlSelectCountExecutingFiredTriggersOfJob" />, which an acquisition round asks
    /// once for every job that disallows concurrent execution among its candidates rather than once per
    /// such candidate (#4066). The caller appends a job-key-set predicate built by
    /// <c>AdoUtil.BuildJobKeyPredicate</c>, and binds the scheduler name, the executing state and then
    /// the keys, in that order.
    /// </summary>
    public static readonly string SqlSelectExecutingJobsPrefix =
        Invariant($"SELECT DISTINCT {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryState} = @{SqlParameters.ExecutingState} AND ");

    /// <summary>
    /// Every column <c>StdAdoDelegate.SelectTriggersForRecoveringJobs</c> reads, and only those. It
    /// builds a recovery trigger rather than a <see cref="FiredTriggerRecord" />, so it needs fewer
    /// columns than <see cref="SqlSelectFiredTriggers" /> does: the key, job, times and priority, and
    /// the execution group the recovery trigger keeps (#4081). OCCURRENCE_TIME and RETRY_ATTEMPT are
    /// among them because a recovery of a retry or a misfire catch-up serves the occurrence and keeps
    /// the attempt (#4272). Appended at the end, as the reader asks by name.
    /// </summary>
    private const string RecoverableFiredTriggerSelectColumns =
        $"{AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnPriority}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnOccurrenceTime}, {AdoConstants.ColumnRetryAttempt}";

    public static readonly string SqlSelectInstancesRecoverableFiredTriggers =
        Invariant($"SELECT {RecoverableFiredTriggerSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName} AND {AdoConstants.ColumnRequestsRecovery} = @{SqlParameters.RequestsRecovery}");

    /// <summary>
    /// Column list shared by <see cref="SqlSelectJobDetail" /> and <see cref="SqlSelectJobDetailsByKeysPrefix" />,
    /// so the single-job and batch read paths cannot drift apart.
    /// </summary>
    /// <remarks>
    /// Ordinals matter here: the row reader reads JOB_DATA positionally at index 6, and the reader runs in
    /// sequential-access mode. Append new columns to the end of this list, never insert into the middle.
    /// </remarks>
    private const string JobDetailSelectColumns =
        $"{AdoConstants.ColumnJobName},{AdoConstants.ColumnJobGroup},{AdoConstants.ColumnDescription},{AdoConstants.ColumnJobClass},{AdoConstants.ColumnIsDurable},{AdoConstants.ColumnRequestsRecovery},{AdoConstants.ColumnJobDataMap},{AdoConstants.ColumnIsNonConcurrent},{AdoConstants.ColumnIsUpdateData}";

    public static readonly string SqlSelectJobDetail =
        Invariant($"SELECT {JobDetailSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    /// <summary>
    /// Prefix of the batch job lookup; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildJobKeyPredicate</c>.
    /// </summary>
    public static readonly string SqlSelectJobDetailsByKeysPrefix =
        Invariant($"SELECT {JobDetailSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    public static readonly string SqlSelectJobExistence =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    /// <summary>
    /// The job a trigger belongs to, as far as the trigger paths need it.
    /// </summary>
    /// <remarks>
    /// <c>IS_NONCONCURRENT</c> and <c>IS_UPDATE_DATA</c> are selected because the two attribute flags
    /// have to be answerable without the job's CLR type: <c>AdoJobStoreBase.AddTrigger</c> decides
    /// between <c>WAITING</c> and <c>BLOCKED</c> from
    /// <see cref="IJobDetail.ConcurrentExecutionDisallowed" />, and a detail built without them falls
    /// back to reading the attribute off the type — which answers <see langword="false" /> in a process
    /// that cannot load it (#3705).
    /// </remarks>
    public static readonly string SqlSelectJobForTrigger =
        Invariant($"SELECT J.{AdoConstants.ColumnJobName}, J.{AdoConstants.ColumnJobGroup}, J.{AdoConstants.ColumnIsDurable}, J.{AdoConstants.ColumnJobClass}, J.{AdoConstants.ColumnRequestsRecovery}, J.{AdoConstants.ColumnIsNonConcurrent}, J.{AdoConstants.ColumnIsUpdateData} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} T, {TablePrefixSubst}{AdoConstants.TableJobDetails} J WHERE T.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND T.{AdoConstants.ColumnSchedulerName} = J.{AdoConstants.ColumnSchedulerName} AND T.{AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND T.{AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND T.{AdoConstants.ColumnJobName} = J.{AdoConstants.ColumnJobName} AND T.{AdoConstants.ColumnJobGroup} = J.{AdoConstants.ColumnJobGroup}");

    public static readonly string SqlSelectJobsInGroupLike =
        Invariant($"SELECT {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} LIKE @{SqlParameters.JobGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlSelectJobsInGroup =
        Invariant($"SELECT {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    /// <summary>
    /// Whether a trigger's row is misfired, for the three misfire statements: its fire time is at or
    /// before now less its own <c>MISFIRE_THRESHOLD</c>, or less the store's where it has none (#4070).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two arms OR'd, each of which leaves <c>NEXT_FIRE_TIME</c> bare on its own side: a row with no
    /// threshold of its own against <c>@nextFireTime</c> — now less the store's threshold, the comparison
    /// these statements always made — and a row with one against <c>@misfireCountedFrom</c> less its
    /// threshold in ticks. Ticks and milliseconds are the schema's contract, as
    /// <see cref="PreferredNodeWhereClause" /> says, so the arithmetic is right on every dialect.
    /// </para>
    /// <para>
    /// The second arm's comparand differs row by row, so no index can seek by it. The conjunct before
    /// the arms is what keeps the statement a range: <c>NEXT_FIRE_TIME &lt;= @misfireScanBound</c>, which
    /// is now, holds for every row either arm takes, because a threshold is always positive. The scan
    /// therefore seeks <c>IDX_QRTZ_T_NFT_ST</c> up to now rather than up to now less the store's
    /// threshold, and the arms filter what it reads: the rows due within the last threshold that are
    /// still <c>WAITING</c>, which on a scheduler keeping up are few.
    /// </para>
    /// </remarks>
    private static string MisfiredPredicate(string alias) =>
        Invariant($"{alias}{AdoConstants.ColumnNextFireTime} <= @{SqlParameters.MisfireScanBound} AND (({alias}{AdoConstants.ColumnMisfireThreshold} IS NULL AND {alias}{AdoConstants.ColumnNextFireTime} <= @{SqlParameters.NextFireTime}) OR ({alias}{AdoConstants.ColumnMisfireThreshold} IS NOT NULL AND {alias}{AdoConstants.ColumnNextFireTime} <= @{SqlParameters.MisfireCountedFrom} - {alias}{AdoConstants.ColumnMisfireThreshold} * {TimeSpan.TicksPerMillisecond}))");

    /// <summary>
    /// The exact complement of <see cref="MisfiredPredicate" />'s two arms, for acquisition: a row with no
    /// threshold of its own is later than <c>@noEarlierThan</c>, and one with one is later than
    /// <c>@misfireCountedFrom</c> less it.
    /// </summary>
    /// <remarks>
    /// Acquisition already ranges over <c>NEXT_FIRE_TIME &lt;= @noLaterThan</c> and reads this as a residual
    /// beside <c>MISFIRE_INSTR</c>, so the arms change what the residual says and nothing about the plan.
    /// A property rather than a field, so that no statement built from it depends on field order.
    /// </remarks>
    private static string NotMisfiredPredicate =>
        Invariant($"(({AdoConstants.ColumnMisfireThreshold} IS NULL AND {AdoConstants.ColumnNextFireTime} > @{SqlParameters.NoEarlierThan}) OR ({AdoConstants.ColumnMisfireThreshold} IS NOT NULL AND {AdoConstants.ColumnNextFireTime} > @{SqlParameters.MisfireCountedFrom} - {AdoConstants.ColumnMisfireThreshold} * {TimeSpan.TicksPerMillisecond}))");

    /// <summary>
    /// The cheap count the misfire handler peeks with before it takes the trigger lock. It has to
    /// select the same rows <see cref="SqlSelectMisfiredTriggersToRecover" /> does, or the sweep
    /// decides there is nothing to recover and skips work it would have found.
    /// </summary>
    /// <remarks>
    /// <see cref="MisfiredPredicate" /> is the one rule about a misfire, spelled here in SQL: a trigger
    /// is late once its fire time is <em>at or before</em> now less its own threshold, or less the
    /// store's <c>MisfireThreshold</c> where it has none. <c>RAMJobStore.ApplyMisfireNoLock</c>,
    /// <c>AdoJobStoreBase.UpdateMisfiredTrigger</c> and <c>AdoJobStoreBase.ApplyReleasedMisfires</c>
    /// all decline a trigger whose fire time is strictly greater, through <c>MisfireThresholds</c>, and
    /// <see cref="SqlSelectNextTriggerToAcquire" /> takes the complement of it.
    /// </remarks>
    public static readonly string SqlCountMisfiredTriggersInStates = CountMisfiredTriggersInStates(executionGroupClause: "");

    private static string CountMisfiredTriggersInStates(string executionGroupClause) =>
        Invariant($"SELECT COUNT({AdoConstants.ColumnTriggerName}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnMisfireInstruction} <> {MisfireInstruction.IgnoreMisfirePolicy} AND {MisfiredPredicate(alias: "")} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State}{executionGroupClause}");

    /// <summary>
    /// <see cref="SqlCountMisfiredTriggersInStates" /> narrowed to the groups a node serves, which is
    /// the statement itself when the node serves every group.
    /// </summary>
    /// <remarks>
    /// The sweep's count and its read carry one clause, built by <see cref="ExecutionGroupPredicate" />
    /// for both, so a node's misfire handling cannot disagree with its acquisition about which rows are
    /// its own: a trigger in a group no live node serves is left exactly as it is, and the serving node
    /// that arrives applies its misfire policy once.
    /// </remarks>
    internal static string BuildSqlCountMisfiredTriggersInStates(ExecutionGroupClauseShape executionGroups) =>
        executionGroups.HasClause
            ? CountMisfiredTriggersInStates(" AND " + ExecutionGroupPredicate(executionGroups, alias: ""))
            : SqlCountMisfiredTriggersInStates;

    /// <summary>
    /// How many misfired triggers sit in the groups this node does <em>not</em> serve, and the earliest of
    /// their fire times: the complement of <see cref="BuildSqlCountMisfiredTriggersInStates" />, asked
    /// only by a node that routes.
    /// </summary>
    /// <remarks>
    /// The one place the question "is anybody serving these" is asked of the store. Under routing no
    /// node touches an unserved misfire, so one that stays misfired past a few thresholds has no live
    /// node serving its group — which the misfire handler logs on the transition.
    /// </remarks>
    internal static string BuildSqlCountUnservedMisfiredTriggers(ExecutionGroupClauseShape executionGroups) =>
        Invariant($"SELECT COUNT({AdoConstants.ColumnTriggerName}), MIN({AdoConstants.ColumnNextFireTime}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnMisfireInstruction} <> {MisfireInstruction.IgnoreMisfirePolicy} AND {MisfiredPredicate(alias: "")} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND {ExecutionGroupPredicate(executionGroups.Complement, alias: "")}");

    /// <summary>
    /// Counts the triggers pinned to this node and due by <c>@noLaterThan</c> that are <c>BLOCKED</c>
    /// behind a firing on another node — no fired-trigger row of their job is this node's — and says when
    /// the latest firing of a job that disallows concurrent execution holding them was fired (#3988).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pinned trigger is the one such row only its own node may fire, so the end of the firing holding
    /// it, which wakes the node it ran on, wakes nobody who can. An acquisition that found nothing asks
    /// this, so its node looks again soon rather than after its idle wait, and sooner again once the job
    /// has changed hands: a later fire time is a firing that started after the last look. A row held by a
    /// firing on this node is left out, since that firing's end wakes this node itself.
    /// </para>
    /// <para>
    /// The join reads only the firings of a job that disallows concurrent execution, one at a time, so a
    /// later fire time is the job having changed hands. A trigger held by its own overlap policy —
    /// <c>BufferOne</c> or <c>CancelPrevious</c> behind its own long firing — belongs to a job whose other
    /// triggers keep firing beside it, and their fire times say nothing about when it is let go: it is
    /// counted, with no fire time. <c>@instanceId</c> and <c>@instanceName</c> are bound to the same value,
    /// and <c>@isNonConcurrent</c> to the dialect's true, because each named parameter is referenced once
    /// for providers that bind positionally.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectPinnedTriggersBlockedElsewhere = SelectPinnedTriggersBlockedElsewhere(executionGroupClause: "");

    private static string SelectPinnedTriggersBlockedElsewhere(string executionGroupClause) =>
        Invariant($@"SELECT COUNT(t.{AdoConstants.ColumnTriggerName}), MAX(f.{AdoConstants.ColumnFiredTime})
              FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t
              LEFT JOIN {TablePrefixSubst}{AdoConstants.TableFiredTriggers} f ON (f.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND f.{AdoConstants.ColumnJobName} = t.{AdoConstants.ColumnJobName} AND f.{AdoConstants.ColumnJobGroup} = t.{AdoConstants.ColumnJobGroup} AND f.{AdoConstants.ColumnIsNonConcurrent} = @{SqlParameters.IsNonConcurrent})
              WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND t.{AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND t.{AdoConstants.ColumnNextFireTime} <= @{SqlParameters.NoLaterThan} AND t.{AdoConstants.ColumnPreferredNode} = @{SqlParameters.InstanceId}
                AND NOT EXISTS (SELECT o.{AdoConstants.ColumnEntryId} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} o WHERE o.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND o.{AdoConstants.ColumnJobName} = t.{AdoConstants.ColumnJobName} AND o.{AdoConstants.ColumnJobGroup} = t.{AdoConstants.ColumnJobGroup} AND o.{AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}){executionGroupClause}");

    /// <summary>
    /// <see cref="SqlSelectPinnedTriggersBlockedElsewhere" /> narrowed to the groups this node serves,
    /// or a trigger pinned here in a group this node refuses would have it looking again soon for a
    /// row its acquisition will never take.
    /// </summary>
    internal static string BuildSqlSelectPinnedTriggersBlockedElsewhere(ExecutionGroupClauseShape executionGroups) =>
        executionGroups.HasClause
            ? SelectPinnedTriggersBlockedElsewhere(ClauseSeparator + "AND " + ExecutionGroupPredicate(executionGroups, alias: "t."))
            : SqlSelectPinnedTriggersBlockedElsewhere;

    /// <summary>
    /// Sentinel stored in PREFERRED_NODE to request auto-pin that has not yet been claimed by
    /// any node. Distinct from a node name, and never itself flagged as auto-claimed.
    /// </summary>
    public const string AutoPinSentinel = PreferredNode.AutoSentinel;

    // Preferred node (node affinity) acquisition filter.
    //
    // @instanceId matches pins to this node (explicit or auto-claimed — both store the bare name).
    // @autoPinSentinel matches the "*" sentinel (auto-pin requested but unclaimed).
    // The final disjunct releases a trigger whose owning node is no longer checking in, using a
    // checkin-time-aware subquery against SCHEDULER_STATE. LAST_CHECKIN_TIME is stored in ticks and
    // CHECKIN_INTERVAL in milliseconds (10000 ticks per ms); @liveNodeCutoff is
    // (now - ClusterCheckinMisfireThreshold), bound through GetDbDateTimeValue. Ticks and
    // milliseconds are the schema contract - the converters are not overridable - so this
    // arithmetic is always right.
    //
    // The IS NULL test comes first so the overwhelmingly common unpinned row short-circuits before
    // the correlated subquery is considered. The node name is stored verbatim (the auto-claim flag
    // lives in its own column), so no REPLACE() is needed and the comparison stays index-friendly.
    //
    // The subquery correlates on t.SCHED_NAME instead of reusing @schedulerName: each named
    // parameter must be referenced exactly once in the statement, because providers with
    // bindByName=false adapt named parameters positionally and a reused name would produce more
    // placeholders than bound parameters.
    private static readonly string PreferredNodeWhereClause =
        Invariant($@"AND (t.{AdoConstants.ColumnPreferredNode} IS NULL OR t.{AdoConstants.ColumnPreferredNode} = @{SqlParameters.InstanceId} OR t.{AdoConstants.ColumnPreferredNode} = @{SqlParameters.AutoPinSentinel}
                     OR t.{AdoConstants.ColumnPreferredNode} NOT IN (SELECT ss.{AdoConstants.ColumnInstanceName} FROM {TablePrefixSubst}{AdoConstants.TableSchedulerState} ss WHERE ss.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND ss.{AdoConstants.ColumnLastCheckinTime} + ss.{AdoConstants.ColumnCheckinInterval} * 10000 >= @{SqlParameters.LiveNodeCutoff}))");

    /// <summary>
    /// The order the two trigger sweeps read in, column by column with the direction each is read in:
    /// the earliest due trigger first, ties broken by the highest priority.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One definition because it is one decision in two places. Acquisition and misfire recovery both
    /// order by it, and one index serves both — <c>IDX_QRTZ_T_NFT_ST</c>, declared over these columns
    /// in this order and these directions. An index whose directions do not match the <c>ORDER BY</c>
    /// cannot answer it with an ordered seek, so the engine reads every candidate row and sorts
    /// (<see href="https://github.com/quartznet/quartznet/issues/3510">#3510</see> measured what that
    /// costs), and nothing about either statement or the index says so on its face.
    /// </para>
    /// <para>
    /// There was a second index, <c>IDX_QRTZ_T_NFT_ST_MISFIRE</c>, and 4.0 drops it
    /// (<see href="https://github.com/quartznet/quartznet/issues/3656">#3656</see>). It led with
    /// <c>MISFIRE_INSTR</c>, which both misfire statements compare with <c>&lt;&gt; -1</c> and no btree
    /// can seek past; once #3510 gave the acquisition index the sweep's own two equalities and its
    /// range column, no optimizer chose it on any dialect that had it.
    /// </para>
    /// <para>
    /// <c>SchemaScriptTest</c> builds the index column lists it expects from this, so changing the order
    /// here fails that test against every dialect's script rather than quietly buying every acquisition
    /// a sort. That is the whole reason it is a definition and not two strings.
    /// </para>
    /// </remarks>
    internal static readonly (string Column, string Direction)[] TriggerSweepOrder =
    [
        (AdoConstants.ColumnNextFireTime, "ASC"),
        (AdoConstants.ColumnPriority, "DESC"),
    ];

    /// <summary>
    /// <see cref="TriggerSweepOrder" /> written out as the body of an <c>ORDER BY</c>, with each column
    /// qualified by <paramref name="alias" /> — the empty string where the statement names no alias.
    /// </summary>
    internal static string TriggerSweepOrderBy(string alias)
    {
        // Concatenation rather than interpolation: every part is already a string, so there is no
        // formatting to get a culture wrong and nothing for FormattableString to do.
        return string.Join(", ", TriggerSweepOrder.Select(column => alias + column.Column + " " + column.Direction));
    }

    // The one acquisition statement. Everything a caller can vary about it is the job-type exclusion
    // clause and the execution-group routing clause, each empty when the node excludes or routes
    // nothing - so SqlSelectNextTriggerToAcquire below is literally the plain case of this template
    // rather than a second copy kept in step by eye, and a change to the projection, the join, the
    // predicates or the ORDER BY is a change in one place. A clause carries its own leading newline
    // and indent, so passing an empty one yields the statement byte for byte as it was before there
    // was a clause to pass. The dialect's row limit is the same idea: two named slots and an enclosing
    // SELECT, all three empty by default.
    //
    // PREFERRED_NODE is filtered entirely in PreferredNodeWhereClause and is not projected —
    // acquisition never reads it from the result (the trigger is reloaded via GetTrigger).
    //
    // IS_NONCONCURRENT is projected from the job's row, which the join reads for JOB_CLASS_NAME anyway:
    // it is the stored answer to whether the job may run twice at once, and the type named beside it
    // cannot give that answer for a job flagged by its builder rather than by an attribute.
    //
    // NEXT_FIRE_TIME and OVERLAP_POLICY are projected for a round that takes no lock (#4067): the fire
    // time is what such a round claims each row by before reading it in full, and the policy is, with
    // IS_NONCONCURRENT, what decides whether the round may take no lock at all. Both are the row's own
    // columns and cost the statement nothing it was not already reading. So is FIXED_DELAY,
    // which holds the trigger while it runs as BufferOne does and so takes the lock too (#4140). So are
    // JOB_NAME and JOB_GROUP, which the join reads anyway: a pass reads in full only the first candidate of a
    // job that disallows concurrent execution, and refuses its later ones on the job they name (#4173).
    //
    // NotMisfiredPredicate is the exact complement of MisfiredPredicate's two arms, and has to stay that
    // way: @noEarlierThan is the very now - MisfireThreshold the sweep asks about for a row with no
    // threshold of its own, and @misfireCountedFrom less MISFIRE_THRESHOLD is what it asks about for a row
    // with one (#4070), so a waiting trigger belongs either to acquisition or to the misfire handler and
    // never to both. Acquiring one the store already counts as misfired would fire it late without ever
    // applying the policy it asked for.
    private static string SelectNextTriggerToAcquire(string exclusionClause, string executionGroupClause, SqlRowLimit rowLimit) =>
        rowLimit.Enclose(Invariant($@"SELECT{rowLimit.AfterSelect}
                t.{AdoConstants.ColumnTriggerName}, t.{AdoConstants.ColumnTriggerGroup}, jd.{AdoConstants.ColumnJobClass}, jd.{AdoConstants.ColumnIsNonConcurrent}, t.{AdoConstants.ColumnExecutionGroup}, t.{AdoConstants.ColumnNextFireTime}, t.{AdoConstants.ColumnOverlapPolicy}, t.{AdoConstants.ColumnFixedDelay}, t.{AdoConstants.ColumnJobName}, t.{AdoConstants.ColumnJobGroup}
              FROM
                {TablePrefixSubst}{AdoConstants.TableTriggers} t
              JOIN
                {TablePrefixSubst}{AdoConstants.TableJobDetails} jd ON (jd.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND  jd.{AdoConstants.ColumnJobGroup} = t.{AdoConstants.ColumnJobGroup} AND jd.{AdoConstants.ColumnJobName} = t.{AdoConstants.ColumnJobName})
              WHERE
                t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND {AdoConstants.ColumnNextFireTime} <= @{SqlParameters.NoLaterThan} AND ({AdoConstants.ColumnMisfireInstruction} = -1 OR ({AdoConstants.ColumnMisfireInstruction} <> -1 AND {NotMisfiredPredicate}))
                {PreferredNodeWhereClause}{exclusionClause}{executionGroupClause}
              ORDER BY
                {TriggerSweepOrderBy(alias: "")}{rowLimit.AtEnd}"));

    public static readonly string SqlSelectNextTriggerToAcquire = SelectNextTriggerToAcquire(exclusionClause: "", executionGroupClause: "", SqlRowLimit.Unlimited);

    /// <summary>
    /// Exclusion counts are rounded up and padded to one of these sizes, limiting the acquisition
    /// query shapes seen by the database plan cache.
    /// </summary>
    private static readonly int[] excludedJobTypeBuckets = [1, 2, 4, 8, 16, 32, 64, 128, 256, 512, JobTypeExclusions.MaxNames];

    // Unsynchronized on purpose: two threads racing here just build the same string twice and one
    // reference assignment wins, which costs nothing and cannot produce a wrong value.
    private static readonly string?[] sqlSelectNextTriggerToAcquireByExcludedJobTypeBucket = new string?[excludedJobTypeBuckets.Length];

    /// <summary>
    /// Rounds an exclusion count up to the next query bucket. Zero means no exclusion.
    /// </summary>
    internal static int RoundUpExcludedJobTypeCount(int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        foreach (int bucket in excludedJobTypeBuckets)
        {
            if (count <= bucket)
            {
                return bucket;
            }
        }

        Throw.ArgumentOutOfRangeException(nameof(count), $"Excluded job type count must not exceed {JobTypeExclusions.MaxNames}");
        return default;
    }

    /// <summary>
    /// Builds the trigger-acquisition query for an already-rounded job-type exclusion bucket and the
    /// dialect's row limit.
    /// </summary>
    /// <remarks>
    /// Only the unlimited statements are cached here. A limited one is a pure function of the same
    /// two inputs, but <c>StdAdoDelegate</c> already remembers the finished statement against the
    /// acquisition shape it was built for, so caching it twice would buy nothing.
    /// </remarks>
    internal static string BuildSqlSelectNextTriggerToAcquire(int excludedJobTypeBucket, SqlRowLimit rowLimit)
    {
        return BuildSqlSelectNextTriggerToAcquire(excludedJobTypeBucket, executionGroups: default, rowLimit);
    }

    /// <summary>
    /// Builds the trigger-acquisition query for an already-rounded job-type exclusion bucket, the
    /// execution-group routing clause the node carries, and the dialect's row limit.
    /// </summary>
    /// <remarks>
    /// A routed statement is never cached here: the routing is fixed for a node's lifetime, so the
    /// delegate's own cache against the shape holds the one statement the node ever builds.
    /// </remarks>
    internal static string BuildSqlSelectNextTriggerToAcquire(int excludedJobTypeBucket, ExecutionGroupClauseShape executionGroups, SqlRowLimit rowLimit)
    {
        string executionGroupClause = executionGroups.HasClause
            ? ClauseSeparator + "AND " + ExecutionGroupPredicate(executionGroups, alias: "t.")
            : "";

        if (excludedJobTypeBucket == 0)
        {
            return rowLimit == SqlRowLimit.Unlimited && !executionGroups.HasClause
                ? SqlSelectNextTriggerToAcquire
                : SelectNextTriggerToAcquire(exclusionClause: "", executionGroupClause, rowLimit);
        }

        int bucketIndex = Array.IndexOf(excludedJobTypeBuckets, excludedJobTypeBucket);
        if (bucketIndex < 0)
        {
            Throw.ArgumentOutOfRangeException(nameof(excludedJobTypeBucket), "Excluded job type count must be rounded to a query bucket first");
        }

        if (rowLimit != SqlRowLimit.Unlimited || executionGroups.HasClause)
        {
            return SelectNextTriggerToAcquire(ExcludedJobTypeWhereClause(excludedJobTypeBucket), executionGroupClause, rowLimit);
        }

        string? cached = sqlSelectNextTriggerToAcquireByExcludedJobTypeBucket[bucketIndex];
        if (cached is not null)
        {
            return cached;
        }

        string predicateSql = SelectNextTriggerToAcquire(ExcludedJobTypeWhereClause(excludedJobTypeBucket), executionGroupClause: "", rowLimit);

        sqlSelectNextTriggerToAcquireByExcludedJobTypeBucket[bucketIndex] = predicateSql;
        return predicateSql;
    }

    /// <summary>
    /// The execution-group routing predicate, in the one of its six shapes
    /// <paramref name="executionGroups" /> names, with <c>EXECUTION_GROUP</c> qualified by
    /// <paramref name="alias" /> — the empty string where the statement names no alias.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One builder for the acquisition statement, the sweep's count, the sweep's read and the
    /// pinned-trigger probe, so that the four cannot disagree about which rows are this node's. The
    /// parameter names are fixed-width so that no name is a prefix of another — see the remarks above
    /// <see cref="PreferredNodeWhereClause" /> — and bound in the order the names are numbered.
    /// </para>
    /// <list type="table">
    /// <listheader><term>Shape</term><description>Predicate</description></listheader>
    /// <item><term>serve named</term><description><c>EXECUTION_GROUP IN (…)</c></description></item>
    /// <item><term>serve named and ungrouped</term><description><c>(EXECUTION_GROUP IS NULL OR EXECUTION_GROUP IN (…))</c></description></item>
    /// <item><term>serve ungrouped only</term><description><c>EXECUTION_GROUP IS NULL</c></description></item>
    /// <item><term>refuse named</term><description><c>(EXECUTION_GROUP IS NULL OR EXECUTION_GROUP NOT IN (…))</c> — the <c>IS NULL</c> is load-bearing, since <c>NULL NOT IN (…)</c> is unknown and would drop every ungrouped row</description></item>
    /// <item><term>refuse named and ungrouped</term><description><c>(EXECUTION_GROUP IS NOT NULL AND EXECUTION_GROUP NOT IN (…))</c></description></item>
    /// <item><term>refuse ungrouped only</term><description><c>EXECUTION_GROUP IS NOT NULL</c></description></item>
    /// </list>
    /// </remarks>
    internal static string ExecutionGroupPredicate(ExecutionGroupClauseShape executionGroups, string alias)
    {
        if (!executionGroups.HasClause)
        {
            Throw.ArgumentException("A routing clause needs a named group or the ungrouped bucket.", nameof(executionGroups));
        }

        string column = alias + AdoConstants.ColumnExecutionGroup;

        if (executionGroups.NamedCount == 0)
        {
            return executionGroups.IsServeList ? column + " IS NULL" : column + " IS NOT NULL";
        }

        StringBuilder list = new StringBuilder(column)
            .Append(executionGroups.IsServeList ? " IN (" : " NOT IN (");

        for (int i = 0; i < executionGroups.NamedCount; i++)
        {
            if (i > 0)
            {
                list.Append(", ");
            }

            list.Append('@').Append(ExecutionGroupParameter(executionGroups.IsServeList, i));
        }

        list.Append(')');

        if (executionGroups.IsServeList)
        {
            return executionGroups.IncludesUngrouped
                ? "(" + column + " IS NULL OR " + list + ")"
                : list.ToString();
        }

        return executionGroups.IncludesUngrouped
            ? "(" + column + " IS NOT NULL AND " + list + ")"
            : "(" + column + " IS NULL OR " + list + ")";
    }

    /// <summary>
    /// The name of the <paramref name="index" />th routed group's parameter: <c>servedGroup0000</c> on
    /// a serve-list, <c>refusedGroup0000</c> on a refuse-list.
    /// </summary>
    internal static string ExecutionGroupParameter(bool isServeList, int index) =>
        (isServeList ? "servedGroup" : "refusedGroup") + index.ToString("D4", CultureInfo.InvariantCulture);

    /// <summary>
    /// The exclusion clause the acquisition template splices in, on a line of its own and indented to
    /// match the predicate above it. The parameter names are fixed-width so that no name is a prefix
    /// of another — see the remarks above <see cref="PreferredNodeWhereClause" />.
    /// </summary>
    private static string ExcludedJobTypeWhereClause(int excludedJobTypeBucket)
    {
        StringBuilder clause = new StringBuilder(ClauseSeparator)
            .Append("AND jd.")
            .Append(AdoConstants.ColumnJobClass)
            .Append(" NOT IN (");

        for (int i = 0; i < excludedJobTypeBucket; i++)
        {
            if (i > 0)
            {
                clause.Append(", ");
            }

            clause.Append('@').Append(ExcludedJobTypeParameter(i));
        }

        return clause.Append(')').ToString();
    }

    /// <summary>
    /// What separates one optional WHERE clause of the acquisition statement from the next: a line
    /// break and the indent the template's own predicates sit at.
    /// </summary>
    private const string ClauseSeparator = "\n                ";

    internal static string ExcludedJobTypeParameter(int index) =>
        "excludedJobType" + index.ToString("D4", CultureInfo.InvariantCulture);

    public static readonly string SqlSelectNumTriggersForJob =
        Invariant($"SELECT COUNT({AdoConstants.ColumnTriggerName}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlSelectPausedTriggerGroup =
        Invariant($"SELECT {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectPausedJobGroup =
        Invariant($"SELECT {AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlSelectReferencedCalendar =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    /// <summary>
    /// The four columns a <see cref="SchedulerStateRecord" /> is made of. SCHED_NAME is the fifth
    /// column of the table and is not projected: it is the parameter the statement filters on.
    /// </summary>
    private const string SchedulerStateSelectColumns =
        $"{AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnLastCheckinTime}, {AdoConstants.ColumnCheckinInterval}, {AdoConstants.ColumnQuartzVersion}";

    public static readonly string SqlSelectSchedulerState =
        Invariant($"SELECT {SchedulerStateSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableSchedulerState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}");

    public static readonly string SqlSelectSchedulerStates =
        Invariant($"SELECT {SchedulerStateSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableSchedulerState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// Every scheduler name this database holds anything under, whichever of the three ways a scheduler
    /// leaves a trace: a check-in row, a trigger, or a job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The only statement in this file that names no scheduler, because the question is which
    /// schedulers there are. It is what an attached store is discovered with.
    /// </para>
    /// <para>
    /// Three tables rather than one, because no one of them is enough: a scheduler that is not
    /// clustered writes no check-in row, one whose jobs are all durable and unscheduled has no
    /// triggers, and one that only ever ran volatile work has no job details either. <c>UNION</c>
    /// rather than <c>UNION ALL</c> — it is what de-duplicates, so no <c>DISTINCT</c> is needed — and
    /// no <c>ORDER BY</c>, because the dialects disagree about ordering a union and the caller sorts
    /// a handful of strings for nothing.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectSchedulerNames =
        Invariant($"SELECT {AdoConstants.ColumnSchedulerName} FROM {TablePrefixSubst}{AdoConstants.TableSchedulerState}")
        + Invariant($" UNION SELECT {AdoConstants.ColumnSchedulerName} FROM {TablePrefixSubst}{AdoConstants.TableTriggers}")
        + Invariant($" UNION SELECT {AdoConstants.ColumnSchedulerName} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails}");

    /// <summary>
    /// Every column <c>SimpleTriggerPersistenceDelegate.ReadTriggerPropertyBundle</c> reads, and only
    /// those. Shared by the single-key and batch lookups so the two cannot drift apart.
    /// </summary>
    private const string SimpleTriggerSelectColumns =
        $"{AdoConstants.ColumnRepeatCount}, {AdoConstants.ColumnRepeatInterval}, {AdoConstants.ColumnTimesTriggered}";

    public static readonly string SqlSelectSimpleTrigger =
        Invariant($"SELECT {SimpleTriggerSelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Column list shared by <see cref="SqlSelectTrigger" /> and <see cref="SqlSelectMisfiredTriggersToRecover" />,
    /// so the single-trigger and batch read paths cannot drift apart.
    /// </summary>
    /// <remarks>
    /// Ordinals matter here: <c>ReadMapFromReader(rs, 11)</c> reads JOB_DATA positionally. Append new
    /// columns to the end of this list, never insert into the middle.
    /// </remarks>
    private const string TriggerSelectColumns = $@"
                {AdoConstants.ColumnJobName},
                {AdoConstants.ColumnJobGroup},
                {AdoConstants.ColumnDescription},
                {AdoConstants.ColumnNextFireTime},
                {AdoConstants.ColumnPreviousFireTime},
                {AdoConstants.ColumnTriggerType},
                {AdoConstants.ColumnStartTime},
                {AdoConstants.ColumnEndTime},
                {AdoConstants.ColumnCalendarName},
                {AdoConstants.ColumnMisfireInstruction},
                {AdoConstants.ColumnPriority},
                {AdoConstants.ColumnJobDataMap},
                {AdoConstants.ColumnCronExpression},
                {AdoConstants.ColumnTimeZoneId},
                {AdoConstants.ColumnRepeatCount},
                {AdoConstants.ColumnRepeatInterval},
                {AdoConstants.ColumnTimesTriggered},
                t.{AdoConstants.ColumnMisfireOriginalFireTime},
                t.{AdoConstants.ColumnExecutionGroup},
                t.{AdoConstants.ColumnPreferredNode},
                t.{AdoConstants.ColumnPreferredNodeAuto},
                t.{AdoConstants.ColumnRetryPolicy},
                t.{AdoConstants.ColumnRetryAttempt},
                t.{AdoConstants.ColumnContinuesTriggerName},
                t.{AdoConstants.ColumnContinuesTriggerGroup},
                t.{AdoConstants.ColumnContinuationCondition},
                t.{AdoConstants.ColumnOverlapPolicy},
                t.{AdoConstants.ColumnMisfireThreshold},
                t.{AdoConstants.ColumnFixedDelay}";

    /// <summary>
    /// FROM clause that left-joins the SIMPLE and CRON type tables onto TRIGGERS, letting the two most
    /// common trigger types be materialized from a single row without a follow-up query.
    /// </summary>
    private const string TriggerSelectFastPathFrom = $@"
            FROM
                {TablePrefixSubst}{AdoConstants.TableTriggers} t
            LEFT JOIN
                {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} st ON (st.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND st.{AdoConstants.ColumnTriggerGroup} = t.{AdoConstants.ColumnTriggerGroup} AND st.{AdoConstants.ColumnTriggerName} = t.{AdoConstants.ColumnTriggerName})
            LEFT JOIN
                {TablePrefixSubst}{AdoConstants.TableCronTriggers} ct ON (ct.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND ct.{AdoConstants.ColumnTriggerGroup} = t.{AdoConstants.ColumnTriggerGroup} AND ct.{AdoConstants.ColumnTriggerName} = t.{AdoConstants.ColumnTriggerName})";

    public static readonly string SqlSelectTrigger =
        Invariant($@"SELECT {TriggerSelectColumns}{TriggerSelectFastPathFrom}
            WHERE
                t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND t.{AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND t.{AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Selects the misfired triggers to recover as fully populated rows, so a whole misfire recovery
    /// batch costs one round-trip instead of one per trigger. Same predicate as
    /// <see cref="SqlCountMisfiredTriggersInStates" />, same columns as <see cref="SqlSelectTrigger" />
    /// with the key columns appended (they are ambiguous across the joined tables, hence the alias).
    /// </summary>
    /// <remarks>
    /// The dialect's row limit goes in one of the two slots, or around the whole statement; a dialect
    /// that has no way to limit rows leaves all three empty and gets the statement unchanged.
    /// The narrowing clause is a routed node's execution-group clause, or the job equalities of
    /// <see cref="SqlSelectMisfiredTriggersOfJobInState" />, with its leading <c>AND</c>.
    /// </remarks>
    private static string SelectMisfiredTriggersToRecover(SqlRowLimit rowLimit, string narrowingClause) =>
        rowLimit.Enclose(Invariant($@"SELECT{rowLimit.AfterSelect} {TriggerSelectColumns},
                t.{AdoConstants.ColumnTriggerName},
                t.{AdoConstants.ColumnTriggerGroup}{TriggerSelectFastPathFrom}
            WHERE
                t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND t.{AdoConstants.ColumnMisfireInstruction} <> {MisfireInstruction.IgnoreMisfirePolicy} AND {MisfiredPredicate(alias: "t.")} AND t.{AdoConstants.ColumnTriggerState} = @{SqlParameters.State}{narrowingClause}
            ORDER BY {TriggerSweepOrderBy(alias: "t.")}{rowLimit.AtEnd}"));

    /// <inheritdoc cref="SelectMisfiredTriggersToRecover" />
    public static readonly string SqlSelectMisfiredTriggersToRecover = SelectMisfiredTriggersToRecover(SqlRowLimit.Unlimited, narrowingClause: "");

    /// <summary>
    /// The misfired triggers of one job in a state, as fully populated rows: the misfire sweep's statement
    /// narrowed to the job (#4167).
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the completion of a firing of a job that disallows concurrent execution reads once it has let
    /// go of the job's other triggers. The sweep's predicate, columns and order, so the two cannot disagree
    /// about which row is late, including by a trigger's own threshold (#4070).
    /// </para>
    /// <para>
    /// No row limit, because the completion settles every trigger it lets go of. No execution-group
    /// clause, because the completion settles its own job's triggers whichever node serves their groups.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectMisfiredTriggersOfJobInState = SelectMisfiredTriggersToRecover(
        SqlRowLimit.Unlimited,
        Invariant($" AND t.{AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND t.{AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}"));

    /// <summary>
    /// Builds the misfire recovery statement for the dialect's row limit, which is the only thing
    /// that varies about it. <c>StdAdoDelegate</c> remembers the result against the batch size it was
    /// built for.
    /// </summary>
    internal static string BuildSqlSelectMisfiredTriggersToRecover(SqlRowLimit rowLimit) =>
        BuildSqlSelectMisfiredTriggersToRecover(rowLimit, executionGroups: default);

    /// <summary>
    /// Builds the misfire recovery statement for the dialect's row limit and the groups the node
    /// serves: the same clause <see cref="BuildSqlCountMisfiredTriggersInStates" /> carries, so the
    /// count and the read agree.
    /// </summary>
    internal static string BuildSqlSelectMisfiredTriggersToRecover(SqlRowLimit rowLimit, ExecutionGroupClauseShape executionGroups)
    {
        if (!executionGroups.HasClause)
        {
            return rowLimit == SqlRowLimit.Unlimited
                ? SqlSelectMisfiredTriggersToRecover
                : SelectMisfiredTriggersToRecover(rowLimit, narrowingClause: "");
        }

        return SelectMisfiredTriggersToRecover(rowLimit, " AND " + ExecutionGroupPredicate(executionGroups, alias: "t."));
    }

    /// <summary>
    /// Prefix of the batch trigger lookup; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c> with qualified key columns. Same columns as
    /// <see cref="SqlSelectTrigger" /> with the key columns appended (they are ambiguous across the
    /// joined tables, hence the alias).
    /// </summary>
    public static readonly string SqlSelectTriggersByKeysPrefix =
        Invariant($@"SELECT {TriggerSelectColumns},
                t.{AdoConstants.ColumnTriggerName},
                t.{AdoConstants.ColumnTriggerGroup}{TriggerSelectFastPathFrom}
            WHERE
                t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    /// <summary>
    /// Prefix of the batch simple-trigger lookup; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>.
    /// </summary>
    public static readonly string SqlSelectSimpleTriggersByKeysPrefix =
        Invariant($"SELECT {SimpleTriggerSelectColumns}, {TriggerKeySelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    /// <summary>
    /// Prefix of the batch cron-trigger lookup; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>.
    /// </summary>
    public static readonly string SqlSelectCronTriggersByKeysPrefix =
        Invariant($"SELECT {CronTriggerSelectColumns}, {TriggerKeySelectColumns} FROM {TablePrefixSubst}{AdoConstants.TableCronTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    public static readonly string SqlSelectTriggerData =
        Invariant($"SELECT {AdoConstants.ColumnJobDataMap} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggerRetryPolicy =
        Invariant($"SELECT {AdoConstants.ColumnRetryPolicy} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggerExistence =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggerGroupsEquals =
        Invariant($"SELECT DISTINCT({AdoConstants.ColumnTriggerGroup}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggerGroupsLike =
        Invariant($"SELECT DISTINCT({AdoConstants.ColumnTriggerGroup}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlSelectTriggerState =
        Invariant($"SELECT {AdoConstants.ColumnTriggerState} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Whether the trigger of the surrounding TRIGGERS row has an execution in flight. EXECUTING is only
    /// ever a FIRED_TRIGGERS state, never a TRIGGER_STATE, so this is the only way to establish it.
    /// </summary>
    /// <remarks>
    /// Correlates on the trigger table's full name rather than an alias, so that statements embedding it
    /// keep the shape callers append their own predicates to. The state value is embedded rather than
    /// passed as a parameter because a listing mentions this fragment twice in one statement — once in
    /// the projection, once in the state filter — and <see cref="AdoUtil" /> rewrites parameters by plain
    /// substring replace, which cannot cope with the same name occurring twice. The embedded value is a
    /// compile-time constant, not input.
    /// </remarks>
    internal static readonly string SqlExecutingFiredTriggerExists =
        Invariant($"EXISTS (SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} FT WHERE FT.{AdoConstants.ColumnSchedulerName} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnSchedulerName} AND FT.{AdoConstants.ColumnTriggerName} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnTriggerName} AND FT.{AdoConstants.ColumnTriggerGroup} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnTriggerGroup} AND FT.{AdoConstants.ColumnEntryState} = '{AdoConstants.StateExecuting}')");

    public static readonly string SqlSelectTriggerStateWithExecuting =
        Invariant($"SELECT {AdoConstants.ColumnTriggerState}, CASE WHEN {SqlExecutingFiredTriggerExists} THEN 1 ELSE 0 END FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Carries TRIGGER_TYPE alongside the state so that the fire path learns in one read what it used to
    /// learn in three: whether the row exists, what state it is in, and which type table holds its
    /// schedule. All four columns come off the same row, so the extra ones are free.
    /// </summary>
    public static readonly string SqlSelectTriggerHeader =
        Invariant($"SELECT {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerType} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// <see cref="SqlSelectTriggerHeader" /> with whether one acquisition still holds the trigger: its
    /// fired-trigger row, <c>ACQUIRED</c> under the entry id given. What the fire of an acquired trigger
    /// reads, so that it learns in the same statement whether the reservation it fires is still its own,
    /// which a replace of the trigger cancels (#4323).
    /// </summary>
    /// <remarks>
    /// The subquery correlates on the outer row for the scheduler and the trigger, so that the entry id is
    /// its only parameter, and that parameter comes first in the statement: providers that adapt named
    /// parameters positionally bind them in the order they appear. A seek on the fired-trigger table's
    /// primary key.
    /// </remarks>
    internal static readonly string SqlSelectTriggerHeaderWithReservation =
        Invariant($"SELECT {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerType}, CASE WHEN EXISTS (SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} FT WHERE FT.{AdoConstants.ColumnSchedulerName} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnSchedulerName} AND FT.{AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId} AND FT.{AdoConstants.ColumnTriggerName} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnTriggerName} AND FT.{AdoConstants.ColumnTriggerGroup} = {TablePrefixSubst}{AdoConstants.TableTriggers}.{AdoConstants.ColumnTriggerGroup} AND FT.{AdoConstants.ColumnEntryState} = '{AdoConstants.StateAcquired}') THEN 1 ELSE 0 END FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Prefix of the batch header read; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>. Same columns as <see cref="SqlSelectTriggerHeader" />
    /// with the key columns in front, because a set read has to say which row each header came from.
    /// </summary>
    public static readonly string SqlSelectTriggerHeadersByKeysPrefix =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerType} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    /// <summary>
    /// Prefix of the batch trigger-key read for a set of jobs; the caller appends a job-key-set
    /// predicate built by <c>AdoUtil.BuildJobKeyPredicate</c>.
    /// </summary>
    public static readonly string SqlSelectTriggerKeysForJobsPrefix =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    public static readonly string SqlSelectTriggersForCalendar =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    public static readonly string SqlSelectTriggersForJob =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlSelectTriggersForJobInState =
        Invariant($"{SqlSelectTriggersForJob} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State}");

    /// <summary>
    /// The execution group of every trigger of one job, a row a trigger, in no order (#4174).
    /// </summary>
    /// <remarks>
    /// No <c>DISTINCT</c>: the database would fold groups its collation takes as equal, and execution groups
    /// compare ordinally.
    /// </remarks>
    public static readonly string SqlSelectExecutionGroupsOfJob =
        Invariant($"SELECT {AdoConstants.ColumnExecutionGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlSelectTriggersInGroupLike =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlSelectTriggersInGroup =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggersInState =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State}");

    /// <summary>
    /// Prefix of the state filter over a set of keys — which of these triggers are in this state; the
    /// caller appends a key-set predicate built by <c>AdoUtil.BuildTriggerKeyPredicate</c>. The state
    /// is named before the keys, so a binder walking the statement's parameters in order binds it
    /// second.
    /// </summary>
    public static readonly string SqlSelectTriggerKeysInStatePrefix =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND ");

    public static readonly string SqlSelectTriggerType =
        Invariant($"SELECT {AdoConstants.ColumnTriggerType} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // PAGED LISTINGS
    //
    // Each listing is composed as: statement + optional predicates + ORDER BY + the dialect's paging
    // clause. The ORDER BY is part of the generated statement rather than something the caller adds,
    // because a page without one is not deterministic (see QTZ-413). The optional predicates append
    // to the count statement too, so a total count sees exactly the same WHERE.

    public static readonly string SqlSelectJobHeaders =
        Invariant($"SELECT {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnDescription}, {AdoConstants.ColumnJobClass}, {AdoConstants.ColumnIsDurable}, {AdoConstants.ColumnIsNonConcurrent}, {AdoConstants.ColumnIsUpdateData}, {AdoConstants.ColumnRequestsRecovery} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountJobHeaders =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlJobGroupEqualsPredicate = Invariant($" AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlJobGroupLikePredicate = Invariant($" AND {AdoConstants.ColumnJobGroup} LIKE @{SqlParameters.JobGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlJobNameEqualsPredicate = Invariant($" AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName}");

    public static readonly string SqlJobNameLikePredicate = Invariant($" AND {AdoConstants.ColumnJobName} LIKE @{SqlParameters.JobName}{SqlLikeEscapeClause}");

    // JobQuery.IgnoreCase and TriggerQuery.IgnoreCase. The database folds both sides, so a letter its LOWER leaves alone
    // (SQLite folds ASCII only) is still found as it was typed.

    public static readonly string SqlJobGroupIgnoreCasePredicate = Invariant($" AND LOWER({AdoConstants.ColumnJobGroup}) LIKE LOWER(@{SqlParameters.JobGroup}){SqlLikeEscapeClause}");

    public static readonly string SqlJobNameIgnoreCasePredicate = Invariant($" AND LOWER({AdoConstants.ColumnJobName}) LIKE LOWER(@{SqlParameters.JobName}){SqlLikeEscapeClause}");

    public static readonly string SqlTriggerGroupIgnoreCasePredicate = Invariant($" AND LOWER({AdoConstants.ColumnTriggerGroup}) LIKE LOWER(@{SqlParameters.TriggerGroup}){SqlLikeEscapeClause}");

    public static readonly string SqlTriggerNameIgnoreCasePredicate = Invariant($" AND LOWER({AdoConstants.ColumnTriggerName}) LIKE LOWER(@{SqlParameters.TriggerName}){SqlLikeEscapeClause}");

    public static readonly string SqlOrderByJobGroupAndName = Invariant($" ORDER BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}");

    public static readonly string SqlSelectTriggerHeaders =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnDescription}, {AdoConstants.ColumnTriggerType}, {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnStartTime}, {AdoConstants.ColumnEndTime}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnPreviousFireTime}, {AdoConstants.ColumnCalendarName}, {AdoConstants.ColumnPriority}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnRetryPolicy}, {AdoConstants.ColumnRetryAttempt}, {AdoConstants.ColumnContinuesTriggerName}, {AdoConstants.ColumnContinuesTriggerGroup}, {AdoConstants.ColumnContinuationCondition}, CASE WHEN {SqlExecutingFiredTriggerExists} THEN 1 ELSE 0 END, {AdoConstants.ColumnOverlapPolicy}, {AdoConstants.ColumnPauseReason}, {AdoConstants.ColumnPausedBy}, {AdoConstants.ColumnPausedAt} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountTriggerHeaders =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlTriggerGroupEqualsPredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlTriggerGroupLikePredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlTriggerNameEqualsPredicate = Invariant($" AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName}");

    public static readonly string SqlTriggerNameLikePredicate = Invariant($" AND {AdoConstants.ColumnTriggerName} LIKE @{SqlParameters.TriggerName}{SqlLikeEscapeClause}");

    public static readonly string SqlTriggerJobPredicate = Invariant($" AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlTriggerCalendarPredicate = Invariant($" AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    /// <summary>
    /// Narrows a listing to the triggers due to fire before an instant. A row whose NEXT_FIRE_TIME is
    /// null fails the comparison on every dialect, which is the reading
    /// <see cref="TriggerQuery.NextFireTimeBefore" /> documents; the value is bound through
    /// <c>GetDbDateTimeValue</c>, so this compares the same ticks the store wrote.
    /// </summary>
    public static readonly string SqlTriggerNextFireBeforePredicate = Invariant($" AND {AdoConstants.ColumnNextFireTime} < @{SqlParameters.NextFireBefore}");

    /// <summary>
    /// Opening of the trigger state filter; the caller appends <c>@state0[, @state1...])</c> for the
    /// internal states the requested <see cref="TriggerState" /> maps to.
    /// </summary>
    public static readonly string SqlTriggerStateInPredicateStart = Invariant($" AND {AdoConstants.ColumnTriggerState} IN (");

    /// <summary>
    /// Opening of the negated trigger state filter, for the state an unrecognised stored value reports
    /// as: the values it has to cover cannot be listed, so the others are excluded instead.
    /// </summary>
    public static readonly string SqlTriggerStateNotInPredicateStart = Invariant($" AND {AdoConstants.ColumnTriggerState} NOT IN (");

    /// <summary>
    /// Narrows a state filter to triggers that are currently executing.
    /// </summary>
    public static readonly string SqlTriggerExecutingPredicate = Invariant($" AND {SqlExecutingFiredTriggerExists}");

    /// <summary>
    /// Narrows a state filter to triggers that are not currently executing, so that a listing filtered by
    /// a state which executing outranks does not return rows it would then report as executing.
    /// </summary>
    public static readonly string SqlTriggerNotExecutingPredicate = Invariant($" AND NOT {SqlExecutingFiredTriggerExists}");

    public static readonly string SqlOrderByTriggerGroupAndName = Invariant($" ORDER BY {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerName}");

    // Correlates on j.SCHED_NAME instead of reusing @schedulerName, for the same reason
    // PausedTriggerGroupExists does: a named parameter referenced twice produces more placeholders
    // than bound parameters on providers that adapt named parameters positionally.
    private static readonly string PausedJobGroupExists =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} pg WHERE pg.{AdoConstants.ColumnSchedulerName} = j.{AdoConstants.ColumnSchedulerName} AND pg.{AdoConstants.ColumnJobGroup} = j.{AdoConstants.ColumnJobGroup}");

    public static readonly string SqlSelectJobGroupsWithPausedFlag =
        Invariant($"SELECT DISTINCT j.{AdoConstants.ColumnJobGroup}, CASE WHEN EXISTS ({PausedJobGroupExists}) THEN 1 ELSE 0 END AS IS_PAUSED FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} j WHERE j.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountJobGroups =
        Invariant($"SELECT COUNT(DISTINCT j.{AdoConstants.ColumnJobGroup}) FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} j WHERE j.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// The paused job group listing, read straight from PAUSED_JOB_GRPS so that a group paused while
    /// it holds no jobs is still reported. Unlike the trigger listing it needs no exclusion for
    /// <see cref="AdoConstants.AllGroupsPaused" />: pause-all is a trigger operation and never writes
    /// a marker row here.
    /// </summary>
    public static readonly string SqlSelectPausedJobGroups =
        Invariant($"SELECT {AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountPausedJobGroups =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlSelectUnpausedJobGroups =
        Invariant($"SELECT DISTINCT j.{AdoConstants.ColumnJobGroup} FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} j WHERE j.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND NOT EXISTS ({PausedJobGroupExists})");

    public static readonly string SqlCountUnpausedJobGroups =
        Invariant($"SELECT COUNT(DISTINCT j.{AdoConstants.ColumnJobGroup}) FROM {TablePrefixSubst}{AdoConstants.TableJobDetails} j WHERE j.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND NOT EXISTS ({PausedJobGroupExists})");

    /// <summary>
    /// Exact-name filter for the job group listing read straight from PAUSED_JOB_GRPS.
    /// </summary>
    public static readonly string SqlJobGroupNamePredicate = Invariant($" AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.GroupName}");

    /// <summary>
    /// Pattern-name filter for the job group listing read straight from PAUSED_JOB_GRPS.
    /// </summary>
    public static readonly string SqlJobGroupNameLikePredicate = Invariant($" AND {AdoConstants.ColumnJobGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause}");

    /// <summary>
    /// Exact-name filter for the job group listings that read from JOB_DETAILS under the alias 'j'.
    /// </summary>
    public static readonly string SqlAliasedJobGroupNamePredicate = Invariant($" AND j.{AdoConstants.ColumnJobGroup} = @{SqlParameters.GroupName}");

    /// <summary>
    /// Pattern-name filter for the job group listings that read from JOB_DETAILS under the alias 'j'.
    /// </summary>
    public static readonly string SqlAliasedJobGroupNameLikePredicate = Invariant($" AND j.{AdoConstants.ColumnJobGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause}");

    public static readonly string SqlOrderByJobGroup = Invariant($" ORDER BY {AdoConstants.ColumnJobGroup}");

    public static readonly string SqlOrderByAliasedJobGroup = Invariant($" ORDER BY j.{AdoConstants.ColumnJobGroup}");

    // Correlates on t.SCHED_NAME instead of reusing @schedulerName: each named parameter must be
    // referenced exactly once in the statement, because providers with bindByName=false adapt named
    // parameters positionally and a reused name would produce more placeholders than bound parameters.
    private static readonly string PausedTriggerGroupExists =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} pg WHERE pg.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND pg.{AdoConstants.ColumnTriggerGroup} = t.{AdoConstants.ColumnTriggerGroup}");

    public static readonly string SqlSelectTriggerGroupsWithPausedFlag =
        Invariant($"SELECT DISTINCT t.{AdoConstants.ColumnTriggerGroup}, CASE WHEN EXISTS ({PausedTriggerGroupExists}) THEN 1 ELSE 0 END AS IS_PAUSED FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountTriggerGroups =
        Invariant($"SELECT COUNT(DISTINCT t.{AdoConstants.ColumnTriggerGroup}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// Excludes the "everything is paused" marker <see cref="AdoConstants.AllGroupsPaused" /> from a
    /// listing. Only the listings that read PAUSED_TRIGGER_GRPS need it: the marker is a row in that
    /// table but no trigger belongs to it, so it is not a group and must not be reported as one. The
    /// other group listings read TRIGGERS, where it cannot appear.
    /// </summary>
    private static readonly string ExceptAllGroupsPausedMarker =
        Invariant($" AND {AdoConstants.ColumnTriggerGroup} <> '{AdoConstants.AllGroupsPaused}'");

    public static readonly string SqlSelectPausedTriggerGroups =
        Invariant($"SELECT {AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}{ExceptAllGroupsPausedMarker}");

    /// <summary>
    /// Every paused trigger group, the all-groups marker included, and every paused job group, in one
    /// statement; the second column says which table a row came from, <c>T</c> or <c>J</c>. An acquisition
    /// round that fires a trigger whose stored state asks after its groups reads this once (#4066), where
    /// each such fire made the one to three reads <see cref="SqlSelectPausedTriggerGroup" /> and
    /// <see cref="SqlSelectPausedJobGroup" /> make. Both tables hold at most a row per group a deployment
    /// has ever paused. The scheduler name is bound twice, under two names, because the statement names
    /// it twice and a provider that binds positionally needs a parameter per placeholder.
    /// </summary>
    public static readonly string SqlSelectPausedGroups =
        Invariant($"SELECT {AdoConstants.ColumnTriggerGroup}, 'T' FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}")
        + Invariant($" UNION ALL SELECT {AdoConstants.ColumnJobGroup}, 'J' FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerNameAgain}");

    public static readonly string SqlCountPausedTriggerGroups =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}{ExceptAllGroupsPausedMarker}");

    public static readonly string SqlSelectUnpausedTriggerGroups =
        Invariant($"SELECT DISTINCT t.{AdoConstants.ColumnTriggerGroup} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND NOT EXISTS ({PausedTriggerGroupExists})");

    public static readonly string SqlCountUnpausedTriggerGroups =
        Invariant($"SELECT COUNT(DISTINCT t.{AdoConstants.ColumnTriggerGroup}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND NOT EXISTS ({PausedTriggerGroupExists})");

    /// <summary>
    /// Exact-name filter for the trigger group listing read straight from PAUSED_TRIGGER_GRPS.
    /// </summary>
    public static readonly string SqlTriggerGroupNamePredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.GroupName}");

    /// <summary>
    /// Pattern-name filter for the trigger group listing read straight from PAUSED_TRIGGER_GRPS.
    /// </summary>
    public static readonly string SqlTriggerGroupNameLikePredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause}");

    /// <summary>
    /// Exact-name filter for the trigger group listings that read from TRIGGERS under the alias 't'.
    /// </summary>
    public static readonly string SqlAliasedTriggerGroupNamePredicate = Invariant($" AND t.{AdoConstants.ColumnTriggerGroup} = @{SqlParameters.GroupName}");

    /// <summary>
    /// Pattern-name filter for the trigger group listings that read from TRIGGERS under the alias 't'.
    /// </summary>
    public static readonly string SqlAliasedTriggerGroupNameLikePredicate = Invariant($" AND t.{AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause}");

    public static readonly string SqlOrderByTriggerGroup = Invariant($" ORDER BY {AdoConstants.ColumnTriggerGroup}");

    public static readonly string SqlOrderByAliasedTriggerGroup = Invariant($" ORDER BY t.{AdoConstants.ColumnTriggerGroup}");

    public static readonly string SqlSelectCalendarNames =
        Invariant($"SELECT {AdoConstants.ColumnCalendarName} FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountCalendarNames =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableCalendars} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCalendarNameEqualsPredicate = Invariant($" AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    public static readonly string SqlCalendarNameLikePredicate = Invariant($" AND {AdoConstants.ColumnCalendarName} LIKE @{SqlParameters.CalendarName}{SqlLikeEscapeClause}");

    public static readonly string SqlOrderByCalendarName = Invariant($" ORDER BY {AdoConstants.ColumnCalendarName}");

    /// <summary>
    /// The fire-instance listing: one page of FIRED_TRIGGERS rows, projected in the order
    /// <c>ReadFireInstance</c> reads them.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="SqlSelectFiredTriggers" />, which is deliberately unpaged and selects
    /// every column for the recovery passes. This one names its columns, because a page has to be read
    /// positionally, and carries the ORDER BY that paging requires.
    /// </remarks>
    public static readonly string SqlSelectFireInstances =
        Invariant($"SELECT {AdoConstants.ColumnEntryId}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnEntryState}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnProgress}, {AdoConstants.ColumnProgressMessage}, {AdoConstants.ColumnInterruptRequestedTime} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountFireInstances =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// The cluster's in-flight work per execution group, which is what a cluster-scoped execution limit
    /// is counted against.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The fired-triggers table is already the cluster's reservation ledger — a row appears when a node
    /// acquires a trigger, turns into the execution, and is deleted on completion or by cluster
    /// recovery — so the ceiling needs no table, column or migration of its own. Every state counts:
    /// an ACQUIRED row is a reservation another node has taken and is a slot that is genuinely spoken
    /// for.
    /// </para>
    /// <para>
    /// The grouping is by both columns rather than by EXECUTION_GROUP alone because
    /// <see cref="ExecutionLimits.UsesTriggerGroupWhenUnset" /> lets the trigger group stand in for an
    /// absent execution group; folding the pair down to one key is done in C#, by the same
    /// <c>ResolveGroupKey</c> the acquisition filter uses, which is why this needs no dialect variants.
    /// Row count is the number of distinct pairs in flight — tens, not thousands.
    /// </para>
    /// <para>
    /// Deliberately not narrowed to nodes that are still checking in. A node that has missed a check-in
    /// but is still running jobs would stop counting, which would let the cluster exceed the ceiling;
    /// counting its rows until recovery deletes them under-serves the quota instead, and that is the
    /// direction a quota should err in.
    /// </para>
    /// <para>
    /// No index leads with EXECUTION_GROUP, and <c>ExecutionCeilingBenchmark</c> is why (#3364): up to
    /// about a thousand rows in flight this statement costs a round trip and almost nothing else, so a
    /// covering index buys nothing measurable, and it would be a write cost on a table every firing
    /// inserts into and deletes from. Past that the scan does show, and the tuning note in
    /// <c>execution-groups.md</c> carries the index for the deployments that get there.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectExecutionGroupsInFlight =
        Invariant($"SELECT {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnTriggerGroup}, COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} GROUP BY {AdoConstants.ColumnExecutionGroup}, {AdoConstants.ColumnTriggerGroup}");

    /// <summary>
    /// The scheduler's due backlog per execution group (#4401): how many <c>WAITING</c> triggers have a
    /// fire time at or before <c>@noLaterThan</c>, and the earliest of those fire times.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not narrowed to the groups this node serves, unlike the misfire count: every node reports the
    /// whole scheduler's backlog, so the cluster's nodes agree and the gauge aggregates with <c>max</c>.
    /// No misfire predicate either: a trigger that ignores misfires is still due.
    /// </para>
    /// <para>
    /// <c>PAUSED</c> and <c>BLOCKED</c> wait on purpose, and an <c>ACQUIRED</c> row is about to fire, so
    /// none of them is backlog.
    /// </para>
    /// <para>
    /// Seeks <c>IDX_QRTZ_T_NFT_ST</c> on the state and fire time. EXECUTION_GROUP is not in that index,
    /// so the grouping reads every due row and its cost grows with the backlog.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectDueTriggersByExecutionGroup =
        Invariant($"SELECT {AdoConstants.ColumnExecutionGroup}, COUNT(*), MIN({AdoConstants.ColumnNextFireTime}) FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND {AdoConstants.ColumnNextFireTime} <= @{SqlParameters.NoLaterThan} GROUP BY {AdoConstants.ColumnExecutionGroup}");

    public static readonly string SqlFireInstanceTriggerGroupEqualsPredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlFireInstanceTriggerGroupLikePredicate = Invariant($" AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause}");

    public static readonly string SqlFireInstanceTriggerNameEqualsPredicate = Invariant($" AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName}");

    public static readonly string SqlFireInstanceTriggerNameLikePredicate = Invariant($" AND {AdoConstants.ColumnTriggerName} LIKE @{SqlParameters.TriggerName}{SqlLikeEscapeClause}");

    public static readonly string SqlFireInstanceJobPredicate = Invariant($" AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlFireInstanceInstancePredicate = Invariant($" AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}");

    /// <summary>
    /// The state filter. A fire instance is either reserved or running, so the two
    /// <see cref="Quartz.FireInstanceState" /> members map onto stored states rather than onto one
    /// column value each: everything that is not ACQUIRED is an execution the store has started.
    /// </summary>
    public static readonly string SqlFireInstanceStateEqualsPredicate = Invariant($" AND {AdoConstants.ColumnEntryState} = @{SqlParameters.EntryState}");

    /// <inheritdoc cref="SqlFireInstanceStateEqualsPredicate" />
    public static readonly string SqlFireInstanceStateNotEqualsPredicate = Invariant($" AND {AdoConstants.ColumnEntryState} <> @{SqlParameters.EntryState}");

    /// <summary>
    /// Trigger group and name are not unique across fire instances — one trigger can have several
    /// firings at once — so the entry id is the tiebreaker that makes a page deterministic.
    /// </summary>
    public static readonly string SqlOrderByFireInstance =
        Invariant($" ORDER BY {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnEntryId}");

    // UPDATE

    public static readonly string SqlUpdateBlobTrigger =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableBlobTriggers} SET {AdoConstants.ColumnBlob} = @{SqlParameters.Blob} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateCalendar =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableCalendars} SET {AdoConstants.ColumnCalendar} = @{SqlParameters.Calendar} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnCalendarName} = @{SqlParameters.CalendarName}");

    public static readonly string SqlUpdateCronTrigger =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableCronTriggers} SET {AdoConstants.ColumnCronExpression} = @{SqlParameters.TriggerCronExpression}, {AdoConstants.ColumnTimeZoneId} = @{SqlParameters.TimeZoneId} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateJobData =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableJobDetails} SET {AdoConstants.ColumnJobDataMap} = @{SqlParameters.JobDataMap} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    public static readonly string SqlUpdateJobDetail =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableJobDetails} SET {AdoConstants.ColumnDescription} = @{SqlParameters.JobDescription}, {AdoConstants.ColumnJobClass} = @{SqlParameters.JobType}, {AdoConstants.ColumnIsDurable} = @{SqlParameters.JobDurable}, {AdoConstants.ColumnIsNonConcurrent} = @{SqlParameters.JobVolatile}, {AdoConstants.ColumnIsUpdateData} = @{SqlParameters.JobStateful}, {AdoConstants.ColumnRequestsRecovery} = @{SqlParameters.JobRequestsRecovery}, {AdoConstants.ColumnJobDataMap} = @{SqlParameters.JobDataMap}  WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    /// <summary>
    /// Every trigger of one job into one state — except the ones awaiting a parent, which belong to
    /// that parent's settlement rather than to the sibling firing whose completion moves the rest.
    /// </summary>
    /// <remarks>
    /// The excluded state is a literal rather than a parameter: it is a constant of the schema, as the
    /// fired-trigger state in <see cref="SqlExecutingFiredTriggerExists" /> is, and binding it would add
    /// a parameter whose value never changes to a statement the two job-wide completions issue.
    /// </remarks>
    public static readonly string SqlUpdateJobTriggerStates =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup} AND {AdoConstants.ColumnTriggerState} <> '{AdoConstants.StateAwaiting}'");

    public static readonly string SqlUpdateJobTriggerStatesFromOtherState =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState}");

    // The version is written with every check-in rather than once: a row an older node wrote and this
    // node took over under the same instance id would otherwise keep saying NULL for as long as it lived.
    public static readonly string SqlUpdateSchedulerState =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableSchedulerState} SET {AdoConstants.ColumnLastCheckinTime} = @{SqlParameters.LastCheckinTime}, {AdoConstants.ColumnQuartzVersion} = @{SqlParameters.QuartzVersion} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}");

    public static readonly string SqlUpdateSimpleTrigger =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableSimpleTriggers} SET {AdoConstants.ColumnRepeatCount} = @{SqlParameters.TriggerRepeatCount}, {AdoConstants.ColumnRepeatInterval} = @{SqlParameters.TriggerRepeatInterval}, {AdoConstants.ColumnTimesTriggered} = @{SqlParameters.TriggerTimesTriggered} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // The preferred node columns are only written when the pin was actually changed on the trigger
    // instance, so each UPDATE comes in two flavours. Writing the pin back unconditionally would
    // clobber concurrent changes (ClusterRecover's failover reset, an UpdateTriggerDetails re-pin)
    // with the value that happened to be loaded at acquire time. Folding the columns into the main
    // UPDATE — rather than issuing a second statement — keeps it to one round-trip either way.
    private const string PreferredNodeSetClause =
        $", {AdoConstants.ColumnPreferredNode} = @{SqlParameters.TriggerPreferredNode}, {AdoConstants.ColumnPreferredNodeAuto} = @{SqlParameters.TriggerPreferredNodeAuto}";

    // The retry columns are written unconditionally, unlike the pin: a trigger's policy is part of
    // its definition, and its attempt is advanced only by the completion path, which holds the
    // trigger it is writing. The clause sits before the pin's in every flavour, so the binder adds
    // its two parameters in the same place whichever statement was picked.
    private const string RetrySetClause =
        $", {AdoConstants.ColumnRetryPolicy} = @{SqlParameters.TriggerRetryPolicy}, {AdoConstants.ColumnRetryAttempt} = @{SqlParameters.TriggerRetryAttempt}";

    // The continuation columns are written unconditionally too, and for the reason the retry columns
    // are: what a trigger waits for is part of its definition, so a definition that names nothing
    // clears a stored one. The clause sits between the retry clause and the optional pin in every
    // flavour, so the binder adds its three parameters in the same place whichever was picked.
    private const string ContinuationSetClause =
        $", {AdoConstants.ColumnContinuesTriggerName} = @{SqlParameters.TriggerContinuesName}, {AdoConstants.ColumnContinuesTriggerGroup} = @{SqlParameters.TriggerContinuesGroup}, {AdoConstants.ColumnContinuationCondition} = @{SqlParameters.TriggerContinuationCondition}";

    // The overlap policy is written unconditionally, for the reason the continuation is: it is part of
    // the trigger's definition. It follows the continuation clause and precedes the optional pin in
    // every flavour, so the binder adds its parameter in the same place whichever was picked.
    private const string OverlapSetClause =
        $", {AdoConstants.ColumnOverlapPolicy} = @{SqlParameters.TriggerOverlapPolicy}";

    // The misfire threshold is written unconditionally, for the reason the overlap policy is: it is part
    // of the trigger's definition. It follows the overlap clause and precedes the optional pin in every
    // flavour, so the binder adds its parameter in the same place whichever was picked.
    private const string MisfireThresholdSetClause =
        $", {AdoConstants.ColumnMisfireThreshold} = @{SqlParameters.TriggerMisfireThreshold}";

    // Whether the trigger measures from completion is written unconditionally too, and follows the misfire
    // threshold for the same reason (#4140).
    private const string FixedDelaySetClause =
        $", {AdoConstants.ColumnFixedDelay} = @{SqlParameters.TriggerFixedDelay}";

    public static readonly string SqlUpdateTrigger =
        Invariant($@"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnJobName} = @{SqlParameters.TriggerJobName}, {AdoConstants.ColumnJobGroup} = @{SqlParameters.TriggerJobGroup}, {AdoConstants.ColumnDescription} = @{SqlParameters.TriggerDescription}, {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime},
                        {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnEndTime} = @{SqlParameters.TriggerEndTime}, {AdoConstants.ColumnCalendarName} = @{SqlParameters.TriggerCalendarName}, {AdoConstants.ColumnMisfireInstruction} = @{SqlParameters.TriggerMisfireInstruction}, {AdoConstants.ColumnPriority} = @{SqlParameters.TriggerPriority}, {AdoConstants.ColumnJobDataMap} = @{SqlParameters.TriggerJobJobDataMap}, {AdoConstants.ColumnExecutionGroup} = @{SqlParameters.TriggerExecutionGroup}{RetrySetClause}{ContinuationSetClause}{OverlapSetClause}{MisfireThresholdSetClause}{FixedDelaySetClause}
                        WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateTriggerWithPreferredNode =
        Invariant($@"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnJobName} = @{SqlParameters.TriggerJobName}, {AdoConstants.ColumnJobGroup} = @{SqlParameters.TriggerJobGroup}, {AdoConstants.ColumnDescription} = @{SqlParameters.TriggerDescription}, {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime},
                        {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnEndTime} = @{SqlParameters.TriggerEndTime}, {AdoConstants.ColumnCalendarName} = @{SqlParameters.TriggerCalendarName}, {AdoConstants.ColumnMisfireInstruction} = @{SqlParameters.TriggerMisfireInstruction}, {AdoConstants.ColumnPriority} = @{SqlParameters.TriggerPriority}, {AdoConstants.ColumnJobDataMap} = @{SqlParameters.TriggerJobJobDataMap}, {AdoConstants.ColumnExecutionGroup} = @{SqlParameters.TriggerExecutionGroup}{RetrySetClause}{ContinuationSetClause}{OverlapSetClause}{MisfireThresholdSetClause}{FixedDelaySetClause}{PreferredNodeSetClause}
                        WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateFiredTrigger = Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableFiredTriggers} SET {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName}, {AdoConstants.ColumnFiredTime} = @{SqlParameters.FiredTime}, {AdoConstants.ColumnScheduledTime} = @{SqlParameters.ScheduledTime}, {AdoConstants.ColumnEntryState} = @{SqlParameters.EntryState}, {AdoConstants.ColumnJobName} = @{SqlParameters.JobName}, {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}, {AdoConstants.ColumnIsNonConcurrent} = @{SqlParameters.IsNonConcurrent}, {AdoConstants.ColumnRequestsRecovery} = @{SqlParameters.RequestsRecover}, {AdoConstants.ColumnExecutionGroup} = @{SqlParameters.ExecutionGroup}, {AdoConstants.ColumnOccurrenceTime} = @{SqlParameters.OccurrenceTime}, {AdoConstants.ColumnRetryAttempt} = @{SqlParameters.FiredRetryAttempt} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId}");

    /// <summary>
    /// What a running firing last reported, written onto its own row by primary key and nothing else:
    /// no state is compared and no lock is taken, because the row belongs to the node writing it and a
    /// completed firing's row is simply not there to update.
    /// </summary>
    public static readonly string SqlUpdateFireInstanceProgress =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableFiredTriggers} SET {AdoConstants.ColumnProgress} = @{SqlParameters.Progress}, {AdoConstants.ColumnProgressMessage} = @{SqlParameters.ProgressMessage} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId}");

    /// <summary>
    /// The node an executing firing runs on, by its entry id: who a request to interrupt it goes to.
    /// </summary>
    public static readonly string SqlSelectExecutingFiredTriggerInstance =
        Invariant($"SELECT {AdoConstants.ColumnInstanceName} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId} AND {AdoConstants.ColumnEntryState} = @{SqlParameters.ExecutingState}");

    /// <summary>
    /// A request to interrupt an executing firing, written onto its row by primary key under no lock: the
    /// node running it reads the column, nothing else writes it, and a completed firing's row is simply not
    /// there to update (#4071).
    /// </summary>
    public static readonly string SqlUpdateFiredTriggerInterruptRequested =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableFiredTriggers} SET {AdoConstants.ColumnInterruptRequestedTime} = @{SqlParameters.InterruptRequestedTime} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId} AND {AdoConstants.ColumnEntryState} = @{SqlParameters.ExecutingState}");

    /// <summary>
    /// The firings of one node that carry an interrupt request, on <c>IDX_QRTZ_FT_INST_JOB_REQ_RCVRY</c>,
    /// whose leading pair narrows the read to that node's rows (#4071).
    /// </summary>
    public static readonly string SqlSelectFiredTriggerInterruptRequests =
        Invariant($"SELECT {AdoConstants.ColumnEntryId} FROM {TablePrefixSubst}{AdoConstants.TableFiredTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.InstanceName} AND {AdoConstants.ColumnInterruptRequestedTime} IS NOT NULL");

    public static readonly string SqlUpdateTriggerGroupStateFromStateEquals =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState}");

    public static readonly string SqlUpdateTriggerGroupStateFromStateLike =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.TriggerGroup}{SqlLikeEscapeClause} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState}");

    /// <summary>
    /// Prefix of the group state transition; the caller appends an old-state predicate built by
    /// <c>AdoUtil.BuildTriggerStatePredicate</c>.
    /// </summary>
    public static readonly string SqlUpdateTriggerGroupStateFromStatesEqualsPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.GroupName} AND ");

    /// <inheritdoc cref="SqlUpdateTriggerGroupStateFromStatesEqualsPrefix" />
    public static readonly string SqlUpdateTriggerGroupStateFromStatesLikePrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause} AND ");

    public static readonly string SqlUpdateTriggerSkipData =
        Invariant($@"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnJobName} = @{SqlParameters.TriggerJobName}, {AdoConstants.ColumnJobGroup} = @{SqlParameters.TriggerJobGroup}, {AdoConstants.ColumnDescription} = @{SqlParameters.TriggerDescription}, {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime},
                        {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnEndTime} = @{SqlParameters.TriggerEndTime}, {AdoConstants.ColumnCalendarName} = @{SqlParameters.TriggerCalendarName}, {AdoConstants.ColumnMisfireInstruction} = @{SqlParameters.TriggerMisfireInstruction}, {AdoConstants.ColumnPriority} = @{SqlParameters.TriggerPriority}, {AdoConstants.ColumnExecutionGroup} = @{SqlParameters.TriggerExecutionGroup}{RetrySetClause}{ContinuationSetClause}{OverlapSetClause}{MisfireThresholdSetClause}{FixedDelaySetClause}
                    WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateTriggerSkipDataWithPreferredNode =
        Invariant($@"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnJobName} = @{SqlParameters.TriggerJobName}, {AdoConstants.ColumnJobGroup} = @{SqlParameters.TriggerJobGroup}, {AdoConstants.ColumnDescription} = @{SqlParameters.TriggerDescription}, {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime},
                        {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnEndTime} = @{SqlParameters.TriggerEndTime}, {AdoConstants.ColumnCalendarName} = @{SqlParameters.TriggerCalendarName}, {AdoConstants.ColumnMisfireInstruction} = @{SqlParameters.TriggerMisfireInstruction}, {AdoConstants.ColumnPriority} = @{SqlParameters.TriggerPriority}, {AdoConstants.ColumnExecutionGroup} = @{SqlParameters.TriggerExecutionGroup}{RetrySetClause}{ContinuationSetClause}{OverlapSetClause}{MisfireThresholdSetClause}{FixedDelaySetClause}{PreferredNodeSetClause}
                    WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // What a trigger row written in a state that is not paused forgets: the record of the pause it
    // may have had. The record is read only while the row is paused and a resume clears it, but a write
    // that ends the pause some other way — a replace, above all — would leave it for a later reasonless
    // pause to bring back. Folded into the UPDATE that write makes anyway rather than a statement of its
    // own, and after every parameter, so the binding is the same in every flavour.
    private const string PauseClearSetClause =
        $", {AdoConstants.ColumnPauseReason} = NULL, {AdoConstants.ColumnPausedBy} = NULL, {AdoConstants.ColumnPausedAt} = NULL ";

    /// <summary>
    /// <see cref="SqlUpdateTrigger" />, for a row written in a state that is not paused: it also forgets
    /// the pause's record.
    /// </summary>
    public static readonly string SqlUpdateTriggerClearingPause = ClearingPause(SqlUpdateTrigger);

    /// <inheritdoc cref="SqlUpdateTriggerClearingPause" />
    public static readonly string SqlUpdateTriggerWithPreferredNodeClearingPause = ClearingPause(SqlUpdateTriggerWithPreferredNode);

    /// <inheritdoc cref="SqlUpdateTriggerClearingPause" />
    public static readonly string SqlUpdateTriggerSkipDataClearingPause = ClearingPause(SqlUpdateTriggerSkipData);

    /// <inheritdoc cref="SqlUpdateTriggerClearingPause" />
    public static readonly string SqlUpdateTriggerSkipDataWithPreferredNodeClearingPause = ClearingPause(SqlUpdateTriggerSkipDataWithPreferredNode);

    /// <summary>
    /// The trigger UPDATE with <see cref="PauseClearSetClause" /> as the last assignment of its SET list.
    /// </summary>
    private static string ClearingPause(string update)
    {
        int where = update.IndexOf("WHERE ", StringComparison.Ordinal);
        return update.Insert(where, PauseClearSetClause);
    }

    // Compare-and-swap for the auto-pin claim/steal: only writes when the columns still hold the
    // values observed at acquisition time, so a concurrent re-pin or clear wins over the claim.
    public static readonly string SqlUpdateTriggerPreferredNodeConditional =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnPreferredNode} = @{SqlParameters.TriggerPreferredNode}, {AdoConstants.ColumnPreferredNodeAuto} = @{SqlParameters.TriggerPreferredNodeAuto} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnPreferredNode} = @{SqlParameters.ExpectedPreferredNode} AND {AdoConstants.ColumnPreferredNodeAuto} = @{SqlParameters.ExpectedPreferredNodeAuto}");

    // Failover reset: only auto-claimed pins belonging to the dead node are released back to the
    // "*" sentinel. Explicit pins are left alone so the original node reclaims them.
    public static readonly string SqlRepinTriggersFromDeadNode =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnPreferredNode} = @{SqlParameters.NewPreferredNode}, {AdoConstants.ColumnPreferredNodeAuto} = @{SqlParameters.NewPreferredNodeAuto} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnPreferredNode} = @{SqlParameters.OldPreferredNode} AND {AdoConstants.ColumnPreferredNodeAuto} = @{SqlParameters.OldPreferredNodeAuto}");

    public static readonly string SqlUpdateTriggerState =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateTriggerStateFromState =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState}");

    /// <summary>
    /// Prefix of the single-trigger state transition; the caller appends an old-state predicate built
    /// by <c>AdoUtil.BuildTriggerStatePredicate</c>.
    /// </summary>
    public static readonly string SqlUpdateTriggerStateFromStatesPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND ");

    public static readonly string SqlUpdateTriggerStateFromStateWithNextFireTime =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState} AND {AdoConstants.ColumnNextFireTime} = @{SqlParameters.NextFireTime}");

    /// <summary>
    /// Prefix of the store-wide state transition; the caller appends an old-state predicate built by
    /// <c>AdoUtil.BuildTriggerStatePredicate</c>.
    /// </summary>
    public static readonly string SqlUpdateTriggerStatesFromOtherStatesPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    // What a pause records, written by the statement that pauses: a row never becomes paused without
    // its record, and a row that was already paused is not matched, so it keeps the record it had.
    private const string PauseSetClause =
        $", {AdoConstants.ColumnPauseReason} = @{SqlParameters.PauseReason}, {AdoConstants.ColumnPausedBy} = @{SqlParameters.PausedBy}, {AdoConstants.ColumnPausedAt} = @{SqlParameters.PausedAt}";

    /// <summary>
    /// Prefix of the key-set pause; the caller appends an old-state predicate built by
    /// <c>AdoUtil.BuildTriggerStatePredicate</c> and a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>.
    /// </summary>
    public static readonly string SqlPauseTriggerStatesPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState}{PauseSetClause} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND ");

    /// <summary>
    /// Prefix of the pause of every trigger in one group; the caller appends an old-state predicate.
    /// </summary>
    public static readonly string SqlPauseTriggerGroupStatesEqualsPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState}{PauseSetClause} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.GroupName} AND ");

    /// <inheritdoc cref="SqlPauseTriggerGroupStatesEqualsPrefix" />
    public static readonly string SqlPauseTriggerGroupStatesLikePrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState}{PauseSetClause} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} LIKE @{SqlParameters.GroupName}{SqlLikeEscapeClause} AND ");

    /// <summary>
    /// Prefix of what a resume forgets about the pause; the caller appends a key-set predicate built by
    /// <c>AdoUtil.BuildTriggerKeyPredicate</c>.
    /// </summary>
    /// <remarks>
    /// Only rows that carry a record: every record has a <c>PAUSED_AT</c>, so a trigger paused without
    /// one — by a reasonless pause, or by a 4.2 node — is not written at all.
    /// </remarks>
    public static readonly string SqlClearTriggerPausesPrefix =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnPauseReason} = NULL, {AdoConstants.ColumnPausedBy} = NULL, {AdoConstants.ColumnPausedAt} = NULL WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnPausedAt} IS NOT NULL AND ");

    public static readonly string SqlInsertPausedTriggerGroupWithPause =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TablePausedTriggers} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnPauseReason}, {AdoConstants.ColumnPausedBy}, {AdoConstants.ColumnPausedAt}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.PauseReason}, @{SqlParameters.PausedBy}, @{SqlParameters.PausedAt})");

    public static readonly string SqlInsertPausedJobGroupWithPause =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TablePausedJobs} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnPauseReason}, {AdoConstants.ColumnPausedBy}, {AdoConstants.ColumnPausedAt}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.JobGroup}, @{SqlParameters.PauseReason}, @{SqlParameters.PausedBy}, @{SqlParameters.PausedAt})");

    /// <summary>
    /// A trigger's state and its own pause record, beside its trigger group's, its job group's and the
    /// pause-all marker's, in one round trip: the others are what a trigger paused only because its group
    /// is answers. Whether the trigger group has a row at all is read too, since a row the marker made
    /// has no record of its own.
    /// </summary>
    public static readonly string SqlSelectTriggerPause =
        Invariant($"SELECT t.{AdoConstants.ColumnTriggerState}, t.{AdoConstants.ColumnPauseReason}, t.{AdoConstants.ColumnPausedBy}, t.{AdoConstants.ColumnPausedAt}, tg.{AdoConstants.ColumnPauseReason}, tg.{AdoConstants.ColumnPausedBy}, tg.{AdoConstants.ColumnPausedAt}, jg.{AdoConstants.ColumnPauseReason}, jg.{AdoConstants.ColumnPausedBy}, jg.{AdoConstants.ColumnPausedAt}, tg.{AdoConstants.ColumnTriggerGroup}, m.{AdoConstants.ColumnPauseReason}, m.{AdoConstants.ColumnPausedBy}, m.{AdoConstants.ColumnPausedAt} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t LEFT JOIN {TablePrefixSubst}{AdoConstants.TablePausedTriggers} tg ON tg.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND tg.{AdoConstants.ColumnTriggerGroup} = t.{AdoConstants.ColumnTriggerGroup} LEFT JOIN {TablePrefixSubst}{AdoConstants.TablePausedJobs} jg ON jg.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND jg.{AdoConstants.ColumnJobGroup} = t.{AdoConstants.ColumnJobGroup} LEFT JOIN {TablePrefixSubst}{AdoConstants.TablePausedTriggers} m ON m.{AdoConstants.ColumnSchedulerName} = t.{AdoConstants.ColumnSchedulerName} AND m.{AdoConstants.ColumnTriggerGroup} = @{SqlParameters.AllGroupsPaused} WHERE t.{AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND t.{AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND t.{AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectTriggerGroupPause =
        Invariant($"SELECT {AdoConstants.ColumnPauseReason}, {AdoConstants.ColumnPausedBy}, {AdoConstants.ColumnPausedAt} FROM {TablePrefixSubst}{AdoConstants.TablePausedTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlSelectJobGroupPause =
        Invariant($"SELECT {AdoConstants.ColumnPauseReason}, {AdoConstants.ColumnPausedBy}, {AdoConstants.ColumnPausedAt} FROM {TablePrefixSubst}{AdoConstants.TablePausedJobs} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup}");

    // A retry, written at completion. Narrow on purpose: the trigger's schedule has not changed, only
    // where it fires next and how many attempts at the current occurrence are behind it. The state
    // goes with them because the completing trigger is leaving whatever state its firing left it in.
    public static readonly string SqlUpdateTriggerForRetry =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnRetryAttempt} = @{SqlParameters.TriggerRetryAttempt}, {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // The other end of a retry: the occurrence is done with, so the count goes back to zero and
    // nothing else about the trigger is touched — its state and fire times are whatever its firing
    // already made them.
    public static readonly string SqlClearTriggerRetryAttempt =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnRetryAttempt} = 0 WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // ---------------------------------------------------------------------------------------------
    // Continuations. Every statement names AWAITING, which is what makes settlement one-shot: a row
    // the parent has already released or parked is no longer in that state, so its next firing
    // selects nothing. No index is added for the lookup - IDX_QRTZ_T_NFT_ST leads with SCHED_NAME and
    // TRIGGER_STATE, and AWAITING is a small partition of a schedule that uses continuations at all.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The triggers waiting for one trigger's firing: their keys and the condition each of them
    /// waits on, which is everything the completion needs to decide release from discard.
    /// </summary>
    public static readonly string SqlSelectAwaitingContinuations =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnContinuationCondition} FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND {AdoConstants.ColumnContinuesTriggerName} = @{SqlParameters.TriggerContinuesName} AND {AdoConstants.ColumnContinuesTriggerGroup} = @{SqlParameters.TriggerContinuesGroup}");

    /// <summary>
    /// A trigger's header beside the triggers awaiting it, in one statement (#4066): the first half is
    /// <see cref="SqlSelectTriggerHeader" /> with the key in front, the second the rows
    /// <see cref="SqlSelectAwaitingContinuations" /> finds, projected the same way, and the last column
    /// says which half a row came from — 0 for the header, 1 for a trigger awaiting it. A lock-free
    /// completion of a spent trigger reads here what its awaiting probe and its header double-check read
    /// in two. The awaiting half stands on its own rather than hanging off the header's row because the
    /// parent's row may be gone while triggers still await it, and the completion has to see them either
    /// way. The scheduler name is bound twice, under two names, for the reason
    /// <see cref="SqlSelectPausedGroups" /> binds it twice.
    /// </summary>
    public static readonly string SqlSelectTriggerHeaderAndAwaiting =
        Invariant($"SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerType}, 0 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}")
        + Invariant($" UNION ALL SELECT {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerState}, {AdoConstants.ColumnNextFireTime}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerType}, 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerNameAgain} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.State} AND {AdoConstants.ColumnContinuesTriggerName} = @{SqlParameters.TriggerContinuesName} AND {AdoConstants.ColumnContinuesTriggerGroup} = @{SqlParameters.TriggerContinuesGroup}");

    /// <summary>
    /// What a row whose wait is over keeps of it: nothing. A released trigger is an ordinary one, so
    /// it names no parent — a listing reports it waiting for nothing, rebuilding it does not re-arm the
    /// wait, and a later reset from an error keeps its schedule.
    /// </summary>
    private const string ForgetContinuationSetClause =
        $", {AdoConstants.ColumnContinuesTriggerName} = NULL, {AdoConstants.ColumnContinuesTriggerGroup} = NULL, {AdoConstants.ColumnContinuationCondition} = NULL";

    /// <summary>
    /// Releases one awaiting trigger into the ordinary schedule at the fire time the store worked out
    /// for it — the later of now and its start time, past any calendar exclusion — forgetting the
    /// parent it waited for.
    /// </summary>
    /// <remarks>
    /// The old state is named so that a row somebody settled first is left alone.
    /// </remarks>
    public static readonly string SqlReleaseContinuation =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = @{SqlParameters.NewState}, {AdoConstants.ColumnNextFireTime} = @{SqlParameters.ReleaseTime}{ForgetContinuationSetClause} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerState} = @{SqlParameters.OldState}");

    /// <summary>
    /// Gives a continuation reset out of the error state a fire time, the same way a release does, and
    /// forgets its parent the way a release does. Runs only against a row that names a parent — which
    /// in the error state is a continuation parked because its parent was deleted, a released one
    /// naming none — so an ordinary trigger's reset is untouched.
    /// </summary>
    public static readonly string SqlResetContinuationFireTime =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnNextFireTime} = CASE WHEN {AdoConstants.ColumnStartTime} > @{SqlParameters.ReleaseTimeCompare} THEN {AdoConstants.ColumnStartTime} ELSE @{SqlParameters.ReleaseTime} END{ForgetContinuationSetClause} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnContinuesTriggerName} IS NOT NULL");

    public static readonly string SqlUpdateMisfireOrigFireTime =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnMisfireOriginalFireTime} = @{SqlParameters.MisfireOrigFireTime} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    // Targeted misfire recovery UPDATE — only touches columns that change during UpdateAfterMisfire.
    // START_TIME is included because SimpleTrigger's RescheduleNowWith* policies modify it.
    public static readonly string SqlUpdateTriggerMisfire =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime}, {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnRetryAttempt} = @{SqlParameters.TriggerRetryAttempt} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    public static readonly string SqlUpdateTriggerMisfireWithOrigFireTime =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnNextFireTime} = @{SqlParameters.TriggerNextFireTime}, {AdoConstants.ColumnPreviousFireTime} = @{SqlParameters.TriggerPreviousFireTime}, {AdoConstants.ColumnTriggerState} = @{SqlParameters.TriggerState}, {AdoConstants.ColumnStartTime} = @{SqlParameters.TriggerStartTime}, {AdoConstants.ColumnRetryAttempt} = @{SqlParameters.TriggerRetryAttempt}, {AdoConstants.ColumnMisfireOriginalFireTime} = @{SqlParameters.TriggerMisfireOrigFireTime} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// Appended to a statement that writes a trigger's row by key, holds the write to the row as it was
    /// read: <c>NEXT_FIRE_TIME</c> is the row's version stamp, because every fire, misfire, release and
    /// replace of the row moves it (#4067). A write that read the row under <c>TRIGGER_ACCESS</c> and
    /// lands after a firing round that took no lock finds zero rows instead of re-arming the occurrence
    /// the round has just fired.
    /// </summary>
    internal static readonly string NextFireTimeUnchangedPredicate =
        Invariant($" AND {AdoConstants.ColumnNextFireTime} = @{SqlParameters.ExpectedNextFireTime}");

    /// <summary>
    /// <see cref="NextFireTimeUnchangedPredicate" /> for a row read with no fire time at all, which a
    /// bound <c>NULL</c> could never match.
    /// </summary>
    internal static readonly string NextFireTimeStillNullPredicate =
        Invariant($" AND {AdoConstants.ColumnNextFireTime} IS NULL");

    /// <summary>
    /// A no-op write to a trigger's row, by key: it takes the row's lock, which is how every deletion of a
    /// trigger starts, so that each path that writes a trigger's rows takes the trigger's row before its
    /// type table's (#4399). The writers — a store, a replace, a fire, a misfire — write the row first
    /// anyway.
    /// </summary>
    internal static readonly string SqlLockTriggerRow =
        Invariant($"UPDATE {TablePrefixSubst}{AdoConstants.TableTriggers} SET {AdoConstants.ColumnTriggerState} = {AdoConstants.ColumnTriggerState} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName} AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup}");

    /// <summary>
    /// <see cref="SqlLockTriggerRow" /> for the row a completion read the header of, and no other: the first
    /// statement of the completion's deletion, which matches only while the row holds the discriminator and
    /// the fire time the read found (#4399). Binds the key, the discriminator, then the fire time.
    /// </summary>
    internal static readonly FireTimeHeld SqlLockTriggerAsRead =
        FireTimeHeld.Appended(SqlLockTriggerRow + Invariant($" AND {AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}"));

    /// <summary>
    /// <see cref="SqlDeleteTriggerOfType" /> held to the fire time the completion's read found (#4399).
    /// Binds the key, the discriminator, then the fire time.
    /// </summary>
    internal static readonly FireTimeHeld SqlDeleteTriggerAsRead = FireTimeHeld.Appended(SqlDeleteTriggerOfType);

    /// <summary><see cref="SqlDeleteSimpleTrigger" /> while the trigger's row is the one read (#4399).</summary>
    internal static readonly FireTimeHeld SqlDeleteSimpleTriggerAsRead = TypeRowAsRead(SqlDeleteSimpleTrigger, AdoConstants.TableSimpleTriggers);

    /// <summary><see cref="SqlDeleteCronTrigger" /> while the trigger's row is the one read (#4399).</summary>
    internal static readonly FireTimeHeld SqlDeleteCronTriggerAsRead = TypeRowAsRead(SqlDeleteCronTrigger, AdoConstants.TableCronTriggers);

    /// <summary>
    /// The <c>SIMPROP_TRIGGERS</c> row's deletion while the trigger's row is the one read (#4399).
    /// </summary>
    internal static readonly FireTimeHeld SqlDeleteSimplePropsTriggerAsRead =
        TypeRowAsRead(SimplePropertiesTriggerPersistenceDelegateBase.DeleteSimplePropsTrigger, AdoConstants.TableSimplePropertiesTriggers);

    /// <summary><see cref="SqlDeleteBlobTrigger" /> while the trigger's row is the one read (#4399).</summary>
    internal static readonly FireTimeHeld SqlDeleteBlobTriggerAsRead = TypeRowAsRead(SqlDeleteBlobTrigger, AdoConstants.TableBlobTriggers);

    /// <summary>
    /// A type table's deletion by key, held to its trigger's row as the completion read it: the
    /// discriminator and the fire time, checked on the row the type row belongs to, which the subquery names
    /// by the outer row's columns rather than by parameters, so that a provider that binds by position binds
    /// the key once (as <see cref="SqlDeleteFiredTriggersOfDeletedTrigger" /> does). Binds the key, the
    /// discriminator, then the fire time.
    /// </summary>
    private static FireTimeHeld TypeRowAsRead(string deleteByKey, string typeTable)
    {
        string table = TablePrefixSubst + typeTable;
        string rowAsRead = deleteByKey
                           + Invariant($" AND EXISTS (SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggers} t WHERE t.{AdoConstants.ColumnSchedulerName} = {table}.{AdoConstants.ColumnSchedulerName} AND t.{AdoConstants.ColumnTriggerName} = {table}.{AdoConstants.ColumnTriggerName} AND t.{AdoConstants.ColumnTriggerGroup} = {table}.{AdoConstants.ColumnTriggerGroup}")
                           + Invariant($" AND t.{AdoConstants.ColumnTriggerType} = @{SqlParameters.TriggerType}");
        return new FireTimeHeld(
            rowAsRead + Invariant($" AND t.{AdoConstants.ColumnNextFireTime} IS NULL)"),
            rowAsRead + Invariant($" AND t.{AdoConstants.ColumnNextFireTime} = @{SqlParameters.ExpectedNextFireTime})"));
    }

    /// <summary>
    /// A statement held to the fire time a read found, in its two forms: <see cref="IfStillNull" /> for a row
    /// read with none, and <see cref="IfUnchanged" /> for a row read with one, which binds the fire time last
    /// (<see cref="NextFireTimeStillNullPredicate" />, <see cref="NextFireTimeUnchangedPredicate" />).
    /// </summary>
    /// <param name="IfStillNull">The statement for a row read with no fire time.</param>
    /// <param name="IfUnchanged">The statement for a row read with one.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct FireTimeHeld(string IfStillNull, string IfUnchanged)
    {
        /// <summary>The form for a row read with <paramref name="nextFireTimeUtc" />.</summary>
        public string For(DateTimeOffset? nextFireTimeUtc) => nextFireTimeUtc.HasValue ? IfUnchanged : IfStillNull;

        /// <summary>A statement that ends with its <c>WHERE</c>, held by the predicate appended to it.</summary>
        public static FireTimeHeld Appended(string sql) => new(sql + NextFireTimeStillNullPredicate, sql + NextFireTimeUnchangedPredicate);
    }

    /// <summary>
    /// <see cref="SqlUpdateTriggerMisfire" /> held to the fire time the misfire was decided from
    /// (<see cref="NextFireTimeUnchangedPredicate" />).
    /// </summary>
    internal static readonly string SqlUpdateTriggerMisfireIfUnchanged = SqlUpdateTriggerMisfire + NextFireTimeUnchangedPredicate;

    /// <summary>
    /// <see cref="SqlUpdateTriggerMisfireWithOrigFireTime" /> held to the fire time the misfire was
    /// decided from (<see cref="NextFireTimeUnchangedPredicate" />).
    /// </summary>
    internal static readonly string SqlUpdateTriggerMisfireWithOrigFireTimeIfUnchanged = SqlUpdateTriggerMisfireWithOrigFireTime + NextFireTimeUnchangedPredicate;

    // -----------------------------------------------------------------------------------------
    // EXECUTION_HISTORY and MISFIRE_HISTORY
    //
    // Read and written by AdoExecutionHistoryStore alone, on a connection of its own. Every
    // statement here is scoped by SCHED_NAME, and the two reads order newest first, which is the one
    // ordering a history page is read in. ENTRY_ID breaks a tie so that paging is stable when two
    // rows share an instant - which a batch firing makes ordinary rather than rare.
    // -----------------------------------------------------------------------------------------

    public static readonly string SqlInsertExecutionHistory =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableExecutionHistory} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnEntryId}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnRunTime}, {AdoConstants.ColumnSucceeded}, {AdoConstants.ColumnErrorMessage}, {AdoConstants.ColumnRetryAttempt}, {AdoConstants.ColumnRetryScheduled}, {AdoConstants.ColumnExecutionLog}, {AdoConstants.ColumnResult}, {AdoConstants.ColumnSummary}, {AdoConstants.ColumnMetrics}, {AdoConstants.ColumnManual}, {AdoConstants.ColumnFireInstanceId}, {AdoConstants.ColumnJobInput}, {AdoConstants.ColumnJobInputTooLarge}, {AdoConstants.ColumnDueTime}, {AdoConstants.ColumnStartDelay}, {AdoConstants.ColumnOrigin}, {AdoConstants.ColumnExceptionType}, {AdoConstants.ColumnRequestedBy}, {AdoConstants.ColumnItems}, {AdoConstants.ColumnItemCount}, {AdoConstants.ColumnFailedItemCount}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.EntryId}, @{SqlParameters.InstanceName}, @{SqlParameters.JobName}, @{SqlParameters.JobGroup}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.FiredTime}, @{SqlParameters.RunTime}, @{SqlParameters.Succeeded}, @{SqlParameters.ErrorMessage}, @{SqlParameters.HistoryRetryAttempt}, @{SqlParameters.HistoryRetryScheduled}, @{SqlParameters.ExecutionLog}, @{SqlParameters.HistoryResult}, @{SqlParameters.HistorySummary}, @{SqlParameters.HistoryMetrics}, @{SqlParameters.HistoryManual}, @{SqlParameters.HistoryFireInstanceId}, @{SqlParameters.HistoryJobInput}, @{SqlParameters.HistoryJobInputTooLarge}, @{SqlParameters.HistoryDueTime}, @{SqlParameters.HistoryStartDelay}, @{SqlParameters.HistoryOrigin}, @{SqlParameters.HistoryExceptionType}, @{SqlParameters.HistoryRequestedBy}, @{SqlParameters.HistoryItems}, @{SqlParameters.HistoryItemCount}, @{SqlParameters.HistoryFailedItemCount})");

    public static readonly string SqlInsertMisfireHistory =
        Invariant($"INSERT INTO {TablePrefixSubst}{AdoConstants.TableMisfireHistory} ({AdoConstants.ColumnSchedulerName}, {AdoConstants.ColumnEntryId}, {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnMisfireTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnMisfireReason}) VALUES (@{SqlParameters.SchedulerName}, @{SqlParameters.EntryId}, @{SqlParameters.InstanceName}, @{SqlParameters.TriggerName}, @{SqlParameters.TriggerGroup}, @{SqlParameters.JobName}, @{SqlParameters.JobGroup}, @{SqlParameters.MisfireTime}, @{SqlParameters.ScheduledTime}, @{SqlParameters.MisfireReason})");

    /// <summary>
    /// The history listing: every column but <c>EXECUTION_LOG</c>, <c>JOB_INPUT</c> and <c>ITEMS</c>, which only
    /// <see cref="SqlSelectExecutionHistoryEntry" /> reads, so a page does not carry every row's log, input and items.
    /// </summary>
    public static readonly string SqlSelectExecutionHistory =
        Invariant($"SELECT {ExecutionHistoryColumns} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// One history row by its key, the captured log, the recorded input and the items included: the read a detail
    /// page and Run again make. It keeps
    /// the age bound the listing applies, so a row the listing no longer shows is not found here either.
    /// </summary>
    public static readonly string SqlSelectExecutionHistoryEntry =
        Invariant($"SELECT {ExecutionHistoryColumns}, {AdoConstants.ColumnExecutionLog}, {AdoConstants.ColumnJobInput}, {AdoConstants.ColumnItems} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnEntryId} = @{SqlParameters.EntryId} AND {AdoConstants.ColumnFiredTime} >= @{SqlParameters.HistoryCutoff}");

    /// <summary>
    /// The columns both history reads select. The first twelve are read by position, in this order; the
    /// 4.4 outcome and input columns, the 4.9 due-time, delay, origin and exception-type columns and the
    /// 4.10 requester and item counts after them are found by name, so a statement that leaves them out still
    /// reads.
    /// </summary>
    /// <remarks>
    /// A constant rather than a static field, because the two statements above are initialized before
    /// a field declared here would be.
    /// </remarks>
    private const string ExecutionHistoryColumns =
        $"{AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnFiredTime}, {AdoConstants.ColumnRunTime}, {AdoConstants.ColumnSucceeded}, {AdoConstants.ColumnErrorMessage}, {AdoConstants.ColumnRetryAttempt}, {AdoConstants.ColumnRetryScheduled}, {AdoConstants.ColumnEntryId}, {AdoConstants.ColumnResult}, {AdoConstants.ColumnSummary}, {AdoConstants.ColumnMetrics}, {AdoConstants.ColumnManual}, {AdoConstants.ColumnFireInstanceId}, {AdoConstants.ColumnJobInputTooLarge}, {AdoConstants.ColumnDueTime}, {AdoConstants.ColumnStartDelay}, {AdoConstants.ColumnOrigin}, {AdoConstants.ColumnExceptionType}, {AdoConstants.ColumnRequestedBy}, {AdoConstants.ColumnItemCount}, {AdoConstants.ColumnFailedItemCount}";

    public static readonly string SqlCountExecutionHistory =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// A trigger's history with its backfills, read as the two branches of a <c>UNION ALL</c>: the trigger's own
    /// rows, then its slots' rows. The statement is this head, a branch,
    /// <see cref="SqlExecutionHistoryBetweenBranches" />, the other branch and
    /// <see cref="SqlExecutionHistoryAfterBranches" />, then the listing's order and page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With the two halves ORed in one predicate, no index hands the rows over in fire-time order. A database
    /// either reads every match of both halves and sorts it, or walks every trigger's rows by fire time. SQL
    /// Server then keeps whichever of the two it compiled for the first trigger it was asked about. Here, each
    /// branch seeks <c>IDX_QRTZ_EH_TRIG_TIME</c> in fire-time order and stops at the outer page's last row.
    /// </para>
    /// <para>
    /// Each branch is a derived table, because SQLite and SQL Server order and page a subquery but not one arm
    /// of a union. The union is a derived table as well, which the listing's order and page then apply to as
    /// they apply to the table.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectExecutionHistoryBranches =
        Invariant($"SELECT {ExecutionHistoryColumns} FROM (SELECT {ExecutionHistoryColumns} FROM (");

    /// <summary>Closes the first branch of <see cref="SqlSelectExecutionHistoryBranches" /> and opens the second.</summary>
    public static readonly string SqlExecutionHistoryBetweenBranches =
        Invariant($") EH_OWN UNION ALL SELECT {ExecutionHistoryColumns} FROM (");

    /// <summary>Closes the second branch of <see cref="SqlSelectExecutionHistoryBranches" /> and the union.</summary>
    public static readonly string SqlExecutionHistoryAfterBranches = ") EH_SLOTS) EH_BOTH";

    /// <summary>
    /// The count of a trigger's history with its backfills: the two branches of
    /// <see cref="SqlSelectExecutionHistoryBranches" />, each a range of <c>IDX_QRTZ_EH_TRIG_TIME</c>, counted
    /// together. The statement is this head, a branch,
    /// <see cref="SqlCountExecutionHistoryBetweenBranches" />, the other branch and
    /// <see cref="SqlCountExecutionHistoryAfterBranches" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <c>COUNT</c> of the rows rather than a <c>SUM</c> of two counts. Firebird 4 hands back a <c>SUM</c> of
    /// <c>BIGINT</c>s as an <c>INT128</c>, which the count's reader cannot convert.
    /// </para>
    /// <para>
    /// The misfire count is put together from the same head, separator and tail, with
    /// <see cref="SqlCountMisfireHistoryBranch" /> for each branch.
    /// </para>
    /// </remarks>
    public static readonly string SqlCountExecutionHistoryBranches = "SELECT COUNT(*) FROM (";

    /// <summary>One branch of <see cref="SqlCountExecutionHistoryBranches" />, which its predicates follow.</summary>
    public static readonly string SqlCountExecutionHistoryBranch =
        Invariant($"SELECT 1 AS HISTORY_ROW FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>Between the two branches of <see cref="SqlCountExecutionHistoryBranches" />.</summary>
    public static readonly string SqlCountExecutionHistoryBetweenBranches = " UNION ALL ";

    /// <summary>Closes the union of <see cref="SqlCountExecutionHistoryBranches" />.</summary>
    public static readonly string SqlCountExecutionHistoryAfterBranches = ") EH_BOTH";

    public static readonly string SqlSelectMisfireHistory =
        Invariant($"SELECT {AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnMisfireTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnMisfireReason} FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountMisfireHistory =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// The columns of a misfire read with its backfills: the listing's, in its order, then <c>ENTRY_ID</c>, which
    /// the union is ordered by on a tie and the reader passes over.
    /// </summary>
    /// <remarks>A constant, for the reason <see cref="ExecutionHistoryColumns" /> is one.</remarks>
    private const string MisfireHistoryBranchColumns =
        $"{AdoConstants.ColumnInstanceName}, {AdoConstants.ColumnTriggerName}, {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnJobName}, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnMisfireTime}, {AdoConstants.ColumnScheduledTime}, {AdoConstants.ColumnMisfireReason}, {AdoConstants.ColumnEntryId}";

    /// <summary>One branch of <see cref="SqlSelectMisfireHistoryBranches" />, which its predicates follow.</summary>
    public static readonly string SqlSelectMisfireHistoryBranch =
        Invariant($"SELECT {MisfireHistoryBranchColumns} FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// A trigger's misfires with its backfills, read as <see cref="SqlSelectExecutionHistoryBranches" /> reads its
    /// executions: the trigger's own rows, then its slots' rows, each branch a range of <c>IDX_QRTZ_MH_TRIG_TIME</c>.
    /// The statement is this head, a branch, <see cref="SqlMisfireHistoryBetweenBranches" />, the other branch and
    /// <see cref="SqlMisfireHistoryAfterBranches" />, then the listing's order and page.
    /// </summary>
    public static readonly string SqlSelectMisfireHistoryBranches =
        Invariant($"SELECT {MisfireHistoryBranchColumns} FROM (SELECT {MisfireHistoryBranchColumns} FROM (");

    /// <summary>Closes the first branch of <see cref="SqlSelectMisfireHistoryBranches" /> and opens the second.</summary>
    public static readonly string SqlMisfireHistoryBetweenBranches =
        Invariant($") MH_OWN UNION ALL SELECT {MisfireHistoryBranchColumns} FROM (");

    /// <summary>Closes the second branch of <see cref="SqlSelectMisfireHistoryBranches" /> and the union.</summary>
    public static readonly string SqlMisfireHistoryAfterBranches = ") MH_SLOTS) MH_BOTH";

    /// <summary>
    /// One branch of the count of a trigger's misfires with its backfills, which
    /// <see cref="SqlCountExecutionHistoryBranches" /> and its other fragments put together as they do the executions'.
    /// </summary>
    public static readonly string SqlCountMisfireHistoryBranch =
        Invariant($"SELECT 1 AS HISTORY_ROW FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>The <c>COUNT(*)</c> <c>CountMisfires</c> answers with, rather than a page it discards.</summary>
    /// <remarks>
    /// Misfires only: a firing the overlap policy skipped is kept beside them but is not one, and a row
    /// a 4.2 node wrote has no reason and is one.
    /// </remarks>
    public static readonly string SqlCountMisfiresSince =
        Invariant($"{SqlCountMisfireHistory} AND {AdoConstants.ColumnMisfireTime} >= @{SqlParameters.HistorySince} AND ({AdoConstants.ColumnMisfireReason} IS NULL OR {AdoConstants.ColumnMisfireReason} = {(int) MisfireReason.Missed})");

    public static readonly string SqlHistoryNodePredicate =
        Invariant($" AND {AdoConstants.ColumnInstanceName} = @{SqlParameters.HistoryNode}");

    /// <summary>
    /// The executions that failed and were not retried — the occurrences that gave up.
    /// </summary>
    /// <remarks>
    /// Both halves are compared against parameters rather than literals, because a dialect's
    /// <see langword="false" /> is a <c>bit</c>, a <c>boolean</c>, a <c>NUMBER(1)</c> or a
    /// <c>CHAR(1)</c> depending on who is asked, and <c>GetDbBooleanValue</c> is what knows which.
    /// Two names rather than one bound twice, so a dialect that binds by position still gets one
    /// parameter per placeholder.
    /// </remarks>
    public static readonly string SqlExecutionHistoryFailedFinally =
        Invariant($" AND {AdoConstants.ColumnSucceeded} = @{SqlParameters.Succeeded} AND {AdoConstants.ColumnRetryScheduled} = @{SqlParameters.HistoryRetryScheduled}");

    /// <summary>
    /// Its complement: the successes, and the failures that are going to be tried again.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="SqlExecutionHistoryFailedFinally" path="/remarks" />
    /// </remarks>
    public static readonly string SqlExecutionHistoryNotFailedFinally =
        Invariant($" AND ({AdoConstants.ColumnSucceeded} = @{SqlParameters.Succeeded} OR {AdoConstants.ColumnRetryScheduled} = @{SqlParameters.HistoryRetryScheduled})");

    /// <summary>
    /// The age bound, applied to a read as well as by the sweep — a scheduler that has stopped running
    /// jobs never writes again, and it is that one whose page would otherwise go on showing days-old
    /// executions until the next sweep.
    /// </summary>
    public static readonly string SqlExecutionHistoryNotBefore =
        Invariant($" AND {AdoConstants.ColumnFiredTime} >= @{SqlParameters.HistoryCutoff}");

    /// <inheritdoc cref="SqlExecutionHistoryNotBefore" />
    public static readonly string SqlMisfireHistoryNotBefore =
        Invariant($" AND {AdoConstants.ColumnMisfireTime} >= @{SqlParameters.HistoryCutoff}");

    public static readonly string SqlOrderByExecutionHistory =
        Invariant($" ORDER BY {AdoConstants.ColumnFiredTime} DESC, {AdoConstants.ColumnEntryId} DESC");

    /// <summary>
    /// <see cref="SqlOrderByExecutionHistory" /> for the slots' branch of
    /// <see cref="SqlSelectExecutionHistoryBranches" />: the same order, on <c>FIRED_TIME + 0</c>, which no index
    /// hands over.
    /// </summary>
    /// <remarks>
    /// An order an index gives lets a planner walk <c>IDX_QRTZ_EH_FIRED_TIME</c> until it has a page's rows, which
    /// SQLite does for a branch that stops at a page, with or without <c>ANALYZE</c>. For a slot it walks every
    /// trigger's rows. <see cref="SqlBackfillSlotsNotBefore" /> says why the trigger index answers the slots'
    /// branch instead.
    /// </remarks>
    public static readonly string SqlOrderByBackfillSlots =
        Invariant($" ORDER BY {AdoConstants.ColumnFiredTime} + 0 DESC, {AdoConstants.ColumnEntryId} DESC");

    public static readonly string SqlOrderByMisfireHistory =
        Invariant($" ORDER BY {AdoConstants.ColumnMisfireTime} DESC, {AdoConstants.ColumnEntryId} DESC");

    /// <summary>
    /// <see cref="SqlOrderByMisfireHistory" /> for the slots' branch of <see cref="SqlSelectMisfireHistoryBranches" />,
    /// on <c>MISFIRE_TIME + 0</c>, for the reason <see cref="SqlOrderByBackfillSlots" /> orders on an expression.
    /// </summary>
    public static readonly string SqlOrderByMisfireBackfillSlots =
        Invariant($" ORDER BY {AdoConstants.ColumnMisfireTime} + 0 DESC, {AdoConstants.ColumnEntryId} DESC");

    /// <summary>
    /// <see cref="SqlMisfireHistoryNotBefore" /> for the slots' branch of <see cref="SqlSelectMisfireHistoryBranches" />,
    /// on <c>MISFIRE_TIME + 0</c>: a slot is a trigger of its own name, so <c>IDX_QRTZ_MH_TRIG_TIME</c> holds the
    /// backfill group's rows by name and then time, and the column itself would offer
    /// <c>IDX_QRTZ_MH_MISFIRE_TIME</c>, a walk of every trigger's misfires. <see cref="SqlBackfillSlotsNotBefore" />
    /// says the same of the executions.
    /// </summary>
    public static readonly string SqlMisfireBackfillSlotsNotBefore =
        Invariant($" AND {AdoConstants.ColumnMisfireTime} + 0 >= @{SqlParameters.HistoryCutoff}");

    /// <summary>
    /// The retention sweep's delete. Bounded by whatever instant the caller works out, never by a
    /// dialect-specific row limit: <c>DELETE ... LIMIT</c> is spelled six different ways and two of
    /// them need a subquery, while an instant is a predicate every engine reads off the index.
    /// </summary>
    public static readonly string SqlDeleteExecutionHistoryBefore =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnFiredTime} < @{SqlParameters.HistoryCutoff}");

    /// <inheritdoc cref="SqlDeleteExecutionHistoryBefore" />
    public static readonly string SqlDeleteMisfireHistoryBefore =
        Invariant($"DELETE FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnMisfireTime} < @{SqlParameters.HistoryCutoff}");

    /// <summary>
    /// The instant the count bound falls on: the timestamp of the row one past the last one kept,
    /// found by paging rather than by counting. Ordered newest first, so the rows skipped are the
    /// rows that stay.
    /// </summary>
    public static readonly string SqlSelectExecutionHistoryCountBoundary =
        Invariant($"SELECT {AdoConstants.ColumnFiredTime} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} ORDER BY {AdoConstants.ColumnFiredTime} DESC");

    /// <inheritdoc cref="SqlSelectExecutionHistoryCountBoundary" />
    public static readonly string SqlSelectMisfireHistoryCountBoundary =
        Invariant($"SELECT {AdoConstants.ColumnMisfireTime} FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} ORDER BY {AdoConstants.ColumnMisfireTime} DESC");

    /// <summary>
    /// The instant one batch of expired rows ends at: oldest first, skipping the batch size. Absent
    /// when fewer than a batch have expired, which is what tells the sweep it has finished.
    /// </summary>
    public static readonly string SqlSelectExecutionHistoryBatchBoundary =
        Invariant($"SELECT {AdoConstants.ColumnFiredTime} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnFiredTime} < @{SqlParameters.HistoryCutoff} ORDER BY {AdoConstants.ColumnFiredTime}");

    /// <inheritdoc cref="SqlSelectExecutionHistoryBatchBoundary" />
    public static readonly string SqlSelectMisfireHistoryBatchBoundary =
        Invariant($"SELECT {AdoConstants.ColumnMisfireTime} FROM {TablePrefixSubst}{AdoConstants.TableMisfireHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnMisfireTime} < @{SqlParameters.HistoryCutoff} ORDER BY {AdoConstants.ColumnMisfireTime}");

    // -----------------------------------------------------------------------------------------
    // The 4.4 filters, retention tiers and per-job cap
    //
    // A result is matched on the row's effective result: RESULT, or on a row a 4.3 node wrote, which
    // has none, what SUCCEEDED implies. RESULT is compared with a literal, which every dialect takes;
    // SUCCEEDED with a parameter, because a boolean is spelled differently everywhere and Firebird
    // refuses a parameter compared with a literal. Each fragment names its own parameter, so a dialect
    // that binds by position gets one per placeholder however they are combined.
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// One job's rows, matched exactly: on the execution feed, the read <c>IDX_QRTZ_EH_JOB_TIME</c> answers.
    /// The misfire feed names its job with the same two columns.
    /// </summary>
    public static readonly string SqlHistoryJobPredicate =
        Invariant($" AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName}");

    /// <summary>
    /// One trigger's rows, matched exactly: on the execution feed, the read <c>IDX_QRTZ_EH_TRIG_TIME</c>
    /// answers. The misfire feed names its trigger with the same two columns.
    /// </summary>
    public static readonly string SqlHistoryTriggerPredicate =
        Invariant($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.TriggerGroup} AND {AdoConstants.ColumnTriggerName} = @{SqlParameters.TriggerName}");

    /// <summary>
    /// The rows of the slots a backfill of one trigger scheduled, without the trigger's own: group <c>backfill:</c>
    /// and its group, name its name, <c>@</c> and a slot that holds no <c>@</c>. <c>Backfilling.IsSlotOf</c> is the
    /// same match.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A read with the trigger's backfills reads this and <see cref="SqlHistoryTriggerPredicate" /> as two branches,
    /// those of <see cref="SqlSelectExecutionHistoryBranches" />, <see cref="SqlSelectMisfireHistoryBranches" /> and
    /// <see cref="SqlExecutionStatisticsBetweenBranches" />, never the two ORed in one predicate. With them ORed, no
    /// index hands a database the rows in time order, so it reads and sorts them all, or walks every trigger's.
    /// </para>
    /// <para>
    /// It starts with an equality on the group, so it can seek the trigger index. The patterns are bound with the
    /// name's wildcards escaped, and each is a parameter of its own, for a dialect that binds by position. The
    /// database's collation decides case, as it does for the exact match; SQLite's <c>LIKE</c> ignores ASCII case.
    /// </para>
    /// </remarks>
    public static readonly string SqlHistoryBackfillSlotsPredicate =
        Invariant($" AND {AdoConstants.ColumnTriggerGroup} = @{SqlParameters.HistoryBackfillGroup}")
        + Invariant($" AND {AdoConstants.ColumnTriggerName} LIKE @{SqlParameters.HistoryBackfillSlot}{SqlLikeEscapeClause}")
        + Invariant($" AND {AdoConstants.ColumnTriggerName} NOT LIKE @{SqlParameters.HistoryBackfillNestedSlot}{SqlLikeEscapeClause}");

    /// <summary>One firing's executions, matched exactly: the read <c>IDX_QRTZ_EH_FIRE_INST</c> answers.</summary>
    public static readonly string SqlExecutionHistoryFireInstancePredicate =
        Invariant($" AND {AdoConstants.ColumnFireInstanceId} = @{SqlParameters.HistoryFireInstanceId}");

    /// <summary>The executions that ran for one reason: a row a 4.8 node wrote carries none, and matches none.</summary>
    public static readonly string SqlExecutionHistoryOriginPredicate =
        Invariant($" AND {AdoConstants.ColumnOrigin} = @{SqlParameters.HistoryOrigin}");

    /// <summary>The executions that failed with one exception type, matched exactly: a row a 4.8 node wrote carries none, and matches none.</summary>
    public static readonly string SqlExecutionHistoryExceptionTypePredicate =
        Invariant($" AND {AdoConstants.ColumnExceptionType} = @{SqlParameters.HistoryExceptionType}");

    /// <summary>The executions with at least one failed item, whatever their result: a row a 4.9 node wrote carries no count, and is not one.</summary>
    public static readonly string SqlExecutionHistoryWithFailedItemsPredicate =
        Invariant($" AND {AdoConstants.ColumnFailedItemCount} > 0");

    /// <summary>Its complement: the executions with no failed item, those with no items and those a 4.9 node wrote included.</summary>
    public static readonly string SqlExecutionHistoryWithoutFailedItemsPredicate =
        Invariant($" AND ({AdoConstants.ColumnFailedItemCount} IS NULL OR {AdoConstants.ColumnFailedItemCount} = 0)");

    /// <summary>The rows that fired at or after an instant.</summary>
    public static readonly string SqlExecutionHistoryFiredFrom =
        Invariant($" AND {AdoConstants.ColumnFiredTime} >= @{SqlParameters.HistoryFiredFrom}");

    /// <summary>The rows that fired before an instant.</summary>
    public static readonly string SqlExecutionHistoryFiredBefore =
        Invariant($" AND {AdoConstants.ColumnFiredTime} < @{SqlParameters.HistoryFiredBefore}");

    /// <summary>
    /// <see cref="SqlExecutionHistoryNotBefore" /> for the slots' branch of
    /// <see cref="SqlSelectExecutionHistoryBranches" />, on <c>FIRED_TIME + 0</c>, which no index answers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A slot is a trigger of its own name, so <c>IDX_QRTZ_EH_TRIG_TIME</c> holds a backfill group's rows by
    /// name and then fire time, never by fire time alone. The branch reads that range of the group in any case.
    /// Comparing the column itself would offer <c>IDX_QRTZ_EH_FIRED_TIME</c> instead, which walks every
    /// trigger's rows by fire time.
    /// </para>
    /// <para>
    /// SQLite without <c>ANALYZE</c> takes that walk: an equality and a range of one index look cheaper to it
    /// than an equality on two columns of another. With 1.2 million rows, it counted a trigger's 130 rows and
    /// its slots' in 300 ms that way, and in 1 ms through the trigger index. Applying the bound to the rows the
    /// trigger index found costs nothing, because that index cannot seek on fire time behind a name pattern.
    /// </para>
    /// </remarks>
    public static readonly string SqlBackfillSlotsNotBefore =
        Invariant($" AND {AdoConstants.ColumnFiredTime} + 0 >= @{SqlParameters.HistoryCutoff}");

    /// <summary><see cref="SqlExecutionHistoryFiredFrom" /> for the slots' branch, as <see cref="SqlBackfillSlotsNotBefore" />.</summary>
    public static readonly string SqlBackfillSlotsFiredFrom =
        Invariant($" AND {AdoConstants.ColumnFiredTime} + 0 >= @{SqlParameters.HistoryFiredFrom}");

    /// <summary><see cref="SqlExecutionHistoryFiredBefore" /> for the slots' branch, as <see cref="SqlBackfillSlotsNotBefore" />.</summary>
    public static readonly string SqlBackfillSlotsFiredBefore =
        Invariant($" AND {AdoConstants.ColumnFiredTime} + 0 < @{SqlParameters.HistoryFiredBefore}");

    /// <summary>The rows whose effective result is <see cref="JobRunResult.Succeeded" />.</summary>
    public static readonly string SqlExecutionHistoryResultSucceeded =
        Invariant($"({AdoConstants.ColumnResult} = {(int) JobRunResult.Succeeded} OR ({AdoConstants.ColumnResult} IS NULL AND {AdoConstants.ColumnSucceeded} = @{SqlParameters.HistoryLegacySucceeded}))");

    /// <summary>The rows whose effective result is <see cref="JobRunResult.Failed" />.</summary>
    public static readonly string SqlExecutionHistoryResultFailed =
        Invariant($"({AdoConstants.ColumnResult} = {(int) JobRunResult.Failed} OR ({AdoConstants.ColumnResult} IS NULL AND {AdoConstants.ColumnSucceeded} = @{SqlParameters.HistoryLegacyFailed}))");

    /// <summary>
    /// The rows whose result is <see cref="JobRunResult.Cancelled" />. A row without a result is never one.
    /// </summary>
    public static readonly string SqlExecutionHistoryResultCancelled =
        Invariant($"{AdoConstants.ColumnResult} = {(int) JobRunResult.Cancelled}");

    /// <summary>
    /// The rows whose result is <see cref="JobRunResult.Skipped" />. A row without a result is never one.
    /// </summary>
    public static readonly string SqlExecutionHistoryResultSkipped =
        Invariant($"{AdoConstants.ColumnResult} = {(int) JobRunResult.Skipped}");

    /// <summary>
    /// The rows whose effective result is anything but <see cref="JobRunResult.Failed" />: what the per-job
    /// cap counts and trims.
    /// </summary>
    /// <remarks>
    /// Spelled positively rather than as <c>NOT (…failed…)</c>: a row without a result makes
    /// <c>RESULT = 1</c> unknown, and <c>NOT</c> of unknown would leave a 4.3 node's successes out.
    /// </remarks>
    public static readonly string SqlExecutionHistoryNotFailed =
        Invariant($" AND ({AdoConstants.ColumnResult} <> {(int) JobRunResult.Failed} OR ({AdoConstants.ColumnResult} IS NULL AND {AdoConstants.ColumnSucceeded} = @{SqlParameters.HistoryNotFailedSucceeded}))");

    /// <summary>
    /// The misfires whose reason is <see cref="MisfireReason.Missed" />, a row a 4.2 node wrote included:
    /// it has no <c>REASON</c>, and every misfire it recorded was one.
    /// </summary>
    /// <remarks>
    /// Compared with a parameter rather than a literal, as every reason is, so each reason a query names is
    /// one placeholder bound once.
    /// </remarks>
    public static readonly string SqlMisfireHistoryReasonMissed =
        Invariant($"({AdoConstants.ColumnMisfireReason} = @{SqlParameters.HistoryReasonMissed} OR {AdoConstants.ColumnMisfireReason} IS NULL)");

    /// <summary>The misfires whose reason is <see cref="MisfireReason.Overlap" />.</summary>
    public static readonly string SqlMisfireHistoryReasonOverlap =
        Invariant($"{AdoConstants.ColumnMisfireReason} = @{SqlParameters.HistoryReasonOverlap}");

    /// <summary>The misfires whose reason is <see cref="MisfireReason.Vetoed" />.</summary>
    public static readonly string SqlMisfireHistoryReasonVetoed =
        Invariant($"{AdoConstants.ColumnMisfireReason} = @{SqlParameters.HistoryReasonVetoed}");

    /// <summary>
    /// A predicate no row satisfies: a <c>Results</c> or <c>Reasons</c> filter that names nothing this
    /// version knows, an empty set included. Two literals, which every dialect compares.
    /// </summary>
    public static readonly string SqlMatchesNothing = " AND 1 = 0";

    /// <summary>
    /// The fire times of a feed's rows below the cutoff; the caller appends a slice's predicates and
    /// <see cref="SqlOrderByFiredTime" />, and pages to the batch boundary.
    /// </summary>
    public static readonly string SqlSelectExecutionHistoryFiredTimeBefore =
        Invariant($"SELECT {AdoConstants.ColumnFiredTime} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnFiredTime} < @{SqlParameters.HistoryCutoff}");

    /// <summary>
    /// The fire times of a scheduler's rows; the caller appends one job's predicates and
    /// <see cref="SqlOrderByFiredTimeDescending" />, and skips the rows the per-job cap keeps.
    /// </summary>
    public static readonly string SqlSelectExecutionHistoryFiredTime =
        Invariant($"SELECT {AdoConstants.ColumnFiredTime} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlOrderByFiredTime =
        Invariant($" ORDER BY {AdoConstants.ColumnFiredTime}");

    public static readonly string SqlOrderByFiredTimeDescending =
        Invariant($" ORDER BY {AdoConstants.ColumnFiredTime} DESC");

    /// <summary>
    /// The jobs holding more rows that did not fail than the per-job cap keeps, ordered so that it can be
    /// paged.
    /// </summary>
    /// <remarks>
    /// A <c>GROUP BY</c> rather than a window function, which six dialects spell differently or not at
    /// all; the caller then finds each job's boundary on <c>IDX_QRTZ_EH_JOB_TIME</c>.
    /// </remarks>
    public static readonly string SqlSelectJobsOverHistoryCap =
        Invariant($"SELECT {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}{SqlExecutionHistoryNotFailed} GROUP BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName} HAVING COUNT(*) > @{SqlParameters.HistoryJobCap} ORDER BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}");

    // -----------------------------------------------------------------------------------------
    // JOB_STATUS and TRIGGER_STATUS
    //
    // One row per job, and one per trigger, written by AdoExecutionHistoryStore in the transaction that
    // records the execution, on the history's own connection. The two tables have the same value
    // columns and differ in their key, so every statement is built once for each from RunStatusTable.
    // The updates are RunStatusStatement's, generated per kind of execution; the insert is the first
    // run's fold, bound whole.
    // -----------------------------------------------------------------------------------------

    public static readonly RunStatusStatement SqlUpdateJobStatusSucceeded = RunStatusStatement.Update(RunStatusTable.Job, JobStatusUpdate.Succeeded);

    public static readonly RunStatusStatement SqlUpdateJobStatusFailedFinally = RunStatusStatement.Update(RunStatusTable.Job, JobStatusUpdate.FailedFinally);

    public static readonly RunStatusStatement SqlUpdateJobStatusFailedRetried = RunStatusStatement.Update(RunStatusTable.Job, JobStatusUpdate.FailedRetried);

    public static readonly RunStatusStatement SqlUpdateJobStatusOther = RunStatusStatement.Update(RunStatusTable.Job, JobStatusUpdate.Other);

    public static readonly RunStatusStatement SqlUpdateTriggerStatusSucceeded = RunStatusStatement.Update(RunStatusTable.Trigger, JobStatusUpdate.Succeeded);

    public static readonly RunStatusStatement SqlUpdateTriggerStatusFailedFinally = RunStatusStatement.Update(RunStatusTable.Trigger, JobStatusUpdate.FailedFinally);

    public static readonly RunStatusStatement SqlUpdateTriggerStatusFailedRetried = RunStatusStatement.Update(RunStatusTable.Trigger, JobStatusUpdate.FailedRetried);

    public static readonly RunStatusStatement SqlUpdateTriggerStatusOther = RunStatusStatement.Update(RunStatusTable.Trigger, JobStatusUpdate.Other);

    public static readonly string SqlInsertJobStatus = RunStatusInsert(RunStatusTable.Job);

    public static readonly string SqlInsertTriggerStatus = RunStatusInsert(RunStatusTable.Trigger);

    /// <summary>
    /// A job's whole status, as a write-behind flush folded it, written only if <c>RUN_COUNT</c> is still
    /// what the flush read.
    /// </summary>
    /// <remarks>
    /// <c>RUN_COUNT</c> is the row's version: every write of every node adds to it, so a row another writer
    /// changed since the read matches nothing, and the flush reads and folds again. The values come before
    /// the key, in the order the statement names them, for the providers that bind by position.
    /// </remarks>
    public static readonly string SqlUpdateJobStatusIfUnchanged = RunStatusUpdateIfUnchanged(RunStatusTable.Job);

    /// <summary>A trigger's whole status, guarded as <see cref="SqlUpdateJobStatusIfUnchanged" /> is.</summary>
    public static readonly string SqlUpdateTriggerStatusIfUnchanged = RunStatusUpdateIfUnchanged(RunStatusTable.Trigger);

    /// <summary>A scheduler's job statuses; the caller appends the query's predicates and the ordering.</summary>
    public static readonly string SqlSelectJobStatuses = RunStatusSelect(RunStatusTable.Job);

    /// <summary>A scheduler's trigger statuses; the caller appends the query's predicates and the ordering.</summary>
    public static readonly string SqlSelectTriggerStatuses = RunStatusSelect(RunStatusTable.Trigger);

    public static readonly string SqlCountJobStatuses =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableJobStatus} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    public static readonly string SqlCountTriggerStatuses =
        Invariant($"SELECT COUNT(*) FROM {TablePrefixSubst}{AdoConstants.TableTriggerStatus} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>One job's status, by the table's key.</summary>
    public static readonly string SqlSelectJobStatus =
        Invariant($"{SqlSelectJobStatuses} AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.JobGroup} AND {AdoConstants.ColumnJobName} = @{SqlParameters.JobName}");

    /// <summary>
    /// The statuses whose last occurrence failed for good: <c>Failing = true</c> on either status query.
    /// </summary>
    public static readonly string SqlRunStatusFailing =
        Invariant($" AND {AdoConstants.ColumnConsecutiveFailures} > 0");

    /// <summary>Their complement: <c>Failing = false</c>.</summary>
    public static readonly string SqlRunStatusNotFailing =
        Invariant($" AND {AdoConstants.ColumnConsecutiveFailures} = 0");

    /// <summary>Group, then name, as every paged query is ordered.</summary>
    public static readonly string SqlOrderByJobStatus =
        Invariant($" ORDER BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}");

    /// <summary>Group, then name, as every paged query is ordered.</summary>
    public static readonly string SqlOrderByTriggerStatus =
        Invariant($" ORDER BY {AdoConstants.ColumnTriggerGroup}, {AdoConstants.ColumnTriggerName}");

    /// <summary>
    /// The statuses of jobs that no longer exist and have not run within the longest retention window.
    /// </summary>
    /// <remarks>
    /// A correlated <c>NOT EXISTS</c> on <c>QRTZ_JOB_DETAILS</c>'s key. The outer table is named rather than
    /// aliased: a <c>DELETE</c> target takes an alias in some dialects only.
    /// </remarks>
    public static readonly string SqlDeleteOrphanedJobStatuses = RunStatusDeleteOrphaned(RunStatusTable.Job);

    /// <summary>
    /// The statuses of triggers that no longer exist and have not run within the longest retention window: a
    /// correlated <c>NOT EXISTS</c> on <c>QRTZ_TRIGGERS</c>' key, as <see cref="SqlDeleteOrphanedJobStatuses" />.
    /// </summary>
    public static readonly string SqlDeleteOrphanedTriggerStatuses = RunStatusDeleteOrphaned(RunStatusTable.Trigger);

    /// <summary>
    /// Whether <c>QRTZ_TRIGGER_STATUS</c> resolves, asked after a status read failed: <c>WHERE 1 = 0</c>, as the
    /// startup probes ask it.
    /// </summary>
    public static readonly string SqlProbeTriggerStatus =
        Invariant($"SELECT 1 FROM {TablePrefixSubst}{AdoConstants.TableTriggerStatus} WHERE 1 = 0");

    /// <summary>
    /// The columns every status read selects, the key's group and name first, in the order
    /// <c>ReadRunTally</c> reads them.
    /// </summary>
    private static string RunStatusColumns(RunStatusTable table) =>
        Invariant($"{table.GroupColumn}, {table.NameColumn}, {AdoConstants.ColumnFirstFiredTime}, {AdoConstants.ColumnLastFiredTime}, {AdoConstants.ColumnLastResult}, {AdoConstants.ColumnLastRunTime}, {AdoConstants.ColumnLastInstanceName}, {AdoConstants.ColumnLastEntryId}, {AdoConstants.ColumnLastSummary}, {AdoConstants.ColumnLastSuccessTime}, {AdoConstants.ColumnLastFailureTime}, {AdoConstants.ColumnLastFailureMessage}, {AdoConstants.ColumnConsecutiveFailures}, {AdoConstants.ColumnRunCount}, {AdoConstants.ColumnFailureCount}");

    private static string RunStatusInsert(RunStatusTable table) =>
        Invariant($"INSERT INTO {TablePrefixSubst}{table.Table} ({AdoConstants.ColumnSchedulerName}, {table.GroupColumn}, {table.NameColumn}, {AdoConstants.ColumnFirstFiredTime}, {AdoConstants.ColumnLastFiredTime}, {AdoConstants.ColumnLastResult}, {AdoConstants.ColumnLastRunTime}, {AdoConstants.ColumnLastInstanceName}, {AdoConstants.ColumnLastEntryId}, {AdoConstants.ColumnLastSummary}, {AdoConstants.ColumnLastSuccessTime}, {AdoConstants.ColumnLastFailureTime}, {AdoConstants.ColumnLastFailureMessage}, {AdoConstants.ColumnConsecutiveFailures}, {AdoConstants.ColumnRunCount}, {AdoConstants.ColumnFailureCount}) VALUES (@{SqlParameters.SchedulerName}, @{table.GroupParameter}, @{table.NameParameter}, @{SqlParameters.StatusFirstFiredTime}, @{SqlParameters.StatusLastFiredTime}, @{SqlParameters.StatusLastResult}, @{SqlParameters.StatusLastRunTime}, @{SqlParameters.StatusLastInstanceName}, @{SqlParameters.StatusLastEntryId}, @{SqlParameters.StatusLastSummary}, @{SqlParameters.StatusLastSuccessTime}, @{SqlParameters.StatusLastFailureTime}, @{SqlParameters.StatusLastFailureMessage}, @{SqlParameters.StatusConsecutiveFailures}, @{SqlParameters.StatusRunCount}, @{SqlParameters.StatusFailureCount})");

    private static string RunStatusUpdateIfUnchanged(RunStatusTable table) =>
        Invariant($"UPDATE {TablePrefixSubst}{table.Table} SET {AdoConstants.ColumnFirstFiredTime} = @{SqlParameters.StatusFirstFiredTime}, {AdoConstants.ColumnLastFiredTime} = @{SqlParameters.StatusLastFiredTime}, {AdoConstants.ColumnLastResult} = @{SqlParameters.StatusLastResult}, {AdoConstants.ColumnLastRunTime} = @{SqlParameters.StatusLastRunTime}, {AdoConstants.ColumnLastInstanceName} = @{SqlParameters.StatusLastInstanceName}, {AdoConstants.ColumnLastEntryId} = @{SqlParameters.StatusLastEntryId}, {AdoConstants.ColumnLastSummary} = @{SqlParameters.StatusLastSummary}, {AdoConstants.ColumnLastSuccessTime} = @{SqlParameters.StatusLastSuccessTime}, {AdoConstants.ColumnLastFailureTime} = @{SqlParameters.StatusLastFailureTime}, {AdoConstants.ColumnLastFailureMessage} = @{SqlParameters.StatusLastFailureMessage}, {AdoConstants.ColumnConsecutiveFailures} = @{SqlParameters.StatusConsecutiveFailures}, {AdoConstants.ColumnRunCount} = @{SqlParameters.StatusRunCount}, {AdoConstants.ColumnFailureCount} = @{SqlParameters.StatusFailureCount} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {table.GroupColumn} = @{table.GroupParameter} AND {table.NameColumn} = @{table.NameParameter} AND {AdoConstants.ColumnRunCount} = @{SqlParameters.StatusReadRunCount}");

    private static string RunStatusSelect(RunStatusTable table) =>
        Invariant($"SELECT {RunStatusColumns(table)} FROM {TablePrefixSubst}{table.Table} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    private static string RunStatusDeleteOrphaned(RunStatusTable table) =>
        Invariant($"DELETE FROM {TablePrefixSubst}{table.Table} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName} AND {AdoConstants.ColumnLastFiredTime} < @{SqlParameters.HistoryCutoff} AND NOT EXISTS (SELECT 1 FROM {TablePrefixSubst}{table.OwnerTable} {table.OwnerAlias} WHERE {table.OwnerAlias}.{AdoConstants.ColumnSchedulerName} = {TablePrefixSubst}{table.Table}.{AdoConstants.ColumnSchedulerName} AND {table.OwnerAlias}.{table.GroupColumn} = {TablePrefixSubst}{table.Table}.{table.GroupColumn} AND {table.OwnerAlias}.{table.NameColumn} = {TablePrefixSubst}{table.Table}.{table.NameColumn})");

    // -----------------------------------------------------------------------------------------
    // Run statistics
    //
    // One statement counts a window's runs per bucket of fire time. The rows are read in a derived
    // table or a common table expression first, each with its bucket and its effective result, so the
    // statement groups by a column: grouping by an expression that holds a parameter is refused by Oracle
    // and Firebird, which cannot prove the SELECT list's occurrence is the GROUP BY's. A statement is
    // built as a head, the dialect's bucket expression, SqlSelectExecutionStatisticsRows, the listing's
    // predicates, and a tail. A trigger with its backfills has two such reads of rows, the trigger's own and
    // its slots', joined by SqlExecutionStatisticsBetweenBranches.
    // -----------------------------------------------------------------------------------------

    private const string StatisticsBucket = "STAT_BUCKET";
    private const string StatisticsResult = "STAT_RESULT";
    private const string StatisticsRank = "STAT_RANK";
    private const string StatisticsRuns = "STAT_RUNS";
    private const string StatisticsRows = "STAT_ROWS";
    private const string StatisticsFailed = "STAT_FAILED";
    private const string StatisticsTotal = "STAT_TOTAL";

    /// <summary>
    /// The bucket a row falls in as integer division of its tick count by the bucket size's, which
    /// PostgreSQL, SQL Server, SQLite and Firebird do for two integers.
    /// </summary>
    public static readonly string SqlStatisticsBucketByDivision =
        Invariant($"{AdoConstants.ColumnFiredTime} / @{SqlParameters.HistoryBucketSize}");

    /// <summary>
    /// Firebird's: integer division as above, with the bucket size cast, because Firebird cannot type a bare
    /// parameter in a division inside a common table expression.
    /// </summary>
    public static readonly string SqlStatisticsBucketByTypedDivision =
        Invariant($"{AdoConstants.ColumnFiredTime} / CAST(@{SqlParameters.HistoryBucketSize} AS BIGINT)");

    /// <summary>MySQL's: its <c>/</c> divides exactly, and <c>DIV</c> is the integer one.</summary>
    public static readonly string SqlStatisticsBucketByIntegerDivide =
        Invariant($"{AdoConstants.ColumnFiredTime} DIV @{SqlParameters.HistoryBucketSize}");

    /// <summary>Oracle's: a <c>NUMBER</c> divides exactly, so the quotient is floored.</summary>
    public static readonly string SqlStatisticsBucketByFloor =
        Invariant($"FLOOR({AdoConstants.ColumnFiredTime} / @{SqlParameters.HistoryBucketSize})");

    /// <summary>
    /// What every statistics statement reads of a run after the column it groups by: the duration, and the
    /// effective result as <see cref="SqlSelectExecutionStatisticsRows" /> says it.
    /// </summary>
    private static readonly string StatisticsRunColumns =
        Invariant($"{AdoConstants.ColumnRunTime}, CASE WHEN {AdoConstants.ColumnResult} IN ({(int) JobRunResult.Succeeded}, {(int) JobRunResult.Failed}, {(int) JobRunResult.Cancelled}, {(int) JobRunResult.Skipped}) THEN {AdoConstants.ColumnResult} WHEN {AdoConstants.ColumnSucceeded} = @{SqlParameters.HistoryStatisticsSucceeded} THEN {(int) JobRunResult.Succeeded} ELSE {(int) JobRunResult.Failed} END AS {StatisticsResult} FROM {TablePrefixSubst}{AdoConstants.TableExecutionHistory} WHERE {AdoConstants.ColumnSchedulerName} = @{SqlParameters.SchedulerName}");

    /// <summary>
    /// The rest of the derived table after the bucket expression: the duration, and the effective result —
    /// <c>RESULT</c>, or on a row a 4.3 node wrote, or one with a value this version does not know, what
    /// <c>SUCCEEDED</c> implies. The caller appends the listing's predicates.
    /// </summary>
    public static readonly string SqlSelectExecutionStatisticsRows =
        Invariant($" AS {StatisticsBucket}, {StatisticsRunColumns}");

    /// <summary>
    /// Between the two reads of rows of a trigger with its backfills, its own and its slots', each the dialect's
    /// bucket expression, <see cref="SqlSelectExecutionStatisticsRows" /> and its predicates. The head's derived
    /// table or common table expression then holds their union, which the tail reads as it reads one.
    /// </summary>
    /// <remarks>
    /// <see cref="SqlSelectExecutionHistoryBranches" /> says why the two halves are read apart rather than ORed:
    /// SQLite walked every trigger's rows by fire time, 590 ms over 1.2 million rows for a trigger that ran 130
    /// times. Unlike the listing's, these branches are neither ordered nor paged, so neither needs a derived table
    /// of its own.
    /// </remarks>
    public static readonly string SqlExecutionStatisticsBetweenBranches = " UNION ALL SELECT ";

    /// <summary>The runs of one job group, matched exactly: a prefix of <c>IDX_QRTZ_EH_JOB_TIME</c>.</summary>
    public static readonly string SqlHistoryJobGroupPredicate =
        Invariant($" AND {AdoConstants.ColumnJobGroup} = @{SqlParameters.HistoryJobGroup}");

    /// <summary>
    /// The head of the statement for a dialect with <c>PERCENTILE_CONT</c> as an ordered-set aggregate,
    /// PostgreSQL's and Oracle's: one row per bucket, the percentiles exact and rounded to a tick.
    /// </summary>
    public static readonly string SqlSelectExecutionStatisticsAggregate =
        Invariant($"SELECT {StatisticsBucket}, {ResultCount(JobRunResult.Succeeded)}, {ResultCount(JobRunResult.Failed)}, {ResultCount(JobRunResult.Cancelled)}, {ResultCount(JobRunResult.Skipped)}, MAX({AdoConstants.ColumnRunTime}), ROUND(PERCENTILE_CONT({ExecutionStatisticsBuilder.Median / 100m}) WITHIN GROUP (ORDER BY {AdoConstants.ColumnRunTime})), ROUND(PERCENTILE_CONT({ExecutionStatisticsBuilder.NinetyFifth / 100m}) WITHIN GROUP (ORDER BY {AdoConstants.ColumnRunTime})) FROM (SELECT ");

    /// <inheritdoc cref="SqlSelectExecutionStatisticsAggregate" />
    public static readonly string SqlSelectExecutionStatisticsAggregateTail =
        Invariant($") h GROUP BY {StatisticsBucket} ORDER BY {StatisticsBucket}");

    /// <summary>
    /// The head of the statement for every other dialect: the runs each side of each percentile's rank,
    /// and the longest, each row carrying its bucket's counts — at most five rows a bucket.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rows are a common table expression read twice: ranked with <c>ROW_NUMBER</c>, the one window
    /// function used, and counted with a <c>GROUP BY</c>, joined on the bucket. Counting in the window as
    /// well — <c>COUNT(*) OVER</c> and a <c>SUM … OVER</c> per result — cost MySQL a buffered pass of every
    /// row per function: 25 seconds over a million rows, where this takes 2.5.
    /// </para>
    /// <para>
    /// Which ranks to keep is decided with integers alone — a rank within one of <c>(n - 1) * p</c>, with
    /// <c>p</c> in hundredths — because the dialects divide integers differently.
    /// </para>
    /// </remarks>
    public static readonly string SqlSelectExecutionStatisticsRanked =
        Invariant($"WITH {StatisticsRows} AS (SELECT ");

    /// <inheritdoc cref="SqlSelectExecutionStatisticsRanked" />
    public static readonly string SqlSelectExecutionStatisticsRankedTail =
        Invariant($") SELECT r.{StatisticsBucket}, r.{AdoConstants.ColumnRunTime}, r.{StatisticsRank}, c.{StatisticsRuns}, c.STAT_SUCCEEDED, c.STAT_FAILED, c.STAT_CANCELLED, c.STAT_SKIPPED FROM (SELECT {StatisticsBucket}, {AdoConstants.ColumnRunTime}, ROW_NUMBER() OVER (PARTITION BY {StatisticsBucket} ORDER BY {AdoConstants.ColumnRunTime}) AS {StatisticsRank} FROM {StatisticsRows}) r JOIN (SELECT {StatisticsBucket}, COUNT(*) AS {StatisticsRuns}, {ResultCount(JobRunResult.Succeeded)} AS STAT_SUCCEEDED, {ResultCount(JobRunResult.Failed)} AS STAT_FAILED, {ResultCount(JobRunResult.Cancelled)} AS STAT_CANCELLED, {ResultCount(JobRunResult.Skipped)} AS STAT_SKIPPED FROM {StatisticsRows} GROUP BY {StatisticsBucket}) c ON c.{StatisticsBucket} = r.{StatisticsBucket} WHERE r.{StatisticsRank} = c.{StatisticsRuns} OR {NearRank(ExecutionStatisticsBuilder.Median)} OR {NearRank(ExecutionStatisticsBuilder.NinetyFifth)} ORDER BY r.{StatisticsBucket}, r.{StatisticsRank}");

    /// <summary>
    /// The rows of the ranking of jobs: each run's job, and what <see cref="SqlSelectExecutionStatisticsRows" />
    /// reads of it. The caller appends the same predicates.
    /// </summary>
    public static readonly string SqlSelectJobStatisticsRows =
        Invariant($"{AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}, {StatisticsRunColumns}");

    /// <summary>
    /// The head of the ranking of jobs: one row per job. It asks for the total and no average, which the reader
    /// divides out: the dialects round <c>AVG</c> of a <c>BIGINT</c> differently.
    /// </summary>
    public static readonly string SqlSelectJobStatistics =
        Invariant($"SELECT {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}, COUNT(*) AS {StatisticsRuns}, {ResultCount(JobRunResult.Failed)} AS {StatisticsFailed}, SUM({AdoConstants.ColumnRunTime}) AS {StatisticsTotal}, MAX({AdoConstants.ColumnRunTime}) AS STAT_LONGEST FROM (SELECT ");

    /// <summary>
    /// The tail of the ranking by failures, which the dialect's paging clause follows. A job without a failure is
    /// left out.
    /// </summary>
    public static readonly string SqlSelectJobStatisticsByFailuresTail =
        Invariant($") h GROUP BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName} HAVING {ResultCount(JobRunResult.Failed)} > 0 ORDER BY {StatisticsFailed} DESC, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}");

    /// <summary>The tail of the ranking by total run time, which the dialect's paging clause follows.</summary>
    public static readonly string SqlSelectJobStatisticsByDurationTail =
        Invariant($") h GROUP BY {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName} ORDER BY {StatisticsTotal} DESC, {AdoConstants.ColumnJobGroup}, {AdoConstants.ColumnJobName}");

    private static string ResultCount(JobRunResult result) =>
        Invariant($"SUM(CASE WHEN {StatisticsResult} = {(int) result} THEN 1 ELSE 0 END)");

    /// <summary>
    /// The ranks within one of a percentile's position <c>(n - 1) * p</c>, multiplied through by a hundred:
    /// the rank at or below it, and the one above when it falls between two.
    /// </summary>
    private static string NearRank(int hundredths) =>
        Invariant($"((r.{StatisticsRank} - 1) * 100 > (c.{StatisticsRuns} - 1) * {hundredths} - 100 AND (r.{StatisticsRank} - 1) * 100 < (c.{StatisticsRuns} - 1) * {hundredths} + 100)");
}
