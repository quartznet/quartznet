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
/// One job's runs, counted and timed: a row of <see cref="JobExecutionStatistics" />.
/// </summary>
/// <remarks>
/// The durations are over every run counted, whatever its result.
/// </remarks>
/// <param name="Job">The job.</param>
public sealed record JobExecutionStatisticsEntry(JobKey Job)
{
    /// <summary>How many runs the job had, every result included.</summary>
    public long RunCount { get; init; }

    /// <summary>
    /// How many of them were <see cref="JobRunResult.Failed" />, failures the trigger retried included.
    /// </summary>
    public long FailedCount { get; init; }

    /// <summary>How long the runs took together.</summary>
    public TimeSpan TotalDuration { get; init; }

    /// <summary>How long the longest run took.</summary>
    public TimeSpan MaxDuration { get; init; }

    /// <summary>
    /// How long a run took on average: <see cref="TotalDuration" /> over <see cref="RunCount" />, or zero without a run.
    /// </summary>
    public TimeSpan AverageDuration => RunCount == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(TotalDuration.Ticks / RunCount);
}
