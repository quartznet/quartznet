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

using System.Collections.Concurrent;

using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Extensibility;

namespace Quartz.Diagnostics;

/// <summary>
/// The evaluators of one container, one per scheduler name (#4502).
/// </summary>
/// <remarks>
/// A singleton, so the health check and every in-process reader of a scheduler share one evaluator: they judge a
/// never-succeeded job from the same instant and read declared windows from the same index, and so answer alike.
/// </remarks>
internal sealed class JobHealthEvaluators
{
    private readonly ConcurrentDictionary<string, JobHealthEvaluator> evaluators = new(StringComparer.Ordinal);

    /// <summary>
    /// The evaluator of the scheduler named <paramref name="schedulerName" />, created on first use.
    /// </summary>
    public JobHealthEvaluator For(string schedulerName)
    {
        ArgumentNullException.ThrowIfNull(schedulerName);

        return evaluators.GetOrAdd(schedulerName, static _ => new JobHealthEvaluator());
    }
}

/// <summary>
/// Where a scheduler Quartz built reads its jobs' health from: its process's evaluator and the health check's
/// requirements for it.
/// </summary>
/// <param name="Evaluator">The evaluator the container shares for the scheduler's name.</param>
/// <param name="Configured">The health check's <see cref="QuartzHealthCheckOptions.RequiredJobs" /> for the scheduler, read when asked.</param>
internal sealed record JobHealthSource(JobHealthEvaluator Evaluator, Func<IReadOnlyCollection<RequiredJobOptions>> Configured);

/// <summary>
/// The one place the rules of a job's health live: which jobs need attention, and why (#4502).
/// </summary>
/// <remarks>
/// <para>
/// A job is <see cref="JobHealthReasonKind.Failing" /> while its <see cref="JobRunStatus.ConsecutiveFailures" /> is
/// above zero, <see cref="JobHealthReasonKind.TriggerInError" /> for each trigger of it in
/// <see cref="TriggerState.Error" />, both <see cref="HealthStatus.Degraded" />, and
/// <see cref="JobHealthReasonKind.NoSuccessWithin" /> with its requirement's status once
/// <c>now − (last success ?? first evaluation) &gt; window</c>.
/// </para>
/// <para>
/// State is per scheduler name: the instant each never-succeeded job was first evaluated, and an index of the
/// windows the stored jobs declare. The index is read only for an answer about every job, at most once a minute,
/// a page of 500 jobs at a time with their data maps in one read per page; a selection of jobs reads its jobs'
/// declarations fresh. Nothing is read until somebody asks.
/// </para>
/// </remarks>
internal sealed class JobHealthEvaluator
{
    /// <summary>
    /// How long the index of declared windows is used before it is read again.
    /// </summary>
    internal static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How many jobs one read of the index covers.
    /// </summary>
    internal const int IndexPageSize = 500;

    private readonly ConcurrentDictionary<JobKey, DateTimeOffset> firstEvaluated = new();
    private readonly SemaphoreSlim indexGate = new(1, 1);
    private RequirementIndex? index;
    private int warnedOfUnreadableWindows;

    /// <summary>
    /// Which jobs need attention, and why, for <paramref name="query" />.
    /// </summary>
    /// <param name="scheduler">The scheduler whose jobs and triggers are read.</param>
    /// <param name="history">The store holding the scheduler's run statuses.</param>
    /// <param name="configured">The health check's requirements for the scheduler, which win over a job's own.</param>
    /// <param name="query">Which jobs to answer for.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">The history keeps no per-job status.</exception>
    public async ValueTask<List<JobHealth>> Evaluate(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        IReadOnlyCollection<RequiredJobOptions> configured,
        JobHealthQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(configured);
        ArgumentNullException.ThrowIfNull(query);

        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        Dictionary<JobKey, JobSuccessRequirement> overrides = Configured(configured);

        if (query.Jobs is { } selection)
        {
            return await EvaluateSelection(scheduler, history, overrides, [.. selection.Distinct()], query.IncludeHealthy, now, cancellationToken).ConfigureAwait(false);
        }

        Dictionary<JobKey, JobSuccessRequirement> requirements = await Requirements(scheduler, overrides, now, cancellationToken).ConfigureAwait(false);
        string schedulerName = scheduler.SchedulerName;

        HashSet<JobKey> jobs = [.. requirements.Keys];
        Dictionary<JobKey, JobRunStatus> statuses = [];

        if (query.IncludeHealthy)
        {
            foreach (JobKey job in await AllJobs(scheduler, cancellationToken).ConfigureAwait(false))
            {
                jobs.Add(job);
            }

            PagedResult<JobRunStatus> all = await history.QueryJobRunStatuses(
                new JobRunStatusQuery { SchedulerName = schedulerName, Take = PagedQuery.All },
                cancellationToken).ConfigureAwait(false);
            Collect(statuses, all, jobs: null);
        }
        else
        {
            PagedResult<JobRunStatus> failing = await history.QueryJobRunStatuses(
                new JobRunStatusQuery { SchedulerName = schedulerName, Failing = true, Take = PagedQuery.All },
                cancellationToken).ConfigureAwait(false);
            foreach (JobRunStatus status in failing.Items)
            {
                if (status.ConsecutiveFailures > 0)
                {
                    statuses[status.Job] = status;
                    jobs.Add(status.Job);
                }
            }

            List<JobKey> unread = [.. requirements.Keys.Where(job => !statuses.ContainsKey(job))];
            if (unread.Count > 0)
            {
                PagedResult<JobRunStatus> required = await history.QueryJobRunStatuses(
                    new JobRunStatusQuery { SchedulerName = schedulerName, Jobs = unread, Take = unread.Count },
                    cancellationToken).ConfigureAwait(false);
                Collect(statuses, required, [.. unread]);
            }
        }

        Dictionary<JobKey, List<TriggerKey>> errors = await TriggersInError(scheduler, cancellationToken).ConfigureAwait(false);
        foreach (JobKey job in errors.Keys)
        {
            jobs.Add(job);
        }

        return Answer(jobs, statuses, errors, requirements, query.IncludeHealthy, now);
    }

    /// <summary>
    /// The health of every job held to a requirement, declared on the job or configured, and of no other: what
    /// the health check reports on. The jobs that need attention only, gravest first.
    /// </summary>
    /// <exception cref="NotSupportedException">The history keeps no per-job status.</exception>
    public async ValueTask<List<JobHealth>> EvaluateRequired(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        IReadOnlyCollection<RequiredJobOptions> configured,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(configured);

        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        Dictionary<JobKey, JobSuccessRequirement> requirements = await Requirements(scheduler, Configured(configured), now, cancellationToken).ConfigureAwait(false);
        if (requirements.Count == 0)
        {
            return [];
        }

        // One status read for all of them, however many there are, and one read of the triggers in error.
        List<JobKey> jobs = [.. requirements.Keys];
        PagedResult<JobRunStatus> page = await history.QueryJobRunStatuses(
            new JobRunStatusQuery { SchedulerName = scheduler.SchedulerName, Jobs = jobs, Take = jobs.Count },
            cancellationToken).ConfigureAwait(false);

        Dictionary<JobKey, JobRunStatus> statuses = [];
        Collect(statuses, page, [.. jobs]);

        Dictionary<JobKey, List<TriggerKey>> errors = await TriggersInError(scheduler, cancellationToken).ConfigureAwait(false);
        return Answer(jobs, statuses, errors, requirements, includeHealthy: false, now);
    }

    /// <summary>
    /// Whether any stored job declares a window, read from the index.
    /// </summary>
    public async ValueTask<bool> AnyDeclared(IScheduler scheduler, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);

        return (await Index(scheduler, scheduler.TimeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false)).Count > 0;
    }

    /// <summary>
    /// <see langword="true" /> the first time it is asked, and never again: the health check's once-only warning
    /// that it cannot judge the windows its scheduler's jobs declare.
    /// </summary>
    public bool ShouldWarnOfUnreadableWindows() => Interlocked.Exchange(ref warnedOfUnreadableWindows, 1) == 0;

    /// <summary>
    /// Whether the warning has been given, so the check stops looking for a reason to give it.
    /// </summary>
    public bool WarnedOfUnreadableWindows => Volatile.Read(ref warnedOfUnreadableWindows) == 1;

    private async ValueTask<List<JobHealth>> EvaluateSelection(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        Dictionary<JobKey, JobSuccessRequirement> overrides,
        List<JobKey> selected,
        bool includeHealthy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (selected.Count == 0)
        {
            return [];
        }

        HashSet<JobKey> wanted = [.. selected];

        // Read fresh: a job's own answer shows a window declared a moment ago, wherever it was declared.
        Dictionary<JobKey, JobSuccessRequirement> requirements = [];
        foreach (IJobDetail job in await JobDetails(scheduler, selected, cancellationToken).ConfigureAwait(false))
        {
            if (wanted.Contains(job.Key) && job.GetSuccessRequirement() is { } declared)
            {
                requirements[job.Key] = declared;
            }
        }

        foreach ((JobKey job, JobSuccessRequirement requirement) in overrides)
        {
            if (wanted.Contains(job))
            {
                requirements[job] = requirement;
            }
        }

        PagedResult<JobRunStatus> page = await history.QueryJobRunStatuses(
            new JobRunStatusQuery { SchedulerName = scheduler.SchedulerName, Jobs = selected, Take = PagedQuery.All },
            cancellationToken).ConfigureAwait(false);

        Dictionary<JobKey, JobRunStatus> statuses = [];
        Collect(statuses, page, wanted);

        Dictionary<JobKey, List<TriggerKey>> errors = await TriggersInError(scheduler, cancellationToken).ConfigureAwait(false);
        return Answer(selected, statuses, errors, requirements, includeHealthy, now);
    }

    /// <summary>
    /// The declared windows from the index, with the configured ones over them.
    /// </summary>
    private async ValueTask<Dictionary<JobKey, JobSuccessRequirement>> Requirements(
        IScheduler scheduler,
        Dictionary<JobKey, JobSuccessRequirement> overrides,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Dictionary<JobKey, JobSuccessRequirement> requirements = new(await Index(scheduler, now, cancellationToken).ConfigureAwait(false));
        foreach ((JobKey job, JobSuccessRequirement requirement) in overrides)
        {
            requirements[job] = requirement;
        }

        return requirements;
    }

    /// <summary>
    /// The windows the stored jobs declare, read again when the last reading is a minute old.
    /// </summary>
    /// <remarks>
    /// One reader rebuilds it while the others wait for that reading, so a burst of requests costs one scan. The
    /// age is measured on the scheduler's clock; a clock that went backwards reads it again.
    /// </remarks>
    private async ValueTask<IReadOnlyDictionary<JobKey, JobSuccessRequirement>> Index(IScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref index) is { } current && current.IsFresh(now))
        {
            return current.Requirements;
        }

        await indexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (index is { } built && built.IsFresh(now))
            {
                return built.Requirements;
            }

            Dictionary<JobKey, JobSuccessRequirement> requirements = [];
            int skip = 0;
            while (true)
            {
                PagedResult<JobHeader> page = await scheduler.QueryJobs(new JobQuery { Skip = skip, Take = IndexPageSize }, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<JobHeader> headers = page.Items;
                if (headers.Count > 0)
                {
                    foreach (IJobDetail job in await JobDetails(scheduler, [.. headers.Select(static header => header.Key)], cancellationToken).ConfigureAwait(false))
                    {
                        if (job.GetSuccessRequirement() is { } declared)
                        {
                            requirements[job.Key] = declared;
                        }
                    }
                }

                if (!page.HasMore || headers.Count == 0)
                {
                    break;
                }

                skip += headers.Count;
            }

            Volatile.Write(ref index, new RequirementIndex(now, requirements));
            return requirements;
        }
        finally
        {
            indexGate.Release();
        }
    }

    /// <summary>
    /// The jobs of <paramref name="keys" /> that can be read: in one read, or one at a time when the read of them
    /// all fails, so one job that cannot be read does not hide every other job's window.
    /// </summary>
    private static async ValueTask<List<IJobDetail>> JobDetails(IScheduler scheduler, List<JobKey> keys, CancellationToken cancellationToken)
    {
        try
        {
            return await scheduler.GetJobDetails(keys, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException)
        {
            List<IJobDetail> read = [];
            foreach (JobKey key in keys)
            {
                try
                {
                    if (await scheduler.GetJobDetail(key, cancellationToken).ConfigureAwait(false) is { } job)
                    {
                        read.Add(job);
                    }
                }
                catch (SchedulerException)
                {
                    // Left out: its window, if it declares one, cannot be read.
                }
            }

            return read;
        }
    }

    /// <summary>
    /// Every stored job's key, a page at a time.
    /// </summary>
    private static async ValueTask<List<JobKey>> AllJobs(IScheduler scheduler, CancellationToken cancellationToken)
    {
        List<JobKey> keys = [];
        int skip = 0;
        while (true)
        {
            PagedResult<JobHeader> page = await scheduler.QueryJobs(new JobQuery { Skip = skip, Take = IndexPageSize }, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<JobHeader> headers = page.Items;
            keys.AddRange(headers.Select(static header => header.Key));
            if (!page.HasMore || headers.Count == 0)
            {
                return keys;
            }

            skip += headers.Count;
        }
    }

    /// <summary>
    /// The triggers in <see cref="TriggerState.Error" />, by job, in one read.
    /// </summary>
    /// <remarks>
    /// Each row's state is checked again: a job store from outside this repository is free to ignore a filter, and
    /// a trigger reported in error that is not would be worse than one missed.
    /// </remarks>
    private static async ValueTask<Dictionary<JobKey, List<TriggerKey>>> TriggersInError(IScheduler scheduler, CancellationToken cancellationToken)
    {
        PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(
            new TriggerQuery { State = TriggerState.Error, Take = PagedQuery.All },
            cancellationToken).ConfigureAwait(false);

        Dictionary<JobKey, List<TriggerKey>> errors = [];
        foreach (TriggerHeader header in page.Items)
        {
            if (header.State != TriggerState.Error)
            {
                continue;
            }

            if (!errors.TryGetValue(header.JobKey, out List<TriggerKey>? triggers))
            {
                triggers = [];
                errors[header.JobKey] = triggers;
            }

            triggers.Add(header.Key);
        }

        return errors;
    }

    private static void Collect(Dictionary<JobKey, JobRunStatus> statuses, PagedResult<JobRunStatus> page, HashSet<JobKey>? jobs)
    {
        foreach (JobRunStatus status in page.Items)
        {
            if (jobs is null || jobs.Contains(status.Job))
            {
                statuses[status.Job] = status;
            }
        }
    }

    private List<JobHealth> Answer(
        IEnumerable<JobKey> jobs,
        Dictionary<JobKey, JobRunStatus> statuses,
        Dictionary<JobKey, List<TriggerKey>> errors,
        Dictionary<JobKey, JobSuccessRequirement> requirements,
        bool includeHealthy,
        DateTimeOffset now)
    {
        List<JobHealth> answer = [];
        foreach (JobKey job in jobs)
        {
            JobHealth health = Judge(
                job,
                statuses.GetValueOrDefault(job),
                errors.GetValueOrDefault(job),
                requirements.TryGetValue(job, out JobSuccessRequirement requirement) ? requirement : null,
                now);

            if (includeHealthy || health.Status != HealthStatus.Healthy)
            {
                answer.Add(health);
            }
        }

        // HealthStatus counts down from Unhealthy, so ascending puts the gravest first.
        answer.Sort(static (x, y) =>
        {
            int byStatus = x.Status.CompareTo(y.Status);
            if (byStatus != 0)
            {
                return byStatus;
            }

            int byGroup = string.CompareOrdinal(x.Job.Group, y.Job.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(x.Job.Name, y.Job.Name);
        });

        return answer;
    }

    /// <summary>
    /// One job's answer, by the rules.
    /// </summary>
    private JobHealth Judge(JobKey job, JobRunStatus? status, List<TriggerKey>? errors, JobSuccessRequirement? requirement, DateTimeOffset now)
    {
        List<JobHealthReason> reasons = [];

        if (status is { ConsecutiveFailures: > 0 })
        {
            reasons.Add(new JobHealthReason
            {
                Kind = JobHealthReasonKind.Failing,
                Status = HealthStatus.Degraded,
                ConsecutiveFailures = status.ConsecutiveFailures,
                LastFailedAtUtc = status.LastFailedAtUtc,
                LastFailureMessage = status.LastFailureMessage
            });
        }

        if (errors is not null)
        {
            foreach (TriggerKey trigger in errors.OrderBy(static x => x.Group, StringComparer.Ordinal).ThenBy(static x => x.Name, StringComparer.Ordinal))
            {
                reasons.Add(new JobHealthReason
                {
                    Kind = JobHealthReasonKind.TriggerInError,
                    Status = HealthStatus.Degraded,
                    Trigger = trigger
                });
            }
        }

        if (requirement is { } required)
        {
            // A job with no recorded success is judged from the first time this process evaluated it, so a
            // process that has just started gives each job one window to run in.
            DateTimeOffset judgedFrom = status?.LastSucceededAtUtc ?? firstEvaluated.GetOrAdd(job, now);
            if (now - judgedFrom > required.Within)
            {
                reasons.Add(new JobHealthReason
                {
                    Kind = JobHealthReasonKind.NoSuccessWithin,
                    Status = required.Status,
                    SucceededWithin = required.Within,
                    LastSucceededAtUtc = status?.LastSucceededAtUtc,
                    JudgedFromUtc = judgedFrom
                });
            }
        }

        // Stable, so reasons of equal status keep the order the kinds are declared in.
        reasons = [.. reasons.OrderBy(static reason => reason.Status)];

        return new JobHealth
        {
            Job = job,
            Status = reasons.Count == 0 ? HealthStatus.Healthy : reasons[0].Status,
            Reasons = reasons,
            Requirement = requirement,
            RunStatus = status
        };
    }

    /// <summary>
    /// The configured requirements by job; when a job is listed twice, the later entry wins.
    /// </summary>
    private static Dictionary<JobKey, JobSuccessRequirement> Configured(IReadOnlyCollection<RequiredJobOptions> configured)
    {
        Dictionary<JobKey, JobSuccessRequirement> requirements = [];
        foreach (RequiredJobOptions requirement in configured)
        {
            if (requirement is null)
            {
                continue;
            }

            requirements[new JobKey(requirement.Name, requirement.Group)] = new JobSuccessRequirement(requirement.SucceededWithin, requirement.Status);
        }

        return requirements;
    }

    /// <summary>
    /// The declared windows as of one reading.
    /// </summary>
    private sealed record RequirementIndex(DateTimeOffset ReadAtUtc, IReadOnlyDictionary<JobKey, JobSuccessRequirement> Requirements)
    {
        public bool IsFresh(DateTimeOffset now) => now >= ReadAtUtc && now - ReadAtUtc < IndexLifetime;
    }
}
