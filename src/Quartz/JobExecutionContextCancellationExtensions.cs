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
/// Reads why a firing's cancellation token was signalled.
/// </summary>
/// <remarks>
/// An extension rather than a member of <see cref="IJobExecutionContext" />, so that every hand-written
/// context — a test double, an adapter — keeps compiling, and answers from what it already has.
/// </remarks>
/// <seealso cref="JobExecutionContextOccurrenceExtensions" />
public static class JobExecutionContextCancellationExtensions
{
    /// <summary>
    /// Why <see cref="IJobExecutionContext.CancellationToken" /> was signalled, or
    /// <see cref="FiringCancellationCause.None" /> while it has not been.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Readable inside the job from the moment the token is signalled, a callback registered on the token
    /// included, and in a listener after the run. The first request to stop the firing decides, and a later one
    /// of another kind changes nothing.
    /// </para>
    /// <para>
    /// A context Quartz did not build has nothing recorded: it answers <see cref="FiringCancellationCause.External" />
    /// when its token has been signalled and <see cref="FiringCancellationCause.None" /> when it has not.
    /// </para>
    /// </remarks>
    /// <param name="context">The firing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context" /> is <see langword="null" />.</exception>
    public static FiringCancellationCause GetCancellationCause(this IJobExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context is Impl.JobExecutionContextImpl built)
        {
            return built.CancellationCause;
        }

        return context.CancellationToken.IsCancellationRequested ? FiringCancellationCause.External : FiringCancellationCause.None;
    }
}
