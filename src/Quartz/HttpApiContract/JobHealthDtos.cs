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

namespace Quartz.HttpApiContract;

/// <summary>
/// One job's health on the wire: <see cref="JobHealth" /> with its statuses and kinds as names (#4502).
/// </summary>
/// <remarks>
/// <para>
/// Names rather than numbers, as every enum the API sends is spelled, but as strings rather than through a
/// converter: <see cref="HealthStatus" /> is not Quartz's, and a converter for it in the wire format would change
/// how a host's own endpoints render it.
/// </para>
/// <para>
/// A reader meeting a reason kind it does not know, from a newer host, leaves the reason out and keeps the job's
/// status; a status it does not know reads as <see cref="HealthStatus.Degraded" />.
/// </para>
/// </remarks>
internal sealed record JobHealthDto(
    KeyDto Job,
    string Status,
    JobHealthReasonDto[] Reasons,
    JobSuccessRequirementDto? Requirement,
    JobRunStatusDto? RunStatus)
{
    public static JobHealthDto Create(JobHealth health)
    {
        ArgumentNullException.ThrowIfNull(health);

        return new JobHealthDto(
            KeyDto.Create(health.Job),
            health.Status.ToString(),
            [.. health.Reasons.Select(JobHealthReasonDto.Create)],
            health.Requirement is { } requirement ? new JobSuccessRequirementDto(requirement.Within, requirement.Status.ToString()) : null,
            health.RunStatus is null ? null : JobRunStatusDto.Create(health.RunStatus));
    }

    /// <summary>
    /// The answer this carries, for the scheduler the route named.
    /// </summary>
    public JobHealth AsJobHealth(string schedulerName)
    {
        return new JobHealth
        {
            Job = Job.AsJobKey(),
            Status = ParseStatus(Status),
            Reasons = [.. (Reasons ?? []).Select(static reason => reason.AsReason()).OfType<JobHealthReason>()],
            Requirement = Requirement is { } requirement ? new JobSuccessRequirement(requirement.Within, ParseStatus(requirement.Status)) : null,
            RunStatus = RunStatus?.AsJobRunStatus(schedulerName)
        };
    }

    internal static HealthStatus ParseStatus(string? status)
    {
        return Enum.TryParse(status, ignoreCase: true, out HealthStatus parsed) && Enum.IsDefined(parsed) ? parsed : HealthStatus.Degraded;
    }
}

/// <summary>
/// One reason on the wire. Each member is <see cref="JobHealthReason" />'s of the same name.
/// </summary>
internal sealed record JobHealthReasonDto(
    string Kind,
    string Status,
    int ConsecutiveFailures,
    DateTimeOffset? LastFailedAtUtc,
    string? LastFailureMessage,
    KeyDto? Trigger,
    TimeSpan? SucceededWithin,
    DateTimeOffset? LastSucceededAtUtc,
    DateTimeOffset? JudgedFromUtc)
{
    public static JobHealthReasonDto Create(JobHealthReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return new JobHealthReasonDto(
            reason.Kind.ToString(),
            reason.Status.ToString(),
            reason.ConsecutiveFailures,
            reason.LastFailedAtUtc,
            reason.LastFailureMessage,
            reason.Trigger is null ? null : KeyDto.Create(reason.Trigger),
            reason.SucceededWithin,
            reason.LastSucceededAtUtc,
            reason.JudgedFromUtc);
    }

    /// <summary>
    /// The reason this carries, or <see langword="null" /> for a kind this reader does not know.
    /// </summary>
    public JobHealthReason? AsReason()
    {
        if (!Enum.TryParse(Kind, ignoreCase: false, out JobHealthReasonKind kind) || !Enum.IsDefined(kind))
        {
            return null;
        }

        return new JobHealthReason
        {
            Kind = kind,
            Status = JobHealthDto.ParseStatus(Status),
            ConsecutiveFailures = ConsecutiveFailures,
            LastFailedAtUtc = LastFailedAtUtc,
            LastFailureMessage = LastFailureMessage,
            Trigger = Trigger?.AsTriggerKey(),
            SucceededWithin = SucceededWithin,
            LastSucceededAtUtc = LastSucceededAtUtc,
            JudgedFromUtc = JudgedFromUtc
        };
    }
}

/// <summary>
/// A job's success window on the wire: <see cref="JobSuccessRequirement" /> with its status as a name.
/// </summary>
internal sealed record JobSuccessRequirementDto(TimeSpan Within, string Status);

/// <summary>
/// The jobs a health fetch answers for, and whether a job with nothing wrong is answered too.
/// </summary>
internal sealed record JobHealthFetchRequest(KeyDto[] Jobs, bool IncludeHealthy = false) : IValidatable
{
    public IEnumerable<string> Validate() => Jobs is null ? ["Missing job keys"] : Jobs.SelectMany(static x => x.Validate());
}
