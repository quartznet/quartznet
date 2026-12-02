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
/// Which jobs <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> answers for.
/// </summary>
public sealed record JobHealthQuery
{
    /// <summary>
    /// The jobs to answer for; <see langword="null" /> for every job of the scheduler.
    /// </summary>
    /// <remarks>
    /// A selection reads its jobs' declared windows fresh. Every job of the scheduler reads them from an index the
    /// process rebuilds at most once a minute, so a window declared on another node reaches that list within a
    /// minute.
    /// </remarks>
    public IReadOnlyCollection<JobKey>? Jobs { get; init; }

    /// <summary>
    /// Whether a job with nothing wrong is answered too. <see langword="false" /> by default: the answer is what
    /// needs attention.
    /// </summary>
    public bool IncludeHealthy { get; init; }
}
