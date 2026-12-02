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
/// A job's requirement to have succeeded recently: its last success fired within <see cref="Within" /> of now.
/// While it has not, the job is <see cref="Status" />.
/// </summary>
/// <remarks>
/// <para>
/// Declared on the job with <c>RequireSuccessWithin</c>, which stores it in the job's data map, or for a job in
/// the health check's <see cref="QuartzHealthCheckOptions.RequiredJobs" />; the configured entry wins for its
/// job. <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> judges it, as the health check does.
/// </para>
/// <para>
/// A skipped run counts as a success. A job with no recorded success is judged from the first time the
/// process evaluated it.
/// </para>
/// </remarks>
/// <param name="Within">How long ago the job's last success may have fired. Positive.</param>
/// <param name="Status">
/// What the job is while the requirement is not met: <see cref="HealthStatus.Degraded" /> or
/// <see cref="HealthStatus.Unhealthy" />.
/// </param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct JobSuccessRequirement(TimeSpan Within, HealthStatus Status);
