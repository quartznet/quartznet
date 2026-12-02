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

using Quartz.Impl;

namespace Quartz;

/// <summary>
/// Which of a scheduler's jobs need attention, and why (#4502).
/// </summary>
/// <remarks>
/// <para>
/// One answer for every reader: the Quartz health check, the dashboard, the HTTP API and MCP all give it, from
/// the same rules. A job needs attention while it is failing, while a trigger of it is in
/// <see cref="TriggerState.Error" />, or while it is held to a <see cref="JobSuccessRequirement" /> and has not
/// succeeded within it.
/// </para>
/// <para>
/// An extension rather than an <see cref="IScheduler" /> member, as <see cref="SchedulerWaitExtensions" /> is: the
/// scheduler Quartz builds answers in its own process, and a scheduler reached over HTTP or through a dashboard
/// agent asks its host, which answers with its own requirements.
/// </para>
/// </remarks>
public static class SchedulerJobHealthExtensions
{
    /// <summary>
    /// Which jobs need attention, and why: the answer the Quartz health check, the dashboard, the HTTP API and
    /// MCP all give. Ordered gravest first, then by group and name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A job is <see cref="JobHealthReasonKind.Failing" /> while its latest occurrences failed for the last time,
    /// <see cref="JobHealthReasonKind.TriggerInError" /> for each trigger of it in
    /// <see cref="TriggerState.Error" />, both <see cref="Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded" />,
    /// and <see cref="JobHealthReasonKind.NoSuccessWithin" /> once its window has passed, with the requirement's
    /// status. A job with no recorded success is judged from the first time this process evaluated it.
    /// </para>
    /// <para>
    /// The run statuses are read from the scheduler's execution history, so with the history in the database
    /// they are the cluster's; the trigger states and the declared windows are the store's.
    /// </para>
    /// </remarks>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="query">Which jobs to answer for; every job that needs attention when <see langword="null" />.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">
    /// The scheduler is not one Quartz built, or its execution history keeps no per-job status:
    /// <c>AddQuartzExecutionHistory()</c> or <c>UseExecutionHistory()</c>. A scheduler reached over HTTP whose
    /// host is older than 4.10.
    /// </exception>
    public static ValueTask<List<JobHealth>> GetJobHealth(
        this IScheduler scheduler,
        JobHealthQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);

        return scheduler is IJobHealthScheduler answering
            ? answering.GetJobHealth(query ?? new JobHealthQuery(), cancellationToken)
            : ValueTask.FromException<List<JobHealth>>(CannotAnswer(scheduler));
    }

    /// <summary>
    /// The refusal of a scheduler that cannot say which of its jobs need attention.
    /// </summary>
    internal static NotSupportedException CannotAnswer(IScheduler scheduler)
    {
        return new NotSupportedException(
            $"The scheduler '{scheduler.SchedulerName}' is a {scheduler.GetType().Name}, which cannot say which of its jobs "
            + "need attention: only a scheduler Quartz built, or one reached through Quartz's HTTP client or a dashboard "
            + "agent, can.");
    }
}
