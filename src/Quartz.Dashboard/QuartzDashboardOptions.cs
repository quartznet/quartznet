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

using Quartz.Configuration;

namespace Quartz;

/// <summary>
/// How the dashboard is served and what it is allowed to do.
/// </summary>
/// <remarks>
/// The dashboard renders the schedulers in its own process, through the <c>IQuartzApiClient</c>
/// registered in the container. <see cref="AttachStore" /> is the one thing here that adds to that set:
/// it points the dashboard at a database and every scheduler in it becomes a window.
/// </remarks>
public sealed class QuartzDashboardOptions
{
    internal const string DefaultDashboardPath = "/quartz";

    private readonly List<AttachedStoreDescriptor> attachedStores = [];

    /// <summary>
    /// The databases this dashboard has been pointed at, in the order they were attached.
    /// </summary>
    internal IReadOnlyList<AttachedStoreDescriptor> AttachedStores => attachedStores;

    /// <summary>
    /// Points the dashboard at a database, so that every scheduler in it is shown as a window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing is asked of the processes that run those schedulers: no port towards them, no plugin in
    /// them, no change to them at all. The dashboard discovers the <c>SCHED_NAME</c> values the database
    /// holds and builds one never-started scheduler over the same store for each — a <em>window</em>,
    /// <see cref="SchedulerOrigin.Window" /> in the listing, spelled <c>prod/reporting</c> wherever a
    /// scheduler name is shown. This is the right answer for a cluster behind a load balancer, where
    /// dialing one node reaches an arbitrary one of them.
    /// </para>
    /// <para>
    /// <paramref name="store" /> is the same <c>IPersistentStoreBuilder</c> callback
    /// <c>UsePersistentStore</c> takes, and it has to be <em>the cluster's own</em>: the dialect, the
    /// table prefix, the serializer, and any <c>UseTriggerPersistenceDelegate</c> the nodes were given.
    /// A window reads the blobs the nodes wrote, so a serializer that does not match is a page that
    /// fails on the first trigger it cannot rebuild. Add <c>UseExecutionHistory()</c> when the cluster
    /// keeps its history in the database, which is what puts executions on the window's History page;
    /// without it a window has no history to show, because nothing it can read was written by a node.
    /// </para>
    /// <para>
    /// What a window can do is what the store is: jobs, triggers and calendars are read, added, paused,
    /// resumed, rescheduled, triggered and deleted, and whichever node picks the work up honours it.
    /// What it cannot do is anything that belongs to one process — starting, standing down, shutting
    /// down, interrupting a running job — and the pages hide those rather than offering a button that
    /// would act on a scheduler this process built and never runs.
    /// </para>
    /// <para>
    /// A scheduler name the database holds that this process already has a scheduler under is refused,
    /// naming both, and the rest of the database is shown as usual.
    /// </para>
    /// </remarks>
    /// <param name="target">
    /// The name this database is known by, which is the first half of every window's identity. It may
    /// not contain <c>/</c>, which separates it from the scheduler's name, or <c>+</c>, which joins the
    /// members of a cluster's target.
    /// </param>
    /// <param name="store">How to reach the database — the cluster's own store configuration.</param>
    /// <param name="configure">How often the database is asked again which schedulers are in it.</param>
    /// <returns>The same options, so calls can be chained.</returns>
    /// <exception cref="ArgumentException"><paramref name="target" /> is empty or contains <c>/</c> or <c>+</c>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="store" /> is null.</exception>
    /// <exception cref="InvalidOperationException">A store is already attached under that name.</exception>
    public QuartzDashboardOptions AttachStore(
        string target,
        Action<IPersistentStoreBuilder> store,
        Action<AttachStoreOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(store);

        if (SchedulerTargets.Problem(target) is { } problem)
        {
            throw new ArgumentException(problem, nameof(target));
        }

        foreach (AttachedStoreDescriptor existing in attachedStores)
        {
            if (string.Equals(existing.Target, target, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"A store is already attached as '{target}'. The name is half of every window's identity, so "
                    + "two databases under one name would give two schedulers one spelling; attach the second one "
                    + "under a name of its own.");
            }
        }

        AttachStoreOptions options = new();
        configure?.Invoke(options);

        attachedStores.Add(new AttachedStoreDescriptor(target, store, options.RediscoveryInterval));
        return this;
    }

    /// <summary>
    /// How agents are accepted, or <see langword="null" /> when <see cref="AcceptAgents" /> was never
    /// called and no agent hub is mapped.
    /// </summary>
    internal DashboardAgentHubOptions? Agents { get; private set; }

    /// <summary>
    /// Accepts schedulers that dial out to this dashboard from other processes, through the agent hub
    /// <c>MapQuartzDashboard</c> then maps at <c>{DashboardPath}/agents</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An agent is a worker with <c>UseDashboardAgent</c> from <c>Quartz.Dashboard.Agent</c>: it opens one
    /// outbound connection to this dashboard and keeps it open, and the dashboard lists its scheduler as
    /// <see cref="SchedulerOrigin.Agent" /> under <c>{target}/{name}</c>, with every page, every action,
    /// the history and the live events carried over that connection. Nothing is dialled towards the
    /// worker, which is what makes it the way to front a scheduler across a trust boundary or behind a
    /// network with no inbound port.
    /// </para>
    /// <para>
    /// The hub authenticates agents on its own: a bearer token from <see cref="DashboardAgentHubOptions.Tokens" />,
    /// the host's authentication through <see cref="DashboardAgentHubOptions.AuthorizationPolicy" />, or
    /// both. The <c>RequireAuthorization</c> an application puts on what <c>MapQuartzDashboard</c> returns
    /// does not reach it — humans and machines authenticate differently — and a hub with neither refuses
    /// to start. The dashboard is single-instance while it accepts agents: the connections and the
    /// answers in flight are in this process's memory, and a SignalR backplane does not carry them.
    /// </para>
    /// </remarks>
    /// <param name="configure">The tokens, the policy, the heartbeat and the limits.</param>
    /// <returns>The same options, so calls can be chained.</returns>
    public QuartzDashboardOptions AcceptAgents(Action<DashboardAgentHubOptions>? configure = null)
    {
        Agents ??= new DashboardAgentHubOptions();
        configure?.Invoke(Agents);
        return this;
    }

    /// <summary>
    /// The base path the dashboard UI is served from. Defaults to "/quartz".
    /// A custom value is honored when the dashboard hosts its own Blazor root
    /// (the parameterless <c>MapQuartzDashboard()</c> overload). When integrating into an
    /// existing Blazor application the dashboard page routes are fixed at "/quartz".
    /// </summary>
    /// <remarks>
    /// <c>MapQuartzDashboard(pattern)</c> says the same thing where the endpoints are mapped, which is
    /// where the rest of an application's routes are written, and a pattern given there wins over this.
    /// </remarks>
    public string DashboardPath { get; set; } = DefaultDashboardPath;

    /// <summary>
    /// Where the "Back to …" link at the top of the dashboard's sidebar goes: a path in this application, such as
    /// <c>/admin</c>, under the request's path base as <see cref="DashboardPath" /> is, or an absolute <c>http</c> or
    /// <c>https</c> URL. <see langword="null" />, the default, shows no link. Added in 4.10.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a dashboard mounted inside an existing admin application, which a visitor opened from that application's
    /// menu. Anything else is refused at startup, naming the value: a relative path, <c>//host</c>, any other scheme,
    /// and a value with whitespace or a control character in it.
    /// </para>
    /// <para>
    /// The link is in the dashboard's own sidebar, so it is drawn when the dashboard owns its Blazor root (the
    /// <c>MapQuartzDashboard()</c> overloads without a components builder). Integrated into an application's own
    /// Blazor root, the dashboard's pages are under the application's layout, which is the way back there.
    /// </para>
    /// </remarks>
    public string? ApplicationPath { get; set; }

    /// <summary>
    /// The application the dashboard is part of, as its visitors know it: the link
    /// <see cref="ApplicationPath" /> draws reads "Back to <c>ApplicationName</c>", and every tab title ends with it,
    /// <c>Jobs · Quartz.NET · Fueling admin</c>. <see langword="null" />, the default, says "Back to application" and
    /// leaves it out of the titles. Added in 4.10.
    /// </summary>
    public string? ApplicationName { get; set; }

    /// <summary>
    /// The authorization policy the dashboard's pages, hub, circuit and assets are held to. Null — the
    /// default — applies none of its own, so what guards the dashboard is whatever the application's
    /// pipeline already does.
    /// </summary>
    /// <remarks>
    /// Inside an application's own Blazor app the circuit and the framework's files are the application's. Its router opens
    /// the pages there without a request, so each page asks for itself, as whoever the application's default scheme signed
    /// in: a policy that needs the <c>HttpContext</c>, or another scheme, refuses.
    /// <para>
    /// From 4.11 it is asked again when the visitor of an open circuit changes, as the application's
    /// <c>AuthenticationStateProvider</c> reports it. The dashboard's own pages keep the answer their request was given for
    /// as long as the visitor stays the same.
    /// </para>
    /// </remarks>
    public string? AuthorizationPolicy { get; set; }

    /// <summary>
    /// The authorization policy each scheduler is held to, evaluated against a
    /// <see cref="SchedulerResource" /> carrying that scheduler's name. Null — the default — leaves the
    /// dashboard as it was: whoever passes <see cref="AuthorizationPolicy" /> sees every scheduler in the
    /// process.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it and the scheduler picker offers only the schedulers the visitor passes for, a page opened on
    /// one they do not says so without reading anything, and the live-events hub refuses to subscribe them
    /// to it. The policies compose: <see cref="AuthorizationPolicy" /> decides who reaches the
    /// dashboard at all, this one decides which schedulers they see once they are in,
    /// <see cref="OperationAuthorizationPolicy" /> what they may do there, and <see cref="ReadOnly" /> still
    /// bounds what anyone may change.
    /// </para>
    /// <para>
    /// It is the same policy and the same resource the HTTP API's
    /// <c>QuartzHttpApiOptions.SchedulerAuthorizationPolicy</c> evaluates, so one
    /// <c>AuthorizationHandler&lt;TRequirement, SchedulerResource&gt;</c> answers for both surfaces.
    /// </para>
    /// </remarks>
    public string? SchedulerAuthorizationPolicy { get; set; }

    /// <summary>
    /// The authorization policy each operation is held to, evaluated against a
    /// <see cref="SchedulerResource" /> carrying the scheduler, the operation and the operator role it
    /// needs. Null — the default — leaves the dashboard as it was: whoever reaches a scheduler may do
    /// everything <see cref="ReadOnly" /> allows. Added in 4.8.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Name a policy built with <c>RequireSchedulerRoles(…)</c> and a visitor sees the controls their role
    /// allows and no others: a viewer reads, an operator also pauses, resumes, triggers and interrupts, an
    /// administrator also adds, edits, deletes and shuts down. The operations are the HTTP API's, at the
    /// levels its route table gives them, and triggering a job with job data needs
    /// <see cref="SchedulerAccess.Administer" />.
    /// </para>
    /// <para>
    /// Enforced by the client, as <see cref="ReadOnly" /> is, before anything reaches the scheduler: a
    /// refused call raises <see cref="UnauthorizedAccessException" />, which the page shows as a toast and
    /// the Action Log records as refused, and the application's log as event <c>9118</c>. Reads need
    /// <see cref="SchedulerAccess.View" />, asked with a null <see cref="SchedulerResource.Operation" />: the
    /// picker lists the schedulers a visitor may view, and the live-events hub refuses the others.
    /// </para>
    /// <para>
    /// <see cref="ReadOnly" /> stays the ceiling. A scheduler behind an agent is further bounded by the
    /// agent's own <c>MaxAccess</c>, and one behind an HTTP target by the target's own policy, which sees the
    /// dashboard's credential rather than the visitor's.
    /// </para>
    /// </remarks>
    public string? OperationAuthorizationPolicy { get; set; }

    /// <summary>
    /// Hides every mutating action — pause, resume, trigger now, reschedule, unschedule, delete — so the
    /// dashboard is a view of the schedulers rather than a way to drive them.
    /// </summary>
    /// <remarks>
    /// Enforced by the client rather than by the pages alone: a mutation refused here is refused
    /// wherever it is called from, so hiding a button is not what makes it safe. It is the ceiling over
    /// <see cref="OperationAuthorizationPolicy" />: an administrator of a read-only dashboard reads.
    /// </remarks>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Which job types a call through the dashboard's <c>IQuartzApiClient</c> may name. Null — the
    /// default — allows every one, which is what every earlier release did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the narrowing for the thing <c>SECURITY.md</c> says is not a vulnerability: a visitor who
    /// passes authorization can add or schedule a job of any type that implements <see cref="IJob" />,
    /// and <c>Quartz.Jobs</c>' <c>NativeJob</c> implements it and starts the executable its job data
    /// names. Where <see cref="ReadOnly" /> refuses every mutation, this refuses one kind of them.
    /// </para>
    /// <para>
    /// The predicate is given the job type <em>name</em>, as it was written, and nothing resolves it
    /// first — the dashboard stores a job type name unresolved for the same reason the HTTP API does, so
    /// that a name arriving from outside never makes this process probe its assemblies. Match on the
    /// string, and remember that one type has more than one spelling: <c>Acme.Jobs.Nightly, Acme.Jobs</c>
    /// and the same name carrying <c>Version</c>, <c>Culture</c> and <c>PublicKeyToken</c> are both it.
    /// </para>
    /// <para>
    /// A refused name raises <see cref="UnauthorizedAccessException" />, the way a scheduler the visitor
    /// fails <see cref="SchedulerAuthorizationPolicy" /> for does. Enforced by the client rather than by
    /// the pages, so it holds wherever the call is made from. It says nothing about the HTTP API, which
    /// is mapped and configured separately: <c>QuartzHttpApiOptions.IsJobTypeAllowed</c> is the same
    /// setting for that surface.
    /// </para>
    /// </remarks>
    public Func<string, bool>? IsJobTypeAllowed { get; set; }

    /// <summary>
    /// The job data keys whose values the dashboard never shows, as patterns: <c>*</c> stands for any text,
    /// <c>?</c> for one character, and case is ignored. Empty by default, which shows every value. Added in 4.11.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>*password*</c> hides <c>DbPassword</c>; <c>password</c> hides that key alone, and <c>*</c> hides them all.
    /// A value is drawn as <c>••••••</c> with its type, for every visitor whatever their role, and is not sent to
    /// the browser. A visitor who may change job data can replace or remove it without seeing it, and saving
    /// anything else keeps it. In a run's recorded input, a JSON property whose name matches is hidden.
    /// </para>
    /// <para>
    /// It hides job data and nothing else: a value a job writes to its log, its summary or an exception message is
    /// shown. The keys Quartz sets itself, which start with <c>QRTZ_</c>, are always shown.
    /// </para>
    /// <para>
    /// It says nothing about the HTTP API, which has the same setting, <c>QuartzHttpApiOptions.MaskedJobDataKeys</c>.
    /// </para>
    /// </remarks>
    public List<string> MaskedJobDataKeys { get; } = [];

    /// <summary>
    /// How often the dashboard asks the targets that front schedulers of one name whether they are nodes
    /// of one cluster, and merges the ones that are into one row. Defaults to one minute;
    /// <see langword="null" /> never merges.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two or more targets — HTTP targets with <c>HttpClientOptions.Target</c>, or agents — whose
    /// schedulers share a name, run on a clustered persistent store, and see at least one node in common
    /// are one cluster, listed as <c>a+b+c/QuartzScheduler</c> with <see cref="SchedulerOrigin.Cluster" />.
    /// A target that has never answered is never merged. Membership is sticky: a member that stops
    /// answering stays in its cluster as an unreachable node, and leaves only when it answers with nodes
    /// the cluster does not have, or when its target is removed. So the key changes on a topology change
    /// only, and a remembered selection survives a node going down.
    /// </para>
    /// <para>
    /// The first pass runs when the host has started, and one runs whenever a target is added or
    /// removed; this is the interval between the rest. It is also how long a dead preferred member can
    /// stay preferred: the cluster forwards what the store is to the member that answered first in the
    /// last pass, and re-elects it each pass.
    /// </para>
    /// </remarks>
    public TimeSpan? ClusterDetectionInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How far back the execution history keeps executions and misfires, when changed from its default of
    /// 24 hours: it then replaces <see cref="ExecutionHistoryOptions.Retention" />. At its default it replaces
    /// nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The history's bounds are <see cref="ExecutionHistoryOptions" />, which
    /// <c>AddQuartzExecutionHistory(configure)</c> sets and the recorder, every history store and the HTTP API
    /// read. Adding the dashboard leaves them as the application configured them. A value other than the
    /// default wins over the application's, whatever the order of the two registrations, so a deployment that
    /// sizes its history from the dashboard's configuration still can.
    /// </para>
    /// <para>
    /// The default is <see cref="ExecutionHistoryOptions.Retention" />'s own, and it is not necessarily what the
    /// history keeps: read <see cref="ExecutionHistoryOptions" /> for that.
    /// </para>
    /// <para>
    /// A window onto an attached store writes and sweeps nothing, so it applies only a retention this process
    /// stated: this, changed from its default, or one set through <c>AddQuartzExecutionHistory(configure)</c>.
    /// Without either it shows every row the nodes keep. Its history store refuses writes, so this process
    /// never sweeps the nodes' rows by either.
    /// </para>
    /// </remarks>
    public TimeSpan HistoryRetention { get; set; } = ExecutionHistoryDefaults.Retention;

    /// <summary>
    /// How many executions and how many misfires the execution history keeps per scheduler, oldest dropped
    /// first, when changed from its default of 2000: it then replaces
    /// <see cref="ExecutionHistoryOptions.MaxEntriesPerScheduler" />. At its default it replaces nothing.
    /// </summary>
    /// <remarks>
    /// It works as <see cref="HistoryRetention" /> does.
    /// </remarks>
    public int HistoryMaxEntriesPerScheduler { get; set; } = ExecutionHistoryDefaults.MaxEntriesPerScheduler;

    /// <summary>
    /// <see cref="HistoryRetention" /> when it replaces the history's retention, or <see langword="null" /> at its
    /// default.
    /// </summary>
    /// <remarks>
    /// "Not its default" rather than "set", because a setter cannot tell an application's choice from
    /// configuration binding: the binder writes every property back with the value its getter returned,
    /// whether or not the configuration has a key for it.
    /// </remarks>
    internal TimeSpan? HistoryRetentionOverride =>
        HistoryRetention == ExecutionHistoryDefaults.Retention ? null : HistoryRetention;

    /// <summary>
    /// <see cref="HistoryMaxEntriesPerScheduler" /> when it replaces the history's count bound, or
    /// <see langword="null" /> at its default, for the reason <see cref="HistoryRetentionOverride" /> gives.
    /// </summary>
    internal int? HistoryMaxEntriesPerSchedulerOverride =>
        HistoryMaxEntriesPerScheduler == ExecutionHistoryDefaults.MaxEntriesPerScheduler ? null : HistoryMaxEntriesPerScheduler;

    /// <summary>
    /// Where the two history settings take their defaults, so they cannot drift from the bounds the history has
    /// without them.
    /// </summary>
    private static readonly ExecutionHistoryOptions ExecutionHistoryDefaults = new();

    /// <summary>
    /// <see cref="DashboardPath"/> normalized to a rooted path without a trailing slash,
    /// falling back to <see cref="DefaultDashboardPath"/> when unset or empty.
    /// </summary>
    internal string TrimmedDashboardPath => DashboardPathCache.Trimmed;

    /// <summary>
    /// Whether <see cref="DashboardPath"/> differs from the compile-time default "/quartz".
    /// A custom path implies the standalone hosting mode because it is rejected when
    /// integrating with an existing Blazor application.
    /// </summary>
    internal bool HasCustomDashboardPath => DashboardPathCache.HasCustom;

    /// <summary>
    /// <see cref="TrimmedDashboardPath"/> in its percent-encoded form, as browsers emit it in
    /// request URIs and the &lt;base href&gt;. Server-side route patterns keep the raw form
    /// (route matching compares decoded values); client-side URI comparisons need this one.
    /// </summary>
    internal string EscapedDashboardPath => DashboardPathCache.Escaped;

    private DerivedDashboardPath? dashboardPathCache;

    /// <summary>
    /// Values derived from <see cref="DashboardPath"/>, computed once and reused — they are read
    /// on Blazor render hot paths (links, route matching) while the option itself only changes
    /// during startup configuration. Held behind a single reference so a concurrent reader always
    /// observes a fully-populated instance (reference reads/writes are atomic) even if the option
    /// is mutated mid-render.
    /// </summary>
    private DerivedDashboardPath DashboardPathCache
    {
        get
        {
            string source = DashboardPath;
            DerivedDashboardPath? cache = dashboardPathCache;
            if (cache is null || !string.Equals(cache.Source, source, StringComparison.Ordinal))
            {
                string trimmed = DefaultDashboardPath;
                if (!string.IsNullOrWhiteSpace(source))
                {
                    string candidate = source.Trim().Trim('/');
                    if (candidate.Length > 0)
                    {
                        trimmed = "/" + candidate;
                    }
                }

                string escaped = new Uri("http://localhost" + trimmed).AbsolutePath;
                bool hasCustom = !string.Equals(trimmed, DefaultDashboardPath, StringComparison.OrdinalIgnoreCase);
                cache = new DerivedDashboardPath(source, trimmed, escaped, hasCustom);
                dashboardPathCache = cache;
            }

            return cache;
        }
    }

    private sealed record DerivedDashboardPath(string Source, string Trimmed, string Escaped, bool HasCustom);
}
