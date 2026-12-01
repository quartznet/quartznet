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

using FakeItEasy;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;

namespace Quartz.Tests.Unit;

/// <summary>
/// <see cref="TriggerJobOptions" /> and the <c>TriggerJob</c> overloads that take it (#4504): who asked for a manual
/// run rides on its trigger's own map, reaches the job through <see cref="FiringOccurrence.RequestedBy" />, and lands
/// in its history row.
/// </summary>
[NonParallelizable]
public sealed class TriggerJobOptionsTest
{
    private const string JobGroup = "requested";

    private static readonly TimeSpan waitLimit = TimeSpan.FromSeconds(30);

    private readonly List<ServiceProvider> containers = [];
    private readonly List<IScheduler> schedulers = [];

    [SetUp]
    public void SetUp()
    {
        Occurrences.Reset();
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

    [Test]
    public async Task TheInterfaceMemberGetsACopyCarryingTheRequesterAndTheCallersMapIsLeftAlone()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        JobKey job = new("export", JobGroup);
        JobDataMap data = new() { ["reason"] = "rerun" };
        JobDataMap? sent = null;
        A.CallTo(() => scheduler.TriggerJob(job, A<JobDataMap?>._, A<CancellationToken>._))
            .Invokes((JobKey _, JobDataMap? map, CancellationToken _) => sent = map);

        await scheduler.TriggerJob(job, new TriggerJobOptions { Data = data, RequestedBy = "alice" });

        sent.Should().NotBeNull().And.NotBeSameAs(data, "the options' map is copied, as the named-key overload copies it");
        sent!.GetString("reason").Should().Be("rerun");
        sent.GetString(SchedulerConstants.RequestedBy).Should().Be("alice");
        data.ContainsKey(SchedulerConstants.RequestedBy).Should().BeFalse("the caller's map is left as it was");
        // Without a trigger key it is the interface member, so HttpScheduler keeps the trigger route at Operate.
        A.CallTo(() => scheduler.ScheduleJob(A<ITrigger>._, A<ScheduleJobOptions>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task DefaultOptionsAreTriggerJobWithNoData()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        JobKey job = new("export", JobGroup);
        using CancellationTokenSource source = new();

        await scheduler.TriggerJob(job, default(TriggerJobOptions), source.Token);
        await scheduler.TriggerJob(job, new TriggerJobOptions { RequestedBy = "   " }, source.Token);

        A.CallTo(() => scheduler.TriggerJob(job, null, source.Token)).MustHaveHappenedTwiceExactly();
    }

    [Test]
    public async Task OptionsAsTheSecondArgumentBindToTheNonGenericOverload()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        JobKey job = new("export", JobGroup);

        // The generic TriggerJob<TInput>(jobKey, input, token) would take the options as an input and schedule a
        // trigger of its own; the non-generic overload is preferred, so the call reaches the interface member.
        await scheduler.TriggerJob(job, new TriggerJobOptions { RequestedBy = "alice" });

        A.CallTo(() => scheduler.TriggerJob(job, A<JobDataMap?>.That.Matches(m => m != null && !m.ContainsKey(SchedulerConstants.JobInput)), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => scheduler.ScheduleJob(A<ITrigger>._, A<ScheduleJobOptions>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task ARequesterIsCutToItsLimitNeverBetweenASurrogatePair()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        JobKey job = new("export", JobGroup);
        List<JobDataMap?> sent = [];
        A.CallTo(() => scheduler.TriggerJob(job, A<JobDataMap?>._, A<CancellationToken>._))
            .Invokes((JobKey _, JobDataMap? map, CancellationToken _) => sent.Add(map));

        string plain = new('a', TriggerJobOptions.MaxRequestedByLength + 40);
        string straddling = new string('a', TriggerJobOptions.MaxRequestedByLength - 1) + "\U0001F600";
        await scheduler.TriggerJob(job, new TriggerJobOptions { RequestedBy = plain });
        await scheduler.TriggerJob(job, new TriggerJobOptions { RequestedBy = straddling });

        sent[0]!.GetString(SchedulerConstants.RequestedBy).Should().Be(plain[..TriggerJobOptions.MaxRequestedByLength]);
        sent[1]!.GetString(SchedulerConstants.RequestedBy).Should().Be(straddling[..(TriggerJobOptions.MaxRequestedByLength - 1)],
            "the emoji's two halves would straddle the limit, so both go");
        TriggerJobOptions.MaxRequestedByLength.Should().Be(PauseDetails.MaxRequestedByLength, "a pause's requester and a run's are one fact");
    }

    [Test]
    public async Task ABlankRequesterDropsOneTheDataCarried()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        JobKey job = new("export", JobGroup);
        JobDataMap? sent = null;
        A.CallTo(() => scheduler.TriggerJob(job, A<JobDataMap?>._, A<CancellationToken>._))
            .Invokes((JobKey _, JobDataMap? map, CancellationToken _) => sent = map);
        JobDataMap copied = new() { ["reason"] = "rerun", [SchedulerConstants.RequestedBy] = "mallory" };

        await scheduler.TriggerJob(job, new TriggerJobOptions { Data = copied, RequestedBy = "" });

        sent!.ContainsKey(SchedulerConstants.RequestedBy).Should().BeFalse(
            "a map copied from another run must not name that run's requester; the options say who asked");
        sent.GetString("reason").Should().Be("rerun");
    }

    [Test]
    public async Task ATriggerKeyStoresTheFiringUnderItAndRefusesATakenOne()
    {
        (IScheduler scheduler, _) = await Build();
        JobKey job = await AddDurable(scheduler, "export");
        TriggerKey key = new("rerun-7", "requests");

        await scheduler.TriggerJob(job, new TriggerJobOptions { TriggerKey = key, RequestedBy = "alice", Data = new JobDataMap { ["reason"] = "rerun" } });
        Func<Task> again = async () => await scheduler.TriggerJob(job, new TriggerJobOptions { TriggerKey = key, RequestedBy = "bob" });

        ITrigger stored = (await scheduler.GetTrigger(key))!;
        stored.JobDataMap.GetString(SchedulerConstants.ManualTrigger).Should().Be("true");
        stored.JobDataMap.GetString(SchedulerConstants.RequestedBy).Should().Be("alice");
        stored.JobDataMap.GetString("reason").Should().Be("rerun");
        await again.Should().ThrowAsync<ObjectAlreadyExistsException>("a named key is never re-keyed, as the named-key overload refuses it");
    }

    [Test]
    public async Task TheTypedOverloadCarriesTheInputTheDataAndTheRequester()
    {
        (IScheduler scheduler, _) = await Build();
        JobKey job = await AddDurable(scheduler, "export");
        TriggerKey named = new("rerun-8", "requests");

        TriggerKey generated = await scheduler.TriggerJob(job, "payload", new TriggerJobOptions { RequestedBy = "alice", Data = new JobDataMap { ["reason"] = "rerun" } });
        TriggerKey answered = await scheduler.TriggerJob(job, "payload", new TriggerJobOptions { TriggerKey = named, RequestedBy = "bob" });
        Func<Task> again = async () => await scheduler.TriggerJob(job, "payload", new TriggerJobOptions { TriggerKey = named });

        ITrigger first = (await scheduler.GetTrigger(generated))!;
        generated.Name.Should().StartWith("MT_");
        first.JobDataMap.GetString(SchedulerConstants.JobInput).Should().NotBeNullOrEmpty();
        first.JobDataMap.GetString("reason").Should().Be("rerun");
        first.JobDataMap.GetString(SchedulerConstants.RequestedBy).Should().Be("alice");
        answered.Should().Be(named);
        (await scheduler.GetTrigger(named))!.JobDataMap.GetString(SchedulerConstants.RequestedBy).Should().Be("bob");
        await again.Should().ThrowAsync<ObjectAlreadyExistsException>();
    }

    [Test]
    public async Task ATakenNamedKeyIsNotRetriedUnderANewOne()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.TimeProvider).Returns(TimeProvider.System);
        A.CallTo(() => scheduler.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).Returns((IJobDetail?) null);
        A.CallTo(() => scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerHeader>([], HasMore: false));
        A.CallTo(() => scheduler.ScheduleJob(A<ITrigger>._, A<ScheduleJobOptions>._, A<CancellationToken>._)).Throws(new ObjectAlreadyExistsException("taken"));

        Func<Task> act = async () => await scheduler.TriggerJob(new JobKey("export", JobGroup), "payload", new TriggerJobOptions { TriggerKey = new TriggerKey("rerun", "requests") });

        await act.Should().ThrowAsync<ObjectAlreadyExistsException>();
        A.CallTo(() => scheduler.ScheduleJob(A<ITrigger>._, A<ScheduleJobOptions>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task AnInputThatIsATokenIsRefused()
    {
        IScheduler scheduler = A.Fake<IScheduler>();

        Func<Task> act = async () => await scheduler.TriggerJob(new JobKey("export", JobGroup), CancellationToken.None, new TriggerJobOptions());

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*not a job input*");
        A.CallTo(scheduler).MustNotHaveHappened();
    }

    [Test]
    public async Task ANullSchedulerOrJobKeyIsRefused()
    {
        TriggerJobOptions options = new() { RequestedBy = "alice" };
        Func<Task> noScheduler = async () => await SchedulerJobExtensions.TriggerJob(null!, new JobKey("export", JobGroup), options);
        Func<Task> noJob = async () => await A.Fake<IScheduler>().TriggerJob(null!, options);
        Func<Task> noTypedScheduler = async () => await SchedulerJobExtensions.TriggerJob(null!, new JobKey("export", JobGroup), "x", options);
        Func<Task> noTypedJob = async () => await A.Fake<IScheduler>().TriggerJob(null!, "x", options);

        await noScheduler.Should().ThrowAsync<ArgumentNullException>().WithParameterName("scheduler");
        await noJob.Should().ThrowAsync<ArgumentNullException>().WithParameterName("jobKey");
        await noTypedScheduler.Should().ThrowAsync<ArgumentNullException>().WithParameterName("scheduler");
        await noTypedJob.Should().ThrowAsync<ArgumentNullException>().WithParameterName("jobKey");
    }

    [Test]
    public async Task TheJobAndItsHistoryRowNameWhoAskedForTheRun()
    {
        (IScheduler scheduler, ServiceProvider container) = await Build();
        JobKey job = await AddDurable(scheduler, "export");
        TriggerKey key = new("rerun-9", "requests");
        await scheduler.Start();

        await scheduler.TriggerJob(job, new TriggerJobOptions { TriggerKey = key, RequestedBy = "alice" });

        FiringOccurrence occurrence = await Occurrences.Of(job).WaitAsync(waitLimit);
        occurrence.Origin.Should().Be(FiringOrigin.Manual);
        occurrence.RequestedBy.Should().Be("alice");

        ExecutionHistoryEntry entry = await Eventually(container, new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Trigger = key });
        entry.Origin.Should().Be(FiringOrigin.Manual);
        entry.RequestedBy.Should().Be("alice", "the history row records the occurrence's requester");
    }

    [Test]
    public async Task AScheduledRunsHistoryRowNamesNobody()
    {
        (IScheduler scheduler, ServiceProvider container) = await Build();
        JobKey job = await AddDurable(scheduler, "export");
        await scheduler.Start();

        TriggerKey key = new("plain", "requests");
        await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity(key).ForJob(job).UsingJobData(SchedulerConstants.RequestedBy, "mallory").StartNow().Build());

        ExecutionHistoryEntry entry = await Eventually(container, new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName, Trigger = key });
        entry.Origin.Should().Be(FiringOrigin.Schedule);
        entry.RequestedBy.Should().BeNull("nobody asks for a scheduled run, whatever its data says");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Helpers
    //////////////////////////////////////////////////////////////////////////////////////////////

    private async Task<(IScheduler Scheduler, ServiceProvider Container)> Build()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartzExecutionHistory();
        services.AddQuartz(q => q.ConfigureScheduler(options =>
        {
            options.InstanceName = "requested-" + Guid.NewGuid().ToString("N");
            options.IdleWaitTime = TimeSpan.FromSeconds(1);
        }));

        ServiceProvider container = services.BuildServiceProvider();
        containers.Add(container);

        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(scheduler);
        return (scheduler, container);
    }

    private static async Task<JobKey> AddDurable(IScheduler scheduler, string name)
    {
        JobKey key = new(name, JobGroup);
        await scheduler.AddJob(JobBuilder.Create<OccurrenceJob>().WithIdentity(key).StoreDurably().Build());
        return key;
    }

    private static async Task<ExecutionHistoryEntry> Eventually(ServiceProvider container, ExecutionHistoryQuery query)
    {
        IExecutionHistoryStore store = container.GetRequiredService<IExecutionHistoryStore>();
        DateTimeOffset deadline = DateTimeOffset.UtcNow + waitLimit;

        while (true)
        {
            PagedResult<ExecutionHistoryEntry> page = await store.QueryExecutions(query);
            if (page.Items.Count > 0)
            {
                return page.Items.Should().ContainSingle("one run was fired under the key").Subject;
            }

            DateTimeOffset.UtcNow.Should().BeBefore(deadline, "the recorder writes as the firing completes");
            await Task.Delay(20);
        }
    }

    /// <summary>What each job's first firing said about its occurrence.</summary>
    private static class Occurrences
    {
        private static readonly ConcurrentDictionary<JobKey, TaskCompletionSource<FiringOccurrence>> first = new();

        public static void Reset() => first.Clear();

        public static Task<FiringOccurrence> Of(JobKey job) => Slot(job).Task;

        public static void Record(JobKey job, FiringOccurrence occurrence) => Slot(job).TrySetResult(occurrence);

        private static TaskCompletionSource<FiringOccurrence> Slot(JobKey job)
            => first.GetOrAdd(job, _ => new TaskCompletionSource<FiringOccurrence>(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private sealed class OccurrenceJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            Occurrences.Record(context.JobDetail.Key, context.GetOccurrence());
            return default;
        }
    }
}
