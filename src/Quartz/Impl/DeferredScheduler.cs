using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Extensibility;

namespace Quartz.Impl;

/// <summary>
/// The <see cref="IScheduler"/> a container hands out: a handle to a scheduler that is built when it is
/// first used rather than when it is injected.
/// </summary>
/// <remarks>
/// <para>
/// A scheduler cannot be constructed by the container directly — building one is asynchronous, and the
/// container only constructs synchronously — which is why <see cref="ISchedulerFactory"/> exists. This
/// proxy is what lets <c>IScheduler</c> nevertheless be an ordinary service: every member forwards to the
/// scheduler the factory produces, resolving it on first use and remembering it.
/// </para>
/// <para>
/// The asynchronous members are always safe, because they can await the scheduler being built. The
/// synchronous ones — <see cref="SchedulerInstanceId"/>, <see cref="Status"/>, <see cref="Context"/> and
/// <see cref="ListenerManager"/> — can only answer once the scheduler exists, and throw
/// <see cref="InvalidOperationException"/> when reading one would have to build it. Under the hosted
/// service that never happens: it builds every scheduler in the container while the host starts, which
/// is all these members need — starting them is a separate step, and by default waits until the
/// application has started. <see cref="SchedulerName"/> is answered without resolving anything, because
/// a registration always knows the name it was made under.
/// </para>
/// </remarks>
internal sealed class DeferredScheduler : IScheduler, ISharedExecutionGroupSource, IFiringWaitingScheduler, IStartupDeclarationsScheduler, IFireInstanceLogScheduler, IJobHealthScheduler, IExecutionHistoryScheduler, IDisposable
{
    private readonly ISchedulerFactory factory;
    private readonly IOptionsMonitor<QuartzSchedulerOptions> options;
    private readonly string optionsName;
    private readonly string? registrationName;
    private readonly ILogger<DeferredScheduler> logger;

    private IScheduler? scheduler;
    private Task<IScheduler>? creation;

    public DeferredScheduler(
        ISchedulerFactory factory,
        IOptionsMonitor<QuartzSchedulerOptions> options,
        SchedulerKey schedulerKey,
        ILogger<DeferredScheduler> logger)
    {
        this.factory = factory;
        this.options = options;
        optionsName = schedulerKey.OptionsName;
        registrationName = schedulerKey.Key as string;
        this.logger = logger;
    }

    /// <summary>
    /// The scheduler, resolving it if this is the first use.
    /// </summary>
    private ValueTask<IScheduler> Resolve(CancellationToken cancellationToken)
    {
        // The factory caches, so asking it again would be correct — but it takes a lock and a repository
        // lookup to say so, and this sits in front of every call a caller makes.
        var resolved = scheduler;
        return resolved is not null && !IsDown(resolved) ? new ValueTask<IScheduler>(resolved) : Create(cancellationToken);

        async ValueTask<IScheduler> Create(CancellationToken cancellationToken)
        {
            Forget();
            return scheduler = await factory.GetScheduler(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The scheduler, for the members that cannot wait for one to be built.
    /// </summary>
    /// <remarks>
    /// A scheduler that already exists is handed back — which is the normal case, since the hosted
    /// service builds every scheduler in the container at startup. Otherwise the build is started and
    /// kept, so a caller that asks again gets that same attempt rather than starting another, and its
    /// failure is reported rather than lost.
    /// </remarks>
    private IScheduler Resolved
    {
        get
        {
            var resolved = scheduler;
            if (resolved is not null && !IsDown(resolved))
            {
                return resolved;
            }

            if (resolved is not null)
            {
                Forget();
            }

            var pending = creation ??= factory.GetScheduler().AsTask();
            if (pending.IsCompleted)
            {
                // Rethrows on the awaiter rather than wrapping in AggregateException, so a configuration
                // failure reads the same here as it does from an awaited call.
                return scheduler = pending.GetAwaiter().GetResult();
            }

            throw new InvalidOperationException(
                $"Scheduler '{SchedulerName}' has not been started yet, so this member cannot be read. "
                + "Resolve the scheduler after the host has started, or await any of its methods first — "
                + "building a scheduler is asynchronous, and a property cannot wait for it.");
        }
    }

    /// <summary>
    /// Whether the scheduler this handle remembers has stopped for good.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A handle outlives the scheduler it points at. <see cref="ISchedulerRuntime.Restart" /> shuts one
    /// generation down and builds another under the same name, and every
    /// <c>[FromKeyedServices("acme")] IScheduler</c> in the application holds one of these — so without
    /// this check the whole application would go on injecting the dead generation while the repository,
    /// the dashboard and the HTTP API all showed the live one. The registration is the identity here,
    /// not the instance.
    /// </para>
    /// <para>
    /// Asking the factory again is what finds the replacement: it answers from the repository, where the
    /// new generation bound itself. With no live scheduler under the name it refuses exactly as it did
    /// before, and says so — a shut-down scheduler is not silently rebuilt.
    /// </para>
    /// <para>
    /// One volatile field read and one status read per forwarded call on the ordinary path, where the
    /// status is a field on the scheduler this points at.
    /// </para>
    /// </remarks>
    private static bool IsDown(IScheduler scheduler)
    {
        return scheduler.Status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown;
    }

    /// <summary>
    /// Drops what this handle remembers, so the next use asks the factory rather than answering with a
    /// scheduler that has stopped.
    /// </summary>
    /// <remarks>
    /// The completed <see cref="creation" /> has to go with it: it holds the same dead scheduler, and a
    /// synchronous member that only cleared the field would read it straight back out.
    /// </remarks>
    private void Forget()
    {
        scheduler = null;
        creation = null;
    }

    public string SchedulerName => registrationName ?? options.Get(optionsName).InstanceName;

    public string SchedulerInstanceId => Resolved.SchedulerInstanceId;

    /// <summary>
    /// The instance Id of the scheduler this handle points at, building it first if nothing has yet.
    /// </summary>
    /// <remarks>
    /// <see cref="Resolve" /> rather than <see cref="Resolved" />: this member can wait for a scheduler
    /// to be built, so it answers where the property would have to refuse.
    /// </remarks>
    public async ValueTask<string> GetSchedulerInstanceId(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetSchedulerInstanceId(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The built scheduler's clock, or the system clock while there is no scheduler yet.
    /// </summary>
    /// <remarks>
    /// The field rather than <see cref="Resolved" />: reading a clock is not a reason to build a
    /// scheduler, and building one here would turn a property read into a blocking wait on
    /// asynchronous work. Every scheduler this defers to that was given a clock of its own reports it
    /// from the moment it exists, which is before anything can have scheduled anything on it.
    /// </remarks>
    public TimeProvider TimeProvider => scheduler?.TimeProvider ?? TimeProvider.System;

    public SchedulerContext Context => Resolved.Context;

    public SchedulerStatus Status => Resolved.Status;

    /// <summary>
    /// Where the scheduler this handle points at is in its lifecycle, building it first if nothing has
    /// yet.
    /// </summary>
    /// <remarks>
    /// <see cref="Resolve" /> rather than <see cref="Resolved" />: this member can wait for a scheduler
    /// to be built, so it answers where the property would have to refuse.
    /// </remarks>
    public async ValueTask<SchedulerStatus> GetStatus(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetStatus(cancellationToken).ConfigureAwait(false);
    }

    public IListenerManager ListenerManager => Resolved.ListenerManager;

    public async ValueTask<SchedulerMetadata> GetMetadata(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetMetadata(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<FireInstance>> QueryFireInstances(FireInstanceQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryFireInstances(query, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<ClusterNode>> QueryClusterNodes(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryClusterNodes(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask Start(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.Start(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask StartDelayed(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.StartDelayed(delay, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask Standby(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.Standby(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask Shutdown(bool waitForJobsToComplete = false, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.Shutdown(waitForJobsToComplete, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Disposes the scheduler if one was built, and does nothing at all if none was.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the one member that must not resolve. Every other one builds the scheduler because a
    /// caller asked it to do something; building one here would start a scheduler — and, under a
    /// persistent store, open a database connection — on the way out of a container that never used it,
    /// only to shut it straight back down.
    /// </para>
    /// <para>
    /// A failed shutdown is logged as event 4033, not thrown, whether the container or the application
    /// disposes this. The container is the one that matters: it stops at the first disposal that throws.
    /// </para>
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        // The field, not Resolved: an in-flight build has not produced a scheduler to dispose, and
        // waiting for one so it can be shut down is the same wasted work as starting one.
        IScheduler? built = scheduler;
        return built is null ? default : ShutdownOnContainerDisposal.DisposeScheduler(built, logger);
    }

    /// <inheritdoc cref="DisposeAsync" />
    /// <remarks>
    /// Present because <c>ServiceProvider.Dispose()</c> throws on a service that is only
    /// <see cref="IAsyncDisposable" />, and every container that injected an <see cref="IScheduler" />
    /// holds this one. That throw ended the container's disposal before the scheduler was shut down.
    /// This blocks on <see cref="DisposeAsync" />, as <see cref="ShutdownOnContainerDisposal.Dispose" /> does.
    /// </remarks>
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask<DateTimeOffset> ScheduleJob(IJobDetail jobDetail, ITrigger trigger, ScheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ScheduleJob(jobDetail, trigger, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<DateTimeOffset> ScheduleJob(ITrigger trigger, ScheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ScheduleJob(trigger, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ScheduleTriggerResult> ScheduleTrigger(ITrigger trigger, TriggerConflict onConflict, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ScheduleTrigger(trigger, onConflict, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ScheduleJobs(IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>> triggersAndJobs, ScheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.ScheduleJobs(triggersAndJobs, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ScheduleJob(IJobDetail jobDetail, IReadOnlyCollection<ITrigger> triggersForJob, ScheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.ScheduleJob(jobDetail, triggersForJob, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> UnscheduleJob(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.UnscheduleJob(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> UnscheduleJobs(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.UnscheduleJobs(triggerKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> UnscheduleJobs(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.UnscheduleJobs(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<DateTimeOffset?> RescheduleJob(TriggerKey triggerKey, ITrigger newTrigger, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.RescheduleJob(triggerKey, newTrigger, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<DateTimeOffset?> RescheduleJobWith(TriggerKey triggerKey, ITrigger newTrigger, RescheduleJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.RescheduleJobWith(triggerKey, newTrigger, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> UpdateTriggerDetails(TriggerKey triggerKey, TriggerDetailsUpdate update, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.UpdateTriggerDetails(triggerKey, update, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask SetExecutionLimits(ExecutionLimits? limits, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.SetExecutionLimits(limits, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ExecutionLimits?> GetExecutionLimits(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetExecutionLimits(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask AddJob(IJobDetail jobDetail, AddJobOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.AddJob(jobDetail, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> DeleteJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.DeleteJob(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<JobKey>> DeleteJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.DeleteJobs(jobKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<JobKey>> DeleteJobs(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.DeleteJobs(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask TriggerJob(JobKey jobKey, JobDataMap? data = null, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.TriggerJob(jobKey, data, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> PauseJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJob(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> PauseJobGroups(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJobGroups(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<JobKey>> PauseJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJobs(jobKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> PauseTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> PauseTriggerGroups(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> PauseTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> ResumeJob(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeJob(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> ResumeJobGroups(GroupMatcher<JobKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeJobGroups(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<JobKey>> ResumeJobs(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeJobs(jobKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> ResumeTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> ResumeTriggerGroups(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeTriggerGroups(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> ResumeTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResumeTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask PauseAll(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.PauseAll(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ResumeAll(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.ResumeAll(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> PauseTriggerWith(TriggerKey triggerKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTriggerWith(triggerKey, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> PauseJobWith(JobKey jobKey, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJobWith(jobKey, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> PauseTriggerGroupsWith(GroupMatcher<TriggerKey> matcher, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTriggerGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<string>> PauseJobGroupsWith(GroupMatcher<JobKey> matcher, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJobGroupsWith(matcher, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask PauseAllWith(PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.PauseAllWith(details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> PauseTriggersWith(IReadOnlyCollection<TriggerKey> triggerKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseTriggersWith(triggerKeys, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<JobKey>> PauseJobsWith(IReadOnlyCollection<JobKey> jobKeys, PauseDetails? details, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.PauseJobsWith(jobKeys, details, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PauseInfo?> GetTriggerPause(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetTriggerPause(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PauseInfo?> GetTriggerGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetTriggerGroupPause(groupName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PauseInfo?> GetJobGroupPause(string groupName, CancellationToken cancellationToken = default)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetJobGroupPause(groupName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<JobHeader>> QueryJobs(JobQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryJobs(query, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<TriggerHeader>> QueryTriggers(TriggerQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryTriggers(query, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the scheduler this handle resolves to, which asks its store when it can and otherwise lists the
    /// job's trigger headers.
    /// </summary>
    /// <remarks>
    /// The <see cref="IScheduler" /> an application is injected, so it is the one a typed <c>TriggerJob</c>
    /// usually goes through (#4174).
    /// </remarks>
    async ValueTask<string?> ISharedExecutionGroupSource.GetSharedExecutionGroup(JobKey jobKey, CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await Core.ManualFiringExecutionGroup.SharedGroupOf(target, jobKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the wait on the scheduler this handle resolves to: the <see cref="IScheduler" /> an application is
    /// injected is the one <c>TriggerJobAndWait</c> usually goes through (#4414).
    /// </summary>
    async ValueTask<Core.FiringWatch> IFiringWaitingScheduler.Watch(TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return target is IFiringWaitingScheduler waiting
            ? await waiting.Watch(triggerKey, cancellationToken).ConfigureAwait(false)
            : throw SchedulerWaitExtensions.CannotWait(target);
    }

    /// <summary>
    /// Asks the scheduler this handle resolves to: the <see cref="IScheduler" /> an application is injected is the
    /// one a dashboard in its process reads (#4412).
    /// </summary>
    async ValueTask<bool?> IStartupDeclarationsScheduler.IsDeclaredAtStartup(TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await StartupDeclarations.IsDeclaredAtStartup(target, triggerKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads through the scheduler this handle resolves to: the <see cref="IScheduler" /> an application is injected
    /// is the one the HTTP API, the agent and a dashboard in its process read (#4437).
    /// </summary>
    async ValueTask<FireInstanceLog> IFireInstanceLogScheduler.ReadFireInstanceLog(FireInstanceLogRequest request, CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await FireInstanceLogs.Read(target, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the scheduler this handle resolves to: the <see cref="IScheduler" /> an application is injected answers
    /// as the HTTP API, the agent and a dashboard in its process do (#4502).
    /// </summary>
    async ValueTask<List<JobHealth>> IJobHealthScheduler.GetJobHealth(JobHealthQuery query, CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetJobHealth(query, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The history of the scheduler this handle resolves to, building it first when nothing has yet (#4584).
    /// </summary>
    async ValueTask<IExecutionHistoryStore?> IExecutionHistoryScheduler.GetExecutionHistoryStore(CancellationToken cancellationToken)
    {
        IScheduler target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetExecutionHistoryStore(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<JobGroup>> QueryJobGroups(JobGroupQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryJobGroups(query, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<TriggerGroup>> QueryTriggerGroups(TriggerGroupQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryTriggerGroups(query, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PagedResult<string>> QueryCalendarNames(CalendarQuery query, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.QueryCalendarNames(query, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<IJobDetail>> GetJobDetails(IReadOnlyCollection<JobKey> jobKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetJobDetails(jobKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<ITrigger>> GetTriggers(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetTriggers(triggerKeys, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IJobDetail?> GetJobDetail(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetJobDetail(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ITrigger?> GetTrigger(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetTrigger(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<TriggerState> GetTriggerState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetTriggerState(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> ResetTriggerFromErrorState(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResetTriggerFromErrorState(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<List<TriggerKey>> ResetTriggersFromErrorState(IReadOnlyCollection<TriggerKey> triggerKeys, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResetTriggersFromErrorState(triggerKeys, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="DelegatingScheduler.ResetTriggersFromErrorState(GroupMatcher{TriggerKey}, CancellationToken)" />
    public async ValueTask<List<TriggerKey>> ResetTriggersFromErrorState(GroupMatcher<TriggerKey> matcher, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.ResetTriggersFromErrorState(matcher, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask AddCalendar(string calendarName, ICalendar calendar, AddCalendarOptions options = default, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.AddCalendar(calendarName, calendar, options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> DeleteCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.DeleteCalendar(calendarName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ICalendar?> GetCalendar(string calendarName, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.GetCalendar(calendarName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> Interrupt(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.Interrupt(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> InterruptFireInstance(string fireInstanceId, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.InterruptFireInstance(fireInstanceId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> Exists(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.Exists(jobKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> Exists(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.Exists(triggerKey, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> Exists(string calendarName, CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        return await target.Exists(calendarName, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask Clear(CancellationToken cancellationToken = default)
    {
        var target = await Resolve(cancellationToken).ConfigureAwait(false);
        await target.Clear(cancellationToken).ConfigureAwait(false);
    }
}
