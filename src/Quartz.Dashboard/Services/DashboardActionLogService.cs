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

using Quartz.AspNetCore;

namespace Quartz.Dashboard.Services;

internal sealed record DashboardActionLogEntry(
    DateTimeOffset Timestamp,
    string SchedulerName,
    string Action,
    string Target,
    bool Succeeded,
    string? Message)
{
    /// <summary>
    /// Where the scheduler the action was aimed at is, or <see langword="null" /> when the listing this
    /// circuit last read said nothing about it.
    /// </summary>
    /// <remarks>
    /// Nullable rather than defaulted to <see cref="SchedulerOrigin.Container" />: a page that acted
    /// before anything listed the schedulers knows the name and nothing else, and an entry claiming the
    /// scheduler is this container's would be inventing that.
    /// </remarks>
    public SchedulerOrigin? Origin { get; init; }

    /// <summary>
    /// Which node the action reached, or <see langword="null" /> when nothing has built the scheduler or
    /// the listing could not ask it.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Whether the action landed on that one node rather than on the scheduling data every node shares.
    /// </summary>
    /// <remarks>
    /// Said by the page that took the action, the way a mutating route says it mutates: interrupting a
    /// firing has to reach the node running it, and starting, standing by and shutting down act on the
    /// node that answered. Pausing a trigger does not — it writes the store, and every node in the
    /// cluster is bound by it — so naming a node beside it would suggest the other nodes were unaffected.
    /// </remarks>
    public bool NodeLocal { get; init; }

    /// <summary>
    /// Who took the action, as the application's log line names them: the signed-in user, or
    /// <c>(anonymous)</c> when nothing authenticated the visitor. <see langword="null" /> on an entry
    /// recorded without one.
    /// </summary>
    public string? User { get; init; }

    /// <summary>
    /// Whether the action was refused for the visitor's role rather than tried and failed: nothing reached
    /// the scheduler. Always beside a false <see cref="Succeeded" />. Added in 4.8.
    /// </summary>
    public bool Refused { get; init; }

    /// <summary>
    /// The surface the action came through: a page's own button, a request to the HTTP API this process
    /// maps, or a tool an MCP client called. Added in 4.9.
    /// </summary>
    /// <remarks>
    /// Until 4.9 the log held what the dashboard's buttons did and nothing else, so a script that paused a
    /// trigger through the host's API left the operator's page silent about it.
    /// </remarks>
    public OperatorChannel Via { get; init; } = OperatorChannel.Dashboard;

    /// <summary>
    /// The client's own name for itself, as it stated it — an MCP client's — or <see langword="null" />.
    /// Shown as stated, never as an identity: the identity is <see cref="User" />. Added in 4.9.
    /// </summary>
    public string? Client { get; init; }
}

internal sealed class DashboardActionLogService
{
    /// <summary>How many actions the log keeps, which the Action Log page says.</summary>
    internal const int Capacity = 250;

    private readonly List<DashboardActionLogEntry> entries = [];
    private readonly Lock syncRoot = new();
    private readonly int maxEntries = Capacity;

    /// <summary>
    /// Keeps one action, dropping the oldest once the bound is reached.
    /// </summary>
    /// <remarks>
    /// The finished entry rather than its fields: who took the action and what the last listing said about
    /// the scheduler are a circuit's, and this store is the process's. <see cref="DashboardActionLog" /> is
    /// the scoped thing that knows both and builds one.
    /// </remarks>
    public void Record(DashboardActionLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (syncRoot)
        {
            entries.Insert(0, entry);
            if (entries.Count > maxEntries)
            {
                entries.RemoveRange(maxEntries, entries.Count - maxEntries);
            }
        }
    }

    public IReadOnlyList<DashboardActionLogEntry> GetLatest(int maxCount = 25) => GetLatest(schedulerName: null, maxCount);

    /// <summary>
    /// The latest <paramref name="maxCount" /> entries for <paramref name="schedulerName" />, newest first;
    /// every scheduler's when it is <see langword="null" /> or blank.
    /// </summary>
    /// <remarks>
    /// Filtered before the count is taken. The log is one list for every scheduler in the process, so taking
    /// the latest entries first left a page with few or none once another scheduler had been busier.
    /// </remarks>
    public IReadOnlyList<DashboardActionLogEntry> GetLatest(string? schedulerName, int maxCount) => GetLatest(schedulerName, via: null, maxCount);

    /// <summary>
    /// The latest <paramref name="maxCount" /> entries for <paramref name="schedulerName" /> that came through
    /// <paramref name="via" />, newest first; every surface's when it is <see langword="null" />.
    /// </summary>
    /// <remarks>
    /// Filtered before the count is taken, as the scheduler is: a script that changes things often would
    /// otherwise push the page's own entries off the first page of a filter that asked for them.
    /// </remarks>
    public IReadOnlyList<DashboardActionLogEntry> GetLatest(string? schedulerName, OperatorChannel? via, int maxCount)
    {
        int safeMaxCount = Math.Clamp(maxCount, 1, maxEntries);
        bool everyScheduler = string.IsNullOrWhiteSpace(schedulerName);
        lock (syncRoot)
        {
            return entries
                .Where(entry => everyScheduler || string.Equals(entry.SchedulerName, schedulerName, StringComparison.OrdinalIgnoreCase))
                .Where(entry => via is null || entry.Via == via)
                .Take(safeMaxCount)
                .ToList();
        }
    }
}
