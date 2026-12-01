using Quartz.Core;

namespace Quartz.Diagnostics;

/// <summary>
/// The attribute names Quartz puts on its spans and its measurements.
/// </summary>
/// <remarks>
/// <para>
/// Every one of them is spelled under <c>quartz.</c>, which is what OpenTelemetry asks of an attribute a
/// library defines for itself: <c>job.name</c> is a name any other instrumented library in the same
/// process could reasonably claim, and once two of them do, a dashboard has one attribute meaning two
/// things and no way to tell which. The one exception is <c>error.type</c>, which Quartz writes on a
/// failed operation: it is the semantic convention's shared attribute for that, and a Quartz-specific
/// spelling would only keep these series from lining up with the rest of an application's failures.
/// </para>
/// <para>
/// The values are a telemetry contract rather than a compile-time one, so code reading them by these
/// constants needs no change while a dashboard, alert or recording rule matching the 3.x spellings does.
/// </para>
/// </remarks>
public static class ActivityTags
{
    /// <summary>
    /// The scheduler's name.
    /// </summary>
    public const string SchedulerName = "quartz.scheduler.name";

    /// <summary>
    /// The scheduler's instance id, which is what tells two nodes of a cluster apart.
    /// </summary>
    public const string SchedulerId = "quartz.scheduler.id";

    /// <summary>
    /// The identity of one firing, which is what an interrupt names.
    /// </summary>
    public const string FireInstanceId = "quartz.fire.instance.id";

    /// <summary>
    /// The trigger's group.
    /// </summary>
    public const string TriggerGroup = "quartz.trigger.group";

    /// <summary>
    /// The trigger's name.
    /// </summary>
    public const string TriggerName = "quartz.trigger.name";

    /// <summary>
    /// The job's type, as the assembly-qualified name the store holds.
    /// </summary>
    public const string JobType = "quartz.job.type";

    /// <summary>
    /// The job's group.
    /// </summary>
    public const string JobGroup = "quartz.job.group";

    /// <summary>
    /// The job's name.
    /// </summary>
    public const string JobName = "quartz.job.name";

    /// <summary>
    /// The execution group a trigger belongs to, which is the bucket a thread limit is applied per.
    /// </summary>
    /// <remarks>
    /// A trigger that names no execution group carries no such attribute at all rather than an empty
    /// one: the two are the same series to a reader that treats a missing attribute as empty, and
    /// different series to one that does not, and "there is no group" is not a group name.
    /// </remarks>
    public const string ExecutionGroup = "quartz.execution.group";

    /// <summary>
    /// What a job run achieved: <c>succeeded</c>, <c>failed</c>, <c>cancelled</c> or <c>skipped</c>, the
    /// <see cref="JobRunResult" /> the execution history records, in lower case.
    /// </summary>
    /// <remarks>
    /// On <c>quartz.job.execution.duration</c>, so the histogram's count splits by result as the history
    /// does, and on the <c>Quartz.Job.Execute</c> span. Not on <c>quartz.job.execution.active</c>, whose
    /// increment is made before there is a result and whose decrement has to carry the increment's
    /// attributes, nor on any other span. A failed run ends its span in error and carries <c>error.type</c>:
    /// the name of what it threw, or <c>Quartz.JobReportedFailureException</c> for a run its own
    /// <see cref="JobRunReport" /> called failed. A cancelled run has none. A result outside the enum is
    /// <c>_OTHER</c>.
    /// </remarks>
    public const string JobResult = "quartz.job.result";

    /// <summary>
    /// Why a firing ran: <c>schedule</c>, <c>manual</c> or <c>backfill</c>, the
    /// <see cref="Quartz.FiringOrigin" /> that <see cref="JobExecutionContextOccurrenceExtensions.GetOccurrence" />
    /// answers, in lower case.
    /// </summary>
    /// <remarks>
    /// On <c>quartz.job.execution.start_delay</c>, where a manual run's delay is near zero by construction and a
    /// filter on this leaves it out, and on the <c>Quartz.Job.Execute</c> span. A value outside the enum is
    /// <c>_OTHER</c>.
    /// </remarks>
    public const string FiringOrigin = "quartz.firing.origin";

    /// <summary>
    /// <see cref="IJobExecutionContext.ScheduledFireTimeUtc" />, in UTC, in ISO 8601's round-trip form.
    /// </summary>
    /// <remarks>
    /// On the <c>Quartz.Job.Execute</c> span, and absent when the firing has no scheduled fire time. It is the
    /// occurrence's time, the same on each retry of it; a backfill's is the time the backfill scheduled it for,
    /// not its slot.
    /// </remarks>
    public const string ScheduledFireTime = "quartz.trigger.scheduled_fire_time";

    // Job store operation tags
    /// <summary>
    /// How many triggers a store operation was asked for, or handed back.
    /// </summary>
    public const string TriggerCount = "quartz.jobstore.trigger.count";

    /// <summary>
    /// How many triggers the scheduler asked its store for in one acquisition attempt.
    /// </summary>
    public const string BatchSize = "quartz.jobstore.batch.size";

    /// <summary>
    /// How many of the triggers an acquisition returned the store fired as it acquired them, because they
    /// were already due. Those have no <see cref="OperationName.JobStore.TriggersFired" /> span of their own.
    /// </summary>
    public const string TriggersFiredOnAcquire = "quartz.jobstore.trigger.fired_on_acquire";

    /// <summary>
    /// Which store operation a measurement is about — one of the <see cref="OperationName.JobStore"/>
    /// names, which is also what the operation's span is called.
    /// </summary>
    public const string JobStoreOperation = "quartz.jobstore.operation";

    /// <summary>
    /// Which job store lock a measurement is about, as the <c>LOCK_NAME</c> column spells it —
    /// <c>TRIGGER_ACCESS</c> or <c>STATE_ACCESS</c>.
    /// </summary>
    /// <remarks>
    /// The two locks are contended for by different work and stall for different reasons, so folding
    /// them into one series would hide a check-in that cannot get <c>STATE_ACCESS</c> behind the
    /// trigger traffic that dominates the other.
    /// </remarks>
    public const string JobStoreLock = "quartz.jobstore.lock";

    /// <summary>
    /// Why a firing round took <c>TRIGGER_ACCESS</c>, on an acquisition measurement whose
    /// <see cref="JobStoreLock" /> says it did: <c>serial_job</c>, <c>overlap_policy</c>,
    /// <c>cluster_limit</c>, <c>older_peer</c>, <c>definition_changed</c>, <c>hysteresis</c>, or the
    /// configuration — <c>option_off</c>, <c>acquire_within_lock</c>, <c>isolation_level</c>,
    /// <c>lock_all_operations</c>, <c>delegate</c>. Absent on a round that took no lock.
    /// </summary>
    /// <remarks>
    /// A round of work that allows concurrent execution takes no lock since 4.6 (#4067), so on a cluster
    /// the share of rounds tagged <c>TRIGGER_ACCESS</c>, and why, is what says whether a schedule is
    /// getting the saving.
    /// </remarks>
    public const string JobStoreLockReason = "quartz.jobstore.lock.reason";

    /// <summary>
    /// The instance id of the cluster node whose work is being recovered, which is a node other than the
    /// one reporting the measurement.
    /// </summary>
    /// <remarks>
    /// Deliberately not <see cref="SchedulerId"/>: every measurement carries that already, and it names
    /// the node that made the measurement. A recovery is one node saying something about another, so the
    /// two ids are two attributes.
    /// </remarks>
    public const string RecoveredInstanceId = "quartz.cluster.recovered.instance.id";
}

/// <summary>
/// OpenTelemetry's <c>error.type</c> attribute: what a failed job execution or store operation failed
/// with, named the same way on its span and on its duration histogram.
/// </summary>
internal static class ErrorType
{
    /// <summary>
    /// The attribute name. OpenTelemetry's semantic conventions have one attribute for what an
    /// operation failed with, and every instrumentation that reports a failure spells it this way, so a
    /// Quartz-specific name would only keep these series from lining up with the rest of a dashboard.
    /// </summary>
    internal const string TagName = "error.type";

    /// <summary>
    /// The value: the fully-qualified name of the type of exception that ended the execution. A type
    /// name is bounded by the exception types an application can throw, which is what keeps the
    /// attribute's cardinality low enough to aggregate on; nothing derived from a message belongs here.
    /// </summary>
    /// <remarks>
    /// Named through <see cref="JobFailure.Thrown" />: the run shell's two wrappers would otherwise answer
    /// "JobExecutionException" for very nearly every failure there is, and neither says anything an
    /// application can act on. A failure the job reported without throwing is named
    /// <see cref="JobReportedFailureException" />, the cause the run shell hands the listeners for it.
    /// </remarks>
    internal static string Of(Exception exception)
    {
        Type type = JobFailure.Thrown(exception).GetType();
        return type.FullName ?? type.Name;
    }
}