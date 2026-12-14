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

namespace Quartz.Impl;

/// <summary>
/// A scheduler that can hand out its own execution history (#4584).
/// </summary>
/// <remarks>
/// <para>
/// What <see cref="SchedulerExecutionHistoryExtensions.GetExecutionHistoryStore" /> needs and no
/// <see cref="IScheduler" /> member says. The scheduler Quartz builds answers with the store its recorder writes,
/// and <c>HttpScheduler</c> with its reader of the host's history.
/// </para>
/// <para>
/// Internal, as <see cref="IJobHealthScheduler" /> is: the scheduler Quartz builds, the container's
/// <see cref="IScheduler" />, <see cref="DelegatingScheduler" /> and <c>HttpScheduler</c> implement it, and the
/// extension is the one caller. A scheduler without it answers <see langword="null" />.
/// </para>
/// </remarks>
internal interface IExecutionHistoryScheduler
{
    /// <summary>
    /// The scheduler's own execution history, or <see langword="null" /> when it keeps none.
    /// </summary>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<IExecutionHistoryStore?> GetExecutionHistoryStore(CancellationToken cancellationToken = default);
}
