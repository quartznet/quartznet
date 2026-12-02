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

using System.Security.Claims;

namespace Quartz;

/// <summary>
/// Authorizes and records every change an operator makes to a scheduler through the dashboard, the HTTP API or
/// MCP, in the operator's own scope: the dashboard circuit's, or the request's. Added in 4.10.
/// </summary>
/// <remarks>
/// <para>
/// Register any number with <c>services.AddScoped&lt;IOperatorActionAuditor, MyAuditor&gt;()</c>. None is
/// registered by default, and the dashboard's Action Log is kept either way. Each is asked in registration order,
/// after <c>ReadOnly</c> and the operation policy, and the first refusal wins. Reads never reach an auditor.
/// </para>
/// <para>
/// A change made through the dashboard to a scheduler in another process is audited here, where the operator is.
/// Behind an HTTP target it is audited again by that host's own auditors, which see the dashboard's credential as the
/// user and the operator's name as the requester. An agent's host is not asked: the agent applies the change itself.
/// </para>
/// <para>
/// No hook can join the scheduler's transaction: the store makes the change, often in another process. For audit
/// that must not miss a change, write the intent in <see cref="Authorize" />, refusing when it cannot be written,
/// and complete it in <see cref="Record" />.
/// </para>
/// <para>
/// The dashboard asks from the circuit's scope, which lives as long as the browser tab. An auditor that writes
/// to a database there takes an <c>IDbContextFactory&lt;T&gt;</c>, not a scoped <c>DbContext</c>.
/// </para>
/// </remarks>
public interface IOperatorActionAuditor
{
    /// <summary>
    /// Decides whether <paramref name="action" /> may go ahead, before anything reaches the scheduler.
    /// </summary>
    /// <remarks>
    /// A refusal's reason is shown to the operator, the way a role refusal is. An auditor that throws refuses the
    /// action, and the failure is logged. <see cref="OperatorActionDecision.Allow(string?)" /> may name the requester
    /// the scheduler records for the action: a run's <c>RequestedBy</c>, or a pause's.
    /// </remarks>
    /// <param name="action">The change asked for.</param>
    /// <param name="cancellationToken">Ends when the operator's request or circuit does.</param>
    ValueTask<OperatorActionDecision> Authorize(OperatorAction action, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records how <paramref name="action" /> ended: done, not applied, refused or failed.
    /// </summary>
    /// <remarks>
    /// Called for every action that reached <see cref="Authorize" />, every auditor's refusal included, and for
    /// every change a role refused before it. An action that went ahead carries the requester the scheduler recorded;
    /// a refused one carries the requester as asked, the caller's word, not one an auditor allowed, so a requester that
    /// reads like an id <see cref="Authorize" /> handed out does not prove that it is one. The token is not the
    /// request's: an operator who closed the page still gets the record. An auditor that throws is logged and changes
    /// nothing the operator is told, because the change has been made.
    /// </remarks>
    /// <param name="action">The change, as it was authorized, or as it was asked when it was refused.</param>
    /// <param name="outcome">How it ended.</param>
    /// <param name="cancellationToken">Ends only when the host stops.</param>
    ValueTask Record(OperatorAction action, OperatorActionOutcome outcome, CancellationToken cancellationToken = default);
}

/// <summary>
/// One change an operator asked for: who asked, through what, which operation, and on what. Added in 4.10.
/// </summary>
public sealed record OperatorAction
{
    /// <summary>The surface the operator acted through.</summary>
    public required OperatorChannel Channel { get; init; }

    /// <summary>
    /// Who asked: the dashboard circuit's principal, or the request's. A dashboard calling another host over
    /// HTTP is, at that host, its own credential, with the operator in <see cref="RequestedBy" />.
    /// </summary>
    public required ClaimsPrincipal User { get; init; }

    /// <summary>An MCP client's name for itself, as it stated it, or <see langword="null" />.</summary>
    public string? Client { get; init; }

    /// <summary>
    /// The operation, by the HTTP API route's name, which is also its operation id: <c>PauseTrigger</c>,
    /// <c>TriggerJob</c>, <c>Shutdown</c>. <see cref="SchedulerResource.Operation" /> carries the same word.
    /// </summary>
    public required string Operation { get; init; }

    /// <summary>
    /// The operator role the action needs: <see cref="SchedulerAccess.Administer" /> for a run that carries job
    /// data, as the operation policy was asked.
    /// </summary>
    public required SchedulerAccess Access { get; init; }

    /// <summary>The scheduler's name, as <see cref="SchedulerResource.SchedulerName" />.</summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The target the scheduler is reached through, as <see cref="SchedulerResource.Target" />, or
    /// <see langword="null" />.
    /// </summary>
    public string? Target { get; init; }

    /// <summary>Every job the action names: one, or each key of a set.</summary>
    public IReadOnlyList<JobKey> Jobs { get; init; } = [];

    /// <summary>Every trigger the action names: one, or each key of a set.</summary>
    public IReadOnlyList<TriggerKey> Triggers { get; init; } = [];

    /// <summary>
    /// The group filter a group operation names — <c>PauseJobs</c>, <c>ResumeTriggers</c>,
    /// <c>DeleteJobsByGroup</c> — as given, or <see langword="null" />. On a group operation,
    /// <see langword="null" /> is every group.
    /// </summary>
    public NameMatcher? Group { get; init; }

    /// <summary>The calendar the action names, or <see langword="null" />.</summary>
    public string? CalendarName { get; init; }

    /// <summary>The firing an interrupt names, or <see langword="null" />.</summary>
    public string? FireInstanceId { get; init; }

    /// <summary>
    /// Who the scheduler records as having asked, for a run, a backfill or a pause: the dashboard's visitor, the
    /// HTTP body's <c>requestedBy</c> or the authenticated caller, or <c>&lt;user&gt; via MCP</c>. An auditor's
    /// <see cref="OperatorActionDecision.Allow(string?)" /> replaces it, and the action
    /// <see cref="IOperatorActionAuditor.Record" /> gets carries the replacement.
    /// </summary>
    /// <remarks>
    /// On the HTTP API it is the caller's word. <see cref="User" /> is who called, so an auditor that must refuse a
    /// caller naming somebody else compares the two. On a refusal <see cref="IOperatorActionAuditor.Record" /> receives
    /// the requester as asked, not one an auditor allowed: a caller can send a value shaped like an auditor's own
    /// id, so an auditor that finds its entry by it checks that the entry is still open and is this action's.
    /// </remarks>
    public string? RequestedBy { get; init; }

    /// <summary>A pause's reason, or <see langword="null" />.</summary>
    public string? Reason { get; init; }
}

/// <summary>
/// An auditor's answer: go ahead, optionally naming the requester, or refuse with a reason. Added in 4.10.
/// </summary>
/// <remarks>
/// <c>default</c> is a refusal with no reason: a decision nobody made fails closed.
/// </remarks>
public readonly record struct OperatorActionDecision
{
    private OperatorActionDecision(bool allowed, string? requestedBy, string? reason)
    {
        Allowed = allowed;
        RequestedBy = requestedBy;
        Reason = reason;
    }

    /// <summary>Whether the action may go ahead.</summary>
    public bool Allowed { get; }

    /// <summary>
    /// The requester the scheduler records instead of <see cref="OperatorAction.RequestedBy" />, or
    /// <see langword="null" /> to keep it.
    /// </summary>
    public string? RequestedBy { get; }

    /// <summary>Why the action was refused, as the operator is shown it.</summary>
    public string? Reason { get; }

    /// <summary>
    /// Lets the action go ahead.
    /// </summary>
    /// <param name="requestedBy">
    /// The requester the scheduler records for a run, a backfill or a pause — an audit entry's id, to find the entry
    /// from the run later — or <see langword="null" /> to keep <see cref="OperatorAction.RequestedBy" />.
    /// </param>
    public static OperatorActionDecision Allow(string? requestedBy = null)
    {
        return new OperatorActionDecision(allowed: true, string.IsNullOrWhiteSpace(requestedBy) ? null : requestedBy, reason: null);
    }

    /// <summary>
    /// Refuses the action before anything reaches the scheduler.
    /// </summary>
    /// <param name="reason">What the operator is told, as a role refusal tells them the role it needs.</param>
    public static OperatorActionDecision Refuse(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new OperatorActionDecision(allowed: false, requestedBy: null, reason);
    }
}

/// <summary>
/// How an operator's action ended. Added in 4.10.
/// </summary>
/// <param name="Result">Done, not applied, refused or failed.</param>
public sealed record OperatorActionOutcome(OperatorActionResult Result)
{
    /// <summary>
    /// What else is known: a refusal's reason or the role it needed, what was not found, what failed, or a note
    /// such as a pause's reason.
    /// </summary>
    public string? Message { get; init; }

    /// <summary>What a failed action threw, or <see langword="null" />.</summary>
    public Exception? Exception { get; init; }
}

/// <summary>
/// How an operator's action ended. Added in 4.10.
/// </summary>
public enum OperatorActionResult
{
    /// <summary>The scheduler made the change.</summary>
    Done,

    /// <summary>
    /// The scheduler answered that nothing was changed: the job or trigger was not found, or a firing to interrupt
    /// had ended.
    /// </summary>
    NotApplied,

    /// <summary>A role or an auditor refused it, and nothing reached the scheduler.</summary>
    Refused,

    /// <summary>The scheduler, or the way to it, failed; the change may or may not have been made.</summary>
    Failed,
}

/// <summary>
/// The surface an operator acted through. Public from 4.10, on <see cref="OperatorAction.Channel" />.
/// </summary>
public enum OperatorChannel
{
    /// <summary>A dashboard page's own button.</summary>
    Dashboard,

    /// <summary>A request to the HTTP API: a script, a pipeline, <c>HttpScheduler</c>.</summary>
    HttpApi,

    /// <summary>A tool an MCP client called.</summary>
    Mcp,
}
