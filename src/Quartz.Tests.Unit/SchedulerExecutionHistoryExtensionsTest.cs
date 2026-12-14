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

using System.Net;
using System.Text;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Configuration;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;

namespace Quartz.Tests.Unit;

/// <summary>
/// <see cref="SchedulerExecutionHistoryExtensions.GetExecutionHistoryStore" />: the history a scheduler's recorder
/// writes, reached from the scheduler alone (#4584).
/// </summary>
[NonParallelizable]
public sealed class SchedulerExecutionHistoryExtensionsTest
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);
    private static readonly JobKey Job = new("ledger-close", "billing");

    private readonly List<IAsyncDisposable> containers = [];
    private readonly List<IDisposable> factories = [];
    private readonly List<IScheduler> schedulers = [];
    private SqliteTestDatabase? database;

    [TearDown]
    public async Task TearDown()
    {
        foreach (IScheduler scheduler in schedulers)
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }

        foreach (IAsyncDisposable container in containers)
        {
            await container.DisposeAsync();
        }

        foreach (IDisposable factory in factories)
        {
            factory.Dispose();
        }

        schedulers.Clear();
        containers.Clear();
        factories.Clear();
        database?.Dispose();
        database = null;
    }

    [Test]
    public async Task TheBuiltSchedulerAnswersTheStoreItsRecorderWrites()
    {
        (ServiceProvider container, IScheduler scheduler) = await Built(history: true);
        await scheduler.Start();
        await scheduler.AddJob(JobBuilder.Create<ReportingFailureJob>().WithIdentity(Job).StoreDurably().Build());
        await scheduler.TriggerJobAndWait(Job, WaitLimit);

        IExecutionHistoryStore? store = await scheduler.GetExecutionHistoryStore();

        store.Should().BeSameAs(container.GetRequiredService<IExecutionHistoryStore>(),
            "the scheduler's history is the one its container resolves, which the dashboard and the HTTP API read too");
        PagedResult<ExecutionHistoryEntry> page = await store!.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName });
        page.Items.Should().ContainSingle().Which.JobName.Should().Be(Job.Name, "the recorder wrote the run there");
    }

    /// <summary>
    /// A named scheduler with <c>UseExecutionHistory()</c> answers its own database history, which is what the
    /// dashboard's and the HTTP API's lookup finds for it; the default scheduler beside it answers the shared store.
    /// </summary>
    [Test]
    public async Task EachSchedulerAnswersTheHistoryTheLookupFindsForIt()
    {
        database = new SqliteTestDatabase("history-store-named");

        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartz(q => q.ConfigureScheduler(options => options.InstanceName = "default-" + Guid.NewGuid().ToString("N")));
        services.AddQuartz("reporting", q => q.UsePersistentStore(store =>
        {
            store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
            store.ProvisionSchema();
            store.UseExecutionHistory();
        }));

        ServiceProvider container = services.BuildServiceProvider();
        containers.Add(container);
        IScheduler reporting = await container.GetRequiredKeyedService<ISchedulerFactory>("reporting").GetScheduler();
        IScheduler unnamed = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(reporting);
        schedulers.Add(unnamed);

        IExecutionHistoryStore shared = container.GetRequiredService<IExecutionHistoryStore>();
        IExecutionHistoryStore? reportingStore = await reporting.GetExecutionHistoryStore();
        IExecutionHistoryStore? unnamedStore = await unnamed.GetExecutionHistoryStore();

        reportingStore.Should().BeOfType<AdoExecutionHistoryStore>()
            .And.BeSameAs(ExecutionHistoryLookup.Find(container, attachedStores: null, shared, "reporting", out _, out _),
                "two readers of one scheduler find one history: this and the dashboard's and the HTTP API's lookup");
        unnamedStore.Should().BeOfType<InMemoryExecutionHistoryStore>()
            .And.BeSameAs(ExecutionHistoryLookup.Find(container, attachedStores: null, shared, unnamed.SchedulerName, out _, out _),
                "one scheduler's database history is not another's");
    }

    /// <summary>
    /// The case the issue was opened for: an administration process built by <see cref="QuartzSchedulerBuilder" />,
    /// whose container is private, reads what the nodes ran out of the database they share.
    /// </summary>
    [Test]
    public async Task AnAdministrationProcessBuiltWithoutAContainerReadsTheNodesHistory()
    {
        database = new SqliteTestDatabase("history-store-admin");
        const string SchedulerName = "orders";

        IScheduler worker = await Standalone(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = "node-a";
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.UseExecutionHistory();
            });
        });
        await worker.Start();
        await worker.AddJob(JobBuilder.Create<ReportingFailureJob>().WithIdentity(Job).StoreDurably().Build());
        await worker.TriggerJobAndWait(Job, WaitLimit);

        IScheduler admin = await Standalone(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = "admin";
            });
            q.UseThreadPool<ZeroSizeThreadPool>();
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.UseClusterObserver();
                store.UseExecutionHistory();
            });
        });

        IExecutionHistoryStore history = (await admin.GetExecutionHistoryStore())!;

        history.Should().NotBeNull("UseExecutionHistory() gave the administration process a history over the nodes' database");
        PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = admin.SchedulerName });
        ExecutionHistoryEntry run = page.Items.Should().ContainSingle().Subject;
        run.SchedulerInstanceId.Should().Be("node-a", "the node ran it and wrote the row; the administration process reads it");
        run.Result.Should().Be(JobRunResult.Failed);
        (await history.GetJobRunStatus(admin.SchedulerName, Job))!.ConsecutiveFailures.Should().Be(1);
        (await admin.GetJobHealth()).Should().ContainSingle().Which.Job.Should().Be(Job,
            "GetJobHealth reads the same history the extension hands out");
    }

    [Test]
    public async Task ASchedulerBuiltWithoutAContainerAnswersItsInMemoryHistory()
    {
        IScheduler scheduler = await Standalone(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "standalone-" + Guid.NewGuid().ToString("N");
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            q.Services.AddQuartzExecutionHistory();
        });
        await scheduler.Start();
        await scheduler.AddJob(JobBuilder.Create<ReportingFailureJob>().WithIdentity(Job).StoreDurably().Build());
        await scheduler.TriggerJobAndWait(Job, WaitLimit);

        IExecutionHistoryStore? store = await scheduler.GetExecutionHistoryStore();

        store.Should().BeOfType<InMemoryExecutionHistoryStore>();
        PagedResult<ExecutionHistoryEntry> page = await store!.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = scheduler.SchedulerName });
        page.Items.Should().ContainSingle().Which.JobName.Should().Be(Job.Name);
    }

    [Test]
    public async Task ASchedulerThatKeepsNoHistoryAnswersNull()
    {
        (_, IScheduler withoutHistory) = await Built(history: false);
        IScheduler standaloneWithoutHistory = await Standalone(q =>
            q.ConfigureScheduler(options => options.InstanceName = "standalone-" + Guid.NewGuid().ToString("N")));

        (await withoutHistory.GetExecutionHistoryStore()).Should().BeNull();
        (await standaloneWithoutHistory.GetExecutionHistoryStore()).Should().BeNull();
    }

    [Test]
    public async Task AHistorySwitchedOffAnswersNull()
    {
        (ServiceProvider container, IScheduler scheduler) = await Built(history: true, configureHistory: options => options.MaxEntriesPerScheduler = 0);

        (await scheduler.GetExecutionHistoryStore()).Should().BeNull(
            "MaxEntriesPerScheduler = 0 is the opt-out: the recorder writes nowhere, though the container still holds a store");
        container.GetService<IExecutionHistoryStore>().Should().NotBeNull();
    }

    [Test]
    public async Task TheInjectedSchedulerAndADecoratorAnswerAsTheBuiltOneDoes()
    {
        ServiceProvider container = Container(history: true);
        IExecutionHistoryStore shared = container.GetRequiredService<IExecutionHistoryStore>();

        // Asked before anything built the scheduler: the handle builds it, then answers with its history.
        IScheduler injected = container.GetRequiredService<IScheduler>();
        (await injected.GetExecutionHistoryStore()).Should().BeSameAs(shared);

        IScheduler built = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(built);
        injected.Should().NotBeSameAs(built);
        (await new DelegatingScheduler(injected).GetExecutionHistoryStore()).Should().BeSameAs(shared);
        (await new DelegatingScheduler(new DelegatingScheduler(built)).GetExecutionHistoryStore()).Should().BeSameAs(shared,
            "a decorator hands the question on to the scheduler it ends in");
    }

    [Test]
    public async Task ACancelledAskIsCancelled()
    {
        ServiceProvider container = Container(history: true);
        IScheduler injected = container.GetRequiredService<IScheduler>();
        IScheduler built = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(built);
        using HttpClient client = new(new HistoryRouteHandler()) { BaseAddress = new Uri("http://localhost:8080/") };
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        foreach (IScheduler scheduler in new[] { built, injected, new DelegatingScheduler(built), new HttpScheduler("Remote", client) })
        {
            // Not thrown from the call itself: the answer is a cancelled ValueTask, as an asynchronous member's is.
            ValueTask<IExecutionHistoryStore?> ask = scheduler.GetExecutionHistoryStore(cancelled.Token);
            Func<Task> wait = async () => await ask;
            await wait.Should().ThrowAsync<OperationCanceledException>(scheduler.GetType().Name);
        }
    }

    [Test]
    public async Task ASchedulerOfAnotherKindAnswersNullAndDoesNotThrow()
    {
        IScheduler own = A.Fake<IScheduler>();

        (await own.GetExecutionHistoryStore()).Should().BeNull();
        (await new DelegatingScheduler(own).GetExecutionHistoryStore()).Should().BeNull();

        Func<Task> none = async () => await ((IScheduler) null!).GetExecutionHistoryStore();
        await none.Should().ThrowAsync<ArgumentNullException>();
    }

    /// <summary>
    /// A scheduler in another process answers with its reader of the host's history, the one a wait for a firing on
    /// it polls; a decorator over it, as a cluster target is over its preferred member, answers with the same.
    /// </summary>
    [Test]
    public async Task AnHttpSchedulerAnswersAReaderOfItsHostsHistory()
    {
        using HistoryRouteHandler handler = new();
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://localhost:8080/") };
        HttpScheduler remote = new("Remote", client);

        IExecutionHistoryStore history = (await remote.GetExecutionHistoryStore())!;

        history.Should().NotBeNull();
        (await remote.GetExecutionHistoryStore()).Should().BeSameAs(history, "one reader per scheduler");
        (await new DelegatingScheduler(remote).GetExecutionHistoryStore()).Should().BeSameAs(history);

        HttpScheduler other = new("Remote", client);
        ClusterAwareScheduler cluster = new("a+b", [new ClusterMember("a", other, InstanceId: null), new ClusterMember("b", remote, InstanceId: null)], preferred: 1);
        (await cluster.GetExecutionHistoryStore()).Should().BeSameAs(history,
            "a cluster target's history is its preferred member's, as the dashboard reads it");

        PagedResult<ExecutionHistoryEntry> page = await history.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = "Remote" });
        handler.LastRequestUri.Should().StartWith("http://localhost:8080/schedulers/Remote/history/executions");
        page.Items.Should().ContainSingle().Which.JobName.Should().Be("nightly");

        Func<Task> write = async () => await history.AddExecution(page.Items[0]);
        await write.Should().ThrowAsync<NotSupportedException>("history is recorded where the scheduler runs");
    }

    // ---------------------------------------------------------------------------------------------

    private ServiceProvider Container(bool history, Action<ExecutionHistoryOptions>? configureHistory = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        if (history)
        {
            services.AddQuartzExecutionHistory(configureHistory);
        }

        services.AddQuartz(q => q.ConfigureScheduler(options =>
        {
            options.InstanceName = "history-" + Guid.NewGuid().ToString("N");
            options.IdleWaitTime = TimeSpan.FromSeconds(1);
        }));

        ServiceProvider container = services.BuildServiceProvider();
        containers.Add(container);
        return container;
    }

    private async Task<(ServiceProvider Container, IScheduler Scheduler)> Built(bool history, Action<ExecutionHistoryOptions>? configureHistory = null)
    {
        ServiceProvider container = Container(history, configureHistory);
        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        schedulers.Add(scheduler);
        return (container, scheduler);
    }

    private async Task<IScheduler> Standalone(Action<IQuartzBuilder> configure)
    {
        StandaloneSchedulerFactory factory = QuartzSchedulerBuilder.Create(configure).Build();
        factories.Add(factory);
        IScheduler scheduler = await factory.GetScheduler();
        schedulers.Add(scheduler);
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

    /// <summary>
    /// A host's history route, answering one execution.
    /// </summary>
    private sealed class HistoryRouteHandler : HttpMessageHandler
    {
        public string? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "items": [
                        {
                          "schedulerInstanceId": "node-a",
                          "jobGroup": "batch",
                          "jobName": "nightly",
                          "triggerGroup": "nightly",
                          "triggerName": "at-midnight",
                          "firedAtUtc": "2026-08-26T12:00:00+00:00",
                          "duration": "00:00:01",
                          "succeeded": true
                        }
                      ],
                      "hasMore": false
                    }
                    """, Encoding.UTF8, "application/json")
            });
        }
    }
}
