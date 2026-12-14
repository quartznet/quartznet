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

#nullable enable

using FakeItEasy;

using Quartz.Core;
using Quartz.Diagnostics;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// Reading what a job threw back out of the run shell's wrappers: one shape is looked through, and
/// nothing else.
/// </summary>
public sealed class JobFailureTest
{
    [Test]
    public void TheRunShellsTwoWrappersAreLookedThrough()
    {
        InvalidOperationException thrown = new("the ledger is locked");
        JobExecutionException reported = new(new JobExecutionProcessException(A.Fake<IJobExecutionContext>(), thrown));

        reported.Message.Should().Be("Job threw an unhandled exception", "this is the text the wrappers carry, and the reason for the helper");
        JobFailure.Thrown(reported).Should().BeSameAs(thrown);
        JobFailure.MessageOf(reported).Should().Be("the ledger is locked",
            "the wrappers say only that Quartz caught something, which is true of every failure there is");
    }

    [Test]
    public void AJobExecutionExceptionTheJobThrewIsItsOwnMessage()
    {
        JobExecutionException own = new("quota exceeded", new InvalidOperationException("HTTP 429"));

        JobFailure.Thrown(own).Should().BeSameAs(own, "no JobExecutionProcessException is under it, so the run shell did not wrap it");
        JobFailure.MessageOf(own).Should().Be("quota exceeded", "a job that wrapped its own failure said what it meant in the wrapper");
    }

    [Test]
    public void AJobExecutionExceptionWithNoWordsOfItsOwnSaysItsCauses()
    {
        JobFailure.MessageOf(new JobExecutionException(new InvalidOperationException("the disk is full")))
            .Should().Be("the disk is full", "SchedulerException takes its cause's message when it is given none");
    }

    [Test]
    public void TheCauseIsNotUnwrappedFurther()
    {
        AggregateException thrown = new("two uploads failed", new IOException("a"), new IOException("b"));
        JobExecutionException reported = new(new JobExecutionProcessException(A.Fake<IJobExecutionContext>(), thrown));

        JobFailure.Thrown(reported).Should().BeSameAs(thrown, "an AggregateException is what failed, not its children");
    }

    [Test]
    public void AReportedFailureIsLookedThroughToTheFailureItReported()
    {
        JobRunReport report = JobRunReport.Failed("the ledger did not balance");
        IJobDetail job = A.Fake<IJobDetail>();

        JobExecutionException handed = JobExecutionException.FromReport(report, job);

        handed.Message.Should().Be("the ledger did not balance", "a listener that reads the message reads the summary");
        handed.JobDetail.Should().BeSameAs(job);
        handed.StackTrace.Should().BeNull("it is handed over, never thrown");
        JobFailure.IsReported(handed).Should().BeTrue();

        JobFailure.Thrown(handed).Should().BeOfType<JobReportedFailureException>()
            .Which.Report.Should().BeSameAs(report);
        JobFailure.MessageOf(handed).Should().Be("the ledger did not balance");
        JobFailure.TypeOf(handed).Should().Be("Quartz.JobReportedFailureException",
            "error.type names what ended the run, and a reported failure has a type of its own to name");
    }

    /// <summary>
    /// The timeout middleware's shape (#4587): a <see cref="JobExecutionException" /> whose cause is the
    /// <see cref="JobTimeoutException" />, read through to the timeout by everything that names a failure.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ATimeoutIsLookedThroughToTheTimeout(bool jobThrew)
    {
        const string Sentence = "Job reports.nightly timed out: fire instance f-1 was allowed 00:00:00.2000000 and was interrupted when it ran longer.";
        JobTimeoutException timeout = new(Sentence, TimeSpan.FromMilliseconds(200), jobThrew ? new OperationCanceledException() : null);

        // The run shell catches the middleware's exception from the pipeline, as it catches what a job throws, and
        // flags it so; the timeout is named the same either way.
        JobExecutionException raised = new(Sentence, timeout) { ThrownByJob = true };

        JobFailure.Thrown(raised).Should().BeSameAs(timeout,
            "the wrapper is the middleware's, and a failure is named by what ended the run, which is the timeout");
        JobFailure.TypeOf(raised).Should().Be("Quartz.JobTimeoutException",
            "the history's exception type names the timeout rather than the JobExecutionException every failure is");
        ErrorType.Of(raised).Should().Be("Quartz.JobTimeoutException", "error.type reads the same shape");
        JobFailure.MessageOf(raised).Should().Be(Sentence,
            "the message names the budget, never the job's \"The operation was canceled.\"");
        JobFailure.IsReported(raised).Should().BeFalse("a timeout was thrown, not reported");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void AReportedFailureWithNoSummaryStillSaysSomething(string? summary)
    {
        JobExecutionException handed = JobExecutionException.FromReport(JobRunReport.Failed(summary), A.Fake<IJobDetail>());

        handed.Message.Should().Be(JobReportedFailureException.NoSummaryMessage);
        handed.InnerException!.Message.Should().Be(JobReportedFailureException.NoSummaryMessage);
    }

    [Test]
    public void FromReportRefusesANullReportOrJob()
    {
        Action noReport = () => JobExecutionException.FromReport(null!, A.Fake<IJobDetail>());
        Action noJob = () => JobExecutionException.FromReport(JobRunReport.Failed("x"), null!);

        noReport.Should().Throw<ArgumentNullException>().WithParameterName("report");
        noJob.Should().Throw<ArgumentNullException>().WithParameterName("jobDetail");
    }

    [Test]
    public void AReportOfYourOwnIsHandedOverWithTheTallyOfItsFailedItems()
    {
        JobExecutionException handed = JobExecutionException.FromReport(
            new ItemsReport([JobRunItem.Succeeded("globex"), JobRunItem.Failed("acme", "timed out")]), A.Fake<IJobDetail>());

        handed.Message.Should().Be("1 of 2 items failed: acme. nightly",
            "IJobRunReport.Items is read through the interface, so a report of your own names its failed items as JobRunReport does");
    }

    [Test]
    public void FromReportsResultIsNotReportedOnceTheJobThrewIt()
    {
        JobExecutionException handed = JobExecutionException.FromReport(JobRunReport.Failed("the ledger did not balance"), A.Fake<IJobDetail>());
        JobFailure.IsReported(handed).Should().BeTrue();

        handed.ThrownByJob = true;

        JobFailure.IsReported(handed).Should().BeFalse("a job that throws it threw, and is retried as one that threw");
        JobFailure.TypeOf(handed).Should().Be("Quartz.JobReportedFailureException", "what it threw is still named by its cause");
    }

    [Test]
    public void AFailureThatWasThrownIsNotReported()
    {
        JobFailure.IsReported(new JobExecutionException("quota exceeded")).Should().BeFalse();
        JobFailure.IsReported(new JobExecutionException(new JobExecutionProcessException(A.Fake<IJobExecutionContext>(), new IOException("a"))))
            .Should().BeFalse();
    }

    [Test]
    public void AnExceptionThatIsNotAJobExecutionExceptionIsItself()
    {
        TimeoutException timeout = new("the lock was not granted");

        JobFailure.Thrown(timeout).Should().BeSameAs(timeout);
    }

    private sealed class ItemsReport(IReadOnlyList<JobRunItem> items) : IJobRunReport
    {
        public JobRunResult Result => JobRunResult.Failed;

        public string? Summary => "nightly";

        public IReadOnlyDictionary<string, object?>? Metrics => null;

        public IReadOnlyList<JobRunItem>? Items => items;
    }
}
