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

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Quartz.Impl.Matchers;
using Quartz.Spi;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// This is the base interface for all driver delegate classes.
/// </summary>
/// <remarks>
/// <para>
/// This interface is very similar to the <see cref="IJobStore" />
/// interface except each method has an additional <see cref="ConnectionAndTransactionHolder" />
/// parameter.
/// </para>
/// <para>
/// Unless a database driver has some <strong>extremely-DB-specific</strong>
/// requirements, any IDriverDelegate implementation classes should extend the
/// <see cref="StdAdoDelegate" /> class.
/// </para>
/// </remarks>
/// <author><a href="mailto:jeff@binaryfeed.org">Jeffrey Wescott</a></author>
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
public interface IDriverDelegate
{
    /// <summary>
    /// Initializes the driver delegate with configuration data.
    /// </summary>
    /// <param name="args"></param>
    void Initialize(DelegateInitializationArgs args);

    /// <summary>
    /// Update all triggers having one of the two given states, to the given new
    /// state.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="newState">The new state for the triggers</param>
    /// <param name="oldState1">The first old state to update</param>
    /// <param name="oldState2">The second old state to update</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>Number of rows updated</returns>
    Task<int> UpdateTriggerStatesFromOtherStates(
        ConnectionAndTransactionHolder conn, 
        string newState, 
        string oldState1, 
        string oldState2,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the names of all of the triggers that have misfired - according to
    /// the given timestamp.
    /// </summary>
    /// <returns>An array of <see cref="TriggerKey" /> objects</returns>
    Task<IReadOnlyCollection<TriggerKey>> SelectMisfiredTriggers(
        ConnectionAndTransactionHolder conn, 
        DateTimeOffset timestamp,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the names of all of the triggers in the given state that have
    /// misfired - according to the given timestamp.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="state">The state.</param>
    /// <param name="ts">The time stamp.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="TriggerKey" /> objects</returns>
    Task<IReadOnlyCollection<TriggerKey>> HasMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state, 
        DateTimeOffset ts,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the names of all of the triggers in the given group and state that
    /// have misfired - according to the given timestamp.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="state">The state.</param>
    /// <param name="ts">The timestamp.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="TriggerKey" /> objects</returns>
    Task<IReadOnlyCollection<TriggerKey>> SelectMisfiredTriggersInGroupInState(
        ConnectionAndTransactionHolder conn, 
        string groupName, 
        string state,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default);

    /// <summary> 
    /// Select all of the triggers for jobs that are requesting recovery. The
    /// returned trigger objects will have unique "recoverXXX" trigger names and
    /// will be in the <see cref="SchedulerConstants.DefaultRecoveryGroup" /> trigger group.
    /// </summary>
    /// <remarks>
    /// In order to preserve the ordering of the triggers, the fire time will be
    /// set from the <i>ColumnFiredTime</i> column in the <i>TableFiredTriggers</i>
    /// table. The caller is responsible for calling <see cref="IOperableTrigger.ComputeFirstFireTimeUtc" />
    /// on each returned trigger. It is also up to the caller to insert the
    /// returned triggers to ensure that they are fired.
    /// Each trigger's data map names the firing it replays under
    /// <see cref="SchedulerConstants.FailedJobOriginalTriggerName" /> and the keys beside it; a replay of a
    /// recovery trigger keeps the names that trigger's map already carries.
    /// </remarks>
    /// <param name="conn">The DB Connection</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="ITrigger" /> objects</returns>
    Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForRecoveringJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete all fired triggers.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted</returns>
    Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn, 
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete all fired triggers of the given instance.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceId">The instance id.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted</returns>
    Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn, 
        string instanceId,
        CancellationToken cancellationToken = default);

    //---------------------------------------------------------------------------
    // jobs
    //---------------------------------------------------------------------------

    /// <summary>
    /// Insert the job detail record.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="job">The job to insert.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>Number of rows inserted.</returns>
    Task<int> InsertJobDetail(
        ConnectionAndTransactionHolder conn, 
        IJobDetail job,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the job detail record.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="job">The job to update.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>Number of rows updated.</returns>
    Task<int> UpdateJobDetail(
        ConnectionAndTransactionHolder conn, 
        IJobDetail job,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the names of all of the triggers associated with the given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task<IReadOnlyCollection<TriggerKey>> SelectTriggerNamesForJob(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete the job detail record for the given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>the number of rows deleted</returns>
    Task<int> DeleteJobDetail(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Check whether or not the given job exists.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if the job exists, false otherwise</returns>
    Task<bool> JobExists(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the job data map for the given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>the number of rows updated</returns>
    Task<int> UpdateJobData(
        ConnectionAndTransactionHolder conn, 
        IJobDetail job,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the JobDetail object for a given job name / group name.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="classLoadHelper">The class load helper.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The populated JobDetail object</returns>
    Task<IJobDetail?> SelectJobDetail(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        ITypeLoadHelper classLoadHelper,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the total number of jobs stored.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> the total number of jobs stored</returns>
    Task<int> SelectNumJobs(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary> 
    /// Select all of the job group names that are stored.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> an array of <see cref="String" /> group names</returns>
    Task<IReadOnlyCollection<string>> SelectJobGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select all of the jobs contained in a given group.
    /// </summary>
    /// <param name="conn">The DB Connection </param>
    /// <param name="matcher"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> an array of <see cref="String" /> job names</returns>
    Task<IReadOnlyCollection<JobKey>> SelectJobsInGroup(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<JobKey> matcher,
        CancellationToken cancellationToken = default);

    //---------------------------------------------------------------------------
    // triggers
    //---------------------------------------------------------------------------

    /// <summary>
    /// Insert the base trigger data.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="trigger">The trigger to insert.</param>
    /// <param name="state">The state that the trigger should be stored in.</param>
    /// <param name="jobDetail">The job detail.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows inserted</returns>
    Task<int> InsertTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger, 
        string state, 
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert the blob trigger data.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="trigger">The trigger to insert</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows inserted</returns>
    Task<int> InsertBlobTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the base trigger data.
    /// </summary>
    /// <param name="conn">the DB Connection</param>
    /// <param name="trigger">The trigger.</param>
    /// <param name="state">The state.</param>
    /// <param name="jobDetail">The job detail.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>the number of rows updated</returns>
    Task<int> UpdateTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger, 
        string state, 
        IJobDetail jobDetail,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the blob trigger data.
    /// </summary>
    /// <param name="conn">the DB Connection</param>
    /// <param name="trigger">The trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>the number of rows updated</returns>
    Task<int> UpdateBlobTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Check whether or not a trigger exists.
    /// </summary>
    /// <param name="conn">the DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>the number of rows updated</returns>
    Task<bool> TriggerExists(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the state for a given trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="state">The new state for the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> the number of rows updated</returns>
    Task<int> UpdateTriggerState(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey, 
        string state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the given trigger to the given new state, if it is in the given
    /// old state.
    /// </summary>
    /// <param name="conn">The DB connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="newState">The new state for the trigger </param>
    /// <param name="oldState">The old state the trigger must be in</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> int the number of rows updated</returns>
    Task<int> UpdateTriggerStateFromOtherState(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey, 
        string newState,
        string oldState,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the given trigger to the given new state, if it is one of the
    /// given old states.
    /// </summary>
    /// <param name="conn">The DB connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="newState">The new state for the trigger</param>
    /// <param name="oldState1">One of the old state the trigger must be in</param>
    /// <param name="oldState2">One of the old state the trigger must be in</param>
    /// <param name="oldState3">One of the old state the trigger must be in</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> int the number of rows updated
    /// </returns>
    /// <throws>  SQLException </throws>
    Task<int> UpdateTriggerStateFromOtherStates(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey, 
        string newState,
        string oldState1,
        string oldState2, 
        string oldState3,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the given trigger to the given new state, if it is in the given
    /// old state and has the given next fire time.
    /// </summary>
    /// <param name="conn">The DB connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="newState">The new state for the trigger </param>
    /// <param name="oldState">The old state the trigger must be in</param>
    /// <param name="nextFireTime">The next fire time the trigger must have</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> int the number of rows updated</returns>
    Task<int> UpdateTriggerStateFromOtherStateWithNextFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string newState,
        string oldState,
        DateTimeOffset nextFireTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update all triggers in the given group to the given new state, if they
    /// are in one of the given old states.
    /// </summary>
    /// <param name="conn">The DB connection</param>
    /// <param name="matcher"></param>
    /// <param name="newState">The new state for the trigger</param>
    /// <param name="oldState1">One of the old state the trigger must be in</param>
    /// <param name="oldState2">One of the old state the trigger must be in</param>
    /// <param name="oldState3">One of the old state the trigger must be in</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows updated</returns>
    Task<int> UpdateTriggerGroupStateFromOtherStates(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<TriggerKey> matcher, 
        string newState, 
        string oldState1,
        string oldState2,
        string oldState3,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update all of the triggers of the given group to the given new state, if
    /// they are in the given old state.
    /// </summary>
    /// <param name="conn">The DB connection</param>
    /// <param name="matcher"></param>
    /// <param name="newState">The new state for the trigger group</param>
    /// <param name="oldState">The old state the triggers must be in.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> int the number of rows updated</returns>
    Task<int> UpdateTriggerGroupStateFromOtherState(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<TriggerKey> matcher, 
        string newState, 
        string oldState,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the states of all triggers associated with the given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="state">The new state for the triggers.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows updated</returns>
    Task<int> UpdateTriggerStatesForJob(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        string state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the states of any triggers associated with the given job, that
    /// are the given current state.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="state">The new state for the triggers</param>
    /// <param name="oldState">The old state of the triggers</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> the number of rows updated</returns>
    Task<int> UpdateTriggerStatesForJobFromOtherState(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey, 
        string state, 
        string oldState,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete the BLOB trigger data for a trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted</returns>
    Task<int> DeleteBlobTrigger(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete the base trigger data for a trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> the number of rows deleted </returns>
    Task<int> DeleteTrigger(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the number of triggers associated with a given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> the number of triggers for the given job </returns>
    Task<int> SelectNumTriggersForJob(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the job to which the trigger is associated.
    /// </summary>
    Task<IJobDetail?> SelectJobForTrigger(ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        ITypeLoadHelper loadHelper,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the job to which the trigger is associated. Allow option to load actual job class or not.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="loadHelper">The type load helper.</param>
    /// <param name="loadJobType">
    /// Whether to resolve the job's type now, which throws when the class is not in this process.
    /// <c>false</c> gets a job detail with no <see cref="IJobDetail.JobType" /> at all, which removal
    /// passes because the type often no longer exists by then, and which the trigger edits pass because
    /// an administration node without the job's assembly must be able to make them. It says nothing
    /// about the job's two attribute flags: <see cref="IJobDetail.ConcurrentExecutionDisallowed" />
    /// and <see cref="IJobDetail.PersistJobDataAfterExecution" /> come from <c>IS_NONCONCURRENT</c> and
    /// <c>IS_UPDATE_DATA</c> either way, so a caller deciding whether a trigger is blocked does not need
    /// the class to decide it correctly (#3705).
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task<IJobDetail?> SelectJobForTrigger(ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        ITypeLoadHelper loadHelper,
        bool loadJobType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the triggers for a job>
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> an array of <see cref="ITrigger" /> objects associated with a given job. </returns>
    Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForJob(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the triggers for a calendar
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calName">Name of the calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// An array of <see cref="ITrigger" /> objects associated with a given job.
    /// </returns>
    Task<IReadOnlyCollection<IOperableTrigger>> SelectTriggersForCalendar(
        ConnectionAndTransactionHolder conn, 
        string calName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select a trigger.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The <see cref="ITrigger" /> object.
    /// </returns>
    Task<IOperableTrigger?> SelectTrigger(ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select a trigger's JobDataMap.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The <see cref="JobDataMap" /> of the Trigger, never null, but possibly empty.</returns>
    Task<JobDataMap> SelectTriggerJobDataMap(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select a trigger's state value.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The <see cref="ITrigger" /> object.</returns>
    Task<string> SelectTriggerState(
        ConnectionAndTransactionHolder conn, 
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary> 
    /// Select a triggers status (state and next fire time).
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>A <see cref="TriggerStatus" /> object, or null</returns>
    Task<TriggerStatus?> SelectTriggerStatus(ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the total number of triggers stored.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The total number of triggers stored.</returns>
    Task<int> SelectNumTriggers(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select all of the trigger group names that are stored.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="String" /> group names.</returns>
    Task<IReadOnlyCollection<string>> SelectTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<string>> SelectTriggerGroups(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select all of the triggers contained in a given group. 
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="matcher"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="String" /> trigger names.</returns>
    Task<IReadOnlyCollection<TriggerKey>> SelectTriggersInGroup(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select all of the triggers in a given state.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="state">The state the triggers must be in.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of trigger <see cref="TriggerKey" />s.</returns>
    Task<IReadOnlyCollection<TriggerKey>> SelectTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the paused trigger group.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<int> InsertPausedTriggerGroup(
        ConnectionAndTransactionHolder conn, 
        string groupName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the paused trigger group.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<int> DeletePausedTriggerGroup(
        ConnectionAndTransactionHolder conn,
        string groupName,
        CancellationToken cancellationToken = default);

    Task<int> DeletePausedTriggerGroup(
        ConnectionAndTransactionHolder conn, 
        GroupMatcher<TriggerKey> matcher,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes all paused trigger groups.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<int> DeleteAllPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Determines whether the specified trigger group is paused.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// 	<c>true</c> if trigger group is paused; otherwise, <c>false</c>.
    /// </returns>
    Task<bool> IsTriggerGroupPaused(
        ConnectionAndTransactionHolder conn, 
        string groupName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the paused trigger groups.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<IReadOnlyCollection<string>> SelectPausedTriggerGroups(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Determines whether given trigger group already exists.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// 	<c>true</c> if trigger group exists; otherwise, <c>false</c>.
    /// </returns>
    Task<bool> IsExistingTriggerGroup(
        ConnectionAndTransactionHolder conn, 
        string groupName,
        CancellationToken cancellationToken = default);

    //---------------------------------------------------------------------------
    // calendars
    //---------------------------------------------------------------------------

    /// <summary>
    /// Insert a new calendar.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calendarName">The name for the new calendar.</param>
    /// <param name="calendar">The calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows inserted.</returns>
    Task<int> InsertCalendar(
        ConnectionAndTransactionHolder conn,
        string calendarName, 
        ICalendar calendar,
        CancellationToken cancellationToken = default);

    /// <summary> 
    /// Update a calendar.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calendarName">The name for the new calendar.</param>
    /// <param name="calendar">The calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows updated.</returns>
    Task<int> UpdateCalendar(
        ConnectionAndTransactionHolder conn,
        string calendarName,
        ICalendar calendar,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Check whether or not a calendar exists.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calendarName">The name of the calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if the trigger exists, false otherwise.</returns>
    Task<bool> CalendarExists(
        ConnectionAndTransactionHolder conn,
        string calendarName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select a calendar.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calendarName">The name of the calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The Calendar.</returns>
    Task<ICalendar?> SelectCalendar(ConnectionAndTransactionHolder conn,
        string calendarName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Check whether or not a calendar is referenced by any triggers.
    /// </summary>
    /// <param name="conn">The DB Connection.</param>
    /// <param name="calendarName">The name of the calendar.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>true if any triggers reference the calendar, false otherwise</returns>
    Task<bool> CalendarIsReferenced(
        ConnectionAndTransactionHolder conn, 
        string calendarName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete a calendar.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="calendarName">The name of the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted.</returns>
    Task<int> DeleteCalendar(
        ConnectionAndTransactionHolder conn, 
        string calendarName,
        CancellationToken cancellationToken = default);

    /// <summary> 
    /// Select the total number of calendars stored.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The total number of calendars stored.</returns>
    Task<int> SelectNumCalendars(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select all of the stored calendars.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>An array of <see cref="String" /> calendar names.</returns>
    Task<IReadOnlyCollection<string>> SelectCalendars(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    //---------------------------------------------------------------------------
    // trigger firing
    //---------------------------------------------------------------------------

    /// <summary>
    /// Select the trigger that will be fired at the given fire time.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="fireTime">The time that the trigger will be fired.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns> 
    /// A <see cref="TriggerKey" /> representing the
    /// trigger that will be fired at the given fire time, or null if no
    /// trigger will be fired at that time
    /// </returns>
    Task<TriggerKey?> SelectTriggerForFireTime(ConnectionAndTransactionHolder conn,
        DateTimeOffset fireTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert a fired trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="trigger">The trigger.</param>
    /// <param name="state">The state that the trigger should be stored in.</param>
    /// <param name="jobDetail">The job detail.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows inserted.</returns>
    Task<int> InsertFiredTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger, 
        string state, 
        IJobDetail? jobDetail,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the states of all fired-trigger records for a given trigger, or
    /// trigger group if trigger name is <see langword="null" />.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerName">Name of the trigger.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>A list of FiredTriggerRecord objects.</returns>
    Task<IReadOnlyCollection<FiredTriggerRecord>> SelectFiredTriggerRecords(
        ConnectionAndTransactionHolder conn, 
        string triggerName, 
        string groupName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the states of all fired-trigger records for a given job, or job
    /// group if job name is <see langword="null" />.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobName">Name of the job.</param>
    /// <param name="groupName">Name of the group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>A List of FiredTriggerRecord objects.</returns>
    Task<IReadOnlyCollection<FiredTriggerRecord>> SelectFiredTriggerRecordsByJob(
        ConnectionAndTransactionHolder conn,
        string jobName,
        string groupName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the states of all fired-trigger records for a given scheduler
    /// instance.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceName">Name of the instance.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>A list of FiredTriggerRecord objects.</returns>
    Task<IReadOnlyCollection<FiredTriggerRecord>> SelectInstancesFiredTriggerRecords(
        ConnectionAndTransactionHolder conn, 
        string instanceName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete a fired trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="entryId">The fired trigger entry to delete.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted.</returns>
    Task<int> DeleteFiredTrigger(
        ConnectionAndTransactionHolder conn, 
        string entryId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the number instances of the identified job currently executing.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>
    /// The number instances of the identified job currently executing.
    /// </returns>
    Task<int> SelectJobExecutionCount(
        ConnectionAndTransactionHolder conn, 
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert a scheduler-instance state record.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceId">The instance id.</param>
    /// <param name="checkInTime">The check in time.</param>
    /// <param name="interval">The interval.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of inserted rows.</returns>
    Task<int> InsertSchedulerState(
        ConnectionAndTransactionHolder conn, 
        string instanceId, 
        DateTimeOffset checkInTime, 
        TimeSpan interval,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete a scheduler-instance state record.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceId">The instance id.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of deleted rows.</returns>
    Task<int> DeleteSchedulerState(
        ConnectionAndTransactionHolder conn, 
        string instanceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update a scheduler-instance state record.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceId">The instance id.</param>
    /// <param name="checkInTime">The check in time.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of updated rows.</returns>
    Task<int> UpdateSchedulerState(
        ConnectionAndTransactionHolder conn,
        string instanceId, 
        DateTimeOffset checkInTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A List of all current <see cref="SchedulerStateRecord" />s.
    /// <para>
    /// If instanceId is not null, then only the record for the identified
    /// instance will be returned.
    /// </para>
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="instanceName">The instance id.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<IReadOnlyCollection<SchedulerStateRecord>> SelectSchedulerStateRecords(
        ConnectionAndTransactionHolder conn,
        string? instanceName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the next trigger which will fire to fire between the two given timestamps 
    /// in ascending order of fire time, and then descending by priority.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="noLaterThan">highest value of <see cref="ITrigger.GetNextFireTimeUtc" /> of the triggers (exclusive)</param>
    /// <param name="noEarlierThan">lowest value of <see cref="ITrigger.GetNextFireTimeUtc" /> of the triggers (inclusive)</param>
    /// <param name="maxCount">maximum number of trigger keys allow to acquired in the returning list.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>A (never null, possibly empty) list of the identifiers (Key objects) of the next triggers to be fired.</returns>
    Task<IReadOnlyCollection<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn, 
        DateTimeOffset noLaterThan, 
        DateTimeOffset noEarlierThan, 
        int maxCount,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Select the distinct instance names of all fired-trigger records.
    /// </summary>
    /// <remarks>
    /// This is useful when trying to identify orphaned fired triggers (a 
    /// fired trigger without a scheduler state record.) 
    /// </remarks>
    /// <param name="conn">The conn.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<IReadOnlyCollection<string>> SelectFiredTriggerInstanceNames(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the misfired triggers in states.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="state1">The state1.</param>
    /// <param name="ts">The ts.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<int> CountMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state1,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the misfired triggers in states.
    /// </summary>
    /// <param name="conn">The conn.</param>
    /// <param name="state1">The state1.</param>
    /// <param name="ts">The ts.</param>
    /// <param name="count">The count.</param>
    /// <param name="resultList">The result list.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns></returns>
    Task<bool> HasMisfiredTriggersInState(
        ConnectionAndTransactionHolder conn,
        string state1, 
        DateTimeOffset ts,
        int count,
        ICollection<TriggerKey> resultList,
        CancellationToken cancellationToken = default);

    Task<int> UpdateFiredTrigger(
        ConnectionAndTransactionHolder conn, 
        IOperableTrigger trigger, 
        string state,
        IJobDetail job,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clear (delete!) all scheduling data - all <see cref="IJob"/>s, <see cref="ITrigger" />s
    /// <see cref="ICalendar" />s.
    /// </summary>
    /// <param name="conn"></param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task ClearData(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional delegate capabilities that will be part of <see cref="IDriverDelegate"/> in 4.x.
/// Implemented as a separate internal interface to avoid breaking changes in 3.x.
/// </summary>
internal interface INextVersionDelegate
{
    /// <summary>
    /// Whether the MISFIRE_ORIG_FIRE_TIME column is available, set after probing.
    /// </summary>
    bool HasMisfireOriginalFireTimeColumn { get; }

    /// <summary>
    /// Probes whether the MISFIRE_ORIG_FIRE_TIME column exists in the triggers table.
    /// Sets <see cref="HasMisfireOriginalFireTimeColumn"/>.
    /// </summary>
    Task<bool> SupportsMisfireOriginalFireTimeColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the misfire original fire time for the given trigger.
    /// </summary>
    Task UpdateMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        DateTimeOffset? fireTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears the misfire original fire time for the given trigger.
    /// </summary>
    Task ClearMisfireOriginalFireTime(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete all fired triggers for the given trigger.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="triggerKey">The key identifying the trigger.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted</returns>
    Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete all fired triggers for the given job.
    /// </summary>
    /// <param name="conn">The DB Connection</param>
    /// <param name="jobKey">The key identifying the job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The number of rows deleted</returns>
    Task<int> DeleteFiredTriggers(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether a job is currently being executed (has a fired trigger in EXECUTING state).
    /// Used to enforce <see cref="DisallowConcurrentExecutionAttribute"/> across cluster nodes.
    /// </summary>
    Task<bool> IsJobCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        string jobName,
        string jobGroup,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether a trigger currently has a fired trigger in EXECUTING state.
    /// Used to return correct trigger state when trigger is COMPLETE but still executing.
    /// </summary>
    Task<bool> IsTriggerCurrentlyExecuting(
        ConnectionAndTransactionHolder conn,
        string triggerName,
        string triggerGroup,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the keys of one job's triggers that are in <paramref name="state" /> and misfired: the
    /// misfire handler's own predicate (<c>NEXT_FIRE_TIME &lt;= ts</c>, <c>MISFIRE_INSTR &lt;&gt; -1</c>),
    /// limited to the job, in the misfire handler's order.
    /// </summary>
    /// <remarks>
    /// A <see cref="DisallowConcurrentExecutionAttribute" /> job's completion asks this of the triggers it
    /// has just let go of, so it reads the few that misfired rather than every trigger of the job (#4167).
    /// </remarks>
    /// <param name="conn">The DB connection.</param>
    /// <param name="jobKey">The job whose triggers to read.</param>
    /// <param name="state">The state the triggers have to be in.</param>
    /// <param name="ts">The misfire time: a trigger due at or before it has misfired.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task<List<TriggerKey>> SelectMisfiredTriggersOfJobInState(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        string state,
        DateTimeOffset ts,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Performs a targeted UPDATE of only the columns that change during misfire recovery,
    /// bypassing the heavyweight <c>StoreTrigger</c> → <c>UpdateTrigger</c> path which
    /// performs many unnecessary SELECTs (existence check, pause-group checks, job retrieval,
    /// trigger-type lookup) that are redundant for a trigger known to be in WAITING state.
    /// </summary>
    /// <param name="conn">The DB connection.</param>
    /// <param name="trigger">The trigger after <c>UpdateAfterMisfire</c> has been applied in-memory.</param>
    /// <param name="newState">The new trigger state to persist (e.g. WAITING, COMPLETE, BLOCKED).</param>
    /// <param name="misfireOriginalFireTime">
    /// The original scheduled fire time for "fire now" misfire policies. When
    /// <see cref="HasMisfireOriginalFireTimeColumn"/> is <c>true</c> and this value is non-<c>null</c>,
    /// it is written to the persisted column. <c>null</c> leaves the column unchanged, preserving any
    /// previously stored original fire time. When the column is not available, this value is ignored.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task UpdateMisfiredTrigger(
        ConnectionAndTransactionHolder conn,
        IOperableTrigger trigger,
        string newState,
        DateTimeOffset? misfireOriginalFireTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the EXECUTION_GROUP column is available, set after probing.
    /// </summary>
    bool HasExecutionGroupColumn { get; }

    /// <summary>
    /// Probes whether the EXECUTION_GROUP column exists in the triggers table.
    /// Sets <see cref="HasExecutionGroupColumn"/>.
    /// </summary>
    Task<bool> SupportsExecutionGroupColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the execution group stored on a trigger's row: <see langword="null" /> when it has none,
    /// when the trigger is gone, or when <see cref="HasExecutionGroupColumn" /> is <see langword="false" />.
    /// </summary>
    /// <remarks>
    /// What cluster recovery gives a recovery trigger, so the replay is limited as the firing was (#4081).
    /// 3.x writes no group to FIRED_TRIGGERS, so it is read from the original trigger, as its job data
    /// map is.
    /// </remarks>
    Task<string?> SelectTriggerExecutionGroup(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the one execution group every trigger of the job carries, from the triggers'
    /// <c>EXECUTION_GROUP</c> column: <see langword="null" /> when the job has no triggers, when one of
    /// them carries no group or another group, or when <see cref="HasExecutionGroupColumn" /> is
    /// <see langword="false" />.
    /// </summary>
    /// <remarks>
    /// What a manual firing counts against (#4092). Each value is taken as
    /// <see cref="IDriverDelegate.SelectTrigger" /> gives it to the trigger it loads, and the values compare
    /// ordinally rather than by the database's collation, so the answer is the one loading every trigger of
    /// the job gave, at the cost of one statement (#4167).
    /// </remarks>
    /// <param name="conn">The DB connection.</param>
    /// <param name="jobKey">The job whose triggers to read.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task<string?> SelectSharedExecutionGroup(
        ConnectionAndTransactionHolder conn,
        JobKey jobKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the next triggers to acquire, filtering by execution group constraints.
    /// </summary>
    /// <param name="conn">The DB connection.</param>
    /// <param name="noLaterThan">Upper bound for next fire time.</param>
    /// <param name="noEarlierThan">Lower bound for next fire time (typically misfire time).</param>
    /// <param name="maxCount">Maximum number of triggers to return.</param>
    /// <param name="executionLimits">Execution group available slots (mutable working copy).</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    Task<List<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        DateTimeOffset noEarlierThan,
        int maxCount,
        Dictionary<string, int?> executionLimits,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the PREFERRED_NODE column is available, set after probing.
    /// </summary>
    bool HasPreferredNodeColumn { get; }

    /// <summary>
    /// Probes whether the PREFERRED_NODE column exists in the triggers table.
    /// Sets <see cref="HasPreferredNodeColumn"/>.
    /// </summary>
    Task<bool> SupportsPreferredNodeColumn(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies the triggers table is reachable by querying a column that always exists.
    /// Unlike the <c>Supports*Column</c> probes, this does NOT swallow exceptions — a failure
    /// means the table/connection is unavailable (transient), which the caller must distinguish
    /// from a genuinely missing optional column so it does not permanently disable the feature.
    /// </summary>
    Task VerifyTriggersTableReachable(
        ConnectionAndTransactionHolder conn,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the PREFERRED_NODE and PREFERRED_NODE_AUTO columns for a trigger
    /// (used during auto-pin on first fire).
    /// </summary>
    Task UpdateTriggerPreferredNode(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string? preferredNode,
        bool preferredNodeAuto,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the preferred node columns for a trigger only when they still hold the expected
    /// values (compare-and-swap). Used by the auto-pin claim/steal in TriggerFired so a
    /// concurrent re-pin or clear (e.g. via UpdateTriggerDetails between acquisition and
    /// firing) wins over the claim instead of being clobbered by it.
    /// </summary>
    /// <returns>Number of rows updated: 1 when the claim succeeded, 0 when the value changed concurrently.</returns>
    Task<int> UpdateTriggerPreferredNodeConditional(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        string preferredNode,
        bool preferredNodeAuto,
        string expectedPreferredNode,
        bool expectedPreferredNodeAuto,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases all auto-claimed pins belonging to a dead node back to the given value
    /// (batch UPDATE). Explicit pins are left untouched. Used during ClusterRecover to
    /// implement sticky failover.
    /// </summary>
    Task<int> RepinTriggersFromDeadNode(
        ConnectionAndTransactionHolder conn,
        string oldPreferredNode,
        string newPreferredNode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Selects the next triggers to acquire, with optional execution group and preferred node support.
    /// When instanceId is non-null, the query filters triggers at the SQL level so only triggers
    /// this node can acquire are returned (no affinity, auto-pin, pinned to this node, or pinned
    /// to a node whose checkin has expired based on liveNodeCutoff).
    /// </summary>
    Task<List<TriggerAcquireResult>> SelectTriggerToAcquire(
        ConnectionAndTransactionHolder conn,
        DateTimeOffset noLaterThan,
        DateTimeOffset noEarlierThan,
        int maxCount,
        Dictionary<string, int?>? executionLimits,
        string? instanceId,
        long liveNodeCutoff,
        CancellationToken cancellationToken = default);
}

public class TriggerAcquireResult
{
    public TriggerAcquireResult(string triggerName, string triggerGroup, string jobType)
        : this(triggerName, triggerGroup, jobType, null)
    {
    }

    public TriggerAcquireResult(string triggerName, string triggerGroup, string jobType, string? executionGroup)
    {
        TriggerName = triggerName;
        TriggerGroup = triggerGroup;
        JobType = jobType;
        ExecutionGroup = executionGroup;
    }

    public string TriggerName { get; }
    public string TriggerGroup { get; }
    public string JobType { get; }
    public string? ExecutionGroup { get; }

    /// <summary>
    /// Whether the trigger's job disallows concurrent execution, as its stored row says, or
    /// <see langword="null" /> when the delegate did not read it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Acquisition takes at most one trigger per such job into a batch. The stored flag is the answer to
    /// ask, because it is what the fire path obeys: it records the job's
    /// <see cref="IJobDetail.ConcurrentExecutionDisallowed" />, which a job configured with
    /// <c>DisallowConcurrentExecution()</c> says without any attribute on its type.
    /// </para>
    /// <para>
    /// Every dialect Quartz ships reads it. A delegate of your own that leaves it <see langword="null" />
    /// is answered from the job type's <see cref="DisallowConcurrentExecutionAttribute" />, which is what
    /// acquisition asked before this property existed.
    /// </para>
    /// </remarks>
    public bool? ConcurrentExecutionDisallowed { get; init; }

    /// <summary>
    /// Whether the row was read and then refused because its execution group had no slot left in the
    /// execution limits it was read under.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A candidate the delegate refuses for its limit is returned flagged rather than dropped, so that
    /// the store can see it. The acquisition statement limits its rows to the count asked for, and a
    /// row dropped after that limit is invisible to the store: it cannot tell a read that came back
    /// short because nothing else is due from one that came back short because the rows it did not see
    /// were refused. A node reading one trigger at a time then read the same refused row every round and
    /// never reached the due rows behind it (#3928). A flagged row is counted as skipped, is never read
    /// back or reserved, and is what the store reads past.
    /// </para>
    /// <para>
    /// Every dialect Quartz ships sets it. A delegate of your own that drops the refused rows instead
    /// keeps working as it did, and a <c>StdAdoDelegate</c> subclass that inspects what its base
    /// returns now sees the refused rows among them, flagged.
    /// </para>
    /// </remarks>
    public bool ExecutionGroupAtLimit { get; init; }
}