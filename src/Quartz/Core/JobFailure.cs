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
/// What ended a job's run as a failure, read back out of the wrappers <see cref="JobRunShell" /> reports it in.
/// </summary>
/// <remarks>
/// <para>
/// The run shell reports an exception a job throws, other than a <see cref="JobExecutionException" />, as
/// <c>JobExecutionException</c> → <c>JobExecutionProcessException</c> → what the job threw, and both
/// wrappers say "Job threw an unhandled exception". That is true of every failure there is and tells a
/// reader nothing, so whatever names a failure — a history row, a job's status, a pause reason, the
/// <c>error.type</c> attribute — looks through that one shape here.
/// </para>
/// <para>
/// A failure the job reported through <see cref="JobRunReport.Failed" /> without throwing is handed to the
/// listeners as <c>JobExecutionException</c> → <see cref="JobReportedFailureException" />, built by
/// <see cref="Reported" />, and is looked through the same way.
/// </para>
/// </remarks>
internal static class JobFailure
{
    /// <summary>
    /// What ended the run: the cause under the run shell's two wrappers, the
    /// <see cref="JobReportedFailureException" /> under the wrapper of a reported failure, or
    /// <paramref name="exception" /> itself when it is in neither.
    /// </summary>
    /// <remarks>
    /// Only those exact shapes are peeled off. A <see cref="JobExecutionException" /> the job threw itself has no
    /// <see cref="JobExecutionProcessException" /> under it, so it is what the job chose to say; and the
    /// cause is never unwrapped further, because an <see cref="AggregateException" /> is what failed, not its
    /// children.
    /// </remarks>
    internal static Exception Thrown(Exception exception)
    {
        return exception switch
        {
            JobExecutionException { InnerException: JobExecutionProcessException { InnerException: { } thrown } } => thrown,
            JobExecutionException { InnerException: JobReportedFailureException reported } => reported,
            _ => exception
        };
    }

    /// <summary>
    /// The message of what ended the run: what the job threw, or the summary of the failure it reported.
    /// </summary>
    internal static string MessageOf(JobExecutionException exception) => Thrown(exception).Message;

    /// <summary>
    /// The full name of the type of what ended the run, so failures can be grouped by cause.
    /// </summary>
    internal static string TypeOf(JobExecutionException exception)
    {
        Type type = Thrown(exception).GetType();
        return type.FullName ?? type.Name;
    }

    /// <summary>
    /// Whether <paramref name="exception" /> is the run shell's account of a failure the job reported, rather
    /// than of one it threw.
    /// </summary>
    internal static bool IsReported(JobExecutionException exception) => exception.InnerException is JobReportedFailureException;

    /// <summary>
    /// What the listeners are handed for a run whose report says it failed and that threw nothing: a
    /// <see cref="JobExecutionException" /> with the summary as its message, whose cause is the never-thrown
    /// <see cref="JobReportedFailureException" /> carrying the report.
    /// </summary>
    /// <remarks>
    /// The shape <see cref="JobExecutionException" />'s remarks teach for a cause of another kind, so a listener
    /// written for a thrown failure reads this one too, and one that must tell them apart tests the cause.
    /// </remarks>
    /// <param name="report">The report the job set, whose result is <see cref="JobRunResult.Failed" />.</param>
    /// <param name="jobDetail">The job that ran, set as on an exception the job threw.</param>
    internal static JobExecutionException Reported(IJobRunReport report, IJobDetail jobDetail)
    {
        JobReportedFailureException failure = new(report);
        return new JobExecutionException(failure.Message, failure)
        {
            JobDetail = jobDetail
        };
    }
}
