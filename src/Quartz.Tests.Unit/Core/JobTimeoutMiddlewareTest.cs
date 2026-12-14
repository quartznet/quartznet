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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Tests.Unit.Plugin.History;
using Quartz.Util;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// The timeout middleware, through a real scheduler: what a job that runs too long is told, what the
/// trigger is told afterwards, and what a job that declares a budget of its own gets instead.
/// </summary>
/// <remarks>
/// <para>
/// The budgets are milliseconds so a test can sit through them, and nothing here fakes a clock: the
/// point is that the interrupt travels the same path an operator's does, and a substituted clock would
/// stop timing the thing under test.
/// </para>
/// <para>
/// What happened is kept in a recorder resolved from the container rather than in a static, because the
/// jobs and the listeners are built by the container the same way an application's are.
/// </para>
/// </remarks>
public sealed class JobTimeoutMiddlewareTest
{
    /// <summary>
    /// The headline: a job that outstays its budget is interrupted, and the firing is reported as a
    /// failure rather than as the successful completion an interrupt on its own looks like.
    /// </summary>
    [Test]
    public async Task AJobThatOutstaysItsBudgetIsInterruptedAndTheFiringFails()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(HangingJob), quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.CancellationSeenByJob.Should().BeTrue(
            "the middleware interrupts the firing through the scheduler, which cancels the very token the job "
            + "was handed - a linked token of the middleware's own would have left the context saying something else");

        recorder.JobException.Should().NotBeNull(
            "an interrupt on its own is success-shaped: the run shell classifies a cancellation of the context's "
            + "token as a completed firing, so without the rethrow a timeout would be invisible and unretryable");
        recorder.JobException!.Message.Should().Contain("timed out",
            "the failure has to say it was a timeout rather than merely that something threw");
        recorder.JobException.Message.Should().Contain("00:00:00.2000000",
            "the message names the budget that was spent, because that is the number an operator changes");

        JobTimeoutException timeout = recorder.JobException.InnerException.Should().BeOfType<JobTimeoutException>(
            "a timeout is recognisable by type (#4587): the JobExecutionException stays sealed, so the timeout is its cause, "
            + "as a reported failure's JobReportedFailureException is").Subject;
        timeout.Timeout.Should().Be(TimeSpan.FromMilliseconds(200), "the exception carries the budget the firing ran past");
        timeout.Message.Should().Be(recorder.JobException.Message, "the cause says what the wrapper says");
        timeout.InnerException.Should().BeAssignableTo<OperationCanceledException>(
            "the job's own cancellation is kept under the timeout, because its stack trace says where the job was when it ran out of time");

        recorder.Instruction.Should().Be(SchedulerInstruction.DeleteTrigger,
            "a timeout is an ordinary failure, so a one-shot trigger with no retry policy and nothing left to "
            + "fire is finalized exactly as it would be after any other one");
    }

    /// <summary>
    /// Why the token was signalled is readable by the job as it is signalled, and by a listener after the run
    /// (#4587), while the interrupt still travels the public path: the job's token is the context's own, and the
    /// scheduler listeners hear <c>JobInterrupted</c> for the firing.
    /// </summary>
    [Test]
    public async Task ATimeoutIsTheCauseTheJobAndItsListenersRead()
    {
        // The interrupt is announced on the timer's thread after the token is cancelled, so the run can end before it
        // lands: the recorder waits for it as well as for the firing.
        Recorder recorder = new(expectedFirings: 1, expectedInterrupts: 1);

        await RunScheduler(recorder, typeof(HangingJob), quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.CauseAtSignal.Should().Be(FiringCancellationCause.Timeout,
            "the middleware records the timeout before its interrupt cancels the token, so a callback on the token reads it");
        recorder.CauseSeenByJob.Should().Be(FiringCancellationCause.Timeout,
            "a job that catches its cancellation can tell a timeout from an operator's interrupt and from a shutdown");
        recorder.CauseSeenByListener.Should().Be(FiringCancellationCause.Timeout, "and so can a listener once the run is over");

        recorder.Interrupted.Should().Equal([recorder.FireInstanceId],
            "the timeout still interrupts through IScheduler.InterruptFireInstance, which announces the firing it interrupted");
    }

    /// <summary>
    /// The execution history records a timeout under its own type, with the sentence naming the budget.
    /// </summary>
    [Test]
    public async Task TheHistoryRecordsATimeoutUnderItsOwnType()
    {
        Recorder recorder = new(expectedFirings: 1);
        ExecutionHistoryEntry? row = null;

        await RunScheduler(
            recorder,
            typeof(HangingJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            configureServices: services => services.AddQuartzExecutionHistory(),
            afterRun: async (provider, scheduler) =>
            {
                PagedResult<ExecutionHistoryEntry> rows = await provider.GetRequiredService<IExecutionHistoryStore>()
                    .QueryExecutions(new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Take = PagedQuery.All });
                row = rows.Items.Should().ContainSingle().Subject;
            });

        row!.Result.Should().Be(JobRunResult.Failed);
        row.ExceptionType.Should().Be("Quartz.JobTimeoutException",
            "the history names what ended the run, and the dashboard, the HTTP API and MCP read it from there");
        row.ExceptionMessage.Should().Contain("timed out").And.Contain("00:00:00.2000000",
            "the message is the timeout's, never the job's \"The operation was canceled.\"");
    }

    /// <summary>
    /// Both of the middleware's throws are what <see cref="JobExecutionException.FromTimeout" /> builds, so a test of a
    /// listener builds exactly what the listener is handed.
    /// </summary>
    [TestCase(typeof(HangingJob), true)]
    [TestCase(typeof(StubbornJob), false)]
    public async Task WhatTheMiddlewareRaisesIsWhatFromTimeoutBuilds(Type jobType, bool jobThrew)
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, jobType, quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)));

        JobExecutionException handed = recorder.JobException!;
        JobTimeoutException handedTimeout = handed.InnerException.Should().BeOfType<JobTimeoutException>().Subject;
        OperationCanceledException? cancellation = handedTimeout.InnerException as OperationCanceledException;
        (cancellation is not null).Should().Be(jobThrew, "the job's cancellation is kept only when it threw one");

        JobExecutionException built = JobExecutionException.FromTimeout(TimeSpan.FromMilliseconds(200), recorder.ListenerContext!, cancellation);

        built.Message.Should().Be(handed.Message);
        built.JobDetail.Should().BeSameAs(handed.JobDetail);
        built.RefireImmediately.Should().Be(handed.RefireImmediately);
        built.UnscheduleFiringTrigger.Should().Be(handed.UnscheduleFiringTrigger);
        built.UnscheduleAllTriggers.Should().Be(handed.UnscheduleAllTriggers);
        JobTimeoutException builtTimeout = built.InnerException.Should().BeOfType<JobTimeoutException>().Subject;
        builtTimeout.Message.Should().Be(handedTimeout.Message);
        builtTimeout.Timeout.Should().Be(handedTimeout.Timeout);
        builtTimeout.InnerException.Should().BeSameAs(handedTimeout.InnerException);
    }

    [Test]
    public void FromTimeoutBuildsAJobExecutionExceptionAroundTheTimeout()
    {
        IJobDetail job = JobBuilder.Create<QuickJob>().WithIdentity("nightly", "reports").Build();
        using Quartz.Impl.JobExecutionContextImpl context = Quartz.Extensibility.JobExecutionContextBuilder.For(A.Fake<IJob>()).WithJob(job).Build();
        OperationCanceledException cancellation = new();

        JobExecutionException built = JobExecutionException.FromTimeout(TimeSpan.FromMinutes(5), context, cancellation);

        built.Message.Should().Be($"Job reports.nightly timed out: fire instance {context.FireInstanceId} was allowed 00:05:00 and was interrupted when it ran longer.");
        built.JobDetail.Should().BeSameAs(job, "set as on what a listener is handed");
        built.StackTrace.Should().BeNull("it is built, not thrown");
        JobTimeoutException timeout = built.InnerException.Should().BeOfType<JobTimeoutException>().Subject;
        timeout.Message.Should().Be(built.Message);
        timeout.Timeout.Should().Be(TimeSpan.FromMinutes(5));
        timeout.InnerException.Should().BeSameAs(cancellation);

        JobExecutionException.FromTimeout(TimeSpan.FromMinutes(5), context).InnerException!.InnerException.Should().BeNull(
            "without a cancellation it is what a job that returned past its budget is handed");
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void FromTimeoutRefusesABudgetThatIsNoTimeout(int milliseconds)
    {
        Action act = () => JobExecutionException.FromTimeout(TimeSpan.FromMilliseconds(milliseconds), A.Fake<IJobExecutionContext>());

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("timeout");
    }

    [Test]
    public void FromTimeoutRefusesANullContext()
    {
        Action act = () => JobExecutionException.FromTimeout(TimeSpan.FromSeconds(1), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    /// <summary>
    /// A job that throws what <see cref="JobExecutionException.FromTimeout" /> builds threw an ordinary failure whose
    /// cause names a timeout: recorded under the timeout's type, but nothing interrupted the firing.
    /// </summary>
    [Test]
    public async Task AJobThatThrowsFromTimeoutItselfWasNotInterrupted()
    {
        Recorder recorder = new(expectedFirings: 1);
        ExecutionHistoryEntry? row = null;

        await RunScheduler(
            recorder,
            typeof(SelfTimedJob),
            _ => { },
            configureServices: services => services.AddQuartzExecutionHistory(),
            afterRun: async (provider, scheduler) =>
            {
                PagedResult<ExecutionHistoryEntry> rows = await provider.GetRequiredService<IExecutionHistoryStore>()
                    .QueryExecutions(new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Take = PagedQuery.All });
                row = rows.Items.Should().ContainSingle().Subject;
            });

        recorder.JobException!.InnerException.Should().BeOfType<JobTimeoutException>()
            .Which.Timeout.Should().Be(SelfTimedJob.Budget, "the listener is handed what the job threw");
        recorder.CauseSeenByListener.Should().Be(FiringCancellationCause.None,
            "no timeout middleware ran and nothing signalled the token: the exception names a timeout, the firing was not interrupted");
        recorder.Interrupted.Should().BeEmpty();
        row!.ExceptionType.Should().Be("Quartz.JobTimeoutException", "it is recorded as the middleware's is");
    }

    /// <summary>
    /// A middleware ahead of the timeout that hands on a wrapping context of its own leaves the timeout nothing to
    /// record on: the context the listeners hold reads as interrupted, and the wrapper the job holds as external.
    /// </summary>
    [Test]
    public async Task AWrappingContextAheadOfTheTimeoutLeavesItUnrecorded()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(HangingJob), quartz =>
        {
            quartz.AddJobMiddleware(new WrappingMiddleware());
            quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200));
        });

        recorder.CauseSeenByListener.Should().Be(FiringCancellationCause.Interrupt,
            "the timeout interrupted through the scheduler, but the context it held was not one Quartz built, so it recorded nothing");
        recorder.CauseSeenByJob.Should().Be(FiringCancellationCause.External, "the job holds the wrapper, which has nothing recorded");
        recorder.JobException!.InnerException.Should().BeOfType<JobTimeoutException>("the failure is still the timeout's");
    }

    /// <summary>
    /// The overrun is logged where the application's logging goes: the middleware is built by the
    /// container, so it takes the container's logger factory and does not wait for
    /// <c>LogProvider.SetLogProvider</c>, which an application under <c>AddQuartz</c> never calls.
    /// </summary>
    [Test]
    public async Task AnOverrunIsLoggedThroughTheContainersLogging()
    {
        Recorder recorder = new(expectedFirings: 1);
        RecordingLoggerProvider logs = new();

        await RunScheduler(
            recorder,
            typeof(HangingJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            configureServices: services => services.AddLogging(logging => logging.AddProvider(logs)));

        logs.Entries.Should().Contain(
            entry => entry.EventId.Id == 1090 && entry.Level == LogLevel.Warning && entry.Message.Contains("00:00:00.2000000"),
            "the timeout warning is the one line that says which job overran and by what budget, and a middleware "
            + "the container built has no reason to log anywhere but where the container's logging goes");
    }

    /// <summary>
    /// The other side of it: nothing is interrupted and nothing is reported when the job finishes in
    /// time.
    /// </summary>
    [Test]
    public async Task AJobThatFinishesInTimeIsLeftAlone()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(QuickJob), quartz => quartz.AddJobTimeout(TimeSpan.FromSeconds(30)));

        recorder.Executions.Should().Be(1);
        recorder.CancellationSeenByJob.Should().BeFalse("the job finished well inside its budget");
        recorder.JobException.Should().BeNull("a job that ran in time did not fail");
    }

    /// <summary>
    /// A scheduler that never registered the middleware has no timeouts, whatever a job type declares.
    /// </summary>
    [Test]
    public async Task WithoutTheMiddlewareAJobsOwnBudgetDoesNothing()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(ImpatientJob), _ => { });

        recorder.CancellationSeenByJob.Should().BeFalse(
            "the attribute is read by the middleware and by nothing else, so a scheduler that never registered "
            + "one has no timeouts to enforce - which is why AddJobTimeout() with no default has to exist");
        recorder.JobException.Should().BeNull();
    }

    /// <summary>
    /// The per-job budget, declared on the type, beats the scheduler-wide default.
    /// </summary>
    [Test]
    public async Task TheJobsOwnBudgetBeatsTheSchedulerDefault()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(ImpatientJob), quartz => quartz.AddJobTimeout(TimeSpan.FromSeconds(30)));

        recorder.CancellationSeenByJob.Should().BeTrue(
            "[JobTimeout] on the job type overrides the scheduler-wide default, so the 200 ms the job declared "
            + "decided this firing rather than the 30 seconds the scheduler did");
        recorder.JobException.Should().NotBeNull();
    }

    /// <summary>
    /// A budget of zero is how a job says it has none — the long-running one whose whole point is to run
    /// until it is done.
    /// </summary>
    [Test]
    public async Task AJobDeclaringNoBudgetIsExemptFromTheSchedulerDefault()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(UnboundedJob), quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.Executions.Should().Be(1);
        recorder.CancellationSeenByJob.Should().BeFalse(
            "[JobTimeout(\"00:00:00\")] exempts a job from the scheduler's default rather than being overruled by it");
        recorder.JobException.Should().BeNull();
    }

    /// <summary>
    /// A budget kept as data, on the trigger, bounds a job type that declares none (#4560): the schedule
    /// and its budget come from an application's own table, and the job type is the same for every row.
    /// </summary>
    [Test]
    public async Task ATriggersOwnBudgetBoundsAJobThatDeclaresNone()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(HangingJob),
            quartz => quartz.AddJobTimeout(),
            trigger => trigger.WithJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.CancellationSeenByJob.Should().BeTrue(
            "AddJobTimeout() with no default bounds only what declares a budget, and the trigger declared one");
        recorder.JobException.Should().NotBeNull("a timeout is a failure, whichever level gave the budget");
        recorder.JobException!.Message.Should().Contain("00:00:00.2000000",
            "the message names the budget that was spent, here the trigger's");
    }

    /// <summary>
    /// The trigger's budget beats the job type's <c>[JobTimeout]</c>, as its own retry policy beats the
    /// type's: it is what the application said about this schedule.
    /// </summary>
    [Test]
    public async Task ATriggersOwnBudgetBeatsTheJobsAndTheSchedulers()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            trigger => trigger.WithJobTimeout(TimeSpan.FromSeconds(30)));

        recorder.Executions.Should().Be(1);
        recorder.CancellationSeenByJob.Should().BeFalse(
            "the job declares 200 ms and the scheduler 200 ms, but the trigger's 30 seconds decide its firings, "
            + "so the job's 600 ms run is within budget");
        recorder.JobException.Should().BeNull();
    }

    /// <summary>
    /// A trigger saying zero has no timeout, whatever the job type and the scheduler say.
    /// </summary>
    [Test]
    public async Task ATriggerDeclaringNoBudgetIsExemptFromTheJobsAndTheSchedulers()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            trigger => trigger.WithJobTimeout(TimeSpan.Zero));

        recorder.Executions.Should().Be(1);
        recorder.CancellationSeenByJob.Should().BeFalse(
            "a trigger's budget of zero exempts its firings from the job type's [JobTimeout] and the scheduler's "
            + "default, as [JobTimeout(\"00:00:00\")] exempts a job type from the default");
        recorder.JobException.Should().BeNull();
    }

    /// <summary>
    /// A trigger with no budget of its own leaves the decision where it was: here, to the job type.
    /// </summary>
    [Test]
    public async Task ATriggerWithNoBudgetOfItsOwnLeavesTheJobsInForce()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromSeconds(30)),
            trigger => trigger.WithJobTimeout(null));

        recorder.CancellationSeenByJob.Should().BeTrue("null on the trigger is no budget of its own, so [JobTimeout] decides");
        recorder.JobException.Should().NotBeNull();
    }

    /// <summary>
    /// A job's own budget, given as data, bounds every firing of it: one a trigger fires and one asked for by
    /// hand, which has a trigger of its own with no budget.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AJobsOwnBudgetBoundsItsFiringsAManualRunIncluded(bool manual)
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(HangingJob),
            quartz => quartz.AddJobTimeout(),
            job: job => job.WithJobTimeout(TimeSpan.FromMilliseconds(200)),
            fireManually: manual);

        recorder.CancellationSeenByJob.Should().BeTrue(
            "the budget is in the job's data, which every firing of the job reads, one asked for by hand included");
        recorder.JobException!.Message.Should().Contain("00:00:00.2000000");
    }

    /// <summary>
    /// The trigger's budget beats the job's, as a trigger's job input beats the job's: the trigger's data is laid
    /// over the job's.
    /// </summary>
    [Test]
    public async Task ATriggersOwnBudgetBeatsItsJobs()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(
            recorder,
            typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            trigger => trigger.WithJobTimeout(TimeSpan.FromSeconds(30)),
            job: job => job.WithJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.CancellationSeenByJob.Should().BeFalse(
            "the job, its type and the scheduler all say 200 ms, and the trigger's 30 seconds decide its firings");
        recorder.JobException.Should().BeNull();
    }

    /// <summary>
    /// A value spelled into the key by hand that is not a budget is said in the log and passed over, so the firing
    /// is bounded by what comes after it rather than by nothing.
    /// </summary>
    [Test]
    public async Task ABudgetThatDoesNotParseIsSaidAndPassedOver()
    {
        Recorder recorder = new(expectedFirings: 1);
        RecordingLoggerProvider logs = new();

        await RunScheduler(
            recorder,
            typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(),
            trigger => trigger.UsingJobData(SchedulerConstants.JobTimeout, "soon"),
            services => services.AddLogging(logging => logging.AddProvider(logs)));

        recorder.CancellationSeenByJob.Should().BeTrue("the job type's [JobTimeout] decides when the trigger's budget does not parse");
        logs.Entries.Should().Contain(entry => entry.EventId.Id == 1095 && entry.Level == LogLevel.Warning && entry.Message.Contains("'soon'"),
            "a budget that was meant and is not read is said, not dropped in silence");
    }

    /// <summary>
    /// A budget stored with the trigger in a database comes back with it and bounds the firing: the store keeps the
    /// trigger's data as it was given, zero included.
    /// </summary>
    [TestCase(200L, true)]
    [TestCase(0L, false)]
    public async Task ATriggersOwnBudgetComesBackFromADatabase(long milliseconds, bool interrupted)
    {
        Recorder recorder = new(expectedFirings: 1);

        // The scheduler's default is long enough that only the stored budget can interrupt the hanging job, and only
        // the stored zero can exempt the impatient one from its type's 200 ms.
        await RunScheduler(
            recorder,
            interrupted ? typeof(HangingJob) : typeof(ImpatientJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromSeconds(30)),
            trigger => trigger.WithJobTimeout(TimeSpan.FromMilliseconds(milliseconds)),
            persistent: true);

        recorder.CancellationSeenByJob.Should().Be(interrupted,
            "a stored 200 ms bounds the hanging job, and a stored zero exempts the impatient one from its type's 200 ms");
    }

    /// <summary>
    /// A trigger's budget reaching a scheduler with no timeout middleware is said in the log, once, rather
    /// than ignored in silence: it is data, and the scheduler firing it is the first to know there is
    /// nothing to enforce it with.
    /// </summary>
    [Test]
    public async Task WithoutTheMiddlewareATriggersOwnBudgetIsSaidOnce()
    {
        Recorder recorder = new(expectedFirings: 2);
        RecordingLoggerProvider logs = new();

        await RunScheduler(
            recorder,
            typeof(QuickJob),
            _ => { },
            trigger => trigger
                .WithJobTimeout(TimeSpan.FromSeconds(5))
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMilliseconds(50)).WithRepeatCount(1)),
            services => services.AddLogging(logging => logging.AddProvider(logs)));

        recorder.Executions.Should().Be(2);
        logs.Entries.Where(entry => entry.EventId.Id == 1094).Should().ContainSingle(
            "the warning is said once in the scheduler's life, not once per firing")
            .Which.Level.Should().Be(LogLevel.Warning);
        logs.Entries.Single(entry => entry.EventId.Id == 1094).Message.Should().Contain("AddJobTimeout()",
            "the warning says what to call");
    }

    /// <summary>
    /// The scheduler that has the middleware has nothing to warn about.
    /// </summary>
    [Test]
    public async Task WithTheMiddlewareATriggersOwnBudgetIsNotWarnedAbout()
    {
        Recorder recorder = new(expectedFirings: 1);
        RecordingLoggerProvider logs = new();

        await RunScheduler(
            recorder,
            typeof(QuickJob),
            quartz => quartz.AddJobTimeout(),
            trigger => trigger.WithJobTimeout(TimeSpan.FromSeconds(5)),
            services => services.AddLogging(logging => logging.AddProvider(logs)));

        logs.Entries.Should().NotContain(entry => entry.EventId.Id == 1094);
    }

    /// <summary>
    /// A budget longer than a timer can be armed for is timed in legs, rather than failing the firing it
    /// was meant to bound when the system timer refuses the due time.
    /// </summary>
    /// <remarks>
    /// The clock refuses what <see cref="TimeProvider.System" />'s timers refuse, so that a middleware arming
    /// one timer for the whole budget fails here as it fails in production.
    /// </remarks>
    [Test]
    public async Task ABudgetLongerThanATimerCanWaitIsTimedInLegs()
    {
        SystemLimitedTimeProvider clock = new();
        JobTimeoutMiddleware middleware = new(TimeSpan.Zero, clock, NullLoggerFactory.Instance);

        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.InterruptFireInstance(A<string>._, A<CancellationToken>._)).Returns(new ValueTask<bool>(true));

        IJobExecutionContext context = A.Fake<IJobExecutionContext>();
        A.CallTo(() => context.Scheduler).Returns(scheduler);
        A.CallTo(() => context.FireInstanceId).Returns("fire-1");
        A.CallTo(() => context.JobDetail).Returns(JobBuilder.Create<QuickJob>().WithIdentity("long").Build());
        A.CallTo(() => context.Trigger).Returns(TriggerBuilder.Create()
            .WithIdentity("long")
            .ForJob("long")
            .WithJobTimeout(TimeSpan.FromDays(60))
            .StartNow()
            .Build());

        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ValueTask run = middleware.Invoke(context, (_, _) => new ValueTask(release.Task));

        clock.Advance(TimerLimits.MaxDelay + TimeSpan.FromDays(1));
        A.CallTo(() => scheduler.InterruptFireInstance(A<string>._, A<CancellationToken>._)).MustNotHaveHappened();

        clock.Advance(TimeSpan.FromDays(60) - (TimerLimits.MaxDelay + TimeSpan.FromDays(1)));
        A.CallTo(() => scheduler.InterruptFireInstance("fire-1", A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        release.SetResult();
        Func<Task> finish = async () => await run;
        (await finish.Should().ThrowAsync<JobExecutionException>().WithMessage("*60.00:00:00*"))
            .Which.InnerException.Should().BeOfType<JobTimeoutException>()
            .Which.Timeout.Should().Be(TimeSpan.FromDays(60), "the budget timed in legs is the one the exception carries");
    }

    /// <summary>
    /// The scheduler-wide budget can be a number only the container knows, and it is read when the
    /// scheduler is built rather than when the call is written.
    /// </summary>
    /// <remarks>
    /// The budget here exists only because <c>PostConfigure</c> ran, so a firing that reports it proves
    /// the whole options pipeline was walked. Reading the configuration at registration time — the shape
    /// #3794 reported the migration guide as teaching — would have used the pre-configured value.
    /// </remarks>
    [Test]
    public async Task TheSchedulerWideBudgetCanBeReadFromTheContainer()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(HangingJob), quartz =>
        {
            quartz.Services.Configure<BudgetOptions>(options => options.Timeout = TimeSpan.FromMilliseconds(400));
            quartz.Services.PostConfigure<BudgetOptions>(options => options.Timeout /= 2);
            quartz.AddJobTimeout(provider => provider.GetRequiredService<IOptions<BudgetOptions>>().Value.Timeout);
        });

        recorder.JobException.Should().NotBeNull();
        recorder.JobException!.Message.Should().Contain("00:00:00.2000000",
            "the budget the firing was held to is the post-configured one, not the 400 ms the section said");
    }

    /// <summary>
    /// A budget the container answers with is still a budget, so the rule that it must be positive holds
    /// — it is just reported when the scheduler is built rather than when the call is written.
    /// </summary>
    [Test]
    public async Task ABudgetAnsweredAsNonPositiveIsRefusedWhenTheSchedulerIsBuilt()
    {
        ServiceCollection services = new();
        services.AddQuartz(quartz => quartz.AddJobTimeout(_ => TimeSpan.Zero));

        await using ServiceProvider provider = services.BuildServiceProvider();

        Func<Task> act = async () => await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>()
            .WithMessage("*must be positive*",
                "answering null is how a caller says only the jobs carrying [JobTimeout] are bounded, so zero "
                + "cannot mean the same thing silently");
    }

    /// <summary>
    /// A job that never looks at its token cannot be stopped by anything, and is reported as timed out
    /// when it finally returns.
    /// </summary>
    /// <remarks>
    /// The limit <c>JobInterruptMonitorPlugin</c> always had, kept honest here: cancellation is
    /// cooperative and nothing in .NET aborts code that declines to notice. What the middleware can still
    /// do is refuse to call the overrun a success.
    /// </remarks>
    [Test]
    public async Task AJobThatIgnoresItsTokenIsStillReportedAsTimedOut()
    {
        Recorder recorder = new(expectedFirings: 1);

        await RunScheduler(recorder, typeof(StubbornJob), quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)));

        recorder.Executions.Should().Be(1);
        recorder.JobException.Should().NotBeNull(
            "the job ran past its budget and returned as though nothing had happened; reporting that as a success "
            + "would hide every job whose cancellation handling is broken");
        recorder.JobException!.Message.Should().Contain("timed out");

        JobTimeoutException timeout = recorder.JobException.InnerException.Should().BeOfType<JobTimeoutException>(
            "a job that swallowed its cancellation timed out all the same, so a listener tests one type for both").Subject;
        timeout.Timeout.Should().Be(TimeSpan.FromMilliseconds(200));
        timeout.InnerException.Should().BeNull("the job threw nothing, so there is no cancellation to keep");
    }

    /// <summary>
    /// The reason the timeout is raised as a <see cref="JobExecutionException" /> at all: it makes a
    /// timeout retryable, and the middleware runs again on the retry with the whole budget.
    /// </summary>
    [Test]
    public async Task ATimedOutFiringIsRetriedByTheTriggersRetryPolicy()
    {
        Recorder recorder = new(expectedFirings: 2);

        await RunScheduler(
            recorder,
            typeof(SlowThenQuickJob),
            quartz => quartz.AddJobTimeout(TimeSpan.FromMilliseconds(200)),
            trigger => trigger.WithRetryPolicy(RetryPolicy.Fixed(2, TimeSpan.FromMilliseconds(100))));

        recorder.Executions.Should().Be(2,
            "the timeout reached the trigger as a failure, so its retry policy scheduled another attempt - which "
            + "is the whole reason the middleware rethrows rather than letting the interrupt stand");
        recorder.RetryAttempts.Should().Equal([0, 1],
            "the retry is an ordinary re-acquisition with a new fire instance, so the pipeline runs again and the "
            + "second attempt is handed a fresh budget");
        recorder.JobException.Should().BeNull(
            "the second attempt finished inside its budget, so the occurrence ends successfully");
    }

    /// <summary>
    /// <c>tutorial/job-execution-middleware.md</c>: "Only the firing that overran is interrupted, because
    /// it is named by its fire instance id: two concurrent executions of one job are timed separately."
    /// That sentence is what makes <c>AddJobTimeout</c> safe on a job without
    /// <c>[DisallowConcurrentExecution]</c>, and every other test here runs a single firing, so none of
    /// them would notice an interrupt that reached for the job key instead.
    /// </summary>
    /// <remarks>
    /// The two firings are staggered rather than simultaneous, because two firings of one job type share
    /// one budget and only their start times can make the deadlines differ. The companion is still
    /// running when the earlier firing's budget runs out — it waits for exactly that — so what the
    /// assertions read is one firing being interrupted while another one of the same job is in flight.
    /// </remarks>
    [Test]
    public async Task OnlyTheFiringThatOverranIsInterrupted()
    {
        ConcurrentFiringRecorder recorder = new();

        await RunTwoStaggeredFirings(recorder, budget: TimeSpan.FromSeconds(3), companionDelay: TimeSpan.FromSeconds(1));

        recorder.Entered.Should().BeEquivalentTo([ConcurrentFiringRecorder.Overrunning, ConcurrentFiringRecorder.Companion],
            "both triggers fire the same job, and the job allows concurrent execution");
        recorder.Cancelled.Should().BeEquivalentTo([ConcurrentFiringRecorder.Overrunning],
            "the interrupt names a fire instance, so it reaches the firing that overran and no other execution of "
            + "the same job");
        recorder.OverlapObserved.Should().BeTrue(
            "the companion has to still be in flight when the other firing is interrupted, or this proves nothing "
            + "about two concurrent executions");

        recorder.Outcome(ConcurrentFiringRecorder.Overrunning).Should().NotBeNull()
            .And.Subject.As<JobExecutionException>().Message.Should()
            .Contain("timed out").And.Contain(recorder.FireInstanceOf(ConcurrentFiringRecorder.Overrunning),
                "the failure names the fire instance that spent the budget, which is what tells two concurrent "
                + "firings of one job apart in a log");

        recorder.Outcome(ConcurrentFiringRecorder.Companion).Should().BeNull(
            "the companion had a budget of its own, counted from its own fire, and finished inside it");
    }

    /// <summary>
    /// A scheduler-wide default of nothing is what leaving the argument out already says, so a
    /// non-positive one is a mistake worth refusing where it is written.
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void ANonPositiveSchedulerDefaultIsRefused(int seconds)
    {
        Action act = () => QuartzSchedulerBuilder.Create(q => q.AddJobTimeout(TimeSpan.FromSeconds(seconds)));

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("defaultTimeout");
    }

    [Test]
    public void ABudgetThatIsNotATimeSpanIsRefusedWhereItIsWritten()
    {
        Action act = () => _ = new JobTimeoutAttribute("five minutes");

        act.Should().Throw<ArgumentException>().WithMessage("*TimeSpan*",
            "a value the attribute cannot parse must not quietly come to mean no timeout at all");
    }

    [Test]
    public void ANegativeBudgetIsRefused()
    {
        Action act = () => _ = new JobTimeoutAttribute("-00:00:01");

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("timeout");
    }

    [Test]
    public void ABudgetOfZeroMeansNoTimeout()
    {
        new JobTimeoutAttribute("00:00:00").Timeout.Should().Be(TimeSpan.Zero,
            "zero is the spelling for a job that opts out of a scheduler-wide default");
    }

    /// <summary>
    /// Builds a scheduler with the given configuration, runs one occurrence of the job, and shuts
    /// everything down before returning — so an assertion never races the execution it is about.
    /// </summary>
    private static async Task RunScheduler(
        Recorder recorder,
        Type jobType,
        Action<IQuartzBuilder> configure,
        Action<ITriggerConfigurator<IJob>>? trigger = null,
        Action<IServiceCollection>? configureServices = null,
        Action<IJobConfigurator<IJob>>? job = null,
        bool fireManually = false,
        bool persistent = false,
        Func<IServiceProvider, IScheduler, Task>? afterRun = null)
    {
        string id = Guid.NewGuid().ToString("N");
        JobKey jobKey = new($"job-{id}", $"group-{id}");
        using SqliteTestDatabase? database = persistent ? new SqliteTestDatabase("job-timeout") : null;

        ServiceCollection services = new();
        services.AddSingleton(recorder);
        configureServices?.Invoke(services);
        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options =>
            {
                options.InstanceName = $"timeout-{id}";
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            if (database is not null)
            {
                quartz.UsePersistentStore(store =>
                {
                    store.UseSqlite(Microsoft.Data.Sqlite.SqliteFactory.Instance, database.ConnectionString);
                    store.ProvisionSchema();
                });
            }

            quartz.AddJobListener(new CompletionListener(recorder));
            quartz.AddTriggerListener(new InstructionListener(recorder));
            quartz.AddSchedulerListener(new InterruptListener(recorder));
            configure(quartz);

            quartz.AddJob(jobType, configurator =>
            {
                configurator.WithIdentity(jobKey).StoreDurably();
                job?.Invoke(configurator);
            });

            if (fireManually)
            {
                return;
            }

            quartz.AddTrigger(configurator =>
            {
                configurator
                    .ForJob(jobKey)
                    .WithIdentity($"trigger-{id}")
                    // Exactly one scheduled occurrence, so anything that fires after it is a retry and
                    // nothing else.
                    .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).WithRepeatCount(0))
                    .StartNow();
                trigger?.Invoke(configurator);
            });
        });

        await using ServiceProvider provider = services.BuildServiceProvider();

        IScheduler scheduler = provider.GetRequiredService<IScheduler>();
        try
        {
            await scheduler.Start();
            if (fireManually)
            {
                await scheduler.TriggerJob(jobKey);
            }

            await recorder.WaitForCompletion();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }

        if (afterRun is not null)
        {
            await afterRun(provider, scheduler);
        }
    }

    /// <summary>
    /// Runs two firings of one job over one scheduler: one that overruns the budget, and one that starts
    /// later and is still running when the first one's budget expires.
    /// </summary>
    private static async Task RunTwoStaggeredFirings(
        ConcurrentFiringRecorder recorder,
        TimeSpan budget,
        TimeSpan companionDelay)
    {
        string id = Guid.NewGuid().ToString("N");
        JobKey jobKey = new($"job-{id}", $"group-{id}");

        ServiceCollection services = new();
        services.AddSingleton(recorder);
        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options =>
            {
                options.InstanceName = $"timeout-concurrent-{id}";
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            quartz.AddJobListener(new ConcurrentCompletionListener(recorder));
            quartz.AddJobTimeout(budget);

            quartz.AddJob<TwoSpeedJob>(job => job.WithIdentity(jobKey).StoreDurably());

            quartz.AddTrigger(configurator => configurator
                .ForJob(jobKey)
                .WithIdentity($"overrunning-{id}")
                .UsingJobData(ConcurrentFiringRecorder.RoleKey, ConcurrentFiringRecorder.Overrunning)
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).WithRepeatCount(0))
                .StartNow());

            quartz.AddTrigger(configurator => configurator
                .ForJob(jobKey)
                .WithIdentity($"companion-{id}")
                .UsingJobData(ConcurrentFiringRecorder.RoleKey, ConcurrentFiringRecorder.Companion)
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).WithRepeatCount(0))
                .StartAt(DateTimeOffset.UtcNow.Add(companionDelay)));
        });

        await using ServiceProvider provider = services.BuildServiceProvider();

        IScheduler scheduler = provider.GetRequiredService<IScheduler>();
        try
        {
            await scheduler.Start();
            await recorder.WaitForCompletion();
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }
    }

    /// <summary>
    /// A fake clock whose timers refuse a due time longer than the system's do, as
    /// <see cref="System.Threading.Timer" /> does.
    /// </summary>
    private sealed class SystemLimitedTimeProvider : FakeTimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Refuse(dueTime);
            return new LimitedTimer(base.CreateTimer(callback, state, dueTime, period));
        }

        private static void Refuse(TimeSpan dueTime)
        {
            if (dueTime != Timeout.InfiniteTimeSpan && dueTime > TimerLimits.MaxDelay)
            {
                throw new ArgumentOutOfRangeException(nameof(dueTime), dueTime, "longer than a system timer waits");
            }
        }

        private sealed class LimitedTimer(ITimer inner) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Refuse(dueTime);
                return inner.Change(dueTime, period);
            }

            public void Dispose() => inner.Dispose();

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>
    /// What the firings did, shared by the jobs and the listeners.
    /// </summary>
    public sealed class Recorder
    {
        private readonly Lock gate = new();
        private readonly List<int> retryAttempts = [];
        private readonly List<string> interrupted = [];
        private readonly TaskCompletionSource tokenSignalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource announced = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly int expectedFirings;
        private readonly int expectedInterrupts;

        private int completions;

        /// <param name="expectedFirings">How many firings the job listener must hear of before the run is over.</param>
        /// <param name="expectedInterrupts">
        /// How many <c>JobInterrupted</c> notifications the run must also wait for. The interrupt that announces one runs on
        /// the interrupting thread after it has cancelled the token, so the job, its listeners and the scheduler's
        /// shutdown can all finish first: a test that reads <see cref="Interrupted" /> says how many it expects here.
        /// </param>
        public Recorder(int expectedFirings, int expectedInterrupts = 0)
        {
            this.expectedFirings = expectedFirings;
            this.expectedInterrupts = expectedInterrupts;
            if (expectedInterrupts == 0)
            {
                announced.TrySetResult();
            }
        }

        public int Executions { get; private set; }

        public bool CancellationSeenByJob { get; private set; }

        public JobExecutionException? JobException { get; private set; }

        public SchedulerInstruction? Instruction { get; private set; }

        public string? FireInstanceId { get; private set; }

        public FiringCancellationCause? CauseAtSignal { get; private set; }

        public FiringCancellationCause? CauseSeenByJob { get; private set; }

        public FiringCancellationCause? CauseSeenByListener { get; private set; }

        public IJobExecutionContext? ListenerContext { get; private set; }

        public IReadOnlyList<string> Interrupted
        {
            get
            {
                lock (gate)
                {
                    return [.. interrupted];
                }
            }
        }

        public IReadOnlyList<int> RetryAttempts
        {
            get
            {
                lock (gate)
                {
                    return [.. retryAttempts];
                }
            }
        }

        public void JobEntered(IJobExecutionContext context)
        {
            lock (gate)
            {
                Executions++;
                retryAttempts.Add(context.RetryAttempt);
                FireInstanceId = context.FireInstanceId;
            }
        }

        public void JobSawCancellation()
        {
            lock (gate)
            {
                CancellationSeenByJob = true;
            }
        }

        public void TokenSignalled(FiringCancellationCause cause)
        {
            lock (gate)
            {
                CauseAtSignal = cause;
            }

            tokenSignalled.TrySetResult();
        }

        public Task WaitForTokenSignalled() => tokenSignalled.Task.WaitAsync(TimeSpan.FromSeconds(20));

        public void JobSawCancellation(FiringCancellationCause cause)
        {
            lock (gate)
            {
                CancellationSeenByJob = true;
                CauseSeenByJob = cause;
            }
        }

        public void JobInterrupted(string fireInstanceId)
        {
            bool done;
            lock (gate)
            {
                interrupted.Add(fireInstanceId);
                done = interrupted.Count >= expectedInterrupts;
            }

            if (done)
            {
                announced.TrySetResult();
            }
        }

        public void JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException)
        {
            bool done;
            lock (gate)
            {
                JobException = jobException;
                ListenerContext = context;
                CauseSeenByListener = context.GetCancellationCause();
                done = ++completions >= expectedFirings;
            }

            if (done)
            {
                completed.TrySetResult();
            }
        }

        public void TriggerComplete(SchedulerInstruction instruction)
        {
            lock (gate)
            {
                Instruction = instruction;
            }
        }

        /// <summary>
        /// The run is over when the job listener has heard of every firing and the scheduler listeners of every interrupt
        /// the test expects.
        /// </summary>
        public Task WaitForCompletion() => Task.WhenAll(completed.Task, announced.Task).WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// A job that waits until it is told to stop — and, if nothing tells it, gives up long before a test
    /// runner would, so that a middleware which fails to interrupt fails the test rather than hanging it.
    /// </summary>
    public class HangingJob : IJob
    {
        /// <summary>
        /// Long enough that no test's budget expires by accident, short enough that a shutdown waiting
        /// for jobs to complete always returns.
        /// </summary>
        private static readonly TimeSpan longEnoughToBeInterrupted = TimeSpan.FromSeconds(20);

        private readonly Recorder recorder;

        public HangingJob(Recorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);

            // Not disposed here: the catch below can run before this callback, inline on the thread cancelling the
            // token, and a registration disposed on the way out would be removed unrun.
            _ = cancellationToken.Register(() => recorder.TokenSignalled(context.GetCancellationCause()));
            try
            {
                await Task.Delay(longEnoughToBeInterrupted, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                recorder.JobSawCancellation(context.GetCancellationCause());

                // The callback may still be queued behind this catch on the cancelling thread. Waiting for it means
                // the run, and the listener a test waits on, end after it has run, whatever the order.
                await recorder.WaitForTokenSignalled().ConfigureAwait(false);
                throw;
            }
        }
    }

    /// <summary>
    /// A job with a budget of its own, far shorter than any scheduler default a test sets, which runs
    /// longer than that budget and then finishes on its own.
    /// </summary>
    [JobTimeout("00:00:00.200")]
    public sealed class ImpatientJob : IJob
    {
        private readonly Recorder recorder;

        public ImpatientJob(Recorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                recorder.JobSawCancellation();
                throw;
            }
        }
    }

    /// <summary>
    /// A job that says it has no timeout, and takes longer than the scheduler's default to prove it.
    /// </summary>
    [JobTimeout("00:00:00")]
    public sealed class UnboundedJob : IJob
    {
        private readonly Recorder recorder;

        public UnboundedJob(Recorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                recorder.JobSawCancellation();
                throw;
            }
        }
    }

    public sealed class QuickJob : IJob
    {
        private readonly Recorder recorder;

        public QuickJob(Recorder recorder) => this.recorder = recorder;

        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);
            return default;
        }
    }

    /// <summary>
    /// A job that outstays its budget and never looks at its token.
    /// </summary>
    public sealed class StubbornJob : IJob
    {
        private readonly Recorder recorder;

        public StubbornJob(Recorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);

            // Deliberately not forwarding the token, which is the thing CA2016 exists to flag.
#pragma warning disable CA2016
            await Task.Delay(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
#pragma warning restore CA2016

            if (cancellationToken.IsCancellationRequested)
            {
                recorder.JobSawCancellation();
            }
        }
    }

    /// <summary>
    /// A job that throws a timeout of its own making, with no middleware to time it.
    /// </summary>
    public sealed class SelfTimedJob : IJob
    {
        public static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

        private readonly Recorder recorder;

        public SelfTimedJob(Recorder recorder) => this.recorder = recorder;

        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);
            throw JobExecutionException.FromTimeout(Budget, context);
        }
    }

    /// <summary>
    /// Hands the rest of the chain a context of its own that forwards to the scheduler's.
    /// </summary>
    private sealed class WrappingMiddleware : IJobExecutionMiddleware
    {
        public ValueTask Invoke(IJobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken = default)
        {
            return next(A.Fake<IJobExecutionContext>(options => options.Wrapping(context)), cancellationToken);
        }
    }

    /// <summary>
    /// A job that hangs on its first attempt and returns at once on the next, so a retry can be told
    /// apart from a repeat.
    /// </summary>
    public sealed class SlowThenQuickJob : IJob
    {
        private readonly Recorder recorder;

        public SlowThenQuickJob(Recorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            recorder.JobEntered(context);

            if (context.RetryAttempt > 0)
            {
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                recorder.JobSawCancellation();
                throw;
            }
        }
    }

    /// <summary>
    /// What each of two concurrent firings of one job did, kept per firing rather than per job.
    /// </summary>
    public sealed class ConcurrentFiringRecorder
    {
        public const string RoleKey = "role";
        public const string Overrunning = "overrunning";
        public const string Companion = "companion";

        private readonly Lock gate = new();
        private readonly Dictionary<string, string> fireInstances = [];
        private readonly List<string> cancelled = [];
        private readonly Dictionary<string, JobExecutionException?> outcomes = [];
        private readonly TaskCompletionSource overrunInterrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Entered
        {
            get
            {
                lock (gate)
                {
                    return [.. fireInstances.Keys];
                }
            }
        }

        public IReadOnlyList<string> Cancelled
        {
            get
            {
                lock (gate)
                {
                    return [.. cancelled];
                }
            }
        }

        /// <summary>
        /// Whether the companion firing was in flight at the moment the overrunning one was reported.
        /// </summary>
        public bool OverlapObserved { get; private set; }

        public string FireInstanceOf(string role)
        {
            lock (gate)
            {
                return fireInstances[role];
            }
        }

        public JobExecutionException? Outcome(string role)
        {
            lock (gate)
            {
                return outcomes[role];
            }
        }

        public void Entering(string role, string fireInstanceId)
        {
            lock (gate)
            {
                fireInstances[role] = fireInstanceId;
            }
        }

        public void SawCancellation(string role)
        {
            lock (gate)
            {
                cancelled.Add(role);

                if (role == Overrunning)
                {
                    // Read where it is true or false for a reason: the companion is waiting on the
                    // signal below, so at this instant it has either entered and is in flight, or it
                    // has not started at all and the test is not about two concurrent firings.
                    OverlapObserved = fireInstances.ContainsKey(Companion) && !outcomes.ContainsKey(Companion);
                }
            }

            if (role == Overrunning)
            {
                overrunInterrupted.TrySetResult();
            }
        }

        public void JobWasExecuted(string role, JobExecutionException? jobException)
        {
            bool done;
            lock (gate)
            {
                outcomes[role] = jobException;
                done = outcomes.Count == 2;
            }

            if (done)
            {
                completed.TrySetResult();
            }
        }

        /// <summary>
        /// Held here so the companion firing stays in flight exactly until the other one is interrupted,
        /// and no longer — a wall-clock wait would either be racy or be most of the test's duration.
        /// </summary>
        public Task WaitForTheOverrunToBeInterrupted(CancellationToken cancellationToken)
        {
            return overrunInterrupted.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }

        public Task WaitForCompletion() => completed.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// One job, two roles: the firing that outstays the budget, and the one that starts later and waits
    /// for it to be interrupted before finishing.
    /// </summary>
    public sealed class TwoSpeedJob : IJob
    {
        private readonly ConcurrentFiringRecorder recorder;

        public TwoSpeedJob(ConcurrentFiringRecorder recorder) => this.recorder = recorder;

        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            string role = context.MergedJobDataMap.GetString(ConcurrentFiringRecorder.RoleKey)!;
            recorder.Entering(role, context.FireInstanceId);

            try
            {
                if (role == ConcurrentFiringRecorder.Overrunning)
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await recorder.WaitForTheOverrunToBeInterrupted(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                recorder.SawCancellation(role);
                throw;
            }
        }
    }

    private sealed class ConcurrentCompletionListener : IJobListener
    {
        private readonly ConcurrentFiringRecorder recorder;

        public ConcurrentCompletionListener(ConcurrentFiringRecorder recorder) => this.recorder = recorder;

        public string Name => "concurrent-completion";

        public ValueTask JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
        {
            recorder.JobWasExecuted(context.MergedJobDataMap.GetString(ConcurrentFiringRecorder.RoleKey)!, jobException);
            return default;
        }
    }

    private sealed class CompletionListener : IJobListener
    {
        private readonly Recorder recorder;

        public CompletionListener(Recorder recorder) => this.recorder = recorder;

        public string Name => "completion";

        public ValueTask JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
        {
            recorder.JobWasExecuted(context, jobException);
            return default;
        }
    }

    private sealed class InterruptListener : ISchedulerListener
    {
        private readonly Recorder recorder;

        public InterruptListener(Recorder recorder) => this.recorder = recorder;

        public ValueTask JobInterrupted(IScheduler scheduler, JobKey jobKey, string fireInstanceId, CancellationToken cancellationToken = default)
        {
            recorder.JobInterrupted(fireInstanceId);
            return default;
        }
    }

    private sealed class InstructionListener : ITriggerListener
    {
        private readonly Recorder recorder;

        public InstructionListener(Recorder recorder) => this.recorder = recorder;

        public string Name => "instruction";

        public ValueTask TriggerComplete(
            ITrigger trigger,
            IJobExecutionContext context,
            SchedulerInstruction triggerInstructionCode,
            CancellationToken cancellationToken = default)
        {
            recorder.TriggerComplete(triggerInstructionCode);
            return default;
        }
    }

    /// <summary>
    /// An application's own settings, which is where a scheduler-wide budget usually comes from.
    /// </summary>
    private sealed class BudgetOptions
    {
        public TimeSpan Timeout { get; set; }
    }
}
