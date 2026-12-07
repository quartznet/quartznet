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

using System.Text.Json;

namespace Quartz.Dashboard.Services;

public interface IQuartzApiClient
{
    Task<List<SchedulerHeaderDto>> GetSchedulers();

    Task<SchedulerDetailDto> GetScheduler(string schedulerName);

    Task StartScheduler(string schedulerName);

    Task StandbyScheduler(string schedulerName);

    Task ShutdownScheduler(string schedulerName);

    Task PauseAll(string schedulerName);

    Task ResumeAll(string schedulerName);

    Task<List<JobKeyDto>> GetJobKeys(string schedulerName, string? groupFilter = null);

    Task<JobDetailDto> GetJob(string schedulerName, string group, string name);

    Task<List<TriggerHeaderDto>> GetJobTriggers(string schedulerName, string group, string name);

    Task<List<CurrentlyExecutingJobDto>> GetCurrentlyExecutingJobs(string schedulerName);

    Task PauseJob(string schedulerName, string group, string name);

    Task ResumeJob(string schedulerName, string group, string name);

    Task TriggerJob(string schedulerName, string group, string name);

    Task TriggerJobWithData(string schedulerName, string group, string name, JsonElement jobDataMap);

    Task<bool> IsJobGroupPaused(string schedulerName, string group);

    Task InterruptJob(string schedulerName, string group, string name);

    Task DeleteJob(string schedulerName, string group, string name);

    Task AddJob(string schedulerName, AddJobRequest request);

    Task<List<TriggerKeyDto>> GetTriggerKeys(string schedulerName, string? groupFilter = null);

    Task<TriggerDetailDto> GetTrigger(string schedulerName, string group, string name);

    Task<string> GetTriggerState(string schedulerName, string group, string name);

    Task PauseTrigger(string schedulerName, string group, string name);

    Task ResumeTrigger(string schedulerName, string group, string name);

    Task ResetTriggerFromErrorState(string schedulerName, string group, string name);

    Task ScheduleJob(string schedulerName, ScheduleJobRequest request);

    Task UnscheduleJob(string schedulerName, string group, string name);

    Task RescheduleJob(string schedulerName, string group, string name, RescheduleRequest request);

    Task<List<string>> GetCalendarNames(string schedulerName);

    Task<CalendarDetailDto> GetCalendar(string schedulerName, string calendarName);

    Task AddCalendar(string schedulerName, AddCalendarRequest request);

    Task DeleteCalendar(string schedulerName, string calendarName);

    Task<JobHistoryPageDto?> GetHistory(JobHistoryQueryDto query);

    /// <summary>
    /// Pauses the job group itself, as <see cref="IScheduler.PauseJobs" /> does with
    /// <see cref="Quartz.Impl.Matchers.GroupMatcher{TKey}.GroupEquals" />. The pause is the group's: a job added to
    /// the group afterwards is paused too, and <see cref="IsJobGroupPaused" /> answers <see langword="true" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Jobs page's <em>Pause group</em> makes: one call for the group. A group pause always applies, to a
    /// group holding no job too, so it answers nothing.
    /// </para>
    /// <para>
    /// A default interface member, so an implementation of an application's own keeps compiling. The default reads
    /// the group through <see cref="GetJobKeys" /> and calls <see cref="PauseJob" /> for each job in it, which is what
    /// the page did before: the jobs are paused, the group is not, so a job added later is not held.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="group">The group, matched exactly.</param>
    async Task PauseJobGroup(string schedulerName, string group)
    {
        foreach (JobKeyDto jobKey in await JobsInGroup(schedulerName, group).ConfigureAwait(false))
        {
            await PauseJob(schedulerName, jobKey.Group, jobKey.Name).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes the job group itself and every job in it, as <see cref="IScheduler.ResumeJobs" /> does with
    /// <see cref="Quartz.Impl.Matchers.GroupMatcher{TKey}.GroupEquals" />. The group's pause is lifted however it was
    /// made: by <see cref="PauseJobGroup" />, by the scheduler's own API or by another dashboard.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Jobs page's <em>Resume group</em> makes: one call for the group.
    /// </para>
    /// <para>
    /// A default interface member. The default calls <see cref="ResumeJob" /> for each job in the group, as
    /// <see cref="PauseJobGroup" />'s default pauses them: the jobs are resumed, and a pause of the group stays.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="group">The group, matched exactly.</param>
    async Task ResumeJobGroup(string schedulerName, string group)
    {
        foreach (JobKeyDto jobKey in await JobsInGroup(schedulerName, group).ConfigureAwait(false))
        {
            await ResumeJob(schedulerName, jobKey.Group, jobKey.Name).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pauses the trigger group itself, as <see cref="IScheduler.PauseTriggers" /> does with
    /// <see cref="Quartz.Impl.Matchers.GroupMatcher{TKey}.GroupEquals" />. The pause is the group's: a trigger stored
    /// into the group afterwards is paused too.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page's <em>Pause group</em> makes: one call for the group.
    /// </para>
    /// <para>
    /// A default interface member. The default reads the group through <see cref="GetTriggerKeys" /> and calls
    /// <see cref="PauseTrigger" /> for each trigger in it, which is what the page did before: the triggers are
    /// paused, the group is not.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="group">The group, matched exactly.</param>
    async Task PauseTriggerGroup(string schedulerName, string group)
    {
        foreach (TriggerKeyDto triggerKey in await TriggersInGroup(schedulerName, group).ConfigureAwait(false))
        {
            await PauseTrigger(schedulerName, triggerKey.Group, triggerKey.Name).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes the trigger group itself and every trigger in it, as <see cref="IScheduler.ResumeTriggers" /> does with
    /// <see cref="Quartz.Impl.Matchers.GroupMatcher{TKey}.GroupEquals" />. The group's pause is lifted however it was
    /// made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the Triggers page's <em>Resume group</em> makes: one call for the group.
    /// </para>
    /// <para>
    /// A default interface member. The default calls <see cref="ResumeTrigger" /> for each trigger in the group: the
    /// triggers are resumed, and a pause of the group stays.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler holding the group.</param>
    /// <param name="group">The group, matched exactly.</param>
    async Task ResumeTriggerGroup(string schedulerName, string group)
    {
        foreach (TriggerKeyDto triggerKey in await TriggersInGroup(schedulerName, group).ConfigureAwait(false))
        {
            await ResumeTrigger(schedulerName, triggerKey.Group, triggerKey.Name).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The jobs in <paramref name="group" />, matched exactly: <see cref="GetJobKeys" />'s group filter matches every
    /// group whose name contains it.
    /// </summary>
    private async Task<List<JobKeyDto>> JobsInGroup(string schedulerName, string group)
    {
        ArgumentNullException.ThrowIfNull(group);

        List<JobKeyDto> jobs = [];
        foreach (JobKeyDto job in await GetJobKeys(schedulerName, group).ConfigureAwait(false))
        {
            if (string.Equals(job.Group, group, StringComparison.Ordinal))
            {
                jobs.Add(job);
            }
        }

        return jobs;
    }

    /// <summary>
    /// The triggers in <paramref name="group" />, matched exactly, as <see cref="JobsInGroup" /> reads the jobs.
    /// </summary>
    private async Task<List<TriggerKeyDto>> TriggersInGroup(string schedulerName, string group)
    {
        ArgumentNullException.ThrowIfNull(group);

        List<TriggerKeyDto> triggers = [];
        foreach (TriggerKeyDto trigger in await GetTriggerKeys(schedulerName, group).ConfigureAwait(false))
        {
            if (string.Equals(trigger.Group, group, StringComparison.Ordinal))
            {
                triggers.Add(trigger);
            }
        }

        return triggers;
    }
}

/// <summary>
/// Optional capability for API clients that support execution group limits.
/// </summary>
public interface IQuartzApiClientExecutionLimits
{
    Task<ExecutionLimitsDto?> GetExecutionLimits(string schedulerName);
}

public sealed record JobHistoryQueryDto(
    string SchedulerName,
    int Page = 1,
    int PageSize = 25,
    string? JobFilter = null,
    string? TriggerFilter = null);

public sealed record SchedulerHeaderDto(string SchedulerName, string SchedulerInstanceId, string Status);

public sealed record SchedulerDetailDto(string SchedulerInstanceId, string SchedulerName, string Status);

public sealed record JobKeyDto(string Group, string Name);

public sealed record TriggerKeyDto(string Group, string Name);

public sealed record TriggerHeaderDto(string Group, string Name)
{
    public string? ExecutionGroup { get; init; }

    public string? TriggerType { get; init; }

    public string? ScheduleSummary { get; init; }
}

public sealed record JobDetailDto(
    string Name,
    string Group,
    string JobType,
    string? Description,
    bool Durable,
    bool RequestsRecovery,
    bool ConcurrentExecutionDisallowed,
    bool PersistJobDataAfterExecution,
    JsonElement JobDataMap);

public sealed record CurrentlyExecutingJobDto(
    JobKeyDto JobKey,
    TriggerKeyDto TriggerKey,
    DateTimeOffset FireTimeUtc,
    string? FireInstanceId)
{
    public string? ExecutionGroup { get; init; }
}

public sealed record TriggerDetailDto(JsonElement Value);

public sealed record ScheduleJobRequest(JsonElement Trigger, JobDetailDto? Job);

public sealed record RescheduleRequest(JsonElement NewTrigger);

public sealed record CalendarDetailDto(JsonElement Value);

public sealed record AddCalendarRequest(string CalendarName, JsonElement Calendar, bool Replace, bool UpdateTriggers);

public sealed record AddJobRequest(JobDetailDto Job, bool Replace, bool? StoreNonDurableWhileAwaitingScheduling);

public sealed record JobHistoryPageDto(JsonElement Value);

public sealed record ExecutionLimitsDto(IReadOnlyDictionary<string, int?> Limits);
