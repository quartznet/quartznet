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

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Quartz;

/// <summary>
/// Whether one job needs attention, and why: the answer of
/// <see cref="SchedulerJobHealthExtensions.GetJobHealth" />.
/// </summary>
public sealed record JobHealth
{
    /// <summary>
    /// The job.
    /// </summary>
    public required JobKey Job { get; init; }

    /// <summary>
    /// The gravest of <see cref="Reasons" />; <see cref="HealthStatus.Healthy" /> when there are none.
    /// </summary>
    public required HealthStatus Status { get; init; }

    /// <summary>
    /// Why the job is not healthy, gravest first; empty when it is.
    /// </summary>
    public required List<JobHealthReason> Reasons { get; init; }

    /// <summary>
    /// The window the job is held to: its own, or the health check's for it, which wins. <see langword="null" />
    /// when it is held to none.
    /// </summary>
    public JobSuccessRequirement? Requirement { get; init; }

    /// <summary>
    /// The run status the verdict was made from; <see langword="null" /> when no run of the job is recorded.
    /// </summary>
    public JobRunStatus? RunStatus { get; init; }
}
