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

using Microsoft.Extensions.Logging;

namespace Quartz.Configuration;

/// <summary>
/// Every event configuration, dependency injection and hosting log — the parts a container builds a
/// scheduler out of — as source-generated methods with a pinned event id.
/// </summary>
/// <remarks>
/// <para>
/// Event ids 4000-4999 belong to this area and are allocated in file order: the configuration
/// diagnostics themselves first, then the scheduler factory, the instance id generator, the job
/// factories and the thread pools. Those last live in <c>Quartz.Impl</c> and reach these methods
/// through a <c>using Quartz.Configuration;</c>: one class per area is what makes an id range mean
/// something, and the area spans two namespaces.
/// </para>
/// <para>
/// An id, once given out, is what an operator filters and alerts on, so it is never reused for a
/// different event and never renumbered; <c>LogEventCatalogTest</c> makes a change to one a reviewed
/// diff.
/// </para>
/// </remarks>
internal static partial class ConfigurationLog
{
    [LoggerMessage(EventId = 4000, Level = LogLevel.Debug, Message = "The shared-database check could not read what database scheduler '{SchedulerName}' talks to.")]
    public static partial void SharedDatabaseCheckUnavailable(this ILogger logger, string schedulerName, Exception exception);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' (data source '{DataSource}', table prefix '{TablePrefix}') and scheduler '{OtherSchedulerName}' (data source '{OtherDataSource}', table prefix '{OtherTablePrefix}') use the same database with different table prefixes, so neither can see the other's rows. Schedulers sharing a database are normally told apart by SCHED_NAME and share one table prefix; separate table sets are legal, and if that is what you meant this warning is expected. If it is not, the scheduler with the wrong prefix starts cleanly, passes schema validation against the tables it was pointed at, and never sees its own data.")]
    public static partial void SchedulersShareDatabaseWithDifferentPrefixes(
        this ILogger logger,
        string schedulerName,
        string dataSource,
        string tablePrefix,
        string otherSchedulerName,
        string otherDataSource,
        string otherTablePrefix);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Information, Message = "Quartz Scheduler {Version} - '{SchedulerName}' with instanceId '{SchedulerInstanceId}' initialized")]
    public static partial void SchedulerInitialized(this ILogger logger, string version, string schedulerName, string schedulerInstanceId);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Information, Message = "Using thread pool '{ThreadPoolType}', size: {ThreadPoolSize}")]
    public static partial void UsingThreadPool(this ILogger logger, string? threadPoolType, int threadPoolSize);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Information, Message = "Using job store '{JobStoreType}', supports persistence: {SupportsPersistence}, clustered: {Clustered}")]
    public static partial void UsingJobStore(this ILogger logger, string? jobStoreType, bool supportsPersistence, bool clustered);

    [LoggerMessage(EventId = 4005, Level = LogLevel.Error, Message = "Couldn't generate instance id")]
    public static partial void InstanceIdGenerationFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4006, Level = LogLevel.Error, Message = "Got another exception while shutting down after instantiation exception")]
    public static partial void ShutdownAfterInstantiationFailureFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Information, Message = "Host name '{HostName}' was too long, shortened to '{Newname}'")]
    public static partial void HostNameShortened(this ILogger logger, string hostName, string newname);

    [LoggerMessage(EventId = 4008, Level = LogLevel.Warning, Message = "Failed to return a job after its creation failed; the original error follows")]
    public static partial void JobReturnAfterFailedCreationFailed(this ILogger logger, Exception exception);

    /// <remarks>
    /// The whole message is one placeholder because it is assembled at the call site out of the job
    /// type, the property and the value that would not go into it, and there are nine call sites that
    /// each word it differently. The text an operator reads is unchanged, the event id is what they
    /// filter on, and the <c>CA2254</c> pragma that used to stand here is gone.
    /// </remarks>
    [LoggerMessage(EventId = 4009, Level = LogLevel.Warning, Message = "{Problem}")]
    public static partial void JobPropertyNotSet(this ILogger logger, string problem, Exception? exception);

    [LoggerMessage(EventId = 4010, Level = LogLevel.Debug, Message = "Producing instance of Job '{JobKey}', class={JobFullName}")]
    public static partial void ProducingJobInstance(this ILogger logger, JobKey jobKey, string? jobFullName);

    [LoggerMessage(EventId = 4011, Level = LogLevel.Debug, Message = "TaskSchedulingThreadPool configured with max concurrency of {MaxConcurrency} and TaskScheduler {SchedulerName}.")]
    public static partial void TaskSchedulingThreadPoolConfigured(this ILogger logger, int maxConcurrency, string schedulerName);

    [LoggerMessage(EventId = 4012, Level = LogLevel.Error, Message = "A task handed to the thread pool faulted.")]
    public static partial void ThreadPoolTaskFaulted(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4013, Level = LogLevel.Debug, Message = "Shutting down threadpool...")]
    public static partial void ThreadPoolShuttingDown(this ILogger logger);

    [LoggerMessage(EventId = 4014, Level = LogLevel.Debug, Message = "No executing jobs remaining, all threads stopped.")]
    public static partial void ThreadPoolDrained(this ILogger logger);

    [LoggerMessage(EventId = 4015, Level = LogLevel.Debug, Message = "Draining threadpool...")]
    public static partial void ThreadPoolDraining(this ILogger logger);

    [LoggerMessage(EventId = 4016, Level = LogLevel.Debug, Message = "Gave up waiting for the thread pool to drain; work is still running.")]
    public static partial void ThreadPoolDrainGivenUp(this ILogger logger);

    [LoggerMessage(EventId = 4017, Level = LogLevel.Debug, Message = "Thread pool closed to new work with {RunningTaskCount} running tasks remaining.")]
    public static partial void ThreadPoolClosedToNewWork(this ILogger logger, int runningTaskCount);

    [LoggerMessage(EventId = 4018, Level = LogLevel.Debug, Message = "Shutdown of threadpool complete.")]
    public static partial void ThreadPoolShutdownComplete(this ILogger logger);

    [LoggerMessage(EventId = 4019, Level = LogLevel.Debug, Message = "Shutdown complete")]
    public static partial void ZeroSizeThreadPoolShutdownComplete(this ILogger logger);

    [LoggerMessage(EventId = 4020, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' with instanceId '{SchedulerInstanceId}' was added at runtime")]
    public static partial void RuntimeSchedulerAdded(this ILogger logger, string schedulerName, string schedulerInstanceId);

    [LoggerMessage(EventId = 4021, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' was removed at runtime")]
    public static partial void RuntimeSchedulerRemoved(this ILogger logger, string schedulerName);

    [LoggerMessage(EventId = 4022, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' was added at runtime and is being shut down with the host")]
    public static partial void RuntimeSchedulerShutDownByHost(this ILogger logger, string schedulerName);

    [LoggerMessage(EventId = 4023, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' with instanceId '{SchedulerInstanceId}' is being restarted; waiting for {JobsExecuting} executing job(s)")]
    public static partial void SchedulerRestarting(this ILogger logger, string schedulerName, string schedulerInstanceId, int jobsExecuting);

    [LoggerMessage(EventId = 4024, Level = LogLevel.Information, Message = "Scheduler '{SchedulerName}' was restarted; instanceId '{PreviousSchedulerInstanceId}' replaced by '{SchedulerInstanceId}'")]
    public static partial void SchedulerRestarted(this ILogger logger, string schedulerName, string previousSchedulerInstanceId, string schedulerInstanceId);

    [LoggerMessage(EventId = 4025, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' was shut down for a restart but {JobsStillExecuting} job(s) outlived the {DrainTimeout} drain, so no new scheduler was built; restart again once the work has finished")]
    public static partial void SchedulerRestartAbandoned(this ILogger logger, string schedulerName, int jobsStillExecuting, TimeSpan drainTimeout);

    [LoggerMessage(EventId = 4026, Level = LogLevel.Information, Message = "A window onto scheduler '{SchedulerName}' was opened over the store attached as '{Target}'")]
    public static partial void AttachedStoreWindowOpened(this ILogger logger, string target, string schedulerName);

    [LoggerMessage(EventId = 4027, Level = LogLevel.Warning, Message = "The store attached as '{Target}' holds a scheduler named '{SchedulerName}', but no window could be opened onto it: {Problem}")]
    public static partial void AttachedStoreWindowRefused(this ILogger logger, string target, string schedulerName, string problem);

    [LoggerMessage(EventId = 4028, Level = LogLevel.Warning, Message = "The store attached as '{Target}' could not be read, so the schedulers in it are not shown; the next round will try again")]
    public static partial void AttachedStoreDiscoveryFailed(this ILogger logger, string target, Exception exception);

    [LoggerMessage(EventId = 4029, Level = LogLevel.Warning, Message = "The store attached as '{Target}' holds a scheduler named '{SchedulerName}', but its window could not be built this round; the next round will try again")]
    public static partial void AttachedStoreWindowFailed(this ILogger logger, string target, string schedulerName, Exception exception);

    /// <remarks>
    /// Logged only over a store that persists, once per registration, after its content was stored.
    /// <c>Registration</c> is the call, naming the job type, or the job's key when the call names no type.
    /// </remarks>
    [LoggerMessage(EventId = 4030, Level = LogLevel.Warning, Message = "{Registration} gave its {Kind} no identity, so it was stored under the generated key '{Key}'. A persistent store keeps it, so each start adds another copy, and every copy of a trigger fires. Give it a stable key with WithIdentity(...)")]
    public static partial void GeneratedIdentityInPersistentStore(this ILogger logger, string registration, string kind, string key);

    /// <remarks>
    /// Logged once, after the declared jobs and triggers are applied, by a clustered node whose instance id
    /// the default generator produced. <c>TriggerKeys</c> names at most five triggers, then how many more.
    /// </remarks>
    [LoggerMessage(EventId = 4031, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' runs under the generated instance id '{SchedulerInstanceId}', which changes at every start, yet {PinnedTriggerCount} declared trigger(s) are pinned to a named node: {TriggerKeys}. A pin matches only a node whose instance id is the name it carries, which a generated id never is. Set InstanceId (quartz.scheduler.instanceId) on each node a pin names, or pin with PreferredNode.Auto")]
    public static partial void PinnedTriggersUnderGeneratedInstanceId(this ILogger logger, string schedulerName, string schedulerInstanceId, int pinnedTriggerCount, string triggerKeys);

    /// <remarks>
    /// Logged once per switched-off trigger as the registrations are applied. <c>Source</c> is the
    /// configuration key, or the path of the JSON schedule string, that holds <c>-</c>.
    /// </remarks>
    [LoggerMessage(EventId = 4032, Level = LogLevel.Information, Message = "Trigger '{TriggerKey}' is switched off: '{Source}' is '-', so it is not scheduled. A copy already stored was unscheduled: {Unscheduled}")]
    public static partial void TriggerSwitchedOffByConfiguration(this ILogger logger, TriggerKey triggerKey, string source, bool unscheduled);

    /// <remarks>
    /// Logged rather than thrown: a container stops disposing at the first service whose disposal throws,
    /// and the application's own services would be left undisposed. Both disposals a container makes of
    /// a scheduler log it: the scheduler's own <c>ShutdownOnContainerDisposal</c>, and the
    /// <see cref="IScheduler" /> it injects. See <c>ShutdownOnContainerDisposal.DisposeScheduler</c>.
    /// </remarks>
    [LoggerMessage(EventId = 4033, Level = LogLevel.Error, Message = "Scheduler '{SchedulerName}' failed to shut down while it was being disposed; the failure is logged rather than thrown, so a container disposing it goes on to its other services")]
    public static partial void SchedulerDisposalFailed(this ILogger logger, string schedulerName, Exception exception);

    /// <remarks>
    /// Logged once per job deleted, at the first start of a scheduler whose
    /// <see cref="SchedulingOptions.PruneUndeclaredInGroups" /> lists the job's group. Its triggers went with it.
    /// </remarks>
    [LoggerMessage(EventId = 4034, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' deleted job '{JobKey}' and its triggers: no declaration names it, and PruneUndeclaredInGroups lists its group '{OwnedGroup}'")]
    public static partial void UndeclaredJobDeleted(this ILogger logger, string schedulerName, JobKey jobKey, string ownedGroup);

    /// <remarks>
    /// Logged once per trigger unscheduled, at the first start of a scheduler whose
    /// <see cref="SchedulingOptions.PruneUndeclaredInGroups" /> lists the trigger's group or its declared
    /// job's group, which <c>OwnedGroup</c> names.
    /// </remarks>
    [LoggerMessage(EventId = 4035, Level = LogLevel.Warning, Message = "Scheduler '{SchedulerName}' unscheduled trigger '{TriggerKey}' of job '{JobKey}': no declaration names it, and PruneUndeclaredInGroups lists the group '{OwnedGroup}'")]
    public static partial void UndeclaredTriggerUnscheduled(this ILogger logger, string schedulerName, TriggerKey triggerKey, JobKey jobKey, string ownedGroup);

    /// <remarks>
    /// Logged rather than thrown: a cleanup that fails leaves what a start without it leaves, and refusing to
    /// start would turn a stale trigger into an outage. What was deleted before the failure, each logged as
    /// <c>4034</c> or <c>4035</c>, stays deleted.
    /// </remarks>
    [LoggerMessage(EventId = 4036, Level = LogLevel.Error, Message = "Scheduler '{SchedulerName}' did not finish pruning the jobs and triggers no declaration names in the groups {OwnedGroups}; nothing else is deleted at this start, and the start goes on")]
    public static partial void UndeclaredContentPruneFailed(this ILogger logger, string schedulerName, string ownedGroups, Exception exception);

    /// <summary>
    /// The health check met jobs that declare a success window with <c>RequireSuccessWithin</c> and cannot judge
    /// them, because the scheduler's history keeps no per-job status. Logged once per scheduler and process; the
    /// windows are left out of the check rather than failing it (#4502).
    /// </summary>
    [LoggerMessage(EventId = 4037, Level = LogLevel.Warning, Message = "The health check of scheduler '{SchedulerName}' leaves out the success windows its jobs declare with RequireSuccessWithin, because it cannot judge them: {Reason}")]
    public static partial void DeclaredSuccessWindowsUnread(this ILogger logger, string schedulerName, string reason);

    /// <summary>
    /// A start the hosted service made after the host had started threw: one with
    /// <c>AwaitApplicationStarted</c>, the default, or with a <c>StartDelay</c>. Logged once per scheduler
    /// that failed; nothing starts it again. A start cancelled because the host is stopping is not logged.
    /// </summary>
    /// <remarks>
    /// Before 4.10.1 the failure faulted a task nobody observed, and the application ran on with the
    /// scheduler in <c>Created</c> and nothing said. <c>4039</c> follows when the scheduler's
    /// <c>StartFailureBehavior</c> is <c>StopHost</c>.
    /// </remarks>
    [LoggerMessage(EventId = 4038, Level = LogLevel.Error, Message = "Scheduler '{SchedulerName}' failed to start after the host had started, and nothing will start it again")]
    public static partial void DeferredSchedulerStartFailed(this ILogger logger, string schedulerName, Exception exception);

    /// <summary>
    /// The hosted service is stopping the host because a scheduler whose <c>StartFailureBehavior</c> is
    /// <c>StopHost</c> failed its start, which <c>4038</c> has just logged. Critical, as the host's own
    /// event for a background service that stops it is.
    /// </summary>
    [LoggerMessage(EventId = 4039, Level = LogLevel.Critical, Message = "Stopping the application: scheduler '{SchedulerName}' failed to start, and its StartFailureBehavior is StopHost")]
    public static partial void StoppingHostAfterSchedulerStartFailure(this ILogger logger, string schedulerName);
}
