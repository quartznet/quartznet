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

namespace Quartz.Dashboard.Services;

/// <summary>
/// The data source behind the dashboard's pages: either the schedulers in this process or a Quartz HTTP
/// API somewhere else.
/// </summary>
/// <remarks>
/// <para>
/// This is the dashboard's own projection of the HTTP API, not the wire contract itself — it is shaped
/// for the pages that read it, and it is public so that an application can replace it. It speaks Quartz's
/// vocabulary throughout: <see cref="TriggerState" /> and <see cref="SchedulerStatus" /> rather than
/// strings, <see cref="JobKeyDto" /> and <see cref="TriggerKeyDto" /> rather than loose group/name pairs,
/// <see cref="PagedQuery" />'s <c>Skip</c>/<c>Take</c> with <see cref="PagedResult{T}" /> rather than
/// a paging model of its own, and <see cref="ITrigger" />, <see cref="ICalendar" /> and
/// <see cref="JobDataMap" /> rather than JSON.
/// </para>
/// <para>
/// The verbs are <see cref="IScheduler" />'s own, spelled the same way: an operation this interface
/// forwards carries the name the scheduler gives it — <see cref="Start" />, <see cref="Interrupt" />,
/// one <see cref="TriggerJob" /> with an optional map, and the <c>Query*</c> family for the paged
/// listings. Only what has no counterpart on <see cref="IScheduler" /> — the scheduler listing, the
/// execution history — names itself.
/// </para>
/// <para>
/// A mutation that can find nothing to act on answers with the scheduler's own <see cref="bool" />:
/// whether it applied. Every such member reports it, because a name shared with
/// <see cref="IScheduler" /> that dropped the answer would read as the same operation and quietly not
/// be one — and a page cannot tell "deleted" from "was already gone" without it.
/// </para>
/// <para>
/// A trigger and a calendar arrive as themselves because Quartz already owns the polymorphism they
/// need: the serializer registry maps each kind to its own serializer, custom kinds an application
/// registered included, and the wire format is that discriminated shape. A DTO family of the
/// dashboard's own would have to be extended for every trigger kind and would still not describe a
/// kind it had never heard of.
/// </para>
/// <para>
/// <b>Missing things.</b> Every member that takes a <c>schedulerName</c> raises
/// <see cref="KeyNotFoundException" /> when no scheduler goes by that name, and the four members that
/// return the thing itself rather than a listing — <see cref="GetScheduler" />,
/// <see cref="GetJobDetail" />, <see cref="GetTrigger" /> and <see cref="GetCalendar" /> — raise it
/// again when the thing is gone. Their return types are non-nullable, so there is no other answer
/// available to them, and the dashboard's error boundary renders that exception as the "not found"
/// page. A replacement that answered <c>null!</c> instead would fault the page with a
/// <see cref="NullReferenceException" /> somewhere further in.
/// </para>
/// <para>
/// <b>Things this data source cannot report.</b> A capability the source does not have is a value,
/// not an exception: <see cref="GetExecutionLimits" /> answers
/// <see cref="ExecutionLimitsDto.CannotReport" /> where the underlying scheduler refuses with
/// <see cref="NotSupportedException" />, because "this source cannot say" and "nothing is limited"
/// are different facts and the overview draws them differently.
/// </para>
/// <para>
/// <b>Additivity.</b> This interface is frozen from 4.0.0-beta.1 in the sense the release promises:
/// a member added to it in 4.x arrives as a default interface member, so an implementation of an
/// application's own keeps compiling. Its default body reports the datum as unavailable the way
/// <see cref="ExecutionLimitsDto.CannotReport" /> does, rather than inventing one.
/// </para>
/// </remarks>
public interface IQuartzApiClient
{
    /// <summary>
    /// Returns every scheduler the container knows about, ordered by name — the registrations included,
    /// so a scheduler nothing has built yet is listed with a null <see cref="SchedulerHeaderDto.Status" />
    /// rather than being invisible.
    /// </summary>
    /// <remarks>
    /// Nothing is created by asking. That is why the listing is the registrations rather than the
    /// repository: an operator enumerating tenants must not start every one of them.
    /// </remarks>
    ValueTask<List<SchedulerHeaderDto>> GetSchedulers(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one scheduler with the metadata it was built with. Only a scheduler that exists can
    /// answer; a registration nothing has built is reported by <see cref="GetSchedulers" /> and has no
    /// detail to read.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No scheduler goes by <paramref name="schedulerName" />.</exception>
    ValueTask<SchedulerDetailDto> GetScheduler(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the scheduler, so its triggers begin firing.
    /// </summary>
    ValueTask Start(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the scheduler in standby: it keeps its state and stops firing until it is started again.
    /// </summary>
    ValueTask Standby(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Shuts the scheduler down, waiting for the jobs in flight. A scheduler that has shut down cannot
    /// be started again.
    /// </summary>
    ValueTask Shutdown(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses every trigger group, so nothing fires until <see cref="ResumeAll" />.
    /// </summary>
    ValueTask PauseAll(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes every trigger group, applying each trigger's misfire instruction to what it missed.
    /// </summary>
    ValueTask ResumeAll(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of jobs, ordered by group and then name. The page always reports
    /// <see cref="PagedResult{T}.HasMore" /> and, because the dashboard asks for it, a
    /// <see cref="PagedResult{T}.TotalCount" />.
    /// </summary>
    ValueTask<PagedResult<JobKeyDto>> QueryJobs(string schedulerName, DashboardJobQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of job groups, ordered by name, each carrying whether it is paused.
    /// </summary>
    ValueTask<PagedResult<JobGroupDto>> QueryJobGroups(string schedulerName, DashboardGroupQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of trigger groups, ordered by name, each carrying whether it is paused.
    /// </summary>
    ValueTask<PagedResult<TriggerGroupDto>> QueryTriggerGroups(string schedulerName, DashboardGroupQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the job's definition — its type, its durability and its data map.
    /// </summary>
    /// <exception cref="KeyNotFoundException">
    /// No scheduler goes by <paramref name="schedulerName" />, or it holds no job under
    /// <paramref name="jobKey" />.
    /// </exception>
    ValueTask<JobDetailDto> GetJobDetail(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns every trigger scheduled against the job, which is a short list rather than a page: a job
    /// has as many triggers as somebody wrote for it.
    /// </summary>
    ValueTask<List<TriggerHeaderDto>> GetTriggersOfJob(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of firings — by default the ones that are running — ordered by trigger group,
    /// then trigger name, then fire instance id. With a persistent job store this covers the whole
    /// cluster, so a firing owned by another node is listed too, marked with that node's
    /// <see cref="FireInstanceDto.SchedulerInstanceId" />.
    /// </summary>
    ValueTask<PagedResult<FireInstanceDto>> QueryFireInstances(string schedulerName, DashboardFireInstanceQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the scheduler's cluster nodes, the node that answered first. A scheduler that is not
    /// clustered answers with the one node it is, with no check-in times.
    /// </summary>
    /// <remarks>
    /// Joins to <see cref="QueryFireInstances" /> on <see cref="FireInstanceDto.SchedulerInstanceId" />,
    /// which is how the Cluster page counts what each node is running.
    /// </remarks>
    ValueTask<List<ClusterNodeDto>> QueryClusterNodes(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses the job. Returns <see langword="true" /> when the job existed and was paused,
    /// <see langword="false" /> when there was nothing to pause.
    /// </summary>
    ValueTask<bool> PauseJob(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes the job. Returns <see langword="true" /> when the job existed and was resumed,
    /// <see langword="false" /> when there was nothing to resume.
    /// </summary>
    ValueTask<bool> ResumeJob(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Triggers the job once, with <paramref name="jobDataMap" /> merged over the job's own data for
    /// that one firing when a map is given.
    /// </summary>
    /// <remarks>
    /// One method with an optional map, exactly as <see cref="IScheduler.TriggerJob" /> is: firing a job
    /// with data and firing it without are the same operation, and the pair of methods this replaces made
    /// them look like two.
    /// </remarks>
    ValueTask TriggerJob(string schedulerName, JobKeyDto jobKey, JobDataMap? jobDataMap = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Interrupts every execution of the job: on the server's node, and, with a clustered persistent
    /// store, on every other node, by recording a request that node acts on after its next check-in.
    /// Returns <see langword="true" /> when at least one execution was asked to stop,
    /// <see langword="false" /> when the job was not running.
    /// </summary>
    /// <remarks>
    /// A job that does not watch its cancellation token runs to completion regardless, so the flag says
    /// the interrupt was delivered or requested rather than that the work stopped.
    /// </remarks>
    ValueTask<bool> Interrupt(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Interrupts one execution, named by its fire instance id. Returns <see langword="true" /> when
    /// that execution was found and asked to stop, <see langword="false" /> when it had already
    /// finished, or belongs to another node of a store that is not clustered.
    /// </summary>
    /// <remarks>
    /// The single-execution form of <see cref="Interrupt" />, which interrupts every execution of the
    /// job. With a clustered persistent store, a firing owned by another node gets a request that node
    /// acts on after its next check-in; otherwise it is interrupted by asking that node.
    /// </remarks>
    ValueTask<bool> InterruptFireInstance(string schedulerName, string fireInstanceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the job and every trigger that fires it. Returns <see langword="true" /> when the job
    /// existed and was deleted, <see langword="false" /> when there was nothing to delete.
    /// </summary>
    ValueTask<bool> DeleteJob(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a job with no trigger, for one that is triggered by hand or scheduled later.
    /// </summary>
    ValueTask AddJob(string schedulerName, AddJobRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of triggers, ordered by group and then name, each carrying its state and
    /// execution group.
    /// </summary>
    ValueTask<PagedResult<TriggerHeaderDto>> QueryTriggers(string schedulerName, DashboardTriggerQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the trigger itself — a <see cref="ICronTrigger" />, <see cref="ISimpleTrigger" /> or
    /// whichever kind it is, including one an application registered its own serializer for.
    /// </summary>
    /// <exception cref="KeyNotFoundException">
    /// No scheduler goes by <paramref name="schedulerName" />, or it holds no trigger under
    /// <paramref name="triggerKey" />.
    /// </exception>
    ValueTask<ITrigger> GetTrigger(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the trigger's state, which is <see cref="TriggerState.None" /> when there is no such
    /// trigger — the one read here that answers rather than raising.
    /// </summary>
    ValueTask<TriggerState> GetTriggerState(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses the trigger. Returns <see langword="true" /> when the trigger existed and was moved
    /// into the paused state, <see langword="false" /> when there was nothing to pause.
    /// </summary>
    ValueTask<bool> PauseTrigger(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes the trigger. Returns <see langword="true" /> when the trigger existed in a paused
    /// state and was resumed, <see langword="false" /> when there was nothing to resume.
    /// </summary>
    ValueTask<bool> ResumeTrigger(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resets the trigger from the error state. Returns <see langword="true" /> when the trigger
    /// existed in the error state and was reset, <see langword="false" /> otherwise.
    /// </summary>
    ValueTask<bool> ResetTriggerFromErrorState(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Schedules a trigger, together with the job it fires when the request carries one.
    /// </summary>
    ValueTask ScheduleJob(string schedulerName, ScheduleJobRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the trigger, and the job it fired if that job is not durable and has no triggers left.
    /// Returns <see langword="true" /> when the trigger existed and was removed,
    /// <see langword="false" /> when there was nothing to remove.
    /// </summary>
    ValueTask<bool> UnscheduleJob(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the trigger with the one in the request, keeping the job it fires.
    /// </summary>
    ValueTask RescheduleJob(string schedulerName, TriggerKeyDto triggerKey, RescheduleRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the names of every calendar the scheduler holds — a short list rather than a page.
    /// </summary>
    ValueTask<List<string>> GetCalendarNames(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the calendar itself, of whichever kind it is.
    /// </summary>
    /// <exception cref="KeyNotFoundException">
    /// No scheduler goes by <paramref name="schedulerName" />, or it holds no calendar named
    /// <paramref name="calendarName" />.
    /// </exception>
    ValueTask<ICalendar> GetCalendar(string schedulerName, string calendarName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a calendar under a name, which triggers refer to in order to exclude times from firing.
    /// </summary>
    ValueTask AddCalendar(string schedulerName, AddCalendarRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the calendar. Returns <see langword="true" /> when it existed and was deleted,
    /// <see langword="false" /> when there was nothing to delete.
    /// </summary>
    ValueTask<bool> DeleteCalendar(string schedulerName, string calendarName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one page of execution history, newest first.
    /// </summary>
    /// <remarks>
    /// The history is <see cref="IDashboardHistoryStore" />'s, and that store always answers: a store
    /// holding nothing returns an empty page, which is what "no executions recorded" is. This used to be
    /// nullable because the deleted remote client turned a 404 into "no history at all", and nothing
    /// in this process has ever had that answer to give.
    /// </remarks>
    ValueTask<PagedResult<DashboardHistoryEntry>> QueryExecutions(DashboardHistoryQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns one execution, its captured <see cref="DashboardHistoryEntry.Log" /> included, or
    /// <see langword="null" /> when the scheduler has no row by that <see cref="DashboardHistoryEntry.EntryId" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the execution-detail page reads. A source that cannot reach the history at all raises
    /// <see cref="NotSupportedException" />, as <see cref="QueryExecutions" /> does for it.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.3. The default reads the scheduler's whole history through
    /// <see cref="QueryExecutions" /> and picks the row out, so an implementation of an application's own
    /// answers truthfully without declaring it — with whatever log its listing carries.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler the execution belongs to.</param>
    /// <param name="entryId">The row's <see cref="DashboardHistoryEntry.EntryId" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    async ValueTask<DashboardHistoryEntry?> GetExecution(string schedulerName, string entryId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schedulerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);

        PagedResult<DashboardHistoryEntry> all = await QueryExecutions(
            new DashboardHistoryQuery { SchedulerName = schedulerName, Take = PagedQuery.All },
            cancellationToken).ConfigureAwait(false);

        foreach (DashboardHistoryEntry entry in all.Items)
        {
            if (string.Equals(entry.EntryId, entryId, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns one page of the triggers that missed a firing, newest first.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="QueryExecutions" path="/remarks" />
    /// </remarks>
    ValueTask<PagedResult<DashboardMisfireEntry>> QueryMisfires(DashboardMisfireQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the misfires the scheduler has recorded since <paramref name="since" />.
    /// </summary>
    /// <remarks>
    /// A count rather than a page, because the overview's tile asks "how bad is it right now" and a
    /// store keeping its history in a database can answer that without loading rows it would discard.
    /// </remarks>
    ValueTask<int> CountMisfires(string schedulerName, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the execution limits the scheduler is running with, or
    /// <see cref="ExecutionLimitsDto.CannotReport" /> when this data source cannot say.
    /// </summary>
    /// <remarks>
    /// Never <see langword="null" />: a scheduler with nothing limited answers with an empty
    /// <see cref="ExecutionLimitsDto.Limits" />, which is a different fact from a scheduler that cannot
    /// report limits at all, and the overview says which of the two it is looking at.
    /// </remarks>
    ValueTask<ExecutionLimitsDto> GetExecutionLimits(string schedulerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="PauseTrigger" />, recording why and who asked, as <see cref="IScheduler.PauseTriggerWith" /> does.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default drops the details and calls
    /// <see cref="PauseTrigger" />, so an implementation of an application's own still pauses.
    /// </remarks>
    ValueTask<bool> PauseTriggerWith(string schedulerName, TriggerKeyDto triggerKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        return PauseTrigger(schedulerName, triggerKey, cancellationToken);
    }

    /// <summary>
    /// <see cref="PauseJob" />, recording why and who asked, as <see cref="IScheduler.PauseJobWith" /> does.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default drops the details and calls
    /// <see cref="PauseJob" />.
    /// </remarks>
    ValueTask<bool> PauseJobWith(string schedulerName, JobKeyDto jobKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        return PauseJob(schedulerName, jobKey, cancellationToken);
    }

    /// <summary>
    /// <see cref="PauseAll" />, recording why and who asked, as <see cref="IScheduler.PauseAllWith" /> does.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default drops the details and calls
    /// <see cref="PauseAll" />.
    /// </remarks>
    ValueTask PauseAllWith(string schedulerName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        return PauseAll(schedulerName, cancellationToken);
    }

    /// <summary>
    /// Why the trigger is paused, who asked and when, or <see langword="null" /> when it is not paused or
    /// its pause recorded nothing — what <see cref="IScheduler.GetTriggerPause" /> answers.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3, whose default reports the datum as unavailable:
    /// <see langword="null" />.
    /// </remarks>
    ValueTask<PauseInfo?> GetTriggerPause(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default)
    {
        return new ValueTask<PauseInfo?>((PauseInfo?) null);
    }

    /// <summary>
    /// Why the trigger group is paused, who asked and when, or <see langword="null" /> when it is not paused
    /// or its pause recorded nothing — what <see cref="IScheduler.GetTriggerGroupPause" /> answers.
    /// </summary>
    /// <remarks>
    /// What Trigger Detail's diagnosis says of a paused trigger group. A default interface member, added in 4.9,
    /// whose default reports the datum as unavailable: <see langword="null" />, as <see cref="GetJobGroupPause" />'s
    /// does.
    /// </remarks>
    ValueTask<PauseInfo?> GetTriggerGroupPause(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        return new ValueTask<PauseInfo?>((PauseInfo?) null);
    }

    /// <summary>
    /// Why the job group is paused, who asked and when, or <see langword="null" /> when it is not paused
    /// or its pause recorded nothing — what <see cref="IScheduler.GetJobGroupPause" /> answers.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3, whose default reports the datum as unavailable:
    /// <see langword="null" />.
    /// </remarks>
    ValueTask<PauseInfo?> GetJobGroupPause(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        return new ValueTask<PauseInfo?>((PauseInfo?) null);
    }

    /// <summary>
    /// Whether the scheduler's start-up declarations name the trigger and store it again at its next start, so a
    /// reschedule or an edit made since lasts until then; <see langword="null" /> when the source cannot say.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="true" /> for a trigger an <c>AddTrigger</c> or <c>ScheduleJob</c> registration, or a
    /// scheduling file, declares with <see cref="SchedulingOptions.OverwriteExistingData" /> on, the default, and for
    /// any declared trigger in a store that keeps nothing across starts. <see langword="false" /> for one added at
    /// run time, from the dashboard among others, and for one whose declaration does not store over a stored copy.
    /// A store window, a host or agent older than 4.9, and a scheduler the container did not build cannot say.
    /// </para>
    /// <para>
    /// What Trigger Detail's editors warn with. A default interface member, added in 4.9, whose default reports the
    /// datum as unavailable: <see langword="null" />.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the trigger.</param>
    /// <param name="triggerKey">The trigger to ask about.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<bool?> IsTriggerDeclaredAtStartup(string schedulerName, TriggerKeyDto triggerKey, CancellationToken cancellationToken = default)
    {
        return new ValueTask<bool?>((bool?) null);
    }

    /// <summary>
    /// Edits the trigger in place, as <see cref="IScheduler.UpdateTriggerDetails" /> does: only what
    /// <paramref name="update" /> names changes, and the fire times and the state are kept. Returns
    /// <see langword="true" /> when the trigger existed and was updated, <see langword="false" /> when
    /// there was nothing to update.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Trigger Detail page's editor saves through. A refusal by the scheduler — a calendar it
    /// does not hold, a misfire instruction of another family, an overlap policy for a trigger type that
    /// cannot carry one — arrives as the exception the scheduler raised, and the page shows its message
    /// beside the fields.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.3. The default reports the operation as unavailable with
    /// <see cref="NotSupportedException" />: nothing else on this interface edits a trigger without
    /// replacing it, so it cannot be built out of the other members, and the page disables its editor
    /// with the reason rather than pretending.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the trigger.</param>
    /// <param name="triggerKey">The trigger to edit.</param>
    /// <param name="update">What to change. See <see cref="TriggerDetailsUpdate" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<bool> UpdateTriggerDetails(string schedulerName, TriggerKeyDto triggerKey, TriggerDetailsUpdate update, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<bool>(new NotSupportedException(
            "This dashboard's data source cannot edit a trigger in place: its IQuartzApiClient does not implement UpdateTriggerDetails."));
    }

    /// <summary>
    /// Pauses every trigger in <paramref name="triggerKeys" />, as <see cref="IScheduler.PauseTriggers" />
    /// does, and answers with the keys it paused. A key that names no trigger, or one already paused,
    /// is absent from the answer.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default calls <see cref="PauseTrigger" /> once per
    /// key, which is the same answer in as many calls as there are keys.
    /// </remarks>
    async ValueTask<List<TriggerKeyDto>> PauseTriggers(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);

        List<TriggerKeyDto> paused = [];
        foreach (TriggerKeyDto triggerKey in triggerKeys)
        {
            if (await PauseTrigger(schedulerName, triggerKey, cancellationToken).ConfigureAwait(false))
            {
                paused.Add(triggerKey);
            }
        }

        return paused;
    }

    /// <summary>
    /// <see cref="PauseTriggers" />, recording why and who asked on each trigger it pauses, as
    /// <see cref="IScheduler.PauseTriggersWith" /> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page's <em>Pause selected</em> makes: one call for the selection, whatever the
    /// prompt was told.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.4. Details that say nothing go to <see cref="PauseTriggers" />.
    /// Otherwise the default calls <see cref="PauseTriggerWith" /> once per key, so an implementation
    /// written against 4.3 still records the reason.
    /// </para>
    /// </remarks>
    async ValueTask<List<TriggerKeyDto>> PauseTriggersWith(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);

        if (PauseDetails.SaysNothing(details))
        {
            return await PauseTriggers(schedulerName, triggerKeys, cancellationToken).ConfigureAwait(false);
        }

        List<TriggerKeyDto> paused = [];
        foreach (TriggerKeyDto triggerKey in triggerKeys)
        {
            if (await PauseTriggerWith(schedulerName, triggerKey, details, cancellationToken).ConfigureAwait(false))
            {
                paused.Add(triggerKey);
            }
        }

        return paused;
    }

    /// <summary>
    /// Pauses every job in <paramref name="jobKeys" />, recording why and who asked on each trigger it
    /// pauses, as <see cref="IScheduler.PauseJobsWith" /> does, and answers with the keys that named a job.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.4. The default calls <see cref="PauseJob" /> once per key
    /// when the details say nothing, and <see cref="PauseJobWith" /> otherwise.
    /// </remarks>
    async ValueTask<List<JobKeyDto>> PauseJobsWith(string schedulerName, IReadOnlyCollection<JobKeyDto> jobKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);

        bool saysNothing = PauseDetails.SaysNothing(details);
        List<JobKeyDto> paused = [];
        foreach (JobKeyDto jobKey in jobKeys)
        {
            bool applied = saysNothing
                ? await PauseJob(schedulerName, jobKey, cancellationToken).ConfigureAwait(false)
                : await PauseJobWith(schedulerName, jobKey, details, cancellationToken).ConfigureAwait(false);

            if (applied)
            {
                paused.Add(jobKey);
            }
        }

        return paused;
    }

    /// <summary>
    /// Resumes every trigger in <paramref name="triggerKeys" />, as <see cref="IScheduler.ResumeTriggers" />
    /// does, and answers with the keys it resumed. A key that names no trigger, or one that was not
    /// paused, is absent from the answer.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default calls <see cref="ResumeTrigger" /> once per
    /// key.
    /// </remarks>
    async ValueTask<List<TriggerKeyDto>> ResumeTriggers(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);

        List<TriggerKeyDto> resumed = [];
        foreach (TriggerKeyDto triggerKey in triggerKeys)
        {
            if (await ResumeTrigger(schedulerName, triggerKey, cancellationToken).ConfigureAwait(false))
            {
                resumed.Add(triggerKey);
            }
        }

        return resumed;
    }

    /// <summary>
    /// Removes every trigger in <paramref name="triggerKeys" />, as <see cref="IScheduler.UnscheduleJobs(IReadOnlyCollection{TriggerKey}, CancellationToken)" />
    /// does, and answers with the keys it removed. A key that names no trigger is absent from the answer.
    /// </summary>
    /// <remarks>
    /// A default interface member, added in 4.3. The default calls <see cref="UnscheduleJob" /> once per
    /// key.
    /// </remarks>
    async ValueTask<List<TriggerKeyDto>> UnscheduleJobs(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKeys);

        List<TriggerKeyDto> unscheduled = [];
        foreach (TriggerKeyDto triggerKey in triggerKeys)
        {
            if (await UnscheduleJob(schedulerName, triggerKey, cancellationToken).ConfigureAwait(false))
            {
                unscheduled.Add(triggerKey);
            }
        }

        return unscheduled;
    }

    /// <summary>
    /// Schedules one firing of the trigger's job for each slot the trigger had in
    /// [<paramref name="from" />, <paramref name="until" />), as
    /// <see cref="SchedulerBackfillExtensions.Backfill" /> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Trigger Detail page's <em>Backfill…</em> dialog submits. A refusal — a range that is empty or
    /// ends after now, more slots than <see cref="BackfillOptions.MaxSlots" /> — arrives as the
    /// <see cref="ArgumentException" /> the extension raised, and the dialog shows its message.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.3. The default reports the operation as unavailable with
    /// <see cref="NotSupportedException" />, and the page disables the button with the reason.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the trigger.</param>
    /// <param name="triggerKey">The trigger whose schedule to backfill.</param>
    /// <param name="from">The start of the range, included.</param>
    /// <param name="until">
    /// The end of the range, excluded: the extension's <c>to</c>, named so that no .NET language reads it as a
    /// keyword.
    /// </param>
    /// <param name="options">How many slots may be scheduled, their spacing and their execution group.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<BackfillResult> Backfill(
        string schedulerName,
        TriggerKeyDto triggerKey,
        DateTimeOffset from,
        DateTimeOffset until,
        BackfillOptions options = default,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<BackfillResult>(new NotSupportedException(
            "This dashboard's data source cannot backfill a trigger: its IQuartzApiClient does not implement Backfill."));
    }

    /// <summary>
    /// How the job's runs have gone — its last run, last success and failure, and how many occurrences in a
    /// row have failed — or <see langword="null" /> when no run of it has been recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Job Detail page's status panel reads, from the scheduler's execution history as
    /// <see cref="Extensibility.IExecutionHistoryStore.GetJobRunStatus" /> answers it. A history that keeps
    /// no per-job status raises <see cref="NotSupportedException" />, and the page leaves the panel out.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.4. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler the job belongs to.</param>
    /// <param name="jobKey">The job.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<JobRunStatus?> GetJobRunStatus(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<JobRunStatus?>(new NotSupportedException(
            "This dashboard's data source cannot read a job's run status: its IQuartzApiClient does not implement GetJobRunStatus."));
    }

    /// <summary>
    /// The run statuses of <paramref name="jobKeys" />, by job group and then name. A job with no recorded
    /// run is absent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Jobs page reads, once per page, for its last-run, last-success and failing columns. A
    /// history that keeps no per-job status raises <see cref="NotSupportedException" />, and the page leaves
    /// the columns out.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.4. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler the jobs belong to.</param>
    /// <param name="jobKeys">The jobs.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<List<JobRunStatus>> GetJobRunStatuses(string schedulerName, IReadOnlyCollection<JobKeyDto> jobKeys, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<List<JobRunStatus>>(new NotSupportedException(
            "This dashboard's data source cannot read jobs' run statuses: its IQuartzApiClient does not implement GetJobRunStatuses."));
    }

    /// <summary>
    /// One page of the scheduler's per-job run statuses, by job group and then name, as
    /// <see cref="Extensibility.IExecutionHistoryStore.QueryJobRunStatuses" /> answers it: narrowed to some jobs,
    /// or to the failing ones with <see cref="JobRunStatusQuery.Failing" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Overview's <em>Needs attention</em> reads, with <see cref="JobRunStatusQuery.Failing" /> set, for
    /// the jobs failing in a row. <see cref="JobRunStatusQuery.SchedulerName" /> is the scheduler's key, as every
    /// page spells it. A history that keeps no per-job status raises <see cref="NotSupportedException" />, and the
    /// panel leaves the part out. Over HTTP and through an agent it is the <c>…/history/job-status</c> route.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.9. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />, as <see cref="GetJobRunStatus" />'s does.
    /// </para>
    /// </remarks>
    /// <param name="query">Which statuses to return, and how many.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<PagedResult<JobRunStatus>> QueryJobRunStatuses(JobRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<PagedResult<JobRunStatus>>(new NotSupportedException(
            "This dashboard's data source cannot list jobs' run statuses: its IQuartzApiClient does not implement QueryJobRunStatuses."));
    }

    /// <summary>
    /// Which of the scheduler's jobs need attention, and why, as
    /// <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> answers it: failing, a trigger in <c>ERROR</c>, or no
    /// success within the job's window. Gravest first, then by group and name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Overview's <em>Needs attention</em> reads for every job, the Job Detail page's <em>Health</em> panel for
    /// its job, and the Jobs page for its page of jobs, with <see cref="JobHealthQuery.IncludeHealthy" />. Over HTTP and
    /// through an agent it is the <c>…/jobs/health</c> routes, answered by the host. A history that keeps no per-job
    /// status, or a host older than 4.10, raises <see cref="NotSupportedException" />: the Overview falls back to the
    /// failing jobs from <see cref="QueryJobRunStatuses" />, and the other pages leave the part out.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.10. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler's key, as every page spells it.</param>
    /// <param name="query">Which jobs to answer for, and whether the healthy are answered too.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<List<JobHealth>> GetJobHealth(string schedulerName, JobHealthQuery query, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<List<JobHealth>>(new NotSupportedException(
            "This dashboard's data source cannot say which jobs need attention: its IQuartzApiClient does not implement GetJobHealth."));
    }

    /// <summary>
    /// One page of the scheduler's per-trigger run statuses — each trigger's last run, and how many of its
    /// occurrences in a row have failed — by trigger group and then name, as
    /// <see cref="Extensibility.IExecutionHistoryStore.QueryTriggerRunStatuses" /> answers it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page reads, once per page and per refresh, naming the page's triggers in
    /// <see cref="TriggerRunStatusQuery.Triggers" />, for its last-run column. A trigger with no recorded run is
    /// absent. A history that keeps no per-trigger status, or a host older than 4.9, raises
    /// <see cref="NotSupportedException" />, and the page leaves the column out.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.9. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="query">Which statuses to return, and how many.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<PagedResult<TriggerRunStatus>> QueryTriggerRunStatuses(TriggerRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<PagedResult<TriggerRunStatus>>(new NotSupportedException(
            "This dashboard's data source cannot read triggers' run statuses: its IQuartzApiClient does not implement QueryTriggerRunStatuses."));
    }

    /// <summary>
    /// The scheduler's runs, counted by result and timed in buckets of fire time, as
    /// <see cref="Extensibility.IExecutionHistoryStore.QueryExecutionStatistics" /> answers it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the History and Job Detail pages chart. A source that cannot count raises
    /// <see cref="NotSupportedException" />, and the pages leave the chart out.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.4. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="query">Which runs to count, and the bucket size.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<ExecutionStatistics> QueryExecutionStatistics(ExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<ExecutionStatistics>(new NotSupportedException(
            "This dashboard's data source cannot count runs over time: its IQuartzApiClient does not implement QueryExecutionStatistics."));
    }

    /// <summary>
    /// The scheduler's jobs ranked by their runs, as
    /// <see cref="Extensibility.IExecutionHistoryStore.QueryJobExecutionStatistics" /> answers it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the History page's <em>By job</em> panel reads, while it is open. A source that cannot rank, a host
    /// older than 4.11 included, raises <see cref="NotSupportedException" />, and the panel says so in place of the
    /// table.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.11. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />.
    /// </para>
    /// </remarks>
    /// <param name="query">Which runs to count, what puts a job first, and how many jobs to answer with.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<JobExecutionStatistics> QueryJobExecutionStatistics(JobExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<JobExecutionStatistics>(new NotSupportedException(
            "This dashboard's data source cannot rank jobs by their runs: its IQuartzApiClient does not implement QueryJobExecutionStatistics."));
    }

    /// <summary>
    /// The trigger's next <paramref name="count" /> fire times, in UTC and earliest first, as
    /// <see cref="SchedulerFireTimesExtensions.GetUpcomingFireTimes" /> answers them: from its next fire time,
    /// in its own time zone, less what its calendar excludes and up to its end time. Empty for a trigger that
    /// does not fire again, and only the next for a simple trigger that measures its interval from completion.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What every Trigger Detail page's <em>Upcoming fires</em> panel reads.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.7. The default reads the trigger through <see cref="GetTrigger" />
    /// and the calendar it names through <see cref="GetCalendar" />, and computes from them, so an
    /// implementation of an application's own answers truthfully without declaring it.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the trigger.</param>
    /// <param name="triggerKey">The trigger.</param>
    /// <param name="count">How many fire times to answer at most, from 1 to 100.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="KeyNotFoundException">
    /// No scheduler goes by <paramref name="schedulerName" />, or it holds no trigger under
    /// <paramref name="triggerKey" />.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count" /> is less than 1 or more than 100.</exception>
    async ValueTask<List<DateTimeOffset>> GetUpcomingFireTimes(string schedulerName, TriggerKeyDto triggerKey, int count, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerKey);
        UpcomingFireTimes.CheckCount(count);

        ITrigger trigger = await GetTrigger(schedulerName, triggerKey, cancellationToken).ConfigureAwait(false);
        ICalendar? calendar = UpcomingFireTimes.CalendarNameOf(trigger) is { } calendarName
            ? await GetCalendar(schedulerName, calendarName, cancellationToken).ConfigureAwait(false)
            : null;

        return UpcomingFireTimes.Compute(trigger, calendar, count);
    }

    /// <summary>
    /// The lines a running firing has logged after a cursor, read from the process running it, or the state that
    /// says why there are none to read: <see cref="FireInstanceLogStatus" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What Currently Executing's <em>Show log</em> polls, every two seconds while its dialog is open. The lines are
    /// the ones <c>UseExecutionLogCapture()</c> keeps, which Execution Detail shows once the run ends. Over HTTP and
    /// through an agent it is the <c>…/jobs/fire-instances/{fireInstanceId}/log</c> route; a store window answers
    /// <see cref="FireInstanceLogStatus.Unreachable" />, and a cluster of targets asks the member fronting
    /// <see cref="DashboardFireInstanceLogQuery.SchedulerInstanceId" /> alone.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.9. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />, and Currently Executing's <em>Show log</em> says so.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler the firing belongs to.</param>
    /// <param name="query">The firing, the cursor, the node running it and the page size.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ArgumentException"><see cref="DashboardFireInstanceLogQuery.After" /> is negative, or <see cref="DashboardFireInstanceLogQuery.Take" /> is not from 1 to 1000.</exception>
    ValueTask<FireInstanceLogDto> GetFireInstanceLog(
        string schedulerName,
        DashboardFireInstanceLogQuery query,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<FireInstanceLogDto>(new NotSupportedException(
            "This dashboard's data source cannot read a running firing's log: its IQuartzApiClient does not implement GetFireInstanceLog."));
    }

    /// <summary>
    /// Every fire of every trigger in [<see cref="DashboardUpcomingFiresQuery.From" />,
    /// <see cref="DashboardUpcomingFiresQuery.To" />), earliest first, computed where the scheduler's triggers are
    /// stored, with calendars applied. At most <see cref="DashboardUpcomingFiresQuery.Take" /> fires, and a window of
    /// at most 7 days within the next 30.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Agenda page reads, once per load, change or <em>Refresh</em>. Every trigger due before the window
    /// ends is listed, in any state, so a paused trigger's fires are listed with its state. Each trigger's schedule
    /// advances from its next fire time, in its own time zone, less what its calendar excludes. A simple trigger that
    /// measures its interval from completion lists only its next fire. The fires are the schedules' times: no
    /// misfire handling, blocking, execution-group limit or standby is simulated.
    /// </para>
    /// <para>
    /// A window that does not end after now, is longer than 7 days or ends more than 30 days ahead, a
    /// <see cref="DashboardUpcomingFiresQuery.Take" /> outside 1 to 1,000, or more than 10,000 triggers due before
    /// the window ends raises <see cref="ArgumentException" /> with the reason. Over HTTP and through an agent it is
    /// the <c>…/triggers/upcoming-fires</c> route; a host older than 4.9 has none, and the fires are computed in
    /// this process from the triggers and calendars it answers with.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.9. The default reports the datum as unavailable with
    /// <see cref="NotSupportedException" />, and the Agenda says so. It does not compose the answer from
    /// <see cref="GetTrigger" />, which would be a read per trigger.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler whose triggers to list the fires of.</param>
    /// <param name="query">The window, the trigger group filter and the most fires to answer.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="ArgumentException">The query is refused; the message says why.</exception>
    ValueTask<UpcomingFiresDto> QueryUpcomingFires(
        string schedulerName,
        DashboardUpcomingFiresQuery query,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromException<UpcomingFiresDto>(new NotSupportedException(
            "This dashboard's data source cannot list what fires between two times: its IQuartzApiClient does not implement QueryUpcomingFires."));
    }

    /// <summary>
    /// Pauses the job group itself, recording why and who asked, as <see cref="IScheduler.PauseJobGroupsWith" />
    /// does with <see cref="GroupMatcher{TKey}.GroupEquals" />. The pause is the group's: a job added to the
    /// group afterwards is paused too, and <see cref="GetJobGroupPause" /> answers the record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Jobs page's <em>Pause group</em> makes: one call for the group. It is named for one group, as
    /// <see cref="GetJobGroupPause" /> is, where the scheduler's member takes a matcher and is named for the
    /// groups it matches. A group pause always applies, to a group holding no job too, so it answers nothing.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.8. The default reads the group a page at a time through
    /// <see cref="QueryJobs" /> and calls <see cref="PauseJobWith" /> for each job in it, which is what the page
    /// did before 4.8: an implementation of an application's own still pauses every job in the group, but not
    /// the group, so a job added later is not held.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="groupName">The group, matched exactly.</param>
    /// <param name="details">Why, and who asked; <see langword="null" /> for the reasonless pause.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    async ValueTask PauseJobGroupWith(string schedulerName, string groupName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        foreach (JobKeyDto jobKey in await JobsInGroup(schedulerName, groupName, cancellationToken).ConfigureAwait(false))
        {
            await PauseJobWith(schedulerName, jobKey, details, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes the job group itself and every job in it, as <see cref="IScheduler.ResumeJobGroups" /> does
    /// with <see cref="GroupMatcher{TKey}.GroupEquals" />. The group's pause is lifted however it was made: by
    /// <see cref="PauseJobGroupWith" />, by the scheduler's own API or by another dashboard.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Jobs page's <em>Resume group</em> makes: one call for the group.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.8. The default calls <see cref="ResumeJob" /> for each job in the
    /// group, as <see cref="PauseJobGroupWith" />'s default pauses them: the jobs are resumed, and a pause
    /// recorded on the group stays.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="groupName">The group, matched exactly.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    async ValueTask ResumeJobGroup(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        foreach (JobKeyDto jobKey in await JobsInGroup(schedulerName, groupName, cancellationToken).ConfigureAwait(false))
        {
            await ResumeJob(schedulerName, jobKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pauses the trigger group itself, recording why and who asked, as
    /// <see cref="IScheduler.PauseTriggerGroupsWith" /> does with <see cref="GroupMatcher{TKey}.GroupEquals" />.
    /// The pause is the group's: a trigger stored into the group afterwards is paused too.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page's <em>Pause group</em> makes: one call for the group, named as
    /// <see cref="PauseJobGroupWith" /> is.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.8. The default reads the group a page at a time through
    /// <see cref="QueryTriggers" /> and calls <see cref="PauseTriggerWith" /> for each trigger in it, which is
    /// what the page did before 4.8: the triggers are paused, the group is not.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="groupName">The group, matched exactly.</param>
    /// <param name="details">Why, and who asked; <see langword="null" /> for the reasonless pause.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    async ValueTask PauseTriggerGroupWith(string schedulerName, string groupName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        foreach (TriggerKeyDto triggerKey in await TriggersInGroup(schedulerName, groupName, cancellationToken).ConfigureAwait(false))
        {
            await PauseTriggerWith(schedulerName, triggerKey, details, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes the trigger group itself and every trigger in it, as <see cref="IScheduler.ResumeTriggerGroups" />
    /// does with <see cref="GroupMatcher{TKey}.GroupEquals" />. The group's pause is lifted however it was made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page's <em>Resume group</em> makes: one call for the group.
    /// </para>
    /// <para>
    /// A default interface member, added in 4.8. The default calls <see cref="ResumeTrigger" /> for each trigger
    /// in the group: the triggers are resumed, and a pause recorded on the group stays.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="groupName">The group, matched exactly.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    async ValueTask ResumeTriggerGroup(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        foreach (TriggerKeyDto triggerKey in await TriggersInGroup(schedulerName, groupName, cancellationToken).ConfigureAwait(false))
        {
            await ResumeTrigger(schedulerName, triggerKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The jobs in <paramref name="groupName" />, matched exactly, read a page at a time: the listing's group
    /// filter matches every group whose name contains it, and a group larger than one page takes several.
    /// </summary>
    private async ValueTask<List<JobKeyDto>> JobsInGroup(string schedulerName, string groupName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groupName);

        List<JobKeyDto> jobs = [];
        DashboardJobQuery query = new() { GroupContains = groupName, Take = PagedQuery.DefaultTake };
        while (true)
        {
            PagedResult<JobKeyDto> page = await QueryJobs(schedulerName, query, cancellationToken).ConfigureAwait(false);
            foreach (JobKeyDto job in page.Items)
            {
                if (string.Equals(job.Group, groupName, StringComparison.Ordinal))
                {
                    jobs.Add(job);
                }
            }

            if (!page.HasMore || page.Items.Count == 0)
            {
                return jobs;
            }

            query = query with { Skip = query.Skip + page.Items.Count };
        }
    }

    /// <summary>
    /// The triggers in <paramref name="groupName" />, matched exactly, read a page at a time, as
    /// <see cref="JobsInGroup" /> reads the jobs.
    /// </summary>
    private async ValueTask<List<TriggerKeyDto>> TriggersInGroup(string schedulerName, string groupName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groupName);

        List<TriggerKeyDto> triggers = [];
        DashboardTriggerQuery query = new() { GroupContains = groupName, Take = PagedQuery.DefaultTake };
        while (true)
        {
            PagedResult<TriggerHeaderDto> page = await QueryTriggers(schedulerName, query, cancellationToken).ConfigureAwait(false);
            foreach (TriggerHeaderDto trigger in page.Items)
            {
                if (string.Equals(trigger.Group, groupName, StringComparison.Ordinal))
                {
                    triggers.Add(new TriggerKeyDto(trigger.Group, trigger.Name));
                }
            }

            if (!page.HasMore || page.Items.Count == 0)
            {
                return triggers;
            }

            query = query with { Skip = query.Skip + page.Items.Count };
        }
    }
}

/// <summary>
/// One page of a group listing — job groups or trigger groups — optionally narrowed to the groups that
/// are paused or to the ones that are not.
/// </summary>
public sealed record DashboardGroupQuery : PagedQuery
{
    /// <summary>
    /// Limits the result by paused state: <see langword="true" /> for paused groups only,
    /// <see langword="false" /> for unpaused only, <see langword="null" /> for every group.
    /// </summary>
    /// <remarks>
    /// With <see cref="PagedQuery.Take" /> of zero this counts the paused groups, which the unfiltered
    /// listing cannot be made to do: a group can be paused while it holds nothing, and the unfiltered
    /// listing enumerates the groups that hold something.
    /// </remarks>
    public bool? Paused { get; init; }
}

/// <summary>
/// One page of the job listing, optionally narrowed by group name and by job name. The filters combine
/// with AND.
/// </summary>
public sealed record DashboardJobQuery : PagedQuery
{
    /// <summary>
    /// Lists only the jobs whose group name contains this, ignoring case, or every job when null.
    /// </summary>
    public string? GroupContains { get; init; }

    /// <summary>
    /// Lists only the jobs whose name contains this, ignoring case, or every job when null. Added in 4.3.
    /// </summary>
    public string? NameContains { get; init; }
}

/// <summary>
/// One page of the trigger listing, optionally narrowed by group, name, job, calendar, state and next
/// fire time — <see cref="TriggerQuery" />'s filters, which combine with AND.
/// </summary>
public sealed record DashboardTriggerQuery : PagedQuery
{
    /// <summary>
    /// Lists only the triggers whose group name contains this, ignoring case, or every trigger when null.
    /// </summary>
    public string? GroupContains { get; init; }

    /// <summary>
    /// Lists only the triggers in this state, or every state when null.
    /// </summary>
    public TriggerState? State { get; init; }

    /// <summary>
    /// Lists only the triggers whose name contains this, ignoring case, or every trigger when null. Added in 4.3.
    /// </summary>
    public string? NameContains { get; init; }

    /// <summary>
    /// Lists only the triggers of this one job, or every job's when null. Added in 4.3.
    /// </summary>
    public JobKeyDto? Job { get; init; }

    /// <summary>
    /// Lists only the triggers that name this calendar, or every trigger when null. Added in 4.3.
    /// </summary>
    public string? CalendarName { get; init; }

    /// <summary>
    /// Lists only the triggers due to fire strictly before this instant, or every trigger when null. A
    /// trigger with no next fire time never matches, as with <see cref="TriggerQuery.NextFireTimeBefore" />.
    /// Added in 4.3.
    /// </summary>
    public DateTimeOffset? NextFireTimeBefore { get; init; }
}

/// <summary>
/// One page of the firings a scheduler knows about.
/// </summary>
public sealed record DashboardFireInstanceQuery : PagedQuery
{
    /// <summary>
    /// Lists only the firings whose trigger group name contains this, or every firing when null.
    /// </summary>
    public string? GroupContains { get; init; }

    /// <summary>
    /// Which firings to list. Defaults to <see cref="FireInstanceState.Executing" />, so an unfiltered
    /// query lists what is running; <see langword="null" /> lists reserved firings as well.
    /// </summary>
    public FireInstanceState? State { get; init; } = FireInstanceState.Executing;

    /// <summary>
    /// Lists only the firings of this job, matched exactly, or every job's when null, as
    /// <see cref="FireInstanceQuery.Job" /> does. A firing that is only <see cref="FireInstanceState.Acquired" />
    /// has no job recorded yet and never matches. Added in 4.9.
    /// </summary>
    /// <remarks>
    /// What Trigger Detail's diagnosis reads to name the firing that holds a <see cref="TriggerState.Blocked" />
    /// trigger's job. Over HTTP and through an agent it travels as the route's <c>jobName</c> and <c>jobGroup</c>,
    /// which hosts have read since 4.0.
    /// </remarks>
    public JobKeyDto? Job { get; init; }
}

/// <summary>
/// One read of a running firing's log: the lines after the ones the reader has (#4437). Added in 4.9.
/// </summary>
public sealed record DashboardFireInstanceLogQuery
{
    /// <summary>
    /// The firing, as <see cref="FireInstanceDto.FireInstanceId" /> names it.
    /// </summary>
    public required string FireInstanceId { get; init; }

    /// <summary>
    /// How many entries the reader already has: the <see cref="FireInstanceLogDto.Next" /> of its last answer, 0 at
    /// first. One entry is one log call, with its exception.
    /// </summary>
    public long After { get; init; }

    /// <summary>
    /// The node that runs the firing, <see cref="FireInstanceDto.SchedulerInstanceId" />: a cluster of targets asks
    /// that node alone, and without it the node the store says owns the firing.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// The most entries to answer, from 1 to 1000. An answer also stops before the entry that would take it past
    /// 64 KB, and carries one entry at least.
    /// </summary>
    public int Take { get; init; } = 500;
}

/// <summary>
/// Which fires <see cref="IQuartzApiClient.QueryUpcomingFires" /> lists: those in [<see cref="From" />,
/// <see cref="To" />) of the triggers whose group contains <see cref="GroupContains" />. Added in 4.9.
/// </summary>
public sealed record DashboardUpcomingFiresQuery
{
    /// <summary>
    /// The window's start; the scheduler's now when null, and now when earlier.
    /// </summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>
    /// The window's end, excluded: at most 7 days after the start and 30 days after now.
    /// </summary>
    public required DateTimeOffset To { get; init; }

    /// <summary>
    /// Only triggers whose group contains this, as <see cref="DashboardTriggerQuery.GroupContains" />, or every
    /// trigger when null.
    /// </summary>
    public string? GroupContains { get; init; }

    /// <summary>
    /// The most fires to answer, from 1 to 1000.
    /// </summary>
    public int Take { get; init; } = 1000;
}

/// <summary>
/// Every fire of every trigger in a window, earliest first, and where the list stops early. Added in 4.9.
/// </summary>
/// <param name="FromUtc">The window's start used: the query's, or the scheduler's now when that was later.</param>
/// <param name="ToUtc">The window's end, excluded.</param>
/// <param name="Fires">The fires, earliest first; ties by trigger group, then name.</param>
public sealed record UpcomingFiresDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    List<UpcomingFireDto> Fires)
{
    /// <summary>
    /// The list stops early, at the most fires asked for or at the computation's step budget: fires at or after
    /// <see cref="CutAtUtc" /> may be missing.
    /// </summary>
    public bool Cut { get; init; }

    /// <summary>
    /// With <see cref="Cut" />, the time of the last fire listed, or <see cref="FromUtc" /> when none is.
    /// </summary>
    public DateTimeOffset? CutAtUtc { get; init; }

    /// <summary>
    /// Triggers due in the window whose fires could not be computed: a missing calendar, or a type that cannot be
    /// advanced. Their fires are not listed.
    /// </summary>
    public int TriggersNotComputed { get; init; }
}

/// <summary>
/// One fire of one trigger, with what a listing shows of the trigger. Added in 4.9.
/// </summary>
/// <param name="FireTimeUtc">When it fires, in UTC.</param>
/// <param name="Trigger">The trigger.</param>
/// <param name="Job">The job it fires.</param>
/// <param name="State">The trigger's state when it was read: a paused trigger's fires are listed too.</param>
public sealed record UpcomingFireDto(
    DateTimeOffset FireTimeUtc,
    TriggerKeyDto Trigger,
    JobKeyDto Job,
    TriggerState State)
{
    /// <summary>
    /// The trigger's execution group, if any.
    /// </summary>
    public string? ExecutionGroup { get; init; }

    /// <summary>
    /// The trigger's schedule in words, in its own zone, as <c>DescribeSchedule()</c> says it, or
    /// <see langword="null" /> for a kind it cannot phrase. For display only.
    /// </summary>
    public string? ScheduleDescription { get; init; }

    /// <summary>
    /// The trigger measures its interval from completion, so only its next fire is known.
    /// </summary>
    public bool OnlyTheNext { get; init; }
}

/// <summary>
/// One page of the execution history of a scheduler, optionally narrowed by node, job, trigger, firing,
/// fire time and result.
/// </summary>
/// <remarks>
/// A filter matches a key's group, its name, or the two joined as <c>group.name</c>, case-insensitively.
/// </remarks>
public sealed record DashboardHistoryQuery : PagedQuery
{
    /// <summary>
    /// The scheduler whose history to list. Required: the store keeps every scheduler's rows together.
    /// </summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The node whose executions to list, or <see langword="null" /> for every node's.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Lists only the executions whose job key matches this, or every job's when null.
    /// </summary>
    public string? JobFilter { get; init; }

    /// <summary>
    /// Lists only the executions whose trigger key matches this, or every trigger's when null.
    /// </summary>
    public string? TriggerFilter { get; init; }

    /// <summary>
    /// Narrows the page to the executions that failed for the last time, or to everything else.
    /// </summary>
    /// <remarks>
    /// <see langword="true" /> lists the rows where the job failed and the trigger did <em>not</em>
    /// answer with another attempt — the occurrences that gave up. <see langword="false" /> lists
    /// every other row, and <see langword="null" />, the default, lists them all. It is a question
    /// <c>Succeeded</c> alone cannot ask: a job under a retry policy writes a failed row per attempt,
    /// so filtering on failure shows one occurrence several times over.
    /// </remarks>
    public bool? FailedFinally { get; init; }

    /// <summary>
    /// Lists only the executions of this job, matched exactly, or every job's when null. Added in 4.4.
    /// </summary>
    public JobKeyDto? Job { get; init; }

    /// <summary>
    /// Lists only the executions this trigger fired, matched exactly, or every trigger's when null. Added in
    /// 4.6.
    /// </summary>
    public TriggerKeyDto? Trigger { get; init; }

    /// <summary>
    /// Whether <see cref="Trigger" /> also lists the executions of the slots backfilled for it. Ignored when
    /// <see cref="Trigger" /> is null. Added in 4.9.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="ExecutionHistoryQuery.IncludeBackfills" path="/remarks" />
    /// </remarks>
    public bool IncludeBackfills { get; init; }

    /// <summary>
    /// Lists only the executions of this firing, matched exactly, or every firing's when null. Added in 4.6.
    /// </summary>
    public string? FireInstanceId { get; init; }

    /// <summary>
    /// Lists only the executions that fired at or after this instant, or from the start when null. Added
    /// in 4.4.
    /// </summary>
    public DateTimeOffset? FiredFrom { get; init; }

    /// <summary>
    /// Lists only the executions that fired before this instant, or up to now when null. Exclusive. Added
    /// in 4.4.
    /// </summary>
    public DateTimeOffset? FiredBefore { get; init; }

    /// <summary>
    /// Lists only the executions whose <see cref="DashboardHistoryEntry.EffectiveResult" /> is one of these,
    /// or every result when null. An empty set lists nothing. Added in 4.4.
    /// </summary>
    public IReadOnlyCollection<JobRunResult>? Results { get; init; }

    /// <summary>
    /// Lists only the executions that ran for this reason, or every origin when null. Added in 4.9.
    /// </summary>
    public FiringOrigin? Origin { get; init; }

    /// <summary>
    /// Lists only the executions that failed with this exception type, matched exactly by its full name,
    /// or every failure when null. Added in 4.9.
    /// </summary>
    public string? ExceptionType { get; init; }

    /// <summary>
    /// Lists only the executions with at least one failed item, only the others, or all of them when null.
    /// Added in 4.10.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="ExecutionHistoryQuery.HasFailedItems" path="/remarks" />
    /// </remarks>
    public bool? HasFailedItems { get; init; }
}

/// <summary>
/// One page of the misfires of a scheduler, optionally narrowed by node, trigger, job and reason.
/// </summary>
/// <remarks>
/// <inheritdoc cref="DashboardHistoryQuery" path="/remarks" />
/// </remarks>
public sealed record DashboardMisfireQuery : PagedQuery
{
    /// <summary>
    /// The scheduler whose misfires to list. Required: the store keeps every scheduler's rows together.
    /// </summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The node whose misfires to list, or <see langword="null" /> for every node's.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Lists only the misfires whose trigger key matches this, or every trigger's when null.
    /// </summary>
    public string? TriggerFilter { get; init; }

    /// <summary>
    /// Lists only the misfires of triggers pointing at this job, matched exactly, or every job's when null.
    /// Added in 4.4.
    /// </summary>
    public JobKeyDto? Job { get; init; }

    /// <summary>
    /// Lists only the misfires of this trigger, matched exactly, or every trigger's when null. Added in 4.6.
    /// </summary>
    public TriggerKeyDto? Trigger { get; init; }

    /// <summary>
    /// Whether <see cref="Trigger" /> also lists the misfires of the slots backfilled for it. Ignored when
    /// <see cref="Trigger" /> is null. Added in 4.9.
    /// </summary>
    public bool IncludeBackfills { get; init; }

    /// <summary>
    /// Lists only the misfires whose <see cref="DashboardMisfireEntry.Reason" /> is one of these, or every
    /// reason when null. An empty set lists nothing. Added in 4.4.
    /// </summary>
    public IReadOnlyCollection<MisfireReason>? Reasons { get; init; }
}

/// <summary>
/// One scheduler the container knows about, whether or not anything has built it.
/// </summary>
/// <remarks>
/// <see cref="Status" /> and <see cref="SchedulerInstanceId" /> are null for a registration nothing has
/// created: there is no scheduler to ask, and listing the registrations must not build one. The rest of
/// what a built scheduler is made of arrives with <see cref="SchedulerDetailDto" />, which is a read per
/// scheduler rather than part of the listing.
/// </remarks>
/// <param name="SchedulerName">The scheduler's name, spelled as it was registered.</param>
/// <param name="SchedulerInstanceId">
/// The instance id of the scheduler behind this registration, or <see langword="null" /> when nothing
/// has built one.
/// </param>
/// <param name="Status">
/// What state the scheduler is in, or <see langword="null" /> when no scheduler exists under this name.
/// </param>
/// <param name="Origin">Where the scheduler came from.</param>
public sealed record SchedulerHeaderDto(
    string SchedulerName,
    string? SchedulerInstanceId,
    SchedulerStatus? Status,
    SchedulerOrigin Origin)
{
    /// <summary>
    /// The target this scheduler is reached through — the store a window is onto, an HTTP target's
    /// <c>HttpClientOptions.Target</c>, an agent's name, a cluster's <c>a+b+c</c> — or
    /// <see langword="null" /> for a scheduler reached through none.
    /// </summary>
    /// <remarks>
    /// With <see cref="SchedulerName" /> it is what <see cref="Key" /> spells, and what
    /// <see cref="SchedulerRef" /> reads back out of it.
    /// </remarks>
    public string? Target { get; init; }

    /// <summary>
    /// The targets a <see cref="SchedulerOrigin.Cluster" /> is made of, sorted; empty for every other
    /// origin. Added in 4.5.
    /// </summary>
    public string[] Members { get; init; } = [];

    /// <summary>
    /// When the process behind an <see cref="SchedulerOrigin.Agent" /> last spoke to this one, or
    /// <see langword="null" /> for a scheduler whose liveness is asked rather than heard. Added in 4.5.
    /// </summary>
    public DateTimeOffset? LastSeenUtc { get; init; }

    /// <summary>
    /// Whether this scheduler is a window onto an attached store rather than one of this process.
    /// </summary>
    public bool IsWindow => Origin == SchedulerOrigin.Window;

    /// <summary>
    /// Whether this row is several targets fronting one cluster, shown as one scheduler. Added in 4.5.
    /// </summary>
    public bool IsCluster => Origin == SchedulerOrigin.Cluster;

    /// <summary>
    /// What every scheduler-scoped member of <see cref="IQuartzApiClient" /> takes for this scheduler,
    /// and what the picker holds: <c>target/name</c>, or the bare name for a scheduler reached through no
    /// target. Added in 4.5.
    /// </summary>
    /// <remarks>
    /// A bare key resolves only to a scheduler reached through no target, so a deployment that fronts
    /// one process per name sees every key it ever used keep working, and two targets fronting schedulers
    /// of one name are told apart by the target. <see cref="SchedulerRef.Parse" /> reads a key back.
    /// </remarks>
    public string Key => Target is { Length: > 0 } target ? new SchedulerRef(SchedulerName, target).Key : SchedulerName;

    /// <summary>
    /// What a page calls this scheduler: <c>prod/reporting</c> for a scheduler reached through a target,
    /// and the bare name for one of this process.
    /// </summary>
    /// <remarks>
    /// The label, spelled as <see cref="Key" /> is. The two are kept apart so that a page may show one
    /// thing and address another — the picker shows the bare name under a group named for the target.
    /// </remarks>
    public string DisplayName => Target is { Length: > 0 } target
        ? target + "/" + SchedulerName
        : SchedulerName;

    /// <summary>
    /// Whether a scheduler exists under this name, which is what decides whether the rest of the
    /// dashboard has anything to show for it.
    /// </summary>
    public bool IsCreated => Status is not null;
}

/// <summary>
/// One scheduler and what it is made of: its identity, its state, and the settings and capabilities
/// <see cref="SchedulerMetadata" /> reports.
/// </summary>
/// <remarks>
/// The metadata is on the detail rather than on <see cref="SchedulerHeaderDto" /> because reading it is
/// a call per scheduler — over HTTP for a remote one — while the listing must stay one call.
/// </remarks>
/// <param name="SchedulerInstanceId">The scheduler's instance id.</param>
/// <param name="SchedulerName">The scheduler's name.</param>
/// <param name="Status">Where the scheduler is in its lifecycle.</param>
/// <param name="Clustered">
/// Whether the job store is clustered. This is the answer to "is this scheduler part of a cluster";
/// the node listing cannot be, because a clustered store whose only node has not finished its first
/// check-in looks exactly like a store that keeps no check-in state at all.
/// </param>
/// <param name="Persistent">Whether the job store survives a restart.</param>
/// <param name="JobStoreTypeName">The job store's type name, without its assembly version.</param>
/// <param name="ThreadPoolTypeName">The thread pool's type name, without its assembly version.</param>
/// <param name="ThreadPoolSize">How many threads the pool has.</param>
/// <param name="RunningSince">
/// When the scheduler started, or <see langword="null" /> when it has not been started.
/// </param>
/// <param name="JobsExecuted">How many jobs this node has executed since it started.</param>
/// <param name="Version">The version of Quartz that is running.</param>
public sealed record SchedulerDetailDto(
    string SchedulerInstanceId,
    string SchedulerName,
    SchedulerStatus Status,
    bool Clustered,
    bool Persistent,
    string JobStoreTypeName,
    string ThreadPoolTypeName,
    int ThreadPoolSize,
    DateTimeOffset? RunningSince,
    int JobsExecuted,
    string Version)
{
    /// <summary>
    /// The execution groups this node serves and nothing else, as <see cref="SchedulerMetadata.ServedExecutionGroups" />
    /// spells them; empty when the node serves every group not in <see cref="RefusedExecutionGroups" />.
    /// </summary>
    /// <remarks>
    /// An <c>init</c> property rather than a positional parameter: the constructor is a public signature
    /// a 4.5 client constructs, and a 4.6 member goes beside it.
    /// </remarks>
    public string[] ServedExecutionGroups { get; init; } = [];

    /// <summary>
    /// The execution groups this node refuses; empty when it refuses none.
    /// </summary>
    public string[] RefusedExecutionGroups { get; init; } = [];

    /// <summary>
    /// Whether the node routes at all: either list is non-empty.
    /// </summary>
    public bool RoutesExecutionGroups => ServedExecutionGroups.Length > 0 || RefusedExecutionGroups.Length > 0;
}

/// <summary>
/// A job's identity, as the pages carry it.
/// </summary>
/// <param name="Group">The job's group.</param>
/// <param name="Name">The job's name, unique within the group.</param>
public sealed record JobKeyDto(string Group, string Name);

/// <summary>
/// One job group, and whether it is paused.
/// </summary>
/// <param name="Name">The group's name.</param>
/// <param name="Paused">Whether the group is paused, so what is added to it starts paused too.</param>
public sealed record JobGroupDto(string Name, bool Paused);

/// <summary>
/// One trigger group, and whether it is paused.
/// </summary>
/// <param name="Name">The group's name.</param>
/// <param name="Paused">Whether the group is paused, so what is added to it starts paused too.</param>
public sealed record TriggerGroupDto(string Name, bool Paused);

/// <summary>
/// A trigger's identity, as the pages carry it.
/// </summary>
/// <param name="Group">The trigger's group.</param>
/// <param name="Name">The trigger's name, unique within the group.</param>
public sealed record TriggerKeyDto(string Group, string Name);

/// <summary>
/// One row of a trigger listing: enough to show the trigger without loading it.
/// </summary>
/// <remarks>
/// <see cref="ScheduleSummary" /> is null on the listings that do not load the triggers themselves,
/// and <see cref="State" /> is null when the listing could not pair the header with a state. From 4.8,
/// <see cref="ScheduleDescription" /> says the schedule in words on every listing.
/// </remarks>
public sealed record TriggerHeaderDto(
    string Group,
    string Name,
    string? TriggerType,
    string? ScheduleSummary,
    TriggerState? State,
    string? ExecutionGroup)
{
    /// <summary>
    /// The trigger whose firing this one is waiting for, or <see langword="null" /> when it waits for
    /// nothing. Set while <see cref="State" /> is <see cref="TriggerState.Awaiting" />, and on a
    /// continuation parked in <see cref="TriggerState.Error" /> because its parent was deleted. A
    /// released continuation waits for nothing — the release clears the parent — so it is
    /// <see langword="null" /> for one.
    /// </summary>
    /// <remarks>
    /// An <c>init</c> property rather than a positional parameter, and the same goes for
    /// <see cref="ContinuationCondition" />: the record's constructor is a public signature, and a 4.0.x
    /// patch adds beside one rather than to it.
    /// </remarks>
    public TriggerKeyDto? ContinuesAfter { get; init; }

    /// <summary>
    /// The outcomes of that firing which release the wait, or <see langword="null" /> when the trigger
    /// waits for nothing.
    /// </summary>
    public ContinuationCondition? ContinuationCondition { get; init; }

    /// <summary>
    /// Why the trigger is paused, who asked and when, or <see langword="null" /> when it is not paused or
    /// its pause recorded nothing. An <c>init</c> property for the reason <see cref="ContinuesAfter" /> is one.
    /// </summary>
    public PauseInfo? Pause { get; init; }

    /// <summary>
    /// When the trigger's schedule comes into effect. Set from the loaded trigger or from
    /// <see cref="TriggerHeader.StartTimeUtc" /> on a listing that does not load triggers.
    /// </summary>
    public DateTimeOffset? StartTimeUtc { get; init; }

    /// <summary>
    /// When the trigger's schedule ends, or <see langword="null" /> when it is unbounded.
    /// </summary>
    public DateTimeOffset? EndTimeUtc { get; init; }

    /// <summary>
    /// The next time the trigger will fire, or <see langword="null" /> when there is none (paused,
    /// complete, or never scheduled).
    /// </summary>
    public DateTimeOffset? NextFireTimeUtc { get; init; }

    /// <summary>
    /// The previous time the trigger fired, or <see langword="null" /> when it has not fired yet.
    /// </summary>
    public DateTimeOffset? PreviousFireTimeUtc { get; init; }

    /// <summary>
    /// The trigger's schedule in words, as <see cref="TriggerScheduleDescriptionExtensions.DescribeSchedule" />
    /// says it: <c>Every weekday at 07:00 (America/Chicago)</c>. For display only; do not parse it.
    /// </summary>
    /// <remarks>
    /// <see langword="null" /> for a trigger kind that is not described, for a trigger the listing could not
    /// read, and on a listing from a scheduler, HTTP API or agent older than 4.8, which sends none.
    /// </remarks>
    public string? ScheduleDescription { get; init; }

    /// <summary>
    /// The cron expression or recurrence rule the schedule is written in, which the dashboard shows beside
    /// <see cref="ScheduleDescription" />, or <see langword="null" /> for the kinds built from numbers and on
    /// the rows that have no description.
    /// </summary>
    /// <remarks>
    /// Internal, and not <see cref="ScheduleSummary" />: that field keeps what it has always held, a simple
    /// trigger's summary included.
    /// </remarks>
    internal string? ScheduleExpression { get; init; }
}

/// <remarks>
/// <para>
/// <see cref="JobDataMap" /> holds whatever the job was given, of whatever type — but that is exactly
/// what <see cref="Quartz.JobDataMap" /> is for, and it is what the scheduler hands back, so there is
/// no honesty to be had from a looser type here.
/// </para>
/// <para>
/// <c>ConcurrentExecutionDisallowed</c> and <c>PersistJobDataAfterExecution</c> are nullable: present
/// means the value was stated, absent means "whatever the type says". Reading a job whose type this
/// process cannot resolve reports them as absent rather than as <see langword="false" />, and writing one
/// without them leaves <see cref="DisallowConcurrentExecutionAttribute" /> to say what it says.
/// </para>
/// </remarks>
public sealed record JobDetailDto(
    string Name,
    string Group,
    string JobType,
    string? Description,
    bool Durable,
    bool RequestsRecovery,
    bool? ConcurrentExecutionDisallowed,
    bool? PersistJobDataAfterExecution,
    JobDataMap JobDataMap);

/// <summary>
/// One firing, as the dashboard shows it.
/// </summary>
/// <remarks>
/// <see cref="JobKey" /> is null while the firing is only <see cref="FireInstanceState.Acquired" />: the
/// job is not loaded until the execution starts.
/// </remarks>
public sealed record FireInstanceDto(
    string FireInstanceId,
    TriggerKeyDto TriggerKey,
    JobKeyDto? JobKey,
    string SchedulerInstanceId,
    FireInstanceState State,
    DateTimeOffset FireTimeUtc,
    DateTimeOffset? ScheduledFireTimeUtc,
    string? ExecutionGroup)
{
    /// <summary>
    /// How far the running job said it had got, from <c>0</c> to <c>100</c>, or
    /// <see langword="null" /> when it has not said — which is what Currently Executing draws as a bar.
    /// </summary>
    /// <remarks>
    /// <see cref="Quartz.FireInstance.Progress" />, carried over. A non-positional <c>init</c> property,
    /// as <see cref="ProgressMessage" /> is, so the record's constructor is unchanged.
    /// </remarks>
    public int? Progress { get; init; }

    /// <summary>
    /// What the running job said beside its <see cref="Progress" />, or <see langword="null" />.
    /// </summary>
    public string? ProgressMessage { get; init; }

    /// <summary>
    /// When an interrupt of the firing was asked for from another node, or <see langword="null" /> when
    /// none is pending — which is what Currently Executing shows as "Interrupt requested".
    /// </summary>
    /// <remarks>
    /// <see cref="Quartz.FireInstance.InterruptRequestedUtc" />, carried over. Always <see langword="null" />
    /// from a host older than 4.7.
    /// </remarks>
    public DateTimeOffset? InterruptRequestedUtc { get; init; }
}

/// <summary>
/// One read of a running firing's log, as the dashboard shows it (#4437). Added in 4.9.
/// </summary>
/// <param name="Status">Whether there are lines to read where it was asked, and why not when there are none.</param>
/// <param name="SchedulerInstanceId">
/// The node that answered; with <see cref="FireInstanceLogStatus.NotRunning" />, <see langword="null" /> when the
/// store lists no such firing, and with <see cref="FireInstanceLogStatus.Unreachable" /> the node no member fronts.
/// </param>
/// <param name="Entries">The entries after the cursor, oldest first, as Execution Detail prints them.</param>
/// <param name="Next">The <see cref="DashboardFireInstanceLogQuery.After" /> of the next read.</param>
public sealed record FireInstanceLogDto(
    FireInstanceLogStatus Status,
    string? SchedulerInstanceId,
    List<string> Entries,
    long Next)
{
    /// <summary>
    /// Entries the capture dropped after <see cref="DashboardFireInstanceLogQuery.After" /> and before this read: it
    /// keeps only its newest lines, <see cref="ExecutionLogCaptureOptions.MaxLines" /> and
    /// <see cref="ExecutionLogCaptureOptions.MaxBytes" /> of them.
    /// </summary>
    public long Missed { get; init; }

    /// <summary>
    /// More entries are kept than this answer carried: read again now.
    /// </summary>
    public bool HasMore { get; init; }
}

/// <summary>
/// Whether a running firing's log can be read where it was asked, and why not when it cannot (#4437). Added in 4.9.
/// </summary>
public enum FireInstanceLogStatus
{
    /// <summary>
    /// The firing runs on the node that answered, and that scheduler captures its lines. No entries yet is still this.
    /// </summary>
    Running = 0,

    /// <summary>
    /// The firing runs on the node that answered, and that scheduler does not call <c>UseExecutionLogCapture()</c>.
    /// </summary>
    NotCaptured = 1,

    /// <summary>
    /// The node that answered runs no firing of that id: it ended, or runs on another node. With no node, the store
    /// lists no such firing.
    /// </summary>
    NotRunning = 2,

    /// <summary>
    /// No process this dashboard reaches runs the firing: a store window, or a cluster node no member target fronts.
    /// </summary>
    Unreachable = 3,
}

/// <summary>
/// One scheduler node, as the dashboard shows it.
/// </summary>
/// <remarks>
/// <see cref="LastCheckInUtc" /> and <see cref="CheckInInterval" /> are null when the store keeps no
/// check-in history, which is what a non-clustered scheduler looks like: one node, no times, and
/// nothing to be late for.
/// </remarks>
public sealed record ClusterNodeDto(
    string InstanceId,
    DateTimeOffset? LastCheckInUtc,
    TimeSpan? CheckInInterval,
    ClusterNodeState State,
    bool IsCurrentNode)
{
    /// <summary>
    /// The Quartz version the node stamped its check-in row with, <c>4.9.0</c>, or <see langword="null" /> when
    /// there is no stamp: a row a node older than 4.6 wrote, a store that keeps no check-in rows, or a host older
    /// than 4.9, which sends none. The Cluster page tells these apart.
    /// </summary>
    /// <remarks>
    /// <see cref="ClusterNode.QuartzVersion" />, carried over. A non-positional <c>init</c> property, as
    /// <see cref="FireInstanceDto.Progress" /> is, so the record's constructor is unchanged. Added in 4.9.
    /// </remarks>
    public string? QuartzVersion { get; init; }
}

/// <summary>
/// A trigger to schedule, and the job it fires when that job is not already stored.
/// </summary>
public sealed record ScheduleJobRequest(ITrigger Trigger, JobDetailDto? Job)
{
    /// <summary>
    /// The pause to store the trigger in, or <see langword="null" /> to store it as usual. Details that
    /// say nothing store it paused without a record. From 4.4.
    /// </summary>
    /// <remarks>
    /// Handed to <see cref="IScheduler.ScheduleJob(ITrigger, ScheduleJobOptions, CancellationToken)" /> as
    /// <see cref="ScheduleJobOptions.Paused" />, so the trigger is never acquirable before it is paused. A
    /// scheduler reached over HTTP whose host is older than 4.4 refuses it with
    /// <see cref="NotSupportedException" />.
    /// </remarks>
    public PauseDetails? Paused { get; init; }
}

/// <summary>
/// The trigger that replaces the one being rescheduled.
/// </summary>
public sealed record RescheduleRequest(ITrigger NewTrigger)
{
    /// <summary>
    /// Whether the replacement keeps the pause of the trigger it replaces, with its reason, requester and
    /// time. Added in 4.11.
    /// </summary>
    /// <remarks>
    /// Handed to <see cref="IScheduler.RescheduleJobWith" /> as <see cref="RescheduleJobOptions.KeepPause" />, so
    /// the store decides the pause in the replace: a pause or resume made while the edit was open is not lost.
    /// A scheduler reached over HTTP whose host is older than 4.11 keeps it in separate calls instead.
    /// </remarks>
    public bool KeepPause { get; init; }
}

/// <summary>
/// The calendar to store, and what to do about what is already there.
/// </summary>
/// <param name="CalendarName">The name to store it under.</param>
/// <param name="Calendar">The calendar itself, of whichever kind it is.</param>
/// <param name="Replace">Whether a calendar already under that name may be overwritten.</param>
/// <param name="UpdateTriggers">
/// Whether the triggers referring to that name are recomputed against the new calendar. Off, they keep
/// firing on the schedule the old one produced.
/// </param>
public sealed record AddCalendarRequest(string CalendarName, ICalendar Calendar, bool Replace, bool UpdateTriggers);

/// <summary>
/// The job to store, and what to do about what is already there.
/// </summary>
/// <param name="Job">The job's definition.</param>
/// <param name="Replace">Whether a job already under that key may be overwritten.</param>
/// <param name="StoreNonDurableWhileAwaitingScheduling">
/// Whether a non-durable job may be stored with no trigger yet, or <see langword="null" /> to leave the
/// scheduler's own default. A non-durable job stored this way is removed again if nothing schedules it.
/// </param>
public sealed record AddJobRequest(JobDetailDto Job, bool Replace, bool? StoreNonDurableWhileAwaitingScheduling);

/// <summary>
/// The execution limits a scheduler is running with, keyed by the spelling configuration and the HTTP
/// API use for a group: <c>_</c> for the bucket of triggers that carry no execution group, <c>*</c> for
/// the catch-all applied to groups with no limit of their own, and otherwise the group's name.
/// </summary>
/// <remarks>
/// The keys are the configuration spellings rather than display text because the overview joins them to
/// what is in flight, and a firing carries a group name or nothing at all. Rendering
/// <see cref="ExecutionGroupScope" />'s three cases as words is the panel's job.
/// </remarks>
/// <param name="Limits">Each group's limit, with the scope it is counted in. Empty when the scheduler
/// limits nothing, which leaves every group unlimited.</param>
/// <param name="UsesTriggerGroupWhenUnset">
/// Whether a trigger that carries no execution group is limited as though it belonged to a group named
/// after its own trigger group — <see cref="ExecutionLimits.UsesTriggerGroupWhenUnset" />. The overview
/// applies the same derivation when it counts what is in flight, or its counts and the scheduler's
/// would key the same firing differently.
/// </param>
/// <param name="CanReport">
/// Whether the scheduler could answer at all. <see langword="false" /> is not "nothing is limited": it
/// is "this scheduler does not implement execution limits", and the two must not be shown alike.
/// </param>
public sealed record ExecutionLimitsDto(
    Dictionary<string, DashboardExecutionLimit> Limits,
    bool UsesTriggerGroupWhenUnset = false,
    bool CanReport = true)
{
    /// <summary>
    /// The answer for a scheduler whose implementation refuses the question — an <see cref="IScheduler" />
    /// of an application's own may throw <see cref="NotSupportedException" /> rather than implement
    /// limits.
    /// </summary>
    public static ExecutionLimitsDto CannotReport { get; } = new([], UsesTriggerGroupWhenUnset: false, CanReport: false);
}

/// <summary>
/// One group's limit as the dashboard reads it.
/// </summary>
/// <param name="MaxConcurrent">The limit, or <see langword="null" /> when the group is explicitly
/// unlimited.</param>
/// <param name="Scope">Whether the number is what one node may run or what the cluster may run.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct DashboardExecutionLimit(int? MaxConcurrent, ExecutionLimitScope Scope);
