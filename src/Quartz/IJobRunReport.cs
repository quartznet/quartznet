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
/// What a job says its run achieved, set as <see cref="IJobExecutionContext.Result" />.
/// </summary>
/// <remarks>
/// <para>
/// The execution history reads it when the job has returned. A cancelled run is recorded as
/// <see cref="JobRunResult.Cancelled" />, and a run that threw as <see cref="JobRunResult.Failed" />,
/// whatever the report says; <see cref="Summary" /> and <see cref="Metrics" /> are recorded in every case.
/// </para>
/// <para>
/// The result it records decides how the scheduler settles the firing: a reported
/// <see cref="JobRunResult.Failed" /> is <see cref="ExecutionOutcome.Failed" />, runs <c>OnFailure</c>
/// continuations and reaches the job listeners as a <see cref="JobExecutionException" /> around a
/// <see cref="JobReportedFailureException" />. Only a thrown failure is retried, can refire or unschedule, and
/// raises <see cref="ITriggerListener.TriggerRetriesExhausted" />: to have the scheduler retry, throw.
/// </para>
/// <para>
/// <see cref="JobRunReport" /> is the shipped implementation. A class of your own implements the three
/// members it must; <see cref="Items" /> answers <see langword="null" /> until it is implemented too.
/// </para>
/// </remarks>
public interface IJobRunReport
{
    /// <summary>
    /// What the run achieved.
    /// </summary>
    JobRunResult Result { get; }

    /// <summary>
    /// One line for a reader of the history, or <see langword="null" />. Cut to
    /// <see cref="JobRunReport.MaxSummaryLength" /> characters when recorded.
    /// </summary>
    string? Summary { get; }

    /// <summary>
    /// Named values the run measured, or <see langword="null" />. Recorded as one JSON object of at most
    /// <see cref="JobRunReport.MaxMetricsLength" /> characters; a larger one, or one with a value that
    /// throws while it is written, is dropped whole and the run is recorded without it.
    /// </summary>
    IReadOnlyDictionary<string, object?>? Metrics { get; }

    /// <summary>
    /// What the run achieved for each of the things it worked through, or <see langword="null" />, the default.
    /// Recorded on the history row with their counts, and a failed one leads the recorded summary with a tally,
    /// as <see cref="JobRunReport.Items" /> says. They never change <see cref="Result" />.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Read when the job has returned. The history keeps what <see cref="JobRunReport.Items" /> says it keeps of
    /// any list: keys cut to <see cref="JobRunReport.MaxItemKeyLength" />, messages to
    /// <see cref="JobRunReport.MaxItemMessageLength" />, the failed items first, up to
    /// <see cref="JobRunReport.MaxItemsLength" /> of JSON.
    /// </para>
    /// <para>
    /// <see cref="JobRunReport" /> copies the list it is given and refuses a <see langword="null" /> item. A report
    /// of your own is read as it is: Quartz copies the list as it reads it, leaves out a <see langword="null" />
    /// item, and records the run without items when reading the list throws, as a list the job goes on changing
    /// after it returned can.
    /// </para>
    /// </remarks>
    IReadOnlyList<JobRunItem>? Items => null;
}
