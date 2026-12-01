using System.Diagnostics;
using System.Diagnostics.Metrics;

using Quartz.Impl;

namespace Quartz.Diagnostics;

/// <summary>
/// The instruments a scheduler reports job execution on.
/// </summary>
/// <remarks>
/// <para>
/// An instance rather than a static, built from the container's <see cref="IMeterFactory"/> where there is
/// one. A factory-created meter belongs to the container that created it, which is what lets two hosts in
/// one process — a test suite, most often — collect each other's measurements apart, and what
/// <c>MetricCollector</c> keys on when a test asserts on them.
/// </para>
/// <para>
/// The factory is optional. It arrives with <c>AddMetrics()</c>, which every application built on the
/// generic host calls for itself, and Quartz does not register one of its own: an <see cref="IMeterFactory"/>
/// registered here would be the one the whole application got, and would take the place of the real one
/// wherever <c>AddMetrics()</c> happened to be called after <c>AddQuartz</c>. Without a factory the meter
/// is created directly, which is what the static version always did.
/// </para>
/// </remarks>
internal sealed class Meters : IDisposable
{
    /// <summary>
    /// The instruments used by a scheduler built without a container — a hand-constructed
    /// <see cref="Core.QuartzSchedulerResources"/>, in tests and benchmarks. One per process, as the
    /// static version was.
    /// </summary>
    private static readonly Lazy<Meters> shared = new(static () => new Meters(meterFactory: null));

    private readonly Meter meter;

    /// <summary>
    /// Whether <see cref="meter" /> is this instance's to close, which it is exactly when no
    /// <see cref="IMeterFactory" /> made it.
    /// </summary>
    private readonly bool ownsMeter;

    private readonly UpDownCounter<long> jobExecuteInProgress;
    private readonly Histogram<double> jobExecuteDuration;
    private readonly Histogram<double> jobExecuteStartDelay;
    private readonly Counter<long> triggerMisfires;
    private readonly Counter<long> triggerRetries;
    private readonly Counter<long> triggerRetriesExhausted;
    private readonly Histogram<double> triggerAcquisitionDuration;
    private readonly Counter<long> triggersAcquired;
    private readonly Histogram<double> clusterCheckinDuration;
    private readonly Counter<long> clusterRecoveredTriggers;
    private readonly Histogram<double> jobStoreOperationDuration;
    private readonly Histogram<double> jobStoreLockWaitDuration;
    private readonly ObservableGauge<long> triggersDue;
    private readonly ObservableGauge<double> triggersDueAge;

    private readonly Lock dueTriggerSourcesLock = new();
    private DueTriggerBacklog[] dueTriggerSources = [];

    public Meters(IMeterFactory? meterFactory)
    {
        MeterOptions options = new(QuartzInstrumentation.MeterName) { Version = QuartzInstrumentation.Version };

        Meter? fromFactory = meterFactory?.Create(options);
        ownsMeter = fromFactory is null;
        meter = fromFactory ?? new Meter(options);

        // An up-down counter, not a counter: the number of jobs running goes down as often as it goes up,
        // and a counter is monotonic by definition, so an aggregating exporter is entitled to drop or
        // mis-render the decrement and show a running count that only ever climbs. The unit is UCUM's
        // annotation form for a dimensionless count of a thing, which is how OpenTelemetry spells one.
        jobExecuteInProgress = meter.CreateUpDownCounter<long>(QuartzInstrumentation.Instruments.JobExecutionActive, "{job}", "Number of jobs currently running");

        // Seconds, per OpenTelemetry's duration convention. A histogram's default bucket boundaries assume
        // a duration is in seconds, so recording milliseconds piled every execution longer than ten
        // seconds into the last bucket, next to every other duration series in the application.
        jobExecuteDuration = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.JobExecutionDuration, "s", "Elapsed time spent executing a job");

        // How late the job started against the time its attempt was due (#4242): the idle wait, an
        // acquisition round, a full thread pool or execution group, a lock wait and the job's construction,
        // all before the duration above begins. A misfire catch-up is due when its misfire policy said, so
        // what it missed is the misfire counter's to report, not this.
        jobExecuteStartDelay = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.JobExecutionStartDelay, "s", "Time from when a firing was due to when its job started");

        // A misfire is a fire that was owed and did not happen on time, which is the number an operator
        // wants an alert on. Counted once per trigger the scheduler is told misfired, wherever the store
        // noticed it: the notification is what every store has in common.
        triggerMisfires = meter.CreateCounter<long>(QuartzInstrumentation.Instruments.TriggerMisfire, "{trigger}", "Number of trigger misfires the scheduler was notified of");

        // A retry is a fire that happened, failed, and is being attempted again — the other half of the
        // picture a misfire count gives, and the number that says whether a job is limping along on its
        // retries rather than working. Counted once per retry the scheduler schedules, not per attempt
        // configured, so a policy that never has to be used contributes nothing.
        triggerRetries = meter.CreateCounter<long>(QuartzInstrumentation.Instruments.TriggerRetry, "{trigger}", "Number of trigger retries the scheduler scheduled after a job failed");

        // And the end of that story: the occurrence failed for the last time and the trigger went back
        // to its ordinary schedule. A counter of its own rather than an outcome tag on the duration
        // histogram, which would change the cardinality of a series every existing dashboard already
        // charts. Retries scheduled against retries exhausted is the ratio that says whether retrying
        // is buying anything.
        triggerRetriesExhausted = meter.CreateCounter<long>(QuartzInstrumentation.Instruments.TriggerRetriesExhausted, "{trigger}", "Number of failed occurrences whose retry policy ran out of attempts");

        // How long the scheduling loop waits on its store for the next batch, the fire of the part of it
        // already due included (#3864). This is the round trip the loop cannot overlap with anything, so it
        // is what a slow or contended store shows up as.
        triggerAcquisitionDuration = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.TriggerAcquisitionDuration, "s", "Elapsed time spent acquiring the next batch of triggers");

        // And how many the round actually returned, which is what tells an idle scheduler apart from a
        // saturated one at the same acquisition rate.
        triggersAcquired = meter.CreateCounter<long>(QuartzInstrumentation.Instruments.TriggerAcquired, "{trigger}", "Number of triggers acquired for firing");

        // A check-in that slows down is how a cluster starts failing: the other nodes decide this one
        // died once it stops arriving, and recover work it is still doing.
        clusterCheckinDuration = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.ClusterCheckinDuration, "s", "Elapsed time spent on a cluster check-in");

        // What recovering a failed node cost, counted against the node that failed rather than the one
        // doing the recovering.
        clusterRecoveredTriggers = meter.CreateCounter<long>(QuartzInstrumentation.Instruments.ClusterRecoveryTrigger, "{trigger}", "Number of fired triggers recovered from a failed cluster node");

        // Every round trip a scheduler makes to its store, named by the operation. The histogram's own
        // count is how many of each there were, and its error.type subset how many failed, so this one
        // instrument answers rate, latency and failure for the whole store surface.
        jobStoreOperationDuration = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.JobStoreOperationDuration, "s", "Elapsed time spent on a job store operation");

        // How long the cluster's own mutex took to hand over. Every clustered node's scheduling passes
        // through it, so this is where a peer that stopped holding the row - or a database session whose
        // client is gone - shows up as a number rather than as a scheduler that has gone quiet.
        jobStoreLockWaitDuration = meter.CreateHistogram<double>(QuartzInstrumentation.Instruments.JobStoreLockWaitDuration, "s", "Elapsed time spent waiting for a job store lock");

        // Work that is due and not yet picked up, which nothing above shows until a job finally starts
        // (#4401). Gauges rather than up-down counters: every node of a cluster counts the whole
        // scheduler's backlog and reports the same value under its own id, so the series aggregate with
        // max, and a sum would multiply the backlog by the number of nodes.
        triggersDue = meter.CreateObservableGauge<long>(QuartzInstrumentation.Instruments.TriggerDue, ObserveTriggersDue, "{trigger}", "Number of waiting triggers whose fire time has passed");
        triggersDueAge = meter.CreateObservableGauge<double>(QuartzInstrumentation.Instruments.TriggerDueAge, ObserveTriggersDueAge, "s", "Time since the earliest fire time among the waiting triggers that are due");
    }

    public static Meters Shared => shared.Value;

    /// <summary>
    /// The meter the instruments were created on, for a test that needs to tell one instance's
    /// instruments from another's.
    /// </summary>
    internal Meter Meter => meter;

    /// <summary>
    /// Closes the meter, but only one this instance made for itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Registered as a container singleton, so the container disposes it with everything else it
    /// built. A meter an <see cref="IMeterFactory" /> created belongs to that factory and is closed
    /// when the factory is: closing it here would take a meter out from under whatever else in the
    /// application shares the factory's cache entry for the same name.
    /// </para>
    /// <para>
    /// <see cref="Shared" /> is a process-lifetime instance that nothing disposes, and that is the
    /// point of it: a scheduler built without a container has no owner to hand the meter back to.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        if (ownsMeter)
        {
            meter.Dispose();
        }
    }

    /// <summary>
    /// Whether anything is collecting the acquisition instruments, so the scheduling loop can skip
    /// timing the round when nothing would read the answer.
    /// </summary>
    internal bool TriggerAcquisitionEnabled => triggerAcquisitionDuration.Enabled || triggersAcquired.Enabled;

    /// <summary>
    /// Whether anything is collecting the check-in histogram, asked before the check-in is timed.
    /// </summary>
    internal bool ClusterCheckinEnabled => clusterCheckinDuration.Enabled;

    /// <summary>
    /// Whether anything is collecting the recovery counter.
    /// </summary>
    internal bool ClusterRecoveryEnabled => clusterRecoveredTriggers.Enabled;

    /// <summary>
    /// Whether anything is collecting the store-operation histogram. Asked once per store call, before
    /// a timestamp is read, so that a scheduler nobody is watching pays a boolean per operation.
    /// </summary>
    internal bool JobStoreOperationEnabled => jobStoreOperationDuration.Enabled;

    /// <summary>
    /// One round trip to the job store, named by <c>operationName</c> — which is one of the
    /// <see cref="OperationName.JobStore"/> names, and so the same string the operation's span is
    /// called, so one value finds a slow operation in a trace and in a metric alike.
    /// </summary>
    internal void RecordJobStoreOperation(
        string schedulerName,
        string schedulerId,
        string operationName,
        TimeSpan duration,
        Exception? exception)
    {
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.JobStoreOperation, operationName },
        };

        if (exception is not null)
        {
            tags.Add(ErrorType.TagName, ErrorType.Of(exception));
        }

        jobStoreOperationDuration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>
    /// Whether anything is collecting the lock-wait histogram. Asked before an acquisition is timed, so
    /// a store nobody is watching pays a boolean per lock rather than two timestamps.
    /// </summary>
    internal bool JobStoreLockWaitEnabled => jobStoreLockWaitDuration.Enabled;

    /// <summary>
    /// One attempt to take a job store lock, named by the <c>LOCK_NAME</c> the store contends for, and
    /// what it failed with when it did.
    /// </summary>
    internal void RecordJobStoreLockWait(
        string schedulerName,
        string schedulerId,
        string lockName,
        TimeSpan duration,
        Exception? exception)
    {
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.JobStoreLock, lockName },
        };

        if (exception is not null)
        {
            tags.Add(ErrorType.TagName, ErrorType.Of(exception));
        }

        jobStoreLockWaitDuration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>
    /// One trigger the scheduler was told had misfired.
    /// </summary>
    internal void TriggerMisfired(string schedulerName, string schedulerId, ITrigger trigger)
    {
        if (!triggerMisfires.Enabled)
        {
            return;
        }

        // The trigger's group but not its name: a misfire storm is a property of a group or of an
        // execution group, and one series per trigger is a cardinality an alert cannot be built on.
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.TriggerGroup, trigger.Key.Group },
        };

        if (trigger.ExecutionGroup is { } executionGroup)
        {
            tags.Add(ActivityTags.ExecutionGroup, executionGroup);
        }

        triggerMisfires.Add(1, tags);
    }

    /// <summary>
    /// Whether anything is collecting the due-trigger gauges. The store asks before it counts its
    /// backlog, so an application that drops both instruments never pays for the query.
    /// </summary>
    internal bool TriggersDueEnabled => triggersDue.Enabled || triggersDueAge.Enabled;

    /// <summary>
    /// Adds a store's backlog to what the due-trigger gauges report. One <see cref="Meters" /> serves
    /// every scheduler in the container, so the gauges report one set of series per registered store.
    /// </summary>
    internal void RegisterDueTriggers(DueTriggerBacklog backlog)
    {
        lock (dueTriggerSourcesLock)
        {
            dueTriggerSources = [.. dueTriggerSources, backlog];
        }
    }

    internal void UnregisterDueTriggers(DueTriggerBacklog backlog)
    {
        lock (dueTriggerSourcesLock)
        {
            dueTriggerSources = [.. dueTriggerSources.Where(x => !ReferenceEquals(x, backlog))];
        }
    }

    private IEnumerable<Measurement<long>> ObserveTriggersDue()
    {
        foreach (DueTriggerBacklog backlog in Volatile.Read(ref dueTriggerSources))
        {
            if (backlog.TryRead(out List<DueTriggerCount>? counts))
            {
                foreach (DueTriggerCount count in counts)
                {
                    yield return new Measurement<long>(count.Count, DueTriggerTags(backlog, count));
                }
            }
        }
    }

    private IEnumerable<Measurement<double>> ObserveTriggersDueAge()
    {
        foreach (DueTriggerBacklog backlog in Volatile.Read(ref dueTriggerSources))
        {
            if (backlog.TryRead(out List<DueTriggerCount>? counts))
            {
                foreach (DueTriggerCount count in counts)
                {
                    yield return new Measurement<double>(count.AgeSeconds, DueTriggerTags(backlog, count));
                }
            }
        }
    }

    private static TagList DueTriggerTags(DueTriggerBacklog backlog, DueTriggerCount count)
    {
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, backlog.SchedulerName },
            { ActivityTags.SchedulerId, backlog.SchedulerId },
        };

        if (count.ExecutionGroup is { } executionGroup)
        {
            tags.Add(ActivityTags.ExecutionGroup, executionGroup);
        }

        return tags;
    }

    /// <summary>
    /// One retry the scheduler has just scheduled for a trigger whose job failed.
    /// </summary>
    internal void TriggerRetryScheduled(string schedulerName, string schedulerId, ITrigger trigger)
    {
        if (!triggerRetries.Enabled)
        {
            return;
        }

        // The same tags a misfire carries, and for the same reason: one series per trigger is a
        // cardinality nobody can alert on, and retries cluster by group and by execution group.
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.TriggerGroup, trigger.Key.Group },
        };

        if (trigger.ExecutionGroup is { } executionGroup)
        {
            tags.Add(ActivityTags.ExecutionGroup, executionGroup);
        }

        triggerRetries.Add(1, tags);
    }

    /// <summary>
    /// One failed occurrence the scheduler has stopped retrying, its attempts spent.
    /// </summary>
    internal void TriggerRetriesExhausted(string schedulerName, string schedulerId, ITrigger trigger)
    {
        if (!triggerRetriesExhausted.Enabled)
        {
            return;
        }

        // The same tags the retry counter carries, so the two divide: a rate of exhaustion against a
        // rate of retrying is what says whether the policy is buying anything for this group.
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.TriggerGroup, trigger.Key.Group },
        };

        if (trigger.ExecutionGroup is { } executionGroup)
        {
            tags.Add(ActivityTags.ExecutionGroup, executionGroup);
        }

        triggerRetriesExhausted.Add(1, tags);
    }

    /// <summary>
    /// One round of the scheduling loop's acquisition, however many triggers it came back with.
    /// </summary>
    /// <param name="schedulerName">The scheduler's name.</param>
    /// <param name="schedulerId">The node's instance id.</param>
    /// <param name="count">How many triggers the round came back with, fired or pending.</param>
    /// <param name="duration">How long the store took to answer.</param>
    /// <param name="lockName">
    /// The job store lock the round ran under — <c>TRIGGER_ACCESS</c> or <c>none</c> — or
    /// <see langword="null" /> for a store that says nothing (#4067). The in-memory store says nothing,
    /// so its series keep the shape they had.
    /// </param>
    /// <param name="lockReason">Why the round took the lock, or <see langword="null" />.</param>
    internal void TriggersAcquired(string schedulerName, string schedulerId, int count, TimeSpan duration, string? lockName = null, string? lockReason = null)
    {
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
        };

        if (lockName is not null)
        {
            tags.Add(ActivityTags.JobStoreLock, lockName);
        }

        if (lockReason is not null)
        {
            tags.Add(ActivityTags.JobStoreLockReason, lockReason);
        }

        // Recorded even when the round came back empty: an acquisition that returns nothing still made
        // the round trip, and leaving those out would report only the busy scheduler's latency.
        triggerAcquisitionDuration.Record(duration.TotalSeconds, tags);

        if (count > 0)
        {
            triggersAcquired.Add(count, tags);
        }
    }

    /// <summary>
    /// One cluster check-in, and what it failed with when it did.
    /// </summary>
    internal void ClusterCheckinCompleted(string schedulerName, string schedulerId, TimeSpan duration, Exception? exception)
    {
        TagList tags = new()
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
        };

        if (exception is not null)
        {
            tags.Add(ErrorType.TagName, ErrorType.Of(exception));
        }

        clusterCheckinDuration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>
    /// The fired-trigger rows recovered from one failed node.
    /// </summary>
    /// <remarks>
    /// A counter's increment of <paramref name="count" /> is the same series as <paramref name="count" />
    /// increments of one, so a whole node's recovery is one instrument write rather than one per row.
    /// </remarks>
    internal void ClusterTriggersRecovered(string schedulerName, string schedulerId, string recoveredInstanceId, long count)
    {
        if (count <= 0 || !clusterRecoveredTriggers.Enabled)
        {
            return;
        }

        clusterRecoveredTriggers.Add(count, new TagList
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            // Which node's work this was. quartz.scheduler.id above is the node that did the recovering,
            // and a recovery is one node saying something about another.
            { ActivityTags.RecoveredInstanceId, recoveredInstanceId },
        });
    }

    /// <summary>
    /// A node that found its own scheduler state row gone: a peer judged it failed and took its work
    /// over. The one case where the two node ids of a recovery are the same node.
    /// </summary>
    /// <remarks>
    /// Recorded on the recovery counter, because it is the same event seen from the other side, and a
    /// dashboard filtering on the recovered node wants it there. It counts one rather than a number of
    /// triggers: the rows are gone by the time this node reads the table, so how much the peer recovered
    /// is not knowable here — the peer's own measurement carries that, under the same tag. A series where
    /// <see cref="ActivityTags.RecoveredInstanceId" /> equals <see cref="ActivityTags.SchedulerId" /> is
    /// therefore a count of events, not of triggers, and is what an alert on "this node is being failed
    /// out" watches.
    /// </remarks>
    internal void ClusterSelfRecoveryObserved(string schedulerName, string schedulerId)
    {
        if (!clusterRecoveredTriggers.Enabled)
        {
            return;
        }

        clusterRecoveredTriggers.Add(1, new TagList
        {
            { ActivityTags.SchedulerName, schedulerName },
            { ActivityTags.SchedulerId, schedulerId },
            { ActivityTags.RecoveredInstanceId, schedulerId },
        });
    }

    /// <summary>
    /// Records the start of a job's run: one more running, and how late the firing's first run started.
    /// </summary>
    /// <param name="context">The firing.</param>
    /// <param name="startDelay">
    /// How late the firing's job started, as <see cref="MeasureStartDelay" /> measured it, or
    /// <see langword="null" /> for a refire, which is not measured again.
    /// </param>
    public Instrumentation StartJobExecute(IJobExecutionContext context, TimeSpan? startDelay)
    {
        // A firing's first run only, which is the only run the run shell measures: a refire runs the same
        // firing again at once, and measured from the same due time it would report the run before it as
        // lateness.
        bool recordStartDelay = jobExecuteStartDelay.Enabled && startDelay.HasValue;

        // Nothing is subscribed to any of the three instruments, so the whole tag list is work for a
        // measurement no one will read. Each is asked: an application is free to configure a view that keeps one.
        if (!jobExecuteDuration.Enabled && !jobExecuteInProgress.Enabled && !recordStartDelay)
        {
            return default;
        }

        TagList tagList = new()
        {
            // Which scheduler ran the job. A process can hold several, and without this their measurements
            // are one series that no dashboard can separate again.
            { ActivityTags.SchedulerName, context.Scheduler.SchedulerName },
            // And which node of it. A cluster is several schedulers sharing one name, so the name alone
            // answers "which application" and never "which node" — the question every cluster incident
            // starts with.
            { ActivityTags.SchedulerId, context.Scheduler.SchedulerInstanceId },
            { ActivityTags.TriggerGroup, context.Trigger.Key.Group },
            { ActivityTags.TriggerName, context.Trigger.Key.Name },
            { ActivityTags.JobGroup, context.JobDetail.Key.Group },
            { ActivityTags.JobName, context.JobDetail.Key.Name },
        };

        // Absent rather than empty when the trigger names no group: an execution group is the bucket a
        // thread limit is applied per, and most triggers are in none, so an empty value on all of them
        // would be a dimension whose commonest member means "not applicable".
        if (context.Trigger.ExecutionGroup is { } executionGroup)
        {
            tagList.Add(ActivityTags.ExecutionGroup, executionGroup);
        }

        if (recordStartDelay)
        {
            RecordStartDelay(tagList, context, startDelay!.Value);
        }

        jobExecuteInProgress.Add(1, tagList);

        return new Instrumentation(this, tagList);
    }

    /// <summary>
    /// How late a firing's job started: from when its attempt was due until now, never below zero.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The attempt's due time rather than the occurrence's, so a retry reports how late the retry started and
    /// not its backoff, and a backfill how late it started against the time the backfill scheduled it for,
    /// not how long ago its slot was. A manual run is due when it was asked for.
    /// </para>
    /// <para>
    /// Zero for a firing that started before it was due, which is what
    /// <c>BatchTriggerAcquisitionFireAheadTimeWindow</c> lets the loop do: it was not late, and a negative
    /// sample would pull every percentile of the histogram down.
    /// </para>
    /// <para>
    /// The history records the same number: the run shell reads the clock here once, and hands that one
    /// reading to <see cref="StartJobExecute" /> and to the firing's context, so the row and the histogram
    /// agree exactly.
    /// </para>
    /// </remarks>
    /// <param name="dueTimeUtc">When this attempt was due, or <see langword="null" /> when the store did not say.</param>
    /// <param name="context">The firing.</param>
    /// <param name="timeProvider">The clock the firing is timed by.</param>
    internal static TimeSpan MeasureStartDelay(DateTimeOffset? dueTimeUtc, IJobExecutionContext context, TimeProvider timeProvider)
    {
        DateTimeOffset due = dueTimeUtc ?? context.ScheduledFireTimeUtc ?? context.FireTimeUtc;
        TimeSpan delay = timeProvider.GetUtcNow() - due;
        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }

    /// <param name="tags">The identity tags, by value: the origin added here stays off the running count's.</param>
    /// <param name="context">The firing.</param>
    /// <param name="delay">How late the firing's job started.</param>
    private void RecordStartDelay(TagList tags, IJobExecutionContext context, TimeSpan delay)
    {
        tags.Add(ActivityTags.FiringOrigin, FiringOriginTag(context.GetOccurrence().Origin));
        jobExecuteStartDelay.Record(delay.TotalSeconds, tags);
    }

    /// <summary>
    /// Records the end of an execution on the instruments that started it.
    /// </summary>
    /// <param name="tags">The tags the execution was started with.</param>
    /// <param name="duration">How long the execution took.</param>
    /// <param name="outcome">How the firing ended, as the run shell is about to settle it.</param>
    /// <param name="jobResult">What the job set as <see cref="IJobExecutionContext.Result" />.</param>
    /// <param name="exception">
    /// What the job threw, the run shell's account of a failure the job reported, or <see langword="null" />.
    /// </param>
    internal void EndJobExecute(TagList tags, TimeSpan duration, ExecutionOutcome outcome, object? jobResult, Exception? exception)
    {
        // The running count only nets back to zero if the decrement carries exactly the tags the
        // increment carried — an up-down counter is aggregated per attribute set — so it is measured
        // before the result and the failure tags are added.
        jobExecuteInProgress.Add(-1, tags);

        // The run's result as the execution history records it, by the same rule, so a dashboard reading
        // the histogram and one reading the history agree on what a run achieved.
        JobRunResult result = JobRunClassifier.ResultOf(outcome, jobResult as IJobRunReport, exception);
        tags.Add(ActivityTags.JobResult, JobResultTag(result));

        if (exception != null)
        {
            // The exception the job threw, not the JobExecutionException the run shell wrapped it in, or
            // JobReportedFailureException for a failure the job reported — which is also what the
            // execution's span reports, so the two signals name the same failure.
            tags.Add(ErrorType.TagName, ErrorType.Of(exception));
        }

        // The one measurement per execution: its count is the number of executions and its error.type
        // subset is the number of failures, so the two counters that used to report those numbers were
        // two extra instrument writes per fire for something the exporter already had.
        jobExecuteDuration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>
    /// The value of <see cref="ActivityTags.JobResult" />: the <see cref="JobRunResult" /> member's name in
    /// lower case.
    /// </summary>
    /// <remarks>
    /// Literals rather than <see cref="Enum.ToString()" />, so a measurement allocates no string, and a
    /// result outside the enum — <see cref="IJobRunReport.Result" /> is the job's to set — is
    /// <c>_OTHER</c>, OpenTelemetry's spelling for a value outside a closed set, rather than a number that
    /// would make the attribute's cardinality the job's choice.
    /// </remarks>
    internal static string JobResultTag(JobRunResult result) => result switch
    {
        JobRunResult.Succeeded => "succeeded",
        JobRunResult.Failed => "failed",
        JobRunResult.Cancelled => "cancelled",
        JobRunResult.Skipped => "skipped",
        _ => "_OTHER"
    };

    /// <summary>
    /// The value of <see cref="ActivityTags.FiringOrigin" />: the <see cref="FiringOrigin" /> member's name in
    /// lower case, or <c>_OTHER</c> for a value outside the enum, by <see cref="JobResultTag" />'s rule.
    /// </summary>
    internal static string FiringOriginTag(FiringOrigin origin) => origin switch
    {
        FiringOrigin.Schedule => "schedule",
        FiringOrigin.Manual => "manual",
        FiringOrigin.Backfill => "backfill",
        _ => "_OTHER"
    };
}

internal readonly struct Instrumentation
{
    private readonly Meters? meters;
    private readonly TagList tagList;

    public Instrumentation(Meters meters, TagList tagList)
    {
        this.meters = meters;
        this.tagList = tagList;
    }

    public void EndJobExecute(TimeSpan duration, ExecutionOutcome outcome, object? jobResult, Exception? exception)
    {
        // Nothing was recorded at the start — no listener was collecting — so there is nothing to close.
        meters?.EndJobExecute(tagList, duration, outcome, jobResult, exception);
    }
}
