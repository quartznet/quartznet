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
/// What a start does with a declared trigger whose key the store already holds.
/// </summary>
/// <remarks>
/// <para>
/// Said for every declared trigger with <see cref="SchedulingOptions.ExistingTriggers" />, and for one with
/// <see cref="ITriggerConfigurator{TJob}.WithExistingTriggerHandling" /> or the <c>ExistingTriggerHandling</c> key
/// of a <c>Quartz:Schedule</c> trigger, which wins over the scheduler's answer in either direction. It decides
/// triggers only: a declared job whose key is stored is still replaced, passed over or refused as
/// <see cref="SchedulingOptions.OverwriteExistingData" /> and <see cref="SchedulingOptions.IgnoreDuplicates" /> say.
/// </para>
/// <para>
/// A declared trigger the store does not hold is created whatever this says, one an operator deleted included.
/// The XML and JSON scheduling files do not read it: their own processing directives decide for what they declare.
/// </para>
/// </remarks>
public enum ExistingTriggerHandling
{
    /// <summary>
    /// As <see cref="SchedulingOptions.OverwriteExistingData" /> and <see cref="SchedulingOptions.IgnoreDuplicates" />
    /// say, for the trigger as for its job: replaced, passed over, or refused. On a trigger, the scheduler's
    /// <see cref="SchedulingOptions.ExistingTriggers" />. What every start did before 4.11.
    /// </summary>
    Default = 0,

    /// <summary>
    /// The declaration is stored over the stored trigger at every start, as
    /// <see cref="SchedulingOptions.OverwriteExistingData" /> stores it: the trigger keeps its run state and a pause,
    /// and a change made to it since the last start is undone.
    /// </summary>
    Replace = 1,

    /// <summary>
    /// The stored trigger is left as it is: its schedule, state, pause, data and calendar, and the job it fires. The
    /// declaration is stored only when no trigger of its key is, so a trigger is the code's until its first start and
    /// the operator's after it.
    /// </summary>
    Keep = 2,
}
