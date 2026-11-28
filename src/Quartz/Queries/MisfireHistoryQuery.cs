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

namespace Quartz;

/// <summary>
/// One page of the misfires of a scheduler, optionally narrowed by node, trigger, job and reason.
/// </summary>
/// <remarks>
/// <inheritdoc cref="ExecutionHistoryQuery" path="/remarks" />
/// </remarks>
public sealed record MisfireHistoryQuery : PagedQuery
{
    /// <summary>
    /// The scheduler whose misfires to list. Required: a store keeps every scheduler's rows together.
    /// </summary>
    public required string SchedulerName { get; init; }

    /// <summary>
    /// The node whose misfires to list, or <see langword="null" /> for every node's.
    /// </summary>
    public string? SchedulerInstanceId { get; init; }

    /// <summary>
    /// Lists only the misfires whose trigger key matches this, or every trigger's when null.
    /// </summary>
    public string? TriggerContains { get; init; }

    /// <summary>
    /// Lists only the misfires of triggers pointing at this job, matched exactly, or every job's when
    /// null. A row whose <see cref="MisfireHistoryEntry.JobKey" /> is null never matches.
    /// </summary>
    public JobKey? Job { get; init; }

    /// <summary>
    /// Lists only the misfires of this trigger, matched exactly, or every trigger's when null.
    /// </summary>
    public TriggerKey? Trigger { get; init; }

    /// <summary>
    /// Whether <see cref="Trigger" /> also lists the misfires of the slots backfilled for it. Ignored when
    /// <see cref="Trigger" /> is null.
    /// </summary>
    /// <remarks>
    /// As <see cref="ExecutionHistoryQuery.IncludeBackfills" />: a slot an overlap policy skipped or a listener
    /// vetoed is recorded under the slot's own trigger key.
    /// </remarks>
    public bool IncludeBackfills { get; init; }

    /// <summary>
    /// Lists only the misfires whose <see cref="MisfireHistoryEntry.Reason" /> is one of these, or every
    /// reason when null. An empty set lists nothing.
    /// </summary>
    /// <remarks>
    /// The HTTP API's misfire listing asks its store for the reasons a 4.3 client can read unless the
    /// request names others, so that such a client never receives <see cref="MisfireReason.Vetoed" />.
    /// </remarks>
    public IReadOnlyCollection<MisfireReason>? Reasons { get; init; }
}
