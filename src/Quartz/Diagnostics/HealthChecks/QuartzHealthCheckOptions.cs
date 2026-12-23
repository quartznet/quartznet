using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Quartz;

/// <summary>
/// Options for the Quartz scheduler health check registered by
/// <see cref="QuartzHealthCheckExtensions.AddQuartz(Microsoft.Extensions.DependencyInjection.IHealthChecksBuilder, Action{QuartzHealthCheckOptions})" />
/// and by <see cref="QuartzHealthCheckExtensions.AddQuartzHealthChecks(IQuartzBuilder, Action{QuartzHealthCheckOptions})" />.
/// </summary>
/// <example>
/// <code>
/// options.RequireSuccessWithin(new JobKey("nightly-report", "reports"), TimeSpan.FromHours(26));
/// </code>
/// </example>
public sealed class QuartzHealthCheckOptions
{
    /// <summary>
    /// The name used to register the health check.
    /// </summary>
    /// <remarks>
    /// Left unset, the check is called <c>quartz-scheduler</c>, or
    /// <c>quartz-scheduler-&lt;scheduler name&gt;</c> for a named scheduler — which is why it is
    /// nullable rather than carrying one of those as its value: the name depends on which scheduler the
    /// check is for, and that is not known to an options object.
    /// </remarks>
    public string? Name { get; set; }

    /// <summary>
    /// Tags associated with the health check, allowing it to be filtered (for example into
    /// separate liveness and readiness probes).
    /// </summary>
    /// <remarks>
    /// Get-only with an in-place initializer, like every other collection on a Quartz options type: a
    /// configuration binder binds into a non-null collection without needing a setter, and one
    /// <c>configure</c> callback cannot discard the tags another added. Add to it —
    /// <c>options.Tags.Add("ready")</c> — rather than assigning a new collection.
    /// </remarks>
    public List<string> Tags { get; } = [];

    /// <summary>
    /// The <see cref="HealthStatus" /> reported when the check fails. When <see langword="null" />
    /// the default (<see cref="HealthStatus.Unhealthy" />) is used.
    /// </summary>
    public HealthStatus? FailureStatus { get; set; }

    /// <summary>
    /// The <see cref="HealthStatus" /> reported while the scheduler is in
    /// <see cref="SchedulerStatus.Standby" />. When <see langword="null" /> the default
    /// (<see cref="HealthStatus.Degraded" />) is used.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Degraded is the right default and the wrong answer for some deployments. Standby is deliberate
    /// and reversible, so calling it healthy would hide an application that never started its
    /// scheduler and calling it unhealthy would take a node out of rotation for doing what it was
    /// told. But a report is only read by whoever it reaches: an ASP.NET Core application can remap
    /// degraded on the endpoint with <c>MapHealthChecks(…, new HealthCheckOptions { ResultStatusCodes
    /// = … })</c>, while a worker has no endpoint at all — its only reader is the probe that asks the
    /// <c>HealthCheckService</c> directly, and a standby node it must not route to has to say
    /// <see cref="HealthStatus.Unhealthy" /> here.
    /// </para>
    /// <para>
    /// This is the standby verdict alone. A scheduler still in <see cref="SchedulerStatus.Created" />
    /// because <see cref="QuartzHostedServiceOptions.AutoStart" /> is <see langword="false" /> also
    /// reports degraded, and keeps doing so: that is a window between the host starting and the
    /// application pressing start, not a state a node sits in.
    /// </para>
    /// </remarks>
    public HealthStatus? StandbyStatus { get; set; }

    /// <summary>
    /// How many of its own check-in intervals a clustered node may go without checking in before the
    /// check reports <see cref="HealthStatus.Degraded" />. <c>3</c> by default; <see langword="null" />
    /// or <c>0</c> turns the reading off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rest of this check asserts that the scheduler can fire and that its store answers. Neither
    /// says anything about the cluster manager, which runs on its own timer: a node whose check-in loop
    /// has wedged still answers a store query, still reports <see cref="SchedulerStatus.Running" />, and
    /// is meanwhile being recovered by its peers — they take its triggers because it looks dead to them,
    /// while its own probe says it is fine.
    /// </para>
    /// <para>
    /// So a clustered scheduler is also asked when it last checked in, through
    /// <see cref="SchedulerQueryExtensions" />' cluster listing, and a last check-in older than this
    /// many of the node's own configured intervals is reported as degraded rather than healthy. Three
    /// because that is the same order of magnitude cluster recovery uses to decide a node is gone — one
    /// interval is an ordinary scheduling delay, and a node that has missed three is not merely late.
    /// </para>
    /// <para>
    /// A node with no check-in to age is reported once it has been running for as long: one that has never
    /// checked in, which fires nothing until it does, and one whose peers have removed its check-in row.
    /// </para>
    /// <para>
    /// The reading happens only when the store says it is clustered, so a scheduler on an in-memory or
    /// unclustered store makes no extra query. Set this to <see langword="null" /> or <c>0</c> to make
    /// no query at all.
    /// </para>
    /// </remarks>
    public double? ClusterCheckinTolerance { get; set; } = 3;

    /// <summary>
    /// How many of the store's own misfire thresholds a trigger may be overdue before the check reports
    /// <see cref="HealthStatus.Degraded" />, and half of how many before it reports
    /// <see cref="HealthStatus.Unhealthy" />. <see langword="null" /> by default, which turns the
    /// reading off; <c>0</c> does the same. <c>3</c> is the value to start from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the silent stall: nothing has fired for a while although something should have. A
    /// scheduler in that state passes everything else this check asks — it is
    /// <see cref="SchedulerStatus.Running" />, its store answers, its cluster manager may well still be
    /// checking in — because none of those questions is about work actually leaving the queue. A wedged
    /// scheduler thread, a thread pool with nothing free, a lock nobody releases and a job store whose
    /// acquisition query has begun timing out all look identical from outside and all look healthy.
    /// </para>
    /// <para>
    /// So the check asks the store for a trigger that is schedulable
    /// (<see cref="TriggerState.Normal" />) and whose next fire time has passed by more than this many
    /// misfire thresholds. Finding one means the scheduler is late by more than lateness is defined to
    /// be; finding one twice as late is reported as unhealthy, because a backlog that keeps growing is
    /// no longer a delay. The overdue trigger's key and the instant it was due are in the report's data,
    /// so an operator sees which trigger is waiting and since when.
    /// </para>
    /// <para>
    /// The misfire threshold is the unit because it is the store's own definition of "late enough to
    /// matter" — <see cref="AdoJobStoreOptions.MisfireThreshold" /> or
    /// <see cref="InMemoryJobStoreOptions.MisfireThreshold" />, whichever this scheduler runs, and one
    /// minute for a store that has neither. It is also, on the database store, the default sweep
    /// interval of the misfire handler, which is why the multiplier has to be more than one: a trigger
    /// can be a threshold late before it counts as misfired and another sweep late before the handler
    /// reaches it, so anything under <c>3</c> can report ordinary recovery as a stall.
    /// </para>
    /// <para>
    /// Off by default, unlike <see cref="ClusterCheckinTolerance" />, because what counts as overdue is
    /// the application's to say: a scheduler whose triggers are deliberately paused-by-calendar, or one
    /// that is meant to run a backlog down after a maintenance window, is not stalled. A standby or
    /// paused scheduler is never read this way at all — those are deliberate, and the check reports them
    /// as it always has.
    /// </para>
    /// </remarks>
    public double? StaleFiringTolerance { get; set; }

    /// <summary>
    /// How many of the store's own misfire thresholds a schedulable trigger in an execution group this
    /// node does <em>not</em> serve may be overdue before the check reports
    /// <see cref="HealthStatus.Degraded" />. <c>3</c> by default; <see langword="null" /> or <c>0</c>
    /// turns the reading off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trap in routing a group to some nodes: when none of them is live, nothing acquires the
    /// group's triggers and — because a node's misfire sweep handles only the groups it serves —
    /// nothing re-arms them either. They wait, unmodified, and from a node that does not serve them that
    /// is invisible unless something looks. So a node whose
    /// <see cref="QuartzSchedulerOptions.ServedExecutionGroups" /> or
    /// <see cref="QuartzSchedulerOptions.RefusedExecutionGroups" /> is set asks the store for the
    /// schedulable triggers overdue by more than this many misfire thresholds, and reports the groups
    /// among them it does not serve, with a count each and the oldest fire time.
    /// </para>
    /// <para>
    /// Three, for the reason <see cref="StaleFiringTolerance" /> suggests it: a serving node's sweep
    /// re-arms a misfired trigger within about a threshold of it crossing the line, so one overdue by
    /// three has had no serving node's sweep reach it. Degraded rather than unhealthy, because the
    /// reporting node is fine and taking it out of rotation helps nobody. A node that routes nothing
    /// makes no query.
    /// </para>
    /// </remarks>
    public double? UnservedExecutionGroupTolerance { get; set; } = 3;

    /// <summary>
    /// Jobs that must have succeeded recently. Empty by default, which reads nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A requirement is met while the job's <see cref="JobRunStatus.LastSucceededAtUtc" /> is within its
    /// <see cref="RequiredJobOptions.SucceededWithin" /> of now, on the scheduler's clock; a skipped run counts
    /// as a success. A job with no recorded success is judged from the first time the check evaluated it, so
    /// one that has not run within its window since then fails. A job that is not met reports its
    /// <see cref="RequiredJobOptions.Status" />, and the check reports the worst of that and the scheduler's
    /// own verdict. The report's data carries one entry per job that is not met.
    /// </para>
    /// <para>
    /// The statuses are read from the scheduler's execution history, in one
    /// <see cref="Extensibility.IExecutionHistoryStore.QueryJobRunStatuses" /> per check. A scheduler with no
    /// history, or a history that keeps no status, fails validation at startup.
    /// </para>
    /// <para>
    /// One requirement per job: when a job is listed twice, the later entry wins. Get-only, like every
    /// collection on a Quartz options type, so a configuration section binds into it; add to it, or call
    /// <see cref="RequireSuccessWithin" />.
    /// </para>
    /// </remarks>
    public List<RequiredJobOptions> RequiredJobs { get; } = [];

    /// <summary>
    /// Whether the check also requires the jobs that declare a window with <c>RequireSuccessWithin</c>.
    /// <see langword="true" /> by default (#4502).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Finding them reads every stored job's data map: at most once a minute per process, 500 jobs a page, on no
    /// probe's token, and a probe is answered from the last reading while the next is made. On a store of tens of
    /// thousands of jobs that is still a scan a minute per node.
    /// </para>
    /// <para>
    /// The check never waits for that reading. Until the first one has finished, it judges the jobs of
    /// <see cref="RequiredJobs" /> alone, so a liveness probe is not held by a first scan of a large store; the first
    /// probe after it finishes judges the declared windows too. <c>GetJobHealth</c> and the dashboard wait for it.
    /// </para>
    /// <para>
    /// <see langword="false" /> limits the check to <see cref="RequiredJobs" /> and reads nothing of the stored jobs.
    /// <c>GetJobHealth</c>, the dashboard, the HTTP API and MCP still read declared windows.
    /// </para>
    /// </remarks>
    public bool ReadDeclaredWindows { get; set; } = true;

    /// <summary>
    /// Requires <paramref name="job" /> to have succeeded within <paramref name="within" />, replacing any
    /// requirement already given for it.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="within">How long ago its last success may have fired. Must be positive.</param>
    /// <param name="status">
    /// What the check reports while the requirement is not met: <see cref="HealthStatus.Degraded" /> or
    /// <see cref="HealthStatus.Unhealthy" />.
    /// </param>
    public void RequireSuccessWithin(JobKey job, TimeSpan within, HealthStatus status = HealthStatus.Degraded)
    {
        ArgumentNullException.ThrowIfNull(job);

        RequiredJobs.RemoveAll(required => string.Equals(required.Name, job.Name, StringComparison.Ordinal)
                                           && string.Equals(required.Group, job.Group, StringComparison.Ordinal));
        RequiredJobs.Add(new RequiredJobOptions
        {
            Name = job.Name,
            Group = job.Group,
            SucceededWithin = within,
            Status = status
        });
    }
}
