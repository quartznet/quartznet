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
using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.HealthChecks;

/// <summary>
/// <see cref="SchedulerJobHealthExtensions.GetJobHealth" /> on the scheduler Quartz builds, through real firings
/// (#4502).
/// </summary>
[NonParallelizable]
public sealed class SchedulerJobHealthExtensionsTest
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

    private readonly List<ServiceProvider> containers = [];
    private readonly List<IScheduler> schedulers = [];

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

    [Test]
    public async Task AReportedFailureIsFailing()
    {
        IScheduler scheduler = await Started(history: true);
        JobKey job = new("reports-failure", "health");
        await scheduler.AddJob(JobBuilder.Create<ReportingFailureJob>().WithIdentity(job).StoreDurably().Build());

        await scheduler.TriggerJobAndWait(job, WaitLimit);

        JobHealth health = (await scheduler.GetJobHealth()).Should().ContainSingle().Subject;
        health.Job.Should().Be(job);
        health.Status.Should().Be(HealthStatus.Degraded);
        JobHealthReason reason = health.Reasons.Should().ContainSingle().Subject;
        reason.Kind.Should().Be(JobHealthReasonKind.Failing,
            "a run that reports JobRunReport.Failed and returns is a failure everywhere (#4503), and the history has always counted it");
        reason.ConsecutiveFailures.Should().Be(1);
        reason.LastFailureMessage.Should().Be("the ledger did not balance");
    }

    [Test]
    public async Task ASuccessIsHealthyAndAnsweredWhenAsked()
    {
        IScheduler scheduler = await Started(history: true);
        JobKey job = new("succeeds", "health");
        await scheduler.AddJob(
            JobBuilder.Create<SucceedingJob>().WithIdentity(job).StoreDurably().RequireSuccessWithin(TimeSpan.FromHours(1)).Build(),
            default);

        await scheduler.TriggerJobAndWait(job, WaitLimit);

        (await scheduler.GetJobHealth()).Should().BeEmpty();
        JobHealth health = (await scheduler.GetJobHealth(new JobHealthQuery { Jobs = [job], IncludeHealthy = true })).Should().ContainSingle().Subject;
        health.Status.Should().Be(HealthStatus.Healthy);
        health.Requirement.Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Degraded), "read off the stored job");
        health.RunStatus.Should().NotBeNull();
        health.RunStatus!.LastSucceededAtUtc.Should().NotBeNull();
    }

    [Test]
    public async Task ATriggerTheSchedulerCouldNotStartIsInError()
    {
        IScheduler scheduler = await Started(history: true, configure: q => q.UseJobFactory(new ThrowingJobFactory()));
        JobKey job = new("cannot-be-built", "health");
        TriggerKey trigger = new("now", "health");

        await scheduler.ScheduleJob(
            JobBuilder.Create<SucceedingJob>().WithIdentity(job).Build(),
            TriggerBuilder.Create().WithIdentity(trigger).StartNow().Build());
        await WaitForState(scheduler, trigger, TriggerState.Error);

        JobHealth health = (await scheduler.GetJobHealth()).Should().ContainSingle().Subject;
        health.RunStatus.Should().BeNull("a firing the scheduler could not start writes no history row, so only the trigger's state tells");
        JobHealthReason reason = health.Reasons.Should().ContainSingle().Subject;
        reason.Kind.Should().Be(JobHealthReasonKind.TriggerInError);
        reason.Trigger.Should().Be(trigger);
    }

    [Test]
    public async Task TheInjectedSchedulerAnswersAsTheBuiltOneDoes()
    {
        IScheduler built = await Started(history: true);
        IScheduler injected = containers[^1].GetRequiredService<IScheduler>();
        JobKey job = new("reports-failure", "health");
        await built.AddJob(JobBuilder.Create<ReportingFailureJob>().WithIdentity(job).StoreDurably().Build());
        await built.TriggerJobAndWait(job, WaitLimit);

        injected.Should().NotBeSameAs(built);
        (await injected.GetJobHealth()).Select(x => x.Job).Should().Equal([job]);
        (await new DelegatingScheduler(injected).GetJobHealth()).Select(x => x.Job).Should().Equal([job],
            "a decorator hands the question on to the scheduler it ends in");
    }

    [Test]
    public async Task ASchedulerWithNoHistoryIsNotSupported()
    {
        IScheduler scheduler = await Started(history: false);

        Func<Task> act = async () => await scheduler.GetJobHealth();

        await act.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*keeps no execution history*AddQuartzExecutionHistory()*UseExecutionHistory()*");
    }

    [Test]
    public async Task ASchedulerOfYourOwnIsNotSupported()
    {
        IScheduler own = A.Fake<IScheduler>();
        A.CallTo(() => own.SchedulerName).Returns("own");

        Func<Task> direct = async () => await own.GetJobHealth();
        Func<Task> wrapped = async () => await new DelegatingScheduler(own).GetJobHealth();

        await direct.Should().ThrowAsync<NotSupportedException>().WithMessage("*'own'*cannot say which of its jobs need attention*");
        await wrapped.Should().ThrowAsync<NotSupportedException>().WithMessage("*'own'*", "the refusal names the scheduler the wrapping ends in");
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<IScheduler> Started(bool history, Action<IQuartzBuilder>? configure = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        if (history)
        {
            services.AddQuartzExecutionHistory();
        }

        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "health-" + Guid.NewGuid().ToString("N");
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            configure?.Invoke(q);
        });

        ServiceProvider container = services.BuildServiceProvider();
        containers.Add(container);

        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(scheduler);
        await scheduler.Start();
        return scheduler;
    }

    private static async Task WaitForState(IScheduler scheduler, TriggerKey trigger, TriggerState state)
    {
        using CancellationTokenSource timeout = new(WaitLimit);
        while (await scheduler.GetTriggerState(trigger) != state)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

    public sealed class ReportingFailureJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            context.Result = JobRunReport.Failed("the ledger did not balance");
            return default;
        }
    }

    public sealed class SucceedingJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    private sealed class ThrowingJobFactory : IJobFactory
    {
        public ValueTask<JobScope> CreateJob(TriggerFiredBundle bundle, IScheduler scheduler, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("the job cannot be built");
        }

        public ValueTask ReturnJob(JobScope scope, CancellationToken cancellationToken = default) => default;
    }
}
