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

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Time.Testing;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// Which jobs need attention, read across two nodes of one database (#4502): the run statuses are the database
/// history's and the window travels with the stored job, so a node that ran nothing answers for what another ran.
/// </summary>
[NonParallelizable]
public sealed class JobHealthSqliteTest
{
    private const string SchedulerName = "job-health";

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);
    private static readonly JobKey Job = new("ledger-close", "billing");

    private readonly List<(ServiceProvider Node, IScheduler Scheduler)> nodes = [];
    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateDatabase()
    {
        database = new SqliteTestDatabase("job-health");
    }

    [TearDown]
    public async Task ShutDownEveryNode()
    {
        foreach ((ServiceProvider node, IScheduler scheduler) in nodes)
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
            await node.DisposeAsync();
        }

        nodes.Clear();
        database.Dispose();
    }

    [Test]
    public async Task ANodeThatRanNothingCountsAnotherNodesFailuresAndSeesItsDeclaredWindow()
    {
        IScheduler a = await Node("node-a", clock: null);
        await a.AddJob(JobBuilder.Create<ReportingFailureJob>()
            .WithIdentity(Job)
            .StoreDurably()
            .RequireSuccessWithin(TimeSpan.FromHours(1), HealthStatus.Unhealthy)
            .Build());
        await a.Start();
        await a.TriggerJobAndWait(Job, WaitLimit);
        await a.TriggerJobAndWait(Job, WaitLimit);

        FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
        IScheduler b = await Node("node-b", clock);

        JobHealth failing = (await b.GetJobHealth()).Should().ContainSingle().Subject;
        failing.Job.Should().Be(Job);
        failing.Requirement.Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), HealthStatus.Unhealthy),
            "the window declared on node A is in the stored job's data map, which node B reads from the database");
        failing.Reasons.Should().ContainSingle().Which.ConsecutiveFailures.Should().Be(2,
            "node A's two reported failures are in the database history node B reads");
        failing.RunStatus!.LastSchedulerInstanceId.Should().Be("node-a");

        clock.Advance(TimeSpan.FromMinutes(61));

        JobHealth late = (await b.GetJobHealth(new JobHealthQuery { Jobs = [Job] })).Should().ContainSingle().Subject;
        late.Status.Should().Be(HealthStatus.Unhealthy, "it never succeeded, and node B first evaluated it more than an hour ago");
        late.Reasons.Select(x => x.Kind).Should().Equal([JobHealthReasonKind.NoSuccessWithin, JobHealthReasonKind.Failing]);
    }

    private async Task<IScheduler> Node(string instanceId, FakeTimeProvider? clock)
    {
        ServiceCollection services = new();
        services.AddLogging();
        if (clock is not null)
        {
            services.AddSingleton<TimeProvider>(clock);
        }

        services.AddQuartzExecutionHistory();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = instanceId;
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.UseExecutionHistory();
            });
        });

        ServiceProvider node = services.BuildServiceProvider();
        IScheduler scheduler = await node.GetRequiredService<ISchedulerFactory>().GetScheduler();
        nodes.Add((node, scheduler));
        return scheduler;
    }

    public sealed class ReportingFailureJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            context.Result = JobRunReport.Failed("the ledger did not balance");
            return default;
        }
    }
}
