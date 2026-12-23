using Microsoft.Extensions.DependencyInjection;

using Quartz.Impl.AdoJobStore;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A clustered node whose first start failed once its check-in loop and misfire handler had started, on a real
/// database, watched by a peer: the failed start stopped both and left the cluster, and the next start continues
/// it and joins the cluster as a node starting does.
/// </summary>
/// <remarks>
/// <para>
/// The unit fixture <c>FailedFirstStartSqliteTest</c> covers every stage over SQLite, which a store is told is
/// clustered only once it has initialized and which locks in process. This is the same promise over the row
/// locks a cluster coordinates through, with a second node reading the state table.
/// </para>
/// <para>
/// A clustered store reports a failed first check-in and goes on, so the start fails through the store's own
/// seam, after its misfire handler has started, as a thread that cannot be created would.
/// </para>
/// </remarks>
public abstract class ClusteredFailedFirstStartTestBase : ClusteredJobStoreTestBase
{
    private const string FailingNode = "node-a";
    private const string Peer = "node-b";

    protected ClusteredFailedFirstStartTestBase(string provider) : base(provider)
    {
    }

    protected override string SchedulerName => "FailedFirstStartTest";

    /// <summary>Points the failing node's store at this fixture's database.</summary>
    protected abstract void UseDatabase(IPersistentStoreBuilder store);

    [Test]
    public async Task ANodeWhoseStartFailedLeavesTheClusterAndItsNextStartJoinsIt()
    {
        IScheduler peer = await CreateScheduler(Peer);
        FaultyStartStore store = null!;
        IScheduler node = await QuartzSchedulerBuilder.Create(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = SchedulerName;
                options.InstanceId = FailingNode;
            });

            // First wins: the persistent store below is configured, and this is the store built.
            q.UseJobStore(provider => store = ActivatorUtilities.CreateInstance<FaultyStartStore>(provider));
            q.UsePersistentStore(persistent =>
            {
                UseDatabase(persistent);
                persistent.UseClustering(cluster =>
                {
                    cluster.CheckinInterval = TimeSpan.FromSeconds(1);
                    cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(2);
                });
            });
        }).BuildScheduler();

        try
        {
            await peer.Start();
            store.FailOnceAfterTheMisfireHandler();

            Func<Task> failed = () => node.Start().AsTask();
            await failed.Should().ThrowAsync<InvalidOperationException>();

            node.Status.Should().Be(SchedulerStatus.Created);
            store.RunningMisfireHandler.Should().BeNull("the store stopped the misfire handler its failed start had started");
            store.RunningClusterManager.Should().BeNull("and its check-in loop");
            await WaitForCondition(
                () => Task.FromResult(store.MisfireHandlers.TrueForAll(x => x.ScansEnded) && store.ClusterManagers.TrueForAll(x => x.CheckInsEnded)),
                timeoutMs: 15_000,
                "a loop of the failed start is still running");
            (await CheckInRows()).Should().Be(0, "a node whose start failed is not running, and left the cluster");
            (await peer.QueryClusterNodes()).Select(x => x.InstanceId).Should().Equal([Peer], "the peer sees no node that is not running");

            await node.Start();

            node.Status.Should().Be(SchedulerStatus.Running);
            store.ClusterManagers.Should().HaveCount(2).And.ContainSingle(x => !x.CheckInsEnded, "one check-in loop runs, the next start's");
            store.MisfireHandlers.Should().HaveCount(2).And.ContainSingle(x => !x.ScansEnded, "one misfire handler runs, the next start's");
            await WaitForCondition(
                async () => (await peer.QueryClusterNodes()).Exists(x => x.InstanceId == FailingNode && x.State == ClusterNodeState.Alive),
                timeoutMs: 15_000,
                DumpDatabaseState);

            long checkedIn = await LastCheckIn();
            await WaitForCondition(
                async () => await LastCheckIn() > checkedIn,
                timeoutMs: 15_000,
                "the node's check-in row did not advance");
        }
        finally
        {
            await node.Shutdown();
            await peer.Shutdown();
        }
    }

    private Task<int> CheckInRows()
    {
        return CountRows(
            "SELECT COUNT(*) FROM QRTZ_SCHEDULER_STATE WHERE SCHED_NAME = @schedulerName AND INSTANCE_NAME = @instanceName",
            ("schedulerName", SchedulerName),
            ("instanceName", FailingNode));
    }

    private async Task<long> LastCheckIn()
    {
        object value = await ExecuteScalar(
            "SELECT LAST_CHECKIN_TIME FROM QRTZ_SCHEDULER_STATE WHERE SCHED_NAME = @schedulerName AND INSTANCE_NAME = @instanceName",
            ("schedulerName", SchedulerName),
            ("instanceName", FailingNode));
        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The shipped store, keeping every check-in loop and misfire handler a start made, and failing a start once
    /// its misfire handler has started when told to.
    /// </summary>
    private sealed class FaultyStartStore(AdoJobStoreDependencies dependencies) : LocalTransactionJobStore(dependencies)
    {
        private int failAfterTheMisfireHandler;

        public List<ClusterManager> ClusterManagers { get; } = [];

        public List<MisfireHandler> MisfireHandlers { get; } = [];

        public void FailOnceAfterTheMisfireHandler() => Volatile.Write(ref failAfterTheMisfireHandler, 1);

        internal override async ValueTask StartClusterManager(CancellationToken cancellationToken)
        {
            await base.StartClusterManager(cancellationToken);
            ClusterManagers.Add(RunningClusterManager!);
        }

        internal override void StartMisfireHandler()
        {
            base.StartMisfireHandler();
            MisfireHandlers.Add(RunningMisfireHandler!);
            if (Interlocked.Exchange(ref failAfterTheMisfireHandler, 0) == 1)
            {
                throw new InvalidOperationException("The start failed once its misfire handler had started: a thread could not be created.");
            }
        }
    }
}
