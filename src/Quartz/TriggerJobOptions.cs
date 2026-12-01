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

using Quartz.Core;

namespace Quartz;

/// <summary>
/// What a manual firing says about itself besides being one: its own job data, who asked for it, and the key
/// its trigger is stored under (#4504).
/// </summary>
/// <remarks>
/// <para>
/// Taken by the <c>TriggerJob</c> and <c>TriggerJobAndWait</c> overloads of <see cref="SchedulerJobExtensions" />
/// and <see cref="SchedulerWaitExtensions" />. Grown by <c>init</c> properties. <see langword="default" /> is
/// <see cref="IScheduler.TriggerJob" /> with no data.
/// </para>
/// <para>
/// The requester goes on the firing trigger's own <see cref="JobDataMap" />, beside the manual mark, so every
/// store keeps it and every retry and recovery of the firing carries it. It reads through
/// <see cref="IJobExecutionContext.MergedJobDataMap" /> like the mark does.
/// </para>
/// </remarks>
/// <seealso cref="FiringOccurrence.RequestedBy" />
/// <seealso cref="ExecutionHistoryEntry.RequestedBy" />
public readonly record struct TriggerJobOptions
{
    /// <summary>
    /// The longest <see cref="RequestedBy" /> kept, in UTF-16 code units; a longer one is cut, never between the
    /// two halves of a surrogate pair. The same as <see cref="PauseDetails.MaxRequestedByLength" />.
    /// </summary>
    public const int MaxRequestedByLength = PauseDetails.MaxRequestedByLength;

    /// <summary>
    /// The firing's own job data, copied onto its trigger; the map passed in is left as it was.
    /// <see langword="null" /> for none.
    /// </summary>
    public JobDataMap? Data { get; init; }

    /// <summary>
    /// Who asked for the run: a user name, or an application's own audit entry id. Opaque to Quartz, cut to
    /// <see cref="MaxRequestedByLength" />, and recorded as <see cref="FiringOccurrence.RequestedBy" /> and
    /// <see cref="ExecutionHistoryEntry.RequestedBy" />. Blank records nobody.
    /// </summary>
    public string? RequestedBy { get; init; }

    /// <summary>
    /// The key the firing's trigger is stored under, refused with <see cref="ObjectAlreadyExistsException" />
    /// when one is already stored, as the named-key
    /// <see cref="SchedulerJobExtensions.TriggerJob(IScheduler, JobKey, JobDataMap?, TriggerKey, CancellationToken)" />
    /// does; <see langword="null" /> for a generated <c>MT_</c> key.
    /// </summary>
    public TriggerKey? TriggerKey { get; init; }

    /// <summary>
    /// The map the firing's trigger carries: a copy of <see cref="Data" /> with the requester stamped on it. A
    /// requester <see cref="Data" /> carried is replaced, or removed when <see cref="RequestedBy" /> is blank.
    /// </summary>
    /// <returns><see langword="null" /> when there is nothing to carry, so the firing is the one with no data.</returns>
    internal JobDataMap? TriggerData()
    {
        string? requester = ManualFiring.Requester(RequestedBy);
        if (Data is null && requester is null)
        {
            return null;
        }

        JobDataMap map = Data is null ? new JobDataMap() : new JobDataMap((IDictionary<string, object?>) Data);
        ManualFiring.StampRequester(map, requester);
        return map;
    }

    /// <summary>
    /// <see cref="TriggerData()" /> with <paramref name="input" /> under <see cref="SchedulerConstants.JobInput" />,
    /// as <see cref="SchedulerJobExtensions.TriggerJob{TInput}(IScheduler, JobKey, TInput, CancellationToken)" />
    /// puts it.
    /// </summary>
    internal JobDataMap TriggerData<TInput>(TInput input)
    {
        JobDataMap map = TriggerData() ?? new JobDataMap();
        map[SchedulerConstants.JobInput] = input;
        return map;
    }
}
