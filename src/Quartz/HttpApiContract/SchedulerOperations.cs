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

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Util;

namespace Quartz.HttpApiContract;

/// <summary>
/// What each route of the wire contract does: one method per route in <see cref="SchedulerRoutes" />,
/// from the scheduler and the request's shapes to the response's.
/// </summary>
/// <remarks>
/// <para>
/// The HTTP API's endpoints are one carrier of these and bind the request from a URL and a body; a
/// carrier with no HTTP binds the same shapes from the same route and calls the same method, so there is
/// one mapping of the contract onto <see cref="IScheduler" /> however a request arrives. A carrier keeps
/// what belongs to how it was reached: finding the scheduler, authorizing the caller, refusing what its
/// options refuse, and writing the answer.
/// </para>
/// <para>
/// Three things stay with the carrier on purpose. A read whose subject is absent answers
/// <see langword="null" />, and the carrier says <c>404</c> in its own terms. A job carried by a request is
/// turned into an <see cref="IJobDetail" /> by a function the carrier passes in, because
/// <see cref="JobDetailDto.AsIJobDetail" /> is <c>[RequiresUnreferencedCode]</c> and the carrier is where
/// that statement stops travelling. And the scheduler listing is filtered by a predicate the carrier
/// passes in, because who may see which scheduler is the carrier's to decide.
/// </para>
/// <para>
/// Every read that answers job data or a recorded input takes the <see cref="JobDataMask" /> of whoever asked, as a
/// required parameter, so that no carrier can forget it: which values a caller may see is the carrier's to decide, and
/// a carrier that puts none of them on its wire says so with <see cref="JobDataMask.None" /> (#4321).
/// </para>
/// <para>
/// A request the contract refuses as malformed raises <see cref="InvalidRequestException" />; everything
/// else a method raises is the scheduler's own.
/// </para>
/// </remarks>
internal static class SchedulerOperations
{
    // --- Schedulers ------------------------------------------------------------------------------------

    /// <summary>
    /// Every scheduler the container knows about that <paramref name="isVisible" /> lets the caller see,
    /// ordered by name. A registration nothing has built is listed with a null status.
    /// </summary>
    /// <remarks>
    /// The predicate is asked with each registration's key — its name and the target it is reached through —
    /// so that a policy deciding by target decides the listing the way it decides a request that names
    /// the target.
    /// </remarks>
    public static async ValueTask<SchedulerHeaderDto[]> GetAllSchedulers(
        ISchedulerRegistry schedulerRegistry,
        Func<SchedulerRef, CancellationToken, ValueTask<bool>> isVisible,
        CancellationToken cancellationToken)
    {
        List<SchedulerRegistration> registrations = await schedulerRegistry.QuerySchedulers(cancellationToken).ConfigureAwait(false);

        List<SchedulerHeaderDto> result = new(registrations.Count);
        foreach (SchedulerRegistration registration in registrations)
        {
            if (!await isVisible(new SchedulerRef(registration.Name, registration.Target), cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            result.Add(SchedulerHeaderDto.Create(registration));
        }

        return result.ToArray();
    }

    public static async ValueTask<SchedulerDto> GetSchedulerDetails(IScheduler scheduler, CancellationToken cancellationToken)
    {
        SchedulerMetadata metadata = await scheduler.GetMetadata(cancellationToken).ConfigureAwait(false);
        return SchedulerDto.Create(metadata);
    }

    public static SchedulerContextDto GetSchedulerContext(IScheduler scheduler)
    {
        return SchedulerContextDto.Create(scheduler.Context);
    }

    /// <summary>
    /// Starts the scheduler, after <paramref name="delay" /> when there is one.
    /// </summary>
    public static ValueTask Start(IScheduler scheduler, TimeSpan? delay, CancellationToken cancellationToken)
    {
        if (delay.HasValue)
        {
            return scheduler.StartDelayed(delay.Value, cancellationToken);
        }

        return scheduler.Start(cancellationToken);
    }

    public static ValueTask Standby(IScheduler scheduler, CancellationToken cancellationToken)
    {
        return scheduler.Standby(cancellationToken);
    }

    public static ValueTask Shutdown(IScheduler scheduler, bool waitForJobsToComplete, CancellationToken cancellationToken)
    {
        return scheduler.Shutdown(waitForJobsToComplete, cancellationToken);
    }

    public static ValueTask Clear(IScheduler scheduler, CancellationToken cancellationToken)
    {
        return scheduler.Clear(cancellationToken);
    }

    /// <summary>
    /// Pauses every trigger group. Details that say nothing are the reasonless pause, made through the
    /// reasonless member as before 4.3.
    /// </summary>
    public static ValueTask PauseAll(IScheduler scheduler, PauseDetails? details, CancellationToken cancellationToken)
    {
        return PauseDetails.SaysNothing(details)
            ? scheduler.PauseAll(cancellationToken)
            : scheduler.PauseAllWith(details, cancellationToken);
    }

    public static ValueTask ResumeAll(IScheduler scheduler, CancellationToken cancellationToken)
    {
        return scheduler.ResumeAll(cancellationToken);
    }

    /// <summary>
    /// The nodes of the cluster, this scheduler's own node first.
    /// </summary>
    public static async ValueTask<ClusterNodeDto[]> GetClusterNodes(IScheduler scheduler, CancellationToken cancellationToken)
    {
        List<ClusterNode> nodes = await scheduler.QueryClusterNodes(cancellationToken).ConfigureAwait(false);

        ClusterNodeDto[] result = new ClusterNodeDto[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            result[i] = ClusterNodeDto.Create(nodes[i]);
        }

        return result;
    }

    /// <summary>
    /// One page of what <paramref name="scheduler" /> has run, newest first, read from
    /// <paramref name="history" /> — the store the carrier decided holds this scheduler's history.
    /// </summary>
    /// <param name="scheduler">The scheduler whose history it is.</param>
    /// <param name="history">The store holding it.</param>
    /// <param name="listing">The page.</param>
    /// <param name="schedulerInstanceId">The node to narrow to, or <see langword="null" />.</param>
    /// <param name="jobContains">A job key fragment, or <see langword="null" />.</param>
    /// <param name="triggerContains">A trigger key fragment, or <see langword="null" />.</param>
    /// <param name="failedFinally">Whether to narrow to the occurrences that gave up, or to the rest.</param>
    /// <param name="filters">
    /// The 4.4 filters, one job, a fire-time window and a set of results, the 4.6 ones, one trigger and
    /// one firing, the 4.9 ones, the trigger's backfills, an origin and an exception type, and the 4.10 one, the
    /// runs with a failed item.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="InvalidRequestException">Half a job or trigger key, or a result that names nothing.</exception>
    public static async ValueTask<PagedResultDto<ExecutionHistoryEntryDto>> QueryExecutionHistory(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        ListingParameters listing,
        string? schedulerInstanceId,
        string? jobContains,
        string? triggerContains,
        bool? failedFinally,
        HistoryParameters filters,
        CancellationToken cancellationToken)
    {
        ExecutionHistoryQuery query = listing.Page(new ExecutionHistoryQuery
        {
            // The scheduler's own spelling of its name, so a route that named it in another case still
            // reads the rows it recorded.
            SchedulerName = scheduler.SchedulerName,
            SchedulerInstanceId = schedulerInstanceId,
            JobContains = jobContains,
            TriggerContains = triggerContains,
            FailedFinally = failedFinally,
            Job = filters.Job(),
            Trigger = filters.Trigger(),
            IncludeBackfills = filters.IncludeBackfills,
            FireInstanceId = filters.FireInstance(),
            FiredFrom = filters.FiredFrom,
            FiredBefore = filters.FiredBefore,
            Results = filters.ResultSet(),
            Origin = filters.OriginValue(),
            ExceptionType = filters.ExceptionTypeValue(),
            HasFailedItems = filters.FailedItems
        });

        PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(query, cancellationToken).ConfigureAwait(false);

        ExecutionHistoryEntryDto[] items = new ExecutionHistoryEntryDto[page.Items.Count];
        for (int i = 0; i < page.Items.Count; i++)
        {
            items[i] = ExecutionHistoryEntryDto.Create(page.Items[i]);
        }

        return new PagedResultDto<ExecutionHistoryEntryDto>(items, page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// One execution with its captured log and recorded input, or <see langword="null" /> when it was
    /// never recorded or has since been trimmed.
    /// </summary>
    public static async ValueTask<ExecutionHistoryEntryDto?> GetExecution(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        string entryId,
        JobDataMask mask,
        CancellationToken cancellationToken)
    {
        ExecutionHistoryEntry? entry = await history.GetExecution(scheduler.SchedulerName, entryId, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return null;
        }

        ExecutionHistoryEntryDto execution = ExecutionHistoryEntryDto.Create(entry, includeDetails: true);
        return execution.Input is null ? execution : execution with { Input = mask.MaskInput(execution.Input) };
    }

    /// <summary>
    /// One page of the firings <paramref name="scheduler" /> missed, newest first, with only the reasons
    /// <paramref name="filters" /> names — or, when it names none, only the ones a 4.3 client can read.
    /// </summary>
    /// <remarks>
    /// The store is asked for the reasons, and what it answers is filtered by them again: a store of an
    /// application's own that ignores <see cref="MisfireHistoryQuery.Reasons" /> then answers a short page,
    /// rather than a 4.3 client a row that fails its whole listing.
    /// </remarks>
    /// <exception cref="InvalidRequestException">Half a job or trigger key, or a reason that names nothing.</exception>
    public static async ValueTask<PagedResultDto<MisfireHistoryEntryDto>> QueryMisfireHistory(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        ListingParameters listing,
        string? schedulerInstanceId,
        string? triggerContains,
        HistoryParameters filters,
        CancellationToken cancellationToken)
    {
        IReadOnlyCollection<MisfireReason> asked = filters.ReasonSet();

        MisfireHistoryQuery query = listing.Page(new MisfireHistoryQuery
        {
            SchedulerName = scheduler.SchedulerName,
            SchedulerInstanceId = schedulerInstanceId,
            TriggerContains = triggerContains,
            Job = filters.Job(),
            Trigger = filters.Trigger(),
            IncludeBackfills = filters.IncludeBackfills,
            Reasons = asked
        });

        PagedResult<MisfireHistoryEntry> page = await history.QueryMisfires(query, cancellationToken).ConfigureAwait(false);

        List<MisfireHistoryEntryDto> items = new(page.Items.Count);
        foreach (MisfireHistoryEntry entry in page.Items)
        {
            if (asked.Contains(entry.Reason))
            {
                items.Add(MisfireHistoryEntryDto.Create(entry));
            }
        }

        return new PagedResultDto<MisfireHistoryEntryDto>(items.ToArray(), page.HasMore, page.TotalCount);
    }

    public static async ValueTask<MisfireCountResponse> CountMisfires(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        int count = await history.CountMisfires(scheduler.SchedulerName, since, cancellationToken).ConfigureAwait(false);
        return new MisfireCountResponse(count);
    }

    /// <summary>
    /// One page of the per-job run statuses <paramref name="history" /> keeps for the scheduler, by job
    /// group and then name; with <paramref name="failing" />, only the failing jobs or only the rest.
    /// </summary>
    /// <exception cref="NotSupportedException">The store keeps no per-job status.</exception>
    public static async ValueTask<PagedResultDto<JobRunStatusDto>> QueryJobRunStatuses(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        ListingParameters listing,
        bool? failing,
        CancellationToken cancellationToken)
    {
        JobRunStatusQuery query = listing.Page(new JobRunStatusQuery
        {
            SchedulerName = scheduler.SchedulerName,
            Failing = failing
        });

        PagedResult<JobRunStatus> page = await history.QueryJobRunStatuses(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<JobRunStatusDto>(page.Items.Select(JobRunStatusDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// One job's run status, or <see langword="null" /> when the store has recorded no run of it.
    /// </summary>
    /// <exception cref="NotSupportedException">The store keeps no per-job status.</exception>
    public static async ValueTask<JobRunStatusDto?> GetJobRunStatus(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        JobRunStatus? status = await history.GetJobRunStatus(scheduler.SchedulerName, jobKey, cancellationToken).ConfigureAwait(false);
        return status is null ? null : JobRunStatusDto.Create(status);
    }

    /// <summary>
    /// The run statuses of the jobs the request names, by job group and then name. A job with no recorded
    /// run is absent.
    /// </summary>
    /// <exception cref="NotSupportedException">The store keeps no per-job status.</exception>
    public static async ValueTask<JobRunStatusDto[]> FetchJobRunStatuses(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        JobKeySetRequest request,
        CancellationToken cancellationToken)
    {
        JobRunStatusQuery query = new()
        {
            SchedulerName = scheduler.SchedulerName,
            Jobs = request.Jobs.Select(x => x.AsJobKey()).ToArray(),
            Take = PagedQuery.All
        };

        PagedResult<JobRunStatus> page = await history.QueryJobRunStatuses(query, cancellationToken).ConfigureAwait(false);
        return page.Items.Select(JobRunStatusDto.Create).ToArray();
    }

    /// <summary>
    /// Which of the scheduler's jobs need attention, and why. Gravest first, then by group and name (#4502).
    /// </summary>
    /// <remarks>
    /// A scheduler reached through a proxy asks its host; a scheduler of this process, a window included, is judged
    /// here from <paramref name="history" />, read only then.
    /// </remarks>
    /// <exception cref="NotSupportedException">The history keeps no per-job status, or the host is older than 4.10.</exception>
    /// <remarks>
    /// The listing answers the jobs that need attention only, which is short by nature. How every job is, the healthy
    /// included, is read a page at a time with <see cref="FetchJobHealth" />.
    /// </remarks>
    public static async ValueTask<JobHealthDto[]> QueryJobHealth(
        IScheduler scheduler,
        Func<IExecutionHistoryStore> history,
        CancellationToken cancellationToken)
    {
        List<JobHealth> answer = await JobHealthReading.Read(
            scheduler,
            history,
            new JobHealthQuery(),
            cancellationToken).ConfigureAwait(false);

        return [.. answer.Select(JobHealthDto.Create)];
    }

    /// <summary>
    /// Which of the jobs the request names need attention, and why, or how every one of them is when it asks for the
    /// healthy too: the one read a page of jobs, or one job's page, makes (#4502).
    /// </summary>
    /// <remarks>
    /// A scheduler reached through a proxy asks its host; a scheduler of this process, a window included, is judged
    /// here from <paramref name="history" />, read only then.
    /// </remarks>
    /// <exception cref="NotSupportedException">The history keeps no per-job status, or the host is older than 4.10.</exception>
    public static async ValueTask<JobHealthDto[]> FetchJobHealth(
        IScheduler scheduler,
        Func<IExecutionHistoryStore> history,
        JobHealthFetchRequest request,
        CancellationToken cancellationToken)
    {
        List<JobHealth> answer = await JobHealthReading.Read(
            scheduler,
            history,
            new JobHealthQuery { Jobs = [.. request.Jobs.Select(static x => x.AsJobKey())], IncludeHealthy = request.IncludeHealthy },
            cancellationToken).ConfigureAwait(false);

        return [.. answer.Select(JobHealthDto.Create)];
    }

    /// <summary>
    /// One page of the per-trigger run statuses <paramref name="history" /> keeps for the scheduler, by trigger
    /// group and then name; with <paramref name="failing" />, only the failing triggers or only the rest.
    /// </summary>
    /// <exception cref="NotSupportedException">The store keeps no per-trigger status.</exception>
    public static async ValueTask<PagedResultDto<TriggerRunStatusDto>> QueryTriggerRunStatuses(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        ListingParameters listing,
        bool? failing,
        CancellationToken cancellationToken)
    {
        TriggerRunStatusQuery query = listing.Page(new TriggerRunStatusQuery
        {
            SchedulerName = scheduler.SchedulerName,
            Failing = failing
        });

        PagedResult<TriggerRunStatus> page = await history.QueryTriggerRunStatuses(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<TriggerRunStatusDto>(page.Items.Select(TriggerRunStatusDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// The run statuses of the triggers the request names, by trigger group and then name. A trigger with no
    /// recorded run is absent: the one read a listing makes for its page.
    /// </summary>
    /// <exception cref="NotSupportedException">The store keeps no per-trigger status.</exception>
    public static async ValueTask<TriggerRunStatusDto[]> FetchTriggerRunStatuses(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        TriggerKeySetRequest request,
        CancellationToken cancellationToken)
    {
        TriggerRunStatusQuery query = new()
        {
            SchedulerName = scheduler.SchedulerName,
            Triggers = request.Triggers.Select(x => x.AsTriggerKey()).ToArray(),
            Take = PagedQuery.All
        };

        PagedResult<TriggerRunStatus> page = await history.QueryTriggerRunStatuses(query, cancellationToken).ConfigureAwait(false);
        return page.Items.Select(TriggerRunStatusDto.Create).ToArray();
    }

    /// <summary>
    /// <paramref name="scheduler" />'s runs, counted by result and timed in buckets of fire time, read from
    /// <paramref name="history" /> and narrowed as the history listing narrows its page.
    /// </summary>
    /// <param name="scheduler">The scheduler whose runs they are.</param>
    /// <param name="history">The store holding them.</param>
    /// <param name="schedulerInstanceId">The node to narrow to, or <see langword="null" />.</param>
    /// <param name="jobContains">A job key fragment, or <see langword="null" />.</param>
    /// <param name="triggerContains">A trigger key fragment, or <see langword="null" />.</param>
    /// <param name="failedFinally">Whether to count the occurrences that gave up, or the rest.</param>
    /// <param name="filters">One job or one group, one trigger, one firing, a fire-time window and a set of results.</param>
    /// <param name="bucket">How much fire time a bucket covers; one hour when absent.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="InvalidRequestException">
    /// A job name without its group, half a trigger key, a result that names nothing, or a bucket shorter
    /// than a minute.
    /// </exception>
    public static async ValueTask<ExecutionStatisticsDto> QueryExecutionStatistics(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        string? schedulerInstanceId,
        string? jobContains,
        string? triggerContains,
        bool? failedFinally,
        HistoryParameters filters,
        TimeSpan? bucket,
        CancellationToken cancellationToken)
    {
        if (bucket < ExecutionStatisticsQuery.MinimumBucketSize)
        {
            throw new InvalidRequestException(
                $"bucket must be at least {ExecutionStatisticsQuery.MinimumBucketSize:c}, was {bucket:c}");
        }

        ExecutionStatisticsQuery query = StatisticsFilters(scheduler, schedulerInstanceId, jobContains, triggerContains, failedFinally, filters) with
        {
            BucketSize = bucket ?? TimeSpan.FromHours(1)
        };

        ExecutionStatistics statistics = await history.QueryExecutionStatistics(query, cancellationToken).ConfigureAwait(false);
        return ExecutionStatisticsDto.Create(statistics);
    }

    /// <summary>
    /// <paramref name="scheduler" />'s jobs ranked by their runs, read from <paramref name="history" /> and narrowed
    /// as <see cref="QueryExecutionStatistics" /> narrows what it counts.
    /// </summary>
    /// <param name="scheduler">The scheduler whose jobs they are.</param>
    /// <param name="history">The store holding their runs.</param>
    /// <param name="schedulerInstanceId">The node to narrow to, or <see langword="null" />.</param>
    /// <param name="jobContains">A job key fragment, or <see langword="null" />.</param>
    /// <param name="triggerContains">A trigger key fragment, or <see langword="null" />.</param>
    /// <param name="failedFinally">Whether to count the occurrences that gave up, or the rest.</param>
    /// <param name="filters">One job or one group, one trigger, one firing, a fire-time window and a set of results.</param>
    /// <param name="order">A <see cref="JobExecutionStatisticsOrder" /> name; the most failures when absent.</param>
    /// <param name="take">How many jobs.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="InvalidRequestException">
    /// A job name without its group, half a trigger key, a result or an order that names nothing, or a count of
    /// jobs out of range.
    /// </exception>
    public static async ValueTask<JobExecutionStatisticsDto> QueryJobExecutionStatistics(
        IScheduler scheduler,
        IExecutionHistoryStore history,
        string? schedulerInstanceId,
        string? jobContains,
        string? triggerContains,
        bool? failedFinally,
        HistoryParameters filters,
        string? order,
        int take,
        CancellationToken cancellationToken)
    {
        if (take is < 1 or > JobExecutionStatisticsQuery.MaximumTake)
        {
            throw new InvalidRequestException($"take must be from 1 to {JobExecutionStatisticsQuery.MaximumTake}, was {take}");
        }

        JobExecutionStatisticsOrder ranked = JobExecutionStatisticsOrder.MostFailures;
        if (!string.IsNullOrWhiteSpace(order) && (!Enum.TryParse(order.Trim(), ignoreCase: true, out ranked) || !Enum.IsDefined(ranked)))
        {
            throw new InvalidRequestException(
                $"Unknown order value '{order}'. Expected one of: {string.Join(", ", Enum.GetNames<JobExecutionStatisticsOrder>())}");
        }

        ExecutionStatisticsQuery counted = StatisticsFilters(scheduler, schedulerInstanceId, jobContains, triggerContains, failedFinally, filters);
        JobExecutionStatisticsQuery query = JobExecutionStatisticsQuery.Of(counted) with
        {
            Order = ranked,
            Take = take
        };

        JobExecutionStatistics statistics = await history.QueryJobExecutionStatistics(query, cancellationToken).ConfigureAwait(false);
        return JobExecutionStatisticsDto.Create(statistics);
    }

    /// <summary>The runs a statistics request counts, as its parameters narrow them.</summary>
    private static ExecutionStatisticsQuery StatisticsFilters(
        IScheduler scheduler,
        string? schedulerInstanceId,
        string? jobContains,
        string? triggerContains,
        bool? failedFinally,
        HistoryParameters filters)
    {
        (JobKey? job, string? jobGroup) = filters.JobOrGroup();

        return new ExecutionStatisticsQuery
        {
            SchedulerName = scheduler.SchedulerName,
            SchedulerInstanceId = schedulerInstanceId,
            JobContains = jobContains,
            TriggerContains = triggerContains,
            FailedFinally = failedFinally,
            Job = job,
            JobGroup = jobGroup,
            Trigger = filters.Trigger(),
            IncludeBackfills = filters.IncludeBackfills,
            FireInstanceId = filters.FireInstance(),
            FiredFrom = filters.FiredFrom,
            FiredBefore = filters.FiredBefore,
            Results = filters.ResultSet()
        };
    }

    public static async ValueTask<ExecutionLimitsResponse> GetExecutionLimits(IScheduler scheduler, CancellationToken cancellationToken)
    {
        ExecutionLimits? limits = await scheduler.GetExecutionLimits(cancellationToken).ConfigureAwait(false);
        Dictionary<string, ExecutionLimitDto>? dict = null;
        if (limits is not null && !limits.IsEmpty)
        {
            dict = new Dictionary<string, ExecutionLimitDto>();
            foreach (ExecutionGroupLimit limit in limits.Groups)
            {
                dict[limit.Group.ToConfigurationKey()] = new ExecutionLimitDto(limit.MaxConcurrent, limit.Scope);
            }
        }

        return new ExecutionLimitsResponse(dict, limits?.UsesTriggerGroupWhenUnset ?? false);
    }

    public static ValueTask SetExecutionLimits(IScheduler scheduler, SetExecutionLimitsRequest request, CancellationToken cancellationToken)
    {
        ExecutionLimits? limits = null;

        // A request that names no group and asks for no derivation is the one that clears the limits.
        // Asking for the derivation alone still configures something - every trigger is then limited
        // as though its trigger group were its execution group - so it is built rather than dropped.
        if (request.Limits is { Count: > 0 } || request.UseTriggerGroupWhenUnset)
        {
            ExecutionLimitsBuilder builder = ExecutionLimitsBuilder.Create();
            foreach (KeyValuePair<string, ExecutionLimitDto> kvp in request.Limits ?? [])
            {
                // The same reading the property bridge uses, prefix keys such as "tenant:*" included;
                // the request's validation has already refused what this would throw on.
                builder.ForConfigurationKey(kvp.Key, kvp.Value.MaxConcurrent, kvp.Value.Scope);
            }

            if (request.UseTriggerGroupWhenUnset)
            {
                builder.UseTriggerGroupWhenUnset();
            }

            limits = builder.Build();
        }

        return scheduler.SetExecutionLimits(limits, cancellationToken);
    }

    public static ValueTask ClearExecutionLimits(IScheduler scheduler, CancellationToken cancellationToken)
    {
        return scheduler.SetExecutionLimits(null, cancellationToken);
    }

    // --- Jobs ------------------------------------------------------------------------------------------

    public static async ValueTask<PagedResultDto<JobHeaderDto>> QueryJobs(IScheduler scheduler, ListingParameters listing, CancellationToken cancellationToken)
    {
        JobQuery query = listing.Page(new JobQuery
        {
            Group = listing.GroupFilter<JobKey>(),
            Name = listing.NameFilter<JobKey>(),
            IgnoreCase = listing.IgnoreCase
        });

        PagedResult<JobHeader> page = await scheduler.QueryJobs(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<JobHeaderDto>(page.Items.Select(JobHeaderDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    public static async ValueTask<JobDetailDto[]> FetchJobs(IScheduler scheduler, KeyDto[] keys, JobDataMask mask, CancellationToken cancellationToken)
    {
        JobKey[] jobKeys = keys.Select(x => x.AsJobKey()).ToArray();
        List<IJobDetail> jobDetails = await scheduler.GetJobDetails(jobKeys, cancellationToken).ConfigureAwait(false);
        return jobDetails.Select(jobDetail => Masked(jobDetail, mask)).ToArray();
    }

    /// <summary>
    /// The job, or <see langword="null" /> when there is none under <paramref name="jobKey" />.
    /// </summary>
    public static async ValueTask<JobDetailDto?> GetJobDetails(IScheduler scheduler, JobKey jobKey, JobDataMask mask, CancellationToken cancellationToken)
    {
        IJobDetail? jobDetail = await scheduler.GetJobDetail(jobKey, cancellationToken).ConfigureAwait(false);
        return jobDetail is null ? null : Masked(jobDetail, mask);
    }

    private static JobDetailDto Masked(IJobDetail jobDetail, JobDataMask mask)
    {
        JobDetailDto dto = JobDetailDto.Create(jobDetail);
        return dto with { JobDataMap = mask.Mask(dto.JobDataMap) };
    }

    private static async ValueTask<List<ITrigger>> Masked(ValueTask<List<ITrigger>> read, JobDataMask mask)
    {
        List<ITrigger> triggers = await read.ConfigureAwait(false);
        return mask.IsEmpty ? triggers : triggers.ConvertAll(trigger => mask.Mask(trigger));
    }

    public static async ValueTask<ExistsResponse> CheckJobExists(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        bool exists = await scheduler.Exists(jobKey, cancellationToken).ConfigureAwait(false);
        return new ExistsResponse(exists);
    }

    public static ValueTask<List<ITrigger>> GetJobTriggers(IScheduler scheduler, JobKey jobKey, JobDataMask mask, CancellationToken cancellationToken)
    {
        return Masked(scheduler.GetTriggersOfJob(jobKey, cancellationToken), mask);
    }

    /// <summary>
    /// One page of firings. The job filter applies only when both halves of the key are given.
    /// </summary>
    public static async ValueTask<PagedResultDto<FireInstanceDto>> QueryFireInstances(
        IScheduler scheduler,
        ListingParameters listing,
        string? jobName,
        string? jobGroup,
        string? schedulerInstanceId,
        CancellationToken cancellationToken)
    {
        FireInstanceQuery query = listing.Page(new FireInstanceQuery
        {
            TriggerGroup = listing.GroupFilter<TriggerKey>(),
            TriggerName = listing.NameFilter<TriggerKey>(),
            Job = jobName is not null && jobGroup is not null ? new JobKey(jobName, jobGroup) : null,
            SchedulerInstanceId = schedulerInstanceId
        });

        if (listing.StateNamed)
        {
            query = query with { State = listing.State };
        }

        PagedResult<FireInstance> page = await scheduler.QueryFireInstances(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<FireInstanceDto>(page.Items.Select(FireInstanceDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// The entries a running firing has logged after the reader's cursor, read in the process running it, as
    /// <see cref="FireInstanceLogs.Read" /> reads them (#4437).
    /// </summary>
    /// <exception cref="InvalidRequestException"><paramref name="after" /> is negative, or <paramref name="take" /> is not from 1 to 1000.</exception>
    public static async ValueTask<FireInstanceLogResponse> GetFireInstanceLog(
        IScheduler scheduler,
        string fireInstanceId,
        long after,
        int take,
        string? schedulerInstanceId,
        CancellationToken cancellationToken)
    {
        if (FireInstanceLogs.Refusal(after, take) is { } refusal)
        {
            throw new InvalidRequestException(refusal);
        }

        FireInstanceLog log = await FireInstanceLogs.Read(
            scheduler,
            new FireInstanceLogRequest(fireInstanceId, after, take, schedulerInstanceId),
            cancellationToken).ConfigureAwait(false);

        return FireInstanceLogResponse.Create(log);
    }

    /// <summary>
    /// What a running firing's log read answers through a store window: no process this one reaches runs the
    /// firing, so nothing is asked (#4437). The request is refused as the read would refuse it.
    /// </summary>
    /// <exception cref="InvalidRequestException"><paramref name="after" /> is negative, or <paramref name="take" /> is not from 1 to 1000.</exception>
    public static FireInstanceLogResponse GetFireInstanceLogThroughAWindow(long after, int take)
    {
        if (FireInstanceLogs.Refusal(after, take) is { } refusal)
        {
            throw new InvalidRequestException(refusal);
        }

        return FireInstanceLogResponse.Create(FireInstanceLogs.Unreachable(node: null, after));
    }

    /// <summary>
    /// Pauses a job's triggers. Details that say nothing are the reasonless pause.
    /// </summary>
    public static async ValueTask<OperationAppliedResponse> PauseJob(IScheduler scheduler, JobKey jobKey, PauseDetails? details, CancellationToken cancellationToken)
    {
        bool applied = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseJob(jobKey, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseJobWith(jobKey, details, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    /// <summary>
    /// Pauses the matching job groups. Details that say nothing are the reasonless pause.
    /// </summary>
    public static async ValueTask<AffectedGroupsResponse> PauseJobs(IScheduler scheduler, ListingParameters groups, PauseDetails? details, CancellationToken cancellationToken)
    {
        GroupMatcher<JobKey> matcher = groups.GroupFilter<JobKey>();
        List<string> pausedGroups = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseJobGroups(matcher, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseJobGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
        return new AffectedGroupsResponse([.. pausedGroups]);
    }

    /// <summary>
    /// Pauses a set of jobs. Details that say nothing are the reasonless key-set pause, made through the
    /// reasonless member as before 4.4.
    /// </summary>
    public static async ValueTask<AppliedJobKeysResponse> PauseJobKeys(IScheduler scheduler, JobKeySetPauseRequest request, PauseDetails? details, CancellationToken cancellationToken)
    {
        JobKey[] jobKeys = request.Jobs.Select(x => x.AsJobKey()).ToArray();
        List<JobKey> paused = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseJobs(jobKeys, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseJobsWith(jobKeys, details, cancellationToken).ConfigureAwait(false);
        return new AppliedJobKeysResponse([.. paused.Select(KeyDto.Create)]);
    }

    public static async ValueTask<OperationAppliedResponse> ResumeJob(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        bool applied = await scheduler.ResumeJob(jobKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    public static async ValueTask<AffectedGroupsResponse> ResumeJobs(IScheduler scheduler, ListingParameters groups, CancellationToken cancellationToken)
    {
        GroupMatcher<JobKey> matcher = groups.GroupFilter<JobKey>();
        List<string> resumedGroups = await scheduler.ResumeJobGroups(matcher, cancellationToken).ConfigureAwait(false);
        return new AffectedGroupsResponse([.. resumedGroups]);
    }

    public static async ValueTask<AppliedJobKeysResponse> ResumeJobKeys(IScheduler scheduler, JobKeySetRequest request, CancellationToken cancellationToken)
    {
        JobKey[] jobKeys = request.Jobs.Select(x => x.AsJobKey()).ToArray();
        List<JobKey> resumed = await scheduler.ResumeJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        return new AppliedJobKeysResponse([.. resumed.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Fires the job now with the body's job data, recording <paramref name="requestedBy" /> as who asked.
    /// </summary>
    /// <remarks>
    /// The requester goes on the firing's own copy of the data, after the carrier has judged the caller's data
    /// for the role it needs, so naming a requester never raises the role. A requester the body's data spelled
    /// itself is replaced, or dropped when <paramref name="requestedBy" /> is blank (#4504).
    /// </remarks>
    /// <param name="scheduler">The scheduler to fire the job on.</param>
    /// <param name="jobKey">The job to fire.</param>
    /// <param name="request">The body, or <see langword="null" /> for none.</param>
    /// <param name="requestedBy">
    /// Who asked: the body's <see cref="TriggerJobRequest.RequestedBy" />, else the carrier's authenticated
    /// caller; see <see cref="TriggerJobRequest.RequesterOf" />.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public static ValueTask TriggerJob(IScheduler scheduler, JobKey jobKey, TriggerJobRequest? request, string? requestedBy, CancellationToken cancellationToken)
    {
        return scheduler.TriggerJob(jobKey, new TriggerJobOptions { Data = request?.JobData, RequestedBy = requestedBy }, cancellationToken);
    }

    public static async ValueTask<OperationAppliedResponse> InterruptJob(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        bool interrupted = await scheduler.Interrupt(jobKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(interrupted);
    }

    public static async ValueTask<OperationAppliedResponse> InterruptJobInstance(IScheduler scheduler, string fireInstanceId, CancellationToken cancellationToken)
    {
        bool interrupted = await scheduler.InterruptFireInstance(fireInstanceId, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(interrupted);
    }

    public static async ValueTask<OperationAppliedResponse> DeleteJob(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        bool jobFound = await scheduler.DeleteJob(jobKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(jobFound);
    }

    /// <summary>
    /// Deletes a set of jobs, answering with the keys it deleted: a key that names no job is absent.
    /// </summary>
    public static async ValueTask<AppliedJobKeysResponse> DeleteJobs(IScheduler scheduler, DeleteJobsRequest request, CancellationToken cancellationToken)
    {
        JobKey[] jobKeys = request.Jobs.Select(x => x.AsJobKey()).ToArray();
        List<JobKey> deleted = await scheduler.DeleteJobs(jobKeys, cancellationToken).ConfigureAwait(false);
        return new AppliedJobKeysResponse([.. deleted.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Deletes every job in the matching groups, answering with the keys it deleted.
    /// </summary>
    public static async ValueTask<AppliedJobKeysResponse> DeleteJobsByGroup(IScheduler scheduler, ListingParameters groups, CancellationToken cancellationToken)
    {
        GroupMatcher<JobKey> matcher = groups.GroupFilter<JobKey>();
        List<JobKey> deleted = await scheduler.DeleteJobs(matcher, cancellationToken).ConfigureAwait(false);
        return new AppliedJobKeysResponse([.. deleted.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Adds the job the request carries, turned into a job detail by the carrier's
    /// <paramref name="toJobDetail" />.
    /// </summary>
    public static ValueTask AddJob(
        IScheduler scheduler,
        AddJobRequest request,
        Func<JobDetailDto, IJobDetail> toJobDetail,
        CancellationToken cancellationToken)
    {
        IJobDetail newJob = toJobDetail(request.Job);
        AddJobOptions options = new()
        {
            Replace = request.Replace,
            StoreNonDurableWhileAwaitingScheduling = request.StoreNonDurableWhileAwaitingScheduling.GetValueOrDefault(),
        };

        return scheduler.AddJob(newJob, options, cancellationToken);
    }

    public static async ValueTask<PagedResultDto<JobGroupDto>> QueryJobGroups(IScheduler scheduler, ListingParameters listing, bool? paused, CancellationToken cancellationToken)
    {
        JobGroupQuery query = listing.Page(new JobGroupQuery
        {
            Name = listing.NameFilter(),
            Paused = paused
        });

        PagedResult<JobGroup> page = await scheduler.QueryJobGroups(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<JobGroupDto>(page.Items.Select(JobGroupDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// Whether the job group is paused, and what its pause recorded.
    /// </summary>
    public static async ValueTask<GroupPausedResponse> IsJobGroupPaused(IScheduler scheduler, string jobGroup, CancellationToken cancellationToken)
    {
        bool paused = await scheduler.IsJobGroupPaused(jobGroup, cancellationToken).ConfigureAwait(false);
        PauseInfo? pause = paused ? await scheduler.GetJobGroupPause(jobGroup, cancellationToken).ConfigureAwait(false) : null;
        return new GroupPausedResponse(paused, PauseDto.Create(pause));
    }

    // --- Triggers --------------------------------------------------------------------------------------

    public static async ValueTask<PagedResultDto<TriggerHeaderDto>> QueryTriggers(
        IScheduler scheduler,
        ListingParameters listing,
        JobKey? job,
        string? calendarName,
        TriggerState? state,
        DateTimeOffset? nextFireTimeBefore,
        CancellationToken cancellationToken)
    {
        TriggerQuery query = listing.Page(new TriggerQuery
        {
            Group = listing.GroupFilter<TriggerKey>(),
            Name = listing.NameFilter<TriggerKey>(),
            IgnoreCase = listing.IgnoreCase,
            Job = job,
            CalendarName = calendarName,
            State = state,
            NextFireTimeBefore = nextFireTimeBefore
        });

        // Each row's schedule in words, from the page's triggers read in one go: a listing consumer gets the
        // text without reading every trigger back itself, and a scheduler proxied here passes its own along.
        PagedResult<DescribedTriggerHeader> page = await DescribedTriggerListing.Query(scheduler, query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<TriggerHeaderDto>(page.Items.Select(TriggerHeaderDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    public static ValueTask<List<ITrigger>> FetchTriggers(IScheduler scheduler, KeyDto[] keys, JobDataMask mask, CancellationToken cancellationToken)
    {
        TriggerKey[] triggerKeys = keys.Select(x => x.AsTriggerKey()).ToArray();
        return Masked(scheduler.GetTriggers(triggerKeys, cancellationToken), mask);
    }

    /// <summary>
    /// The trigger, or <see langword="null" /> when there is none under <paramref name="triggerKey" />.
    /// </summary>
    public static async ValueTask<ITrigger?> GetTrigger(IScheduler scheduler, TriggerKey triggerKey, JobDataMask mask, CancellationToken cancellationToken)
    {
        ITrigger? trigger = await scheduler.GetTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        return trigger is null ? null : mask.Mask(trigger);
    }

    public static async ValueTask<ExistsResponse> CheckTriggerExists(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        bool exists = await scheduler.Exists(triggerKey, cancellationToken).ConfigureAwait(false);
        return new ExistsResponse(exists);
    }

    /// <summary>
    /// The trigger's state, what its pause recorded when it is paused, and whether the next start stores it again.
    /// </summary>
    public static async ValueTask<TriggerStateDto> GetTriggerState(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        TriggerState state = await scheduler.GetTriggerState(triggerKey, cancellationToken).ConfigureAwait(false);

        // Asked only of a paused trigger: nothing else has a pause to report.
        PauseInfo? pause = state == TriggerState.Paused
            ? await scheduler.GetTriggerPause(triggerKey, cancellationToken).ConfigureAwait(false)
            : null;

        // Asked only of a trigger there is: there is nothing to edit otherwise (#4412).
        bool? declaredAtStartup = state == TriggerState.None
            ? null
            : await StartupDeclarations.IsDeclaredAtStartup(scheduler, triggerKey, cancellationToken).ConfigureAwait(false);

        return new TriggerStateDto(state, PauseDto.Create(pause), declaredAtStartup);
    }

    /// <summary>
    /// The trigger's next <paramref name="count" /> fire times, as
    /// <see cref="SchedulerFireTimesExtensions.GetUpcomingFireTimes" /> computes them, or
    /// <see langword="null" /> when there is no trigger under <paramref name="triggerKey" />.
    /// </summary>
    /// <exception cref="InvalidRequestException"><paramref name="count" /> is not from 1 to 100.</exception>
    public static async ValueTask<TriggerFireTimesResponse?> GetTriggerFireTimes(IScheduler scheduler, TriggerKey triggerKey, int count, CancellationToken cancellationToken)
    {
        if (UpcomingFireTimes.CountRefusal(count) is { } refusal)
        {
            throw new InvalidRequestException(refusal);
        }

        List<DateTimeOffset>? fireTimes = await scheduler.GetUpcomingFireTimes(triggerKey, count, cancellationToken).ConfigureAwait(false);
        return fireTimes is null ? null : new TriggerFireTimesResponse([.. fireTimes]);
    }

    /// <summary>
    /// Every fire of every trigger in [<paramref name="from" />, <paramref name="to" />), earliest first, as
    /// <see cref="UpcomingFires.Query" /> computes it where the scheduler is.
    /// </summary>
    /// <remarks>
    /// <paramref name="maxPageSize" /> is the carrier's page cap, which lowers the most fires an answer holds as it
    /// does a listing's page: an absent <paramref name="take" /> is that many, and a larger one is refused naming the
    /// option. Zero is no cap beyond <see cref="UpcomingFires.MaxTake" />.
    /// </remarks>
    /// <exception cref="InvalidRequestException">
    /// <paramref name="to" /> is missing, <paramref name="take" /> is out of range, or the window is refused: it does
    /// not end after now, is longer than seven days, or ends more than thirty days ahead.
    /// </exception>
    public static async ValueTask<UpcomingFiresResponse> QueryUpcomingFires(
        IScheduler scheduler,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? take,
        string? groupContains,
        int maxPageSize,
        CancellationToken cancellationToken)
    {
        if (to is null)
        {
            throw new InvalidRequestException("to is required: the end of the window, excluded");
        }

        UpcomingFiresQuery query = new(from, to.Value, groupContains, UpcomingFiresTake(take, maxPageSize));
        UpcomingFiresOutcome outcome = await UpcomingFires.Query(scheduler, query, cancellationToken).ConfigureAwait(false);
        if (outcome.Refusal is { } refusal)
        {
            throw new InvalidRequestException(refusal);
        }

        return UpcomingFiresResponse.Create(outcome.Result!);
    }

    /// <summary>
    /// How many fires an agenda answers: <paramref name="take" />, or the most the carrier allows when it is absent
    /// or <c>all</c>, as a listing's page is read.
    /// </summary>
    /// <exception cref="InvalidRequestException">
    /// <paramref name="take" /> is neither a number nor <c>all</c>, or is above <paramref name="maxPageSize" />.
    /// </exception>
    private static int UpcomingFiresTake(string? take, int maxPageSize)
    {
        int maxTake = maxPageSize > 0 ? Math.Min(UpcomingFires.MaxTake, maxPageSize) : UpcomingFires.MaxTake;
        if (string.IsNullOrWhiteSpace(take) || string.Equals(take, HttpApiConstants.AllItems, StringComparison.OrdinalIgnoreCase))
        {
            return maxTake;
        }

        if (!int.TryParse(take, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            throw new InvalidRequestException(
                $"take must be a number from 1 to {maxTake.ToString(CultureInfo.InvariantCulture)}, or '{HttpApiConstants.AllItems}' for as many as the server answers");
        }

        if (parsed > maxTake && maxTake < UpcomingFires.MaxTake)
        {
            throw new InvalidRequestException(
                $"take must be at most {maxTake.ToString(CultureInfo.InvariantCulture)}, the server's MaxPageSize, was {parsed.ToString(CultureInfo.InvariantCulture)}. "
                + $"Ask for '{HttpApiConstants.AllItems}' to take as many as the server answers, or raise MaxPageSize.");
        }

        // Refused here, with the most this carrier answers, rather than by the computation with the most any does.
        if (parsed < 1)
        {
            throw new InvalidRequestException(
                $"take must be from 1 to {maxTake.ToString(CultureInfo.InvariantCulture)}, was {parsed.ToString(CultureInfo.InvariantCulture)}.");
        }

        return parsed;
    }

    public static async ValueTask<OperationAppliedResponse> ResetTriggerFromErrorState(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        bool applied = await scheduler.ResetTriggerFromErrorState(triggerKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    public static async ValueTask<AppliedTriggerKeysResponse> ResetTriggerKeysFromErrorState(IScheduler scheduler, TriggerKeySetRequest request, CancellationToken cancellationToken)
    {
        TriggerKey[] triggerKeys = request.Triggers.Select(x => x.AsTriggerKey()).ToArray();
        List<TriggerKey> reset = await scheduler.ResetTriggersFromErrorState(triggerKeys, cancellationToken).ConfigureAwait(false);
        return new AppliedTriggerKeysResponse([.. reset.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Pauses a trigger. Details that say nothing are the reasonless pause.
    /// </summary>
    public static async ValueTask<OperationAppliedResponse> PauseTrigger(IScheduler scheduler, TriggerKey triggerKey, PauseDetails? details, CancellationToken cancellationToken)
    {
        bool applied = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseTrigger(triggerKey, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseTriggerWith(triggerKey, details, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    /// <summary>
    /// Pauses the matching trigger groups. Details that say nothing are the reasonless pause.
    /// </summary>
    public static async ValueTask<AffectedGroupsResponse> PauseTriggers(IScheduler scheduler, ListingParameters groups, PauseDetails? details, CancellationToken cancellationToken)
    {
        GroupMatcher<TriggerKey> matcher = groups.GroupFilter<TriggerKey>();
        List<string> pausedGroups = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseTriggerGroups(matcher, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseTriggerGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
        return new AffectedGroupsResponse([.. pausedGroups]);
    }

    /// <summary>
    /// Pauses a set of triggers. Details that say nothing are the reasonless key-set pause, made through the
    /// reasonless member as before 4.4.
    /// </summary>
    public static async ValueTask<AppliedTriggerKeysResponse> PauseTriggerKeys(IScheduler scheduler, TriggerKeySetPauseRequest request, PauseDetails? details, CancellationToken cancellationToken)
    {
        TriggerKey[] triggerKeys = request.Triggers.Select(x => x.AsTriggerKey()).ToArray();
        List<TriggerKey> paused = PauseDetails.SaysNothing(details)
            ? await scheduler.PauseTriggers(triggerKeys, cancellationToken).ConfigureAwait(false)
            : await scheduler.PauseTriggersWith(triggerKeys, details, cancellationToken).ConfigureAwait(false);
        return new AppliedTriggerKeysResponse([.. paused.Select(KeyDto.Create)]);
    }

    public static async ValueTask<OperationAppliedResponse> ResumeTrigger(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        bool applied = await scheduler.ResumeTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    public static async ValueTask<AffectedGroupsResponse> ResumeTriggers(IScheduler scheduler, ListingParameters groups, CancellationToken cancellationToken)
    {
        GroupMatcher<TriggerKey> matcher = groups.GroupFilter<TriggerKey>();
        List<string> resumedGroups = await scheduler.ResumeTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
        return new AffectedGroupsResponse([.. resumedGroups]);
    }

    public static async ValueTask<AppliedTriggerKeysResponse> ResumeTriggerKeys(IScheduler scheduler, TriggerKeySetRequest request, CancellationToken cancellationToken)
    {
        TriggerKey[] triggerKeys = request.Triggers.Select(x => x.AsTriggerKey()).ToArray();
        List<TriggerKey> resumed = await scheduler.ResumeTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
        return new AppliedTriggerKeysResponse([.. resumed.Select(KeyDto.Create)]);
    }

    public static async ValueTask<PagedResultDto<TriggerGroupDto>> QueryTriggerGroups(IScheduler scheduler, ListingParameters listing, bool? paused, CancellationToken cancellationToken)
    {
        TriggerGroupQuery query = listing.Page(new TriggerGroupQuery
        {
            Name = listing.NameFilter(),
            Paused = paused
        });

        PagedResult<TriggerGroup> page = await scheduler.QueryTriggerGroups(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<TriggerGroupDto>(page.Items.Select(TriggerGroupDto.Create).ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// Whether the trigger group is paused, and what its pause recorded.
    /// </summary>
    public static async ValueTask<GroupPausedResponse> IsTriggerGroupPaused(IScheduler scheduler, string triggerGroup, CancellationToken cancellationToken)
    {
        bool paused = await scheduler.IsTriggerGroupPaused(triggerGroup, cancellationToken).ConfigureAwait(false);
        PauseInfo? pause = paused ? await scheduler.GetTriggerGroupPause(triggerGroup, cancellationToken).ConfigureAwait(false) : null;
        return new GroupPausedResponse(paused, PauseDto.Create(pause));
    }

    /// <summary>
    /// Schedules the request's trigger, with the job it carries when it carries one — turned into a job
    /// detail by the carrier's <paramref name="toJobDetail" /> — and under its conflict mode when it names
    /// one.
    /// </summary>
    /// <param name="scheduler">The scheduler to schedule on.</param>
    /// <param name="request">The body.</param>
    /// <param name="toJobDetail">The carrier's conversion of the body's job.</param>
    /// <param name="authenticatedUser">
    /// The caller's name, the requester of a paused schedule whose body gives a reason and names none.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public static async ValueTask<ScheduleJobResponse> ScheduleJob(
        IScheduler scheduler,
        ScheduleJobRequest request,
        Func<JobDetailDto, IJobDetail> toJobDetail,
        string? authenticatedUser,
        CancellationToken cancellationToken)
    {
        // Validation has refused onConflict beside a job, and beside paused, so this is a trigger
        // scheduled on its own.
        if (request.OnConflict is { } onConflict)
        {
            ScheduleTriggerResult result = await scheduler.ScheduleTrigger(request.Trigger, onConflict, cancellationToken).ConfigureAwait(false);
            return new ScheduleJobResponse(result.NextFireTimeUtc) { Outcome = result.Outcome };
        }

        ScheduleJobOptions options = request.AsOptions(authenticatedUser);

        if (request.Job is null)
        {
            DateTimeOffset firstFireTime = await scheduler.ScheduleJob(request.Trigger, options, cancellationToken).ConfigureAwait(false);
            return new ScheduleJobResponse(firstFireTime);
        }

        IJobDetail jobDetail = toJobDetail(request.Job);
        DateTimeOffset firstFireTimeWithJob = await scheduler.ScheduleJob(jobDetail, request.Trigger, options, cancellationToken).ConfigureAwait(false);
        return new ScheduleJobResponse(firstFireTimeWithJob);
    }

    /// <summary>
    /// Schedules every job the request carries with its triggers. Every job is converted before any of
    /// them is stored, so one refused type name refuses the whole batch rather than half of it.
    /// </summary>
    public static ValueTask ScheduleJobs(
        IScheduler scheduler,
        ScheduleJobsRequest request,
        Func<JobDetailDto, IJobDetail> toJobDetail,
        string? authenticatedUser,
        CancellationToken cancellationToken)
    {
        Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> jobsAndTriggers = new();
        foreach ((JobDetailDto jobDetailDto, ITrigger[] triggers) in request.JobsAndTriggers)
        {
            IJobDetail jobDetail = toJobDetail(jobDetailDto);
            jobsAndTriggers.Add(jobDetail, triggers);
        }

        return scheduler.ScheduleJobs(jobsAndTriggers, request.AsOptions(authenticatedUser), cancellationToken);
    }

    public static async ValueTask<OperationAppliedResponse> UnscheduleJob(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        bool triggerFound = await scheduler.UnscheduleJob(triggerKey, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(triggerFound);
    }

    /// <summary>
    /// Unschedules a set of triggers, answering with the keys it removed: a key that names no trigger is
    /// absent.
    /// </summary>
    public static async ValueTask<AppliedTriggerKeysResponse> UnscheduleJobs(IScheduler scheduler, UnscheduleJobsRequest request, CancellationToken cancellationToken)
    {
        TriggerKey[] triggerKeys = request.Triggers.Select(x => x.AsTriggerKey()).ToArray();
        List<TriggerKey> unscheduled = await scheduler.UnscheduleJobs(triggerKeys, cancellationToken).ConfigureAwait(false);
        return new AppliedTriggerKeysResponse([.. unscheduled.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Removes every trigger in the matching groups, answering with the keys it removed.
    /// </summary>
    public static async ValueTask<AppliedTriggerKeysResponse> UnscheduleJobsByGroup(IScheduler scheduler, ListingParameters groups, CancellationToken cancellationToken)
    {
        GroupMatcher<TriggerKey> matcher = groups.GroupFilter<TriggerKey>();
        List<TriggerKey> unscheduled = await scheduler.UnscheduleJobs(matcher, cancellationToken).ConfigureAwait(false);
        return new AppliedTriggerKeysResponse([.. unscheduled.Select(KeyDto.Create)]);
    }

    /// <summary>
    /// Replaces the trigger with the request's, keeping its pause or storing one when the body asks (#4581).
    /// </summary>
    /// <param name="scheduler">The scheduler to reschedule on.</param>
    /// <param name="triggerKey">The trigger to replace.</param>
    /// <param name="request">The body.</param>
    /// <param name="authenticatedUser">
    /// The caller's name, the requester of a pause whose body gives a reason and names none.
    /// </param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public static async ValueTask<RescheduleJobResponse> RescheduleJob(
        IScheduler scheduler,
        TriggerKey triggerKey,
        RescheduleJobRequest request,
        string? authenticatedUser,
        CancellationToken cancellationToken)
    {
        // A body that asks for nothing is the reschedule it always was, through the member it always called.
        RescheduleJobOptions options = request.AsOptions(authenticatedUser);
        DateTimeOffset? firstFireTimeUtc = options.SaysNothing
            ? await scheduler.RescheduleJob(triggerKey, request.NewTrigger, cancellationToken).ConfigureAwait(false)
            : await scheduler.RescheduleJobWith(triggerKey, request.NewTrigger, options, cancellationToken).ConfigureAwait(false);
        return new RescheduleJobResponse(firstFireTimeUtc);
    }

    /// <summary>
    /// Edits a trigger's details in place, without touching its fire times or its state.
    /// </summary>
    public static async ValueTask<OperationAppliedResponse> UpdateTriggerDetails(IScheduler scheduler, TriggerKey triggerKey, UpdateTriggerDetailsRequest request, CancellationToken cancellationToken)
    {
        bool applied = await scheduler.UpdateTriggerDetails(triggerKey, request.AsUpdate(), cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(applied);
    }

    /// <summary>
    /// Backfills the trigger over the request's range, as
    /// <see cref="SchedulerBackfillExtensions.Backfill" /> does, or answers <see langword="null" /> when there
    /// is no trigger under <paramref name="triggerKey" />.
    /// </summary>
    /// <remarks>
    /// The extension's own run, which answers its refusals — an empty range, one reaching past the
    /// scheduler's current time, more slots than the options allow, an option out of range — rather than
    /// throwing them. Each is the request's, decided before anything is written, and is raised as
    /// <see cref="InvalidRequestException" /> with the extension's words. The scheduler's own failures while
    /// scheduling stay its own. The backfill's requester is the body's, else <c>authenticatedUser</c> (#4504).
    /// </remarks>
    public static async ValueTask<BackfillResponse?> BackfillTrigger(
        IScheduler scheduler,
        TriggerKey triggerKey,
        BackfillRequest request,
        string? authenticatedUser,
        CancellationToken cancellationToken)
    {
        BackfillOutcome outcome = await Backfilling.Run(
            scheduler,
            triggerKey,
            request.From.GetValueOrDefault(),
            request.To.GetValueOrDefault(),
            request.AsOptions(authenticatedUser),
            cancellationToken).ConfigureAwait(false);

        if (outcome.Refusal is { } refusal)
        {
            throw new InvalidRequestException(refusal.Reason);
        }

        return outcome.Result is { } result ? BackfillResponse.Create(result) : null;
    }

    // --- Calendars -------------------------------------------------------------------------------------

    public static async ValueTask<PagedResultDto<string>> QueryCalendarNames(IScheduler scheduler, ListingParameters listing, CancellationToken cancellationToken)
    {
        CalendarQuery query = listing.Page(new CalendarQuery
        {
            Name = listing.NameFilter()
        });

        PagedResult<string> page = await scheduler.QueryCalendarNames(query, cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<string>(page.Items.ToArray(), page.HasMore, page.TotalCount);
    }

    /// <summary>
    /// The calendar, or <see langword="null" /> when there is none under <paramref name="calendarName" />.
    /// </summary>
    public static ValueTask<ICalendar?> GetCalendar(IScheduler scheduler, string calendarName, CancellationToken cancellationToken)
    {
        return scheduler.GetCalendar(calendarName, cancellationToken);
    }

    public static async ValueTask<ExistsResponse> CheckCalendarExists(IScheduler scheduler, string calendarName, CancellationToken cancellationToken)
    {
        bool exists = await scheduler.Exists(calendarName, cancellationToken).ConfigureAwait(false);
        return new ExistsResponse(exists);
    }

    public static ValueTask AddCalendar(IScheduler scheduler, AddCalendarRequest request, CancellationToken cancellationToken)
    {
        return scheduler.AddCalendar(
            request.CalendarName,
            request.Calendar,
            new AddCalendarOptions { Replace = request.Replace, UpdateTriggers = request.UpdateTriggers },
            cancellationToken);
    }

    public static async ValueTask<OperationAppliedResponse> DeleteCalendar(IScheduler scheduler, string calendarName, CancellationToken cancellationToken)
    {
        bool calendarFound = await scheduler.DeleteCalendar(calendarName, cancellationToken).ConfigureAwait(false);
        return new OperationAppliedResponse(calendarFound);
    }
}
