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

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz;

/// <summary>
/// A scheduler's own execution history, for code that holds the scheduler and not the container it was built
/// in (#4584).
/// </summary>
/// <remarks>
/// An extension rather than an <see cref="IScheduler" /> member, as <see cref="SchedulerJobHealthExtensions" /> is:
/// the scheduler Quartz builds answers from its own process, a scheduler reached over HTTP or through a dashboard
/// agent answers with a reader of its host's history, and every other scheduler answers <see langword="null" />.
/// </remarks>
public static class SchedulerExecutionHistoryExtensions
{
    /// <summary>
    /// The store that holds what <paramref name="scheduler" /> has run and missed, or <see langword="null" /> when
    /// it keeps no history.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is the store the scheduler's recorder writes, and the one <c>GetJobHealth</c> and <c>TriggerJobAndWait</c>
    /// read: the in-memory history of <c>AddQuartzExecutionHistory()</c>, or the database history of
    /// <c>UsePersistentStore(store =&gt; store.UseExecutionHistory())</c>. For a scheduler built by <c>AddQuartz</c>
    /// it is the <see cref="IExecutionHistoryStore" /> the container resolves for that scheduler, and the one the
    /// dashboard and the HTTP API read. A scheduler built by <c>QuartzSchedulerBuilder</c> answers the same way.
    /// </para>
    /// <para>
    /// A scheduler reached over HTTP or through a dashboard agent answers with a reader of its host's history, whose
    /// writers throw <see cref="NotSupportedException" />. A cluster target answers with the member it prefers when
    /// asked: the dashboard re-elects that member each round and builds a new target, so a target held across a
    /// re-election keeps answering with the member it was built over. A dashboard window onto an attached store
    /// answers with the history the dashboard reads for it, when the store was attached with
    /// <c>UseExecutionHistory()</c>. That history, and a cluster observer's, only reads: it applies only the ages the
    /// application stated in <see cref="ExecutionHistoryOptions" />, and refuses writes.
    /// </para>
    /// <para>
    /// <see langword="null" /> when the scheduler has no recorder, while
    /// <see cref="ExecutionHistoryOptions.MaxEntriesPerScheduler" /> is <c>0</c>, and for a scheduler of any other
    /// kind, a wrapper ending in one included. It does not throw for a kind that cannot answer.
    /// </para>
    /// <para>
    /// The store belongs to the scheduler, not to the caller:
    /// </para>
    /// <list type="bullet">
    ///   <item><description>
    ///   Pass <see cref="IScheduler.SchedulerName" /> on every read. The in-memory history keeps every scheduler of
    ///   the container in one store, and the database history every scheduler of the database.
    ///   </description></item>
    ///   <item><description>
    ///   Do not write to it. A row added here is read as a run the scheduler made: by <c>GetJobHealth</c>, the job's
    ///   run status, the health check, the dashboard and, with the database history, every node. The database
    ///   history of a cluster observer (<c>UseClusterObserver()</c>) or a dashboard window refuses the write with
    ///   <see cref="NotSupportedException" />, since it only reads. On any other process a write to the database
    ///   history starts this process's sweep of the shared tables, which from then on may delete rows the nodes still
    ///   keep: it sweeps by this process's <see cref="ExecutionHistoryOptions" />, 24 hours by default.
    ///   </description></item>
    ///   <item><description>
    ///   Do not dispose it. It lives as long as the scheduler's container, and the recorder writes to it until then.
    ///   </description></item>
    /// </list>
    /// <para>
    /// Asynchronous because the <see cref="IScheduler" /> a container injects builds its scheduler at first use, and
    /// the answer is that scheduler's. A scheduler that already exists answers without waiting.
    /// </para>
    /// </remarks>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    public static ValueTask<IExecutionHistoryStore?> GetExecutionHistoryStore(
        this IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);

        return scheduler is IExecutionHistoryScheduler answering
            ? answering.GetExecutionHistoryStore(cancellationToken)
            : new ValueTask<IExecutionHistoryStore?>((IExecutionHistoryStore?) null);
    }
}
