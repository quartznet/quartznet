using System.Globalization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Diagnostics;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;

namespace Quartz;

/// <summary>
/// Which scheduler a health check reports on: a named one, or the default one.
/// </summary>
/// <remarks>
/// Handed to the check as a constructor argument rather than resolved from the container, because
/// several checks can be registered in one container and each has to know its own scheduler.
/// </remarks>
internal sealed record SchedulerHealthCheckTarget(string? SchedulerName);

internal sealed class QuartzHealthCheck : IHealthCheck
{
    /// <summary>
    /// What a store that is neither of the two this repository ships is judged by. The database store's
    /// default, and the more forgiving of the two defaults.
    /// </summary>
    private static readonly TimeSpan DefaultMisfireThreshold = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The check-in interval of a node that has no check-in row to say, when its store is not in this container.
    /// </summary>
    private static readonly TimeSpan DefaultCheckinInterval = new ClusteringOptions().CheckinInterval;

    private readonly IServiceProvider serviceProvider;
    private readonly SchedulerHealthCheckTarget target;
    private readonly IOptionsMonitor<QuartzHostedServiceOptions> hostedServiceOptions;
    private readonly IOptionsMonitor<QuartzHealthCheckOptions> checkOptions;
    private readonly JobHealthEvaluators evaluators;

    /// <remarks>
    /// The evaluators are the container's, shared with every in-process reader of the same scheduler, so the check
    /// judges a never-succeeded job from the instant they do. The health-check service builds a new check for every
    /// run, and an instant that moved with each run would never let a window elapse.
    /// </remarks>
    public QuartzHealthCheck(
        IServiceProvider serviceProvider,
        SchedulerHealthCheckTarget target,
        IOptionsMonitor<QuartzHostedServiceOptions> hostedServiceOptions,
        IOptionsMonitor<QuartzHealthCheckOptions> checkOptions,
        JobHealthEvaluators evaluators)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(hostedServiceOptions);
        ArgumentNullException.ThrowIfNull(checkOptions);
        ArgumentNullException.ThrowIfNull(evaluators);

        this.serviceProvider = serviceProvider;
        this.target = target;
        this.hostedServiceOptions = hostedServiceOptions;
        this.checkOptions = checkOptions;
        this.evaluators = evaluators;
    }

    async Task<HealthCheckResult> IHealthCheck.CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        // Resolved here rather than in the constructor, and asked for rather than demanded: a container
        // whose schedulers are all named has no unkeyed ISchedulerFactory, and a missing scheduler should
        // be an unhealthy probe with something to read, not an InvalidOperationException out of the
        // health-check pipeline.
        ISchedulerFactory? schedulerFactory = target.SchedulerName is null
            ? serviceProvider.GetService<ISchedulerFactory>()
            : serviceProvider.GetKeyedService<ISchedulerFactory>(target.SchedulerName);

        if (schedulerFactory is not null)
        {
            return await Evaluate(
                await schedulerFactory.GetScheduler(cancellationToken).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
        }

        // No registration under that name — but a scheduler added at runtime has none and is still a
        // scheduler this container is running. It is in the repository, which is where everything else
        // that reads across both kinds looks, so the check does too. A health check is registered at
        // build time, when a tenant that has not been added yet has no name for anybody to write, so
        // AddQuartz("acme") on the health-checks builder is how a check waits for one. A scheduler of this
        // process is preferred over a proxy bound under the same name, a dashboard agent's included,
        // whichever was bound first (#4322). A name only a proxy holds is still reported on: that is how a
        // check on an AddQuartzHttpClient scheduler, which has no factory, reaches it.
        Extensibility.ISchedulerRepository? repository = target.SchedulerName is null
            ? null
            : serviceProvider.GetService<Extensibility.ISchedulerRepository>();
        if (repository is not null
            && (repository.LookupLocal(target.SchedulerName!) ?? repository.Lookup(target.SchedulerName!)) is { } tenant)
        {
            // Unless it is a window onto an attached store, which is in the repository for the same
            // reason every other scheduler is and is emphatically not a scheduler of this process. It is
            // never started, so this check would report it Unhealthy — "created but never started" —
            // for a cluster that is running perfectly well somewhere else, and a probe that fails
            // because a dashboard is attached to a database is a node taken out of rotation for
            // nothing.
            if (serviceProvider.GetService<SchedulerWindowRegistry>()?.TargetOf(target.SchedulerName) is { } window)
            {
                return HealthCheckResult.Unhealthy(
                    $"'{target.SchedulerName}' is a window onto the store attached as '{window}', not a scheduler this "
                    + "process runs, so there is nothing here to report on. Its liveness is its cluster's, which the "
                    + "dashboard derives from the nodes' check-ins; health-check the nodes themselves, or drop this "
                    + "registration.");
            }

            return await Evaluate(tenant, cancellationToken).ConfigureAwait(false);
        }

        return HealthCheckResult.Unhealthy(target.SchedulerName is null
            ? "There is no default Quartz scheduler in this container, so this health check has nothing to "
              + "report on. Every scheduler here is registered under a name; call AddQuartzHealthChecks() on "
              + "the scheduler's own builder, or AddQuartz(schedulerName) on the health checks builder, so the "
              + "check knows which one it is for."
            : $"There is no Quartz scheduler named '{target.SchedulerName}' in this container, nor a scheduler "
              + "added at runtime under that name.");
    }

    /// <summary>
    /// Reports on a scheduler, however it was found.
    /// </summary>
    private async ValueTask<HealthCheckResult> Evaluate(IScheduler scheduler, CancellationToken cancellationToken)
    {
        string name = scheduler.SchedulerName;

        switch (scheduler.Status)
        {
            case SchedulerStatus.Running:
                break;

            // Alive, reachable and deliberately firing nothing. Reporting healthy would hide an
            // application that never started its scheduler; reporting unhealthy would take a node out of
            // rotation for doing exactly what it was told. QuartzHealthCheckOptions.StandbyStatus is
            // there for the deployment that needs the other answer and has no endpoint to remap it on.
            case SchedulerStatus.Standby:
                return await WithRequiredJobs(
                    scheduler,
                    new HealthCheckResult(StandbyStatus(), $"Quartz scheduler '{name}' is in standby"),
                    cancellationToken).ConfigureAwait(false);

            // The same argument as standby, one step earlier: a scheduler whose AutoStart is false was
            // never meant to be started by the host, so its being Created is the configuration working
            // rather than failing. Unhealthy here would take a correctly configured node out of
            // rotation for the window between the host starting and the application pressing start.
            case SchedulerStatus.Created when StartedByTheApplication():
                return HealthCheckResult.Degraded($"Quartz scheduler '{name}' has been created and is started by the application");

            case SchedulerStatus.Created:
                return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' has been created but never started");

            case SchedulerStatus.ShuttingDown:
                return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' is shutting down");

            case SchedulerStatus.Shutdown:
                return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' has been shut down");

            default:
                return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' did not report a state it is in");
        }

        SchedulerMetadata metadata;
        try
        {
            // Ask for a job we know doesn't exist
            await scheduler.Exists(new JobKey(Guid.NewGuid().ToString()), cancellationToken).ConfigureAwait(false);
            metadata = await scheduler.GetMetadata(cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException)
        {
            return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' cannot connect to the store");
        }

        HealthCheckResult? problem = null;

        if (metadata.JobStoreClustered && Tolerance(static options => options.ClusterCheckinTolerance) is { } tolerance)
        {
            problem = await CheckClusterCheckin(scheduler, name, metadata.RunningSince, tolerance, cancellationToken).ConfigureAwait(false);
        }

        // Which execution groups this node serves, as its metadata reports them: the stall reading looks
        // only at the groups that are this node's, and the unserved reading only at the rest.
        ExecutionGroupRouting? routing = ExecutionGroupRouting.FromSpellings(metadata.ServedExecutionGroups, metadata.RefusedExecutionGroups);

        if (Tolerance(static options => options.StaleFiringTolerance) is { } staleTolerance)
        {
            // Both readings are taken, and the worse verdict wins - HealthStatus counts down from
            // Unhealthy, so the lower value is the graver one. A node whose check-in has stopped is
            // degraded and one that has stopped firing altogether can be unhealthy, so returning the
            // first finding would let the milder one hide the graver one, and a node kept in rotation by
            // a downgraded verdict is the failure this check exists to prevent.
            HealthCheckResult? stale = await CheckStaleFiring(scheduler, name, staleTolerance, routing, cancellationToken).ConfigureAwait(false);
            problem = Worse(problem, stale);
        }

        if (routing is not null && Tolerance(static options => options.UnservedExecutionGroupTolerance) is { } unservedTolerance)
        {
            HealthCheckResult? unserved = await CheckUnservedExecutionGroups(scheduler, name, unservedTolerance, routing, cancellationToken).ConfigureAwait(false);
            problem = Worse(problem, unserved);
        }

        return await WithRequiredJobs(
            scheduler,
            problem ?? HealthCheckResult.Healthy($"Quartz scheduler '{name}' is ready"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The graver of two findings: the one already reported unless the new one is worse, since
    /// <see cref="HealthStatus" /> counts down from unhealthy.
    /// </summary>
    private static HealthCheckResult? Worse(HealthCheckResult? reported, HealthCheckResult? found)
    {
        if (found is not { } finding)
        {
            return reported;
        }

        return reported is not { } existing || finding.Status < existing.Status ? finding : existing;
    }

    /// <summary>
    /// The scheduler's own verdict, made worse by any required job that needs attention.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a running or standby scheduler gets here, and only when its verdict is not already unhealthy:
    /// nothing a job's history says can make that worse. Standby is included because a job that has stopped
    /// succeeding has stopped whatever the reason, and a node taken out of rotation for a day is one whose
    /// nightly job did not run.
    /// </para>
    /// <para>
    /// The worse status wins. When both say something, the graver description comes first - the scheduler's
    /// on a tie - and the data of both is kept, so the milder finding is reported rather than hidden.
    /// </para>
    /// </remarks>
    private async ValueTask<HealthCheckResult> WithRequiredJobs(
        IScheduler scheduler,
        HealthCheckResult verdict,
        CancellationToken cancellationToken)
    {
        if (verdict.Status == HealthStatus.Unhealthy)
        {
            return verdict;
        }

        HealthCheckResult? jobs = await CheckRequiredJobs(scheduler, cancellationToken).ConfigureAwait(false);
        if (jobs is not { } found)
        {
            return verdict;
        }

        if (verdict.Status == HealthStatus.Healthy)
        {
            return found;
        }

        (HealthCheckResult first, HealthCheckResult second) = found.Status < verdict.Status ? (found, verdict) : (verdict, found);

        Dictionary<string, object> data = new(verdict.Data);
        foreach (KeyValuePair<string, object> entry in found.Data)
        {
            data[entry.Key] = entry.Value;
        }

        return new HealthCheckResult(
            first.Status,
            $"{first.Description?.TrimEnd('.')}. {second.Description}",
            first.Exception,
            data);
    }

    /// <summary>
    /// The required jobs that need attention, or <see langword="null" /> when none does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A job is required when <see cref="QuartzHealthCheckOptions.RequiredJobs" /> names it or it declares a window
    /// with <c>RequireSuccessWithin</c>; the configured entry wins for its job. Each is judged by the shared
    /// evaluator, as <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> judges it, so the check and the answer
    /// cannot disagree: a passed window reports the requirement's status, and a job whose latest occurrences failed
    /// or with a trigger in <see cref="TriggerState.Error" /> is degraded inside its window too (#4502). Jobs
    /// without a requirement never move the check.
    /// </para>
    /// <para>
    /// One status read for all of them, and one read of the triggers in error. A job with no recorded success is
    /// judged from the first time this process evaluated it, so a process that has just started gives each job one
    /// window to run in. A store that turns out to keep no status is a misconfiguration when requirements are
    /// configured, reported as unhealthy with what to do about it rather than read as every job being late; windows
    /// only jobs declare are left out instead, with a warning logged once, because a check cannot know of a
    /// declared window before the scheduler stores it.
    /// </para>
    /// <para>
    /// The check never waits for a reading of the index of declared windows. Until the first has finished it judges the
    /// configured requirements alone, so a liveness probe is not held, and restarted in a loop, by a first scan of a
    /// large store; the first probe after the reading finishes judges the declared windows too.
    /// </para>
    /// </remarks>
    private async ValueTask<HealthCheckResult?> CheckRequiredJobs(IScheduler scheduler, CancellationToken cancellationToken)
    {
        string name = scheduler.SchedulerName;
        QuartzHealthCheckOptions options = CheckOptions();
        List<RequiredJobOptions> configured = options.RequiredJobs;
        bool readDeclared = options.ReadDeclaredWindows;
        JobHealthEvaluator evaluator = evaluators.For(name);

        // Nothing configured and the declared windows turned off, or found once to be windows this check cannot judge:
        // there is nothing to read.
        if (configured.Count == 0 && (!readDeclared || evaluator.CheckedForUnreadableWindows))
        {
            return null;
        }

        IExecutionHistoryStore? store = RequiredJobsHistory.Find(serviceProvider, target.SchedulerName, out string? refusal);
        if (store is null)
        {
            if (configured.Count > 0)
            {
                return HealthCheckResult.Unhealthy(refusal);
            }

            await WarnOfUnreadableWindowsIfDeclared(scheduler, evaluator, refusal!, cancellationToken).ConfigureAwait(false);
            return null;
        }

        List<JobHealth> answers;
        try
        {
            answers = await evaluator.EvaluateRequired(scheduler, store, configured, readDeclared, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException e)
        {
            // Startup validation asks the store the same question about no jobs at all, which a store that
            // has to go elsewhere for its answer - a remote host older than 4.4 - can answer without going.
            string keepsNoStatus = RequiredJobsHistory.KeepsNoStatus(target.SchedulerName, store, e);
            if (configured.Count > 0)
            {
                return HealthCheckResult.Unhealthy(keepsNoStatus);
            }

            evaluator.MarkCheckedForUnreadableWindows();
            Warn(evaluator, name, keepsNoStatus);
            return null;
        }
        catch (SchedulerException)
        {
            return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' cannot read its jobs' run status, trigger states or declared windows");
        }

        if (answers.Count == 0)
        {
            return null;
        }

        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        Dictionary<string, object> data = [];
        foreach (JobHealth job in answers)
        {
            data[job.Job.ToString()] = new Dictionary<string, object>
            {
                ["lastSucceededAtUtc"] = job.RunStatus?.LastSucceededAtUtc is { } succeeded ? succeeded : "never",
                ["consecutiveFailures"] = job.RunStatus?.ConsecutiveFailures ?? 0,
                ["succeededWithin"] = job.Requirement.GetValueOrDefault().Within,
                ["reasons"] = job.Reasons.Select(static reason => reason.Kind.ToString()).ToArray()
            };
        }

        // The evaluator answers gravest first, then by group and name, as GetJobHealth does.
        return new HealthCheckResult(answers[0].Status, Describe(name, answers, now), exception: null, data);
    }

    /// <summary>
    /// Says, once, that the windows the scheduler's jobs declare cannot be judged, when any job declares one.
    /// </summary>
    /// <remarks>
    /// The index of declared windows is the only way to know, and it is read once per process for this: a scheduler with
    /// no history does not grow one at run time, so finding no window then, or warning of one, settles it. A probe
    /// never waits for the index: until its first reading has finished, the probe says nothing of it, and a later probe
    /// finds the answer.
    /// </remarks>
    private async ValueTask WarnOfUnreadableWindowsIfDeclared(IScheduler scheduler, JobHealthEvaluator evaluator, string reason, CancellationToken cancellationToken)
    {
        if (evaluator.CheckedForUnreadableWindows)
        {
            return;
        }

        bool? declared;
        try
        {
            declared = await evaluator.AnyDeclared(scheduler, cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException)
        {
            return;
        }

        // Still being read: the probe does not wait for it, and a later one finds the answer.
        if (declared is not { } found)
        {
            return;
        }

        evaluator.MarkCheckedForUnreadableWindows();
        if (found)
        {
            Warn(evaluator, scheduler.SchedulerName, reason);
        }
    }

    private void Warn(JobHealthEvaluator evaluator, string schedulerName, string reason)
    {
        if (evaluator.ShouldWarnOfUnreadableWindows())
        {
            serviceProvider.GetService<ILogger<QuartzHealthCheck>>()?.DeclaredSuccessWindowsUnread(schedulerName, reason);
        }
    }

    /// <summary>
    /// Names the gravest job, says what is wrong with it, and counts the others.
    /// </summary>
    private static string Describe(string name, List<JobHealth> answers, DateTimeOffset now)
    {
        JobHealth first = answers[0];
        List<string> findings = [];

        if (first.Reasons.FirstOrDefault(static x => x.Kind == JobHealthReasonKind.NoSuccessWithin) is { } late)
        {
            findings.Add(late.LastSucceededAtUtc is { } last
                ? $"it last succeeded {Span(now - last)} ago"
                : $"it has not succeeded in the {Span(now - late.JudgedFromUtc.GetValueOrDefault())} since this process started watching it");
        }

        if (first.Reasons.FirstOrDefault(static x => x.Kind == JobHealthReasonKind.Failing) is { } failing)
        {
            findings.Add(failing.ConsecutiveFailures == 1 ? "its last run failed" : $"its last {failing.ConsecutiveFailures} runs failed");
        }

        List<string> inError = [.. first.Reasons
            .Where(static x => x.Kind == JobHealthReasonKind.TriggerInError && x.Trigger is not null)
            .Select(static x => $"'{x.Trigger}'")];
        if (inError.Count > 0)
        {
            findings.Add(inError.Count == 1
                ? $"its trigger {inError[0]} is in ERROR"
                : $"its triggers {string.Join(", ", inError)} are in ERROR");
        }

        string others = answers.Count switch
        {
            1 => "",
            2 => ". 1 other required job needs attention too",
            _ => $". {answers.Count - 1} other required jobs need attention too"
        };

        return $"Quartz scheduler '{name}' requires job '{first.Job}' to succeed within "
               + $"{Span(first.Requirement.GetValueOrDefault().Within)}; {string.Join(" and ", findings)}{others}";
    }

    private static string Span(TimeSpan span) => span.ToString("c", CultureInfo.InvariantCulture);

    /// <summary>
    /// This check's options, read under its scheduler's name like every other per-scheduler setting.
    /// </summary>
    private QuartzHealthCheckOptions CheckOptions() => checkOptions.Get(target.SchedulerName ?? Options.DefaultName);

    /// <summary>
    /// Whether this node's cluster manager is still checking in, or <see langword="null" /> when it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything above this asserts that the scheduler can fire and that the store answers. A node
    /// whose check-in loop has stopped passes both while its peers are recovering its triggers, because
    /// to them it is dead — which is the one failure a health check over a clustered scheduler most
    /// needs to report, and the one it could not.
    /// </para>
    /// <para>
    /// The node may have no check-in row to be late by. One that has never checked in fires nothing until it
    /// does, and a silent one loses its row to the peer that recovers it, which with the default intervals is
    /// before the tolerance has passed. Either is judged from <paramref name="runningSince" />.
    /// </para>
    /// </remarks>
    private async ValueTask<HealthCheckResult?> CheckClusterCheckin(
        IScheduler scheduler,
        string name,
        DateTimeOffset? runningSince,
        double tolerance,
        CancellationToken cancellationToken)
    {
        List<ClusterNode> nodes;
        try
        {
            nodes = await scheduler.QueryClusterNodes(cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException)
        {
            return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' cannot read its cluster's check-in state");
        }

        ClusterNode? self = nodes.FirstOrDefault(node => node.IsCurrentNode);
        if (self is null)
        {
            // An observer reads the cluster without being one of its nodes.
            return null;
        }

        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        if (self.LastCheckInUtc is { } lastCheckIn && self.CheckInInterval is { } interval)
        {
            TimeSpan since = now - lastCheckIn;
            return since <= interval * tolerance
                ? null
                : HealthCheckResult.Degraded(
                    $"Quartz scheduler '{name}' last checked in {since.TotalSeconds:F0}s ago on node "
                    + $"'{self.InstanceId}', which is more than {tolerance:0.##} × its {interval.TotalSeconds:0.##}s "
                    + "check-in interval. Its cluster manager is not running, so its peers will recover its "
                    + "triggers while it reports itself as running.");
        }

        // The version is what tells the two apart: a store that keeps check-ins lists this node with its own
        // before the row is there, and one that keeps none has no version to give.
        if (self.QuartzVersion is null || runningSince is not { } started)
        {
            return null;
        }

        TimeSpan configured = CheckinInterval();
        TimeSpan running = now - started;
        if (running <= configured * tolerance)
        {
            return null;
        }

        return HealthCheckResult.Degraded(
            $"Quartz scheduler '{name}' has been running for {running.TotalSeconds:F0}s and node '{self.InstanceId}' "
            + $"has no check-in row, after more than {tolerance:0.##} × its {configured.TotalSeconds:0.##}s check-in "
            + "interval. Either it has never checked in, and fires nothing until it does, or it stopped checking in "
            + "and its peers removed it and recover its triggers while it reports itself as running.");
    }

    /// <summary>
    /// Whether this scheduler is still getting work out of its queue, or <see langword="null" /> when it
    /// is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The silent stall. Everything above this — running, store answers, cluster manager alive — can be
    /// true of a scheduler that has not fired anything for an hour, because none of those questions is
    /// about work leaving the queue. So the store is asked for a trigger that is schedulable and whose
    /// fire time has passed by more than <paramref name="tolerance" /> misfire thresholds, which is the
    /// store's own unit for "late enough to matter".
    /// </para>
    /// <para>
    /// Two bars, one question: past the first is degraded, past twice the first is unhealthy, because a
    /// backlog that keeps growing has stopped being a delay. The second query only runs once the first
    /// has found something, so a scheduler that is keeping up is asked exactly once — and it is a filter
    /// rather than an ordering so that the database store answers each with a seek on the index it
    /// already carries over trigger state and next fire time.
    /// </para>
    /// </remarks>
    private async ValueTask<HealthCheckResult?> CheckStaleFiring(
        IScheduler scheduler,
        string name,
        double tolerance,
        ExecutionGroupRouting? routing,
        CancellationToken cancellationToken)
    {
        TimeSpan threshold = MisfireThreshold();
        TimeSpan allowed = threshold * tolerance;
        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        DateTimeOffset unhealthyCutoff = now - allowed - allowed;

        TriggerHeader? overdue;
        HealthStatus status = HealthStatus.Degraded;
        double crossed = tolerance;

        try
        {
            overdue = await Overdue(scheduler, now - allowed, routing, cancellationToken).ConfigureAwait(false);
            if (overdue is null)
            {
                // Nothing schedulable is late. A paused scheduler lands here too, and deliberately: a
                // paused trigger is not in TriggerState.Normal, so pausing everything is not a stall.
                return null;
            }

            if (overdue.NextFireTimeUtc < unhealthyCutoff)
            {
                status = HealthStatus.Unhealthy;
                crossed = tolerance + tolerance;
            }
            else if (await Overdue(scheduler, unhealthyCutoff, routing, cancellationToken).ConfigureAwait(false) is { } worse)
            {
                // The first answer is whichever overdue trigger the store listed first, so this is what
                // establishes that none of the others is past the worse bar either.
                overdue = worse;
                status = HealthStatus.Unhealthy;
                crossed = tolerance + tolerance;
            }
        }
        catch (SchedulerException)
        {
            return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' cannot read the triggers it is due to fire");
        }

        DateTimeOffset due = overdue.NextFireTimeUtc.GetValueOrDefault();
        TimeSpan late = now - due;

        return new HealthCheckResult(
            status,
            $"Quartz scheduler '{name}' has not fired trigger '{overdue.Key}', which was due {late.TotalSeconds:F0}s "
            + $"ago — more than {crossed:0.##} × its {threshold.TotalSeconds:F0}s misfire threshold. The scheduler "
            + "reports itself as running and its store answers, so work is not leaving its queue.",
            exception: null,
            new Dictionary<string, object>
            {
                ["overdueTrigger"] = overdue.Key.ToString(),
                ["overdueSince"] = due,
                ["overdueBy"] = late,
                ["misfireThreshold"] = threshold
            });
    }

    /// <summary>
    /// How many overdue triggers a routing node reads at a time, for either reading. A node that
    /// routes nothing reads one, because the first is its answer.
    /// </summary>
    private const int OverduePageSize = 100;

    /// <summary>
    /// The first schedulable trigger whose fire time passed before <paramref name="cutoff" /> and that
    /// this node serves, or <see langword="null" /> when none has.
    /// </summary>
    /// <remarks>
    /// The answer is re-read rather than trusted: a job store from outside this repository is free to
    /// ignore a filter it has never heard of, and a stall reported from a trigger that is not overdue
    /// would be worse than one not reported at all. A node that routes reads a page and takes the first
    /// trigger of a group it serves, or a node refusing a busy group would report a stall for work that
    /// is not its own; the groups it does not serve are the other reading's business.
    /// </remarks>
    private static async ValueTask<TriggerHeader?> Overdue(
        IScheduler scheduler,
        DateTimeOffset cutoff,
        ExecutionGroupRouting? routing,
        CancellationToken cancellationToken)
    {
        PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(
            new TriggerQuery { State = TriggerState.Normal, NextFireTimeBefore = cutoff, Take = routing is null ? 1 : OverduePageSize },
            cancellationToken).ConfigureAwait(false);

        foreach (TriggerHeader header in page.Items)
        {
            if (header.NextFireTimeUtc < cutoff && (routing is null || routing.Serves(header.ExecutionGroup)))
            {
                return header;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether triggers of execution groups this node does not serve are waiting for a node that does,
    /// or <see langword="null" /> when none is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trap in routing. A trigger of a group no live node serves is acquired by nobody and —
    /// because a node's misfire sweep handles only its own groups — re-armed by nobody: it waits,
    /// unmodified, which from any node is silence. The inference here is the one the stall reading
    /// makes, turned round: a serving node's sweep re-arms a misfired trigger within about a threshold
    /// of it crossing the line, so a schedulable trigger overdue by <paramref name="tolerance" />
    /// thresholds in a group this node does not serve has had no serving node reach it.
    /// </para>
    /// <para>
    /// Degraded, never unhealthy: the reporting node is fine, and taking it out of rotation helps
    /// nobody. The report names each group with a count, and the oldest fire time, so an operator
    /// knows which node to start.
    /// </para>
    /// </remarks>
    private async ValueTask<HealthCheckResult?> CheckUnservedExecutionGroups(
        IScheduler scheduler,
        string name,
        double tolerance,
        ExecutionGroupRouting routing,
        CancellationToken cancellationToken)
    {
        TimeSpan threshold = MisfireThreshold();
        TimeSpan allowed = threshold * tolerance;
        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        DateTimeOffset cutoff = now - allowed;

        PagedResult<TriggerHeader> page;
        try
        {
            page = await scheduler.QueryTriggers(
                new TriggerQuery { State = TriggerState.Normal, NextFireTimeBefore = cutoff, Take = OverduePageSize },
                cancellationToken).ConfigureAwait(false);
        }
        catch (SchedulerException)
        {
            return HealthCheckResult.Unhealthy($"Quartz scheduler '{name}' cannot read the triggers it is due to fire");
        }

        // Counted by group, the ungrouped bucket under the spelling configuration gives it, in the order
        // the store listed them.
        Dictionary<string, int> unserved = new(StringComparer.Ordinal);
        DateTimeOffset? oldest = null;
        int total = 0;
        foreach (TriggerHeader header in page.Items)
        {
            if (header.NextFireTimeUtc is not { } due || due >= cutoff || routing.Serves(header.ExecutionGroup))
            {
                continue;
            }

            string group = header.ExecutionGroup ?? ExecutionLimits.DefaultGroupAlias;
            unserved[group] = unserved.TryGetValue(group, out int count) ? count + 1 : 1;
            total++;
            if (oldest is null || due < oldest)
            {
                oldest = due;
            }
        }

        if (total == 0)
        {
            return null;
        }

        string groups = string.Join(", ", unserved.Select(static pair => $"'{pair.Key}' ({pair.Value})"));
        TimeSpan late = now - oldest.GetValueOrDefault();

        return HealthCheckResult.Degraded(
            $"Quartz scheduler '{name}' sees {total} trigger(s) in execution groups it does not serve — {groups} — "
            + $"the oldest due {late.TotalSeconds:F0}s ago, more than {tolerance:0.##} × its {threshold.TotalSeconds:F0}s "
            + "misfire threshold. No live node is acquiring or misfire-handling them.",
            exception: null,
            new Dictionary<string, object>
            {
                ["unservedExecutionGroups"] = unserved,
                ["oldestUnservedDueUtc"] = oldest.GetValueOrDefault(),
                ["misfireThreshold"] = threshold
            });
    }

    /// <summary>
    /// What this scheduler's store calls "late": the misfire threshold it is actually applying.
    /// </summary>
    /// <remarks>
    /// Read off the store the container holds for this scheduler — the same singleton the scheduler was
    /// built from — rather than off <see cref="AdoJobStoreOptions" /> or
    /// <see cref="InMemoryJobStoreOptions" />, so the number is the one in force however it was set. A
    /// store of somebody else's has no threshold to read and gets one minute, the database store's
    /// default and the more forgiving of the two.
    /// </remarks>
    private TimeSpan MisfireThreshold()
    {
        return Store() switch
        {
            RAMJobStore inMemory => inMemory.MisfireThreshold,
            AdoJobStoreBase ado => ado.MisfireThreshold,
            _ => DefaultMisfireThreshold
        };
    }

    /// <summary>
    /// How often this scheduler's store checks in, read off the store as <see cref="MisfireThreshold" /> is.
    /// </summary>
    private TimeSpan CheckinInterval() => Store() is AdoJobStoreBase ado ? ado.ClusterCheckinInterval : DefaultCheckinInterval;

    /// <summary>
    /// The store the container holds for this scheduler, without its decorators, or <see langword="null" /> when it
    /// holds none.
    /// </summary>
    private IJobStore? Store()
    {
        IJobStore? store = serviceProvider.GetSchedulerService<IJobStore>(target.SchedulerName);
        return store is null ? null : JobStores.Unwrap(store);
    }

    /// <summary>
    /// One of this check's tolerances, or <see langword="null" /> when that reading is turned off.
    /// </summary>
    /// <remarks>
    /// Zero and <see langword="null" /> mean the same thing — do not ask — so a deployment can turn a
    /// reading off by binding a number as well as by clearing the setting.
    /// </remarks>
    private double? Tolerance(Func<QuartzHealthCheckOptions, double?> select)
    {
        double? tolerance = select(checkOptions.Get(target.SchedulerName ?? Options.DefaultName));
        return tolerance is > 0 ? tolerance : null;
    }

    /// <summary>
    /// Whether this check's scheduler is one the application starts itself rather than one the hosted
    /// service starts.
    /// </summary>
    /// <remarks>
    /// The scheduler's own options, read under its own name, the way every other per-scheduler setting
    /// is. A container with no hosted service in it has nothing configuring these options at all, so
    /// <see cref="QuartzHostedServiceOptions.AutoStart" /> is its default and a created scheduler stays
    /// unhealthy — which is what it should be, since nothing is going to start it.
    /// </remarks>
    private bool StartedByTheApplication()
    {
        return !hostedServiceOptions.Get(target.SchedulerName ?? Options.DefaultName).AutoStart;
    }

    /// <summary>
    /// What standby reports for this scheduler: <see cref="HealthStatus.Degraded" />, unless
    /// <see cref="QuartzHealthCheckOptions.StandbyStatus" /> asks for something else.
    /// </summary>
    /// <remarks>
    /// Read here rather than at registration, because the registration's <c>failureStatus</c> is
    /// ASP.NET Core's own slot for "what this check reports when it says it failed" and standby is not
    /// a failure. Read under the scheduler's name, like every other per-scheduler setting.
    /// </remarks>
    private HealthStatus StandbyStatus()
    {
        return checkOptions.Get(target.SchedulerName ?? Options.DefaultName).StandbyStatus ?? HealthStatus.Degraded;
    }
}
