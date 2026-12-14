---

title: 'Running under an External Leader Election'
---

# Running under an External Leader Election

When an application already elects a leader (a Kubernetes `Lease`, Wolverine's leader-pinned agents, a
Consul or etcd session, a database advisory lock, a single bus consumer), run **a persistent job store with
clustering off, one process scheduling at a time, started and stopped by that election**, instead of a
second election inside Quartz.

::: warning This is not the default answer
Use [clustering](../tutorial/advanced-enterprise-features.md) unless you have a reason not to: it recovers
a dead node's firings, which nothing here does, and lets every node work. Choose an external election when
it already exists and must gate several components, or when it is all your platform offers.
:::

## Not clustering, and staying that way

Leave clustering off by not calling `UseClustering()`, not by calling it and disabling it:

```csharp
// Refused at startup
q.UsePersistentStore(store => store.UseClustering(c => c.Enabled = false));
```

`UseClustering` sets `ClusteringOptions.Enabled` and also `AdoJobStoreOptions.UseDbLocks`. Turning `Enabled`
off again (in the callback or a later `Configure<ClusteringOptions>`) would leave database locking with no
cluster manager or check-in row, so `ClusteringStaysEnabledValidator` refuses it when the host starts
(`ValidateOnStart`). The check is per scheduler, so a sibling scheduler can run un-clustered.

A non-clustered persistent store:

* writes no `QRTZ_SCHEDULER_STATE` row and runs no check-in, so `QueryClusterNodes()` lists the asking
  process alone;
* never runs the failover sweep, so no peer takes over a dead node's firings;
* takes its `TRIGGER_ACCESS` lock **in process** (`InProcessLockHandler`), excluding only one scheduler's
  threads;
* refuses `Start()` while a clustered node checks in under its scheduler name, and logs an error if one starts
  beside it (4.11). See [Every process over one store](../operations.md#every-process-over-one-store).

So the election is required for correctness; see [Two leaders at once](#two-leaders-at-once).

## Building it

<!-- snippet: sample_external_leader_registration -->
```csharp
builder.Services.AddQuartz(q =>
{
    q.UsePersistentStore(store => store.UseSqlServer(connectionString));

    // No UseClustering(). Exactly one process is meant to be scheduling, and the election
    // outside Quartz is what says which one.
});

builder.Services.AddQuartzHostedService(options =>
{
    // Built, initialized and bound with the host - and then left alone. The leader starts it.
    options.AutoStart = false;

    // A leader that is stepping down because the host is stopping should finish what it began.
    options.WaitForJobsToComplete = true;
});

builder.Services.AddHealthChecks().AddQuartz();
```
<!-- endSnippet -->

`AutoStart = false` builds, initializes and binds the scheduler with the host and leaves it in `Created`.
Shutdown still runs, whether or not it was started. See the
[hosted service page](../packages/hosted-services-integration.md#a-scheduler-the-application-starts-itself).

## Starting and standing down

<!-- snippet: sample_external_leader_callbacks -->
```csharp
/// <summary>
/// The two callbacks every leader election has, whatever it calls them.
/// </summary>
public sealed class SchedulerLeadership(IScheduler scheduler)
{
    public ValueTask OnStartedLeading(CancellationToken cancellationToken)
    {
        // The first acquisition starts the scheduler and every later one resumes it from standby.
        // Start does both, and does nothing when the scheduler is already running.
        return scheduler.Start(cancellationToken);
    }

    public ValueTask OnStoppedLeading(CancellationToken cancellationToken)
    {
        // Standby, not Shutdown: a shut-down scheduler cannot be started again, and this process
        // may well be elected once more in a minute. Losing the lease while the host is already
        // stopping is ordinary, and Standby throws once the scheduler has shut down.
        return scheduler.Status == SchedulerStatus.Running
            ? scheduler.Standby(cancellationToken)
            : default;
    }
}
```
<!-- endSnippet -->

Wire these to your election: `OnStartedLeading`/`OnStoppedLeading` on the Kubernetes C# client's
[`LeaderElector`](https://github.com/kubernetes-client/csharp), a Wolverine agent's start and stop,
`PostCreate`/`PreStop` on a MassTransit bus observer, or a distributed lock's acquire and release.

* **`Start` is idempotent and resumes from standby.** Only the first call runs start-up recovery and starts
  plugins, so re-election is cheap.
* **Use `Standby`, not `Shutdown`.** After shutdown, `Start` throws
  *"The Scheduler cannot be restarted after Shutdown() has been called."*;
  [`ISchedulerRuntime.Restart`](../multi-tenancy.md#restarting-a-scheduler) would build a whole new
  scheduler.
* **`Standby` after shutdown throws** `SchedulerException("The Scheduler has been Shutdown.")`. Losing the
  lease while the host stops is normal, so check `Status` first.

`SchedulerStatus` (`Created`, `Running`, `Standby`, `ShuttingDown`, `Shutdown`) replaces 3.x's
`IsStarted` / `InStandbyMode` / `IsShutdown`. A never-started scheduler stands down to `Created`.

### What standby does, and what it does not

Standby pauses the scheduling loop and tells the store. It does **not**:

* **stop running jobs.** A job that must stop watches `IJobExecutionContext.CancellationToken`.
* **release already acquired triggers.** A node that just stood down can still fire up to `MaxBatchSize`
  triggers, up to `IdleWaitTime` later. Only shutdown releases an acquired batch.
* **stop the misfire handler.** It starts on the first start, stops only on shutdown, and keeps scanning
  every `MisfireHandlerFrequency` (default `MisfireThreshold`, one minute for the ADO store), writing
  trigger state.

**Standby means "not acquiring", not "not touching the database".** A never-elected process is inert (no
misfire handler until the first `Start()`); one that led and stood down is not.

The health check reports *degraded*, not *unhealthy*, in `Created` with `AutoStart = false` and in
`Standby`, so a non-leader replica stays in rotation. See
[Health checks](../packages/hosted-services-integration.md#health-checks).

A process that never stands for election, such as an admin API, is no replica; see
[A process that only writes the schedule](#a-process-that-only-writes-the-schedule).

## A process that only writes the schedule

A process that is never elected (an admin API, a migration tool) shares the nodes' store and scheduler name,
runs nothing, and is a cluster observer:

<!-- snippet: sample_external_leader_admin_process -->
```csharp
builder.Services.AddQuartz(q =>
{
    // The nodes' scheduler name, so this process reads and edits their schedule.
    q.ConfigureScheduler(options => options.InstanceName = "orders");

    // No threads: nothing runs here.
    q.UseThreadPool<ZeroSizeThreadPool>();

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);

        // Start() is refused before the store's start-up touches the nodes' rows, and
        // QueryClusterNodes() lists the nodes that check in, never this process.
        store.UseClusterObserver();
    });
});

// No AddQuartzHostedService(), or one with AutoStart = false: a start is refused.
```
<!-- endSnippet -->

| Call | What it does |
|---|---|
| `UseThreadPool<ZeroSizeThreadPool>()` | Creates no threads. The pool type is public for this |
| `UseClusterObserver()` | Refuses `Start()`, keeps this process out of `QueryClusterNodes()`, and locks with the database. Added in 4.9.2 |

* **`ZeroSizeThreadPool` alone does not stop a start.** `Start()` runs the store's start-up before it asks
  the pool for anything. A store that is not clustered, as under an external election, puts the nodes'
  `ACQUIRED` and `BLOCKED` triggers back to `WAITING` and deletes the scheduler name's fired-trigger rows,
  so a firing in progress can run twice. A clustered store checks in as a node instead, and recovers at its
  first check-in. Only then does the scheduling loop fail, at its first call to the pool.
* **`UseClusterObserver()` refuses `Start()`** with a `SchedulerException` before any of that, and the
  scheduler stays `Created`, whoever calls it: the application, the HTTP API's start route, a hosted
  service. So register no hosted service, or one with `AutoStart = false`.
* **`QueryClusterNodes()` lists the nodes that check in, never this process**, and none as
  `IsCurrentNode`. Without the switch, the asking process is listed first, checked in or not. A node that is
  not clustered writes no check-in, so under an external election the list is empty.
* **`Interrupt(…)` and `InterruptFireInstance(…)` record a request** on a running firing, for its node to
  act on at its next check-in, when that node's check-in is live and stamped 4.6 or later. Under an external
  election the leader writes no check-in, so they throw a `SchedulerException` naming the node, where without
  the switch they answer `false`. Interrupt through the leader itself: its HTTP API or its agent.
* **It reads and writes by stored type name**: edits, pauses, reschedules, triggers and deletes. It need not
  reference your job assemblies.
* **It locks with the database**, clustered or not (4.11). Beside clustered nodes its writes are serialized
  with theirs; beside a leader that is not clustered, which locks in process, nothing serializes them. Over
  SQL Server's memory-optimized tables, register the nodes' handler,
  `UseLockHandler<SqlServerMemoryOptimizedUpdateRowLockHandler>()`: the one the store builds fails its first
  lock there.
* **With `UseExecutionHistory()`, it shows the history the nodes keep.** It never writes or sweeps the history, so
  it applies only the retention it states, from 4.11; its unstated 24 hours hides nothing. Its history store
  refuses `AddExecution` and `AddMisfire` with `NotSupportedException`. See
  [A process that only reads](../tutorial/job-stores.md#a-process-that-only-reads).
* **It stores job data as the nodes do.** Set `StoreJobDataAsStrings` (flat key
  `quartz.jobStore.useProperties`) alike in both. Written with it off and read with it on, a number or a
  boolean reaches the job as a string, with event [`3065`](../log-events.md) once, and an object, or an array
  that holds one or another array, stores the trigger `ERROR`. Written with it on and read with it off, the job gets strings where it expects
  numbers. See [Storing job data as strings](../tutorial/job-stores.md#storing-job-data-as-strings).
* **A scheduler name with nothing under it is logged.** When the database holds no check-in row, trigger or
  job under the observer's name, and holds other names, event `3531` names them as the scheduler is built.
* The flat key is `quartz.jobStore.clusterObserver`; in `appsettings.json`, `Quartz:JobStore:ClusterObserver`.

To read what the nodes ran, add `store.UseExecutionHistory()` and ask the scheduler for its history (4.11). A process
built with `QuartzSchedulerBuilder` has no container to resolve it from:

<!-- snippet: sample_external_leader_admin_history -->
```csharp
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder.Create(q =>
{
    q.ConfigureScheduler(options => options.InstanceName = "orders");
    q.UseThreadPool<ZeroSizeThreadPool>();

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.UseClusterObserver();

        // The history the nodes write, in the database they share.
        store.UseExecutionHistory();
    });
}).Build();

IScheduler admin = await factory.GetScheduler(cancellationToken);
IExecutionHistoryStore history = (await admin.GetExecutionHistoryStore(cancellationToken))!;

PagedResult<JobRunStatus> failing = await history.QueryJobRunStatuses(
    new JobRunStatusQuery { SchedulerName = admin.SchedulerName, Failing = true },
    cancellationToken);
```
<!-- endSnippet -->

As a cluster observer it only reads that history, as the list above says: it shows the rows the nodes keep, and its
store refuses writes, so this process never sweeps them. See
[A process that only reads](../tutorial/job-stores.md#a-process-that-only-reads), and for what the store answers,
[Reach the history](job-outcomes.md#reach-the-history).

The dashboard's [`AttachStore`](../packages/dashboard.md#store-attached-targets) builds one of these per
scheduler it discovers in a database.

## What the loop costs while it waits

| Setting | Default | What it decides |
|---|---|---|
| `QuartzSchedulerOptions.IdleWaitTime` | 30 seconds | how long the loop waits before asking the store again when it found nothing; at least one second |
| `QuartzSchedulerOptions.MaxBatchSize` | `0`: the pool, on this store | the most triggers acquired per round; must not exceed `ThreadPoolOptions.MaxConcurrency` |
| `QuartzSchedulerOptions.BatchTriggerAcquisitionFireAheadTimeWindow` | `TimeSpan.Zero` | how early a trigger may fire to join a batch already forming |

* **`IdleWaitTime` is not latency for work scheduled in this process**: every scheduling call signals the
  loop. It bounds pickup of triggers written by **another process** (an API node, a migration, a
  hand-written row); nothing signals the loop from outside.
* The wait is randomized within `[0.8 × IdleWaitTime, IdleWaitTime)`, so nodes do not poll in step.
* A round acquires triggers due within the next `IdleWaitTime`, so a trigger due during the sleep is late,
  not lost.
* A batch takes every trigger already due, up to `MaxBatchSize`. The fire-ahead window adds triggers due
  within it of the first, and fires them early by up to that much.

<!-- snippet: sample_external_leader_tuning -->
```csharp
builder.Services.AddQuartz(q =>
{
    q.ConfigureScheduler(options =>
    {
        // How long a trigger written by another process may sit before this one looks again.
        options.IdleWaitTime = TimeSpan.FromSeconds(5);

        // A store that is not clustered already batches every trigger already due, up to the
        // pool; this caps it lower. The window adds triggers due up to two seconds after the
        // first, and fires them up to two seconds early.
        options.MaxBatchSize = 5;
        options.BatchTriggerAcquisitionFireAheadTimeWindow = TimeSpan.FromSeconds(2);
    });

    // MaxBatchSize may not exceed this: triggers acquired beyond the number of threads there
    // are to run them on are held by this node, unfireable by any other, until the pool drains.
    q.UseDefaultThreadPool(maxConcurrency: 10);
});
```
<!-- endSnippet -->

Costs: a round takes the `TRIGGER_ACCESS` lock only when something in it needs it — a serial job, a
`Skip`, `BufferOne` or `CancelPrevious` trigger — and on this store that lock is in process. A wide window
fires triggers early and holds an acquired batch longer, and here nothing recovers a batch held by a dead
process until that scheduler starts again.

## When the leader moves

A new leader on a non-clustered ADO.NET store runs this recovery pass under the trigger-access lock:

1. **`ACQUIRED` and `BLOCKED` triggers of this scheduler go back to `WAITING`**, and `PAUSED_BLOCKED` to
   `PAUSED`. Scoped by scheduler name, so it frees what the previous leader left.
2. **Every misfire is resolved, with no batch limit.** `MaxMisfiresToHandleAtATime` (20 by default) bounds
   only the background handler.
3. **Jobs marked for recovery are re-scheduled** from fired-trigger rows with `REQUESTS_RECOVERY`: each
   becomes a `recover_<instanceId>_<n>` trigger in `SchedulerConstants.DefaultRecoveryGroup`, starting at
   the firing's scheduled time with `IgnoreMisfires`, carrying the original job data plus the four
   `QRTZ_FAILED_JOB_ORIG_*` entries. The job sees `IJobExecutionContext.Recovering`.
4. **Lingering `COMPLETE` triggers are deleted, then every fired-trigger row of this scheduler**, with no
   instance filter.

### The instance id decides whether recovery survives a leader move

Step 3 selects rows whose `INSTANCE_NAME` is *this store's* instance id; step 4 deletes all rows. A new
leader with a **different** id recovers nothing and deletes the rows: `RequestsRecovery` jobs are silently
not re-run (scheduling still resumes).

| Instance id setting | Non-clustered store uses | Recovery across a leader move |
|---|---|---|
| default | `"NON_CLUSTERED"`, the same in every process | works |
| generated: `GenerateInstanceId`, flat `quartz.scheduler.instanceId = AUTO`, or any `UseInstanceIdGenerator(...)` | ignored; still `"NON_CLUSTERED"` | works |
| a literal `InstanceId` per process (pod name, host name) | honoured | **lost** — do not do this here |

Clusters need a distinct id per node ([Naming a node in a container](../operations.md#naming-a-node-in-a-container));
here the id names *the leader*, of which there is one.

Jobs must ask for recovery:

<!-- snippet: sample_external_leader_request_recovery -->
```csharp
builder.Services.AddQuartz(q =>
{
    q.AddJob<ReportingJob>(j => j
        .WithIdentity("nightly-close", "reporting")
        .RequestRecovery()
        .StoreDurably());
});
```
<!-- endSnippet -->

::: tip Recovery is a re-run, not a resume
A recovered firing starts the job from the beginning, so it must be safe to re-run.
:::

## Two leaders at once

Every election has windows without mutual exclusion: a lease expiring while its holder is paused by
garbage collection or a frozen container, clock drift, a healed partition. Election libraries document
this (Kubernetes'
[`client-go/tools/leaderelection`](https://pkg.go.dev/k8s.io/client-go/tools/leaderelection), Apache
Curator's [Tech Note 10](https://curator.apache.org/docs/tech-note-10)). A fencing token (etcd's revision,
Consul's `LockIndex`) does not help: it only fences a resource that validates it
([etcd](https://etcd.io/docs/v3.6/learning/why/)), and `QRTZ_*` has no epoch column. The in-process
`TRIGGER_ACCESS` lock does not exclude a second scheduler.

If a second process starts while the first still leads:

* its recovery resets the incumbent's `ACQUIRED` triggers to `WAITING`, so both can fire them;
* sharing `"NON_CLUSTERED"`, its step 3 schedules recovery for the incumbent's *in-flight* jobs;
* its step 4 deletes the incumbent's fired-trigger rows, hiding them from `QueryFireInstances`;
* `[DisallowConcurrentExecution]` holds within a scheduler, not between two.

Definitions are not corrupted, but jobs double-fire and state is mis-reported. So:

* **Write jobs to tolerate running twice.** This topology requires it.
* **Let the departing leader finish.** Standby keeps jobs running and the acquired batch, so set
  `WaitForJobsToComplete`, `HostOptions.ShutdownTimeout`, and a `terminationGracePeriodSeconds` longer than
  the longest job; see [Shutdown has a budget](../packages/hosted-services-integration.md#shutdown-has-a-budget).
  Consul's [`LockDelay`](https://developer.hashicorp.com/consul/docs/automate/session) (fifteen seconds by
  default) delays re-acquisition for the same reason, without guaranteeing it.
* **Prefer an election in the same database.** A `pg_advisory_lock` or `sp_getapplock` on the connection
  that writes `QRTZ_*` fails with the tables. But PostgreSQL grants advisory locks per server, including on
  a hot standby, so after a failover old and new primaries can both hold one
  ([Hot Standby](https://www.postgresql.org/docs/current/hot-standby.html)).
* **Adding safeguards means rebuilding clustering.** `UseDbLocks` without a cluster manager serializes store
  operations but both processes still fire. `UseClustering()` is the smaller, supported change.

## See also

* [Advanced Enterprise Features](../tutorial/advanced-enterprise-features.md) — clustering, which this page
  is the alternative to
* [Operating a Cluster](../operations.md) — check-in, failover and what the tables are telling you, for
  when you change your mind
* [Hosted Services Integration](../packages/hosted-services-integration.md) — `AutoStart`, the health
  check and the shutdown budget
* [Embedding Quartz in a Library](embedding-quartz-in-a-library.md) — the other half of this, for a package
  that must fit into an application it does not own
* [Dashboard — Store-attached targets](../packages/dashboard.md#store-attached-targets) — the never-started
  scheduler over a shared store, with discovery and a UI over it
* [Quartz.NET with Wolverine](wolverine.md#letting-wolverine-start-the-scheduler) — one concrete election: a bus's
  leader-pinned agent pressing start on the scheduler
* [Configuration Reference](../configuration/reference.md#persistent-job-store) — every setting named here,
  with its default
* [DistributedLock — Other topics](https://github.com/madelson/DistributedLock/blob/master/docs/Other%20topics.md)
  — the renewal-timeout risk, and why a lock on the protected database's connection holds
