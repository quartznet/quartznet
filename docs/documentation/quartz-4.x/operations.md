---
title: 'Operating a Cluster'
---

# Operating a Cluster

For a 4.x scheduler with a clustered ADO.NET store. To configure a cluster, see
[Clustering](tutorial/advanced-enterprise-features.md); for the decisions that shape a schedule, see
[Best Practices](../best-practices.md).

## Rolling a new version through a cluster

### Schema first, then nodes

Quartz.NET never *migrates* its schema. `ProvisionSchema()`
([`JobStore:SchemaProvisioning = CreateIfMissing`](tutorial/job-stores.md#creating-the-schema)) runs the
fresh-install DDL for a database with no Quartz tables, does nothing to one that has them, and never
alters a table. Deploy in this order:

1. **Apply the migrations** from
   [`database/migrations/`](https://github.com/quartznet/quartznet/tree/main/database/migrations): every
   folder between the database's version and the target, in ascending order.
2. **Replace the nodes**, one at a time.

An old node tolerates a new schema; a new node does not tolerate an old one. The migrations are written
for this:

- Every statement checks before it acts, so a script is a no-op the second time and a partly applied one
  can be re-run. The exception is SQLite's `ADD COLUMN`, which has no conditional DDL.
- They are additive: columns and tables are added, never dropped or narrowed. Indexes are the one thing a
  migration removes; see [A mixed 3.x and 4.0 window](#a-mixed-3-x-and-4-0-window).

**A node refuses to start against a schema it cannot use.** The store runs `SELECT 1 … WHERE 1 = 0` against
every table it needs, and `SELECT <column> … WHERE 1 = 0` for each column 4.x added to a table 3.x already
had. Each asks whether the name resolves and reads no row, so a row another node holds locked cannot block
it. A missing one fails with `SchedulerException: Database schema validation failed`, naming it and the
migration script to run.

- If validation times out or the database connection is lost, startup fails with a message
  saying that schema validation did not complete. Quartz cannot determine whether anything
  is missing, so it does not recommend a migration.
- It checks that a column resolves, not its type or width: a wrongly declared hand-built column still
  fails on the first statement that binds it.
- `JobStore:SchemaProvisioning = None` turns the check off. There is no good reason to.
- `CreateIfMissing` does not fill gaps. A database whose Quartz tables 4.x did not create — a needed table
  present but missing a needed column, such as a 3.x schema — is refused, not half-completed. Creating
  only the missing *tables* would give a scheduler that starts, logs itself validated and fires nothing.

::: warning
The fresh-install scripts in [`database/tables/`](https://github.com/quartznet/quartznet/tree/main/database/tables)
are not migrations. **Each drops the existing Quartz schema before recreating it.** The drop switch —
`@DropDb` on SQL Server and MySQL, `DropDb` elsewhere, declared at the top of the file — defaults to
**1**, meaning drop. Set it to `0` for creation only. SQLite has no variables: delete the block between
the `BEGIN DROP TABLES` and `END DROP TABLES` markers.
:::

### Replacing the nodes

Once the schema is ahead of every node, replace them one at a time. As each goes down and comes back:

- **A clean shutdown gives its reservations back.** The scheduling loop is stopped and awaited first.
  Triggers it acquired but had not fired are released to `WAITING` for another node's next pass, and a
  firing it had already committed is dispatched, not dropped. A killed process does neither; what it
  leaves waits for check-in recovery.
- **A shutdown that does not wait still finishes what it can.** Since 4.1 it gives executions in flight a
  couple of seconds to report completion before the job store closes, because a later completion is
  refused and leaves the firing `EXECUTING` with its trigger `BLOCKED`. A job still running when the window
  closes is abandoned, for a peer to recover.
- **A job the shutdown stops can be handed back** (4.4, off by default). With `ShutdownJobInterruption` and
  the store's `RecoverFiringsCancelledByShutdown`, a `RequestRecovery()` job that stops on its token is
  stored as a recovery trigger, and a peer runs it on its next acquisition rather than a check-in timeout
  later. See [A job a shutdown stops](how-tos/retrying-failed-jobs.md#a-job-a-shutdown-stops).
- **A clean shutdown deletes the node's check-in row** (4.8). A node that leaves no fired-trigger row
  deletes its `QRTZ_SCHEDULER_STATE` row and releases its automatic pins, so its peers recover nothing and
  log no event `3503`. A node that leaves a firing keeps its row: it is declared *failed* about fifteen
  seconds later on the default settings, exactly like a crash, and its jobs that request recovery run again
  on another node. Before 4.8 every node kept its row, so each one a deployment stopped logged `3503` on
  its peers. Use [`WaitForJobsToComplete`](../best-practices.md#shutdown-has-a-deadline) so a node has
  nothing left to recover when it exits.
- **A node that generates its instance id comes back as a different node.** Since 4.6 that is every
  clustered node with no `InstanceId` set. `GenerateInstanceId` uses the host name and a timestamp, so each
  restart gets a new id. A previous run that crashed or left a firing kept its row under the old id, and
  cluster recovery treats it as a failed node's: whichever node notices it recovers its firings and
  deletes its rows. The node's identity in the dashboard, in `INSTANCE_NAME` on fired-trigger rows and in
  a `PREFERRED_NODE` pin does not survive the deployment — see
  [Naming a node in a container](#naming-a-node-in-a-container).
- **A changed schedule wins on every node** (4.8). A new node replaces a trigger the old nodes may hold
  acquired for their next fire time. The replace cancels those acquisitions: an old node does not fire its
  copy of the old trigger or write it back, and lets go of nothing it no longer holds. The replacement
  fires on the next acquisition, so a held fire time can run up to an idle wait late.
- **Re-applying an unchanged declaration disturbs nothing** (4.8). With
  [relative scheduling](how-tos/rescheduling-jobs.md#what-a-start-keeps) on, a start leaves the stored
  trigger as it is, another node's acquisition included. A start never puts back a fire time another node
  fired while it re-applied the trigger.
- **Pruning belongs to a deploy that runs one version** (4.9). With
  [`PruneUndeclaredInGroups`](how-tos/rescheduling-jobs.md#removing-what-the-code-no-longer-declares), a
  node's first start deletes what its declarations no longer name in the owned groups. While old and new
  nodes overlap, an old node's start stores again what the new code removed, and the next new node's start
  removes it, each removal logged as `4034` or `4035`. Nodes of different roles must own different groups.

### Rolling 4.3 to 4.4

Only a store with [`UseExecutionHistory()`](tutorial/job-stores.md#execution-history-in-the-database) has
anything to do. Run [`4.4/add_execution_outcome_<db>.sql`](../database/schema-changes.md#version-4-4) first;
4.3 nodes ignore its columns and table.

| During the roll | What happens | Do |
|---|---|---|
| 4.3 nodes sweep | Every 4.3 node deletes rows older than its single `Retention`, whatever their result | Before rolling, raise `Retention` on the 4.3 nodes to the longest age the 4.4 nodes keep |
| A 4.3 node is elected | Its check-in row counts. While it has the lowest live id, 4.4 nodes skip their passes: no shorter ages, no `MaxEntriesPerJob` | Nothing; the 4.4 sweep resumes when that node is replaced |
| The status per job | Counts only runs 4.4 nodes recorded. A 4.3 node writes no status row | Read `RunCount` and `FailureCount` as starting at the roll |
| 4.3 rows | No `RESULT`: they read, filter and age as their `SUCCEEDED` flag says | Nothing |

### Rolling 4.5 to 4.6

No schema change. Only a cluster that
[routes execution groups](tutorial/execution-groups.md#routing-which-node-serves-a-group) has anything to
watch:

| During the roll | What happens | Do |
|---|---|---|
| A 4.5 node is up | It serves every group: a group the 4.6 nodes refuse still runs on it | Roll the 4.5 nodes out before relying on a refusal |
| A 4.5 node sweeps misfires | It re-arms every misfired trigger, served or not, so the 4.6 nodes' health check sees no unserved group while it is up | Nothing; the reading becomes reliable once the last 4.5 node is gone |
| A 4.6 node [writes its history behind](tutorial/job-stores.md#write-behind) | Its rows and status updates are the ones a 4.5 node writes; a flush that finds a status a 4.5 node changed folds again | Nothing |

### A mixed 3.x and 4.0 window

Upgrading from 3.x means the [mandatory 4.0 migration](../database/schema-changes.md#version-4-0), then
replacing nodes, so 3.x and 4.0 nodes share one set of tables during the rollout. Scheduling itself holds:
neither version fires a trigger the other took, loses one, or refuses to start because of the other.

| Area | Rule during the window |
|---|---|
| Calendars | write them from 3.x nodes only |
| Serializer | JSON on both, and the same serializer |
| `Dictionary<string, string>` job data on Newtonsoft | write it from 3.x nodes only, or store it as a string |
| `schema_30_to_40_indexes_<db>.sql` | run it after the last 3.x node is gone |
| Triggers with a retry policy | do not reschedule them from a 3.x node |
| Cluster-scoped execution limits, job-type exclusions | treat them as unavailable |
| Paused job groups | pause, resume and schedule into them from one version |

**Why the core holds:**

- **A 3.x node works against the migrated schema.** The migration adds columns and one table and removes
  only optional indexes. 3.x's `INSERT` statements name their columns, so the new
  `PREFERRED_NODE_AUTO NOT NULL DEFAULT 0` takes its default. 3.x probes for `MISFIRE_ORIG_FIRE_TIME`,
  `EXECUTION_GROUP`, `PREFERRED_NODE` and `PREFERRED_NODE_AUTO` at startup and turns those features on.
- **Both use the same stored vocabulary**: trigger states (`WAITING`, `ACQUIRED`, `EXECUTING`, `COMPLETE`,
  `BLOCKED`, `PAUSED`, `PAUSED_BLOCKED`, `ERROR`, `DELETED`), the pause-all marker, trigger-type
  discriminators (`SIMPLE`, `CRON`, `CAL_INT`, `DAILY_I`, `RECUR`, `BLOB`; `RECUR` since 3.18), lock
  names and check-in columns. Job data is the same JSON except one value shape, below.
- **Both use the same coordination code**: the failure predicate (so each judges and recovers the other),
  the acquisition compare-and-swap, the stale-acquired sweep scoped to the sweeping node's own rows, and
  node-affinity pin storage.

**Calendars.** This break costs firings. 4.0 writes `WeeklyCalendar` and `MonthlyCalendar` as day names
and numbers (3.x: a positional boolean array) and `DailyCalendar` with `RangeStart`/`RangeEnd` (3.x:
`RangeStartingTime`/`RangeEndingTime`). 4.0 reads both shapes; 3.x only its own. A clustered store skips
its calendar cache, so a 3.x node fails on every *acquisition pass*.

- Measured on a two-node 3.20 cluster: one `AddCalendar` from a 4.0 node put both 3.x nodes into
  `Couldn't retrieve calendar: Could not deserialize JSON` at about **sixty error lines a second each** —
  roughly 1,630 lines in under a minute — before a backoff cut it to one every twenty seconds. The trigger
  using that calendar fired 18 seconds late. Expect an incident.
- Existing rows are safe; only `AddCalendar` from a 4.0 node does damage.
- Repair: rewrite the calendar from a 3.x process. The errors stop at the write, and misfire handling
  catches up the displaced firings.

**Serializer.** 4.0 refuses `quartz.serializer.type = binary` at startup, so a cluster whose 3.x nodes
wrote binary job data must move to JSON before the rollout.

**String dictionaries on Newtonsoft.** 4.0 writes a `Dictionary<string, string>` value as a plain object,
as System.Text.Json always has; 3.x wrote the Json.NET type name beside it — see
[A string dictionary is written the same way by both serializers](migration-guide.md#a-string-dictionary-is-written-the-same-way-by-both-serializers).
3.x's Newtonsoft reader cannot read 4.0's form and returns a Json.NET `JObject`. Nothing else in job data
differs, and a System.Text.Json cluster is unaffected.

**Indexes.** Run `schema_30_to_40_upgrade_<db>.sql` now: it is additive and safe during the window. Run
`schema_30_to_40_indexes_<db>.sql`, which realigns indexes, once the last 3.x node is gone. It drops:

| Database | What the index file drops that 3.x had |
|---|---|
| SQL Server | Eight: `IDX_QRTZ_T_G_J`, `IDX_QRTZ_T_N_STATE`, `IDX_QRTZ_T_N_G_STATE`, `IDX_QRTZ_T_NEXT_FIRE_TIME`, `IDX_QRTZ_T_NFT_ST_MISFIRE`, `IDX_QRTZ_T_NFT_ST_MISFIRE_GRP`, `IDX_QRTZ_FT_G_J`, `IDX_QRTZ_FT_G_T` |
| MySQL, Oracle, Firebird | Those two misfire indexes and eight more, including `IDX_QRTZ_J_GRP`, `IDX_QRTZ_J_REQ_RECOVERY`, `IDX_QRTZ_T_JG`, `IDX_QRTZ_FT_JG` and `IDX_QRTZ_FT_TG` |
| PostgreSQL, SQLite | Two: `IDX_QRTZ_J_REQ_RECOVERY` and `IDX_QRTZ_T_NEXT_FIRE_TIME`. Neither ever created a misfire index |

- The replacements lead with the columns 4.x's queries use. Where they exist, two dropped indexes are read
  only by 3.x: `IDX_QRTZ_T_NFT_ST_MISFIRE_GRP` serves a 3.x statement with no 4.x counterpart, and 3.x runs
  its misfire sweep from `IDX_QRTZ_T_NFT_ST_MISFIRE`, which 4.0 no longer creates
  ([#3656](https://github.com/quartznet/quartznet/issues/3656)).
- **PostgreSQL and SQLite**: the file drops and recreates `IDX_QRTZ_T_NFT_ST`, which *both* versions
  acquire on; a 3.x node acquiring between the two statements scans the whole trigger table.
- **Firebird** keeps the 3.x acquisition index, so it waits only for the misfire index.
- Running it early breaks nothing: 3.x scans where it used to seek, which on a large schedule can make its
  misfire sweep time out. Both files are guarded and re-runnable.

**Retry policies.** `RETRY_POLICY` and `RETRY_ATTEMPT` are 4.x columns, so a job failing on a 3.x node is
not retried and its attempt count does not advance. 3.x implements `IScheduler.RescheduleJob` as a delete
and an insert that names neither column, so a reschedule from 3.x silently removes the policy. 3.x's
trigger `UPDATE` leaves both columns alone, so pausing, resuming, deleting and firing are safe.

**Execution limits.** A 4.0 node enforces `ExecutionLimitScope.Cluster` (4.x only) by counting
`QRTZ_FIRED_TRIGGERS` rows by `EXECUTION_GROUP`, a column 3.x never writes on a fired trigger. Every 3.x
firing counts as *ungrouped*: a limited group's ceiling misses it and the ungrouped bucket is charged, so a
group you did not limit can be throttled. Per-node limits are unaffected.
[Job-type exclusions](how-tos/custom-job-store.md#excluding-job-types-from-acquisition) are 4.x-only and
per node: a 3.x node runs a job type the 4.0 nodes refuse.

**Paused job groups.** `QRTZ_PAUSED_JOB_GRPS` is 4.x-only. Both versions agree on trigger state, which
decides what fires, so pausing works from either, but the record drifts:

- A group paused by a 3.x node is not recorded: `JobGroup.Paused` on a 4.0 node says `false`.
- A group paused by 4.0 and resumed or cleared by 3.x keeps its row: 4.0 reports it paused indefinitely
  while its triggers run.
- A trigger a **4.0** node stores for a job in a recorded-paused group is born `PAUSED`; one a **3.x** node
  stores is born `WAITING`.

Reconcile the table after the rollout.

#### What has not been established

These findings come from reading both branches. Nothing in this repository tests two versions against one
schema, no release is validated for it, and Java Quartz's documentation does not cover it. The window is
workable under the rules above but not a supported steady state: keep it short.

**Rolling back** works because the migration is additive: a 3.x node starts against the 4.0 schema as is.
Put back the index file's drops by re-running
[`migrations/3.20`](https://github.com/quartznet/quartznet/tree/main/database/migrations/3.20), and rewrite
from a 3.x node any calendar a 4.0 node wrote.

## Naming a node in a container

### What the default gives you, and what it does not

`InstanceId` defaults to the literal `NON_CLUSTERED`. A node recognises its own check-in row and firings by
its instance id, so two nodes sharing one act as one member, each treating the other's rows as its own.
Nothing detects this: no node can see what the others were configured with.

A clustered scheduler must derive an id. Since 4.6, `UseClustering()`, `quartz.jobStore.clustered` and
`JobStore:Clustering:Enabled` turn `GenerateInstanceId` on when you set neither it nor `InstanceId`. Set
explicitly, it reads:

```csharp
q.ConfigureScheduler(options =>
{
    options.InstanceName = "orders";
    options.GenerateInstanceId = true;
});
```

- `GenerateInstanceId` runs the registered `IInstanceIdGenerator`; the default returns the host name plus a
  high-resolution timestamp. The equivalent flat key is `quartz.scheduler.instanceId = AUTO`.
- Only a clustered store calls the generator. With clustering off, the id stays `NON_CLUSTERED` whatever
  the setting says.
- The default is **unique but not stable**: the timestamp prevents collisions even between containers
  with the same host name, but every restart is a new identity.

A stable id matters for:

- **[Node affinity](tutorial/node-affinity.md)**: a trigger pinned to an id that no longer exists is pinned
  to nobody.
- **Correlating a node across deployments**: the dashboard's Cluster page,
  `FireInstance.SchedulerInstanceId`, and the `quartz.scheduler.id` attribute on every span and log scope.
- **Reading the check-in table by hand** and expecting yesterday's rows to name the same machines.

### Taking the id from the pod

In Kubernetes, use a **StatefulSet** and the
**[Downward API](https://kubernetes.io/docs/concepts/workloads/pods/downward-api/)**. A
[StatefulSet](https://kubernetes.io/docs/concepts/workloads/controllers/statefulset/) names its pods
`$(statefulset name)-$(ordinal)`, and a pod keeps that name when rescheduled on another node. Inject the
name and use it as the instance id:

```yaml
env:
  - name: POD_NAME
    valueFrom:
      fieldRef:
        fieldPath: metadata.name
```

<!-- snippet: sample_operations_instance_id_from_pod_name -->
```csharp
// POD_NAME comes from the Downward API: fieldRef fieldPath: metadata.name. On a StatefulSet
// that is "<set>-<ordinal>", which the same replica gets back after a restart.
string? podName = Environment.GetEnvironmentVariable("POD_NAME");

services.AddQuartz(q =>
{
    q.ConfigureScheduler(options =>
    {
        options.InstanceName = "orders";

        if (podName is { Length: > 0 })
        {
            options.InstanceId = podName;
        }
        else
        {
            // Nothing injected the pod name — a developer's machine, or a manifest that has
            // not been updated. Fall back to a generated id, which is unique but not stable.
            options.GenerateInstanceId = true;
        }
    });

    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.UseSystemTextJsonSerializer();
        store.UseClustering();
    });
});
```
<!-- endSnippet -->

- The `else` branch repeats what `UseClustering()` does when no id is set, so the fallback for an outdated
  manifest, or the image run locally, is visible where the pod name is read.
- Do not use `metadata.uid`. A pod recreated under the same name gets a new UID, which is the churn the pod
  name avoids.
- `quartz.scheduler.instanceId = SYS_PROP` selects a generator that reads the environment variable
  `quartz.scheduler.instanceId`, or the one `quartz.scheduler.instanceIdGenerator.systemPropertyName`
  names. It exists for 3.x configuration files; in 4.x, read the variable in code and assign
  `InstanceId`, which also lets you write the fallback.

### When two pods report the same host name

The dangerous case is a host name that is not unique *and* an id derived from the host name alone.

- Deployment pod names, and so host names, carry a random suffix: unique per pod, new on every restart.
- Two pods report the same name under `hostNetwork: true` (every pod on a node reports the node's host
  name), or when a manifest sets `spec.hostname` to a literal instead of templating it.
- Quartz.NET's default generator survives both, because of the timestamp. The host-name-only generator,
  named through `quartz.scheduler.instanceIdGenerator.type`, returns the host name unchanged; it is meant
  for one scheduler per machine, which `hostNetwork` breaks.

With two members sharing an identity, each node treats the other's fired-trigger rows as its own. A
node's first check-in after a restart recovers firings another node is still executing, and
`[DisallowConcurrentExecution]` stops holding for the jobs that were running.

## Check-in, node states and failover

### What a check-in is

Each node writes a row to `QRTZ_SCHEDULER_STATE` and updates its timestamp every `CheckinInterval`
(7.5 seconds by default). There is no heartbeat between nodes and [no leader](#why-there-is-no-leader): one
node judges another by reading the timestamp it wrote and comparing it with its own clock.

- **The first check-in** happens during `Start()`, before firing begins. It treats the node's *own*
  previous row as a failed instance, so whatever the last run left behind is recovered then. Only a fixed
  `InstanceId` whose last run crashed or left a firing has a previous row, since a clean shutdown deletes
  it (4.8). A generated id's last run is recovered as a failed peer, once overdue.
- **A first check-in that fails** does not fail the start, but the node fires nothing until one succeeds
  (4.10.1). It logs event `3534` and raises `SchedulerError`, keeps retrying, and logs `3535` once it has
  checked in and fires. Before 4.10.1 the node fired meanwhile, and its first successful check-in recovered
  those firings as its last run's: a `[DisallowConcurrentExecution]` job could run twice at once.
- **Later check-ins** update the timestamp and look for failed peers, taking the cluster-wide locks only
  when there are any.
- **The stored check-in interval is written once.** `CHECKIN_INTERVAL` is set when the row is inserted;
  only `LAST_CHECKIN_TIME` is updated. A node with a stable instance id that changes its `CheckinInterval`
  keeps advertising the old value until its row is deleted and recreated: by a clean shutdown (4.8) or a
  recovery, not by a crash and restart. When widening the interval across a cluster, restart each node
  with a clean shutdown. A node that keeps its row advertises the old value until it has been declared
  failed once.
- **Check-in failures are logged sparsely**: the first of a run of failures, then every
  `RetryableActionErrorLogThreshold`-th, **4** by default. A database that is down produces a quarter of the
  lines you might expect.

### When a peer takes over

A node declares a peer failed when this is in the past, on the deciding node's own clock:

```text
  peer's last check-in timestamp
+ max(peer's stored check-in interval, time since this node last checked in)
+ this node's CheckinMisfireThreshold
```

- On the defaults (both intervals 7.5 seconds) that is about fifteen seconds after the peer's last
  timestamp.
- The middle term protects against false verdicts: a node that has been away from its own check-in loop
  for a minute grants every peer a minute of slack, so a database outage does not end with the first node
  back declaring all the others dead.

**The judged node retries inside the window.** A failed check-in is retried in half the remaining time
each attempt, never later than `DbRetryInterval` — on the defaults roughly 11.25, 13.1, 14.1 and 14.5
seconds after its last row. Only after the window closes does it back off `DbRetryInterval` between
attempts. A database blip shorter than the threshold costs a few error lines, not the node's row.

- Before 4.1 one failed check-in slept the full `DbRetryInterval` and wrote the next row 22.5 seconds after
  the last, 7.5 seconds after peers stopped trusting it (#3777).
- Retrying only helps when the failure *reports* inside the window. A connection attempt that hangs for a
  15-second connect timeout has spent the window by the time it fails; that is what the threshold is for.

**Set `CheckinMisfireThreshold` above your environment's worst pause, not its worst clock error.** Fifteen
seconds is shorter than a long garbage-collection pause, than the thirty seconds Azure documents for
memory-preserving maintenance, and than the clock skew of a machine without time synchronisation — see
[Clocks in a cluster](../best-practices.md#clocks-in-a-cluster).

A takeover:

1. releases the failed node's acquired triggers;
2. schedules recovery triggers for its interrupted executions whose jobs requested recovery;
3. deletes the rest of its fired-trigger rows;
4. releases node-affinity pins it claimed automatically;
5. deletes its check-in row.

A node that shuts down with no fired-trigger row left does the last two itself (4.8), so no takeover follows.
Event `3522` says it left; `3523`, `3524` and `3525` say why a shutdown kept the row.

Recovering a `[DisallowConcurrentExecution]` job is held back on first detection, because the node that
missed a check-in may still be running it. While anything is held back, the failed node's row stays with
its stale timestamp, so it keeps being reported `Failed` instead of disappearing.

### When the node that was taken over is still running

A takeover can be wrong: a stalled process, a paused container or a drifting clock can get a working node
written off. That node finds out at its next check-in, when its `QRTZ_SCHEDULER_STATE` row is gone. It:

- **writes the row back**, which re-registers it. Until then its peers do not know it, and
  `QueryClusterNodes()` on another node does not list it.
- **logs a warning**: `This scheduler instance (…) is still active but was recovered by another instance
  in the cluster` (event id `3501`), then one naming the peer (`3515`) or saying it cannot (`3516`). The
  peer can be named only when it is the only other node with a state row; the schema does not record who
  recovered whom.
- **counts the event** on `quartz.cluster.recovery.trigger` with `quartz.cluster.recovered.instance.id`
  set to its own instance id. Alert on recovered node = reporting node to catch "this node is being
  failed out". It counts 1; the peer's own measurement carries how many firings it took over.
- **does not recover its own fired triggers.** The peer already released, rescheduled and deleted them
  under the trigger-access lock; recovering again would schedule a second recovery trigger for a firing
  already being replayed.

The takeover is still harmful: the peer has started work this node may still be doing, and
`[DisallowConcurrentExecution]` is not honoured across a firing the cluster believes recovered. Fix the
cause, nearly always the clock or a pause — see
[Clock Skew Between Nodes](../troubleshooting.md#clock-skew-between-nodes).

### Reading the cluster

`IScheduler.QueryClusterNodes()` lists the nodes with a verdict on each, from the same predicate the
recovery sweep uses, so the two cannot disagree:

| State | Means |
|---|---|
| `Alive` | Checked in within its own check-in interval. |
| `Overdue` | Has missed a check-in. Normal under load; nothing is recovered from an overdue node. |
| `Failed` | Past the boundary above. The next check-in pass by any node takes its work over and deletes its row, after which it is no longer listed. |

- A healthy failover shows a node as `Failed` briefly, then gone.
- A node that stays `Failed` across several minutes of polling is not being swept: check that another
  node is running and that its cluster manager is not stuck on the database.
- The same listing is `GET {ApiPath}/schedulers/{name}/nodes` in the
  [HTTP API](packages/http-api.md#cluster-nodes), and the Cluster page of the
  [dashboard](packages/dashboard.md), which adds each node's `Acquired` and `Executing` counts.
- `GET {ApiPath}/schedulers` lists every scheduler the process knows, including registrations nothing has
  built, so a scheduler that never started can be told from one that does not exist.

### Every process over one store

Build the store the same way in every process over it, nodes and admin processes alike: one function all of
them call. What a difference does, and what Quartz says about it:

| Setting | When it differs | What Quartz says |
|---|---|---|
| Clustering, on a node | A node that is not clustered writes no check-in row and locks in process. Its start-up resets the clustered nodes' acquired triggers and deletes their in-flight firings; a clustered node's first check-in recovers its firings as orphaned | Its start refuses while a clustered node checks in under its name (event `3527`). Running, it logs `3529` once per such node (4.11) |
| Clustering, on an admin process with `UseClusterObserver()` | Nothing, since 4.11: an observer locks with the database whether or not it is clustered. Before, an observer that was not clustered locked in process, and its writes were not serialized with the nodes' | — |
| Scheduler name | Every statement is scoped to the name. A process under another name reads an empty schedule, and what it schedules runs nowhere | An observer with nothing under its name, while the database holds other names, logs `3531` naming them (4.11) |
| `StoreJobDataAsStrings` | A process with it on, reading a map written with it off, hands a number or a boolean to the job as its string, and cannot read a map holding an object, such as a `Dictionary<string, string>`: the trigger is stored `ERROR`. With it off, reading a map written with it on, the job gets strings where it expects numbers. See [Storing job data as strings](tutorial/job-stores.md#storing-job-data-as-strings) | `3065`, once per store, for the strings; `3026` or `3064`, naming the setting and the entry, for a map it cannot read |
| Serializer: System.Text.Json or Newtonsoft | Both write the same JSON for a job data map. A number Newtonsoft reads back is a `long` | — |
| Table prefix | Two prefixes are two sets of tables, and two schedulers | — |

A start that finds a recent check-in row under its name, from a node that may have stopped seconds ago, waits
until the row lapses, as the cluster would judge it: its check-in, its interval and `CheckinMisfireThreshold`,
fifteen seconds on the defaults, logged as `3526`. There is no cap: a node with a five-minute interval is
waited on for up to five minutes and the threshold, because starting earlier would recover beside a node that
is only not due yet. A row stamped ahead of this clock is waited on for one interval and the threshold. A row
that advances or appears meanwhile refuses the start, and the scheduler stays `Created`, so it can be started
again once that node has gone. Rows that lapsed before the start cost nothing. Only an advancing check-in
counts, because a recent row is also what a node that crashed, or this one's own clustered past, leaves.

While the start waits, the scheduler is still `Created`, so the health check reports *Unhealthy*: "created but
never started" (*Degraded* for a scheduler the application starts itself). With `AwaitApplicationStarted = false`
and no `StartDelay`, the hosted service awaits the start inside the host's own start, so the host's start blocks
for the whole wait, which counts against `HostOptions.StartupTimeout` when one is set. Since 4.10.1 that holds
beside a scheduler that waits for the application too; before, such a start ran in the background. A timeout
that ends the wait cancels the start: it set nothing up, and can be started again in full. The hosted service
treats a cancelled start as no failure, so the host goes on to start and runs with the scheduler `Created`:
nothing is logged as `4038`, and only the health check's *Unhealthy* says so. Under the default the wait runs after the host has started. The wait lasts until the other node's row
lapses: at most its check-in interval plus `CheckinMisfireThreshold` after its last check-in, fifteen seconds on
the defaults. If no read of the rows succeeds while it waits, the start goes on at the deadline without having
looked, and says so as event `3533` at warning.

A refused start throws a `SchedulerException`, logs event `3527` at error, and leaves the scheduler `Created`.
Nothing retries it. What that looks like depends on who started the scheduler:

| Started by | What you see |
|---|---|
| `AddQuartzHostedService()`, with `AwaitApplicationStarted` on (the default) | The application runs without its scheduler. The start runs after the host has started and fails in the background, as a start whose recovery fails does. Event `3527`, then `4038` at error, which names the scheduler and carries the exception, and the health check's *Unhealthy*: "created but never started" |
| The same, with `StartFailureBehavior = StopHost` | `3527` and `4038`, then `4039`: the host stops, shutting every scheduler down, and its stop throws the exception, so `RunAsync` throws and the process exits non-zero. See [When a scheduler fails to start](packages/hosted-services-integration.md#when-a-scheduler-fails-to-start) |
| `AddQuartzHostedService()`, with `AwaitApplicationStarted = false` | The host fails to start, with the exception |
| Your own `Start()` call | The exception |

To recover, stop the clustered node or give every process the same clustering settings. Then restart the
process, or call `Start()` again: the refused start set nothing up, so the next one runs in full, as after any
[start that fails](#a-start-that-fails). A start cancelled while it waits is a cancellation, and the next start
runs in full too; one a shutdown interrupts ends with the scheduler. Under the hosted service neither is a
failed start: a host that stops, or an application that shuts the scheduler down, during the wait gets no
`4038`, and `StopHost` does not stop the host for it.

### Why there is no leader

Every node runs every cluster-wide duty, and each is safe however many nodes run it at once. A leader
would add an election and a failover gap, and make nothing safer.

| Duty | Safe on every node because |
|---|---|
| Check-in | Each node writes only its own `QRTZ_SCHEDULER_STATE` row. |
| Failed-node recovery | It runs under `STATE_ACCESS` and reads the failed rows again under it. The first node recovers; the next finds nothing. |
| Misfire handling | Handled under `TRIGGER_ACCESS`, so passes run one at a time and a later pass finds the trigger re-armed. Under [routing](tutorial/execution-groups.md#routing-which-node-serves-a-group) a node handles only the groups it serves. |
| Stale-acquisition sweep | Each node releases only its own `ACQUIRED` rows. |
| Interrupt relay | A request is written on the firing's own `QRTZ_FIRED_TRIGGERS` row, and only the node running that firing reads it. |
| Execution-history sweep | Its deletes are idempotent. |

One duty runs on one node, to save work rather than for safety: the execution-history sweep, on the live
node with the lowest instance id ([below](#who-sweeps-the-execution-history)).

To run something on exactly one node:

- **Work on a schedule:** make it a Quartz job. Each fire time runs on one node of the cluster;
  `[DisallowConcurrentExecution]` keeps one run from overlapping the next.
- **One active process:** [Running under an External Leader Election](how-tos/external-leader.md).

### Who sweeps the execution history

With [`UseExecutionHistory()`](tutorial/job-stores.md#execution-history-in-the-database), one node trims
the cluster's history. Before each pass a node reads `QRTZ_SCHEDULER_STATE` and skips the pass if a live
row has an instance id ordinally lower than its own.

| Question | Answer |
|---|---|
| Live | `LAST_CHECKIN_TIME + 2 × max(CHECKIN_INTERVAL, 7.5 s)` is not in the past |
| Who sweeps | The live node with the lowest instance id, compared ordinally |
| No rows (not clustered, SQLite) | Every node sweeps |
| The sweeper stops | Two check-in intervals later the next node in order sweeps |
| Skipping | Logged once at Debug, event [`3163`](log-events.md) |

- There is no lock row and no try-lock. Two nodes that each think they are lowest delete the same rows;
  the deletes are idempotent.
- A node elects itself only after it has written a history row, which is how it learns its instance id.

## What the tables are telling you

### Fired triggers: backlog or leak

A `QRTZ_FIRED_TRIGGERS` row is written when a trigger is **acquired**, updated when it **fires**, and
deleted when the firing completes. Healthy: the row count tracks concurrency, and the oldest row is no
older than your longest-running job.

Growth is one of two things; the age of the rows tells them apart:

- **Backlog**: many rows, all young, spread across live nodes. More work arrives than the cluster
  finishes. Add capacity or shrink the schedule; this is not a database problem.
- **Leak**: rows that do not age out.
  - An old `EXECUTING` row is a job that never returned (a synchronous call that hangs, an unawaited task),
    and the node is still holding it.
  - An old `ACQUIRED` row is a trigger reserved and never fired —
    [the stale-acquired case](../troubleshooting.md#triggers-stuck-in-acquired-state), swept
    automatically.
  - A row whose instance id the cluster no longer lists is an orphan. Orphans are swept only on a node's
    *first* check-in, so a cluster up for months has never looked for them.

`IScheduler.QueryFireInstances` answers all of this without SQL, joined to the node listing on the
instance id:

<!-- snippet: sample_operations_stale_firings -->
```csharp
List<ClusterNode> nodes = await scheduler.QueryClusterNodes();
HashSet<string> known = nodes.Select(node => node.InstanceId).ToHashSet(StringComparer.Ordinal);

// State = null lists reservations as well as executions; the default lists executions only.
PagedResult<FireInstance> firings = await scheduler.QueryFireInstances(new FireInstanceQuery
{
    State = null,
    Take = 500
});

DateTimeOffset cutoff = timeProvider.GetUtcNow().AddHours(-1);

foreach (FireInstance firing in firings.Items)
{
    // A row whose node is no longer listed is a leak: no peer will recognise it as its own,
    // and only a node's first check-in sweeps firings with no scheduler-state row behind them.
    if (!known.Contains(firing.SchedulerInstanceId))
    {
        logger.LogWarning(
            "Firing {FireInstanceId} of {Trigger} belongs to {Node}, which the cluster no longer lists.",
            firing.FireInstanceId, firing.TriggerKey, firing.SchedulerInstanceId);
    }
    else if (firing.FireTimeUtc < cutoff)
    {
        logger.LogWarning(
            "Firing {FireInstanceId} of {Trigger} has been {State} on {Node} since {FireTime}.",
            firing.FireInstanceId, firing.TriggerKey, firing.State, firing.SchedulerInstanceId,
            firing.FireTimeUtc);
    }
}
```
<!-- endSnippet -->

To clear a stale `EXECUTING` row of a node that is still alive, restart that node: its first check-in
recovers its own leftovers. Nothing else sweeps a live node's rows; the node is the authority on what it
is running.

### Nothing is firing

Work the store is holding back was never acquired, so it is not in `QRTZ_FIRED_TRIGGERS`. On the dashboard,
from 4.9, a trigger's page runs these checks for that trigger, except the last; the second is there from 4.10.1.
See [Why isn't it firing?](packages/dashboard.md#why-isn-t-it-firing). By hand, check in this order:

1. **Standby.** `IScheduler.Status` says so. The health check reports *degraded*, not unhealthy, which an
   HTTP probe reads as healthy, because ASP.NET Core maps degraded to 200 — see
   [the Aspire how-to](how-tos/aspire.md).
2. **A clustered node that has not checked in** (4.10.1). Event `3534` without a later `3535` says so,
   event `3514` says why the check-in fails, and the health check reports *degraded*. See
   [What a check-in is](#what-a-check-in-is).
3. **A paused group.** Pausing is durable across restarts.
   - `QRTZ_PAUSED_TRIGGER_GRPS` holds paused *trigger* groups, and a trigger stored into one is stored
     `PAUSED`.
   - `QRTZ_PAUSED_JOB_GRPS` (new in 4.x) holds paused *job* groups, so `JobGroup.Paused` and
     `GET …/jobs/groups?paused=true` answer correctly and survive a restart. 3.x pauses a job group by
     pausing its jobs' triggers at that moment and records nothing.
   - On 4.x, a trigger stored later for a job in a paused job group is stored `PAUSED`, as it is for a
     paused trigger group. On 3.x, pausing a job group pauses only the triggers it has then, and a job
     added afterwards fires.
   - A group paused during an incident and never resumed is a common, silent cause. Both dashboard
     listings show the flag.
4. **Every trigger blocked or in error.** `BLOCKED`: another firing of the same
   `[DisallowConcurrentExecution]` job is running — see the leak above. `ERROR`: the job could not be
   *built*, a composition-root failure, or its fire failed five times in a row — see
   [A trigger that fails to fire](#a-trigger-that-fails-to-fire). Fix the cause, then clear it with
   `ResetTriggerFromErrorState`. See
   [What the trigger states mean](../best-practices.md#what-the-trigger-states-mean).
5. **The wrong tables.** A mistyped `JobStore:TablePrefix` connects to the right database, finds an empty
   table set of its own, passes schema validation because those tables exist, starts, reports healthy and
   fires nothing. 4.x logs a warning for one case — two schedulers in one container sharing a database
   with different prefixes — but not an error, since separate table sets are legitimate. It cannot detect
   the single-scheduler case. Count the rows in the tables the scheduler actually points at.

## Backup and restore

Back up the Quartz tables with the rest of the application's database, on the same schedule and to the
same recovery point; they need no special treatment. The restore needs care, because the tables record
what a distributed system is running.

- **Stop every node before restoring, and start them afterwards.** A live node would otherwise see a store
  older than its own memory of it.
- **A point-in-time restore restores the record of the work, not the work.**
  - Triggers fire again from where the backup left them. A nightly job whose `PREV_FIRE_TIME` rolled back
    runs again that night; [idempotent](../best-practices.md#assume-the-job-will-run-more-than-once) jobs
    do not care.
  - Fired-trigger rows come back for firings that already finished. Until swept, the cluster believes
    those jobs are running and `[DisallowConcurrentExecution]` holds their job keys. Starting the nodes
    clears them: each node's first check-in recovers its own rows, and rows of instance ids that are gone
    are swept as orphans in the same pass.
  - Anything scheduled after the recovery point is gone, including one-off triggers an application created
    in response to something. If those matter, make them re-derivable from their source.
- **Prefer redeploying the schedule to restoring it.** With `AddJob` and `AddTrigger` in `AddQuartz`, or
  a scheduling data file, the schedule is in source control and applied on every start.
  - `SchedulingOptions.OverwriteExistingData` is on by default, so a start after a restore brings declared
    jobs and triggers back to what the code says, and the backup only has to cover runtime state.
  - With `SchedulingOptions.ExistingTriggers = Keep` (4.11), the start brings declared jobs back and leaves
    each restored trigger as the backup has it; only a trigger missing from the backup is created. See
    [Keeping what an operator changed](how-tos/rescheduling-jobs.md#keeping-what-an-operator-changed).
  - A scheduling data file follows its own
    [processing directives](configuration/json.md#processingdirectives), not `SchedulingOptions`.
- **Not needed**: `QRTZ_LOCKS` rows, which the lock handler writes when they are missing. Quartz keeps no
  state outside the database.

## Timeouts and transient failures

### CommandTimeout

`JobStore:CommandTimeout` bounds every statement the store issues, including the lock handler's row lock.
Unset, each statement gets the ADO.NET provider's default, usually 30 seconds. There is no per-statement
override: every statement runs inside a lock the rest of the cluster waits on.

<!-- snippet: sample_operations_store_timeouts -->
```csharp
q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.UseSystemTextJsonSerializer();
    store.UseClustering();

    store.ConfigureStore(options =>
    {
        // Every statement the store issues, the lock handler's included. Left unset it is
        // whatever the provider gives a new command, usually 30 seconds.
        options.CommandTimeout = TimeSpan.FromSeconds(15);

        // A deadlock or a dropped connection is retried this many times, this far apart.
        options.MaxTransientRetries = 3;
        options.TransientRetryInterval = TimeSpan.FromSeconds(1);

        // How long the misfire loop backs off after a failure that was not transient — a
        // database that is down rather than busy — and the check-in loop once a failed
        // check-in has spent the window its peers give it.
        options.DbRetryInterval = TimeSpan.FromSeconds(15);
    });
});
```
<!-- endSnippet -->

- **What decides the value**: a node blocked on `QRTZ_LOCKS` behind a peer that stopped without releasing
  the lock schedules nothing until the command times out. Shorter turns a long stall into a fast failure
  and retry; too short turns a busy database into a retry storm.
- ADO.NET counts whole seconds, and Quartz rounds **up** — `00:00:01.500` is applied as 2 seconds —
  because rounding a sub-second value down gives `0`, which every provider reads as "wait forever".
- **A peer need not have stopped.** When a node's network is cut while it holds the lock, the server keeps
  its session, open transaction and row lock, because no reset reached it. Quartz cannot free another
  session's lock, so the timeout is all a client can do; a server-side setting ends the dead session —
  [A Lock Held by a Connection That Is Gone](../troubleshooting.md#a-lock-held-by-a-connection-that-is-gone)
  has both halves per database.
- **On Oracle**, which has no session-level DML lock wait timeout, put the wait timeout in the lock
  statement: `SelectWithLockSql` ending `FOR UPDATE WAIT 20`, which fails with `ORA-30006` and ends the
  wait in the server instead of cancelling from outside.

**Alert on warning 3716.** While a lock wait goes on, `JobStore:LockWaitWarningThreshold` (30 seconds by
default, `null` to turn off) logs **warning 3716** once per acquisition, naming the lock, the wait so far
and the requestor. It is the only signal of a node stalled on a lock, because a blocked statement raises
nothing. Every acquisition is also measured on `quartz.jobstore.lock.wait.duration`, tagged
`quartz.jobstore.lock` (`TRIGGER_ACCESS` or `STATE_ACCESS`).

### What counts as transient

A transient failure is retried `MaxTransientRetries` times (default 3), `TransientRetryInterval` apart
(default 1 second). Transient on 4.x means:

- a `TimeoutException` anywhere in the exception chain;
- the driver's own `DbException.IsTransient`;
- **a SQLSTATE in class `40`** ("transaction rollback"): `40001` serialization failure, PostgreSQL's
  `40P01` deadlock detected, and the rest of the class except `40002`, a deferred constraint violation that
  fails identically every time. **4.x only.** It catches drivers whose `IsTransient` is wrong: Firebird
  reports `IsTransient: false` for a serialization failure, the condition retrying exists for;
- SQL Server's transient error numbers, read from `SqlException.Errors`, which is where 1205 (deadlock
  victim) arrives because both SqlClients leave `SqlState` null;
- SQLite's busy and locked codes, and its I/O error. On Windows a commit reports *disk I/O error* when another
  process, such as a virus scanner, holds the rollback journal open; SQLite then rolls the transaction back.

`AdoJobStoreOptions.IsTransient` (a `Func<Exception, bool>` set in code) adds conditions for a driver of
your own. It is consulted first and can only add: `false` means the same as having none, so it cannot turn
off a retry Quartz already makes. It receives the store's own exception; reach the driver's with
`GetBaseException()`.

`DbRetryInterval` (default 15 seconds) is separate. It is how long the misfire loop backs off after a
failure that was *not* transient (a database that is down, not busy), and how long the check-in loop backs
off once a failed check-in has spent its window, so a cluster does not hit a dead server every 7.5 seconds.
Inside the window the check-in loop retries sooner, and `DbRetryInterval` only caps the wait — see
[When a peer takes over](#when-a-peer-takes-over).

A check-in that fails for longer than the failure boundary gets the node written off while it is still
working, so an outage long enough to exhaust the retries also causes spurious failovers. Hence
[assume the job will run more than once](../best-practices.md#assume-the-job-will-run-more-than-once).

### A trigger that fails to fire

A fire that fails is undone alone, and the rest of the batch fires. The trigger goes back to `WAITING`,
first in the next round again. What fails a fire depends on the store:

| Store | A fire fails when | Each failure logs |
|---|---|---|
| Persistent | The database refuses it for a reason a retry will not cure, such as a constraint violation | Warning **3049** |
| In-memory (4.4) | The trigger's calendar, or a trigger type of your own, throws while the trigger is moved on | Error **2008** |
| Either (4.4) | The same calendar or trigger type throws while the trigger's misfire is handled | Error **3603**, **2010** in memory |

A misfire whose calendar throws fails that trigger alone. Nothing of the misfire is written: the trigger
keeps its fire time, and the next pass handles the misfire again. The acquisition, completion, resume or
misfire scan it was part of goes on.

| A misfire failure | Counted |
|---|---|
| Within the misfire threshold of the last one counted | No. A backlog of misfires meets it every few milliseconds |
| Inside a transaction the application owns | No. It is logged only |
| From a database failure in the same step | No. The step is rolled back and retried |
| After a misfire of the same trigger was handled | Yes, as the first of a new run |

After `JobStore:MaxConsecutiveFireFailures` failures in a row (default 5), new in 4.4:

| What happens | Where it shows |
|---|---|
| The trigger is stored `ERROR` | `TriggerState.Error`; the dashboard's trigger listing |
| `TriggerInError` is raised | every `ISchedulerListener` |
| Error **3050** is logged once, **2009** by the in-memory store | names the trigger and the count |

- **Recover**: fix the cause, then `ResetTriggerFromErrorState` or the dashboard's *reset error state*.
  The count starts again. See
  [Recovering triggers that failed](how-tos/rescheduling-jobs.md#recovering-triggers-that-failed).
- **Not counted** by a persistent store: a transient failure, a failure of the whole batch, a failed
  acquisition. An outage fails acquisition first, so it parks nothing.
- **A fire that commits**, on any node, starts the count again.
- **In a cluster** each node counts alone: the worst case is the limit times the node count.
- **A failure that is really transient**: add it to `IsTransient`, which retries it instead of counting it.
- **`0`** turns this off, as in 4.3. A `[DisallowConcurrentExecution]` job's other triggers then never
  fire behind a trigger that always fails, because a batch takes one trigger per such job.

### A start that fails

A failed start throws and leaves the scheduler `Created`: it fires nothing, and `RunningSince` is empty.
Fix the cause and call `Start()` again. The next start continues from the step that failed (4.10.1). Under the
hosted service, a start after the host has started that fails is logged as `4038`, and nothing starts it
again: see [When a scheduler fails to start](packages/hosted-services-integration.md#when-a-scheduler-fails-to-start).

A first start runs these steps in order, each once:

1. **The store's start-up.** Not clustered: the recovery of what the last run left, which a database that is
   down fails. Clustered: the first check-in and its loop, which a database that is down does not fail; the
   loop checks in again until the database answers, and
   [the node fires nothing until then](#what-a-check-in-is). Then the misfire handler.
2. **Each plugin's start**, in the order the plugins were added. A scheduling file with
   `FailOnSchedulingError` that cannot be read fails it.
3. **The prune** of `PruneUndeclaredInGroups`, when it is set. Only a cancellation fails it; any other failure
   is logged as `4036`, and the start goes on.

| After a failed start | What happens |
|---|---|
| The step that failed | Runs again on the next start. The store first stopped the misfire handler and the check-in loop it had started |
| The steps that completed | Not run again: a recovery that committed, a plugin that started |
| A clustered node that had checked in | Leaves the cluster, as a shutdown does. Its next start checks in as a node joining |
| `Shutdown()` with no start after it | Releases what the completed steps set up |
| A shutdown during a start | Cancels it and waits for it to end, within the shutdown's token, then shuts down. The start never completes |

`SchedulerStarting` is raised on every start, `SchedulerStarted` once the start completes. Before 4.10.1,
only a refused start was continued like this. After any other failure, the next `Start()` took
the path a start after `Standby` takes, and fired. It never ran what the failed start had not reached: the
store's recovery and misfire handler, the remaining plugins, the prune. A store whose start-up failed after
its loops had started left them running while the scheduler was `Created`.

## Sizing a cluster

The per-node arithmetic is in Best Practices:
[max concurrency is a permit count](../best-practices.md#max-concurrency-is-a-permit-count-not-a-thread-count),
and [the connection pool is the thread pool plus three](../best-practices.md#the-connection-pool-is-the-thread-pool-plus-three).
With several nodes:

- **The database's connection budget is shared.** Ten nodes with a pool of 25 each present 250 connections
  to one server. Derive `MaxConcurrency` from the database's budget divided by the node count; adding a
  node is a database decision as well.
- **Every node runs its own misfire handler.** Each scans every `MisfireHandlerFrequency` (default
  `MisfireThreshold`, one minute). With `DoubleCheckLockMisfireHandler` on (the default) the scan starts
  with a `COUNT` that takes no lock, and takes the cluster-wide lock only when it finds something. The same
  pass looks for continuations whose parent trigger no longer exists and settles them under the lock, as a
  deleted parent is settled. Baseline cost: one count query and one indexed probe per minute per node;
  contended: one lock per minute per node with work.
- **Every node runs its own cluster manager**: one `SELECT` of the state table and one `UPDATE` per node
  per `CheckinInterval`. A node running a firing also reads its interrupt requests after each check-in, one
  `SELECT` more. At 7.5 seconds, ten idle nodes issue 160 statements a minute, and ten nodes that are all
  running firings issue 240. Before 4.9 every node read its interrupt requests, idle or not. A shorter
  interval buys faster failure detection with more of this traffic.
- **Batching trades round trips for balance.** Since 4.3 a clustered store's automatic `MaxBatchSize` is
  the pool, as on any persistent store. Load can become uneven: a node that acquires ten triggers holds
  them until it can run them. It pays anyway; see the table below. At the shipped window of zero a batch
  takes the triggers already due; `BatchTriggerAcquisitionFireAheadTimeWindow` adds those due within it.
  Since 4.6 a round takes `TRIGGER_ACCESS` only when something in it needs the lock, whatever its size:
  [Lock-free firing rounds](#lock-free-firing-rounds). See
  [Batching trigger acquisition](tutorial/advanced-enterprise-features.md#batching-trigger-acquisition).

What the batch buys a cluster, measured on 4.3 with every round under the lock: 2,000 one-offs due at
once, durable PostgreSQL, pool 10 a node ([#3900](https://github.com/quartznet/quartznet/issues/3900)):

| Nodes | Batched, against one trigger a round | `TRIGGER_ACCESS` wait p99 | Smallest node share |
|---:|---:|---:|---:|
| 2 | 1.78-1.84× | 18-19 ms | 43 % |
| 4 | 1.53-1.54× | 52-56 ms | 21 % |

More nodes add capacity for concurrent firings and a node to fail over to. They do not make one trigger
fire faster or one job finish sooner; a schedule dominated by one long job gains nothing.

## Lock-free firing rounds

Since 4.6 a firing round on a persistent store takes `TRIGGER_ACCESS` only when something in it needs the
lock. A round of triggers whose jobs allow concurrent execution claims each row with a compare-and-swap on
its fire time and fires in the same transaction, with no cluster-wide lock, so the nodes of a cluster fire
side by side. `LockFreeFiringRounds = false` (`quartz.jobStore.lockFreeFiringRounds`) restores 4.5. On
SQL Server, since 4.7, they need [`READ_COMMITTED_SNAPSHOT`](db/index.md#sql-server-read-committed-snapshot)
on and a cluster of two or more live 4.7 nodes; see [SQL Server](#sql-server) below.

What still takes the lock, by the `quartz.jobstore.lock.reason` value that reports it:

| Reason | When | What to do |
|---|---|---|
| `serial_job` | A candidate's job disallows concurrent execution | Nothing |
| `overlap_policy` | A candidate's trigger has `Skip`, `BufferOne` or `CancelPrevious`, or is [measured from completion](tutorial/simpletriggers.md#measured-from-completion) | Nothing; `Default` and `AllowAll` need no lock |
| `cluster_limit` | The node has a cluster-scoped execution limit | Nothing; the lock is what makes the ceiling exact |
| `older_peer` | A live node is older than 4.6 (4.7 on SQL Server), or this node has not checked in yet | Finish the rolling upgrade; see below |
| `no_live_peer` | SQL Server, and the store is not clustered or no other live node is in its cluster | Nothing; a single node's fastest round is 4.5's |
| `hysteresis` | The round before this one escalated | Nothing; a locked round that needed the lock for nothing ends it |
| `contention` | A round without the lock lost a claim to another node | Nothing; a locked round that comes back short ends it, or 2 s |
| `definition_changed` | A job or trigger was replaced between the round's read and its claim, or moved to an execution group this node does not serve | Nothing; the round ran again under the lock |
| `isolation_level` | `TransactionIsolationLevel` is set to anything but `ReadCommitted` | Leave it unset |
| `acquire_within_lock` | `AcquireTriggersWithinLock = true` | Turn it off |
| `delegate` | The driver delegate takes no part in fire-on-acquire rounds | Derive from a shipped delegate |
| `lock_all_operations` | SQLite | Nothing |
| `option_off` | `LockFreeFiringRounds = false` | Turn it on |
| `read_committed_snapshot_off` | SQL Server, and the database has `READ_COMMITTED_SNAPSHOT` off, or the store could not read it | [Turn it on](db/index.md#sql-server-read-committed-snapshot) |

A round decides from its first read. A candidate only the lock decides rolls the round back before its
first write and runs it again locked (event 3057, Debug); a job or trigger found changed after the claim
does the same (event 3058, Warning). The next round starts locked, until a locked round finds nothing that
needed it. A round of one trigger that takes the lock takes it as 4.5 did: acquired without it, and fired
under it in a second transaction. `AcquireTriggersWithinLock` and a cluster-scoped limit keep the
acquisition under the lock.

Rounds that take no lock reach for the same rows on every node. Under contention, rounds take the lock
until the backlog clears: a round that lost a claim to another node makes the rounds after it locked, and
the next one runs at once (event 3060, Debug, once per episode). The episode ends when a locked round
acquires fewer triggers than it asked for, or after two seconds, when one round goes without the lock to
see whether the nodes still contend.

| Where to see it | What it says |
|---|---|
| `quartz.trigger.acquisition.duration`, `quartz.trigger.acquired` | `quartz.jobstore.lock`: `none` or `TRIGGER_ACCESS`; `quartz.jobstore.lock.reason` on a locked round |
| `Quartz.JobStore.AcquireNextTriggers` span | The same two attributes |
| Event 3056 at startup | Whether the store's configuration allows lock-free rounds at all, and what locks every round if not |
| Events 3517 and 3518 | A cluster's rounds locked for an older node, and freed once every live node is 4.6 (4.7 on SQL Server) |
| Event 3521 | A SQL Server node's rounds locked while no other live node is in its cluster |
| Events 3062 and 3063 | A SQL Server round's fire handed to the scheduler under the lock |

### SQL Server

A round takes no lock on SQL Server only in a cluster of two or more live 4.7 nodes, because that is
where it helps, and only while the database has
[`READ_COMMITTED_SNAPSHOT`](db/index.md#sql-server-read-committed-snapshot) on. Otherwise every round is
4.5's:

| Reason | When |
|---|---|
| `no_live_peer` | The store is not clustered, or the last check-in found no other live node (event 3521, once per change) |
| `read_committed_snapshot_off` | The database has `READ_COMMITTED_SNAPSHOT` off |

A single node has no `TRIGGER_ACCESS` contention to save. A round without the lock costs it extra statements
and commits, and on one node the one-off census fired 9–28% fewer triggers a second with it.

With it, a round without the lock is two transactions, neither under the lock:

| Transaction | What it does |
|---|---|
| Claim | Reads the candidates, claims each row with a compare-and-swap on its fire time, and reserves every trigger it claimed |
| Fire | Claims the due rows again, from `ACQUIRED` at the fire time the claim held them to, reads them, and fires them |

- A row paused, deleted or rescheduled between the two is not fired. The scheduler releases its
  reservation.
- A job made serial, or a trigger given a `Skip`, `BufferOne` or `CancelPrevious` policy or measured from
  completion, between the two sends the round's due triggers back to the scheduler, which fires them under
  the lock (event 3062, Warning). So does a fire that fails (event 3063, Warning).
- Every live node has to be 4.7. A 4.6 node locks every SQL Server round, and while one is live its 4.7
  peers do too (`older_peer`). A node whose peers have all gone keeps the lock until one is live again.
- A locked round is unchanged: a round of one is 4.5's two transactions, and a larger one is folded
  under the lock.

The other databases keep the folded round: claim and fire in one transaction.

### Rolling upgrade from 4.5

Each 4.6 node stamps its Quartz version on its `QRTZ_SCHEDULER_STATE` row at every check-in, in the
`QUARTZ_VERSION` column that `database/migrations/4.6/add_scheduler_version_<db>.sql` adds. A round takes
no lock only once every live row carries 4.6 or later: a 4.5 node writes a misfired or edited trigger by
key and relies on the lock to keep a round off that row, which a 4.6 node cannot guard for it.

| Step | What happens |
|---|---|
| Run the migration while 4.5 nodes are up | The column is nullable; a 4.5 node ignores it and its row reads `NULL` |
| Roll the nodes | Every 4.6 round is locked while any 4.5 row is live (`older_peer`; event 3517 once) |
| The last 4.5 node stops | Its row ages out after `CheckinInterval + CheckinMisfireThreshold`, or a peer recovers it; event 3518, and rounds go lock-free |

A store that is not clustered has no peers to wait for. Rolling back to 4.5 needs nothing: a 4.5 node's
first check-in recovers and deletes its own earlier row, stamp and all. The schema side is in
[Schema changes](../database/schema-changes.md#version-4-6).

An interrupt reaches another node only once that node is 4.6. A request for a firing on a 4.5 node is
recorded and never answered, and the asking node logs event 3520 once per such node; a `CancelPrevious`
trigger still waits for that firing. See
[Interrupting a firing on another node](tutorial/advanced-enterprise-features.md#interrupting-a-firing-on-another-node).

## Performance

These are the only end-to-end firing figures published for 4.0, summarised from
[`src/Quartz.Benchmark/README.md`](https://github.com/quartznet/quartznet/blob/main/src/Quartz.Benchmark/README.md),
which has the method, machine, settings and caveats.

**Read them as ratios, not a capacity plan.** One machine, one PostgreSQL container over loopback, one
node, no clustering. Your storage, network and jobs decide the absolute numbers; what carries over is how
4.0 compares with 3.20 on the same machine on the same day.

### A firing, end to end

One firing: acquire, fire, run a job that does nothing, complete. `MaxBatchSize` equals `MaxConcurrency` in
these runs, since the scheduler refuses a batch larger than the pool.
`BatchTriggerAcquisitionFireAheadTimeWindow` is one second instead of the shipped zero. A batch ends at the
first trigger's fire time, or now if that is later, plus the window, so at zero it still takes every trigger
already due. These figures predate 4.3's automatic `MaxBatchSize`; at 4.2's shipped value of 1, a batch is
one trigger.

| Store         | MaxConcurrency | 3.20               | 4.0                | Per firing  |
|-------------- |--------------- |------------------- |------------------- |------------ |
| PostgreSQL    | 10             | 9.87 ms / 136 KB   | 6.18 ms / 56 KB    | 1.6x faster, 2.4x less garbage |
| PostgreSQL    | 50             | 9.21 ms / 132 KB   | 6.13 ms / 53 KB    | 1.5x faster, 2.5x less garbage |
| `RAMJobStore` | 10             | 2.58 µs / 3.25 KB  | 2.16 µs / 2.57 KB  | 1.2x faster, 21 % less garbage |
| `RAMJobStore` | 50             | 2.71 µs / 3.29 KB  | 1.81 µs / 2.57 KB  | 1.5x faster, 21 % less garbage |

- About 162 firings a second per node on PostgreSQL, and about 460,000 to 550,000 on `RAMJobStore`, on this
  machine.
- The PostgreSQL gain is the batched fire path: a firing costs **1.27 database commits**, where it used to
  cost one round trip per statement.
- The in-memory rows are medians of five alternating pairs under load, not tight single figures like the
  PostgreSQL rows: read the ratio, not the absolute. The benchmark README has the ranges.
- 4.0 once measured 1.4x *slower* on `RAMJobStore`
  ([#3674](https://github.com/quartznet/quartznet/issues/3674)). The cause was in the in-memory store: a
  dictionary allocated and discarded per firing, and a lock taken asynchronously where 3.x took a monitor,
  so most store calls on the fire path suspended and paid a thread-pool hop. Both are fixed. The DI scope,
  middleware pipeline, execution-group ledger and retry-policy check each measured cheaper than the 3.x
  code they replaced, or free.

**A bigger pool does not start firings faster.** Five times the threads bought about 17 % on
`RAMJobStore` and nothing measurable on PostgreSQL, because a node's store operations serialised on one
lock: `TRIGGER_ACCESS` on a persistent store, the store's own monitor in memory. Since 4.3 a firing whose
job allows concurrent execution completes without that lock, so completions commit in parallel; acquisition
and the fire still take it. `MaxConcurrency` buys more *jobs* running at once — see
[Sizing a cluster](#sizing-a-cluster).

### The execution history's status row

With [`UseExecutionHistory()`](tutorial/job-stores.md#execution-history-in-the-database), a completion writes
its history row and its job's `QRTZ_JOB_STATUS` row in one transaction, before the trigger completes. Runs of
one job that complete at the same moment take turns on that row, each holding it through its commit.

Measured with `--one-off-census`: PostgreSQL 15.1, one job fired by 500 one-off triggers, `MaxConcurrency` 10,
history on, over six arms:

| History write | Firings/s | Statements per firing | Transactions per firing |
|---|---|---|---|
| Row alone (4.3) | 113–248 | 1 | 1 |
| Row and status (4.4) | 77–189 | 2; 3 on the job's first run | 1 |

- With the history off, or with runs spread over many jobs, nothing waits: no other write takes that row.
- The wait is in the status update: 3.3–20.7 s per 500 firings, 7–41 ms a firing.
- [Write behind](tutorial/job-stores.md#write-behind) takes the write off the worker and updates each
  job's status once per flush. It costs up to one interval of history in a crash, and reads lag by as much.

### Scheduling and cron

The 3.14 figures are a published comparison's, from another machine. The 4.2 figures are from the
benchmark README, on an AMD Ryzen 9 5950X:

| Operation                                       | 3.14                     | 4.2                    |
|------------------------------------------------ |------------------------- |----------------------- |
| Parse a `CronExpression`                        | 3.0–4.6 µs / 8.7–12.9 KB | 219–291 ns / 504–656 B |
| `GetNextValidTimeAfter`                         | 1.1–1.3 µs / 2.7–3.2 KB  | 31–46 ns / **0 B**     |
| `ScheduleJob`, cron trigger, into `RAMJobStore` | 31 µs / 38.7 KB          | 7.3 µs / 4.5 KB        |

Also measured: [the acquisition index](db/index.md#indexes-and-the-acquisition-index-in-particular), over a
hundred thousand triggers on four engines, and
[the cluster-wide execution ceiling](tutorial/execution-groups.md#cluster-scoped-limits), which costs one
aggregate per acquisition attempt.

### Against other .NET schedulers

[`src/Quartz.Benchmark.Competitors`](https://github.com/quartznet/quartznet/blob/main/src/Quartz.Benchmark.Competitors/README.md)
runs Quartz, **TickerQ 10.4.0** and **Hangfire 1.8.25** on one machine in one sitting, over the same
workloads with the same worker limit, counting inside the executing job on every side:

| | Quartz.NET | TickerQ 10.4.0 | Hangfire 1.8.25 |
|--- |--- |--- |--- |
| One execution, in memory | 3.9-5.5 µs / 3.5 KB | 8.7-10.3 µs / 4.9-5.4 KB | 14.9-17.1 µs / 24.4 KB |
| One execution, PostgreSQL | 11.3-11.8 ms / 90 KB | 2.9-3.2 ms / 49 KB | 15.8 ms / 102 KB |
| Statements per execution, PostgreSQL | 26.0 | 1.96 | 61.6 |
| Schedule to execute on an idle node, p50 / p99 | 58-70 µs / 261-441 µs | 14.7 ms / 15.6-16.0 ms | 94-235 µs / 1.0-22.5 ms |
| Writing one schedule | 7.7-7.9 µs / 3.5 KB | 1.1-1.3 µs / 562 B | 6.5-7.1 µs / 7.2 KB |

- The Quartz column uses **shipped defaults**, not the batched settings above; batching moves the two
  PostgreSQL rows to 10.2-10.5 ms and 19.6 statements.
- The latency row is each library's fastest "run this now": `StartNow` for Quartz, a null `ExecutionTime`
  for TickerQ, `Enqueue` for Hangfire. Through Hangfire's scheduler instead it is 30 ms (in the benchmark
  README).
- `MaxConcurrency` is ten on all three. That is Quartz's default; TickerQ's is `Environment.ProcessorCount`
  and Hangfire's `ProcessorCount × 5`, which on this machine would have given Hangfire sixteen times the
  workers. The other two also get a faster poll than they ship with; everything else is each library's
  default.

**Results.** Quartz starts an execution faster in memory, allocates less, and gets a "run now" job to a
worker an order of magnitude sooner. On a one-second recurring schedule at its defaults it was the only
one of the three to fire all six thousand firings within fifty milliseconds of the due second. **It loses
the database rows to TickerQ clearly** — 3.5-4× on time and more than tenfold on statements — and the
schedule-writing row by six to eight times. Part of that is the workload: these rows schedule one-off
jobs, which Quartz deletes on completion and TickerQ leaves in its table.

### What has been run against a cluster

**The soak test**: two clustered nodes sharing one scheduler name, 30 minutes per run. The workload covers
every trigger family including recurrence, a `[DisallowConcurrentExecution]` job behind an overlap
detector, a retry policy over a job that always fails, and a job that overruns its `AddJobTimeout` budget.
Induced failures: both nodes in standby past the misfire threshold; one node killed with an `EXECUTING` row
left and its check-in aged; that node replaced once the survivor had recovered it.

Every run passed and ended the same way: no `ACQUIRED` or `BLOCKED` triggers, `QRTZ_FIRED_TRIGGERS`
empty, every trigger family on schedule, **no overlapping firing of the serial job across nodes** (peak
observed concurrency 1), exactly one interrupted firing recovered by the survivor, no unexpected scheduler
error or unobserved task exception, and heap and handle counts no larger at the end than at the start. No
tolerance was widened; the fixture's assertions are the release's.

| Run | Serial job firings | Retry-policy re-fires | Overruns interrupted | Heap / handles |
|---|---|---|---|---|
| beta.1, PostgreSQL | 2,662 | 356 | 178 | 5 MB / ~635 |
| beta.1, SQL Server | 2,367 | 346 | 175 | 5 MB / ~730 |
| release candidate `2e207e37b`, PostgreSQL, 2026-09-03 | 2,661 | 356 of 534 attempts | 178 | 4–5 MB / 619–640 |
| rc.1 `97505ecce`, SQL Server, 2026-09-03 | 2,578 | 355 of 532 attempts | 178 | 4–5 MB / 706–756 |
| 4.1 runtime tenant `b67f0faa9a`, 2026-09-09 (cluster) | 2,645 | 356 of 534 attempts | 178 | — |

Firings per family (simple / daily-time-interval / calendar-interval / cron / recurrence), and when the
survivor replayed the killed node's firing:

- **Release candidate, PostgreSQL** — 890 / 591 / 444 / 355 / 296; a second after the kill. Repeated
  because sixteen commits had touched `Quartz` since beta.1.
- **rc.1, SQL Server** — 890 / 594 / 446 / 357 / 297, within about 1% of the schedule; `soak-node-a`
  replayed it in the same second, and the killed node's `EXECUTING` row was gone at the end. Run because
  rc.1 drops `IDX_QRTZ_T_NFT_ST_MISFIRE`, so it provisioned a new `tables_sqlServer.sql`, and to cover
  rc.1's store changes: the paused-job-group probe every trigger store makes, and column-level schema
  validation, which all three nodes passed at startup.
- **4.1 cluster** — 890 / 591 / 444 / 354 / 296; a second after the kill.

4.0.0 is two `Quartz` commits after `97505ecce`, and neither is reached by the soak. `SelectJobForTrigger`
now also selects `IS_NONCONCURRENT` and `IS_UPDATE_DATA`, so a process without the job's class still reads
its flags (#3705); only rescheduling, editing and deleting a trigger reach it. `QuartzHostedService`'s stop
path changed; the fixture builds its nodes in containers of its own and never enters it. The figures stand
for the release.

**A runtime-added tenant (4.1).** 4.1 is the first release in which a scheduler can arrive after the
container is built. In the 4.1 run above, a third scheduler was added to node A's container through
[`ISchedulerRuntime.Add`](multi-tenancy.md), under its own `SCHED_NAME` in the same tables, with a
`[DisallowConcurrentExecution]` job every two seconds and an ordinary one every second. It was restarted
through `ISchedulerRuntime.Restart` with a thirty-second drain every three minutes, and removed and re-added
from the same recipe every seven: twelve rebuilds, thirteen generations.

- Its ordinary trigger had **1,796 scheduled fire times and fired each exactly once.** A rebuild gap is
  under a second, far inside the misfire threshold, so each generation caught up what it missed.
- Its serial job's peak observed concurrency was **1** over 898 firings across the thirteen generations;
  the trigger rows carry the block over a rebuild.
- No drain was abandoned, and every rebuild was firing again within 0.9 s against a budget of ten.
- It ended with nothing `ACQUIRED` or `BLOCKED` under either scheduler name, `QRTZ_FIRED_TRIGGERS` empty for
  both, and a 5 MB live heap behind 629–656 handles across all thirty samples.
- **A non-clustered scheduler's instance id is `NON_CLUSTERED` in every generation**, because the id
  generator is not called for an unshared store. To tell generations apart, use something else: the
  fixture stamps an ordinal into the scheduler's `SchedulerContext` as the recipe runs.

The harness is `ClusteredSoakTestBase` in `Quartz.Tests.Integration`: opt-in (`[Category("LongRunning")]`,
`QUARTZ_SOAK_MINUTES`), run before a tag, not in CI.

## Health checks and probes

The check in `Quartz` asserts that the scheduler can fire, that its job store answers a query, and, when
clustered, that this node is still checking in. With `StaleFiringTolerance` set, it also asserts that
nothing schedulable is badly overdue.

| Scheduler | Reports |
|---|---|
| Running, store responds | *healthy* |
| In standby | *degraded* |
| Shutting down or shut down, or the store threw | *unhealthy* |
| In `Created`, and the hosted service should have started it | *unhealthy* |
| In `Created` with `AutoStart = false`, started by the application | *degraded* |

The last row is the normal state for [an external leader election](how-tos/external-leader.md) and
[embedding Quartz in a library](how-tos/embedding-quartz-in-a-library.md). The check registers on the
standard `IHealthChecksBuilder` and needs nothing from ASP.NET Core, so it works on a `dotnet/runtime`
image.

<!-- snippet: sample_operations_readiness_probe -->
```csharp
// Tagged, so a readiness endpoint can select it while the liveness endpoint does not: a
// scheduler in standby, or one whose database is unreachable, should leave the rotation
// without the process being killed.
services.AddHealthChecks().AddQuartz(options => options.Tags.Add("ready"));
```
<!-- endSnippet -->

**It does not assert that anything fires, unless you ask.** An empty schedule, a paused group or a starved
thread pool is healthy.

- `QuartzHealthCheckOptions.StaleFiringTolerance` (`null`, so off, by default) changes that: a schedulable
  trigger overdue by more than that many of the store's misfire thresholds is *degraded*, twice as far is
  *unhealthy*, and the report names the trigger and when it was due. See
  [Saying that a scheduler has stopped firing](packages/hosted-services-integration.md#saying-that-a-scheduler-has-stopped-firing).
- That is about the queue, not a particular job. Also alert on a job you expect to see regularly, from the
  *count* of `quartz.job.execution.duration` — a histogram with no observations is the signal:

```promql
# no execution of the nightly close in the last 25 hours, on any node of the cluster
sum(increase(quartz_job_execution_duration_count{quartz_job_name="nightly-close"}[25h])) == 0
```

- Leave room in the window for jitter and a retry, and alert per job that matters: in aggregate, a busy
  fleet hides one job that stopped. Which attributes are high-cardinality and should be dropped in a view:
  [Observability](packages/opentelemetry-integration.md#metrics).
- When a job's *absence* is the incident, query the store too for a trigger whose `NextFireTimeUtc` is far
  in the past, or one in `Error`. `new TriggerQuery { State = TriggerState.Normal, NextFireTimeBefore = cutoff }`
  is the query the tolerance issues.
- `QuartzHealthCheckOptions.RequiredJobs`, or `RequireSuccessWithin` on the job, puts a job in the check itself: a
  required job that has not succeeded within its window is *degraded*, or *unhealthy* if you say so, and one that is
  failing or has a trigger in `Error` is *degraded*. It reads the execution history. See
  [Jobs that need attention](how-tos/job-outcomes.md#jobs-that-need-attention).
- On a node that [routes execution groups](tutorial/execution-groups.md#routing-which-node-serves-a-group),
  `QuartzHealthCheckOptions.UnservedExecutionGroupTolerance` (`3` by default) reports *degraded* when a
  schedulable trigger of a group this node does not serve is overdue by more than that many misfire
  thresholds, naming each group with a count and the oldest fire time: no live node is serving it. A node
  that routes nothing makes no query.

**Of the cluster, it reports only whether this node is checking in.** A node whose cluster manager is
wedged on the database can still fire and say `Running` while its peers recover its triggers. So a
**clustered** scheduler reports *degraded*, naming the node and how late it is, when its last check-in is
older than `QuartzHealthCheckOptions.ClusterCheckinTolerance` (`3` by default) times its own check-in
interval. `null` or `0` skips the query. For the state of peers, use the
[node listing](tutorial/advanced-enterprise-features.md).

From 4.10.1 it also reports *degraded* when the node has been running for that long and has no check-in row:

- it has never checked in, and [fires nothing until it does](#what-a-check-in-is); or
- it stopped checking in and a peer removed its row, which with the default intervals happens before the
  tolerance has passed. Before 4.10.1 such a node read as healthy once its row was gone.

**Degraded passes an HTTP probe by default.** ASP.NET Core maps `Degraded` to 200, like `Healthy`, so a
standby scheduler looks healthy to anything reading the status code.

- To take a standby node out of rotation, map `Degraded` to 503 in `HealthCheckOptions.ResultStatusCodes`.
- Under Aspire this interacts with `WithHttpHealthCheck`; [the Aspire how-to](how-tos/aspire.md) has the
  table, including that a worker project has no health endpoint to poll.
- `AddQuartzHealthChecks(options => options.StandbyStatus = HealthStatus.Unhealthy)` changes the verdict
  itself rather than its status code, so a probe reading the `HealthCheckService` directly sees it too. It
  covers standby only; a scheduler in `Created` because `AutoStart = false` still reports degraded.

What else to watch — the `Quartz` activity source, the `quartz` meter, and what the instruments cover —
is in [Observability](packages/opentelemetry-integration.md) and
[What to watch](../best-practices.md#what-to-watch).

## See also

- [Before you go live](production-checklist.md) — the decisions this page assumes, as a pre-deploy list
- [Upgrading a running deployment](migration-guide.md#upgrading-a-running-deployment) — the ordered
  sequence; the rolling upgrade here is its step four
- [Log Events](log-events.md) — every event id, its level and its message template
- [Clustering](tutorial/advanced-enterprise-features.md) — configuring a cluster
- [Troubleshooting](../troubleshooting.md) — symptoms and what to do about each
- [Best Practices](../best-practices.md) — the decisions this page assumes
- [Database Schema](db/) and [Schema Changes](../database/schema-changes.md) — what the tables hold and
  what each version added
- [`Quartz.Benchmark`](https://github.com/quartznet/quartznet/blob/main/src/Quartz.Benchmark/README.md) — the numbers above, with their method and caveats
- [Configuration Reference](configuration/reference.md#persistent-job-store) — every setting named here,
  with its default
