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

using System.Diagnostics;

using FakeItEasy;

using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Diagnostics;
using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.HealthChecks;

/// <summary>
/// The rules of a job's health, in the one place they live (#4502): failing, a trigger in ERROR, and no success
/// within a window, with the window declared on the job or configured on the check.
/// </summary>
/// <remarks>
/// The scheduler is scripted, so a trigger can be in ERROR and the reads can be counted; the statuses come from the
/// real in-memory history, written straight into it.
/// </remarks>
public class JobHealthEvaluatorTest
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly JobKey Nightly = new("nightly-report", "reports");
    private static readonly JobKey Hourly = new("hourly-sync", "reports");
    private static readonly JobKey Quiet = new("quiet", "ops");

    [Test]
    public async Task AJobWithNothingWrongIsNotListed()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddMinutes(-1));

        (await fixture.Evaluate()).Should().BeEmpty("the answer is what needs attention");

        JobHealth healthy = (await fixture.Evaluate(new JobHealthQuery { IncludeHealthy = true })).Should().ContainSingle().Subject;
        healthy.Job.Should().Be(Nightly);
        healthy.Status.Should().Be(HealthStatus.Healthy);
        healthy.Reasons.Should().BeEmpty();
        healthy.Requirement.Should().BeNull();
        healthy.RunStatus.Should().NotBeNull().And.Match<JobRunStatus>(x => x.LastResult == JobRunResult.Succeeded);
    }

    [Test]
    public async Task AFailingJobIsDegradedWithItsConsecutiveFailures()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddHours(-3));
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddHours(-2));
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddHours(-1));

        JobHealth health = (await fixture.Evaluate()).Should().ContainSingle().Subject;

        health.Status.Should().Be(HealthStatus.Degraded);
        JobHealthReason reason = health.Reasons.Should().ContainSingle().Subject;
        reason.Kind.Should().Be(JobHealthReasonKind.Failing);
        reason.Status.Should().Be(HealthStatus.Degraded);
        reason.ConsecutiveFailures.Should().Be(2);
        reason.LastFailedAtUtc.Should().Be(Start.AddHours(-1));
        reason.LastFailureMessage.Should().Be("it broke");
        reason.Trigger.Should().BeNull();
        reason.SucceededWithin.Should().BeNull();
    }

    [Test]
    public async Task AFailingReasonOfARunWithFailedItemsNamesThem()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns("core");
        A.CallTo(() => scheduler.SchedulerInstanceId).Returns("node-a");
        JobExecutionContextImpl context = JobExecutionContextBuilder.For(new NoOpJob())
            .WithJob(JobBuilder.Create<NoOpJob>().WithIdentity(Nightly).Build())
            .WithScheduler(scheduler)
            .FiredAt(Start.AddHours(-1))
            .Build();
        context.Result = JobRunReport.FromItems(
            [.. Enumerable.Range(1, 19).Select(i => JobRunItem.Succeeded("tenant-" + i)), JobRunItem.Failed("acme", "timed out")]);
        context.Settle(ExecutionOutcome.Failed, retryScheduled: false);

        // The row the recorder writes, so the reason reads the summary a real run records.
        await fixture.History.AddExecution(ExecutionHistoryEntries.Execution(
            context,
            jobException: null,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            entryId: null));

        JobHealthReason reason = (await fixture.Evaluate()).Should().ContainSingle().Subject.Reasons.Should().ContainSingle().Subject;

        reason.Kind.Should().Be(JobHealthReasonKind.Failing);
        reason.ConsecutiveFailures.Should().Be(1);
        reason.LastFailureMessage.Should().Be("1 of 20 items failed: acme.",
            "the health reason says which tenant failed, not only that the fire did (#4520)");
    }

    [Test]
    public async Task ATriggerInErrorIsOneReasonPerTrigger()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        fixture.InError(new TriggerKey("b", "t"), Nightly);
        fixture.InError(new TriggerKey("a", "t"), Nightly);
        fixture.InNormal(new TriggerKey("c", "t"), Nightly);

        JobHealth health = (await fixture.Evaluate()).Should().ContainSingle().Subject;

        health.Status.Should().Be(HealthStatus.Degraded);
        health.RunStatus.Should().BeNull("a firing the scheduler could not start writes no history row");
        health.Reasons.Should().HaveCount(2, "a store that ignores the state filter is not trusted: the NORMAL trigger is not a reason");
        health.Reasons.Should().AllSatisfy(x =>
        {
            x.Kind.Should().Be(JobHealthReasonKind.TriggerInError);
            x.Status.Should().Be(HealthStatus.Degraded);
        });
        health.Reasons.Select(x => x.Trigger).Should().Equal([new TriggerKey("a", "t"), new TriggerKey("b", "t")], "by group and name");
    }

    [Test]
    public async Task APassedWindowReportsTheRequirementsStatus()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy));
        DateTimeOffset succeeded = Start.AddHours(-2);
        await fixture.Record(Nightly, JobRunResult.Succeeded, succeeded);

        JobHealth health = (await fixture.Evaluate()).Should().ContainSingle().Subject;

        health.Status.Should().Be(HealthStatus.Unhealthy);
        health.Requirement.Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy));
        JobHealthReason late = health.Reasons.Should().ContainSingle().Subject;
        late.Kind.Should().Be(JobHealthReasonKind.NoSuccessWithin);
        late.Status.Should().Be(HealthStatus.Unhealthy);
        late.SucceededWithin.Should().Be(TimeSpan.FromHours(1));
        late.LastSucceededAtUtc.Should().Be(succeeded);
        late.JudgedFromUtc.Should().Be(succeeded);
    }

    [Test]
    public async Task AWindowNotYetPassedIsHealthy()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        await fixture.Record(Nightly, JobRunResult.Skipped, Start.AddMinutes(-59));

        (await fixture.Evaluate()).Should().BeEmpty("a skipped run counts as a success");
    }

    [Test]
    public async Task ANeverSucceededJobIsJudgedFromTheFirstTimeThisProcessEvaluatedIt()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));

        (await fixture.Evaluate()).Should().BeEmpty("a process that has just started gives each job one window to run in");

        fixture.Clock.Advance(TimeSpan.FromMinutes(61));
        JobHealthReason late = (await fixture.Evaluate()).Should().ContainSingle().Which.Reasons.Should().ContainSingle().Subject;

        late.Kind.Should().Be(JobHealthReasonKind.NoSuccessWithin);
        late.LastSucceededAtUtc.Should().BeNull();
        late.JudgedFromUtc.Should().Be(Start, "the instant this process first evaluated the job");
    }

    [Test]
    public async Task EachNeverSucceededJobIsJudgedFromItsOwnFirstEvaluation()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        await fixture.Evaluate();

        fixture.Clock.Advance(TimeSpan.FromHours(5));
        fixture.Store(Hourly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        (await fixture.Evaluate()).Select(x => x.Job).Should().Equal([Nightly], "answered from the last reading while the next is made");
        List<JobHealth> answer = await Eventually(() => fixture.Evaluate(), _ => fixture.Pages == 2);

        answer.Select(x => x.Job).Should().Equal([Nightly],
            "a job stored hours after the first evaluation gets its own window from when it was first seen, not the scheduler's");
    }

    [Test]
    public async Task AConfiguredEntryOverridesTheJobsOwnDeclaration()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(10), HealthStatus.Degraded));
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddHours(-2));

        List<JobHealth> answer = await fixture.Evaluate(configured:
        [
            new RequiredJobOptions { Name = Nightly.Name, Group = Nightly.Group, SucceededWithin = TimeSpan.FromHours(1), Status = HealthStatus.Unhealthy }
        ]);

        JobHealth health = answer.Should().ContainSingle().Subject;
        health.Requirement.Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy), "configuration overrides code");
        health.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Test]
    public async Task AConfiguredJobThatIsNotStoredIsStillJudged()
    {
        Fixture fixture = new();

        List<RequiredJobOptions> configured = [new() { Name = Nightly.Name, Group = Nightly.Group, SucceededWithin = TimeSpan.FromHours(1) }];
        (await fixture.Evaluate(configured: configured)).Should().BeEmpty();
        fixture.Clock.Advance(TimeSpan.FromHours(2));

        (await fixture.Evaluate(configured: configured)).Should().ContainSingle().Which.Job.Should().Be(Nightly,
            "a required job that was never stored has not succeeded either");
    }

    [Test]
    public async Task TheAnswerIsOrderedGravestFirstThenByGroupAndName()
    {
        Fixture fixture = new();
        fixture.Store(Quiet, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.Store(Hourly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy));
        await fixture.Evaluate();
        fixture.Clock.Advance(TimeSpan.FromHours(2));

        (await fixture.Evaluate()).Select(x => x.Job).Should().Equal([Nightly, Quiet, Hourly],
            "Unhealthy before Degraded, then 'ops' before 'reports'");
    }

    [Test]
    public async Task ReasonsAreOrderedGravestFirst()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy));
        fixture.InError(new TriggerKey("t", "reports"), Nightly);
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddHours(-3));
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddHours(-2));

        JobHealth health = (await fixture.Evaluate()).Should().ContainSingle().Subject;

        health.Status.Should().Be(HealthStatus.Unhealthy);
        health.Reasons.Select(x => x.Kind).Should().Equal(
            [JobHealthReasonKind.NoSuccessWithin, JobHealthReasonKind.Failing, JobHealthReasonKind.TriggerInError],
            "the unhealthy window first, then the degraded reasons in the order the kinds are declared");
    }

    [Test]
    public async Task ASelectionAnswersForItsJobsOnly()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        fixture.Store(Hourly);
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddMinutes(-5));
        await fixture.Record(Hourly, JobRunResult.Failed, Start.AddMinutes(-5));

        (await fixture.Evaluate(new JobHealthQuery { Jobs = [Hourly] })).Select(x => x.Job).Should().Equal([Hourly]);
        (await fixture.Evaluate(new JobHealthQuery { Jobs = [Quiet], IncludeHealthy = true })).Should().ContainSingle()
            .Which.Status.Should().Be(HealthStatus.Healthy, "a selected job with nothing wrong is answered when the healthy are asked for");
        (await fixture.Evaluate(new JobHealthQuery { Jobs = [] })).Should().BeEmpty();
    }

    [Test]
    public async Task ASelectionReadsItsJobsDeclarationsFresh()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddHours(-2));
        (await fixture.Evaluate()).Should().BeEmpty();

        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));

        (await fixture.Evaluate(new JobHealthQuery { Jobs = [Nightly] })).Should().ContainSingle()
            .Which.Reasons.Should().ContainSingle().Which.Kind.Should().Be(JobHealthReasonKind.NoSuccessWithin,
                "a job's own answer shows a window declared a moment ago");
        (await fixture.Evaluate()).Should().BeEmpty("every job is read from the index, which is younger than a minute");

        fixture.Clock.Advance(JobHealthEvaluator.IndexLifetime);

        (await fixture.Evaluate()).Should().BeEmpty("a reader is answered from the last reading while the next one is made");
        (await Eventually(() => fixture.Evaluate(), answer => answer.Count == 1)).Should().ContainSingle(
            "the index is read again once it is a minute old, and the next reader is answered from the new reading");
    }

    [Test]
    public async Task TheIndexIsReadAtMostOnceAMinuteAndAPageAtATime()
    {
        Fixture fixture = new();
        for (int i = 0; i < JobHealthEvaluator.IndexPageSize + 3; i++)
        {
            fixture.Store(new JobKey("job-" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), "bulk"));
        }

        await fixture.Evaluate();
        fixture.Pages.Should().Be(2, "five hundred and three jobs are two pages");
        fixture.DetailReads.Should().Be(2, "each page's data maps are read in one read");

        fixture.Clock.Advance(TimeSpan.FromSeconds(59));
        await fixture.Evaluate();
        await fixture.Evaluate(new JobHealthQuery { Jobs = [Nightly] });
        fixture.Pages.Should().Be(2, "nothing is read again inside the minute");

        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await fixture.Evaluate();
        (await Eventually(() => Task.FromResult(fixture.Pages), count => count == 4)).Should().Be(4, "read again once a minute old");
    }

    /// <summary>
    /// The index is read on no caller's token: a probe that gives up stops waiting, and the reading goes on, so the next
    /// probe is answered from it rather than starting again from the first page. Before, the reading ran on the probe's
    /// token: on a large store it outlasted the probe, was cancelled, and started again from zero at the next one.
    /// </summary>
    [Test]
    public async Task AFirstReaderCancelledMidReadingDoesNotStopTheReading()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy));
        await fixture.Record(Nightly, JobRunResult.Succeeded, Start.AddHours(-2));
        fixture.QueryJobsGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using CancellationTokenSource probe = new();
        Task<List<JobHealth>> first = fixture.Evaluate(cancellationToken: probe.Token);
        await probe.CancelAsync();

        Func<Task> waited = async () => await first.WaitAsync(TimeSpan.FromSeconds(10));
        await waited.Should().ThrowAsync<OperationCanceledException>("the reader gives up waiting at once, without the reading being stopped");

        fixture.QueryJobsGate.SetResult();
        List<JobHealth> next = await fixture.Evaluate();

        next.Should().ContainSingle().Which.Requirement.Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy),
            "the next reader is answered from the reading the first one started");
        fixture.Pages.Should().Be(1, "the reading the cancelled reader started went on; nothing started again");
    }

    /// <summary>
    /// Once there is a reading, a reader is answered from it at once while the next is made: a probe never waits for a
    /// scan of the whole store.
    /// </summary>
    [Test]
    public async Task WhileTheIndexIsReadAgainReadersAreAnsweredFromTheLastReading()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddMinutes(-1));
        await fixture.Record(Hourly, JobRunResult.Failed, Start.AddMinutes(-1));
        await fixture.Evaluate();
        (await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, [])).Select(x => x.Job).Should().Equal([Nightly]);

        fixture.Store(Hourly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.QueryJobsGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Clock.Advance(JobHealthEvaluator.IndexLifetime);

        List<JobHealth> during = await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, []).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        during.Select(x => x.Job).Should().Equal([Nightly], "answered at once from the last reading, which knew of no window on the hourly job");

        fixture.QueryJobsGate.SetResult();
        List<JobHealth> after = await Eventually(
            async () => await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, []),
            answer => answer.Count == 2);
        after.Select(x => x.Job).Should().Equal([Hourly, Nightly], "the next reading holds the window declared meanwhile");
    }

    /// <summary>
    /// The health check's reading never waits for the first scan: until it has finished, the configured windows alone are
    /// judged, and the scan goes on.
    /// </summary>
    [Test]
    public async Task TheRequiredOnlyReadingDoesNotWaitForTheFirstScan()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddMinutes(-1));
        await fixture.Record(Hourly, JobRunResult.Failed, Start.AddMinutes(-1));
        fixture.QueryJobsGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<RequiredJobOptions> configured = [new() { Name = Hourly.Name, Group = Hourly.Group, SucceededWithin = TimeSpan.FromHours(1) }];

        List<JobHealth> first = await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, configured).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        first.Select(x => x.Job).Should().Equal([Hourly], "the configured job alone, at once");

        fixture.QueryJobsGate.SetResult();
        List<JobHealth> later = await Eventually(
            async () => await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, configured),
            answer => answer.Count == 2);
        later.Select(x => x.Job).Should().Equal([Hourly, Nightly], "the first reading the check started has finished");
    }

    /// <summary>
    /// The reading outlives whatever started it, so it does not carry the caller's ExecutionContext: its store calls do not
    /// appear under a probe's or a request's span after that request ended.
    /// </summary>
    [Test]
    public async Task TheReadingDoesNotCarryTheCallersActivity()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        Activity? seen = null;
        bool asked = false;
        A.CallTo(() => fixture.Scheduler.QueryJobs(A<JobQuery>._, A<CancellationToken>._)).ReturnsLazily((JobQuery _, CancellationToken _) =>
        {
            seen = Activity.Current;
            asked = true;
            return new ValueTask<PagedResult<JobHeader>>(new PagedResult<JobHeader>([], HasMore: false));
        });

        using (Activity probe = new Activity("health-probe").Start())
        {
            Activity.Current.Should().BeSameAs(probe);
            await fixture.Evaluate();
        }

        asked.Should().BeTrue();
        seen.Should().BeNull("the reading runs outside the probe's span, which ends before it may");
    }

    /// <summary>
    /// A job deleted and stored again starts a window of its own: its first evaluation is forgotten once a reading of the
    /// index no longer holds it, and the keys of jobs that come and go do not pile up.
    /// </summary>
    [Test]
    public async Task ADeletedJobStoredAgainIsJudgedAfresh()
    {
        Fixture fixture = new();
        JobSuccessRequirement hour = new(TimeSpan.FromHours(1), HealthStatus.Degraded);
        fixture.Store(Nightly, hour);
        (await fixture.Evaluate()).Should().BeEmpty("first evaluated now, so it has its window to run in");

        fixture.Remove(Nightly);
        fixture.Clock.Advance(TimeSpan.FromMinutes(61));
        await fixture.Evaluate();
        await Eventually(() => fixture.Evaluate(), answer => answer.Count == 0);

        fixture.Store(Nightly, hour);
        fixture.Clock.Advance(JobHealthEvaluator.IndexLifetime);
        await fixture.Record(Nightly, JobRunResult.Failed, fixture.Clock.GetUtcNow());

        // Failing, it is listed whatever the reading; with its window, once the reading holds it again.
        JobHealth again = (await Eventually(() => fixture.Evaluate(), answer => answer.Count == 1 && answer[0].Requirement is not null))
            .Should().ContainSingle().Subject;

        again.Requirement.Should().Be(hour);
        again.Reasons.Select(x => x.Kind).Should().Equal([JobHealthReasonKind.Failing],
            "stored again a minute ago, it is judged from now: the deleted job's first evaluation, 62 minutes ago, was forgotten");
    }

    [Test]
    public void NothingIsReadUntilSomebodyAsks()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));

        JobHealthEvaluators evaluators = new();
        evaluators.For("core").Should().BeSameAs(evaluators.For("core"), "one evaluator per scheduler name");

        fixture.Pages.Should().Be(0);
        fixture.DetailReads.Should().Be(0);
    }

    [Test]
    public async Task AJobWhoseDataCannotBeReadDoesNotHideTheOthersWindows()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.Store(Hourly);
        fixture.Unreadable(Hourly);
        await fixture.Evaluate();
        fixture.Clock.Advance(TimeSpan.FromHours(2));

        (await fixture.Evaluate()).Select(x => x.Job).Should().Equal([Nightly]);
    }

    [Test]
    public async Task EveryJobIsAnsweredWhenTheHealthyAreAskedFor()
    {
        Fixture fixture = new();
        fixture.Store(Nightly);
        fixture.Store(Hourly);
        await fixture.Record(Hourly, JobRunResult.Failed, Start.AddMinutes(-1));

        List<JobHealth> answer = await fixture.Evaluate(new JobHealthQuery { IncludeHealthy = true });

        answer.Select(x => (x.Job, x.Status)).Should().Equal(
            [(Hourly, HealthStatus.Degraded), (Nightly, HealthStatus.Healthy)]);
    }

    [Test]
    public async Task TheRequiredOnlyReadingAnswersForJobsWithARequirementInOneStatusRead()
    {
        Fixture fixture = new();
        fixture.Store(Nightly, new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded));
        fixture.Store(Hourly);
        await fixture.Record(Nightly, JobRunResult.Failed, Start.AddMinutes(-1));
        await fixture.Record(Hourly, JobRunResult.Failed, Start.AddMinutes(-1));

        await fixture.Evaluate();
        List<JobHealth> answer = await fixture.Evaluator.EvaluateRequired(fixture.Scheduler, fixture.History, []);

        answer.Should().ContainSingle().Which.Job.Should().Be(Nightly,
            "a job without a requirement never moves the health check, however it fails");
        answer[0].Reasons.Should().ContainSingle().Which.Kind.Should().Be(JobHealthReasonKind.Failing,
            "a required job failing inside its window needs attention too");
    }

    [Test]
    public async Task AHistoryThatKeepsNoStatusIsNotSupported()
    {
        Fixture fixture = new();
        IExecutionHistoryStore rowsOnly = A.Fake<IExecutionHistoryStore>(o => o.CallsBaseMethods());

        Func<Task> act = async () => await fixture.Evaluator.Evaluate(fixture.Scheduler, rowsOnly, [], new JobHealthQuery());

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A scripted scheduler named <c>core</c> on a fake clock, the real in-memory history, and an evaluator.
    /// </summary>
    private sealed class Fixture
    {
        private readonly SortedDictionary<JobKey, IJobDetail> jobs = new(Comparer<JobKey>.Create(static (x, y) =>
        {
            int byGroup = string.CompareOrdinal(x.Group, y.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(x.Name, y.Name);
        }));

        private readonly List<TriggerHeader> triggers = [];
        private readonly HashSet<JobKey> unreadable = [];

        public Fixture()
        {
            Clock = new FakeTimeProvider(Start);
            History = new InMemoryExecutionHistoryStore(Options.Create(new ExecutionHistoryOptions()), Clock);
            Evaluator = new JobHealthEvaluator();

            Scheduler = A.Fake<IScheduler>();
            A.CallTo(() => Scheduler.SchedulerName).Returns("core");
            A.CallTo(() => Scheduler.TimeProvider).Returns(Clock);
            // The index is read on the thread pool, beside the test: every read of the jobs takes the lock.
            A.CallTo(() => Scheduler.QueryJobs(A<JobQuery>._, A<CancellationToken>._)).ReturnsLazily((JobQuery query, CancellationToken _) =>
            {
                Interlocked.Increment(ref pages);
                return new ValueTask<PagedResult<JobHeader>>(Page(query));
            });
            A.CallTo(() => Scheduler.GetJobDetails(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._)).ReturnsLazily((IReadOnlyCollection<JobKey> keys, CancellationToken _) =>
            {
                Interlocked.Increment(ref detailReads);
                lock (jobs)
                {
                    if (keys.Any(unreadable.Contains))
                    {
                        throw new JobPersistenceException("a job type that cannot be loaded");
                    }

                    return new ValueTask<List<IJobDetail>>([.. keys.Where(jobs.ContainsKey).Select(key => jobs[key])]);
                }
            });
            A.CallTo(() => Scheduler.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).ReturnsLazily((JobKey key, CancellationToken _) =>
            {
                lock (jobs)
                {
                    return unreadable.Contains(key)
                        ? throw new JobPersistenceException("a job type that cannot be loaded")
                        : new ValueTask<IJobDetail?>(jobs.GetValueOrDefault(key));
                }
            });
            A.CallTo(() => Scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).ReturnsLazily(() =>
                new ValueTask<PagedResult<TriggerHeader>>(new PagedResult<TriggerHeader>([.. triggers], HasMore: false)));
        }

        public FakeTimeProvider Clock { get; }

        public InMemoryExecutionHistoryStore History { get; }

        public JobHealthEvaluator Evaluator { get; }

        public IScheduler Scheduler { get; }

        public int Pages => Volatile.Read(ref pages);

        public int DetailReads => Volatile.Read(ref detailReads);

        /// <summary>When set, the job listing answers only once it is completed: a reading of the index held mid-way.</summary>
        public TaskCompletionSource? QueryJobsGate { get; set; }

        private int pages;
        private int detailReads;

        public void Store(JobKey key, JobSuccessRequirement? requirement = null)
        {
            JobBuilder<NoOpJob> builder = JobBuilder.Create<NoOpJob>().WithIdentity(key).StoreDurably();
            if (requirement is { } required)
            {
                builder = builder.RequireSuccessWithin(required.Within, required.Status);
            }

            lock (jobs)
            {
                jobs[key] = builder.Build();
            }
        }

        public void Remove(JobKey key)
        {
            lock (jobs)
            {
                jobs.Remove(key);
            }
        }

        public void Unreadable(JobKey key)
        {
            lock (jobs)
            {
                unreadable.Add(key);
            }
        }

        public void InError(TriggerKey trigger, JobKey job) => triggers.Add(Header(trigger, job, TriggerState.Error));

        public void InNormal(TriggerKey trigger, JobKey job) => triggers.Add(Header(trigger, job, TriggerState.Normal));

        public async Task Record(JobKey job, JobRunResult result, DateTimeOffset firedAt)
        {
            await History.AddExecution(new ExecutionHistoryEntry(
                SchedulerName: "core",
                SchedulerInstanceId: "node-a",
                JobGroup: job.Group,
                JobName: job.Name,
                TriggerGroup: job.Group,
                TriggerName: job.Name,
                FiredAtUtc: firedAt,
                Duration: TimeSpan.FromSeconds(1),
                Succeeded: result is JobRunResult.Succeeded or JobRunResult.Skipped,
                ExceptionMessage: result == JobRunResult.Failed ? "it broke" : null)
            {
                Result = result
            });
        }

        public async Task<List<JobHealth>> Evaluate(JobHealthQuery? query = null, List<RequiredJobOptions>? configured = null, CancellationToken cancellationToken = default)
        {
            return await Evaluator.Evaluate(Scheduler, History, configured ?? [], query ?? new JobHealthQuery(), cancellationToken);
        }

        private async Task<PagedResult<JobHeader>> Page(JobQuery query)
        {
            if (QueryJobsGate is { } gate)
            {
                await gate.Task;
            }

            lock (jobs)
            {
                List<JobHeader> page = [.. jobs.Keys.Skip(query.Skip).Take(query.Take).Select(static key => new JobHeader(key, null, "Job", true, false, false, false))];
                return new PagedResult<JobHeader>(page, query.Skip + page.Count < jobs.Count);
            }
        }

        private static TriggerHeader Header(TriggerKey trigger, JobKey job, TriggerState state) => new(
            trigger, job, null, "SimpleTrigger", state, Start.AddDays(-1), null, null, null, null, 5, null, null, 0);
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    /// <summary>
    /// Reads until <paramref name="done" /> holds of the answer, for a reading of the index the thread pool finishes beside
    /// the test, for at most ten seconds.
    /// </summary>
    private static async Task<T> Eventually<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            T answer = await read();
            if (done(answer) || DateTime.UtcNow > deadline)
            {
                return answer;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }
}
