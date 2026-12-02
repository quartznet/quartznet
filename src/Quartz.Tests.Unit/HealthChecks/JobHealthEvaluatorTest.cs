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

        List<JobHealth> answer = await fixture.Evaluate();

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

        (await fixture.Evaluate()).Should().ContainSingle("the index is read again once it is a minute old");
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
        fixture.Pages.Should().Be(4);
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
            A.CallTo(() => Scheduler.QueryJobs(A<JobQuery>._, A<CancellationToken>._)).ReturnsLazily((JobQuery query, CancellationToken _) =>
            {
                Pages++;
                List<JobHeader> page = [.. jobs.Keys.Skip(query.Skip).Take(query.Take).Select(static key => new JobHeader(key, null, "Job", true, false, false, false))];
                return new ValueTask<PagedResult<JobHeader>>(new PagedResult<JobHeader>(page, query.Skip + page.Count < jobs.Count));
            });
            A.CallTo(() => Scheduler.GetJobDetails(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._)).ReturnsLazily((IReadOnlyCollection<JobKey> keys, CancellationToken _) =>
            {
                DetailReads++;
                if (keys.Any(unreadable.Contains))
                {
                    throw new JobPersistenceException("a job type that cannot be loaded");
                }

                return new ValueTask<List<IJobDetail>>([.. keys.Where(jobs.ContainsKey).Select(key => jobs[key])]);
            });
            A.CallTo(() => Scheduler.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).ReturnsLazily((JobKey key, CancellationToken _) =>
                unreadable.Contains(key)
                    ? throw new JobPersistenceException("a job type that cannot be loaded")
                    : new ValueTask<IJobDetail?>(jobs.GetValueOrDefault(key)));
            A.CallTo(() => Scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).ReturnsLazily(() =>
                new ValueTask<PagedResult<TriggerHeader>>(new PagedResult<TriggerHeader>([.. triggers], HasMore: false)));
        }

        public FakeTimeProvider Clock { get; }

        public InMemoryExecutionHistoryStore History { get; }

        public JobHealthEvaluator Evaluator { get; }

        public IScheduler Scheduler { get; }

        public int Pages { get; private set; }

        public int DetailReads { get; private set; }

        public void Store(JobKey key, JobSuccessRequirement? requirement = null)
        {
            JobBuilder<NoOpJob> builder = JobBuilder.Create<NoOpJob>().WithIdentity(key).StoreDurably();
            if (requirement is { } required)
            {
                builder = builder.RequireSuccessWithin(required.Within, required.Status);
            }

            jobs[key] = builder.Build();
        }

        public void Unreadable(JobKey key) => unreadable.Add(key);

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

        public async Task<List<JobHealth>> Evaluate(JobHealthQuery? query = null, List<RequiredJobOptions>? configured = null)
        {
            return await Evaluator.Evaluate(Scheduler, History, configured ?? [], query ?? new JobHealthQuery());
        }

        private static TriggerHeader Header(TriggerKey trigger, JobKey job, TriggerState state) => new(
            trigger, job, null, "SimpleTrigger", state, Start.AddDays(-1), null, null, null, null, 5, null, null, 0);
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
