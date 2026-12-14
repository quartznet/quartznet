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
/// A firing ran past its job timeout: the cause of the <see cref="JobExecutionException" /> the middleware
/// <c>AddJobTimeout</c> registers raises for it.
/// </summary>
/// <remarks>
/// <para>
/// Never thrown on its own. The middleware throws a <see cref="JobExecutionException" /> with the same message and
/// this as its <see cref="Exception.InnerException" />, so a handler written for any failure still sees one and the
/// trigger's retry policy still decides what happens next. A listener that has to tell a timeout apart tests
/// <c>jobException?.InnerException is JobTimeoutException timeout</c> and reads <see cref="Timeout" />.
/// </para>
/// <para>
/// Its constructor is internal. <see cref="JobExecutionException.FromTimeout" /> builds the pair, as the middleware
/// does, for a test of a listener or of a retry policy.
/// </para>
/// <para>
/// Its own <see cref="Exception.InnerException" /> is the <see cref="OperationCanceledException" /> the job threw
/// when its token was cancelled, whose stack trace says where the job was when it ran out of time. It is
/// <see langword="null" /> for a job that went on past its budget and returned without throwing. So
/// <see cref="Exception.GetBaseException" /> still answers "The operation was canceled." for a job that stopped:
/// test the type, not the base exception.
/// </para>
/// <para>
/// What names a failure looks through to it: the <c>error.type</c> of the span and of
/// <c>quartz.job.execution.duration</c> is <c>Quartz.JobTimeoutException</c>, and the execution history and the
/// pause a trigger's exhausted retries cause record its type and message.
/// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> answers
/// <see cref="FiringCancellationCause.Timeout" /> for the firing, unless something else asked it to stop first.
/// </para>
/// </remarks>
public sealed class JobTimeoutException : SchedulerException
{
    internal JobTimeoutException(string message, TimeSpan timeout, Exception? innerException)
        : base(message, innerException)
    {
        Timeout = timeout;
    }

    /// <summary>
    /// The budget the firing was allowed and ran past.
    /// </summary>
    public TimeSpan Timeout { get; }
}
