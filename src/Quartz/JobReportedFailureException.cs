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
/// The failure a job reported through <see cref="JobRunReport.Failed" /> rather than threw: the cause of the
/// <see cref="JobExecutionException" /> that <see cref="IJobListener.JobWasExecuted" /> is handed for such a run.
/// </summary>
/// <remarks>
/// <para>
/// Never thrown, so it has no stack trace: the job ended the run as it meant to. Its message is the report's
/// <see cref="IJobRunReport.Summary" />, or a fixed sentence when the job gave none, and so is the message of the
/// <see cref="JobExecutionException" /> around it. A listener that has to tell a reported failure from a thrown
/// one tests <c>jobException.InnerException is JobReportedFailureException</c> and that
/// <c>jobException.StackTrace</c> is <see langword="null" />: a job that throws what
/// <see cref="JobExecutionException.FromReport" /> builds passes the first test, but it threw, its exception has a
/// stack trace, and it is retried. <see cref="JobExecutionException.FromReport" /> builds what the listener is handed,
/// for a test.
/// </para>
/// <para>
/// A reported failure is a failure to every consumer: <see cref="IJobExecutionContext.Outcome" />, <c>OnFailure</c>
/// continuations, <see cref="FiringResult.Outcome" />, the span and the duration histogram, whose
/// <c>error.type</c> is this type's full name. It is not retried, and raises no
/// <see cref="ITriggerListener.TriggerRetriesExhausted" />. To have the scheduler retry, throw.
/// </para>
/// </remarks>
public sealed class JobReportedFailureException : SchedulerException
{
    /// <summary>
    /// The message of a report that gave no summary.
    /// </summary>
    internal const string NoSummaryMessage = "The job reported a failure and gave no summary.";

    internal JobReportedFailureException(IJobRunReport report)
        : base(MessageOf(report))
    {
        Report = report;
    }

    /// <summary>
    /// The report the job set as <see cref="IJobExecutionContext.Result" />.
    /// </summary>
    public IJobRunReport Report { get; }

    private static string MessageOf(IJobRunReport report)
    {
        string? summary = Impl.JobRunClassifier.SummaryOf(report);
        return string.IsNullOrWhiteSpace(summary) ? NoSummaryMessage : summary;
    }
}
