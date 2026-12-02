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

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Quartz;

/// <summary>
/// Declares on a job that it must have succeeded recently, and reads that declaration back (#4502).
/// </summary>
/// <remarks>
/// <para>
/// The window belongs to the job, not to its type: the same type can run hourly for one tenant and nightly for
/// another. So it is stored in the job's data map, under <see cref="SchedulerConstants.SuccessWithin" /> and
/// <see cref="SchedulerConstants.SuccessWithinStatus" />, as strings. That travels with the stored job through
/// every store, serializer and wire format, and every node and reader of a cluster sees it. A job that clears
/// its own data map loses it.
/// </para>
/// <para>
/// The health check, the dashboard, the HTTP API and MCP all judge it, through
/// <see cref="SchedulerJobHealthExtensions.GetJobHealth" />. A
/// <see cref="QuartzHealthCheckOptions.RequiredJobs" /> entry for the same job wins over the declaration:
/// configuration overrides code.
/// </para>
/// </remarks>
public static class JobSuccessRequirementExtensions
{
    /// <summary>
    /// Requires the job to have succeeded within <paramref name="within" />, replacing any requirement the
    /// builder already declared.
    /// </summary>
    /// <param name="builder">The job being built.</param>
    /// <param name="within">How long ago its last success may have fired. Must be positive.</param>
    /// <param name="status">
    /// What the job is while the requirement is not met: <see cref="HealthStatus.Degraded" /> or
    /// <see cref="HealthStatus.Unhealthy" />.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="within" /> is not positive, or <paramref name="status" /> is <see cref="HealthStatus.Healthy" />.
    /// </exception>
    public static JobBuilder<TJob> RequireSuccessWithin<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this JobBuilder<TJob> builder,
        TimeSpan within,
        HealthStatus status = HealthStatus.Degraded) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        Check(within, status);

        return builder
            .UsingJobData(SchedulerConstants.SuccessWithin, Format(within))
            .UsingJobData(SchedulerConstants.SuccessWithinStatus, status.ToString());
    }

    /// <inheritdoc cref="RequireSuccessWithin{TJob}(JobBuilder{TJob}, TimeSpan, HealthStatus)" path="/summary|/exception" />
    /// <param name="configurator">The job being configured.</param>
    /// <param name="within">How long ago its last success may have fired. Must be positive.</param>
    /// <param name="status">
    /// What the job is while the requirement is not met: <see cref="HealthStatus.Degraded" /> or
    /// <see cref="HealthStatus.Unhealthy" />.
    /// </param>
    public static IJobConfigurator<TJob> RequireSuccessWithin<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IJobConfigurator<TJob> configurator,
        TimeSpan within,
        HealthStatus status = HealthStatus.Degraded) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(configurator);
        Check(within, status);

        return configurator
            .UsingJobData(SchedulerConstants.SuccessWithin, Format(within))
            .UsingJobData(SchedulerConstants.SuccessWithinStatus, status.ToString());
    }

    /// <summary>
    /// The success window declared on the job, or <see langword="null" /> when it declares none.
    /// </summary>
    /// <remarks>
    /// A window that does not parse, or is not positive, reads as no requirement. A status that does not name
    /// <see cref="HealthStatus.Unhealthy" /> reads as <see cref="HealthStatus.Degraded" />.
    /// </remarks>
    /// <param name="job">The job.</param>
    public static JobSuccessRequirement? GetSuccessRequirement(this IJobDetail job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return Read(job.JobDataMap);
    }

    /// <summary>
    /// The requirement a job data map declares, by <see cref="GetSuccessRequirement" />'s rules.
    /// </summary>
    internal static JobSuccessRequirement? Read(JobDataMap? map)
    {
        if (map is null
            || !map.TryGetValue(SchedulerConstants.SuccessWithin, out object? stored)
            || stored is not string text
            || !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out TimeSpan within)
            || within <= TimeSpan.Zero)
        {
            return null;
        }

        HealthStatus status = map.TryGetValue(SchedulerConstants.SuccessWithinStatus, out object? named)
                              && named is string name
                              && string.Equals(name, nameof(HealthStatus.Unhealthy), StringComparison.OrdinalIgnoreCase)
            ? HealthStatus.Unhealthy
            : HealthStatus.Degraded;

        return new JobSuccessRequirement(within, status);
    }

    private static string Format(TimeSpan within) => within.ToString("c", CultureInfo.InvariantCulture);

    private static void Check(TimeSpan within, HealthStatus status)
    {
        if (within <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(within), within, "The window a job must have succeeded within must be positive.");
        }

        if (status is not (HealthStatus.Degraded or HealthStatus.Unhealthy))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "A job that has not succeeded within its window is Degraded or Unhealthy; Healthy would never report it.");
        }
    }
}
