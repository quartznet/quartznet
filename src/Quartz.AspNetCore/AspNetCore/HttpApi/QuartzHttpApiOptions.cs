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

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.AspNetCore;
using Quartz.AspNetCore.HttpApi.Util;
using Quartz.Util;

namespace Quartz;

/// <summary>
/// How the HTTP API is served.
/// </summary>
/// <remarks>
/// There is one set of these per process, not one per scheduler. The API serves every scheduler in the
/// container through one set of endpoints — a request names the scheduler it is for — so what is
/// configured here describes the endpoints rather than any scheduler. That is why there is no
/// <c>IQuartzBuilder</c> registration: calling <c>services.AddQuartzHttpApi(configure)</c> twice configures
/// the same options twice, and the last callback registered wins for any setting both of them touch.
/// </remarks>
public sealed class QuartzHttpApiOptions
{
    internal const string DefaultApiPath = "/quartz-api";

    /// <summary>
    /// The path the API is served under. It is a property of the process, not of a scheduler: every
    /// scheduler is reached under this one path.
    /// </summary>
    /// <remarks>
    /// <c>MapQuartzHttpApi(pattern)</c> says the same thing where the endpoints are mapped, which is
    /// where the rest of an application's routes are written, and a pattern given there wins over this.
    /// </remarks>
    public string ApiPath { get; set; } = DefaultApiPath;

    /// <summary>
    /// Whether a failure's stack trace is included in the problem details returned to the caller.
    /// </summary>
    /// <remarks>
    /// It also puts the real message of a <c>500</c> back in the response body. Both are things to read
    /// while developing and neither is something to ship: a fault's message routinely names the server,
    /// the database, the login or the constraint that produced it.
    /// </remarks>
    public bool IncludeStackTraceInProblemDetails { get; set; }

    /// <summary>
    /// Whether the API serves reads only. <see langword="false" /> by default, which is what every
    /// earlier release did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it and every route that changes something answers <c>403</c> with problem details saying the
    /// API is read-only, before the handler runs and therefore before a body is read or a scheduler is
    /// looked up. It is the whole mutating surface in one switch: an operator serving a dashboard or a
    /// monitoring tool out of a production process wants the reads and none of the writes, and getting
    /// that from route-level authorization means naming thirty-odd routes and keeping the list current.
    /// </para>
    /// <para>
    /// What counts as mutating is a property of the route rather than of its verb. The two bulk fetches —
    /// <c>POST …/jobs/fetch</c> and <c>POST …/triggers/fetch</c> — are reads that take a body of keys, so
    /// they are served; everything else that is not a <c>GET</c> is refused. Pausing, resuming,
    /// interrupting and resetting a trigger from its error state all count: each of them changes what the
    /// scheduler will do next.
    /// </para>
    /// <para>
    /// It is a bound on this API and on nothing else. The scheduler in the process goes on firing jobs,
    /// and a dashboard mapped beside it has its own <c>QuartzDashboardOptions.ReadOnly</c> — neither
    /// setting binds the other surface.
    /// </para>
    /// </remarks>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// The most items one paged request may return: 1000 by default, and <c>0</c> for no limit.
    /// A <c>take</c> naming a number above it is a <c>400</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A page size is the only thing on this API a caller can use to make the server do arbitrary work,
    /// and until 4.0.0-beta.1 nothing bounded it: one request could materialize every trigger in the
    /// store while the bulk key fetch next door refused 1001 keys. The default is that same 1000.
    /// </para>
    /// <para>
    /// <c>?take=all</c> is bounded by this rather than refused by it. It does not name a number — it says
    /// "as many as you will give me" — so it is answered with this many, and <c>hasMore</c> says whether
    /// that was all of them. A listing whose matches fit under the cap therefore answers exactly as it
    /// would with no cap at all, which is what keeps the 3.x-compatible listings
    /// (<c>GetJobKeys</c> and its neighbours) working through <c>HttpScheduler</c>: they ask for
    /// everything whether the answer is three rows or three million.
    /// </para>
    /// <para>
    /// Set it to <c>0</c> where an export or a migration really has to take everything in one call, and
    /// put the API behind something that says who may.
    /// </para>
    /// </remarks>
    public int MaxPageSize { get; set; } = DefaultMaxPageSize;

    /// <summary>
    /// The default <see cref="MaxPageSize" />, which is <c>EndpointHelper.MaxKeysToFetch</c>: one request
    /// asking for a thousand things is one limit, whichever endpoint it asks on.
    /// </summary>
    internal const int DefaultMaxPageSize = 1000;

    /// <summary>
    /// The authorization policy every route that names a scheduler is held to, evaluated against a
    /// <see cref="SchedulerResource" /> carrying that name. Null — the default — leaves the API as it was:
    /// whatever <c>RequireAuthorization(…)</c> the application put on the mapped group, applied uniformly
    /// to every scheduler.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it and each request is checked with
    /// <c>IAuthorizationService.AuthorizeAsync(user, new SchedulerResource(name), policy)</c> before the
    /// scheduler is looked up, so a caller who fails cannot tell "no such scheduler" from "not yours": a
    /// refusal is <c>403</c> with problem details, and a <c>404</c> only ever answers a scheduler the
    /// caller was allowed to ask about. The scheduler listing is filtered the same way.
    /// </para>
    /// <para>
    /// The check is authorization, never authentication: an anonymous caller gets whatever the policy
    /// says, which is a <c>403</c> when the policy refuses. Put <c>RequireAuthorization()</c> on the
    /// mapped group as well to have an anonymous caller challenged with a <c>401</c> first.
    /// </para>
    /// </remarks>
    public string? SchedulerAuthorizationPolicy { get; set; }

    /// <summary>
    /// The authorization policy every operation is held to, evaluated against a
    /// <see cref="SchedulerResource" /> carrying the scheduler's name, the operation's name and the
    /// operator role it needs. Null — the default — leaves the API as it was: whoever reaches a route may
    /// call it. Added in 4.8.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Name a policy built with <c>RequireSchedulerRoles(…)</c> and each route needs the role the route
    /// table gives it: <see cref="SchedulerAccess.View" /> for every read,
    /// <see cref="SchedulerAccess.Operate" /> for pausing, resuming, triggering and interrupting,
    /// <see cref="SchedulerAccess.Administer" /> for adding, deleting, rescheduling and shutting down. A
    /// refusal is <c>403</c> with problem details naming the operation and the level, logged as event
    /// <c>9009</c>.
    /// </para>
    /// <para>
    /// The check runs after <see cref="SchedulerAuthorizationPolicy" />'s, before <see cref="ReadOnly" />'s
    /// and before the handler, so no body is read for a refused call. <c>trigger</c> is asked again at
    /// <see cref="SchedulerAccess.Administer" /> once its body is read and carries job data. The scheduler
    /// listing is filtered to the schedulers the caller may view.
    /// </para>
    /// <para>
    /// The two policies compose: <see cref="SchedulerAuthorizationPolicy" /> decides which schedulers a
    /// caller may reach, this one what they may do there, and <see cref="ReadOnly" /> stays the ceiling
    /// for everybody.
    /// </para>
    /// </remarks>
    public string? OperationAuthorizationPolicy { get; set; }

    /// <summary>
    /// Which job types a request may name. Null — the default — allows every one, which is what every
    /// earlier release did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the narrowing for the thing <c>SECURITY.md</c> says is not a vulnerability: a caller who
    /// passes authorization can schedule any type that implements <see cref="IJob" />, and
    /// <c>Quartz.Jobs</c>' <c>NativeJob</c> implements it and starts the executable its job data names.
    /// An operator who knows which jobs their deployment schedules can say so here, and the surface stops
    /// being "any <see cref="IJob" /> on the probing path".
    /// </para>
    /// <para>
    /// The predicate is given the job type <em>name</em>, exactly as the request spelled it. Nothing
    /// resolves it first, and that is the point: a name arriving over HTTP is data until the side that
    /// runs the job loads it, and resolving one here to compare types would be the assembly probe this
    /// API exists not to make. So match on the string — a set of names, a namespace prefix — and allow
    /// for the fact that one type has more than one spelling: <c>Acme.Jobs.Nightly, Acme.Jobs</c> and the
    /// same name with <c>Version</c>, <c>Culture</c> and <c>PublicKeyToken</c> after it are both it. A
    /// predicate matching a bare <c>StartsWith</c> on the namespace covers every spelling at once.
    /// </para>
    /// <para>
    /// A refused name is <c>403</c> with problem details naming the type the request asked for and
    /// nothing else — it is the caller's own input, so it gives nothing away. The refusal is per request
    /// rather than per job, so <c>triggers/schedule-multiple</c> stores none of its batch when one job in
    /// it names a type that is not allowed.
    /// </para>
    /// <para>
    /// It is one predicate for the process, like everything else here, so it cannot say that one
    /// scheduler may run a type another may not; the request's scheduler name is not passed to it. The
    /// dashboard's <c>QuartzDashboardOptions.IsJobTypeAllowed</c> is the same setting for that surface,
    /// and the two are configured separately because a deployment can map one of them and not the other.
    /// </para>
    /// </remarks>
    public Func<string, bool>? IsJobTypeAllowed { get; set; }

    /// <summary>
    /// The job data keys whose values only a caller who may change job data is given, as patterns: <c>*</c> stands
    /// for any text, <c>?</c> for one character, and case is ignored. Empty by default, which gives every caller
    /// every value. Added in 4.11.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>*password*</c> hides <c>DbPassword</c>; <c>password</c> hides that key alone, and <c>*</c> hides them all.
    /// The answer has <c>••••••</c> in the value's place, in a job, a trigger and a run's recorded input, where a
    /// JSON property whose name matches is hidden.
    /// </para>
    /// <para>
    /// A caller gets the value when <see cref="OperationAuthorizationPolicy" /> allows them
    /// <see cref="SchedulerAccess.Administer" /> on the scheduler and <see cref="ReadOnly" /> is off. Without that
    /// policy every caller counts as an administrator, so the setting then hides values only from a read-only API.
    /// The policy is asked with the read's own <see cref="SchedulerResource.Operation" />, and a no is not a refusal:
    /// the answer is served masked and nothing is logged.
    /// </para>
    /// <para>
    /// It hides job data and nothing else: a value a job writes to its log, its summary or an exception message is
    /// answered, and so is the scheduler context. The keys Quartz sets itself, which start with <c>QRTZ_</c>, are
    /// always answered.
    /// </para>
    /// <para>
    /// It says nothing about the dashboard, which has the same setting,
    /// <c>QuartzDashboardOptions.MaskedJobDataKeys</c>.
    /// </para>
    /// </remarks>
    public List<string> MaskedJobDataKeys { get; } = [];

    /// <summary>
    /// How long <c>GET {ApiPath}/schedulers/{name}/events</c> may say nothing before it emits a
    /// <c>Heartbeat</c> frame. Fifteen seconds by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A heartbeat is what keeps a stream that has nothing to report alive, and it is a setting rather
    /// than a constant because the thing it has to stay under is not Quartz's: a reverse proxy closes an
    /// idle connection after its own read timeout — nginx's <c>proxy_read_timeout</c> is 60 seconds,
    /// Azure's front doors 90, and a deployment is free to configure less. Set this below whatever sits
    /// between the API and its readers, and a stream that would have been cut every minute stays open.
    /// </para>
    /// <para>
    /// It bounds silence rather than spacing the frames: a scheduler that is producing events sends no
    /// heartbeats at all, and the interval starts again after each frame. One goes out when the stream
    /// opens whatever this says, because a response's headers are not sent until its body is written.
    /// </para>
    /// </remarks>
    public TimeSpan EventStreamHeartbeatInterval { get; set; } = SchedulerEventStream.DefaultHeartbeatInterval;

    /// <summary>
    /// The origins a browser may call the API from, as <c>scheme://host[:port]</c> — <c>https://ops.example.com</c>.
    /// Empty, the default, checks nothing. Added in 4.9.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When it lists any, a request whose <c>Origin</c> header is present and not listed is refused with
    /// <c>403</c> problem details, before anything else the endpoint does. A request with no <c>Origin</c> —
    /// a script, a pipeline, <c>HttpScheduler</c> — is never affected, and neither is a same-origin page's
    /// <c>GET</c>, which a browser sends without one; list the API's own origin when a page of it posts.
    /// </para>
    /// <para>
    /// It is for an API authenticated by something a browser sends on its own, a cookie above all. Routes such
    /// as <c>POST …/shutdown</c> take no body, so a plain HTML form on any page the operator visits reaches
    /// them without a CORS preflight, carrying the cookie wherever it is <c>SameSite=None</c> or the page is
    /// on a sibling of the API's site. A bearer token or an API key header is not sent that way; listing the
    /// origins is the defence for an API that cannot use one. Opt-in, because refusing <c>Origin</c> by
    /// default would break the single-page applications and CORS callers that use the API today.
    /// </para>
    /// </remarks>
    public List<string> AllowedOrigins { get; } = [];

    internal string TrimmedApiPath => ApiPath.TrimEnd('/');

    /// <summary>
    /// Whether a value is usable as the path the API is served under.
    /// </summary>
    /// <remarks>
    /// Shared with <c>MapQuartzHttpApi(pattern)</c>, so a pattern given at the map site is held to the
    /// same rule as one configured at registration — the options validator has already run by then.
    /// </remarks>
    internal static bool IsRoutableApiPath(string? path) => !string.IsNullOrWhiteSpace(path) && path.StartsWith('/');
}

/// <summary>
/// Validates <see cref="QuartzHttpApiOptions"/>.
/// </summary>
/// <remarks>
/// An <see cref="IValidateOptions{TOptions}"/> rather than an <c>AddOptions().Validate(lambda)</c>, so
/// every Quartz configuration mistake produces one exception type from one place — see the core
/// validators in <c>Quartz.Configuration</c>.
/// </remarks>
internal sealed class QuartzHttpApiOptionsValidator : IValidateOptions<QuartzHttpApiOptions>
{
    private readonly IServiceProviderIsService? registrations;

    /// <param name="registrations">
    /// What the container has, used to catch a per-scheduler policy with nothing to evaluate it. The
    /// default DI container supplies this; a third-party one that does not leaves the check unmade, which
    /// is why the parameter has a default rather than being required.
    /// </param>
    public QuartzHttpApiOptionsValidator(IServiceProviderIsService? registrations = null)
    {
        this.registrations = registrations;
    }

    public ValidateOptionsResult Validate(string? name, QuartzHttpApiOptions options)
    {
        if (!QuartzHttpApiOptions.IsRoutableApiPath(options.ApiPath))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(QuartzHttpApiOptions.ApiPath)} is required and must start with '/', was '{options.ApiPath}'.");
        }

        if (options.MaxPageSize < 0)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(QuartzHttpApiOptions.MaxPageSize)} must not be negative, was {options.MaxPageSize}. Use 0 to leave paged requests unbounded.");
        }

        if (options.EventStreamHeartbeatInterval <= TimeSpan.Zero)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(QuartzHttpApiOptions.EventStreamHeartbeatInterval)} must be positive, was "
                + $"{options.EventStreamHeartbeatInterval}: zero or less is a stream that sends heartbeats "
                + "continuously and never gets as far as an event.");
        }

        if (options.EventStreamHeartbeatInterval > TimerLimits.MaxDelay)
        {
            return ValidateOptionsResult.Fail(TimerLimits.TooLong(
                nameof(QuartzHttpApiOptions.EventStreamHeartbeatInterval),
                options.EventStreamHeartbeatInterval,
                TimerLimits.MaxDelay,
                "The event route waits it out between frames, and a wait longer than this is refused by the "
                + "timer rather than by the route - which would fail the request rather than the startup."));
        }

        foreach (string origin in options.AllowedOrigins)
        {
            if (QuartzRequestGuard.Problem(origin) is { } problem)
            {
                return ValidateOptionsResult.Fail($"{nameof(QuartzHttpApiOptions.AllowedOrigins)}: {problem}");
            }
        }

        if (!JobDataMask.AreValid(options.MaskedJobDataKeys))
        {
            return ValidateOptionsResult.Fail($"{nameof(QuartzHttpApiOptions.MaskedJobDataKeys)} has a blank pattern, which hides nothing");
        }

        // A policy name with no IAuthorizationService behind it is a security setting that silently does
        // nothing, which is worse than one that is missing: say so at startup rather than at the first
        // request that would have been refused.
        if (!string.IsNullOrWhiteSpace(options.SchedulerAuthorizationPolicy)
            && registrations?.IsService(typeof(IAuthorizationService)) == false)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(QuartzHttpApiOptions.SchedulerAuthorizationPolicy)} is '{options.SchedulerAuthorizationPolicy}', "
                + "but the container has no authorization services to evaluate it with - call services.AddAuthorization() and register that policy.");
        }

        if (!string.IsNullOrWhiteSpace(options.OperationAuthorizationPolicy)
            && registrations?.IsService(typeof(IAuthorizationService)) == false)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(QuartzHttpApiOptions.OperationAuthorizationPolicy)} is '{options.OperationAuthorizationPolicy}', "
                + "but the container has no authorization services to evaluate it with - call services.AddAuthorization() and register that policy.");
        }

        return ValidateOptionsResult.Success;
    }
}