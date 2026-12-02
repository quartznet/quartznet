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
/// Why a job needs attention: the kind of a <see cref="JobHealthReason" />.
/// </summary>
/// <remarks>
/// A kind is appended and never renumbered. A reader meeting a name it does not know, from a newer host, leaves
/// that reason out and keeps the job's status.
/// </remarks>
public enum JobHealthReasonKind
{
    /// <summary>
    /// The job's latest occurrences failed for the last time: its <see cref="JobRunStatus.ConsecutiveFailures" />
    /// is above zero. A run that reported <see cref="JobRunReport.Failed" /> is one.
    /// </summary>
    Failing = 0,

    /// <summary>
    /// A trigger of the job is in <see cref="TriggerState.Error" />: the scheduler or its store could not start a
    /// firing of it, and it fires no more until <see cref="IScheduler.ResetTriggerFromErrorState" />.
    /// </summary>
    TriggerInError = 1,

    /// <summary>
    /// The job is held to a <see cref="JobSuccessRequirement" /> and its last success fired longer ago than the
    /// window allows.
    /// </summary>
    NoSuccessWithin = 2
}
