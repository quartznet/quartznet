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
/// One reason a job needs attention. The members that belong to the other kinds are <see langword="null" /> or zero.
/// </summary>
public sealed record JobHealthReason
{
    /// <summary>
    /// What is wrong.
    /// </summary>
    public required JobHealthReasonKind Kind { get; init; }

    /// <summary>
    /// How grave it is: <see cref="HealthStatus.Degraded" /> for a failing job and a trigger in error, and the
    /// requirement's <see cref="JobSuccessRequirement.Status" /> for a passed window.
    /// </summary>
    public required HealthStatus Status { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.Failing" />: how many occurrences in a row have failed for the last time.
    /// </summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.Failing" />: when the latest failed run fired.
    /// </summary>
    public DateTimeOffset? LastFailedAtUtc { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.Failing" />: the latest failure's message, or the run's summary.
    /// </summary>
    public string? LastFailureMessage { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.TriggerInError" />: the trigger in <see cref="TriggerState.Error" />.
    /// </summary>
    public TriggerKey? Trigger { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.NoSuccessWithin" />: the window the job is held to.
    /// </summary>
    public TimeSpan? SucceededWithin { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.NoSuccessWithin" />: when the latest successful run fired, or
    /// <see langword="null" /> when none is recorded.
    /// </summary>
    public DateTimeOffset? LastSucceededAtUtc { get; init; }

    /// <summary>
    /// For <see cref="JobHealthReasonKind.NoSuccessWithin" />: the instant the window was counted from. That is
    /// the last success, or, with none recorded, when this process first evaluated the job.
    /// </summary>
    public DateTimeOffset? JudgedFromUtc { get; init; }
}
