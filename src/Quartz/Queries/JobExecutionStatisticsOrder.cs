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
/// What a ranking of jobs by their runs puts first.
/// </summary>
/// <remarks>
/// Jobs that tie are ordered by group and then name.
/// </remarks>
/// <seealso cref="JobExecutionStatisticsQuery.Order" />
public enum JobExecutionStatisticsOrder
{
    /// <summary>
    /// The jobs with the most failed runs first. A job without a failed run is left out.
    /// </summary>
    MostFailures = 0,

    /// <summary>
    /// The jobs whose runs took the most time together first.
    /// </summary>
    LongestTotalDuration = 1
}
