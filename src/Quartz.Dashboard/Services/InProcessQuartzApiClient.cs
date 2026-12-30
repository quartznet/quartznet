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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.AspNetCore;

using Quartz.Configuration;
using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Impl;
using Quartz.Impl.Triggers;
using Quartz.Util;

namespace Quartz.Dashboard.Services;

/// <remarks>
/// <para>
/// Nothing here serializes anything. The schedulers are in this process, so a trigger, a calendar and
/// a job data map travel as themselves; the JSON round trip this client used to make existed only
/// because the client's contract spoke <c>JsonElement</c>, and it lost every trigger type the
/// serializer registry did not know.
/// </para>
/// <para>
/// It is also where <see cref="QuartzDashboardOptions.SchedulerAuthorizationPolicy" /> is enforced, for
/// the reason <see cref="QuartzDashboardOptions.ReadOnly" /> is: this is the one place every page goes
/// through, so a page that reads the wrong scheduler — however its name got there — is refused rather
/// than trusted. Before rc.1 the policy was enforced by the page frame alone, and a page already on
/// screen re-read for whatever the browser put in the picker.
/// </para>
/// <para>
/// <see cref="QuartzDashboardOptions.OperationAuthorizationPolicy" /> is enforced here for the same
/// reason: each member that changes something names the HTTP API route it is, and is asked at that
/// route's level before the scheduler is called, so a page that hides a button is not what makes the
/// refusal hold.
/// </para>
/// <para>
/// Before any of them, every read and every change is held to the policy that opens the dashboard
/// (<see cref="SchedulerAuthorization.EnsureOpen" />): the visitor of a circuit can change while a page of it is
/// open.
/// </para>
/// <para>
/// And the application's <see cref="IOperatorActionAuditor" />s are asked here, from 4.10, after the policy and
/// before the scheduler, in the circuit's scope, and told how each change ended (#4505): every member that
/// changes something goes through <see cref="Change{T}" />.
/// </para>
/// </remarks>
internal sealed class InProcessQuartzApiClient : IQuartzApiClient, IHistoryScopeReader
{
    private readonly ISchedulerRepository schedulerRepository;
    private readonly ISchedulerRegistry schedulerRegistry;
    private readonly IOptions<QuartzDashboardOptions> options;
    private readonly IExecutionHistoryStore historyStore;
    private readonly IServiceProvider serviceProvider;
    private readonly SchedulerAuthorization authorization;
    private readonly AttachedStores attachedStores;

    /// <remarks>
    /// The container is taken as well as the history store, because a scheduler's history store is
    /// looked up by that scheduler's name: one in another process keeps its history there, and
    /// <c>AddQuartzHttpClient</c> registers a reader of it keyed by the scheduler's name. The attached
    /// stores are the third case — a window's history is in the database it is a window onto, which is
    /// a store no container registration could be keyed by, since the name was discovered rather than
    /// registered.
    /// </remarks>
    public InProcessQuartzApiClient(
        ISchedulerRepository schedulerRepository,
        ISchedulerRegistry schedulerRegistry,
        IOptions<QuartzDashboardOptions> options,
        IExecutionHistoryStore historyStore,
        IServiceProvider serviceProvider,
        SchedulerAuthorization authorization,
        AttachedStores attachedStores)
    {
        this.schedulerRepository = schedulerRepository;
        this.schedulerRegistry = schedulerRegistry;
        this.options = options;
        this.historyStore = historyStore;
        this.serviceProvider = serviceProvider;
        this.authorization = authorization;
        this.attachedStores = attachedStores;
    }

    /// <remarks>
    /// The registrations, not the repository: a tenant nothing has built yet is still a tenant, and the
    /// dashboard is where an operator goes to find out that it has not started. The instance id of the
    /// schedulers that do exist comes off the registration too, which asked each of them once and
    /// asynchronously — reading the property off a scheduler in another process blocked this page render
    /// on a round trip. The listing is filtered here as well as by its callers, so that the count of
    /// tenants in a process is not something this client will hand out.
    /// </remarks>
    public async ValueTask<List<SchedulerHeaderDto>> GetSchedulers(CancellationToken cancellationToken = default)
    {
        await authorization.EnsureOpen(cancellationToken).ConfigureAwait(false);
        List<SchedulerRegistration> registrations = await schedulerRegistry.QuerySchedulers(cancellationToken).ConfigureAwait(false);

        List<SchedulerHeaderDto> result = new(registrations.Count);
        foreach (SchedulerRegistration registration in registrations)
        {
            result.Add(new SchedulerHeaderDto(
                registration.Name,
                registration.SchedulerInstanceId,
                registration.Status,
                registration.Origin)
            {
                Target = registration.Target,
                Members = registration.Members,
                LastSeenUtc = registration.LastSeenUtc,
            });
        }

        return await authorization.Filter(result, cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>
    /// A window's status is the one thing here that does not come off its metadata. Its own is
    /// <see cref="SchedulerStatus.Created" /> and will be forever — it is never started — so what is
    /// reported instead is what its cluster's check-ins say, which is the same derivation the listing
    /// makes and the only liveness a shared store carries. Everything else on the detail is honest as
    /// it stands: the job store is the cluster's, and the thread pool and the jobs-executed count are
    /// this window's, which is what makes "no threads, nothing run here" visible on the page.
    /// </remarks>
    public async ValueTask<SchedulerDetailDto> GetScheduler(string schedulerName, CancellationToken cancellationToken = default)
    {
        SchedulerResolution resolved = await Resolve(schedulerName, cancellationToken).ConfigureAwait(false);
        IScheduler scheduler = resolved.Scheduler;
        SchedulerMetadata metadata = await scheduler.GetMetadata(cancellationToken).ConfigureAwait(false);

        SchedulerStatus status = metadata.Status;
        if (resolved.IsWindow)
        {
            status = (await WindowLiveness.Read(scheduler, cancellationToken).ConfigureAwait(false)).Status;
        }

        return new SchedulerDetailDto(
            metadata.SchedulerInstanceId,
            metadata.SchedulerName,
            status,
            metadata.JobStoreClustered,
            metadata.JobStorePersistent,
            metadata.JobStoreTypeName,
            metadata.ThreadPoolTypeName,
            metadata.ThreadPoolSize,
            metadata.RunningSince,
            metadata.JobsExecuted,
            metadata.Version)
        {
            ServedExecutionGroups = metadata.ServedExecutionGroups,
            RefusedExecutionGroups = metadata.RefusedExecutionGroups,
        };
    }

    public ValueTask Start(string schedulerName, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.Start, default,
            (scheduler, _) => scheduler.Start(cancellationToken), cancellationToken, nodeLocal: "start a scheduler");
    }

    public ValueTask Standby(string schedulerName, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.Standby, default,
            (scheduler, _) => scheduler.Standby(cancellationToken), cancellationToken, nodeLocal: "stand a scheduler down");
    }

    public ValueTask Shutdown(string schedulerName, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.Shutdown, default,
            (scheduler, _) => scheduler.Shutdown(cancellationToken: cancellationToken), cancellationToken, nodeLocal: "shut a scheduler down");
    }

    public ValueTask PauseAll(string schedulerName, CancellationToken cancellationToken = default)
    {
        return PauseAllWith(schedulerName, details: null, cancellationToken);
    }

    /// <summary>
    /// <see cref="PauseAll" /> when <paramref name="details" /> says nothing — no reason typed, and nobody
    /// signed in — so such a pause is the one the dashboard made before a pause could say anything.
    /// </summary>
    public ValueTask PauseAllWith(string schedulerName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.PauseAll, new ActionSubject().Pausing(details),
            (scheduler, subject) => PauseOf(details, subject) is { } pause
                ? scheduler.PauseAllWith(pause, cancellationToken)
                : scheduler.PauseAll(cancellationToken),
            cancellationToken);
    }

    public ValueTask ResumeAll(string schedulerName, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.ResumeAll, default,
            (scheduler, _) => scheduler.ResumeAll(cancellationToken), cancellationToken);
    }

    public async ValueTask<PagedResult<JobKeyDto>> QueryJobs(string schedulerName, DashboardJobQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        JobQuery storeQuery = new()
        {
            Group = BuildGroupMatcher<JobKey>(query.GroupContains),
            Name = BuildNameMatcher<JobKey>(query.NameContains),
            IgnoreCase = true,
            Skip = query.Skip,
            Take = query.Take,
            IncludeTotalCount = true
        };

        PagedResult<JobHeader> jobs = await scheduler.QueryJobs(storeQuery, cancellationToken).ConfigureAwait(false);

        List<JobKeyDto> items = new(jobs.Items.Count);
        foreach (JobHeader job in jobs.Items)
        {
            items.Add(new JobKeyDto(job.Key.Group, job.Key.Name));
        }

        return new PagedResult<JobKeyDto>(items, jobs.HasMore, jobs.TotalCount ?? items.Count);
    }

    public async ValueTask<PagedResult<JobGroupDto>> QueryJobGroups(string schedulerName, DashboardGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        JobGroupQuery storeQuery = new()
        {
            Paused = query.Paused,
            Skip = query.Skip,
            Take = query.Take,
            IncludeTotalCount = true
        };

        PagedResult<JobGroup> groups = await scheduler.QueryJobGroups(storeQuery, cancellationToken).ConfigureAwait(false);

        List<JobGroupDto> items = new(groups.Items.Count);
        foreach (JobGroup group in groups.Items)
        {
            items.Add(new JobGroupDto(group.Name, group.Paused));
        }

        return new PagedResult<JobGroupDto>(items, groups.HasMore, groups.TotalCount ?? items.Count);
    }

    public async ValueTask<PagedResult<TriggerGroupDto>> QueryTriggerGroups(string schedulerName, DashboardGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        TriggerGroupQuery storeQuery = new()
        {
            Paused = query.Paused,
            Skip = query.Skip,
            Take = query.Take,
            IncludeTotalCount = true
        };

        PagedResult<TriggerGroup> groups = await scheduler.QueryTriggerGroups(storeQuery, cancellationToken).ConfigureAwait(false);

        List<TriggerGroupDto> items = new(groups.Items.Count);
        foreach (TriggerGroup group in groups.Items)
        {
            items.Add(new TriggerGroupDto(group.Name, group.Paused));
        }

        return new PagedResult<TriggerGroupDto>(items, groups.HasMore, groups.TotalCount ?? items.Count);
    }

    public async ValueTask<JobDetailDto> GetJobDetail(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        IJobDetail? jobDetail = await scheduler.GetJobDetail(jobKey, cancellationToken).ConfigureAwait(false);
        if (jobDetail is null)
        {
            throw new KeyNotFoundException($"Job '{key.Group}.{key.Name}' was not found in scheduler '{schedulerName}'.");
        }

        return new JobDetailDto(
            Name: jobDetail.Key.Name,
            Group: jobDetail.Key.Group,
            JobType: jobDetail.JobType.FullName,
            Description: jobDetail.Description,
            Durable: jobDetail.Durable,
            RequestsRecovery: jobDetail.RequestsRecovery,
            ConcurrentExecutionDisallowed: JobDetailFlags.ConcurrentExecutionDisallowed(jobDetail),
            PersistJobDataAfterExecution: JobDetailFlags.PersistJobDataAfterExecution(jobDetail),
            JobDataMap: jobDetail.JobDataMap);
    }

    /// <remarks>
    /// The triggers themselves are needed for the schedule summary, and their states come from a single
    /// query rather than one <see cref="IScheduler.GetTriggerState"/> call per trigger.
    /// </remarks>
    public async ValueTask<List<TriggerHeaderDto>> GetTriggersOfJob(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        List<ITrigger> triggers = await scheduler.GetTriggersOfJob(jobKey, cancellationToken).ConfigureAwait(false);

        Dictionary<TriggerKey, TriggerState> states = new(triggers.Count);
        Dictionary<TriggerKey, PauseInfo> pauses = [];
        TriggerQuery stateQuery = new() { Job = jobKey };
        while (true)
        {
            PagedResult<TriggerHeader> headers = await scheduler.QueryTriggers(stateQuery, cancellationToken).ConfigureAwait(false);
            foreach (TriggerHeader header in headers.Items)
            {
                states[header.Key] = header.State;
                if (header.Pause is { } pause)
                {
                    pauses[header.Key] = pause;
                }
            }

            if (!headers.HasMore)
            {
                break;
            }

            stateQuery = stateQuery with { Skip = stateQuery.Skip + headers.Items.Count };
        }

        List<TriggerHeaderDto> result = new(triggers.Count);
        foreach (ITrigger trigger in triggers)
        {
            Continuation continuation = trigger.Continuation;
            result.Add(new TriggerHeaderDto(
                Group: trigger.Key.Group,
                Name: trigger.Key.Name,
                TriggerType: TriggerDisplay.TypeName(trigger),
                ScheduleSummary: TriggerDisplay.ScheduleSummary(trigger),
                State: states.TryGetValue(trigger.Key, out TriggerState state) ? state : null,
                ExecutionGroup: trigger.ExecutionGroup)
            {
                ContinuesAfter = AsTriggerKeyDto(continuation.Parent),
                ContinuationCondition = continuation.IsNone ? null : continuation.When,
                Pause = pauses.GetValueOrDefault(trigger.Key),
                StartTimeUtc = trigger.StartTimeUtc,
                EndTimeUtc = trigger.EndTimeUtc,
                NextFireTimeUtc = trigger.NextFireTimeUtc,
                PreviousFireTimeUtc = trigger.PreviousFireTimeUtc,
                ScheduleDescription = trigger.DescribeSchedule(),
                ScheduleExpression = ScheduleDescriber.Expression(trigger)
            });
        }

        return result;
    }

    public async ValueTask<PagedResult<FireInstanceDto>> QueryFireInstances(string schedulerName, DashboardFireInstanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        FireInstanceQuery storeQuery = new()
        {
            TriggerGroup = BuildGroupMatcher<TriggerKey>(query.GroupContains),
            Job = query.Job is null ? null : AsJobKey(query.Job),
            State = query.State,
            Skip = query.Skip,
            Take = query.Take,
            IncludeTotalCount = true
        };

        PagedResult<FireInstance> page = await scheduler.QueryFireInstances(storeQuery, cancellationToken).ConfigureAwait(false);

        List<FireInstanceDto> items = new(page.Items.Count);
        foreach (FireInstance instance in page.Items)
        {
            items.Add(new FireInstanceDto(
                FireInstanceId: instance.FireInstanceId,
                TriggerKey: new TriggerKeyDto(instance.TriggerKey.Group, instance.TriggerKey.Name),
                JobKey: instance.JobKey is null ? null : new JobKeyDto(instance.JobKey.Group, instance.JobKey.Name),
                SchedulerInstanceId: instance.SchedulerInstanceId,
                State: instance.State,
                FireTimeUtc: instance.FireTimeUtc,
                ScheduledFireTimeUtc: instance.ScheduledFireTimeUtc,
                ExecutionGroup: instance.ExecutionGroup)
            {
                Progress = instance.Progress,
                ProgressMessage = instance.ProgressMessage,
                InterruptRequestedUtc = instance.InterruptRequestedUtc
            });
        }

        return new PagedResult<FireInstanceDto>(items, page.HasMore, page.TotalCount ?? items.Count);
    }

    public async ValueTask<List<ClusterNodeDto>> QueryClusterNodes(string schedulerName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        List<ClusterNode> nodes = await scheduler.QueryClusterNodes(cancellationToken).ConfigureAwait(false);

        List<ClusterNodeDto> items = new(nodes.Count);
        foreach (ClusterNode node in nodes)
        {
            items.Add(new ClusterNodeDto(
                InstanceId: node.InstanceId,
                LastCheckInUtc: node.LastCheckInUtc,
                CheckInInterval: node.CheckInInterval,
                State: node.State,
                IsCurrentNode: node.IsCurrentNode)
            {
                QuartzVersion = node.QuartzVersion
            });
        }

        return items;
    }

    public ValueTask<bool> PauseJob(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        return PauseJobWith(schedulerName, key, details: null, cancellationToken);
    }

    /// <summary>
    /// <see cref="PauseJob" /> when <paramref name="details" /> says nothing, as <see cref="PauseAllWith" /> is.
    /// </summary>
    public ValueTask<bool> PauseJobWith(string schedulerName, JobKeyDto key, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        return Change(schedulerName, SchedulerRoutes.PauseJob, ActionSubject.ForJob(jobKey).Pausing(details),
            (scheduler, subject) => PauseOf(details, subject) is { } pause
                ? scheduler.PauseJobWith(jobKey, pause, cancellationToken)
                : scheduler.PauseJob(jobKey, cancellationToken),
            static paused => paused, cancellationToken);
    }

    public async ValueTask<PauseInfo?> GetTriggerGroupPause(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await scheduler.GetTriggerGroupPause(groupName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PauseInfo?> GetJobGroupPause(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await scheduler.GetJobGroupPause(groupName, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<bool> ResumeJob(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        return Change(schedulerName, SchedulerRoutes.ResumeJob, ActionSubject.ForJob(jobKey),
            (scheduler, _) => scheduler.ResumeJob(jobKey, cancellationToken), static resumed => resumed, cancellationToken);
    }

    /// <remarks>
    /// <para>
    /// Operate without job data and Administer with it, under an operation policy: a stored
    /// <c>NativeJob</c> runs the command its job data names.
    /// </para>
    /// <para>
    /// The run records the visitor as who asked for it (#4504): Run now and Run again on every page come through
    /// here. The role is judged on the page's own data first, so the visitor's name never raises it; a scheduler in
    /// another process gets it as the request's <c>requestedBy</c>, not as job data. An auditor may name another
    /// requester (#4505).
    /// </para>
    /// </remarks>
    public async ValueTask TriggerJob(string schedulerName, JobKeyDto key, JobDataMap? jobDataMap = null, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        string? visitor = await authorization.RequesterName().ConfigureAwait(false);
        await Change(schedulerName, SchedulerRoutes.TriggerJob, ActionSubject.ForJob(jobKey) with { RequestedBy = visitor },
            (scheduler, subject) => scheduler.TriggerJob(jobKey, new TriggerJobOptions { Data = jobDataMap, RequestedBy = subject.RequestedBy }, cancellationToken),
            cancellationToken,
            carriesJobData: SchedulerRoutes.CarriesJobData(jobDataMap)).ConfigureAwait(false);
    }

    /// <remarks>
    /// Allowed on a cluster, unlike the lifecycle verbs: the job may be running on any node, and the cluster
    /// reaches every one. Allowed on a window too (#4141): it records a request on each firing's row, which
    /// the node running it reads after its next check-in, and refuses a firing on a node that never would.
    /// </remarks>
    public ValueTask<bool> Interrupt(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        return Change(schedulerName, SchedulerRoutes.InterruptJob, ActionSubject.ForJob(jobKey),
            (scheduler, _) => scheduler.Interrupt(jobKey, cancellationToken), static interrupted => interrupted, cancellationToken);
    }

    /// <remarks>
    /// Allowed on a cluster and on a window, as <see cref="Interrupt" /> is.
    /// </remarks>
    public ValueTask<bool> InterruptFireInstance(string schedulerName, string fireInstanceId, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.InterruptJobInstance, new ActionSubject { FireInstanceId = fireInstanceId },
            (scheduler, _) => scheduler.InterruptFireInstance(fireInstanceId, cancellationToken), static interrupted => interrupted, cancellationToken);
    }

    /// <remarks>
    /// <para>
    /// A read, so the visitor needs only to see the scheduler, as for Execution Detail, which shows the same lines
    /// once the run ends. The scheduler reads them where the firing runs: this process, the host behind an HTTP
    /// target, the agent, or the cluster member fronting the firing's node.
    /// </para>
    /// <para>
    /// A window answers <see cref="FireInstanceLogStatus.Unreachable" /> and is asked nothing (#4437). It is a
    /// scheduler this process never started: asked, it would answer "not running" under its own id, which the page
    /// would read as another node running the firing.
    /// </para>
    /// </remarks>
    public async ValueTask<FireInstanceLogDto> GetFireInstanceLog(string schedulerName, DashboardFireInstanceLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.FireInstanceId, nameof(query));
        if (FireInstanceLogs.Refusal(query.After, query.Take) is { } refusal)
        {
            throw new ArgumentException(refusal, nameof(query));
        }

        SchedulerResolution resolved = await Resolve(schedulerName, cancellationToken).ConfigureAwait(false);
        FireInstanceLog log = resolved.IsWindow
            ? FireInstanceLogs.Unreachable(node: null, query.After)
            : await FireInstanceLogs.Read(
                resolved.Scheduler,
                new FireInstanceLogRequest(query.FireInstanceId, query.After, query.Take, query.SchedulerInstanceId),
                cancellationToken).ConfigureAwait(false);

        return new FireInstanceLogDto(StatusOf(log.State), log.SchedulerInstanceId, [.. log.Entries], log.Next)
        {
            Missed = log.Missed,
            HasMore = log.HasMore,
        };

        static FireInstanceLogStatus StatusOf(FireInstanceLogState state) => state switch
        {
            FireInstanceLogState.Running => FireInstanceLogStatus.Running,
            FireInstanceLogState.NotCaptured => FireInstanceLogStatus.NotCaptured,
            FireInstanceLogState.NotRunning => FireInstanceLogStatus.NotRunning,
            _ => FireInstanceLogStatus.Unreachable,
        };
    }

    public ValueTask<bool> DeleteJob(string schedulerName, JobKeyDto key, CancellationToken cancellationToken = default)
    {
        JobKey jobKey = AsJobKey(key);
        return Change(schedulerName, SchedulerRoutes.DeleteJob, ActionSubject.ForJob(jobKey),
            (scheduler, _) => scheduler.DeleteJob(jobKey, cancellationToken), static deleted => deleted, cancellationToken);
    }

    public ValueTask AddJob(string schedulerName, AddJobRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Change(schedulerName, SchedulerRoutes.AddJob, new ActionSubject { Jobs = JobOf(request.Job) },
            (scheduler, _) =>
            {
                IJobDetail jobDetail = BuildJobDetail(request.Job);
                AddJobOptions options = new()
                {
                    Replace = request.Replace,
                    StoreNonDurableWhileAwaitingScheduling = request.StoreNonDurableWhileAwaitingScheduling.GetValueOrDefault(),
                };

                return scheduler.AddJob(jobDetail, options, cancellationToken);
            },
            cancellationToken);
    }

    public async ValueTask<PagedResult<TriggerHeaderDto>> QueryTriggers(
        string schedulerName,
        DashboardTriggerQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        // Every filter is the store's own predicate, so each narrows the page the store reads rather than
        // the rows this client hands back, and paging and the total stay exact.
        TriggerQuery storeQuery = new()
        {
            Group = BuildGroupMatcher<TriggerKey>(query.GroupContains),
            Name = BuildNameMatcher<TriggerKey>(query.NameContains),
            IgnoreCase = true,
            Job = query.Job is null ? null : AsJobKey(query.Job),
            CalendarName = string.IsNullOrWhiteSpace(query.CalendarName) ? null : query.CalendarName,
            State = query.State,
            NextFireTimeBefore = query.NextFireTimeBefore,
            Skip = query.Skip,
            Take = query.Take,
            IncludeTotalCount = true
        };

        // Described where the triggers are stored: a scheduler of this process reads the page's triggers in
        // one go, and one over HTTP or through an agent sends the descriptions its host put on the rows.
        PagedResult<DescribedTriggerHeader> triggers = await DescribedTriggerListing.Query(scheduler, storeQuery, cancellationToken).ConfigureAwait(false);

        if (query.NextFireTimeBefore is { } before)
        {
            EnsureNextFireTimeFilterWasApplied(triggers.Items.Select(static x => x.Header), before);
        }

        List<TriggerHeaderDto> items = new(triggers.Items.Count);
        foreach ((TriggerHeader trigger, string? scheduleDescription, string? scheduleExpression) in triggers.Items)
        {
            // The trigger listing does not load the triggers itself, so it has no schedule to summarise and
            // no kind to name: the store's own trigger-type discriminator is not the display name the
            // associated-triggers table shows, and the two must not disagree. The words and the expression
            // come from where the triggers are stored.
            items.Add(new TriggerHeaderDto(
                Group: trigger.Key.Group,
                Name: trigger.Key.Name,
                TriggerType: null,
                ScheduleSummary: null,
                State: trigger.State,
                ExecutionGroup: trigger.ExecutionGroup)
            {
                // What the trigger is waiting for is in the header, so a listing narrowed to Awaiting
                // can say why each row is there without loading a trigger per row.
                ContinuesAfter = AsTriggerKeyDto(trigger.ContinuesAfter),
                ContinuationCondition = trigger.ContinuationCondition,
                Pause = trigger.Pause,
                StartTimeUtc = trigger.StartTimeUtc,
                EndTimeUtc = trigger.EndTimeUtc,
                NextFireTimeUtc = trigger.NextFireTimeUtc,
                PreviousFireTimeUtc = trigger.PreviousFireTimeUtc,
                ScheduleDescription = scheduleDescription,
                ScheduleExpression = scheduleExpression
            });
        }

        return new PagedResult<TriggerHeaderDto>(items, triggers.HasMore, triggers.TotalCount ?? items.Count);
    }

    /// <summary>
    /// Refuses a page the next-fire filter was asked of and not applied to.
    /// </summary>
    /// <remarks>
    /// A Quartz HTTP API older than 4.2 has no <c>nextFireTimeBefore</c> and ignores it, answering with
    /// every trigger — a filtered listing that is not filtered, which is worse than none. Each header
    /// carries the next fire time the store compared, so a row the filter excludes is proof of that, not a
    /// guess, and the page is told the filter is unavailable instead of being shown the rows.
    /// </remarks>
    private static void EnsureNextFireTimeFilterWasApplied(IEnumerable<TriggerHeader> page, DateTimeOffset before)
    {
        foreach (TriggerHeader header in page)
        {
            if (header.NextFireTimeUtc is not { } nextFireTime || nextFireTime >= before)
            {
                throw new NotSupportedException(
                    "This scheduler does not filter by next fire time: it answered with triggers that are not due before the time given. "
                    + "A Quartz HTTP API older than 4.2 ignores the filter; upgrade that host to use it here.");
            }
        }
    }

    public async ValueTask<ITrigger> GetTrigger(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        TriggerKey triggerKey = AsTriggerKey(key);
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        ITrigger? trigger = await scheduler.GetTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
        if (trigger is null)
        {
            throw new KeyNotFoundException($"Trigger '{key.Group}.{key.Name}' was not found in scheduler '{schedulerName}'.");
        }

        return trigger;
    }

    public async ValueTask<TriggerState> GetTriggerState(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await scheduler.GetTriggerState(AsTriggerKey(key), cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>
    /// The extension over whichever scheduler the name resolves to, so a scheduler in another process — an
    /// HTTP target, an agent, a cluster's preferred member — computes them where the trigger is stored, in one
    /// request that <c>HttpScheduler</c> sends.
    /// </remarks>
    public async ValueTask<List<DateTimeOffset>> GetUpcomingFireTimes(string schedulerName, TriggerKeyDto triggerKey, int count, CancellationToken cancellationToken = default)
    {
        TriggerKey key = AsTriggerKey(triggerKey);
        UpcomingFireTimes.CheckCount(count);
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await scheduler.GetUpcomingFireTimes(key, count, cancellationToken).ConfigureAwait(false)
               ?? throw new KeyNotFoundException($"Trigger '{triggerKey.Group}.{triggerKey.Name}' was not found in scheduler '{schedulerName}'.");
    }

    /// <remarks>
    /// <see cref="UpcomingFires.Query" /> over whichever scheduler the name resolves to: a store window computes in
    /// this process from the shared tables, and a scheduler in another process — an HTTP target, an agent, a
    /// cluster's preferred member — in its own, in the one request <c>HttpScheduler</c> sends. A refusal is raised
    /// with the words every carrier uses for it.
    /// </remarks>
    public async ValueTask<UpcomingFiresDto> QueryUpcomingFires(string schedulerName, DashboardUpcomingFiresQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        UpcomingFiresOutcome outcome = await UpcomingFires.Query(
            scheduler,
            new UpcomingFiresQuery(query.From, query.To, query.GroupContains, query.Take),
            cancellationToken).ConfigureAwait(false);

        if (outcome.Refusal is { } refusal)
        {
            throw new ArgumentException(refusal, nameof(query));
        }

        UpcomingFiresResult result = outcome.Result!;
        List<UpcomingFireDto> fires = new(result.Fires.Count);
        foreach (UpcomingFire fire in result.Fires)
        {
            fires.Add(new UpcomingFireDto(
                fire.FireTimeUtc,
                new TriggerKeyDto(fire.TriggerKey.Group, fire.TriggerKey.Name),
                new JobKeyDto(fire.JobKey.Group, fire.JobKey.Name),
                fire.State)
            {
                ExecutionGroup = fire.ExecutionGroup,
                ScheduleDescription = fire.ScheduleDescription,
                OnlyTheNext = fire.OnlyTheNext
            });
        }

        return new UpcomingFiresDto(result.FromUtc, result.ToUtc, fires)
        {
            Cut = result.CutAtUtc is not null,
            CutAtUtc = result.CutAtUtc,
            TriggersNotComputed = result.TriggersNotComputed
        };
    }

    public ValueTask<bool> PauseTrigger(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        return PauseTriggerWith(schedulerName, key, details: null, cancellationToken);
    }

    /// <summary>
    /// <see cref="PauseTrigger" /> when <paramref name="details" /> says nothing, as <see cref="PauseAllWith" /> is.
    /// </summary>
    public ValueTask<bool> PauseTriggerWith(string schedulerName, TriggerKeyDto key, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.PauseTrigger, ActionSubject.ForTrigger(triggerKey).Pausing(details),
            (scheduler, subject) => PauseOf(details, subject) is { } pause
                ? scheduler.PauseTriggerWith(triggerKey, pause, cancellationToken)
                : scheduler.PauseTrigger(triggerKey, cancellationToken),
            static paused => paused, cancellationToken);
    }

    public async ValueTask<PauseInfo?> GetTriggerPause(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await scheduler.GetTriggerPause(AsTriggerKey(key), cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>
    /// A window cannot say. This dashboard built it over the store, and it declares nothing, while what each node
    /// declares is the node's own.
    /// </remarks>
    public async ValueTask<bool?> IsTriggerDeclaredAtStartup(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        SchedulerResolution resolved = await Resolve(schedulerName, cancellationToken).ConfigureAwait(false);
        if (resolved.IsWindow)
        {
            return null;
        }

        return await StartupDeclarations.IsDeclaredAtStartup(resolved.Scheduler, AsTriggerKey(key), cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<bool> ResumeTrigger(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.ResumeTrigger, ActionSubject.ForTrigger(triggerKey),
            (scheduler, _) => scheduler.ResumeTrigger(triggerKey, cancellationToken), static resumed => resumed, cancellationToken);
    }

    public ValueTask<bool> ResetTriggerFromErrorState(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.ResetTriggerFromErrorState, ActionSubject.ForTrigger(triggerKey),
            (scheduler, _) => scheduler.ResetTriggerFromErrorState(triggerKey, cancellationToken), static reset => reset, cancellationToken);
    }

    /// <remarks>
    /// A write to the store, like pausing, so a window may make it: whichever node fires the trigger next
    /// reads what was written. Over HTTP it is the <c>update-details</c> route.
    /// </remarks>
    public ValueTask<bool> UpdateTriggerDetails(string schedulerName, TriggerKeyDto key, TriggerDetailsUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.UpdateTriggerDetails, ActionSubject.ForTrigger(triggerKey),
            (scheduler, _) => scheduler.UpdateTriggerDetails(triggerKey, update, cancellationToken), static updated => updated, cancellationToken);
    }

    /// <remarks>
    /// The scheduler's own key-set member, so a selection is one call — one store transaction in process,
    /// one <c>…/triggers/keys/pause</c> request over HTTP — rather than a call per row.
    /// </remarks>
    public ValueTask<List<TriggerKeyDto>> PauseTriggers(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        return PauseTriggersWith(schedulerName, triggerKeys, details: null, cancellationToken);
    }

    /// <remarks>
    /// The scheduler's own key-set member, so a selection paused with a reason is one call too: one store
    /// transaction in process, one <c>…/triggers/keys/pause</c> request over HTTP. Details that say nothing
    /// are <see cref="PauseTriggers" />.
    /// </remarks>
    public async ValueTask<List<TriggerKeyDto>> PauseTriggersWith(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        TriggerKey[] keys = AsTriggerKeys(triggerKeys);
        List<TriggerKey> paused = await Change(schedulerName, SchedulerRoutes.PauseTriggerKeys, new ActionSubject { Triggers = keys }.Pausing(details),
            (scheduler, subject) => PauseOf(details, subject) is { } pause
                ? scheduler.PauseTriggersWith(keys, pause, cancellationToken)
                : scheduler.PauseTriggers(keys, cancellationToken),
            static applied => applied.Count > 0, cancellationToken).ConfigureAwait(false);
        return AsTriggerKeyDtos(paused);
    }

    /// <remarks>
    /// The scheduler's own key-set member, in both cases: <see cref="IScheduler.PauseJobs" /> when the
    /// details say nothing, <see cref="IScheduler.PauseJobsWith" /> otherwise.
    /// </remarks>
    public async ValueTask<List<JobKeyDto>> PauseJobsWith(string schedulerName, IReadOnlyCollection<JobKeyDto> jobKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        JobKey[] keys = AsJobKeys(jobKeys);
        List<JobKey> paused = await Change(schedulerName, SchedulerRoutes.PauseJobKeys, new ActionSubject { Jobs = keys }.Pausing(details),
            (scheduler, subject) => PauseOf(details, subject) is { } pause
                ? scheduler.PauseJobsWith(keys, pause, cancellationToken)
                : scheduler.PauseJobs(keys, cancellationToken),
            static applied => applied.Count > 0, cancellationToken).ConfigureAwait(false);
        return AsJobKeyDtos(paused);
    }

    /// <inheritdoc cref="PauseTriggers" />
    public async ValueTask<List<TriggerKeyDto>> ResumeTriggers(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        TriggerKey[] keys = AsTriggerKeys(triggerKeys);
        List<TriggerKey> resumed = await Change(schedulerName, SchedulerRoutes.ResumeTriggerKeys, new ActionSubject { Triggers = keys },
            (scheduler, _) => scheduler.ResumeTriggers(keys, cancellationToken), static applied => applied.Count > 0, cancellationToken).ConfigureAwait(false);
        return AsTriggerKeyDtos(resumed);
    }

    /// <inheritdoc cref="PauseTriggers" />
    public async ValueTask<List<TriggerKeyDto>> UnscheduleJobs(string schedulerName, IReadOnlyCollection<TriggerKeyDto> triggerKeys, CancellationToken cancellationToken = default)
    {
        TriggerKey[] keys = AsTriggerKeys(triggerKeys);
        List<TriggerKey> unscheduled = await Change(schedulerName, SchedulerRoutes.UnscheduleJobs, new ActionSubject { Triggers = keys },
            (scheduler, _) => scheduler.UnscheduleJobs(keys, cancellationToken), static applied => applied.Count > 0, cancellationToken).ConfigureAwait(false);
        return AsTriggerKeyDtos(unscheduled);
    }

    /// <remarks>
    /// The scheduler's own group member with an equality matcher, so the group is paused as one: one store
    /// transaction in process, one <c>…/jobs/pause</c> request over HTTP. <see cref="IScheduler.PauseJobGroups" />
    /// when the details say nothing, as <see cref="PauseJobsWith" /> does, <see cref="IScheduler.PauseJobGroupsWith" />
    /// otherwise.
    /// </remarks>
    public ValueTask PauseJobGroupWith(string schedulerName, string groupName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        GroupMatcher<JobKey> group = GroupMatcher<JobKey>.GroupEquals(groupName);
        return Change(schedulerName, SchedulerRoutes.PauseJobs, new ActionSubject { Group = NameMatcher.NameEquals(groupName) }.Pausing(details),
            async (scheduler, subject) =>
            {
                if (PauseOf(details, subject) is { } pause)
                {
                    await scheduler.PauseJobGroupsWith(group, pause, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await scheduler.PauseJobGroups(group, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }

    /// <remarks>
    /// <see cref="IScheduler.ResumeJobGroups" /> with an equality matcher: the group's pause is forgotten
    /// whatever made it, and every job in it resumed.
    /// </remarks>
    public ValueTask ResumeJobGroup(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        GroupMatcher<JobKey> group = GroupMatcher<JobKey>.GroupEquals(groupName);
        return Change(schedulerName, SchedulerRoutes.ResumeJobs, new ActionSubject { Group = NameMatcher.NameEquals(groupName) },
            async (scheduler, _) => await scheduler.ResumeJobGroups(group, cancellationToken).ConfigureAwait(false), cancellationToken);
    }

    /// <remarks>
    /// The trigger group's <see cref="PauseJobGroupWith" />: <see cref="IScheduler.PauseTriggerGroups" /> or
    /// <see cref="IScheduler.PauseTriggerGroupsWith" /> with an equality matcher, one <c>…/triggers/pause</c>
    /// request over HTTP.
    /// </remarks>
    public ValueTask PauseTriggerGroupWith(string schedulerName, string groupName, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        GroupMatcher<TriggerKey> group = GroupMatcher<TriggerKey>.GroupEquals(groupName);
        return Change(schedulerName, SchedulerRoutes.PauseTriggers, new ActionSubject { Group = NameMatcher.NameEquals(groupName) }.Pausing(details),
            async (scheduler, subject) =>
            {
                if (PauseOf(details, subject) is { } pause)
                {
                    await scheduler.PauseTriggerGroupsWith(group, pause, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await scheduler.PauseTriggerGroups(group, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }

    /// <remarks>
    /// <see cref="IScheduler.ResumeTriggerGroups" /> with an equality matcher, as <see cref="ResumeJobGroup" /> is.
    /// </remarks>
    public ValueTask ResumeTriggerGroup(string schedulerName, string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        GroupMatcher<TriggerKey> group = GroupMatcher<TriggerKey>.GroupEquals(groupName);
        return Change(schedulerName, SchedulerRoutes.ResumeTriggers, new ActionSubject { Group = NameMatcher.NameEquals(groupName) },
            async (scheduler, _) => await scheduler.ResumeTriggerGroups(group, cancellationToken).ConfigureAwait(false), cancellationToken);
    }

    /// <remarks>
    /// The extension over whichever scheduler the name resolves to, so a scheduler in another process is
    /// backfilled by one request to its host, which <c>HttpScheduler</c> sends. A write to the store, like
    /// pausing, so a window may make it: the nodes sharing the store fire the slots. Each slot records the
    /// visitor as who asked for it, unless the page named somebody (#4504), or an auditor did (#4505).
    /// </remarks>
    public async ValueTask<BackfillResult> Backfill(
        string schedulerName,
        TriggerKeyDto triggerKey,
        DateTimeOffset from,
        DateTimeOffset until,
        BackfillOptions options = default,
        CancellationToken cancellationToken = default)
    {
        TriggerKey key = AsTriggerKey(triggerKey);
        string? requestedBy = string.IsNullOrWhiteSpace(options.RequestedBy)
            ? await authorization.RequesterName().ConfigureAwait(false)
            : options.RequestedBy;

        return await Change(schedulerName, SchedulerRoutes.BackfillTrigger, ActionSubject.ForTrigger(key) with { RequestedBy = requestedBy },
            (scheduler, subject) => scheduler.Backfill(key, from, until, options with { RequestedBy = subject.RequestedBy }, cancellationToken),
            static _ => true, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask ScheduleJob(string schedulerName, ScheduleJobRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ITrigger trigger = request.Trigger;
        JobKey[]? jobs = JobOf(request.Job);
        if (jobs is null && trigger.JobKey is { } jobKey)
        {
            jobs = [jobKey];
        }

        ActionSubject subject = new()
        {
            Jobs = jobs,
            Triggers = trigger.Key is { } triggerKey ? new[] { triggerKey } : null,
        };

        return Change(schedulerName, SchedulerRoutes.ScheduleJob, subject,
            async (scheduler, _) =>
            {
                ScheduleJobOptions options = request.Paused is { } paused
                    ? new ScheduleJobOptions { Paused = true, PauseReason = paused.Reason, PauseRequestedBy = paused.RequestedBy }
                    : default;

                if (request.Job is null)
                {
                    await ScheduleTriggerOnly(scheduler, request.Trigger, options, cancellationToken).ConfigureAwait(false);
                    return;
                }

                IJobDetail jobDetail = BuildJobDetail(request.Job);
                await ScheduleJobWithTrigger(scheduler, jobDetail, request.Trigger, options, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);
    }

    public ValueTask<bool> UnscheduleJob(string schedulerName, TriggerKeyDto key, CancellationToken cancellationToken = default)
    {
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.UnscheduleJob, ActionSubject.ForTrigger(triggerKey),
            (scheduler, _) => scheduler.UnscheduleJob(triggerKey, cancellationToken), static unscheduled => unscheduled, cancellationToken);
    }

    public ValueTask RescheduleJob(string schedulerName, TriggerKeyDto key, RescheduleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        TriggerKey triggerKey = AsTriggerKey(key);
        return Change(schedulerName, SchedulerRoutes.RescheduleJob, ActionSubject.ForTrigger(triggerKey),
            (scheduler, _) => RescheduleTrigger(scheduler, triggerKey, request, cancellationToken), cancellationToken);
    }

    public async ValueTask<List<string>> GetCalendarNames(string schedulerName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);

        List<string> result = [];
        CalendarQuery query = new();
        while (true)
        {
            PagedResult<string> names = await scheduler.QueryCalendarNames(query, cancellationToken).ConfigureAwait(false);
            result.AddRange(names.Items);
            if (!names.HasMore)
            {
                return result;
            }

            query = query with { Skip = query.Skip + names.Items.Count };
        }
    }

    public async ValueTask<ICalendar> GetCalendar(string schedulerName, string calendarName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        ICalendar? calendar = await scheduler.GetCalendar(calendarName, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            throw new KeyNotFoundException($"Calendar '{calendarName}' was not found in scheduler '{schedulerName}'.");
        }

        return calendar;
    }

    public ValueTask AddCalendar(string schedulerName, AddCalendarRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Change(schedulerName, SchedulerRoutes.AddCalendar, new ActionSubject { CalendarName = request.CalendarName },
            (scheduler, _) => scheduler.AddCalendar(
                request.CalendarName,
                request.Calendar,
                new AddCalendarOptions { Replace = request.Replace, UpdateTriggers = request.UpdateTriggers },
                cancellationToken),
            cancellationToken);
    }

    public ValueTask<bool> DeleteCalendar(string schedulerName, string calendarName, CancellationToken cancellationToken = default)
    {
        return Change(schedulerName, SchedulerRoutes.DeleteCalendar, new ActionSubject { CalendarName = calendarName },
            (scheduler, _) => scheduler.DeleteCalendar(calendarName, cancellationToken), static deleted => deleted, cancellationToken);
    }

    /// <remarks>
    /// <para>
    /// The history store is not a scheduler and has no repository entry, but its rows belong to one — so
    /// the query's scheduler is authorized here the way <see cref="ResolveScheduler" /> does it for the
    /// members that resolve a scheduler.
    /// </para>
    /// <para>
    /// Which store answers is <see cref="HistoryFor" />'s decision: a scheduler in another process keeps
    /// its history there, and reading this process's would show an empty page for a scheduler that has
    /// run all day.
    /// </para>
    /// </remarks>
    public async ValueTask<PagedResult<DashboardHistoryEntry>> QueryExecutions(DashboardHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        PagedResult<ExecutionHistoryEntry> page = await store
            .QueryExecutions(query.AsExecutionHistoryQuery() with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);

        return DashboardHistoryMapping.Map(page, static entry => entry.AsDashboardHistoryEntry());
    }

    /// <remarks>
    /// Read from the same store the listing reads — the scheduler's database, its window's, or the
    /// container's — through <see cref="IExecutionHistoryStore.GetExecution" />, which is the read that
    /// carries the captured log.
    /// </remarks>
    public async ValueTask<DashboardHistoryEntry?> GetExecution(string schedulerName, string entryId, CancellationToken cancellationToken = default)
    {
        await AuthorizeKey(schedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string name) = HistoryFor(schedulerName);
        ExecutionHistoryEntry? entry = await store
            .GetExecution(name, entryId, cancellationToken)
            .ConfigureAwait(false);

        return entry?.AsDashboardHistoryEntry();
    }

    /// <inheritdoc cref="QueryExecutions" />
    public async ValueTask<PagedResult<DashboardMisfireEntry>> QueryMisfires(DashboardMisfireQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        PagedResult<MisfireHistoryEntry> page = await store
            .QueryMisfires(query.AsMisfireHistoryQuery() with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);

        return DashboardHistoryMapping.Map(page, static entry => entry.AsDashboardMisfireEntry());
    }

    /// <inheritdoc cref="QueryExecutions" />
    public async ValueTask<int> CountMisfires(string schedulerName, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        await AuthorizeKey(schedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string name) = HistoryFor(schedulerName);
        return await store.CountMisfires(name, since, cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>
    /// Read from the store the history is read from, so a scheduler in another process answers from its
    /// host. A store that keeps no status raises <see cref="NotSupportedException" />, as the interface's
    /// default does.
    /// </remarks>
    public async ValueTask<JobRunStatus?> GetJobRunStatus(string schedulerName, JobKeyDto jobKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKey);

        await AuthorizeKey(schedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string name) = HistoryFor(schedulerName);
        return await store
            .GetJobRunStatus(name, AsJobKey(jobKey), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc cref="GetJobRunStatus" />
    public async ValueTask<List<JobRunStatus>> GetJobRunStatuses(string schedulerName, IReadOnlyCollection<JobKeyDto> jobKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobKeys);

        await AuthorizeKey(schedulerName, cancellationToken).ConfigureAwait(false);
        if (jobKeys.Count == 0)
        {
            return [];
        }

        JobKey[] keys = new JobKey[jobKeys.Count];
        int index = 0;
        foreach (JobKeyDto jobKey in jobKeys)
        {
            keys[index++] = AsJobKey(jobKey);
        }

        (IExecutionHistoryStore store, string name) = HistoryFor(schedulerName);
        PagedResult<JobRunStatus> page = await store
            .QueryJobRunStatuses(new JobRunStatusQuery { SchedulerName = name, Jobs = keys, Take = PagedQuery.All }, cancellationToken)
            .ConfigureAwait(false);

        return [.. page.Items];
    }

    /// <inheritdoc cref="GetJobRunStatus" />
    public async ValueTask<PagedResult<JobRunStatus>> QueryJobRunStatuses(JobRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        return await store
            .QueryJobRunStatuses(query with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <remarks>
    /// Judged as the HTTP API judges it (#4502): a scheduler in another process is asked through its route, so its host
    /// answers with its own requirements; a scheduler of this process, a window included, is judged here from the store
    /// the history is read from. A history that keeps no status raises <see cref="NotSupportedException" />, as the
    /// interface's default does.
    /// </remarks>
    public async ValueTask<List<JobHealth>> GetJobHealth(string schedulerName, JobHealthQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
        return await JobHealthReading.Read(scheduler, () => HistoryFor(schedulerName).Store, query, cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>
    /// Read from the store the history is read from, as the job statuses are: a scheduler in another process is
    /// answered by its host, in one request for the page's triggers. A store that keeps no trigger status raises
    /// <see cref="NotSupportedException" />, as the interface's default does.
    /// </remarks>
    public async ValueTask<PagedResult<TriggerRunStatus>> QueryTriggerRunStatuses(TriggerRunStatusQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        return await store
            .QueryTriggerRunStatuses(query with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <remarks>
    /// Read from the store the history is read from, as the listing is, so a chart counts the rows its page
    /// lists. A scheduler in another process is counted by its host.
    /// </remarks>
    public async ValueTask<ExecutionStatistics> QueryExecutionStatistics(ExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        return await store
            .QueryExecutionStatistics(query with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <remarks>
    /// Read from the store the run statistics are read from, so a ranking is over the runs the chart beside it counts.
    /// </remarks>
    public async ValueTask<JobExecutionStatistics> QueryJobExecutionStatistics(JobExecutionStatisticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await AuthorizeKey(query.SchedulerName, cancellationToken).ConfigureAwait(false);

        (IExecutionHistoryStore store, string schedulerName) = HistoryFor(query.SchedulerName);
        return await store
            .QueryJobExecutionStatistics(query with { SchedulerName = schedulerName }, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the store <see cref="HistoryFor" /> reads <paramref name="schedulerKey" />'s history from is the
    /// in-memory one. A store an application registered, through <c>IDashboardHistoryStore</c>, may be a database, so
    /// it is not claimed to be.
    /// </summary>
    public bool IsHistoryInProcessMemory(string schedulerKey)
    {
        return ExecutionHistoryLookup.Find(serviceProvider, attachedStores, historyStore, schedulerKey, out _, out _) is InMemoryExecutionHistoryStore;
    }

    /// <summary>
    /// The store that holds one scheduler's history — its own process's — and the name that store knows
    /// the scheduler by.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A scheduler registered with <c>AddQuartzHttpClient</c> has a reader of its target's history keyed
    /// by its name, and that registration is what says the scheduler is somewhere else — the same thing
    /// <see cref="SchedulerOrigin.Remote" /> says in a listing, asked without a listing's cost. Every
    /// other scheduler's history is this process's, which is where its recorder writes.
    /// </para>
    /// <para>
    /// The name comes back beside the store because a page addresses a scheduler by its key,
    /// <c>test/reporting</c>, and a store's rows are keyed by the scheduler's own name, <c>reporting</c>:
    /// a query carrying the key would match nothing. A scheduler of this process whose name contains
    /// <c>/</c> keeps the whole of it.
    /// </para>
    /// <para>
    /// A remote target whose API does not serve history raises <see cref="NotSupportedException" />, and
    /// the pages that read it say so rather than showing an empty page or a zero — which would be an
    /// answer nobody gave. So does a window whose cluster keeps no history in its database.
    /// </para>
    /// <para>
    /// The rule is <see cref="ExecutionHistoryLookup" />'s, which the HTTP API's history routes follow
    /// too, so a scheduler has one history whichever of them is asked.
    /// </para>
    /// </remarks>
    private (IExecutionHistoryStore Store, string SchedulerName) HistoryFor(string schedulerKey)
    {
        IExecutionHistoryStore store = ExecutionHistoryLookup.Find(serviceProvider, attachedStores, historyStore, schedulerKey, out string schedulerName, out string? refusal)
            ?? throw new NotSupportedException(refusal);

        return (store, schedulerName);
    }

    private static GroupMatcher<TKey>? BuildGroupMatcher<TKey>(string? groupFilter) where TKey : Key<TKey>
    {
        return string.IsNullOrWhiteSpace(groupFilter) ? null : GroupMatcher<TKey>.GroupContains(groupFilter);
    }

    private static NameMatcher<TKey>? BuildNameMatcher<TKey>(string? nameFilter) where TKey : Key<TKey>
    {
        return string.IsNullOrWhiteSpace(nameFilter) ? null : NameMatcher<TKey>.NameContains(nameFilter);
    }

    private static TriggerKey[] AsTriggerKeys(IReadOnlyCollection<TriggerKeyDto> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        TriggerKey[] result = new TriggerKey[keys.Count];
        int index = 0;
        foreach (TriggerKeyDto key in keys)
        {
            result[index++] = AsTriggerKey(key);
        }

        return result;
    }

    private static List<TriggerKeyDto> AsTriggerKeyDtos(List<TriggerKey> keys)
    {
        List<TriggerKeyDto> result = new(keys.Count);
        foreach (TriggerKey key in keys)
        {
            result.Add(new TriggerKeyDto(key.Group, key.Name));
        }

        return result;
    }

    private static JobKey[] AsJobKeys(IReadOnlyCollection<JobKeyDto> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        JobKey[] result = new JobKey[keys.Count];
        int index = 0;
        foreach (JobKeyDto key in keys)
        {
            result[index++] = AsJobKey(key);
        }

        return result;
    }

    private static List<JobKeyDto> AsJobKeyDtos(List<JobKey> keys)
    {
        List<JobKeyDto> result = new(keys.Count);
        foreach (JobKey key in keys)
        {
            result.Add(new JobKeyDto(key.Group, key.Name));
        }

        return result;
    }

    private static JobKey AsJobKey(JobKeyDto key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new JobKey(key.Name, key.Group);
    }

    private static TriggerKey AsTriggerKey(TriggerKeyDto key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new TriggerKey(key.Name, key.Group);
    }

    private static TriggerKeyDto? AsTriggerKeyDto(TriggerKey? key)
    {
        return key is null ? null : new TriggerKeyDto(key.Group, key.Name);
    }

    /// <summary>
    /// The one place a job type name given to this client becomes a job, and therefore the one place
    /// <see cref="QuartzDashboardOptions.IsJobTypeAllowed" /> is enforced.
    /// </summary>
    /// <remarks>
    /// An instance method for that: it needs the options, which is also what keeps the refusal in the
    /// client rather than in whatever called it — the same reason <see cref="EnsureWritable" /> is here.
    /// </remarks>
    private IJobDetail BuildJobDetail(JobDetailDto source)
    {
        if (string.IsNullOrWhiteSpace(source.JobType))
        {
            throw new InvalidOperationException("Job type is required.");
        }

        // Asked before anything is built, and asked with the name as it was written: the dashboard does
        // not resolve a job type name it is handed, so a predicate over the string is all there is to ask.
        Func<string, bool>? isJobTypeAllowed = options.Value.IsJobTypeAllowed;
        if (isJobTypeAllowed is not null && !isJobTypeAllowed(source.JobType))
        {
            throw new UnauthorizedAccessException($"Job type '{source.JobType}' is not allowed.");
        }

        JobDataMap jobDataMap = source.JobDataMap ?? new JobDataMap();

        // The type name is stored unresolved on purpose: resolving a name that arrived with the request
        // would have this process probe its assemblies for whatever the caller named. The scheduler
        // resolves it through the type load path when the job runs.
        JobBuilder<IJob> builder = JobBuilder.Create()
            .OfType((JobType) source.JobType)
            .WithIdentity(source.Name, source.Group)
            .WithDescription(source.Description)
            .StoreDurably(source.Durable)
            .RequestRecovery(source.RequestsRecovery)
            .UsingJobData(jobDataMap);

        // Stated only when the request stated them, so that an omitted flag leaves
        // [DisallowConcurrentExecution] on the job whose author declared it.
        if (source.ConcurrentExecutionDisallowed.HasValue)
        {
            builder = builder.DisallowConcurrentExecution(source.ConcurrentExecutionDisallowed.Value);
        }

        if (source.PersistJobDataAfterExecution.HasValue)
        {
            builder = builder.PersistJobDataAfterExecution(source.PersistJobDataAfterExecution.Value);
        }

        return builder.Build();
    }

    private static async ValueTask ScheduleTriggerOnly(IScheduler scheduler, ITrigger trigger, ScheduleJobOptions options, CancellationToken cancellationToken = default)
    {
        _ = await scheduler.ScheduleJob(trigger, options, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask ScheduleJobWithTrigger(IScheduler scheduler, IJobDetail jobDetail, ITrigger trigger, ScheduleJobOptions options, CancellationToken cancellationToken = default)
    {
        _ = await scheduler.ScheduleJob(jobDetail, trigger, options, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask RescheduleTrigger(IScheduler scheduler, TriggerKey key, RescheduleRequest request, CancellationToken cancellationToken = default)
    {
        _ = request.KeepPause
            ? await scheduler.RescheduleJobWith(key, request.NewTrigger, RescheduleJobOptions.KeepingPause, cancellationToken).ConfigureAwait(false)
            : await scheduler.RescheduleJob(key, request.NewTrigger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The scheduler <paramref name="schedulerName" /> names, once the visitor has been found to be
    /// allowed it. Every scheduler-scoped member of this client goes through here.
    /// </summary>
    /// <remarks>
    /// The policy is evaluated before the repository is asked anything, so a refusal cannot be told from
    /// a name that does not exist — the same order the HTTP API's per-scheduler filter runs in.
    /// </remarks>
    private async ValueTask<IScheduler> ResolveScheduler(string schedulerName, CancellationToken cancellationToken)
    {
        SchedulerResolution resolved = await Resolve(schedulerName, cancellationToken).ConfigureAwait(false);
        return resolved.Scheduler;
    }

    /// <summary>
    /// What <paramref name="schedulerName" /> — a key: <c>target/name</c>, or a bare name — resolves to,
    /// once the visitor has been found to be allowed it.
    /// </summary>
    /// <remarks>
    /// The rule is <see cref="SchedulerLookup" />'s, which the HTTP API follows too: a bare key is the
    /// scheduler reached through no target, and a targeted key is the proxy or window behind that target.
    /// A bare name that only targets hold is refused naming them, so the page can spell the key that
    /// would have resolved.
    /// </remarks>
    private async ValueTask<SchedulerResolution> Resolve(string schedulerName, CancellationToken cancellationToken)
    {
        SchedulerRef key = SchedulerRef.Parse(schedulerName);
        SchedulerResolution? resolved = SchedulerLookup.Resolve(schedulerRepository, attachedStores.Windows, key);

        // Authorized on what the key resolved to, so a scheduler of this process whose name contains '/'
        // is asked about by that name, as it was before keys existed. The parsed halves stand in only
        // when nothing resolved, and the refusal comes before the not-found, so a visitor who may not see
        // a scheduler cannot learn whether it exists.
        await Authorize(resolved?.Ref ?? key, cancellationToken).ConfigureAwait(false);

        return resolved ?? throw new KeyNotFoundException(SchedulerLookup.NotFoundMessage(schedulerRepository, key));
    }

    /// <summary>
    /// Authorizes a key for a member that reads no scheduler — the history members — by the halves the
    /// key resolves to, as <see cref="Resolve" /> does, without requiring that it resolves: a history
    /// may outlive the scheduler that wrote it.
    /// </summary>
    private ValueTask AuthorizeKey(string schedulerName, CancellationToken cancellationToken)
    {
        SchedulerRef key = SchedulerRef.Parse(schedulerName);
        SchedulerRef identity = SchedulerLookup.Resolve(schedulerRepository, attachedStores.Windows, key)?.Ref ?? key;
        return Authorize(identity, cancellationToken);
    }

    /// <summary>
    /// Makes a change that answers nothing: <see cref="Change{T}" />, recorded as done when it returns.
    /// </summary>
    private async ValueTask Change(
        string schedulerName,
        WireRoute route,
        ActionSubject subject,
        Func<IScheduler, ActionSubject, ValueTask> change,
        CancellationToken cancellationToken,
        bool carriesJobData = false,
        string? nodeLocal = null)
    {
        await Change(
            schedulerName,
            route,
            subject,
            async (scheduler, audited) =>
            {
                await change(scheduler, audited).ConfigureAwait(false);
                return true;
            },
            static _ => true,
            cancellationToken,
            carriesJobData,
            nodeLocal).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes a change on the scheduler <paramref name="schedulerName" /> names, as <paramref name="route" />. Every
    /// mutating member of this client goes through here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Refused in order: <see cref="QuartzDashboardOptions.ReadOnly" />, which asks nothing, before the key is
    /// resolved, as it always was; the scheduler policy as the key is resolved; then
    /// <see cref="QuartzDashboardOptions.OperationAuthorizationPolicy" /> at the level <paramref name="route" />
    /// needs; then, for a verb that belongs to one process (<paramref name="nodeLocal" />), a window or a cluster;
    /// and last the application's <see cref="IOperatorActionAuditor" />s. All before anything reaches the scheduler,
    /// so a refused call is never sent to a scheduler in another process.
    /// </para>
    /// <para>
    /// With an auditor registered, a role's refusal is recorded to it as refused, an auditor's refusal raises
    /// <see cref="OperationRefusedException" /> with its reason, which the pages show as they show a role's, and how
    /// the change ended is recorded once it has: done, not applied when <paramref name="applied" /> says the answer
    /// changed nothing, or failed. A record that failed adds a warning toast, worded from how the change ended and
    /// naming what it was done to, beside the page's own toast: the outcome stands.
    /// <paramref name="change" /> is handed the subject as authorized, whose requester an auditor may have named.
    /// </para>
    /// </remarks>
    private async ValueTask<T> Change<T>(
        string schedulerName,
        WireRoute route,
        ActionSubject subject,
        Func<IScheduler, ActionSubject, ValueTask<T>> change,
        Func<T, bool> applied,
        CancellationToken cancellationToken,
        bool carriesJobData = false,
        string? nodeLocal = null)
    {
        EnsureWritable();
        SchedulerResolution resolved = await Resolve(schedulerName, cancellationToken).ConfigureAwait(false);
        OperatorAudit? audit = OperatorAudit.Of(serviceProvider);

        try
        {
            await authorization.EnsureAllowed(resolved.Ref, route, carriesJobData, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationRefusedException refusal) when (audit is not null)
        {
            OperatorAction refused = subject.ToAction(OperatorChannel.Dashboard, await authorization.Visitor().ConfigureAwait(false), route, refusal.Required, resolved.Ref);
            bool recorded = await audit.Record(serviceProvider, refused, new OperatorActionOutcome(OperatorActionResult.Refused) { Message = $"needs {refusal.Required}" }, AuditLog)
                .ConfigureAwait(false);
            WarnUnlessRecorded(recorded, OperatorActionResult.Refused, subject, route, resolved.Ref);
            throw;
        }

        if (nodeLocal is not null)
        {
            EnsureNotAWindow(resolved, nodeLocal);
            EnsureNotACluster(resolved, nodeLocal);
        }

        if (audit is null)
        {
            return await change(resolved.Scheduler, subject).ConfigureAwait(false);
        }

        SchedulerAccess access = SchedulerRoutes.RequiredAccess(route, carriesJobData);
        OperatorAction action = subject.ToAction(OperatorChannel.Dashboard, await authorization.Visitor().ConfigureAwait(false), route, access, resolved.Ref);
        AuditVerdict verdict = await audit.Authorize(serviceProvider, action, AuditLog, cancellationToken).ConfigureAwait(false);
        if (!verdict.Allowed)
        {
            WarnUnlessRecorded(verdict.Recorded, OperatorActionResult.Refused, subject, route, resolved.Ref);
            throw new OperationRefusedException(route.Name, resolved.Ref.Key, access, verdict.Reason);
        }

        T result;
        try
        {
            result = await change(resolved.Scheduler, subject with { RequestedBy = verdict.Action.RequestedBy }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            bool recorded = await audit.Record(
                serviceProvider,
                verdict.Action,
                new OperatorActionOutcome(OperatorActionResult.Failed) { Message = exception.Message, Exception = exception },
                AuditLog).ConfigureAwait(false);
            WarnUnlessRecorded(recorded, OperatorActionResult.Failed, subject, route, resolved.Ref);
            throw;
        }

        OperatorActionOutcome outcome = new(applied(result) ? OperatorActionResult.Done : OperatorActionResult.NotApplied);
        bool done = await audit.Record(serviceProvider, verdict.Action, outcome, AuditLog).ConfigureAwait(false);
        WarnUnlessRecorded(done, outcome.Result, subject, route, resolved.Ref);

        return result;
    }

    /// <summary>
    /// Warns the visitor when the application's audit could not record how a change ended: the only sign on the page
    /// that the record is missing.
    /// </summary>
    private void WarnUnlessRecorded(bool recorded, OperatorActionResult result, ActionSubject subject, WireRoute route, SchedulerRef key)
    {
        if (!recorded)
        {
            serviceProvider.GetService<ToastService>()?.Warning(AuditFailedWarning(result, TargetOf(subject, route, key)));
        }
    }

    /// <summary>
    /// The warning a visitor is shown when the application's audit could not record a change, worded from how the
    /// change ended, so it never contradicts the page's own toast beside it.
    /// </summary>
    /// <param name="result">How the change ended.</param>
    /// <param name="target">What it was done to, as <see cref="TargetOf" /> names it.</param>
    internal static string AuditFailedWarning(OperatorActionResult result, string target) => result switch
    {
        OperatorActionResult.Done => $"The action on {target} was done, but the application's audit could not record it.",
        OperatorActionResult.NotApplied => $"The action on {target} changed nothing, and the application's audit could not record it.",
        OperatorActionResult.Refused => $"The action on {target} was refused, and the application's audit could not record it.",
        _ => $"The action on {target} failed, and the application's audit could not record it.",
    };

    /// <summary>
    /// What a change was done to, in the visitor's words: a trigger or a job by its key, a selection by its count, a
    /// group, a calendar, a firing, or else the scheduler.
    /// </summary>
    internal static string TargetOf(ActionSubject subject, WireRoute route, SchedulerRef key)
    {
        if (subject.Triggers is { Count: > 0 } triggers)
        {
            return triggers.Count == 1 ? "trigger " + triggers[0] : TriggerSelectionActions.Triggers(triggers.Count, "selected");
        }

        if (subject.Jobs is { Count: > 0 } jobs)
        {
            return jobs.Count == 1
                ? "job " + jobs[0]
                : jobs.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " selected jobs";
        }

        if (subject.Group is { } group)
        {
            bool triggerGroup = route.Name.Contains("Trigger", StringComparison.Ordinal);
            return (triggerGroup ? "trigger group " : "job group ") + group.CompareToValue;
        }

        if (subject.CalendarName is { } calendar)
        {
            return "calendar " + calendar;
        }

        return subject.FireInstanceId is { } firing ? "firing " + firing : "scheduler " + key.Key;
    }

    /// <summary>Where an auditor that threw is logged: <c>9120</c> and <c>9121</c>.</summary>
    private IOperatorAuditLog AuditLog => serviceProvider.GetService<DashboardAuditLog>() ?? new DashboardAuditLog(Microsoft.Extensions.Logging.Abstractions.NullLogger<DashboardActionLog>.Instance);

    /// <summary>
    /// The pause the scheduler is asked to make — <paramref name="details" />, with the requester an auditor named —
    /// or <see langword="null" /> for the reasonless pause, when it says nothing.
    /// </summary>
    private static PauseDetails? PauseOf(PauseDetails? details, ActionSubject subject)
    {
        PauseDetails? pause = ActionSubject.PauseFor(details, subject.RequestedBy);
        return PauseDetails.SaysNothing(pause) ? null : pause;
    }

    /// <summary>The job a page's job form names, for the action's subject.</summary>
    private static JobKey[]? JobOf(JobDetailDto? job)
    {
        return job is null || string.IsNullOrWhiteSpace(job.Name) ? null : [new JobKey(job.Name, job.Group)];
    }

    /// <summary>
    /// Refuses the call when the visitor may not have the dashboard any more, or does not pass
    /// <see cref="QuartzDashboardOptions.SchedulerAuthorizationPolicy" /> for the scheduler
    /// <paramref name="identity" /> names. With no such policy configured only the first is asked.
    /// </summary>
    private async ValueTask Authorize(SchedulerRef identity, CancellationToken cancellationToken)
    {
        await authorization.EnsureOpen(cancellationToken).ConfigureAwait(false);
        if (!authorization.IsEnabled)
        {
            return;
        }

        SchedulerResource resource = new(identity.SchedulerName) { Target = identity.Target };
        if (!await authorization.IsAuthorized(resource, cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException($"Not authorized for scheduler '{identity.Key}'.");
        }
    }

    /// <summary>
    /// The ceiling: <see cref="QuartzDashboardOptions.ReadOnly" /> refuses every change, whatever the
    /// visitor's role.
    /// </summary>
    private void EnsureWritable()
    {
        if (options.Value.ReadOnly)
        {
            throw new InvalidOperationException("Quartz dashboard is configured as read-only.");
        }
    }

    /// <summary>
    /// Refuses the operations that are a property of a process rather than of a schedule, for a window
    /// onto an attached store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A window is a scheduler this process built over somebody else's database and never started, so
    /// starting it, standing it down or shutting it down would all act on <em>this</em> object and reach
    /// nobody: the nodes doing the work would not notice, and an operator would believe a cluster had been
    /// stood down. The pages hide these for a window, and this is what makes hiding them safe — the same
    /// argument <see cref="EnsureWritable" /> makes about <see cref="QuartzDashboardOptions.ReadOnly" />.
    /// </para>
    /// <para>
    /// Everything the <em>store</em> is stays available: pausing, resuming, rescheduling, triggering
    /// now, adding and deleting are writes to the shared tables, and whichever node picks the work up
    /// honours them. So is interrupting, from 4.7: the request is a write to the firing's row, which the
    /// node running it reads.
    /// </para>
    /// </remarks>
    private static void EnsureNotAWindow(SchedulerResolution resolved, string what)
    {
        if (resolved.IsWindow)
        {
            throw new NotSupportedException(
                $"Cannot {what} through a window: '{resolved.Ref.Key}' is read through the store attached to this "
                + "dashboard, not run by this process, and nothing in a shared database carries an instruction to a "
                + "node. Reach the node itself — an HTTP API target, or an agent — for anything that belongs to one "
                + "process.");
        }
    }

    /// <summary>
    /// Refuses the lifecycle verbs for a cluster, which is every node at once and has no way to say which.
    /// </summary>
    /// <remarks>
    /// The Cluster page is where a node is reached: each node fronted by a member target offers the verb
    /// through the member's own key. Interrupting is not refused — the cluster routes it to the node that
    /// owns the firing — and neither is anything the store is.
    /// </remarks>
    private static void EnsureNotACluster(SchedulerResolution resolved, string what)
    {
        if (resolved.Scheduler is IProxyScheduler { Origin: SchedulerOrigin.Cluster })
        {
            throw new NotSupportedException(
                $"Cannot {what} on a cluster: '{resolved.Ref.Key}' is every node of the cluster at once, and this acts "
                + "on one node. Open the Cluster page and pick the node.");
        }
    }

    /// <remarks>
    /// A scheduler that limits nothing and a scheduler that cannot say are different answers, and the
    /// overview shows them differently: the first has every group unlimited, the second has an execution
    /// panel that can only say so. Both used to arrive here as a bare <see langword="null" />.
    /// </remarks>
    public async ValueTask<ExecutionLimitsDto> GetExecutionLimits(string schedulerName, CancellationToken cancellationToken = default)
    {
        IScheduler scheduler = await ResolveScheduler(schedulerName, cancellationToken).ConfigureAwait(false);

        ExecutionLimits? limits;
        try
        {
            limits = await scheduler.GetExecutionLimits(cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            // Every scheduler Quartz ships implements this, HttpScheduler included — it reads the HTTP
            // API's execution-limits endpoint. An IScheduler of an application's own need not, and
            // reporting its refusal as "nothing is limited" would be a fabricated answer.
            return ExecutionLimitsDto.CannotReport;
        }

        // The configuration spellings, so that the overview can join a firing's execution group to the
        // limit that governs it: "_" for the ungrouped bucket, "*" for the catch-all, else the name.
        Dictionary<string, DashboardExecutionLimit> groups = new(StringComparer.Ordinal);
        if (limits is not null)
        {
            foreach (ExecutionGroupLimit limit in limits.Groups)
            {
                groups[limit.Group.ToConfigurationKey()] = new DashboardExecutionLimit(limit.MaxConcurrent, limit.Scope);
            }
        }

        return new ExecutionLimitsDto(groups, limits?.UsesTriggerGroupWhenUnset ?? false);
    }
}
