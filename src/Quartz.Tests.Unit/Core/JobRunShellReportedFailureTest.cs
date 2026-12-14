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

using System.Collections.Concurrent;
using System.Diagnostics;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Diagnostics;
using Quartz.Impl.Triggers;
using Quartz.Listeners;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// A run that sets <see cref="JobRunReport.Failed" /> and returns is a failure to everything that hears of it,
/// not only to the execution history (#4503).
/// </summary>
/// <remarks>
/// Through a real scheduler and the in-memory store: the run shell decides the outcome and hands the listeners
/// what they read, and the store settles the continuations on that outcome, so nothing short of a firing shows
/// the parts agreeing.
/// </remarks>
[NonParallelizable]
public sealed class JobRunShellReportedFailureTest
{
    private const string Group = "reported";
    private const string Summary = "the ledger did not balance";

    private static readonly TimeSpan waitLimit = TimeSpan.FromSeconds(30);

    private readonly List<ServiceProvider> containers = [];
    private readonly List<IScheduler> schedulers = [];

    [SetUp]
    public void SetUp()
    {
        Runs.Reset();
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (IScheduler scheduler in schedulers)
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }

        foreach (ServiceProvider container in containers)
        {
            await container.DisposeAsync();
        }

        schedulers.Clear();
        containers.Clear();
    }

    // ---------------------------------------------------------------------------------------------
    // What the listeners are handed
    // ---------------------------------------------------------------------------------------------

    [Test]
    public async Task AJobListenerIsHandedTheReportedFailureWithTheSummaryAsItsMessage()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingFailureJob>(scheduler, "reports");

        await scheduler.TriggerJobAndWait(job, waitLimit);

        (JobExecutionException? Exception, ExecutionOutcome Outcome, bool RetryScheduled) executed =
            heard.Executed.Should().ContainSingle().Subject;

        executed.Exception.Should().NotBeNull("a listener written against 4.9 tests the exception it is handed, and the job failed");
        JobExecutionException exception = executed.Exception!;
        exception.Message.Should().Be(Summary, "the summary is what the job said went wrong");
        exception.StackTrace.Should().BeNull("nothing threw it: the job ended the run as it meant to");
        exception.JobDetail.Should().NotBeNull("the run shell names the job, as it does for one the job threw");
        exception.JobDetail!.Key.Should().Be(job);

        JobReportedFailureException cause = exception.InnerException.Should().BeOfType<JobReportedFailureException>(
            "the cause is what tells a reported failure from a thrown one").Subject;
        cause.Report.Should().BeSameAs(Runs.ReportOf(job.Name), "the listener can read everything the job reported");
        cause.Message.Should().Be(Summary);
        cause.StackTrace.Should().BeNull();
    }

    [Test]
    public async Task AFailureDecidedByItemsIsHandedOverWithTheTallyAndTheItems()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingFailedItemsJob>(scheduler, "reports-items");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        (JobExecutionException? Exception, ExecutionOutcome Outcome, bool RetryScheduled) executed =
            heard.Executed.Should().ContainSingle().Subject;
        executed.Outcome.Should().Be(ExecutionOutcome.Failed, "FromItems failed the run, and a reported failure is a failure everywhere (#4503)");

        JobExecutionException exception = executed.Exception!;
        exception.Message.Should().Be("1 of 2 items failed: acme. " + Summary,
            "the listeners and the span read the summary the history records, which names the failed item (#4520)");
        JobReportedFailureException cause = exception.InnerException.Should().BeOfType<JobReportedFailureException>().Subject;
        cause.Message.Should().Be(exception.Message);
        cause.Report.Should().BeOfType<JobRunReport>().Which.Items.Should().Equal(
            [JobRunItem.Succeeded("globex"), JobRunItem.Failed("acme", "timed out")],
            "a listener can read every item the job reported, in the job's order");

        result.Execution!.Summary.Should().Be(exception.Message, "the history row and the listeners say the same thing");
    }

    [Test]
    public async Task ListenersReadTheOutcomeAsFailedAndNoRetryAsScheduled()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingFailureJob>(scheduler, "reports");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        heard.Executed.Should().ContainSingle().Which.Outcome.Should().Be(ExecutionOutcome.Failed,
            "JobWasExecuted reads the outcome the history records");
        heard.Executed.Single().RetryScheduled.Should().BeFalse();

        heard.Completed.Should().ContainSingle().Which.Should().Be((ExecutionOutcome.Failed, SchedulerInstruction.DeleteTrigger),
            "TriggerComplete reads the same outcome, and the instruction is what it was: the one-off is spent");

        result.Outcome.Should().Be(ExecutionOutcome.Failed, "the wait is told what the listeners were told");
    }

    [Test]
    public async Task AReportWithNoSummaryIsHandedOverWithAMessageOfItsOwn()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingFailureJob>(scheduler, "reports-nothing", summary: null);

        await scheduler.TriggerJobAndWait(job, waitLimit);

        JobExecutionException? handed = heard.Executed.Should().ContainSingle().Subject.Exception;
        handed.Should().NotBeNull("the job failed");
        JobExecutionException exception = handed!;
        exception.Message.Should().Be(JobReportedFailureException.NoSummaryMessage,
            "a log line or a span status with no words in it says nothing about what failed");
        exception.InnerException.Should().BeOfType<JobReportedFailureException>()
            .Which.Message.Should().Be(exception.Message);
    }

    // ---------------------------------------------------------------------------------------------
    // What stays as it was
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A report is a verdict the job reached, and a retry policy is for faults that pass: a reported failure is
    /// not retried, and no policy is exhausted by it.
    /// </summary>
    [Test]
    public async Task AReportedFailureIsNotRetriedAndExhaustsNoPolicy()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<RetriedReportingFailureJob>(scheduler, "reports-with-a-policy");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        Runs.Of(job.Name).Should().Be(1, "a policy retries what was thrown, and the job threw nothing");
        result.Outcome.Should().Be(ExecutionOutcome.Failed);
        result.Execution!.RetryScheduled.Should().BeFalse();
        heard.Exhausted.Should().BeEmpty("no policy was applied, so none ran out");
    }

    /// <summary>
    /// A trigger that decides its completions itself, never calling the base, applies its own policy as far as
    /// the run shell can tell, so a failure it throws exhausts that policy. A failure the job reported applied no
    /// policy, and exhausts none.
    /// </summary>
    /// <remarks>
    /// The one path where the guard on a thrown exception decides: a built-in trigger hands a reported failure
    /// no policy at all. The thrown case shows the trigger does reach the announcement.
    /// </remarks>
    [TestCase(true, 1)]
    [TestCase(false, 0)]
    public async Task ATriggerOfYourOwnWithAPolicyIsExhaustedByAThrownFailureOnly(bool throws, int announced)
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);

        JobKey jobKey = new(throws ? "throws-under-own-trigger" : "reports-under-own-trigger", Group);
        IJobDetail job = throws
            ? JobBuilder.Create<ThrowingAndReportingJob>().WithIdentity(jobKey).Build()
            : JobBuilder.Create<ReportingFailureJob>().WithIdentity(jobKey).UsingJobData(SummaryKey, Summary).Build();

        OwnCompletionTrigger trigger = new(jobKey.Name + "-trigger", Group, jobKey)
        {
            RetryPolicy = RetryPolicy.Fixed(2, TimeSpan.FromMilliseconds(50))
        };

        await scheduler.ScheduleJob(job, trigger);
        await heard.TriggerCompleted.Task.WaitAsync(waitLimit);

        heard.Exhausted.Should().HaveCount(announced, throws
            ? "the trigger's own policy is the one the run shell reads as applied, and the job threw"
            : "a reported failure applied no policy, so none ran out, whatever the trigger says it has");
        heard.Completed.Should().ContainSingle().Which.Outcome.Should().Be(ExecutionOutcome.Failed);
    }

    [Test]
    public async Task ACancelledRunThatReportedFailedIsCancelledAndHandsOverNothing()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<CancelledReportingFailureJob>(scheduler, "cancelled");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        result.Outcome.Should().Be(ExecutionOutcome.Cancelled, "a cancellation outranks the report, as it does in the history");
        heard.Executed.Should().ContainSingle().Which.Should().Be(((JobExecutionException?) null, ExecutionOutcome.Cancelled, false),
            "a cancelled run threw nothing the scheduler reports, whatever it said");
    }

    [Test]
    public async Task ARunThatThrewAndReportedFailedHandsOverWhatItThrew()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ThrowingAndReportingJob>(scheduler, "throws");

        await scheduler.TriggerJobAndWait(job, waitLimit);

        JobExecutionException? exception = heard.Executed.Should().ContainSingle().Subject.Exception;
        exception.Should().NotBeNull("the job threw");
        exception!.GetBaseException().Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be(ThrowingAndReportingJob.Message, "what was thrown outranks the report");
    }

    /// <summary>
    /// <see cref="JobExecutionException.FromReport" /> builds what a reported failure is handed over as. A job that
    /// throws it instead threw: the retry policy answers it as it answers any throw, so the history and the span
    /// record it as thrown too, rather than as a failure that applied no policy.
    /// </summary>
    [Test]
    public async Task AJobThatThrowsFromReportsResultThrew()
    {
        List<Activity> spans = [];
        using ActivityListener spanListener = new()
        {
            ShouldListenTo = static source => source.Name == QuartzInstrumentation.ActivitySourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (spans)
                {
                    spans.Add(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(spanListener);

        Heard heard = new();
        IScheduler scheduler = await Started(heard, q => q.ConfigureScheduler(options => options.RecordExceptionSpanEvents = true));
        JobKey job = await AddDurable<ThrowingFromReportJob>(scheduler, "throws-from-report");
        JobKey reporting = await AddDurable<ReportingFailureJob>(scheduler, "reports-beside-the-throw");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        JobExecutionException exception = heard.Executed.Should().ContainSingle().Subject.Exception!;
        exception.StackTrace.Should().NotBeNull("the listener is handed what the job threw");
        exception.InnerException.Should().BeOfType<JobReportedFailureException>();

        result.Outcome.Should().Be(ExecutionOutcome.Failed);
        result.Execution!.ExceptionType.Should().Be("Quartz.JobReportedFailureException",
            "a thrown failure names what was thrown on its history row, where a reported one names nothing");
        result.Execution.ExceptionMessage.Should().Be(Summary);

        await scheduler.TriggerJobAndWait(reporting, waitLimit);

        lock (spans)
        {
            SpanOf(job).Events.Should().ContainSingle(e => e.Name == "exception",
                "what the job threw has a stack trace, and the span keeps it as for any throw");
            SpanOf(reporting).Events.Should().NotContain(e => e.Name == "exception",
                "a reported failure was never thrown, so there is no stack trace for an event to carry");
        }

        Activity SpanOf(JobKey key) => spans.Should().ContainSingle(a => a.OperationName == "Quartz.Job.Execute"
            && Equals(a.GetTagItem("quartz.job.name"), key.Name)).Subject;
    }

    [Test]
    public async Task TheExceptionHandedOverForAReportedFailureIsWhatFromReportBuilds()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingFailedItemsJob>(scheduler, "reports-like-from-report");

        await scheduler.TriggerJobAndWait(job, waitLimit);

        JobExecutionException handed = heard.Executed.Should().ContainSingle().Subject.Exception!;
        JobExecutionException built = JobExecutionException.FromReport(Runs.ReportOf(job.Name)!, handed.JobDetail!);

        built.Message.Should().Be(handed.Message);
        built.JobDetail.Should().BeSameAs(handed.JobDetail);
        built.StackTrace.Should().BeNull().And.Be(handed.StackTrace);
        (built.RefireImmediately, built.UnscheduleFiringTrigger, built.UnscheduleAllTriggers)
            .Should().Be((handed.RefireImmediately, handed.UnscheduleFiringTrigger, handed.UnscheduleAllTriggers));
        built.InnerException.Should().BeOfType<JobReportedFailureException>()
            .Which.Report.Should().BeSameAs(((JobReportedFailureException) handed.InnerException!).Report);
        built.InnerException!.Message.Should().Be(handed.InnerException!.Message);
    }

    /// <summary>
    /// One rule decides the outcome: the result the history records. A report of <see cref="JobRunResult.Cancelled" />
    /// from a run nobody cancelled is a cancellation too.
    /// </summary>
    [Test]
    public async Task ARunThatReportedCancelledIsCancelled()
    {
        Heard heard = new();
        IScheduler scheduler = await Started(heard);
        JobKey job = await AddDurable<ReportingCancelledJob>(scheduler, "reports-cancelled");

        FiringResult result = await scheduler.TriggerJobAndWait(job, waitLimit);

        result.Outcome.Should().Be(ExecutionOutcome.Cancelled, "the history records Cancelled, and the outcome is the history's result");
        result.Execution!.Result.Should().Be(JobRunResult.Cancelled);
        heard.Executed.Should().ContainSingle().Which.Should().Be(((JobExecutionException?) null, ExecutionOutcome.Cancelled, false),
            "a cancellation is not a failure, so there is nothing to hand over");
    }

    // ---------------------------------------------------------------------------------------------
    // What follows a reported failure
    // ---------------------------------------------------------------------------------------------

    [Test]
    public async Task ContinuationsWaitingForAFailureRunAndThoseWaitingForSuccessAreDiscarded()
    {
        IScheduler scheduler = await Built(heard: null);

        TriggerKey parent = new("parent", Group);
        TriggerKey onFailure = new("cleanup", Group);
        TriggerKey onSuccess = new("publish", Group);

        // Stored before the scheduler starts, so both continuations wait by the time the parent fires.
        await ScheduleParent<ReportingFailureJob>(scheduler, parent);
        await ScheduleContinuation(scheduler, onFailure, parent, ContinuationCondition.OnFailure);
        await ScheduleContinuation(scheduler, onSuccess, parent, ContinuationCondition.OnSuccess);

        await scheduler.Start();

        await Runs.Completed(onFailure.Name).WaitAsync(waitLimit);

        (await scheduler.Exists(onSuccess)).Should().BeFalse(
            "a continuation waiting for success is discarded when its parent's run failed, reported or thrown");
        Runs.Of(onSuccess.Name).Should().Be(0, "publishing after a failed import is what the chain was set up to prevent");
    }

    [Test]
    public async Task AJobChainingListenerFollowsItsOnFailureLink()
    {
        JobChainingJobListener chain = new("chain");
        IScheduler scheduler = await Started(heard: null, q => q.AddJobListener(chain));

        JobKey parent = await AddDurable<ReportingFailureJob>(scheduler, "import");
        JobKey onFailure = await AddDurable<RecordingJob>(scheduler, "alert");
        JobKey onSuccess = await AddDurable<RecordingJob>(scheduler, "publish");
        chain.AddJobChainLink(parent, onFailure, ContinuationCondition.OnFailure);
        chain.AddJobChainLink(parent, onSuccess, ContinuationCondition.OnSuccess);

        await scheduler.TriggerJobAndWait(parent, waitLimit);
        await Runs.Completed(onFailure.Name).WaitAsync(waitLimit);

        await NeverTriggered(scheduler, onSuccess, "the link waiting for success must not follow a failed run");
    }

    [Test]
    public async Task AJobChainingListenerFollowsItsOnCancellationLinkForARunThatReportedCancelled()
    {
        JobChainingJobListener chain = new("chain");
        IScheduler scheduler = await Started(heard: null, q => q.AddJobListener(chain));

        JobKey parent = await AddDurable<ReportingCancelledJob>(scheduler, "import");
        JobKey onCancellation = await AddDurable<RecordingJob>(scheduler, "resume-later");
        JobKey onSuccess = await AddDurable<RecordingJob>(scheduler, "publish");
        chain.AddJobChainLink(parent, onCancellation, ContinuationCondition.OnCancellation);
        chain.AddJobChainLink(parent, onSuccess, ContinuationCondition.OnSuccess);

        await scheduler.TriggerJobAndWait(parent, waitLimit);
        await Runs.Completed(onCancellation.Name).WaitAsync(waitLimit);

        await NeverTriggered(scheduler, onSuccess, "the link follows the outcome the store settles continuations on");
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Asserts that a chain link never asked for a firing of <paramref name="job" />, with no wait: the
    /// listener triggers every follow-up before the parent's wait is answered, so a firing it asked for is
    /// stored by now, or has run.
    /// </summary>
    /// <remarks>
    /// The triggers are read before the runs: a one-off that runs in between has counted its run before its
    /// completion removes it, so it is caught by one read or the other.
    /// </remarks>
    private static async Task NeverTriggered(IScheduler scheduler, JobKey job, string because)
    {
        (await scheduler.GetTriggersOfJob(job)).Should().BeEmpty(because);
        Runs.Of(job.Name).Should().Be(0, because);
    }

    private async Task<IScheduler> Started(Heard? heard, Action<IQuartzBuilder>? configure = null)
    {
        IScheduler scheduler = await Built(heard, configure);
        await scheduler.Start();
        return scheduler;
    }

    private async Task<IScheduler> Built(Heard? heard, Action<IQuartzBuilder>? configure = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartzExecutionHistory();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "reported-" + Guid.NewGuid().ToString("N");
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });

            if (heard is not null)
            {
                q.AddJobListener(new RecordingJobListener(heard));
                q.AddTriggerListener(new RecordingTriggerListener(heard));
            }

            configure?.Invoke(q);
        });

        ServiceProvider container = services.BuildServiceProvider();
        containers.Add(container);

        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(scheduler);
        return scheduler;
    }

    private static async Task<JobKey> AddDurable<TJob>(IScheduler scheduler, string name, string? summary = Summary) where TJob : IJob
    {
        JobKey key = new(name, Group);
        JobDataMap data = new();
        if (summary is not null)
        {
            data[SummaryKey] = summary;
        }

        await scheduler.AddJob(JobBuilder.Create<TJob>().WithIdentity(key).StoreDurably().UsingJobData(data).Build());
        return key;
    }

    private static async Task ScheduleParent<TJob>(IScheduler scheduler, TriggerKey key) where TJob : IJob
    {
        IJobDetail job = JobBuilder.Create<TJob>()
            .WithIdentity(key.Name, key.Group)
            .UsingJobData(SummaryKey, Summary)
            .Build();

        await scheduler.ScheduleJob(job, TriggerBuilder.Create().WithIdentity(key).ForJob(job).StartNow().Build());
    }

    private static async Task ScheduleContinuation(IScheduler scheduler, TriggerKey key, TriggerKey parent, ContinuationCondition condition)
    {
        IJobDetail job = JobBuilder.Create<RecordingJob>().WithIdentity(key.Name, key.Group).Build();

        await scheduler.ScheduleJob(job, TriggerBuilder.Create()
            .WithIdentity(key)
            .ForJob(job)
            // In the past, so the trigger is due the instant its parent releases it.
            .StartAt(DateTimeOffset.UtcNow.AddMinutes(-1))
            .StartAfter(parent, condition)
            .Build());
    }

    private const string SummaryKey = "summary";

    /// <summary>What the listeners were told, in the order they were told it.</summary>
    private sealed class Heard
    {
        public ConcurrentQueue<(JobExecutionException? Exception, ExecutionOutcome Outcome, bool RetryScheduled)> Executed { get; } = new();

        public ConcurrentQueue<(ExecutionOutcome Outcome, SchedulerInstruction Instruction)> Completed { get; } = new();

        public ConcurrentQueue<JobExecutionException> Exhausted { get; } = new();

        public TaskCompletionSource TriggerCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RecordingJobListener(Heard heard) : IJobListener
    {
        public string Name => "recording-jobs";

        public ValueTask JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
        {
            heard.Executed.Enqueue((jobException, context.Outcome, context.RetryScheduled));
            return default;
        }
    }

    private sealed class RecordingTriggerListener(Heard heard) : ITriggerListener
    {
        public string Name => "recording-triggers";

        public ValueTask TriggerComplete(
            ITrigger trigger,
            IJobExecutionContext context,
            SchedulerInstruction triggerInstructionCode,
            CancellationToken cancellationToken = default)
        {
            heard.Completed.Enqueue((context.Outcome, triggerInstructionCode));
            heard.TriggerCompleted.TrySetResult();
            return default;
        }

        public ValueTask TriggerRetriesExhausted(
            ITrigger trigger,
            IJobExecutionContext context,
            JobExecutionException exception,
            CancellationToken cancellationToken = default)
        {
            heard.Exhausted.Enqueue(exception);
            return default;
        }
    }

    /// <summary>How many times each job ran, and a signal for when it has.</summary>
    private static class Runs
    {
        private static ConcurrentDictionary<string, int> counts = new();
        private static ConcurrentDictionary<string, TaskCompletionSource> completed = new();
        private static ConcurrentDictionary<string, IJobRunReport> reports = new();

        public static void Reset()
        {
            counts = new ConcurrentDictionary<string, int>();
            completed = new ConcurrentDictionary<string, TaskCompletionSource>();
            reports = new ConcurrentDictionary<string, IJobRunReport>();
        }

        public static void Reported(IJobExecutionContext context, IJobRunReport report)
        {
            reports[context.JobDetail.Key.Name] = report;
            context.Result = report;
        }

        public static IJobRunReport? ReportOf(string name) => reports.GetValueOrDefault(name);

        public static void Record(IJobExecutionContext context)
        {
            string name = context.JobDetail.Key.Name;
            counts.AddOrUpdate(name, 1, (_, n) => n + 1);
            Source(name).TrySetResult();
        }

        public static int Of(string name) => counts.GetValueOrDefault(name);

        public static Task Completed(string name) => Source(name).Task;

        private static TaskCompletionSource Source(string name)
        {
            return completed.GetOrAdd(name, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
    }

    /// <summary>Reports a failure, with the summary in its data or none, and returns.</summary>
    public sealed class ReportingFailureJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            Runs.Reported(context, JobRunReport.Failed(context.MergedJobDataMap.GetString(SummaryKey)));
            return default;
        }
    }

    /// <summary>Reports two items, one of them failed, through <see cref="JobRunReport.FromItems" />, and returns.</summary>
    public sealed class ReportingFailedItemsJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            Runs.Reported(context, JobRunReport.FromItems(
                [JobRunItem.Succeeded("globex"), JobRunItem.Failed("acme", "timed out")],
                context.MergedJobDataMap.GetString(SummaryKey)));
            return default;
        }
    }

    /// <summary>Reports a failure under a retry policy that would retry it, were it thrown.</summary>
    [RetryPolicy(2, "00:00:00.050")]
    public sealed class RetriedReportingFailureJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            context.Result = JobRunReport.Failed(Summary);
            return default;
        }
    }

    /// <summary>Reports a failure, then interrupts its own firing and stops.</summary>
    public sealed class CancelledReportingFailureJob : IJob
    {
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            context.Result = JobRunReport.Failed(Summary);
            await context.Scheduler.InterruptFireInstance(context.FireInstanceId, CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Reports a failure, then throws as well.</summary>
    public sealed class ThrowingAndReportingJob : IJob
    {
        public const string Message = "the upstream system is down";

        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            context.Result = JobRunReport.Failed(Summary);
            throw new InvalidOperationException(Message);
        }
    }

    /// <summary>Throws what <see cref="JobExecutionException.FromReport" /> builds, rather than reporting it.</summary>
    public sealed class ThrowingFromReportJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            throw JobExecutionException.FromReport(JobRunReport.Failed(Summary), context.JobDetail);
        }
    }

    /// <summary>Reports that it stopped, though nothing cancelled it, and returns.</summary>
    public sealed class ReportingCancelledJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            context.Result = new JobRunReport { Result = JobRunResult.Cancelled, Summary = "stopped at the window's end" };
            return default;
        }
    }

    /// <summary>
    /// A one-shot trigger that decides its completions itself and never calls the base, as a trigger of
    /// somebody else's may, so the run shell reads its own policy as the one it applied.
    /// </summary>
    private sealed class OwnCompletionTrigger : SimpleTriggerImpl
    {
        public OwnCompletionTrigger(string name, string group, JobKey job)
            : base(name, group, job.Name, job.Group, DateTimeOffset.UtcNow, endTimeUtc: null, repeatCount: 0, repeatInterval: TimeSpan.Zero)
        {
        }

        public override SchedulerInstruction ExecutionComplete(IJobExecutionContext context, JobExecutionException? result)
        {
            return MayFireAgain ? SchedulerInstruction.NoInstruction : SchedulerInstruction.DeleteTrigger;
        }
    }

    public sealed class RecordingJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Runs.Record(context);
            return default;
        }
    }
}
