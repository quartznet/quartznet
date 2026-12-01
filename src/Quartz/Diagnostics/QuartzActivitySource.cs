using System.Diagnostics;
using System.Globalization;

using Quartz.Core;
using Quartz.Impl;

namespace Quartz.Diagnostics;

internal static class QuartzActivitySource
{
    internal static readonly ActivitySource Instance = new(QuartzInstrumentation.ActivitySourceName, QuartzInstrumentation.Version);

    /// <summary>
    /// What a store call, or a pass of the ADO.NET store's own misfire or check-in loop, is made current
    /// as when it runs outside any activity and such work is not traced: an activity no source's listener
    /// is asked about and nothing records.
    /// </summary>
    /// <remarks>
    /// Leaving nothing current instead would not leave the work untraced. The database driver underneath
    /// opens a span for each command, and with no parent each of those would become a root of its own: one
    /// trace per round of the scheduler's loop would become one trace per query (#4343), and every misfire
    /// scan and cluster check-in a trace of its own (#4375). Current and not sampled, it is the parent those
    /// spans take, and a parent-based sampler — OpenTelemetry's default — drops them with it. Created
    /// directly rather than through the source, so that no listener's sampler gets the chance to record it.
    /// Callers make it only when the Quartz source has a listener, so a scheduler nobody is watching still
    /// pays nothing, and only when nothing is current, so work done inside a caller's activity stays in that
    /// trace.
    /// </remarks>
    internal static Activity Unrecorded(string operationName)
    {
        Activity activity = new(operationName);
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.ActivityTraceFlags = ActivityTraceFlags.None;
        activity.IsAllDataRequested = false;
        return activity;
    }

    /// <summary>
    /// Opens the span a firing is traced on, timed by the clock the rest of the firing is timed by.
    /// </summary>
    /// <remarks>
    /// The <see cref="TimeProvider" /> rather than an instant, because the instant is only wanted once
    /// there is a span to stamp with it: a scheduler nobody is tracing used to read the clock twice per
    /// firing to hand both readings to a <see langword="default" /> struct (#3802).
    /// </remarks>
    public static StartedActivity StartJobExecute(JobExecutionContextImpl context, TimeProvider timeProvider)
    {
        return StartFiring(OperationName.Job.Execute, context, timeProvider, execution: true);
    }

    /// <summary>
    /// Opens the span a refused firing is traced on.
    /// </summary>
    /// <remarks>
    /// The same shape as an execution, for the same reasons: a veto is a firing that a trigger listener
    /// turned down, and it is worth walking back to the call that scheduled it exactly as an execution is.
    /// </remarks>
    public static StartedActivity StartJobVeto(JobExecutionContextImpl context)
    {
        return StartFiring(OperationName.Job.Veto, context, timeProvider: null, execution: false);
    }

    /// <summary>
    /// Starts a firing's span as a trace root, linked back to whatever scheduled it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A root, and deliberately so. The worker that runs a firing inherits the execution context of the
    /// scheduler's loop, which in turn inherited the context of whoever called <c>Start()</c> — so a
    /// firing left to take the ambient activity as its parent lands in the trace of the request that
    /// started the scheduler, weeks ago, and stays there for the life of the process. That is #3797; the
    /// report had 1,499 executions arrive as two traces. Nothing above a firing belongs in its trace,
    /// and the connection back to the call that scheduled it is a <see cref="ActivityLink" /> instead.
    /// </para>
    /// <para>
    /// Rooting it takes both halves below, because they answer different questions.
    /// <see cref="ActivitySource.CreateActivity(string, ActivityKind, ActivityContext, IEnumerable{KeyValuePair{string, object?}}?, IEnumerable{ActivityLink}?, ActivityIdFormat)" />
    /// is given an empty parent context so the sampler is asked about a root — the usual sampler is
    /// parent-based, and asking it about the ambient span would let a context we are about to discard
    /// decide whether this firing is recorded. <see cref="Activity.Start" /> then reads
    /// <see cref="Activity.Current" /> again and adopts it if there is one, whatever it was created with,
    /// so the ambient activity is cleared around the call and put back afterwards.
    /// </para>
    /// </remarks>
    private static StartedActivity StartFiring(string operationName, JobExecutionContextImpl context, TimeProvider? timeProvider, bool execution)
    {
        // Asked first so that nothing below — not the data-map lookup the link needs, not the array it
        // travels in — is paid for by a scheduler nobody is tracing.
        if (!Instance.HasListeners())
        {
            return default;
        }

        Activity? activity = Instance.CreateActivity(
            operationName,
            ActivityKind.Internal,
            parentContext: default,
            tags: null,
            links: LinkToScheduler(context));

        if (activity is null)
        {
            return default;
        }

        if (timeProvider is not null)
        {
            // Read here rather than at the call, so that a firing nobody is tracing does not read the
            // clock for a reading nothing keeps.
            activity.SetStartTime(timeProvider.GetUtcNow().UtcDateTime);
        }

        activity.EnrichFrom(context);

        if (execution)
        {
            activity.EnrichWithOccurrence(context);
        }

        Activity? ambient = Activity.Current;
        Activity.Current = null;
        activity.Start();

        return new StartedActivity(activity, ambient);
    }

    /// <summary>
    /// Links the firing back to the activity that scheduled it, when the trigger recorded one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <see cref="ActivityLink" /> and not a parent. The scheduling call and the firing are related but
    /// separated by however long the schedule said — minutes, days, a cron expression's next Sunday — and
    /// a span whose parent is that far away makes a trace no backend can render and no operator can
    /// read. A link is the shape OpenTelemetry gives exactly this: an asynchronous producer and the
    /// consumer that eventually picks the work up. The firing is its own trace root, and the link is how
    /// you walk back to the request that asked for it.
    /// </para>
    /// <para>
    /// Handed to <c>CreateActivity</c> rather than added afterwards, because a sampler is consulted while
    /// the activity is being created and a link added after that is one it never saw. Sampling a
    /// consumer span by the trace that produced it is a standard thing to want, and it needs the link to
    /// be there at the decision.
    /// </para>
    /// </remarks>
    private static ActivityLink[]? LinkToScheduler(JobExecutionContextImpl context)
    {
        if (!context.MergedJobDataMap.TryGetValue(SchedulerConstants.TraceParent, out object? stored)
            || stored is not string traceParent)
        {
            return null;
        }

        context.MergedJobDataMap.TryGetValue(SchedulerConstants.TraceState, out object? state);

        if (!ActivityContext.TryParse(traceParent, state as string, isRemote: true, out ActivityContext scheduledBy))
        {
            return null;
        }

        return [new ActivityLink(scheduledBy)];
    }

    internal static void EnrichFrom(this Activity activity, IJobExecutionContext context)
    {
        if (activity == null)
        {
            return;
        }

        if (activity.IsAllDataRequested)
        {
            activity.AddTag(ActivityTags.SchedulerName, context.Scheduler.SchedulerName);
            activity.AddTag(ActivityTags.SchedulerId, context.Scheduler.SchedulerInstanceId);
            activity.AddTag(ActivityTags.JobType, context.JobDetail.JobType.ToString());
            activity.AddTag(ActivityTags.FireInstanceId, context.FireInstanceId);
        }

        activity.AddTag(ActivityTags.TriggerGroup, context.Trigger.Key.Group);
        activity.AddTag(ActivityTags.TriggerName, context.Trigger.Key.Name);
        activity.AddTag(ActivityTags.JobGroup, context.JobDetail.Key.Group);
        activity.AddTag(ActivityTags.JobName, context.JobDetail.Key.Name);

        // Only when the trigger names one. An execution group is what a thread limit is applied per, so
        // it is the dimension "which bucket saturated" is asked in — but most triggers are in no group,
        // and an empty attribute on all of them would be a dimension whose commonest value means "not
        // applicable".
        if (context.Trigger.ExecutionGroup is { } executionGroup)
        {
            activity.AddTag(ActivityTags.ExecutionGroup, executionGroup);
        }
    }

    /// <summary>
    /// Adds what an execution's span says about the occurrence it serves: its scheduled fire time and why it
    /// ran (#4242).
    /// </summary>
    /// <remarks>
    /// Only on a span that is recorded, because the fire time is formatted into a string. The fire time is the
    /// occurrence's, as <see cref="IJobExecutionContext.ScheduledFireTimeUtc" /> is; the start-delay histogram
    /// measures from the attempt's own due time, which on a retry is later.
    /// </remarks>
    private static void EnrichWithOccurrence(this Activity activity, JobExecutionContextImpl context)
    {
        if (!activity.IsAllDataRequested)
        {
            return;
        }

        if (context.ScheduledFireTimeUtc is { } scheduledFireTime)
        {
            activity.AddTag(ActivityTags.ScheduledFireTime, scheduledFireTime.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }

        activity.AddTag(ActivityTags.FiringOrigin, Meters.FiringOriginTag(context.GetOccurrence().Origin));
    }
}

/// <summary>
/// A firing's span, and the activity that was ambient when it was opened — which the span, being a root,
/// cannot put back by itself.
/// </summary>
/// <remarks>
/// <see langword="default" /> when nothing is listening, so a firing nobody is tracing pays one null check
/// to start and one to stop.
/// </remarks>
internal readonly struct StartedActivity
{
    private readonly Activity? activity;
    private readonly Activity? ambient;

    public StartedActivity(Activity? activity, Activity? ambient)
    {
        this.activity = activity;
        this.ambient = ambient;
    }

    /// <summary>
    /// Closes an execution's span, timing it by the clock the rest of the firing is timed by, and tags it
    /// with what the run achieved.
    /// </summary>
    /// <remarks>
    /// The clock is read inside, and only when there is a span to stamp — see
    /// <see cref="QuartzActivitySource.StartJobExecute" />. So is the result: a firing nobody is tracing
    /// classifies nothing here.
    /// </remarks>
    /// <param name="timeProvider">The clock the firing is timed by.</param>
    /// <param name="outcome">How the firing ended, as the run shell is about to settle it.</param>
    /// <param name="jobResult">What the job set as <see cref="IJobExecutionContext.Result" />.</param>
    /// <param name="jobExEx">
    /// What the job threw, the run shell's account of a failure the job reported, or <see langword="null" />.
    /// </param>
    /// <param name="recordExceptionEvent">
    /// Whether a thrown exception is also recorded as a span event. See <see cref="ExceptionSignal" />.
    /// </param>
    public void Stop(
        TimeProvider timeProvider,
        ExecutionOutcome outcome,
        object? jobResult,
        JobExecutionException? jobExEx,
        bool recordExceptionEvent)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetEndTime(timeProvider.GetUtcNow().UtcDateTime);

        // The result the duration histogram is tagged with and the history row records, by the same rule,
        // so a trace and a metric agree on what a run achieved.
        JobRunResult result = JobRunClassifier.ResultOf(outcome, jobResult as IJobRunReport, jobExEx);
        activity.SetTag(ActivityTags.JobResult, Meters.JobResultTag(result));

        // Error when the run failed, whether the job threw or its report said so (#4503): a trace says what
        // the history says. A reported failure's description is its summary, and its error.type is
        // Quartz.JobReportedFailureException.
        if (jobExEx != null)
        {
            activity.SetStatus(ActivityStatusCode.Error, jobExEx.Message);
            // The same value the duration measurement is tagged with, so a failure can be found by the same
            // attribute in a trace and in a metric. The exception event below, when it is recorded, keeps
            // the whole chain, wrappers included, because that is where the stack traces are.
            activity.SetTag(ErrorType.TagName, ErrorType.Of(jobExEx));

            // A reported failure was never thrown: it has no stack trace, and the status already carries
            // everything an event would.
            if (recordExceptionEvent && !JobFailure.IsReported(jobExEx))
            {
                activity.AddException(jobExEx);
            }
        }

        StopCore(activity);
    }

    /// <summary>
    /// Closes the span, timing it by <see cref="Activity" />'s own clock.
    /// </summary>
    public void Stop()
    {
        if (activity is not null)
        {
            StopCore(activity);
        }
    }

    private void StopCore(Activity span)
    {
        span.Stop();

        // Stopping a root puts nothing back, since a root has no parent — so the activity the caller was
        // running under is restored by hand. The span's shape is this type's business; what the run shell
        // does after the firing is not. A stopped activity is one Activity.Current refuses to be set to,
        // and being refused costs a thrown and swallowed exception, so it is asked rather than attempted.
        if (ambient is { IsStopped: false })
        {
            Activity.Current = ambient;
        }
    }
}
