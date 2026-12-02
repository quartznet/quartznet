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
/// The names of the parameters the statements in <see cref="StdAdoConstants" /> carry.
/// </summary>
/// <remarks>
/// <para>
/// Every one of these used to be written twice: spelled <c>@triggerName</c> inside the statement and
/// again as a bare <c>"triggerName"</c> where the value is bound, with nothing but care holding the
/// two together. A misspelling on either side compiled, and surfaced as a provider complaining about
/// an unbound parameter — or, on a provider that adapts named parameters positionally, as a value
/// bound to the wrong column.
/// </para>
/// <para>
/// One constant now goes into both: <c>@{SqlParameters.TriggerName}</c> in the statement,
/// <c>SqlParameters.TriggerName</c> in the binder. The two spellings cannot drift, and a name that
/// does not exist is a build error rather than a runtime one.
/// </para>
/// <para>
/// Names generated per index — the key-set predicates' <c>tkn000</c>, the state predicates'
/// <c>oldState00</c>, the acquisition exclusions' <c>excludedJobType0000</c> — are not here, because
/// they already come from one function that both the statement builder and the binder call.
/// </para>
/// <para>
/// The lock statements' names are not here either: those statements and their binding live in the
/// same lock handler, which is a seam of its own.
/// </para>
/// <para>
/// The paging pair is the one that also has a public spelling. <c>@pageSkip</c> and <c>@pageTake</c>
/// are an agreement with a delegate outside this assembly — it overrides
/// <see cref="StdAdoDelegate.ApplyPaging" /> and binds the same names in
/// <see cref="StdAdoDelegate.AddPagingParameters" /> — so they are on <see cref="AdoConstants" /> as
/// well, where such a delegate can reach them. <c>SqlParametersTest</c> holds the two spellings equal.
/// </para>
/// </remarks>
internal static class SqlParameters
{
    // The scheduler and its nodes

    public const string SchedulerName = "schedulerName";

    /// <summary>
    /// The scheduler name a second time, for a statement that names it in two places — a <c>UNION ALL</c>
    /// over two tables. Bound under a name of its own because a provider that adapts named parameters
    /// positionally needs one parameter per placeholder.
    /// </summary>
    public const string SchedulerNameAgain = "schedulerNameAgain";

    public const string InstanceName = "instanceName";
    public const string InstanceId = "instanceId";
    public const string LastCheckinTime = "lastCheckinTime";
    public const string CheckinInterval = "checkinInterval";
    public const string QuartzVersion = "quartzVersion";

    /// <summary>Matches the sentinel that asks for an auto-pin nothing has claimed yet.</summary>
    public const string AutoPinSentinel = "autoPinSentinel";

    /// <summary>The instant before which a node's last check-in makes it stale.</summary>
    public const string LiveNodeCutoff = "liveNodeCutoff";

    // Group listings, which name a group without saying whether it is a job's or a trigger's

    public const string GroupName = "groupName";

    // JOB_DETAILS

    public const string JobName = "jobName";
    public const string JobGroup = "jobGroup";
    public const string JobDescription = "jobDescription";
    public const string JobType = "jobType";
    public const string JobDurable = "jobDurable";
    public const string JobVolatile = "jobVolatile";
    public const string JobStateful = "jobStateful";
    public const string JobRequestsRecovery = "jobRequestsRecovery";
    public const string JobDataMap = "jobDataMap";

    // TRIGGERS, addressed by key or by state

    public const string TriggerName = "triggerName";
    public const string TriggerGroup = "triggerGroup";
    public const string State = "state";
    public const string NewState = "newState";
    public const string OldState = "oldState";
    public const string NextFireTime = "nextFireTime";

    /// <summary>
    /// The cutoff a <see cref="TriggerQuery.NextFireTimeBefore" /> filter binds. Deliberately not
    /// <see cref="NextFireTime" /> with a suffix: a name that another name in the same statement is a
    /// prefix of produces more placeholders than bound parameters on providers that adapt named
    /// parameters positionally.
    /// </summary>
    public const string NextFireBefore = "nextFireBefore";

    /// <summary>
    /// The fire time a row held when it was read, which a write that must not land over a fire of the
    /// row in between compares with <c>NEXT_FIRE_TIME</c> (#4067). Not <see cref="NextFireTime" /> with a
    /// suffix, for the reason <see cref="NextFireBefore" /> is not.
    /// </summary>
    public const string ExpectedNextFireTime = "expectedNextFireTime";

    public const string NoLaterThan = "noLaterThan";
    public const string NoEarlierThan = "noEarlierThan";

    // The two the misfire predicates bind beside @nextFireTime and @noEarlierThan: the instant a
    // trigger's own MISFIRE_THRESHOLD counts back from, and the bound that keeps the misfire scan a range
    // over NEXT_FIRE_TIME. Both are now, and both are bound, because a provider that binds positionally
    // needs each name to appear once (#4070).
    public const string MisfireCountedFrom = "misfireCountedFrom";
    public const string MisfireScanBound = "misfireScanBound";
    public const string MisfireOrigFireTime = "misfireOrigFireTime";
    public const string ExecutionGroup = "executionGroup";

    // TRIGGERS, written as a whole row. The trigger* family is the one the INSERT and the several
    // UPDATEs share, so a column added to the row adds a name here rather than to the family above.

    public const string TriggerJobName = "triggerJobName";
    public const string TriggerJobGroup = "triggerJobGroup";
    public const string TriggerDescription = "triggerDescription";
    public const string TriggerNextFireTime = "triggerNextFireTime";
    public const string TriggerPreviousFireTime = "triggerPreviousFireTime";
    public const string TriggerState = "triggerState";
    public const string TriggerType = "triggerType";
    public const string TriggerStartTime = "triggerStartTime";
    public const string TriggerEndTime = "triggerEndTime";
    public const string TriggerCalendarName = "triggerCalendarName";
    public const string TriggerMisfireInstruction = "triggerMisfireInstruction";
    public const string TriggerMisfireOrigFireTime = "triggerMisfireOrigFireTime";
    public const string TriggerPriority = "triggerPriority";
    public const string TriggerJobJobDataMap = "triggerJobJobDataMap";
    public const string TriggerExecutionGroup = "triggerExecutionGroup";
    public const string TriggerRetryPolicy = "triggerRetryPolicy";
    public const string TriggerRetryAttempt = "triggerRetryAttempt";
    public const string TriggerContinuesName = "triggerContinuesName";
    public const string TriggerContinuesGroup = "triggerContinuesGroup";
    public const string TriggerContinuationCondition = "triggerContinuationCondition";
    public const string NewContinuesName = "newContinuesName";
    public const string NewContinuesGroup = "newContinuesGroup";
    public const string TriggerOverlapPolicy = "triggerOverlapPolicy";
    public const string TriggerMisfireThreshold = "triggerMisfireThreshold";
    public const string TriggerFixedDelay = "triggerFixedDelay";

    // What a pause recorded, on a trigger's row and on a paused group's.

    public const string PauseReason = "pauseReason";
    public const string PausedBy = "pausedBy";
    public const string PausedAt = "pausedAt";

    // The pause-all marker's group name, which a trigger's pause read joins on.

    public const string AllGroupsPaused = "allGroupsPaused";

    // Releasing a continuation sets NEXT_FIRE_TIME to the later of now and the trigger's own start
    // time, so one statement names "now" twice: once compared with START_TIME and once as the value.
    // A provider that binds positionally adapts each placeholder in turn, so the two occurrences are
    // two names bound to the same instant rather than one name mentioned twice - which AdoUtil's
    // substitution could not have bound.
    public const string ReleaseTimeCompare = "releaseTimeCompare";
    public const string ReleaseTime = "releaseTime";
    public const string TriggerRepeatCount = "triggerRepeatCount";
    public const string TriggerRepeatInterval = "triggerRepeatInterval";
    public const string TriggerTimesTriggered = "triggerTimesTriggered";
    public const string TriggerCronExpression = "triggerCronExpression";
    public const string TriggerTimeZone = "triggerTimeZone";
    public const string TimeZoneId = "timeZoneId";

    // Node affinity, which is written by compare-and-swap and so names both the value to write and
    // the value it must still hold

    public const string TriggerPreferredNode = "triggerPreferredNode";
    public const string TriggerPreferredNodeAuto = "triggerPreferredNodeAuto";
    public const string ExpectedPreferredNode = "expectedPreferredNode";
    public const string ExpectedPreferredNodeAuto = "expectedPreferredNodeAuto";
    public const string NewPreferredNode = "newPreferredNode";
    public const string NewPreferredNodeAuto = "newPreferredNodeAuto";
    public const string OldPreferredNode = "oldPreferredNode";
    public const string OldPreferredNodeAuto = "oldPreferredNodeAuto";

    // FIRED_TRIGGERS

    public const string EntryId = "entryId";
    public const string EntryState = "entryState";
    public const string ExecutingState = "executingState";
    public const string FiredTime = "firedTime";
    public const string ScheduledTime = "scheduledTime";

    /// <summary>The occurrence the firing serves, for its fired-trigger row.</summary>
    /// <remarks>
    /// Its own name rather than a trigger's, because the two are bound in different statements against
    /// different tables and a shared name would hide that.
    /// </remarks>
    public const string OccurrenceTime = "occurrenceTime";

    /// <summary>Which attempt at the occurrence a fired-trigger row is of.</summary>
    /// <remarks>
    /// Its own name rather than <see cref="TriggerRetryAttempt" />, because the two are bound in
    /// different statements against different tables and a shared name would hide that.
    /// </remarks>
    public const string FiredRetryAttempt = "firedRetryAttempt";

    public const string Progress = "progress";
    public const string ProgressMessage = "progressMessage";
    public const string InterruptRequestedTime = "interruptRequestedTime";
    public const string IsNonConcurrent = "isNonConcurrent";
    public const string RequestsRecovery = "requestsRecovery";

    /// <summary>
    /// The fired-trigger UPDATE's spelling of <see cref="RequestsRecovery" />, a syllable short of it.
    /// Two names for one column is not worth a schema-compatible statement change to fix, but it is
    /// worth being able to see: both are here, next to each other, rather than a letter apart in two
    /// unrelated strings.
    /// </summary>
    public const string RequestsRecover = "requestsRecover";

    public const string TriggerEntryId = "triggerEntryId";
    public const string TriggerInstanceName = "triggerInstanceName";
    public const string TriggerFireTime = "triggerFireTime";
    public const string TriggerScheduledTime = "triggerScheduledTime";

    /// <summary>The occurrence the firing serves, for the fired-trigger row an insert writes.</summary>
    /// <remarks>
    /// Its own name rather than a trigger's, because the two are bound in different statements against
    /// different tables and a shared name would hide that.
    /// </remarks>
    public const string TriggerOccurrenceTime = "triggerOccurrenceTime";

    /// <summary>Which attempt at the occurrence the fired-trigger row an insert writes is of.</summary>
    /// <remarks>
    /// Its own name rather than <see cref="TriggerRetryAttempt" />, because the two are bound in
    /// different statements against different tables and a shared name would hide that.
    /// </remarks>
    public const string TriggerFiredRetryAttempt = "triggerFiredRetryAttempt";

    public const string TriggerJobStateful = "triggerJobStateful";
    public const string TriggerJobRequestsRecovery = "triggerJobRequestsRecovery";

    // CALENDARS and BLOB_TRIGGERS

    public const string CalendarName = "calendarName";
    public const string Calendar = "calendar";
    public const string Blob = "blob";

    // SIMPROP_TRIGGERS, whose columns are numbered rather than named: which property each holds is
    // decided by the trigger type's persistence delegate.

    public const string String1 = "string1";
    public const string String2 = "string2";
    public const string String3 = "string3";
    public const string Int1 = "int1";
    public const string Int2 = "int2";
    public const string Long1 = "long1";
    public const string Long2 = "long2";
    public const string Decimal1 = "decimal1";
    public const string Decimal2 = "decimal2";
    public const string Boolean1 = "boolean1";
    public const string Boolean2 = "boolean2";

    // EXECUTION_HISTORY and MISFIRE_HISTORY, which the ADO-backed execution history writes and reads.
    // The key columns reuse the names above: a history row names a job and a trigger the same way a
    // fired-trigger row does.

    public const string RunTime = "runTime";
    public const string Succeeded = "succeeded";
    public const string ErrorMessage = "errorMessage";
    public const string MisfireTime = "misfireTime";
    public const string MisfireReason = "misfireReason";

    /// <summary>Which attempt at the occurrence a history row is of.</summary>
    /// <remarks>
    /// Its own name rather than <see cref="TriggerRetryAttempt" />, because the two are bound in
    /// different statements against different tables and a shared name would hide that.
    /// </remarks>
    public const string HistoryRetryAttempt = "historyRetryAttempt";

    /// <summary>Whether a history row's failure was answered with another attempt.</summary>
    /// <remarks>
    /// Bound by the insert, and again by the <c>failedFinally</c> predicate — which compares against
    /// parameters rather than literals, because a dialect's <see langword="false" /> is a <c>bit</c>,
    /// a <c>boolean</c>, a <c>NUMBER(1)</c> or a <c>CHAR(1)</c> depending on who is asked, and
    /// <c>GetDbBooleanValue</c> is what knows which. That predicate names this and
    /// <see cref="Succeeded" /> once each rather than one name twice, because a dialect that binds by
    /// position needs one parameter per occurrence.
    /// </remarks>
    public const string HistoryRetryScheduled = "historyRetryScheduled";

    /// <summary>The lines a history row's job logged, when its scheduler captures them.</summary>
    public const string ExecutionLog = "executionLog";

    /// <summary>The node a history page is narrowed to.</summary>
    public const string HistoryNode = "historyNode";

    /// <summary>The lowered pattern a job-key <c>Contains</c> filter matches.</summary>
    public const string HistoryJobContains = "historyJobContains";

    /// <summary>The lowered pattern a trigger-key <c>Contains</c> filter matches.</summary>
    public const string HistoryTriggerContains = "historyTriggerContains";

    /// <summary>The instant a misfire count counts from.</summary>
    public const string HistorySince = "historySince";

    /// <summary>The instant the retention sweep deletes below.</summary>
    public const string HistoryCutoff = "historyCutoff";

    /// <summary>What a history row's run achieved, the integer of <see cref="JobRunResult" />.</summary>
    public const string HistoryResult = "historyResult";

    /// <summary>A history row's summary, cut to its column.</summary>
    public const string HistorySummary = "historySummary";

    /// <summary>A history row's metrics, as JSON.</summary>
    public const string HistoryMetrics = "historyMetrics";

    /// <summary>Whether <c>TriggerJob</c> asked for a history row's run.</summary>
    public const string HistoryManual = "historyManual";

    /// <summary>The firing a history row records, as its span and log scope name it.</summary>
    public const string HistoryFireInstanceId = "historyFireInstanceId";

    /// <summary>The input a history row's run was given, as the scheduler stored it.</summary>
    public const string HistoryJobInput = "historyJobInput";

    /// <summary>Whether a history row's run had an input over the cap, which is then not kept.</summary>
    public const string HistoryJobInputTooLarge = "historyJobInputTooLarge";

    /// <summary>When a history row's run was due, the occurrence it serves.</summary>
    public const string HistoryDueTime = "historyDueTime";

    /// <summary>How late a history row's run started, in ticks.</summary>
    public const string HistoryStartDelay = "historyStartDelay";

    /// <summary>Why a history row's run ran, the integer of its <see cref="FiringOrigin" />.</summary>
    public const string HistoryOrigin = "historyOrigin";

    /// <summary>The full name of the type of what a history row's job threw.</summary>
    public const string HistoryExceptionType = "historyExceptionType";

    /// <summary>Who asked for a history row's run.</summary>
    public const string HistoryRequestedBy = "historyRequestedBy";

    /// <summary>The items a history row's run reported, as JSON.</summary>
    public const string HistoryItems = "historyItems";

    /// <summary>How many items a history row's run reported.</summary>
    public const string HistoryItemCount = "historyItemCount";

    /// <summary>How many of a history row's items failed.</summary>
    public const string HistoryFailedItemCount = "historyFailedItemCount";

    /// <summary>The group a backfill of a history read's trigger schedules its slots into.</summary>
    public const string HistoryBackfillGroup = "historyBackfillGroup";

    /// <summary>The <c>LIKE</c> pattern a slot of a history read's trigger is named by: its name, <c>@</c>, anything.</summary>
    public const string HistoryBackfillSlot = "historyBackfillSlot";

    /// <summary>The <c>LIKE</c> pattern of a name with a second <c>@</c> after the trigger's: a slot of another trigger.</summary>
    public const string HistoryBackfillNestedSlot = "historyBackfillNestedSlot";

    /// <summary>The instant a history page starts at, inclusive.</summary>
    public const string HistoryFiredFrom = "historyFiredFrom";

    /// <summary>The instant a history page ends at, exclusive.</summary>
    public const string HistoryFiredBefore = "historyFiredBefore";

    /// <summary>
    /// The <see cref="Succeeded" /> a row written before 4.4 carries when its result is
    /// <see cref="JobRunResult.Succeeded" />, for the result predicate that reads such a row.
    /// </summary>
    public const string HistoryLegacySucceeded = "historyLegacySucceeded";

    /// <summary>
    /// The <see cref="Succeeded" /> a row written before 4.4 carries when its result is
    /// <see cref="JobRunResult.Failed" />.
    /// </summary>
    public const string HistoryLegacyFailed = "historyLegacyFailed";

    /// <summary>
    /// The <see cref="Succeeded" /> that makes a row without a result one that did not fail, for the
    /// predicate the per-job cap counts through.
    /// </summary>
    public const string HistoryNotFailedSucceeded = "historyNotFailedSucceeded";

    /// <summary>How many rows of one job the per-job cap keeps.</summary>
    public const string HistoryJobCap = "historyJobCap";

    /// <summary>
    /// <see cref="MisfireReason.Missed" />, for the reason filter that also takes a 4.2 row, which has none.
    /// </summary>
    public const string HistoryReasonMissed = "historyReasonMissed";

    /// <summary><see cref="MisfireReason.Overlap" />, for the reason filter.</summary>
    public const string HistoryReasonOverlap = "historyReasonOverlap";

    /// <summary><see cref="MisfireReason.Vetoed" />, for the reason filter.</summary>
    public const string HistoryReasonVetoed = "historyReasonVetoed";

    /// <summary>The run statistics' bucket size, in ticks.</summary>
    public const string HistoryBucketSize = "historyBucketSize";

    /// <summary>
    /// The <see cref="Succeeded" /> that makes a row without a result a success, for the run statistics'
    /// effective result.
    /// </summary>
    public const string HistoryStatisticsSucceeded = "historyStatisticsSucceeded";

    /// <summary>The one job group the run statistics are narrowed to.</summary>
    public const string HistoryJobGroup = "historyJobGroup";

    // JOB_STATUS, which the ADO-backed execution history keeps beside its rows. The insert names each
    // column once; the updates' placeholders are generated per occurrence by JobStatusStatement, because
    // the fire time is compared column by column and a dialect that binds by position needs one
    // parameter per placeholder.

    public const string StatusFirstFiredTime = "statusFirstFiredTime";
    public const string StatusLastFiredTime = "statusLastFiredTime";
    public const string StatusLastResult = "statusLastResult";
    public const string StatusLastRunTime = "statusLastRunTime";
    public const string StatusLastInstanceName = "statusLastInstanceName";
    public const string StatusLastEntryId = "statusLastEntryId";
    public const string StatusLastSummary = "statusLastSummary";
    public const string StatusLastSuccessTime = "statusLastSuccessTime";
    public const string StatusLastFailureTime = "statusLastFailureTime";
    public const string StatusLastFailureMessage = "statusLastFailureMessage";
    public const string StatusConsecutiveFailures = "statusConsecutiveFailures";
    public const string StatusRunCount = "statusRunCount";
    public const string StatusFailureCount = "statusFailureCount";

    /// <summary>
    /// The <c>RUN_COUNT</c> a write-behind flush read, which its update requires to be unchanged.
    /// </summary>
    public const string StatusReadRunCount = "statusReadRunCount";

    // Paging, for the dialects whose clause takes its bounds as parameters.

    public const string PageSkip = "pageSkip";
    public const string PageTake = "pageTake";
}
