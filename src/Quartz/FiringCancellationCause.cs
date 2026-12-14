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
/// Why a firing's <see cref="IJobExecutionContext.CancellationToken" /> was signalled, as
/// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> answers it.
/// </summary>
/// <remarks>
/// <para>
/// The first request to stop a firing decides: a shutdown that reaches a firing a caller has already
/// interrupted leaves it <see cref="Interrupt" />, and a timeout that expires on a firing the shutdown has
/// already cancelled leaves it <see cref="Shutdown" />.
/// </para>
/// <para>
/// Values are only ever appended, so a <c>switch</c> over this enum keeps a default arm.
/// </para>
/// </remarks>
public enum FiringCancellationCause
{
    /// <summary>
    /// The token has not been signalled.
    /// </summary>
    None = 0,

    /// <summary>
    /// A caller interrupted the firing: <see cref="IScheduler.Interrupt(JobKey, CancellationToken)" />,
    /// <see cref="IScheduler.InterruptFireInstance" />, the dashboard, the HTTP API or MCP, or a fire that an
    /// <see cref="OverlapPolicy.CancelPrevious" /> trigger made. An interrupt asked of a firing another node of a
    /// cluster runs is this too, on the node that runs it.
    /// </summary>
    Interrupt = 1,

    /// <summary>
    /// The scheduler's shutdown signalled it, as <see cref="QuartzSchedulerOptions.ShutdownJobInterruption" />
    /// decides. A firing then handed back for recovery is still this: the hand-back is what happened next, not
    /// why the token was signalled.
    /// </summary>
    Shutdown = 2,

    /// <summary>
    /// The firing ran past its job timeout, and the middleware <c>AddJobTimeout</c> registers interrupted it. The
    /// firing fails with a <see cref="JobExecutionException" /> whose <see cref="Exception.InnerException" /> is a
    /// <see cref="JobTimeoutException" />.
    /// </summary>
    Timeout = 3,

    /// <summary>
    /// Something other than Quartz signalled it: the token a context built with
    /// <see cref="Extensibility.JobExecutionContextBuilder.WithCancellation" /> was linked to, or whatever signals the
    /// token of a context Quartz did not build.
    /// </summary>
    External = 4
}
