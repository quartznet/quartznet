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

using Quartz.HttpApiContract;

namespace Quartz.AspNetCore.HttpApi.Util;

/// <summary>
/// Every event the HTTP API logs, as source-generated methods with a pinned event id.
/// </summary>
/// <remarks>
/// <para>
/// Event ids 9000-9099 belong to this area. An id, once given out, is what an operator filters and
/// alerts on, so it is never reused for a different event and never renumbered; the
/// <c>LogEventCatalogTest</c> in <c>Quartz.Tests.AspNetCore</c> makes a change to one a reviewed diff.
/// </para>
/// <para>
/// Seven of them are raised while turning an exception into the problem details a request is answered
/// with, and the level says who has to act: a request the caller got wrong, or one for something the
/// server does not keep, is Debug, a scheduler or a configured rule that refused is Warning, and anything
/// else is a server fault at Error. One answers no request at all — there is nobody left to answer. One is
/// the only one a request that went right raises, and the only one at Information: it is the record of
/// who changed what. Its sibling is for a caller whose role did not allow the operation.
/// </para>
/// <para>
/// From 4.9 four more say why a target a request named did not serve it — not reachable, not in time, refused,
/// or failed — naming the target and never its address, and one says that something recording operator
/// actions failed.
/// </para>
/// <para>
/// From 4.10 three are the application's audit: a change its <c>IOperatorActionAuditor</c> refused, and an
/// auditor that threw while deciding or while recording.
/// </para>
/// </remarks>
internal static partial class HttpApiLog
{
    /// <summary>
    /// The one category everything the API logs about a request is written under, whichever type wrote it.
    /// </summary>
    /// <remarks>
    /// A category is what an operator filters by, so the API has one rather than one per collaborator:
    /// the refusal, the fault and the audit line of a single request would otherwise arrive under three
    /// names none of which is the API's.
    /// </remarks>
    internal const string Category = "Quartz.HttpApi";

    [LoggerMessage(EventId = 9000, Level = LogLevel.Debug, Message = "BadHttpRequestException thrown")]
    public static partial void BadHttpRequest(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 9001, Level = LogLevel.Debug, Message = "Failed to deserialize request")]
    public static partial void RequestDeserializationFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 9002, Level = LogLevel.Debug, Message = "NotFoundException thrown")]
    public static partial void NotFound(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 9003, Level = LogLevel.Warning, Message = "SchedulerException thrown when handling api request to url {Url}")]
    public static partial void SchedulerExceptionHandlingRequest(this ILogger logger, string url, Exception exception);

    [LoggerMessage(EventId = 9004, Level = LogLevel.Error, Message = "Exception thrown when handling api request to url {Url}")]
    public static partial void ExceptionHandlingRequest(this ILogger logger, string url, Exception exception);

    /// <remarks>
    /// The reason rather than the exception: a refusal is the answer the operator's own configuration
    /// asked for, and a stack trace of the request pipeline says nothing about it that the reason does
    /// not. Warning, because an operator who narrowed what may be scheduled wants to see the attempts
    /// that were turned away.
    /// </remarks>
    [LoggerMessage(EventId = 9005, Level = LogLevel.Warning, Message = "Api request refused: {Reason}")]
    public static partial void Forbidden(this ILogger logger, string reason);

    /// <remarks>
    /// Debug, and no exception: a caller that went away is the ordinary end of a request rather than a
    /// fault anybody has to act on, and it is how an event stream ends every time a page is closed or
    /// reloaded. It is logged at all because a stream that keeps ending is worth being able to see while
    /// looking into one — and because the alternative, swallowing it, leaves nothing to say the request
    /// ended rather than hung.
    /// </remarks>
    [LoggerMessage(EventId = 9006, Level = LogLevel.Debug, Message = "Api request abandoned by the caller: {Url}")]
    public static partial void RequestAbandoned(this ILogger logger, string url);

    /// <remarks>
    /// <para>
    /// Information, and the only line the API writes about a request that succeeded: after an outage the
    /// first question is who changed this, and until 4.1 a <c>POST …/shutdown</c> that worked was recorded
    /// nowhere at all. The dashboard's <c>9100</c> is the same event for the same reason, and this is its
    /// shape for a caller that came over HTTP.
    /// </para>
    /// <para>
    /// The user is <c>HttpContext.User.Identity.Name</c>, or <c>(anonymous)</c> where nothing
    /// authenticated — which for an API mapped with <c>AllowAnonymous()</c> is every line, and is the
    /// truth about it. The operation is the endpoint's name and the route is the request's path, which is
    /// where the target key of every mutating route is spelled.
    /// </para>
    /// </remarks>
    [LoggerMessage(EventId = 9007, Level = LogLevel.Information, Message = "Api user {User} performed {Operation} on scheduler {SchedulerName}: {Route}")]
    public static partial void MutationPerformed(this ILogger logger, string user, string operation, string schedulerName, string route);

    /// <remarks>
    /// Debug: nothing failed. The history store behind the route keeps no such thing — a per-job run
    /// status, asked of a store that keeps rows only — and the <c>501</c> says so to a caller that can
    /// render it.
    /// </remarks>
    [LoggerMessage(EventId = 9008, Level = LogLevel.Debug, Message = "NotSupportedException thrown")]
    public static partial void NotServed(this ILogger logger, Exception exception);

    /// <remarks>
    /// <para>
    /// Warning, and it names the user, as <c>9007</c> does for what a user did: an operator who gave out
    /// roles wants to see who reached for more than theirs. The operation is the endpoint's name, with
    /// <c>with job data</c> after a trigger-now refused for the data it carried, and the access is the
    /// role it needed. Added in 4.8, with <c>QuartzHttpApiOptions.OperationAuthorizationPolicy</c>.
    /// </para>
    /// <para>
    /// Not raised for <c>QuartzHttpApiOptions.ReadOnly</c> or a refused job type, which are <c>9005</c>:
    /// those refuse everybody, and this refuses one caller.
    /// </para>
    /// </remarks>
    [LoggerMessage(EventId = 9009, Level = LogLevel.Warning, Message = "Api user {User} was refused {Operation} on scheduler {SchedulerName}: it needs {Access}")]
    public static partial void OperationRefused(this ILogger logger, string user, string operation, string schedulerName, SchedulerAccess access);

    /// <remarks>
    /// Warning: a request named a target that nothing answered for — an agent that is not connected, a
    /// refused connection, a name that did not resolve — and the caller was answered <c>503</c>. The reason
    /// is a class, <c>HttpRequestException (ConnectionError)</c>, never the transport's message, which names
    /// the target's address. Added in 4.9.
    /// </remarks>
    [LoggerMessage(EventId = 9010, Level = LogLevel.Warning, Message = "Target {Target} is not reachable for {Operation} on scheduler {SchedulerName}: {Reason}")]
    public static partial void TargetUnavailable(this ILogger logger, string target, string operation, string schedulerName, string reason);

    /// <remarks>
    /// Warning: a target did not answer within its transport's timeout, and the caller was answered
    /// <c>504</c> — on a mutating route, with the warning that the change may have been applied. Added in 4.9.
    /// </remarks>
    [LoggerMessage(EventId = 9011, Level = LogLevel.Warning, Message = "Target {Target} did not answer {Operation} on scheduler {SchedulerName} in time: {Reason}")]
    public static partial void TargetTimedOut(this ILogger logger, string target, string operation, string schedulerName, string reason);

    /// <remarks>
    /// Warning: a target refused the request, its <c>403</c> — a rule at the target said no, an agent's
    /// <c>MaxAccess</c> or its own policy — and the caller was answered <c>403</c>. Added in 4.9.
    /// </remarks>
    [LoggerMessage(EventId = 9012, Level = LogLevel.Warning, Message = "Target {Target} refused {Operation} on scheduler {SchedulerName}: {Reason}")]
    public static partial void TargetRefused(this ILogger logger, string target, string operation, string schedulerName, string reason);

    /// <remarks>
    /// Error: a target did not serve the request — it refused this host's credential (its <c>401</c>), answered
    /// a fault, or broke off after the request went — and the caller was answered <c>502</c>. The host's
    /// configuration or the target needs looking at. Added in 4.9.
    /// </remarks>
    [LoggerMessage(EventId = 9014, Level = LogLevel.Error, Message = "Target {Target} did not serve {Operation} on scheduler {SchedulerName}: {Fault}, {Reason}")]
    public static partial void TargetFailed(this ILogger logger, string target, string operation, string schedulerName, TargetFault fault, string reason);

    /// <remarks>
    /// Error: something that records operator actions — the dashboard's Action Log — threw while recording
    /// one. The action itself was done and audited as <c>9007</c> or <c>9009</c>. Added in 4.9.
    /// </remarks>
    [LoggerMessage(EventId = 9013, Level = LogLevel.Error, Message = "Recording an operator action with {Recorder} failed")]
    public static partial void RecorderFailed(this ILogger logger, string recorder, Exception exception);

    /// <remarks>
    /// Warning, as <c>9009</c> is: the application's <c>IOperatorActionAuditor</c> refused the change, and the
    /// caller was answered <c>403</c> with the reason. Added in 4.10.
    /// </remarks>
    [LoggerMessage(EventId = 9015, Level = LogLevel.Warning, Message = "Api user {User} was refused {Operation} on scheduler {SchedulerName} by the application's audit: {Reason}")]
    public static partial void RefusedByAudit(this ILogger logger, string user, string operation, string schedulerName, string reason);

    /// <remarks>
    /// Error: an <c>IOperatorActionAuditor</c> threw instead of deciding, so the change was refused with "the audit
    /// could not be written". Added in 4.10.
    /// </remarks>
    [LoggerMessage(EventId = 9016, Level = LogLevel.Error, Message = "Auditor {Auditor} failed to authorize {Operation} on scheduler {SchedulerName}; the request was refused")]
    public static partial void AuditorAuthorizeFailed(this ILogger logger, string auditor, string operation, string schedulerName, Exception exception);

    /// <remarks>
    /// Error: an <c>IOperatorActionAuditor</c> threw while recording how a change ended. The answer the caller got
    /// stands, because the change had been made or refused already. Added in 4.10.
    /// </remarks>
    [LoggerMessage(EventId = 9017, Level = LogLevel.Error, Message = "Auditor {Auditor} failed to record {Operation} on scheduler {SchedulerName}, which ended {Result}")]
    public static partial void AuditorRecordFailed(this ILogger logger, string auditor, string operation, string schedulerName, OperatorActionResult result, Exception exception);
}
