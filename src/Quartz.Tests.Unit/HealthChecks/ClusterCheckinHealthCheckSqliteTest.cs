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

using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Impl.AdoJobStore;

namespace Quartz.Tests.Unit.HealthChecks;

/// <summary>
/// What the health check reports for a clustered node with no check-in row in a real store: one that has never
/// checked in, and one whose peers have removed it.
/// </summary>
/// <remarks>
/// SQLite is never clustered, so the store is told it is once it has initialized. The check-in rows can be read and
/// not written, as for a database user without the permission, so the check's own query answers.
/// </remarks>
public sealed class ClusterCheckinHealthCheckSqliteTest
{
    private static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateDatabase() => database = new SqliteTestDatabase("cluster-checkin-health");

    [TearDown]
    public void DeleteDatabase() => database.Dispose();

    [Test]
    public async Task ANodeThatHasNeverCheckedInIsDegradedUntilItDoes()
    {
        await using Node node = await Node.Create(database, "node-a");
        node.Delegate.CheckInsCannotBeWritten = true;

        await node.Scheduler.Start();
        node.Scheduler.Status.Should().Be(SchedulerStatus.Running, "a failed first check-in does not fail the start");
        await Until(async () => (await node.Check()).Status != HealthStatus.Healthy);

        HealthReportEntry result = await node.Check();
        result.Status.Should().Be(HealthStatus.Degraded, "it fires nothing until it has checked in");
        result.Description.Should().Contain("node-a").And.Contain("no check-in row");

        node.Delegate.CheckInsCannotBeWritten = false;
        await Until(async () => (await node.Check()).Status == HealthStatus.Healthy);
    }

    /// <summary>
    /// The peers judge a silent node failed after one interval and the threshold, sooner than the tolerance, and
    /// remove its row: the age of the last check-in is then gone, and the node still has to be reported.
    /// </summary>
    [Test]
    public async Task ANodeItsPeersHaveRemovedIsDegraded()
    {
        await using Node node = await Node.Create(database, "node-a");
        await using Node peer = await Node.Create(database, "node-b");
        await node.Scheduler.Start();
        await peer.Scheduler.Start();
        (await CheckInRows("node-a")).Should().Be(1, "the premise: the node has checked in");

        node.Delegate.CheckInsCannotBeWritten = true;
        await Until(async () => await CheckInRows("node-a") == 0);

        // The peer can be quicker than the tolerance, which counts from when the node started running.
        await Until(async () => (await node.Check()).Status != HealthStatus.Healthy);
        HealthReportEntry result = await node.Check();
        result.Status.Should().Be(HealthStatus.Degraded, "its peers recover its firings while it is running");
        result.Description.Should().Contain("node-a").And.Contain("no check-in row");
    }

    private async Task<long> CheckInRows(string instanceId)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM QRTZ_SCHEDULER_STATE WHERE INSTANCE_NAME = @instance";
        command.Parameters.AddWithValue("@instance", instanceId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        long started = TimeProvider.System.GetTimestamp();
        while (!await condition())
        {
            TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(patience);
            await Task.Delay(20);
        }
    }

    /// <summary>One clustered node on the shared database, with its health check.</summary>
    private sealed class Node : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        private Node(ServiceProvider provider, IScheduler scheduler, UnwritableCheckInDelegate driverDelegate)
        {
            this.provider = provider;
            Scheduler = scheduler;
            Delegate = driverDelegate;
        }

        public IScheduler Scheduler { get; }

        public UnwritableCheckInDelegate Delegate { get; }

        public static async Task<Node> Create(SqliteTestDatabase database, string instanceId)
        {
            UnwritableCheckInDelegate driverDelegate = new();
            LocalTransactionJobStore? store = null;

            ServiceCollection services = new();
            services.AddLogging();
            services.Configure<ClusteringOptions>(options =>
            {
                options.CheckinInterval = TimeSpan.FromMilliseconds(200);
                options.CheckinMisfireThreshold = TimeSpan.FromMilliseconds(200);
            });
            services.Configure<AdoJobStoreOptions>(options => options.DbRetryInterval = TimeSpan.FromMilliseconds(200));
            services.AddQuartz(q =>
            {
                q.ConfigureScheduler(options =>
                {
                    options.InstanceName = "orders";
                    options.InstanceId = instanceId;
                });

                // First wins: the persistent store below is configured, and this is the store built.
                q.UseJobStore(serviceProvider => store = ActivatorUtilities.CreateInstance<LocalTransactionJobStore>(serviceProvider));
                q.UsePersistentStore(persistent =>
                {
                    // Before UseSqlite, whose delegate registration is try-add.
                    persistent.UseDriverDelegate(_ => driverDelegate);
                    persistent.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                    persistent.ProvisionSchema();
                });
                q.AddQuartzHealthChecks();
            });

            ServiceProvider provider = services.BuildServiceProvider();
            IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
            store!.JoinCluster();
            return new Node(provider, scheduler, driverDelegate);
        }

        public async Task<HealthReportEntry> Check()
        {
            HealthReport report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();
            return report.Entries.Should().ContainSingle().Which.Value;
        }

        public async ValueTask DisposeAsync()
        {
            await Scheduler.Shutdown();
            await provider.DisposeAsync();
        }
    }

    /// <summary>SQLite's delegate, whose writes of this node's check-in row fail while told to.</summary>
    private sealed class UnwritableCheckInDelegate : SQLiteDelegate
    {
        private volatile bool checkInsCannotBeWritten;

        public bool CheckInsCannotBeWritten
        {
            get => checkInsCannotBeWritten;
            set => checkInsCannotBeWritten = value;
        }

        public override ValueTask<int> UpdateSchedulerState(
            ConnectionAndTransactionHolder conn,
            string instanceId,
            DateTimeOffset checkInTime,
            CancellationToken cancellationToken = default)
        {
            if (checkInsCannotBeWritten)
            {
                throw new InvalidOperationException("The check-in rows cannot be written.");
            }

            return base.UpdateSchedulerState(conn, instanceId, checkInTime, cancellationToken);
        }
    }
}
