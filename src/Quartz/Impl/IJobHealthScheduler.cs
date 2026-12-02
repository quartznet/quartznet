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

namespace Quartz.Impl;

/// <summary>
/// A scheduler that can say which of its jobs need attention (#4502).
/// </summary>
/// <remarks>
/// <para>
/// What <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> needs and no <see cref="IScheduler" /> member
/// says. The scheduler Quartz builds answers through its process's shared evaluator, and <c>HttpScheduler</c> asks
/// its host, which answers with its own requirements and its own first-evaluation instants.
/// </para>
/// <para>
/// Internal, as <see cref="IFiringWaitingScheduler" /> is: the scheduler Quartz builds, the container's
/// <see cref="IScheduler" />, <see cref="DelegatingScheduler" /> and <c>HttpScheduler</c> implement it, and the
/// extension is the one caller. A scheduler without it is refused with <see cref="NotSupportedException" />.
/// </para>
/// </remarks>
internal interface IJobHealthScheduler
{
    /// <summary>
    /// Which jobs need attention, and why, by <see cref="SchedulerJobHealthExtensions.GetJobHealth" />'s rules.
    /// </summary>
    /// <param name="query">Which jobs to answer for.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    ValueTask<List<JobHealth>> GetJobHealth(JobHealthQuery query, CancellationToken cancellationToken = default);
}
