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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.HttpApiContract;

namespace Quartz.AspNetCore;

/// <summary>
/// Hands an operator's action to every <see cref="IOperatorActionAuditor" /> the operator's scope holds: the
/// dashboard's, the HTTP API's and MCP's one way to ask and to record (#4505).
/// </summary>
/// <remarks>
/// <para>
/// A singleton that knows, once, whether the container registers any auditor at all. With none, every surface
/// asks <see cref="Of" />, gets <see langword="null" />, and builds no action, so a deployment without an auditor
/// pays one container lookup per change and nothing else.
/// </para>
/// <para>
/// The auditors are resolved from the scope each call is handed — the dashboard circuit's, the request's — so a
/// scoped auditor is the operator's own. The first refusal wins, and every auditor is told how the action ended,
/// the refusal included, so an auditor that wrote an intent in <see cref="IOperatorActionAuditor.Authorize" /> can
/// close it. An auditor that throws while authorizing refuses the action; one that throws while recording is
/// logged, and the outcome stands.
/// </para>
/// </remarks>
internal sealed class OperatorAudit
{
    /// <summary>What an operator is told when an auditor threw instead of answering.</summary>
    internal const string CouldNotBeWritten = "the audit could not be written";

    /// <summary>What an operator is told for a refusal that gave no reason: <c>default(OperatorActionDecision)</c>.</summary>
    internal const string NoReason = "the application's audit refused it";

    private readonly CancellationToken stopping;

    /// <param name="services">
    /// What says whether any auditor is registered. A container that cannot say is asked on every action.
    /// </param>
    /// <param name="lifetime">
    /// The host, whose stopping ends <see cref="IOperatorActionAuditor.Record" />'s token rather than the operator's
    /// request.
    /// </param>
    public OperatorAudit(IServiceProviderIsService? services = null, IHostApplicationLifetime? lifetime = null)
    {
        IsActive = services?.IsService(typeof(IOperatorActionAuditor)) ?? true;
        stopping = lifetime?.ApplicationStopping ?? CancellationToken.None;
    }

    /// <summary>Whether the container registers an auditor.</summary>
    public bool IsActive { get; }

    /// <summary>
    /// The audit to hand an action to, or <see langword="null" /> when there is nobody to hand it to: no auditor
    /// registered, or no surface registered the audit.
    /// </summary>
    public static OperatorAudit? Of(IServiceProvider services)
    {
        return services.GetService<OperatorAudit>() is { IsActive: true } audit ? audit : null;
    }

    /// <summary>
    /// Asks every auditor whether <paramref name="action" /> may go ahead, in registration order, stopping at the
    /// first refusal, which every auditor is then told of.
    /// </summary>
    /// <returns>
    /// The answer, and the action as authorized: with the requester the last auditor that named one named.
    /// </returns>
    public async ValueTask<AuditVerdict> Authorize(IServiceProvider scope, OperatorAction action, IOperatorAuditLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(log);

        IOperatorActionAuditor[] auditors = Auditors(scope);
        string? named = null;

        foreach (IOperatorActionAuditor auditor in auditors)
        {
            OperatorActionDecision decision;
            try
            {
                decision = await auditor.Authorize(action, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Fail closed: an auditor exists because the audit is mandatory. An operator who went away is not a
                // failure of the auditor's, and is not logged as one.
                if (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    log.AuthorizeFailed(Name(auditor), action, exception);
                }

                decision = OperatorActionDecision.Refuse(CouldNotBeWritten);
            }

            if (!decision.Allowed)
            {
                AuditVerdict refused = new(action, decision);
                bool recorded = await Record(auditors, action, new OperatorActionOutcome(OperatorActionResult.Refused) { Message = refused.Reason }, log).ConfigureAwait(false);
                return refused with { Recorded = recorded };
            }

            if (decision.RequestedBy is { } requester)
            {
                named = requester;
                action = action with { RequestedBy = requester };
            }
        }

        return new AuditVerdict(action, OperatorActionDecision.Allow(named));
    }

    /// <summary>
    /// Tells every auditor how <paramref name="action" /> ended, on a token that ends only with the host.
    /// </summary>
    /// <returns>Whether every auditor recorded it: <see langword="false" /> when one threw, which is logged.</returns>
    public ValueTask<bool> Record(IServiceProvider scope, OperatorAction action, OperatorActionOutcome outcome, IOperatorAuditLog log)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(log);

        return Record(Auditors(scope), action, outcome, log);
    }

    private async ValueTask<bool> Record(IOperatorActionAuditor[] auditors, OperatorAction action, OperatorActionOutcome outcome, IOperatorAuditLog log)
    {
        bool recorded = true;
        foreach (IOperatorActionAuditor auditor in auditors)
        {
            try
            {
                await auditor.Record(action, outcome, stopping).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                recorded = false;
                log.RecordFailed(Name(auditor), action, outcome.Result, exception);
            }
        }

        return recorded;
    }

    private static IOperatorActionAuditor[] Auditors(IServiceProvider scope)
    {
        return [.. scope.GetServices<IOperatorActionAuditor>()];
    }

    private static string Name(IOperatorActionAuditor auditor) => auditor.GetType().Name;
}

/// <summary>
/// What the auditors answered, and the action as they authorized it.
/// </summary>
/// <param name="Action">The action, with the requester an auditor named in place of the one asked for.</param>
/// <param name="Decision">The answer: allowed with the requester named, if any, or the first refusal.</param>
internal readonly record struct AuditVerdict(OperatorAction Action, OperatorActionDecision Decision)
{
    public bool Allowed => Decision.Allowed;

    /// <summary>A refusal's reason, as the operator is told it.</summary>
    public string Reason => string.IsNullOrWhiteSpace(Decision.Reason) ? OperatorAudit.NoReason : Decision.Reason;

    /// <summary>The requester an auditor named, or <see langword="null" /> when none did.</summary>
    public string? NamedRequester => Decision.RequestedBy;

    /// <summary>
    /// Whether every auditor recorded a refusal: <see langword="false" /> when one threw while recording it. Always
    /// <see langword="true" /> for an action allowed, whose record is still to come.
    /// </summary>
    public bool Recorded { get; init; } = true;
}

/// <summary>
/// Where a surface logs an auditor that threw, in its own category and event range: the HTTP API's
/// <c>90xx</c>, the dashboard's <c>91xx</c>, MCP's <c>95xx</c>.
/// </summary>
internal interface IOperatorAuditLog
{
    /// <summary>An auditor threw instead of deciding, so the action was refused.</summary>
    void AuthorizeFailed(string auditor, OperatorAction action, Exception exception);

    /// <summary>An auditor threw while recording an action that had ended as <paramref name="result" />.</summary>
    void RecordFailed(string auditor, OperatorAction action, OperatorActionResult result, Exception exception);
}

/// <summary>
/// What an action is done to — keys, a group, a calendar, a firing — and who the scheduler is to record as having
/// asked: the half of an <see cref="OperatorAction" /> each surface knows, before the half every surface knows the
/// same way is added.
/// </summary>
internal readonly record struct ActionSubject
{
    public IReadOnlyList<JobKey>? Jobs { get; init; }

    public IReadOnlyList<TriggerKey>? Triggers { get; init; }

    public NameMatcher? Group { get; init; }

    public string? CalendarName { get; init; }

    public string? FireInstanceId { get; init; }

    public string? RequestedBy { get; init; }

    public string? Reason { get; init; }

    public static ActionSubject ForJob(JobKey key) => new() { Jobs = [key] };

    public static ActionSubject ForTrigger(TriggerKey key) => new() { Triggers = [key] };

    /// <summary>This subject, carrying what <paramref name="details" /> says about a pause.</summary>
    public ActionSubject Pausing(PauseDetails? details) => this with { RequestedBy = details?.RequestedBy, Reason = details?.Reason };

    /// <summary>
    /// The action: this subject, on the scheduler <paramref name="key" /> names, asked for by
    /// <paramref name="user" /> through <paramref name="channel" />.
    /// </summary>
    public OperatorAction ToAction(OperatorChannel channel, ClaimsPrincipal user, WireRoute route, SchedulerAccess access, SchedulerRef key, string? client = null)
    {
        return new OperatorAction
        {
            Channel = channel,
            User = user,
            Client = client,
            Operation = route.Name,
            Access = access,
            SchedulerName = key.SchedulerName,
            Target = key.Target,
            Jobs = Jobs ?? [],
            Triggers = Triggers ?? [],
            Group = Group,
            CalendarName = CalendarName,
            FireInstanceId = FireInstanceId,
            RequestedBy = RequestedBy,
            Reason = Reason,
        };
    }

    /// <summary>
    /// The pause the scheduler is asked to make: <paramref name="details" />, with the requester an auditor named
    /// in place of the one asked for, or <paramref name="details" /> itself when no auditor named one.
    /// </summary>
    public static PauseDetails? PauseFor(PauseDetails? details, string? namedRequester)
    {
        return namedRequester is null || string.Equals(details?.RequestedBy, namedRequester, StringComparison.Ordinal)
            ? details
            : new PauseDetails { Reason = details?.Reason, RequestedBy = namedRequester };
    }
}
