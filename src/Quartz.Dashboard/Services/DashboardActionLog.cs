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

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;

using Quartz.AspNetCore;

namespace Quartz.Dashboard.Services;

/// <summary>
/// What a page calls when a visitor changes something: the process-wide Action Log, and the
/// application's own logger.
/// </summary>
/// <remarks>
/// <para>
/// Scoped, because the two things the store cannot know are a circuit's: who did it, and what the
/// scheduler picker last listed about the scheduler it was done to. <see cref="DashboardActionLogService" />
/// is a singleton shared by every circuit in the process. So the pages talk to this, and it talks to both.
/// </para>
/// <para>
/// The Action Log alone was the whole record: 250 entries, in one process's memory, readable only from
/// the dashboard's own page and gone at the next restart. An operator asking who paused a trigger last
/// Tuesday had nowhere to look. These are the same events on the way to whatever the application logs
/// to, at Information, and the page is unchanged.
/// </para>
/// </remarks>
internal sealed class DashboardActionLog
{
    /// <summary>
    /// What an entry says about a scheduler the last listing did not carry, and about a node nothing has
    /// named. The circuit knows the name it acted on and nothing else about it.
    /// </summary>
    private const string Unknown = "(unknown)";

    private readonly DashboardActionLogService store;
    private readonly ILogger<DashboardActionLog> logger;
    private readonly AuthenticationStateProvider authenticationStateProvider;
    private readonly SchedulerState schedulerState;
    private readonly PageAuthorization? opening;
    private readonly DashboardConnection? connection;
    private readonly SchedulerAuthorization? authorization;

    public DashboardActionLog(
        DashboardActionLogService store,
        ILogger<DashboardActionLog> logger,
        AuthenticationStateProvider authenticationStateProvider,
        SchedulerState schedulerState,
        PageAuthorization? opening = null,
        DashboardConnection? connection = null,
        SchedulerAuthorization? authorization = null)
    {
        this.store = store;
        this.logger = logger;
        this.authenticationStateProvider = authenticationStateProvider;
        this.schedulerState = schedulerState;
        this.opening = opening;
        this.connection = connection;
        this.authorization = authorization;
    }

    /// <summary>
    /// Records one mutating action, in the page's own log and in the application's.
    /// </summary>
    /// <remarks>
    /// <c>nodeLocal</c> says the action landed on one node rather than on the scheduling data every node
    /// shares — interrupting a firing, or starting, standing by or shutting down the scheduler that
    /// answered. It is the caller's to say, because only the caller knows which member it called.
    /// </remarks>
    public void Record(
        string schedulerName,
        string action,
        string target,
        bool succeeded,
        string? message = null,
        bool nodeLocal = false)
    {
        // What the picker last listed, which is where the dashboard's own answer to "where is this
        // scheduler" comes from. Null for a name the listing does not carry, which the entry records as
        // such rather than guessing.
        SchedulerHeaderDto? header = schedulerState.Find(schedulerName);
        string user = UserName();

        store.Record(new DashboardActionLogEntry(
            Timestamp: DateTimeOffset.UtcNow,
            SchedulerName: schedulerName,
            Action: action,
            Target: target,
            Succeeded: succeeded,
            Message: message)
        {
            Origin = header?.Origin,
            SchedulerInstanceId = header?.SchedulerInstanceId,
            NodeLocal = nodeLocal,
            User = user
        });

        string origin = header?.Origin.ToString() ?? Unknown;
        string node = header?.SchedulerInstanceId ?? Unknown;

        if (succeeded)
        {
            logger.ActionPerformed(user, action, target, schedulerName, message ?? "done", origin, node);
        }
        else
        {
            logger.ActionFailed(user, action, target, schedulerName, message, origin, node);
        }
    }

    /// <summary>
    /// Records an action that did not happen: refused for the visitor's role when
    /// <paramref name="exception" /> says so, and failed otherwise, with <paramref name="note" /> before the
    /// exception's message and <paramref name="detail" /> after it.
    /// </summary>
    /// <remarks>
    /// A refusal is entered as refused rather than failed, and logged as <c>9118</c> instead of <c>9101</c>:
    /// nothing went wrong, a rule the operator configured said no, and nothing reached the scheduler. A refusal
    /// of the application's audit is logged as <c>9119</c>, with its reason.
    /// </remarks>
    public void Failed(
        string schedulerName,
        string action,
        string target,
        Exception exception,
        string? note = null,
        bool nodeLocal = false,
        string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        string? message = MessageOf(note, exception.Message, detail);
        if (exception is not OperationRefusedException refusal)
        {
            Record(schedulerName, action, target, succeeded: false, message, nodeLocal);
            return;
        }

        SchedulerHeaderDto? header = schedulerState.Find(schedulerName);
        string user = UserName();

        store.Record(new DashboardActionLogEntry(
            Timestamp: DateTimeOffset.UtcNow,
            SchedulerName: schedulerName,
            Action: action,
            Target: target,
            Succeeded: false,
            Message: message)
        {
            Origin = header?.Origin,
            SchedulerInstanceId = header?.SchedulerInstanceId,
            NodeLocal = nodeLocal,
            User = user,
            Refused = true
        });

        string origin = header?.Origin.ToString() ?? Unknown;
        string node = header?.SchedulerInstanceId ?? Unknown;
        if (refusal.Reason is { } reason)
        {
            logger.ActionRefusedByAudit(user, action, target, schedulerName, reason, origin, node);
        }
        else
        {
            logger.ActionRefused(user, action, target, schedulerName, refusal.Required, origin, node);
        }
    }

    /// <summary>
    /// The latest entries of <see cref="DashboardActionLogService.GetLatest(string?, OperatorChannel?, int)" /> about the
    /// schedulers the visitor may see, and none for a visitor who may not have the dashboard any more.
    /// </summary>
    /// <remarks>
    /// The schedulers are asked about before the count is taken, as the store does with its own filters.
    /// </remarks>
    public async ValueTask<IReadOnlyList<DashboardActionLogEntry>> ReadLatest(
        string? schedulerName,
        OperatorChannel? via,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        if (opening is not null && !await opening.StillAdmits(cancellationToken).ConfigureAwait(false))
        {
            return [];
        }

        if (authorization is not { IsEnabled: true })
        {
            return store.GetLatest(schedulerName, via, maxCount);
        }

        IReadOnlyList<DashboardActionLogEntry> entries = store.GetLatest(schedulerName, via, int.MaxValue);
        HashSet<string> visible = new(StringComparer.OrdinalIgnoreCase);
        foreach (string scheduler in entries.Select(static entry => entry.SchedulerName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await authorization.IsAuthorized(scheduler, cancellationToken).ConfigureAwait(false))
            {
                visible.Add(scheduler);
            }
        }

        return entries.Where(entry => visible.Contains(entry.SchedulerName)).Take(maxCount).ToList();
    }

    /// <summary>
    /// Who did what is recorded: the visitor the running event came from, who can have left since. Where none runs it is
    /// who the circuit belongs to, or a placeholder when nothing has said.
    /// </summary>
    /// <remarks>
    /// Read from the already-completed task rather than awaited: every caller here is a synchronous
    /// UI event handler, a circuit's authentication state is settled long before a visitor can click
    /// anything, and blocking on a task inside a render is the one way this could go wrong. An
    /// application that authenticates nobody logs the action under <c>(anonymous)</c>, which is the
    /// truth about it.
    /// </remarks>
    private string UserName()
    {
        if (connection?.ActingFor is { } acting)
        {
            return NameOf(acting) ?? "(anonymous)";
        }

        Task<AuthenticationState> state = LookUpVisitor();
        return state.IsCompletedSuccessfully ? NameOf(state.Result.User) ?? "(anonymous)" : Unknown;
    }

    /// <summary>
    /// A pause the circuit's user asks for, with the reason they typed.
    /// </summary>
    public PauseDetails PauseDetailsFor(string? reason) => new() { Reason = reason, RequestedBy = RequesterName() };

    /// <summary>
    /// What an entry's message says about a pause: <c>reason: …</c>, or <see langword="null" /> when the
    /// pause was given none.
    /// </summary>
    /// <remarks>
    /// The requester is not repeated: every entry records its user already.
    /// </remarks>
    public static string? PauseNote(PauseDetails details)
    {
        return string.IsNullOrWhiteSpace(details.Reason) ? null : "reason: " + details.Reason.Trim();
    }

    /// <summary>
    /// The parts of an entry's message that say something, joined with <c>; </c>, or
    /// <see langword="null" /> when none does.
    /// </summary>
    public static string? MessageOf(params ReadOnlySpan<string?> parts)
    {
        string? message = null;
        foreach (string? part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            message = message is null ? part : message + "; " + part;
        }

        return message;
    }

    /// <summary>
    /// Who the circuit belongs to, as a pause records its requester, or <see langword="null" /> when
    /// nothing has said.
    /// </summary>
    /// <remarks>
    /// The name <see cref="Record" /> logs, without the placeholders: a pause stores what it was told,
    /// and "nobody said" is <see langword="null" /> there rather than a word that reads like a user.
    /// </remarks>
    public string? RequesterName()
    {
        Task<AuthenticationState> state = LookUpVisitor();
        return state.IsCompletedSuccessfully ? NameOf(state.Result.User) : null;
    }

    private Task<AuthenticationState> LookUpVisitor() => opening?.LookUpVisitor() ?? authenticationStateProvider.GetAuthenticationStateAsync();

    private static string? NameOf(ClaimsPrincipal user)
    {
        string? name = user.Identity?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
