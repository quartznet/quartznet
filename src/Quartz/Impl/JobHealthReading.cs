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
using Quartz.Diagnostics;
using Quartz.Extensibility;

namespace Quartz.Impl;

/// <summary>
/// Where a scheduler's job health is read: in this process for a scheduler of it, from its host for one reached
/// through a proxy (#4502).
/// </summary>
internal static class JobHealthReading
{
    /// <summary>
    /// A scheduler of this process, judged by its container's evaluator from the history its recorder writes.
    /// </summary>
    /// <exception cref="NotSupportedException">The scheduler records no execution history.</exception>
    public static ValueTask<List<JobHealth>> Local(IScheduler scheduler, QuartzSchedulerResources resources, JobHealthQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        IExecutionHistoryStore? history = resources.ExecutionHistory?.Invoke();
        if (history is null)
        {
            return ValueTask.FromException<List<JobHealth>>(KeepsNoHistory(scheduler.SchedulerName));
        }

        JobHealthSource source = resources.JobHealth;
        return source.Evaluator.Evaluate(scheduler, history, source.Configured(), query, cancellationToken);
    }

    /// <summary>
    /// The answer for a scheduler a carrier resolved: the HTTP API's, the agent's, MCP's and the dashboard's.
    /// </summary>
    /// <remarks>
    /// A scheduler reached through a proxy is asked through its route, so its host answers with its own
    /// requirements and first-evaluation instants. A scheduler of this process, a window onto an attached store
    /// included, is judged here from <paramref name="history" />, the history the carrier found for it, which is
    /// read only then.
    /// </remarks>
    /// <param name="scheduler">The scheduler the call resolved to.</param>
    /// <param name="history">The history the carrier finds for it.</param>
    /// <param name="query">Which jobs to answer for.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <exception cref="NotSupportedException">
    /// The history keeps no per-job status, the scheduler is of a kind that cannot answer, or its host is older
    /// than 4.10.
    /// </exception>
    public static ValueTask<List<JobHealth>> Read(
        IScheduler scheduler,
        Func<IExecutionHistoryStore> history,
        JobHealthQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(query);

        if (scheduler is IProxyScheduler || scheduler is not StdScheduler std)
        {
            return scheduler.GetJobHealth(query, cancellationToken);
        }

        JobHealthSource source = std.scheduler.resources.JobHealth;
        return source.Evaluator.Evaluate(scheduler, history(), source.Configured(), query, cancellationToken);
    }

    private static NotSupportedException KeepsNoHistory(string schedulerName)
    {
        return new NotSupportedException(
            $"The scheduler '{schedulerName}' keeps no execution history, so which of its jobs need attention cannot be "
            + "told: whether a job is failing and when it last succeeded are read from each job's run status there. Call "
            + "services.AddQuartzExecutionHistory() to keep it in memory, or UsePersistentStore(store => "
            + "store.UseExecutionHistory()) to keep it in the scheduler's database.");
    }
}
