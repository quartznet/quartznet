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
/// An exception that can be thrown by a <see cref="IJob" />
/// to indicate to the Quartz <see cref="IScheduler" /> that an error
/// occurred while executing, and whether or not the <see cref="IJob" /> requests
/// to be re-fired immediately (using the same <see cref="IJobExecutionContext" />),
/// or whether it wants to be unscheduled.
/// </summary>
/// <remarks>
/// <para>
/// The instructions to the scheduler are init-only properties, set with an object
/// initializer:
/// </para>
/// <code>
/// throw new JobExecutionException(ex) { RefireImmediately = true };
/// </code>
/// <para>
/// Note that if the flag for 'refire immediately' is set, the flags for
/// unscheduling the Job are ignored.
/// </para>
/// <para>
/// The type is <see langword="sealed" />, and deliberately: what it says is three instructions to the
/// scheduler, and the scheduler reads exactly those three. A subclass adding a fourth would be a
/// directive nothing acts on, and a framework that subclassed it did so to carry its own state past the
/// scheduler to its own listener. <see cref="Exception.Data" /> is the supported carrier for that. An
/// instance a job throws is handed to <see cref="IJobListener.JobWasExecuted" /> unchanged — the run
/// shell only fills in <see cref="JobDetail" /> — so whatever is in <see cref="Exception.Data" /> is
/// there when the listener reads it:
/// </para>
/// <code>
/// throw new JobExecutionException("import failed", ex) { Data = { ["tenant"] = tenantId } };
/// </code>
/// <para>
/// Wrapping an exception of your own as the cause carries typed state just as well:
/// <c>throw new JobExecutionException(new ImportFailed(tenantId));</c>, read back with
/// <c>jobException.InnerException is ImportFailed failure</c>. An exception that is <em>not</em> a
/// <see cref="JobExecutionException" /> reaches the listener two hops down instead, wrapped as
/// <c>JobExecutionException</c> → <c>JobExecutionProcessException</c> → your exception, so a listener
/// that wants either shape unwraps until it finds what it knows. A failure the job reported through
/// <see cref="JobRunReport.Failed" /> without throwing reaches it as <c>JobExecutionException</c> →
/// <see cref="JobReportedFailureException" />, with the report's summary as the message. A firing that ran
/// past its job timeout reaches it as <c>JobExecutionException</c> → <see cref="JobTimeoutException" />,
/// which carries the budget, with the timeout's sentence as both messages and the job's
/// <see cref="OperationCanceledException" />, when it threw one, under the timeout: test
/// <c>jobException.InnerException is JobTimeoutException</c>, not the base exception.
/// </para>
/// </remarks>
/// <seealso cref="IJob" />
/// <seealso cref="IJobExecutionContext" />
/// <seealso cref="SchedulerException" />
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
public sealed class JobExecutionException : SchedulerException
{
    /// <summary>
    /// Create a JobExecutionException.
    /// </summary>
    public JobExecutionException()
    {
    }

    /// <summary>
    /// Create a JobExecutionException, with the given cause.
    /// </summary>
    /// <param name="innerException">The cause.</param>
    public JobExecutionException(Exception innerException) : base(innerException)
    {
    }

    /// <summary>
    /// Create a JobExecutionException, with the given message.
    /// </summary>
    public JobExecutionException(string message) : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobExecutionException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The original cause.</param>
    public JobExecutionException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>
    /// Whether the firing trigger should be unscheduled.
    /// </summary>
    public bool UnscheduleFiringTrigger { get; init; }

    /// <summary>
    /// Whether all triggers of the job should be unscheduled.
    /// </summary>
    public bool UnscheduleAllTriggers { get; init; }

    /// <summary>
    /// Whether the job should be re-fired immediately with the same
    /// <see cref="IJobExecutionContext" />.
    /// </summary>
    public bool RefireImmediately { get; init; }

    /// <summary>
    /// Gets the <see cref="IJobDetail"/> of the job that was being executed
    /// when the exception was thrown. This is set automatically by the scheduler.
    /// </summary>
    public IJobDetail? JobDetail { get; internal set; }

    /// <summary>
    /// Whether the run shell caught this instance from the job, as opposed to building it: what tells
    /// <see cref="FromReport" />'s result handed over for a reported failure from the same object thrown.
    /// </summary>
    internal bool ThrownByJob { get; set; }

    /// <summary>
    /// What <see cref="IJobListener.JobWasExecuted" /> is handed for a run whose report says it failed and that
    /// threw nothing: a <see cref="JobExecutionException" /> whose message is the report's summary, whose
    /// <see cref="Exception.InnerException" /> is a <see cref="JobReportedFailureException" /> carrying the report,
    /// and whose <see cref="JobDetail" /> is <paramref name="jobDetail" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The run shell builds the exception it hands the listeners with this method, so a test of a listener or of a
    /// retry policy builds exactly what the scheduler hands it. The message is the summary as recorded, a tally of
    /// failed <see cref="IJobRunReport.Items" /> first, or <see cref="JobReportedFailureException" />'s fixed sentence
    /// when there is no summary. The result of <paramref name="report" /> is not checked: the scheduler calls this
    /// only for <see cref="JobRunResult.Failed" />.
    /// </para>
    /// <para>
    /// A job reports a failure by setting <see cref="IJobExecutionContext.Result" />, not by throwing this. One that
    /// throws it threw: the failure is retried, and recorded and traced with its exception, as any thrown
    /// <see cref="JobExecutionException" /> is.
    /// </para>
    /// </remarks>
    /// <param name="report">The report the job set, whose result is <see cref="JobRunResult.Failed" />.</param>
    /// <param name="jobDetail">The job that ran.</param>
    /// <returns>A new exception, never thrown.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="report" /> or <paramref name="jobDetail" /> is <see langword="null" />.</exception>
    public static JobExecutionException FromReport(IJobRunReport report, IJobDetail jobDetail)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(jobDetail);

        JobReportedFailureException failure = new(report);
        return new JobExecutionException(failure.Message, failure)
        {
            JobDetail = jobDetail
        };
    }

    /// <summary>
    /// What the timeout middleware <c>AddJobTimeout</c> registers raises for a firing that ran past its budget: a
    /// <see cref="JobExecutionException" /> whose message names the job, the fire instance and the budget, whose
    /// <see cref="Exception.InnerException" /> is a <see cref="JobTimeoutException" /> with the same message carrying
    /// <paramref name="timeout" />, and whose <see cref="JobDetail" /> is the firing's job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The middleware builds what it throws with this method, whether the job stopped or swallowed its cancellation
    /// and returned, so a test of a listener or of a retry policy builds exactly what the scheduler hands it.
    /// </para>
    /// <para>
    /// A job that throws this itself threw an ordinary <see cref="JobExecutionException" /> whose cause names a
    /// timeout: it is retried, recorded and traced under <see cref="JobTimeoutException" /> as the middleware's is,
    /// but nothing interrupted the firing, so
    /// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> still answers
    /// <see cref="FiringCancellationCause.None" /> for it.
    /// </para>
    /// </remarks>
    /// <param name="timeout">The budget the firing was allowed and ran past.</param>
    /// <param name="context">The firing.</param>
    /// <param name="cancellation">
    /// The <see cref="OperationCanceledException" /> the job threw when its token was cancelled, kept under the
    /// <see cref="JobTimeoutException" /> for its stack trace, or <see langword="null" /> for a job that returned.
    /// </param>
    /// <returns>A new exception.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeout" /> is zero or negative, which is no timeout.
    /// </exception>
    public static JobExecutionException FromTimeout(TimeSpan timeout, IJobExecutionContext context, OperationCanceledException? cancellation = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(context);

        IJobDetail jobDetail = context.JobDetail;
        string message = $"Job {jobDetail.Key} timed out: fire instance {context.FireInstanceId} was allowed {timeout} and was interrupted when it ran longer.";
        return new JobExecutionException(message, new JobTimeoutException(message, timeout, cancellation))
        {
            JobDetail = jobDetail
        };
    }

    /// <summary>
    /// Creates and returns a string representation of the current exception.
    /// </summary>
    /// <returns>
    /// A string representation of the current exception.
    /// </returns>
    /// <PermissionSet><IPermission class="System.Security.Permissions.FileIOPermission, mscorlib, Version=2.0.3600.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" version="1" PathDiscovery="*AllFiles*"/></PermissionSet>
    public override string ToString()
        => $"Parameters: refire = {RefireImmediately}, unscheduleFiringTrigger = {UnscheduleFiringTrigger}, unscheduleAllTriggers = {UnscheduleAllTriggers} {Environment.NewLine} {base.ToString()}";
}