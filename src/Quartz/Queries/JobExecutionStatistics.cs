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
/// A scheduler's jobs ranked by their runs: the ones that failed most, or that ran longest in total.
/// </summary>
/// <seealso cref="Extensibility.IExecutionHistoryStore.QueryJobExecutionStatistics" />
public sealed record JobExecutionStatistics
{
    /// <summary>
    /// The jobs, in the query's <see cref="JobExecutionStatisticsQuery.Order" />, at most
    /// <see cref="JobExecutionStatisticsQuery.Take" /> of them.
    /// </summary>
    public List<JobExecutionStatisticsEntry> Jobs { get; init; } = [];

    /// <summary>
    /// Whether the store stopped reading before it had counted every matching run, so the ranking is over the
    /// newest runs only.
    /// </summary>
    /// <remarks>
    /// The default implementation reads newest first and stops at <see cref="ExecutionStatistics.DefaultRowLimit" />.
    /// The shipped stores count every run and never set it.
    /// </remarks>
    public bool Truncated { get; init; }
}
