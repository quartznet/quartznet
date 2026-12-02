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

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using Quartz.HttpApiContract;

namespace Quartz.AspNetCore.HttpApi.Util;

/// <summary>
/// The HTTP API's half of the application's audit (#4505): a mutating request is handed to every
/// <see cref="IOperatorActionAuditor" /> before its scheduler is looked up, and told how it ended once it has been
/// answered.
/// </summary>
/// <remarks>
/// <para>
/// Three steps, in the request's order. A handler says what its body names — the keys of a set, who the run or the
/// pause is recorded as asked for by, whether a run carries job data — through <see cref="Describe(HttpContext, IOperatorActionSubject)" />
/// before it calls an execute helper. <see cref="EndpointHelper.ExecuteWithResolution" /> asks <see cref="Authorize" />,
/// which a refusal answers with the <c>403</c> a role refusal is, with the auditor's reason. The wrapper every route
/// runs in calls <see cref="Record" /> once the answer is written, from its status code: on a token that is not the
/// request's, so a caller that went away is still recorded.
/// </para>
/// <para>
/// Route values supply the single keys, the calendar and the firing, and the query the group filter, so a route
/// whose body names nothing needs no call of its own. A requester an auditor names reaches the scheduler through
/// <see cref="RequesterOf" /> and <see cref="PauseOf" />, which the handler's lambda calls when it runs — after
/// <see cref="Authorize" />, which is what lets the requester resolved before the helper be replaced.
/// </para>
/// <para>
/// With no auditor registered every step returns at once: nothing is put on the request.
/// </para>
/// </remarks>
internal static class HttpOperatorAudit
{
    private static readonly object StateKey = new();

    /// <summary>Says which keys, and which calendar, the request's body names.</summary>
    public static void Describe(HttpContext context, IOperatorActionSubject body)
    {
        if (StateOf(context, create: true) is { } state)
        {
            state.Body = body;
        }
    }

    /// <summary>
    /// Says who the scheduler will record as having asked for the run, the backfill or the pause, why the pause is
    /// made, and whether a run carries job data, which needs <see cref="SchedulerAccess.Administer" />.
    /// </summary>
    public static void Describe(HttpContext context, string? requestedBy, string? reason = null, bool carriesJobData = false)
    {
        if (StateOf(context, create: true) is { } state)
        {
            state.RequestedBy = requestedBy;
            state.Reason = reason;
            state.CarriesJobData = carriesJobData;
        }
    }

    /// <summary>
    /// The requester the scheduler records: the one an auditor named, or <paramref name="requestedBy" />.
    /// </summary>
    public static string? RequesterOf(HttpContext context, string? requestedBy)
    {
        return StateOf(context, create: false)?.NamedRequester ?? requestedBy;
    }

    /// <summary>
    /// The pause the scheduler is asked to make: <paramref name="details" />, with the requester an auditor named.
    /// </summary>
    public static PauseDetails? PauseOf(HttpContext context, PauseDetails? details)
    {
        return ActionSubject.PauseFor(details, StateOf(context, create: false)?.NamedRequester);
    }

    /// <summary>
    /// Asks the auditors whether the request's change may go ahead, before the scheduler is looked up.
    /// </summary>
    /// <returns>
    /// The <c>403</c> a refusal is answered with, or <see langword="null" /> when the change may go ahead — and
    /// for a read, or with no auditor registered, without asking anything.
    /// </returns>
    public static async ValueTask<IResult?> Authorize(HttpContext context, string schedulerName)
    {
        if (OperatorAudit.Of(context.RequestServices) is not { } audit
            || context.GetEndpoint()?.Metadata.GetMetadata<WireRoute>() is not { Mutates: true } route)
        {
            return null;
        }

        State state = StateOf(context, create: true)!;
        if (state.Authorized is not null)
        {
            // One request is one action, however many times its handler reaches a scheduler.
            return null;
        }

        SchedulerRef key = TargetedRequest.Key(context, schedulerName);
        MutationAudit log = context.RequestServices.GetRequiredService<MutationAudit>();

        OperatorAction action = Subject(context, state).ToAction(
            OperatorChannel.HttpApi,
            context.User,
            route,
            SchedulerRoutes.RequiredAccess(route, state.CarriesJobData),
            key);

        AuditVerdict verdict = await audit.Authorize(context.RequestServices, action, log, context.RequestAborted).ConfigureAwait(false);
        if (!verdict.Allowed)
        {
            // The auditors were told of their own refusal; the Action Log and the application's log are told here.
            log.RefusedByAudit(context, route.Name, key.Key, verdict.Reason);
            return OperationAuthorization.Forbidden(route.Name, key.Key, verdict.Reason);
        }

        state.Authorized = verdict.Action;
        state.NamedRequester = verdict.NamedRequester;
        return null;
    }

    /// <summary>
    /// Tells the auditors that the operation policy refused the request's change at <paramref name="access" />,
    /// before anything else ran.
    /// </summary>
    public static ValueTask RecordRefusal(HttpContext context, WireRoute route, SchedulerRef key, SchedulerAccess access)
    {
        if (!route.Mutates || OperatorAudit.Of(context.RequestServices) is not { } audit)
        {
            return ValueTask.CompletedTask;
        }

        OperatorAction action = Subject(context, StateOf(context, create: false)).ToAction(OperatorChannel.HttpApi, context.User, route, access, key);
        MutationAudit log = context.RequestServices.GetRequiredService<MutationAudit>();
        return Ignore(audit.Record(context.RequestServices, action, new OperatorActionOutcome(OperatorActionResult.Refused) { Message = $"needs {access}" }, log));
    }

    /// <summary>
    /// Tells the auditors how the authorized change ended, once the answer has been written: done or not applied
    /// for a <c>2xx</c>, not applied for a <c>404</c>, refused for a <c>403</c>, and failed otherwise.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="exception">What the handler threw, or <see langword="null" />.</param>
    public static ValueTask Record(HttpContext context, Exception? exception)
    {
        if (OperatorAudit.Of(context.RequestServices) is not { } audit
            || StateOf(context, create: false) is not { Authorized: { } action, Recorded: false } state)
        {
            return ValueTask.CompletedTask;
        }

        state.Recorded = true;
        MutationAudit log = context.RequestServices.GetRequiredService<MutationAudit>();
        return Ignore(audit.Record(context.RequestServices, action, Outcome(context, exception), log));
    }

    /// <summary>How a request that reached the scheduler ended, from what it answered.</summary>
    internal static OperatorActionOutcome Outcome(HttpContext context, Exception? exception)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            return new OperatorActionOutcome(OperatorActionResult.Failed)
            {
                Message = "the caller went away before the request finished; the change may have been made",
                Exception = exception,
            };
        }

        int status = context.Response.StatusCode;
        if (exception is null && status is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices)
        {
            return new OperatorActionOutcome(AuditNote.WasNotApplied(context) ? OperatorActionResult.NotApplied : OperatorActionResult.Done)
            {
                Message = AuditNote.Read(context),
            };
        }

        return status switch
        {
            StatusCodes.Status404NotFound => new OperatorActionOutcome(OperatorActionResult.NotApplied) { Message = exception?.Message },
            StatusCodes.Status403Forbidden => new OperatorActionOutcome(OperatorActionResult.Refused) { Message = exception?.Message },
            _ => new OperatorActionOutcome(OperatorActionResult.Failed) { Message = exception?.Message ?? $"answered {status}", Exception = exception },
        };
    }

    /// <summary>
    /// What the request names: the route's keys, calendar and firing, the query's group filter, and what the
    /// handler said about its body.
    /// </summary>
    private static ActionSubject Subject(HttpContext context, State? state)
    {
        RouteValueDictionary values = context.Request.RouteValues;

        List<JobKey> jobs = [];
        List<TriggerKey> triggers = [];

        if (values["jobName"] is string jobName && values["jobGroup"] is string jobGroup)
        {
            jobs.Add(new JobKey(jobName, jobGroup));
        }

        if (values["triggerName"] is string triggerName && values["triggerGroup"] is string triggerGroup)
        {
            triggers.Add(new TriggerKey(triggerName, triggerGroup));
        }

        IOperatorActionSubject? body = state?.Body;
        if (body is not null)
        {
            jobs.AddRange(body.SubjectJobs());
            triggers.AddRange(body.SubjectTriggers());
        }

        return new ActionSubject
        {
            Jobs = jobs,
            Triggers = triggers,
            Group = GroupOf(context.Request.Query),
            CalendarName = values["calendarName"] as string ?? body?.SubjectCalendar(),
            FireInstanceId = values["fireInstanceId"] as string,
            RequestedBy = state?.RequestedBy,
            Reason = state?.Reason,
        };
    }

    /// <summary>
    /// The group filter a group route's query names, read in the order <see cref="ListingParameters.GroupFilter{T}" />
    /// applies it, or <see langword="null" /> for none: every group.
    /// </summary>
    private static NameMatcher? GroupOf(IQueryCollection query)
    {
        if (Value(query, "groupContains") is { } contains)
        {
            return NameMatcher.NameContains(contains);
        }

        if (Value(query, "groupEndsWith") is { } endsWith)
        {
            return NameMatcher.NameEndsWith(endsWith);
        }

        if (Value(query, "groupStartsWith") is { } startsWith)
        {
            return NameMatcher.NameStartsWith(startsWith);
        }

        return Value(query, "groupEquals") is { } equals ? NameMatcher.NameEquals(equals) : null;

        static string? Value(IQueryCollection query, string name)
        {
            return query.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values) && !string.IsNullOrWhiteSpace(values[0]) ? values[0] : null;
        }
    }

    /// <summary>
    /// The request's audit state, or <see langword="null" /> when no auditor is registered — or, without
    /// <paramref name="create" />, when the request has none.
    /// </summary>
    private static State? StateOf(HttpContext context, bool create)
    {
        if (OperatorAudit.Of(context.RequestServices) is null)
        {
            return null;
        }

        if (context.Items.TryGetValue(StateKey, out object? value) && value is State existing)
        {
            return existing;
        }

        if (!create)
        {
            return null;
        }

        State state = new();
        context.Items[StateKey] = state;
        return state;
    }

    private static async ValueTask Ignore(ValueTask<bool> recording)
    {
        // Whether it was recorded changes nothing the caller is told: a failure is logged by the audit.
        await recording.ConfigureAwait(false);
    }

    private sealed class State
    {
        public IOperatorActionSubject? Body { get; set; }

        public string? RequestedBy { get; set; }

        public string? Reason { get; set; }

        public bool CarriesJobData { get; set; }

        /// <summary>The action as authorized, waiting for its record.</summary>
        public OperatorAction? Authorized { get; set; }

        public string? NamedRequester { get; set; }

        public bool Recorded { get; set; }
    }
}
