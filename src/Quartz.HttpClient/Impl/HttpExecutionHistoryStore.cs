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
using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Serialization.SystemTextJson;

namespace Quartz.Impl;

/// <summary>
/// Reads the execution history of a scheduler in another process through the Quartz HTTP API.
/// </summary>
/// <remarks>
/// <para>
/// The reading half of <see cref="IExecutionHistoryStore" /> and nothing else: history is recorded where
/// the scheduler runs, by the recorder in that process, so the two writers raise
/// <see cref="NotSupportedException" /> rather than inventing a way to push rows over a wire.
/// </para>
/// <para>
/// A target whose API predates the history routes answers <c>404</c> with no problem details, which is
/// reported as <see cref="NotSupportedException" /> too — "this target serves no history" is a fact a
/// caller can render, where an exception about a missing route is not. It is not confused with the
/// <c>404</c> that names an unknown scheduler: that one carries problem details and arrives as
/// <see cref="HttpClientException" />, which still propagates. A host whose history store cannot answer a read
/// answers <c>501</c>, which is raised as <see cref="NotSupportedException" /> in the host's words.
/// </para>
/// <para>
/// A host ignores the query parameters it does not know, and would answer a filtered read with rows the
/// filter excludes. So before the first read that carries a 4.4 filter, the first run statistics read, and
/// the first read by trigger or firing, the host's version is read from <c>GET …/schedulers/{name}</c>, and
/// a host older than 4.4 — 4.6 for a trigger or a firing, 4.9 for an origin, an exception type or a
/// trigger's backfills — is refused with
/// <see cref="NotSupportedException" /> before anything is sent.
/// </para>
/// <para>
/// A row from a newer host that carries a name this client does not know is read as far as it can be: a
/// result it cannot name is no result, as on a row written before 4.4, and a misfire reason or a status's
/// last result it cannot name leaves that one row out of the page, with a line in the log.
/// </para>
/// </remarks>
internal sealed class HttpExecutionHistoryStore : IExecutionHistoryStore
{
    /// <summary>
    /// The first version whose history routes read the 4.4 filters.
    /// </summary>
    private static readonly Version FirstFilteringVersion = new(4, 4);

    /// <summary>
    /// The first version whose executions route reads the trigger and firing filters.
    /// </summary>
    private static readonly Version FirstExactLookupVersion = new(4, 6);

    /// <summary>
    /// The first version whose executions route reads the origin and exception-type filters, and whose history
    /// routes read <c>includeBackfills</c>.
    /// </summary>
    private static readonly Version FirstOriginVersion = new(4, 9);

    /// <summary>
    /// The first version whose executions route reads the failed-items filter, and whose rows carry items.
    /// </summary>
    private static readonly Version FirstItemsVersion = new(4, 10);

    /// <summary>
    /// The most keys one status fetch may carry, as the host enforces it.
    /// </summary>
    private const int MaxKeysPerFetch = 1000;

    /// <summary>
    /// What a read of the rows says a host does not do, when its store cannot answer and the host gave no words.
    /// </summary>
    private const string KeepsNoHistory = "keeps no history it can read";

    /// <summary>
    /// What a per-job status read says a host does not serve.
    /// </summary>
    private static readonly Unserved RunStatus = new(
        "keeps no per-job run status",
        "serves no per-job run status",
        "4.4",
        "read its jobs' run statuses");

    /// <summary>
    /// What a per-trigger status read says a host does not serve.
    /// </summary>
    private static readonly Unserved TriggerStatus = new(
        "keeps no per-trigger run status",
        "serves no per-trigger run status",
        "4.9",
        "read its triggers' run statuses");

    /// <summary>
    /// What a statistics read says a host does not serve.
    /// </summary>
    private static readonly Unserved RunStatistics = new(
        "cannot count its runs over time",
        "serves no run statistics",
        "4.4",
        "count its runs over time");

    /// <summary>
    /// What a ranking of jobs says a host does not serve.
    /// </summary>
    private static readonly Unserved JobRanking = new(
        "cannot rank its jobs by their runs",
        "serves no ranking of jobs",
        "4.11",
        "rank its jobs by their runs");

    private readonly string schedulerName;
    private readonly WireClient wire;

    /// <summary>
    /// The newest version the host has reported, or <see langword="null" /> before it has been asked.
    /// </summary>
    /// <remarks>
    /// A host is asked again whenever a read needs more than this, so a host upgraded under a reader that
    /// keeps running is noticed; a host is not downgraded in place.
    /// </remarks>
    private volatile Version? hostVersion;

    /// <param name="schedulerName">The remote scheduler's name, which every request is addressed to.</param>
    /// <param name="httpClient">The client to call the remote scheduler with.</param>
    /// <param name="jsonSerializerOptions">
    /// Optional serializer options. A copy is taken and Quartz's own converters are added to the copy, so
    /// the instance passed in is left untouched.
    /// </param>
    /// <param name="logger">
    /// Where a row left out of a listing for a name this client does not know is reported;
    /// <see langword="null" /> for whatever <c>LogProvider</c> was given.
    /// </param>
    /// <param name="gatewayTarget">
    /// The host's target the scheduler is behind — <see cref="HttpClientOptions.GatewayTarget" /> — which every
    /// read names and every success must echo; <see langword="null" /> for the host's own scheduler.
    /// </param>
    public HttpExecutionHistoryStore(
        string schedulerName,
        HttpClient httpClient,
        JsonSerializerOptions? jsonSerializerOptions = null,
        ILogger? logger = null,
        string? gatewayTarget = null)
        : this(schedulerName, new HttpWireTransport(httpClient ?? throw new ArgumentNullException(nameof(httpClient)), gatewayTarget), jsonSerializerOptions, logger)
    {
    }

    /// <param name="schedulerName">The remote scheduler's name, which every request is addressed to.</param>
    /// <param name="transport">
    /// What carries the requests to the remote scheduler and its answers back: HTTP, or the connection an
    /// agent dialled out on.
    /// </param>
    /// <param name="jsonSerializerOptions">Optional serializer options, copied as the public constructor copies them.</param>
    /// <param name="logger">Where a row left out of a listing is reported; <see langword="null" /> for <c>LogProvider</c>'s.</param>
    internal HttpExecutionHistoryStore(
        string schedulerName,
        IWireTransport transport,
        JsonSerializerOptions? jsonSerializerOptions = null,
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schedulerName);
        ArgumentNullException.ThrowIfNull(transport);

        this.schedulerName = schedulerName;

        JsonSerializerOptions serializerOptions = jsonSerializerOptions is null
            ? new JsonSerializerOptions(JsonSerializerDefaults.Web)
            : new JsonSerializerOptions(jsonSerializerOptions);

        serializerOptions.ConfigureClientWireFormat(
            new SystemTextJsonSerializerRegistry(),
            new UnknownWireNames(logger ?? HttpClientLog.Fallback(), schedulerName));

        wire = new WireClient(transport, serializerOptions);
    }

    /// <summary>
    /// Not supported: history is recorded where the scheduler runs.
    /// </summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public ValueTask AddExecution(ExecutionHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        throw RecordedElsewhere(nameof(AddExecution));
    }

    /// <summary>
    /// Not supported: history is recorded where the scheduler runs.
    /// </summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public ValueTask AddMisfire(MisfireHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        throw RecordedElsewhere(nameof(AddMisfire));
    }

    /// <remarks>
    /// <see cref="ExecutionHistoryQuery.Job" />, <see cref="ExecutionHistoryQuery.FiredFrom" />,
    /// <see cref="ExecutionHistoryQuery.FiredBefore" /> and <see cref="ExecutionHistoryQuery.Results" /> need
    /// a host at 4.4 or later, <see cref="ExecutionHistoryQuery.Trigger" /> and
    /// <see cref="ExecutionHistoryQuery.FireInstanceId" /> one at 4.6 or later, and
    /// <see cref="ExecutionHistoryQuery.Origin" />, <see cref="ExecutionHistoryQuery.ExceptionType" /> and a
    /// trigger's <see cref="ExecutionHistoryQuery.IncludeBackfills" /> one at 4.9 or later, and
    /// <see cref="ExecutionHistoryQuery.HasFailedItems" /> one at 4.10 or later; each raises
    /// <see cref="NotSupportedException" /> against an older one. An empty
    /// <see cref="ExecutionHistoryQuery.Results" /> lists nothing, and is answered without asking.
    /// </remarks>
    public async ValueTask<PagedResult<ExecutionHistoryEntry>> QueryExecutions(ExecutionHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Results is { Count: 0 })
        {
            return Nothing<ExecutionHistoryEntry>(query);
        }

        await RequireBackfills(query.Trigger, query.IncludeBackfills, cancellationToken).ConfigureAwait(false);
        await RequireLookups(query.Trigger, query.FireInstanceId, cancellationToken).ConfigureAwait(false);

        if (query.Job is not null || query.FiredFrom is not null || query.FiredBefore is not null || query.Results is not null)
        {
            await RequireFilters("job, fire time and result", cancellationToken).ConfigureAwait(false);
        }

        if (query.Origin is not null || !string.IsNullOrWhiteSpace(query.ExceptionType))
        {
            await RequireOriginFilters(cancellationToken).ConfigureAwait(false);
        }

        if (query.HasFailedItems is not null)
        {
            await RequireItemsFilter(cancellationToken).ConfigureAwait(false);
        }

        QueryStringBuilder parameters = new();
        parameters.AddPaging(query);
        AddFilters(parameters, query.SchedulerInstanceId, query.TriggerContains);

        if (!string.IsNullOrWhiteSpace(query.JobContains))
        {
            parameters.Add("jobContains", query.JobContains);
        }

        // Sent only when the query asks a question: a route that is not given the parameter lists
        // everything, which is what a null filter means.
        if (query.FailedFinally is { } failedFinally)
        {
            parameters.Add("failedFinally", failedFinally);
        }

        AddJob(parameters, query.Job);

        if (query.FiredFrom is { } firedFrom)
        {
            parameters.Add("firedFrom", firedFrom.ToString("O", CultureInfo.InvariantCulture));
        }

        if (query.FiredBefore is { } firedBefore)
        {
            parameters.Add("firedBefore", firedBefore.ToString("O", CultureInfo.InvariantCulture));
        }

        foreach (JobRunResult wanted in query.Results ?? [])
        {
            parameters.Add("results", wanted.ToString());
        }

        // Sent only when the query asks a question, as the filters above are: a route that is not
        // given the parameter lists everything, which is what a null filter means.
        if (query.Origin is { } origin)
        {
            parameters.Add("origin", origin.ToString());
        }

        if (!string.IsNullOrWhiteSpace(query.ExceptionType))
        {
            parameters.Add("exceptionType", query.ExceptionType);
        }

        if (query.HasFailedItems is { } hasFailedItems)
        {
            parameters.Add("failedItems", hasFailedItems);
        }

        AddLookups(parameters, query.Trigger, query.FireInstanceId);
        AddBackfills(parameters, query.Trigger, query.IncludeBackfills);

        PagedResultDto<ExecutionHistoryEntryDto> result = await Read<PagedResultDto<ExecutionHistoryEntryDto>>(
            At(SchedulerRoutes.QueryExecutionHistory).WithQuery(parameters.ToString()), cancellationToken).ConfigureAwait(false);

        List<ExecutionHistoryEntry> items = new(result.Items.Length);
        foreach (ExecutionHistoryEntryDto item in result.Items)
        {
            items.Add(item.AsExecutionHistoryEntry(schedulerName));
        }

        return new PagedResult<ExecutionHistoryEntry>(items, result.HasMore, result.TotalCount);
    }

    /// <remarks>
    /// <c>GET …/history/executions/{entryId}</c>, the one history route that carries the captured log and
    /// the recorded input; a 4.3 host sends no input, so its rows read as having none. A
    /// row the target does not have answers <see langword="null" />; a target older than 4.3, which has no
    /// such route, answers <see cref="NotSupportedException" />, as a target with no history routes at
    /// all does, and so does a host whose store cannot answer the read.
    /// </remarks>
    public async ValueTask<ExecutionHistoryEntry?> GetExecution(string schedulerName, string entryId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);

        WireResponse response = await wire.Exchange(
            SchedulerRoutes.GetExecution.For(this.schedulerName, entryId), cancellationToken).ConfigureAwait(false);
        ThrowIfNotServed(response, KeepsNoHistory);

        bool found;
        try
        {
            found = wire.EnsureSuccess(response, throwOnNotFound: false);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NotSupportedException(
                $"The scheduler '{this.schedulerName}' is reached over HTTP and the target does not serve single executions: "
                + "it answered 404 without problem details for the route, which a Quartz HTTP API older than 4.3 does. "
                + "Upgrade the scheduler's host to read an execution's captured log.",
                exception);
        }

        return found ? wire.Read<ExecutionHistoryEntryDto>(response).AsExecutionHistoryEntry(this.schedulerName) : null;
    }

    /// <remarks>
    /// <para>
    /// Every reason this client can read is asked for by name when <see cref="MisfireHistoryQuery.Reasons" />
    /// is null, because a 4.4 host that is asked for none leaves <see cref="MisfireReason.Vetoed" /> out for
    /// the sake of older clients. A host before 4.4 ignores the parameter and answers every reason, which is
    /// the same answer.
    /// </para>
    /// <para>
    /// <see cref="MisfireHistoryQuery.Job" /> and a <see cref="MisfireHistoryQuery.Reasons" /> of the
    /// caller's own need a host at 4.4 or later, <see cref="MisfireHistoryQuery.Trigger" /> one at 4.6 or
    /// later, and a trigger's <see cref="MisfireHistoryQuery.IncludeBackfills" /> one at 4.9 or later; each
    /// raises <see cref="NotSupportedException" /> against an older one. An empty set of reasons lists
    /// nothing, and is answered without asking.
    /// </para>
    /// </remarks>
    public async ValueTask<PagedResult<MisfireHistoryEntry>> QueryMisfires(MisfireHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Reasons is { Count: 0 })
        {
            return Nothing<MisfireHistoryEntry>(query);
        }

        await RequireBackfills(query.Trigger, query.IncludeBackfills, cancellationToken).ConfigureAwait(false);
        await RequireLookups(query.Trigger, fireInstanceId: null, cancellationToken).ConfigureAwait(false);

        if (query.Job is not null || query.Reasons is not null)
        {
            await RequireFilters("job and reason", cancellationToken).ConfigureAwait(false);
        }

        QueryStringBuilder parameters = new();
        parameters.AddPaging(query);
        AddFilters(parameters, query.SchedulerInstanceId, query.TriggerContains);
        AddJob(parameters, query.Job);
        AddLookups(parameters, query.Trigger, fireInstanceId: null);
        AddBackfills(parameters, query.Trigger, query.IncludeBackfills);

        foreach (MisfireReason reason in query.Reasons ?? Enum.GetValues<MisfireReason>())
        {
            parameters.Add("reasons", reason.ToString());
        }

        PagedResultDto<MisfireHistoryEntryDto> result = await Read<PagedResultDto<MisfireHistoryEntryDto>>(
            At(SchedulerRoutes.QueryMisfireHistory).WithQuery(parameters.ToString()), cancellationToken).ConfigureAwait(false);

        List<MisfireHistoryEntry> items = new(result.Items.Length);
        foreach (MisfireHistoryEntryDto item in result.Items)
        {
            items.Add(item.AsMisfireHistoryEntry(schedulerName));
        }

        return new PagedResult<MisfireHistoryEntry>(items, result.HasMore, result.TotalCount);
    }

    public async ValueTask<int> CountMisfires(string schedulerName, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        QueryStringBuilder parameters = new();
        parameters.Add("since", since.ToString("O", CultureInfo.InvariantCulture));

        MisfireCountResponse result = await Read<MisfireCountResponse>(
            At(SchedulerRoutes.CountMisfires).WithQuery(parameters.ToString()), cancellationToken).ConfigureAwait(false);

        return result.Count;
    }

    /// <summary>
    /// One page of the target's per-job run statuses: <c>GET …/history/job-status</c>, or, for a query
    /// that names its jobs, <c>POST …/history/job-status/fetch</c>.
    /// </summary>
    /// <remarks>
    /// The fetch answers every named job's status in one list, so a query that names its jobs is filtered
    /// by <see cref="JobRunStatusQuery.Failing" /> and paged here, in the order the host answers with. It
    /// is sent in batches of at most a thousand keys, the most the host takes at once.
    /// </remarks>
    /// <exception cref="NotSupportedException">
    /// The target keeps no per-job status: its host is older than 4.4, or its history store keeps rows only.
    /// </exception>
    public async ValueTask<PagedResult<JobRunStatus>> QueryJobRunStatuses(JobRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Jobs is null)
        {
            QueryStringBuilder parameters = new();
            parameters.AddPaging(query);
            if (query.Failing is { } failing)
            {
                parameters.Add("failing", failing);
            }

            PagedResultDto<JobRunStatusDto> page = await ReadStatus<PagedResultDto<JobRunStatusDto>>(
                    At(SchedulerRoutes.QueryJobRunStatuses).WithQuery(parameters.ToString()), body: null, cancellationToken)
                .ConfigureAwait(false) ?? throw new HttpClientException("Could not deserialize response");

            return new PagedResult<JobRunStatus>(page.Items.Select(x => x.AsJobRunStatus(schedulerName)).ToList(), page.HasMore, page.TotalCount);
        }

        List<JobRunStatus> statuses = [];
        KeyDto[] keys = query.Jobs.Distinct().Select(KeyDto.Create).ToArray();
        foreach (KeyDto[] batch in keys.Chunk(MaxKeysPerFetch))
        {
            JobRunStatusDto[] fetched = await ReadStatus<JobRunStatusDto[]>(
                    At(SchedulerRoutes.FetchJobRunStatuses), new JobKeySetRequest(batch), cancellationToken)
                .ConfigureAwait(false) ?? [];

            statuses.AddRange(fetched.Select(x => x.AsJobRunStatus(schedulerName)));
        }

        IEnumerable<JobRunStatus> filtered = statuses
            .OrderBy(static status => status.Job.Group, StringComparer.Ordinal)
            .ThenBy(static status => status.Job.Name, StringComparer.Ordinal);

        if (query.Failing is { } wanted)
        {
            filtered = filtered.Where(status => (status.ConsecutiveFailures > 0) == wanted);
        }

        List<JobRunStatus> ordered = filtered.ToList();
        int skip = Math.Min(query.Skip, ordered.Count);
        List<JobRunStatus> items = ordered.Skip(skip).Take(query.Take).ToList();
        return new PagedResult<JobRunStatus>(items, skip + items.Count < ordered.Count, ordered.Count);
    }

    /// <summary>
    /// One job's run status: <c>GET …/history/job-status/{jobGroup}/{jobName}</c>, or
    /// <see langword="null" /> when the target has recorded no run of it.
    /// </summary>
    /// <inheritdoc cref="QueryJobRunStatuses" path="/exception" />
    public async ValueTask<JobRunStatus?> GetJobRunStatus(string schedulerName, JobKey jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);

        JobRunStatusDto? status = await ReadStatus<JobRunStatusDto>(
            SchedulerRoutes.GetJobRunStatus.For(this.schedulerName, jobKey.Group, jobKey.Name), body: null, cancellationToken).ConfigureAwait(false);

        return status?.AsJobRunStatus(this.schedulerName);
    }

    /// <summary>
    /// One page of the target's per-trigger run statuses: <c>GET …/history/trigger-status</c>, or, for a query
    /// that names its triggers, <c>POST …/history/trigger-status/fetch</c>.
    /// </summary>
    /// <remarks>
    /// The fetch answers every named trigger's status in one list, so a query that names its triggers is filtered
    /// by <see cref="TriggerRunStatusQuery.Failing" />, ordered by group and then name, and paged here. It is sent
    /// in batches of at most a thousand keys, the most the host takes at once. An empty set of triggers lists
    /// nothing, and is answered without asking.
    /// </remarks>
    /// <exception cref="NotSupportedException">
    /// The target keeps no per-trigger status: its host is older than 4.9, or its history store keeps none.
    /// </exception>
    public async ValueTask<PagedResult<TriggerRunStatus>> QueryTriggerRunStatuses(TriggerRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Triggers is null)
        {
            QueryStringBuilder parameters = new();
            parameters.AddPaging(query);
            if (query.Failing is { } failing)
            {
                parameters.Add("failing", failing);
            }

            PagedResultDto<TriggerRunStatusDto> page = await ReadServed<PagedResultDto<TriggerRunStatusDto>, TriggerKeySetRequest>(
                    At(SchedulerRoutes.QueryTriggerRunStatuses).WithQuery(parameters.ToString()), body: null, TriggerStatus, cancellationToken)
                .ConfigureAwait(false) ?? throw new HttpClientException("Could not deserialize response");

            return new PagedResult<TriggerRunStatus>(page.Items.Select(x => x.AsTriggerRunStatus(schedulerName)).ToList(), page.HasMore, page.TotalCount);
        }

        if (query.Triggers.Count == 0)
        {
            return Nothing<TriggerRunStatus>(query);
        }

        List<TriggerRunStatus> statuses = [];
        KeyDto[] keys = query.Triggers.Distinct().Select(KeyDto.Create).ToArray();
        foreach (KeyDto[] batch in keys.Chunk(MaxKeysPerFetch))
        {
            TriggerRunStatusDto[] fetched = await ReadServed<TriggerRunStatusDto[], TriggerKeySetRequest>(
                    At(SchedulerRoutes.FetchTriggerRunStatuses), new TriggerKeySetRequest(batch), TriggerStatus, cancellationToken)
                .ConfigureAwait(false) ?? [];

            statuses.AddRange(fetched.Select(x => x.AsTriggerRunStatus(schedulerName)));
        }

        IEnumerable<TriggerRunStatus> filtered = statuses
            .OrderBy(static status => status.Trigger.Group, StringComparer.Ordinal)
            .ThenBy(static status => status.Trigger.Name, StringComparer.Ordinal);

        if (query.Failing is { } wanted)
        {
            filtered = filtered.Where(status => (status.ConsecutiveFailures > 0) == wanted);
        }

        List<TriggerRunStatus> ordered = filtered.ToList();
        int skip = Math.Min(query.Skip, ordered.Count);
        List<TriggerRunStatus> items = ordered.Skip(skip).Take(query.Take).ToList();
        return new PagedResult<TriggerRunStatus>(items, skip + items.Count < ordered.Count, query.IncludeTotalCount ? ordered.Count : null);
    }

    /// <summary>
    /// The target's runs, counted by result and timed in buckets of fire time:
    /// <c>GET …/history/statistics</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A host before 4.4 has no such route. Its version is read first, as before a filtered read, and an
    /// older host is refused without being asked; <see cref="ExecutionStatisticsQuery.Trigger" /> and
    /// <see cref="ExecutionStatisticsQuery.FireInstanceId" /> need 4.6, and a trigger's
    /// <see cref="ExecutionStatisticsQuery.IncludeBackfills" /> 4.9. An empty
    /// <see cref="ExecutionStatisticsQuery.Results" /> counts nothing, and is answered without asking.
    /// </para>
    /// <para>
    /// The host's store does the counting, so the answer is whatever that store gives: every run for the
    /// shipped stores, the newest <see cref="ExecutionStatistics.DefaultRowLimit" /> for one that leaves the
    /// count to the default implementation.
    /// </para>
    /// </remarks>
    /// <exception cref="NotSupportedException">
    /// The host is older than 4.4 (4.6 for a trigger or a firing), or its history store cannot count.
    /// </exception>
    public async ValueTask<ExecutionStatistics> QueryExecutionStatistics(ExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Results is { Count: 0 })
        {
            return new ExecutionStatistics { BucketSize = query.BucketSize };
        }

        await RequireBackfills(query.Trigger, query.IncludeBackfills, cancellationToken).ConfigureAwait(false);
        await RequireLookups(query.Trigger, query.FireInstanceId, cancellationToken).ConfigureAwait(false);
        await RequireHost(
            FirstFilteringVersion,
            "which has no run statistics route",
            "to count its runs over time",
            cancellationToken).ConfigureAwait(false);

        QueryStringBuilder parameters = new();
        AddStatisticsFilters(parameters, query);
        parameters.Add("bucket", query.BucketSize.ToString("c", CultureInfo.InvariantCulture));

        ExecutionStatisticsDto statistics = await ReadServed<ExecutionStatisticsDto, JobKeySetRequest>(
                At(SchedulerRoutes.QueryExecutionStatistics).WithQuery(parameters.ToString()), body: null, RunStatistics, cancellationToken)
            .ConfigureAwait(false) ?? throw new HttpClientException("Could not deserialize response");

        return statistics.AsExecutionStatistics();
    }

    /// <summary>
    /// The target's jobs ranked by their runs: <c>GET …/history/job-statistics</c>.
    /// </summary>
    /// <remarks>
    /// A host before 4.11 has no such route, and its <c>404</c> without problem details says so. No version is
    /// asked for first: a host that has the route knows every filter. An empty
    /// <see cref="JobExecutionStatisticsQuery.Results" /> counts nothing, and is answered without asking.
    /// </remarks>
    /// <exception cref="NotSupportedException">The host is older than 4.11, or its history store cannot count.</exception>
    public async ValueTask<JobExecutionStatistics> QueryJobExecutionStatistics(JobExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Results is { Count: 0 })
        {
            return new JobExecutionStatistics();
        }

        QueryStringBuilder parameters = new();
        AddStatisticsFilters(parameters, query.AsStatisticsQuery());
        parameters.Add("order", query.Order.ToString());
        parameters.Add("take", query.Take);

        JobExecutionStatisticsDto statistics = await ReadServed<JobExecutionStatisticsDto, JobKeySetRequest>(
                At(SchedulerRoutes.QueryJobExecutionStatistics).WithQuery(parameters.ToString()), body: null, JobRanking, cancellationToken)
            .ConfigureAwait(false) ?? throw new HttpClientException("Could not deserialize response");

        return statistics.AsJobExecutionStatistics();
    }

    /// <summary>Adds the filters both statistics routes read, which are named alike on both.</summary>
    private static void AddStatisticsFilters(QueryStringBuilder parameters, ExecutionStatisticsQuery query)
    {
        AddFilters(parameters, query.SchedulerInstanceId, query.TriggerContains);

        if (!string.IsNullOrWhiteSpace(query.JobContains))
        {
            parameters.Add("jobContains", query.JobContains);
        }

        if (query.FailedFinally is { } failedFinally)
        {
            parameters.Add("failedFinally", failedFinally);
        }

        if (query.Job is { } job)
        {
            AddJob(parameters, job);
        }
        else if (!string.IsNullOrWhiteSpace(query.JobGroup))
        {
            parameters.Add("jobGroup", query.JobGroup);
        }

        AddLookups(parameters, query.Trigger, query.FireInstanceId);
        AddBackfills(parameters, query.Trigger, query.IncludeBackfills);

        if (query.FiredFrom is { } firedFrom)
        {
            parameters.Add("firedFrom", firedFrom.ToString("O", CultureInfo.InvariantCulture));
        }

        if (query.FiredBefore is { } firedBefore)
        {
            parameters.Add("firedBefore", firedBefore.ToString("O", CultureInfo.InvariantCulture));
        }

        foreach (JobRunResult wanted in query.Results ?? [])
        {
            parameters.Add("results", wanted.ToString());
        }
    }

    /// <summary>
    /// Sends one status read and reads its answer: <see langword="null" /> for the <c>404</c> that says
    /// there is no such status.
    /// </summary>
    private ValueTask<T?> ReadStatus<T>(WireRequest request, JobKeySetRequest? body, CancellationToken cancellationToken) where T : class
    {
        return ReadServed<T, JobKeySetRequest>(request, body, RunStatus, cancellationToken);
    }

    /// <summary>
    /// Sends one read of a route a release added and reads its answer: <see langword="null" /> for a <c>404</c>
    /// with problem details, which names a thing the host does not have.
    /// </summary>
    /// <remarks>
    /// Two answers are the target saying it does not serve the read, and both are raised as
    /// <see cref="NotSupportedException" />: the <c>404</c> without problem details of a host that predates
    /// the route, and the <c>501</c> of a host whose history store cannot answer it, whose detail says why.
    /// </remarks>
    private async ValueTask<T?> ReadServed<T, TBody>(WireRequest request, TBody? body, Unserved unserved, CancellationToken cancellationToken)
        where T : class
        where TBody : class
    {
        WireResponse response = body is null
            ? await wire.Exchange(request, cancellationToken).ConfigureAwait(false)
            : await wire.Exchange(request, body, cancellationToken).ConfigureAwait(false);

        ThrowIfNotServed(response, unserved.Keeps);

        try
        {
            return wire.EnsureSuccess(response, throwOnNotFound: false) ? wire.Read<T>(response) : null;
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NotSupportedException(
                $"The scheduler '{schedulerName}' is reached over HTTP and the target {unserved.Serves}: "
                + $"it answered 404 without problem details for the route, which a Quartz HTTP API older than {unserved.Since} does. "
                + $"Upgrade the scheduler's host to {unserved.UpgradeTo}.",
                exception);
        }
    }

    /// <summary>
    /// Raises the <c>501</c> of a host that serves the route and whose history store cannot answer the read
    /// as the <see cref="NotSupportedException" /> it is, in the host's words when it sent any.
    /// </summary>
    /// <param name="response">The host's answer.</param>
    /// <param name="keeps">What the host does not do, for an answer without words: "keeps no …".</param>
    private void ThrowIfNotServed(WireResponse response, string keeps)
    {
        if (response.Status == HttpStatusCode.NotImplemented)
        {
            throw new NotSupportedException(
                wire.ProblemDetail(response)
                ?? $"The scheduler '{schedulerName}' is reached over HTTP and its host {keeps}.");
        }
    }

    /// <summary>
    /// Refuses a read carrying a 4.4 filter before it is sent to a host that would ignore the filter.
    /// </summary>
    /// <param name="filters">The filters, as the refusal names them.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">The host is older than 4.4.</exception>
    private ValueTask RequireFilters(string filters, CancellationToken cancellationToken)
    {
        return RequireHost(
            FirstFilteringVersion,
            $"whose history routes ignore the {filters} filters and would answer with rows they exclude",
            "to filter its history by them",
            cancellationToken);
    }

    /// <summary>
    /// Refuses a read carrying a 4.9 filter before it is sent to a host that would ignore the filter.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">The host is older than 4.9.</exception>
    private ValueTask RequireOriginFilters(CancellationToken cancellationToken)
    {
        return RequireHost(
            FirstOriginVersion,
            "whose history routes ignore the origin and exception type filters and would answer with rows they exclude",
            "to filter its history by origin and exception type",
            cancellationToken);
    }

    /// <summary>
    /// Refuses a read carrying the 4.10 failed-items filter before it is sent to a host that would ignore it.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">The host is older than 4.10.</exception>
    private ValueTask RequireItemsFilter(CancellationToken cancellationToken)
    {
        return RequireHost(
            FirstItemsVersion,
            "whose history routes ignore the failed-items filter and would answer with rows it excludes",
            "to filter its history by failed items",
            cancellationToken);
    }

    /// <summary>
    /// Refuses a read of a trigger with its backfills before it is sent to a host older than 4.9, which ignores
    /// <c>includeBackfills</c> and would answer with the trigger's own rows alone. Asked before the 4.6 check,
    /// so a host new enough for both has its version read once.
    /// </summary>
    /// <exception cref="NotSupportedException">The host is older than 4.9.</exception>
    private ValueTask RequireBackfills(TriggerKey? trigger, bool includeBackfills, CancellationToken cancellationToken)
    {
        if (trigger is null || !includeBackfills)
        {
            return default;
        }

        return RequireHost(
            FirstOriginVersion,
            "whose history routes ignore includeBackfills and would answer with the trigger's own rows alone, without the slots backfilled for it",
            "to read a trigger's history with its backfills",
            cancellationToken);
    }

    /// <summary>
    /// Asks for the slots backfilled for <paramref name="trigger" />, only when there is a trigger to widen.
    /// </summary>
    private static void AddBackfills(QueryStringBuilder parameters, TriggerKey? trigger, bool includeBackfills)
    {
        if (trigger is not null && includeBackfills)
        {
            parameters.Add("includeBackfills", true);
        }
    }

    /// <summary>
    /// Refuses a read before it is sent to a host older than <paramref name="minimum" />. The host's version
    /// is read only when the newest one it has reported is older than that.
    /// </summary>
    /// <param name="minimum">The first version that answers the read correctly.</param>
    /// <param name="why">What the old host would do with the read, as the refusal says it.</param>
    /// <param name="upgradeTo">What upgrading the host would let the caller do.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="OlderHostException">The host is older than <paramref name="minimum" />.</exception>
    private async ValueTask RequireHost(Version minimum, string why, string upgradeTo, CancellationToken cancellationToken)
    {
        if (hostVersion is { } known && known >= minimum)
        {
            return;
        }

        SchedulerDto details = await wire.SendAndRead<SchedulerDto>(
            SchedulerRoutes.GetSchedulerDetails.For(schedulerName), cancellationToken).ConfigureAwait(false);

        string? reported = details.Statistics?.Version;
        if (Version.TryParse(reported, out Version? version))
        {
            if (hostVersion is null || version > hostVersion)
            {
                hostVersion = version;
            }

            if (version >= minimum)
            {
                return;
            }
        }

        throw new OlderHostException(
            $"The scheduler '{schedulerName}' is reached over HTTP and its host runs Quartz {reported ?? "(unknown)"}, "
            + $"{why}. Upgrade the scheduler's host to {minimum.ToString(2)} or later {upgradeTo}.",
            version,
            minimum);
    }

    /// <summary>The words a refusal of a read a release added uses, so each read says what it was.</summary>
    /// <param name="Keeps">What a host's store that cannot answer does not do: "keeps no …".</param>
    /// <param name="Serves">What a host that predates the route does not serve: "serves no …".</param>
    /// <param name="Since">The release that added the route, which an older host predates.</param>
    /// <param name="UpgradeTo">What upgrading the host lets the caller do.</param>
    private sealed record Unserved(string Keeps, string Serves, string Since, string UpgradeTo);

    private static void AddJob(QueryStringBuilder parameters, JobKey? job)
    {
        if (job is not null)
        {
            parameters.Add("jobGroup", job.Group);
            parameters.Add("jobName", job.Name);
        }
    }

    /// <summary>
    /// Refuses a read by trigger or by firing before it is sent to a host older than 4.6, which ignores
    /// both. Asked before the 4.4 check, so a host new enough for both has its version read once.
    /// </summary>
    private ValueTask RequireLookups(TriggerKey? trigger, string? fireInstanceId, CancellationToken cancellationToken)
    {
        if (trigger is null && string.IsNullOrWhiteSpace(fireInstanceId))
        {
            return default;
        }

        return RequireHost(
            FirstExactLookupVersion,
            "whose history routes ignore the trigger and fire instance filters and would answer with rows they exclude",
            "to look up its history by trigger and firing",
            cancellationToken);
    }

    /// <summary>The 4.6 lookups, each sent only when it asks something; a blank firing asks nothing.</summary>
    private static void AddLookups(QueryStringBuilder parameters, TriggerKey? trigger, string? fireInstanceId)
    {
        if (trigger is not null)
        {
            parameters.Add("triggerGroup", trigger.Group);
            parameters.Add("triggerName", trigger.Name);
        }

        if (!string.IsNullOrWhiteSpace(fireInstanceId))
        {
            parameters.Add("fireInstanceId", fireInstanceId);
        }
    }

    /// <summary>
    /// The answer to a query whose filter lists nothing, given without asking.
    /// </summary>
    private static PagedResult<T> Nothing<T>(PagedQuery query)
    {
        return new PagedResult<T>([], HasMore: false, query.IncludeTotalCount ? 0 : null);
    }

    /// <summary>
    /// A request to one of the history routes for this client's scheduler.
    /// </summary>
    /// <remarks>
    /// The name in the route is this client's own rather than the argument's: one registration is one
    /// remote scheduler, and a caller asking about another scheduler's misfires here is asking the wrong
    /// target.
    /// </remarks>
    private WireRequest At(WireRoute route) => route.For(schedulerName);

    private static void AddFilters(QueryStringBuilder parameters, string? schedulerInstanceId, string? triggerContains)
    {
        if (!string.IsNullOrWhiteSpace(schedulerInstanceId))
        {
            parameters.Add("schedulerInstanceId", schedulerInstanceId);
        }

        if (!string.IsNullOrWhiteSpace(triggerContains))
        {
            parameters.Add("triggerContains", triggerContains);
        }
    }

    /// <summary>
    /// Reads one history body, turning "this server has no such route" and "this host's store cannot
    /// answer" into "this target serves no history".
    /// </summary>
    /// <remarks>
    /// An unmatched route answers <c>404</c> with no body at all, which
    /// <c>HttpClientExtensions.EnsureSuccess</c> surfaces as <see cref="HttpRequestException" /> because
    /// there are no problem details to read. That is exactly what a host older than these routes answers, and it is a
    /// capability rather than a failure — the dashboard renders it as "the target serves no history"
    /// beside a misfire tile showing a dash rather than a zero. A host whose store cannot answer the read
    /// answers <c>501</c> naming <see cref="NotSupportedException" />, which is the same fact in the host's words.
    /// </remarks>
    private async ValueTask<T> Read<T>(WireRequest request, CancellationToken cancellationToken)
    {
        WireResponse response = await wire.Exchange(request, cancellationToken).ConfigureAwait(false);
        ThrowIfNotServed(response, KeepsNoHistory);

        try
        {
            wire.EnsureSuccess(response);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NotSupportedException(
                $"The scheduler '{schedulerName}' is reached over HTTP and the target does not serve history: "
                + "it answered 404 for the history route, which a Quartz HTTP API older than 4.1 does. Upgrade the "
                + "scheduler's host to serve its execution history.",
                exception);
        }

        return wire.Read<T>(response);
    }

    private static NotSupportedException RecordedElsewhere(string member)
    {
        return new NotSupportedException(
            $"{nameof(HttpExecutionHistoryStore)}.{member} is not supported: history is recorded where the scheduler "
            + "runs, by the recorder in that process, and this is a reader of it.");
    }
}