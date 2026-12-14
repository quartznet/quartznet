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

namespace Quartz.Core;

/// <summary>
/// Thrown by a job store whose start was cancelled, or ended by a shutdown, before it created anything. It
/// is an <see cref="OperationCanceledException" /> to the caller, so a cancelled start stays a cancellation,
/// and it fails the job store's step of the first start as any other failure does:
/// <see cref="QuartzScheduler.Start" /> runs that step again on the next start, as after a
/// <see cref="SchedulerStartRefusedException" />.
/// </summary>
internal sealed class SchedulerStartCancelledException : OperationCanceledException
{
    internal SchedulerStartCancelledException(string message, Exception? innerException, CancellationToken token)
        : base(message, innerException, token)
    {
    }
}
