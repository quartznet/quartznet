---
title: 'A Job Store of Your Own'
---

# A Job Store of Your Own

`IJobStore` holds scheduling data. Quartz ships an in-memory store and an ADO.NET store; implement the public
interface to keep the data elsewhere (a document database, a key-value store, a service).

| You want to | Do this |
|---|---|
| Add behaviour around an existing store — logging, metrics, tenant routing, fault injection | derive from `DelegatingJobStore` |
| Support a **relational** database Quartz does not ship a dialect for | write an [`IDriverDelegate`](dialect-delegate.md), not a store |
| Keep scheduling data somewhere that is not a relational database | implement `IJobStore` directly |
| Manage transactions differently from either shipped ADO.NET store | implement `IJobStore` directly — see [The ADO.NET store is not a base class](#the-ado-net-store-is-not-a-base-class) |

## Decorating a store

`DelegatingJobStore` forwards every operation to another store; every member is `virtual`:

<!-- snippet: sample_custom_job_store_decorator -->
```csharp
public sealed class MetricsJobStore(IJobStore inner, IMeterFactory meters) : DelegatingJobStore(inner)
{
    private readonly Histogram<double> acquireDuration = meters
        .Create("App.Quartz")
        .CreateHistogram<double>("app.quartz.acquire.duration", "s");

    public override async ValueTask<List<IOperableTrigger>> AcquireNextTriggers(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            return await base.AcquireNextTriggers(request, cancellationToken);
        }
        finally
        {
            acquireDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_custom_job_store_registering_a_decorator -->
```csharp
q.UseJobStore(sp => new MetricsJobStore(
    ActivatorUtilities.CreateInstance<RAMJobStore>(sp),
    sp.GetRequiredService<IMeterFactory>()));
```
<!-- endSnippet -->

`protected IJobStore InnerJobStore` reaches the real store through any number of layers. A store that keeps
data somewhere new implements `IJobStore` instead.

::: tip
The shipped stores cannot be derived from: `RAMJobStore` is sealed and the ADO.NET stores are internal.
`RAMJobStore` mutates several indexes under one lock in a fixed order and notifies after releasing it, which
no override could preserve. Wrap it instead.
:::

### Forward `AcquireNextTriggersAndFireDue` to keep firing on acquisition

The scheduler calls `AcquireNextTriggersAndFireDue`. The shipped stores fire the triggers already due in the
operation that acquires them; on a persistent store that saves a transaction a round.
`DelegatingJobStore` does not forward it: it answers through its own `AcquireNextTriggers` and fires
nothing, so an override of `AcquireNextTriggers` or `TriggersFired` still sees every trigger. The decorator
keeps working, at two transactions a round. Forward the call to keep the saving:

<!-- snippet: sample_custom_job_store_fire_on_acquire -->
```csharp
public sealed class RoundCountingJobStore(IJobStore inner) : DelegatingJobStore(inner)
{
    private long rounds;

    public long Rounds => Interlocked.Read(ref rounds);

    // The member the scheduler calls. Forwarded, the inner store fires what is already due in the
    // transaction that acquires it. Left to DelegatingJobStore, it fires nothing, and the scheduler
    // fires every trigger in a second transaction.
    public override ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref rounds);
        return InnerJobStore.AcquireNextTriggersAndFireDue(request, cancellationToken);
    }
}
```
<!-- endSnippet -->

A decorator that rewrites the request forwards it rewritten, as `BudgetedJobStore` in
[Narrowing what a node picks up](#narrowing-what-a-node-picks-up) does.

## Registering a store

All four overloads register a singleton, keyed by scheduler name for a named scheduler:

<!-- A listing of the four overloads rather than code, so it is written out here rather than
     compiled. -->

```csharp
q.UseJobStore<MyStore>();                          // container-constructed
q.UseJobStore<MyStore, MyStoreOptions>(o => …);    // plus its own options type
q.UseJobStore(existingInstance);                   // one you built
q.UseJobStore(sp => new MyStore(…));               // a factory, e.g. for a decorator
```

The generic forms construct the store with `ActivatorUtilities` from a *scheduler-scoped* view of the
container, so it behaves the same under a named scheduler. Take what you need:

<!-- An illustration of the constructor rather than a whole store, so it is written out here
     rather than compiled: the class as shown does not implement `IJobStore`. -->

```csharp
public sealed class DocumentJobStore(
    ISchedulerSignaler signaler,
    ITypeLoader typeLoader,
    TimeProvider timeProvider,
    IObjectSerializer serializer,
    IOptions<MyStoreOptions> options,
    ILogger<DocumentJobStore> logger) : IJobStore
{
    // ...
}
```

::: warning
Registration is `TryAdd`, so **first wins**. `UseInMemoryStore()` and `UsePersistentStore(…)` also register
a store: call `UseJobStore<MyStore>()` instead of them, not after.

A `TOptions` resolved through `IOptions<TOptions>` must keep its public parameterless constructor when the
application is trimmed.
:::

## Initialize and identity

<!-- A signature listing rather than code, so it is written out here rather than compiled. -->

```csharp
ValueTask Initialize(SchedulerIdentity identity, CancellationToken cancellationToken = default);
```

Called once, after the scheduler is built and before plugins initialize. The constructor supplies the type
loader, signaler and time provider; `Initialize` supplies the identity, which is settled only after the
graph is built, and is where to verify a schema, open a connection or start a background scan.

`SchedulerIdentity` carries `SchedulerName` and `InstanceId`, both required. **Record the instance id against
the firings this node owns**, so `QueryFireInstances` can say which node runs what.

## Starting, resuming and shutting down

| Member | Called |
|---|---|
| `SchedulerStarted(ct)` | On the scheduler's first start, until it returns. **Again after it threw**, by the next start |
| `SchedulerPaused(ct)` | When the scheduler stops firing: `Standby`, and the start of `Shutdown` |
| `SchedulerResumed(ct)` | On a start after `Standby`. Never instead of a `SchedulerStarted` that has not returned |
| `Shutdown(ct)` | Once, whatever came before it, a `SchedulerStarted` that threw included |

* **A `SchedulerStarted` that throws releases what it set up**: a loop, a timer, a registration. The next start
  calls it again, and must find nothing to duplicate or orphan (4.10.1).
* **Work that committed may be remembered and skipped.** The persistent store does not run a recovery again
  that committed before its start failed: the scheduler has fired nothing since.
* **A shutdown waits for it.** It cancels its token and waits for it to return, within the shutdown's own
  token. Honour the token in any wait. A call that outlasts that finds `Shutdown` called beside it, and stops
  what it started.
* A store with nothing to set up, as `RAMJobStore`, has nothing to do.

## The contract that is easy to get wrong

### The fire cycle

Once per acquisition batch, in order:

1. **`AcquireNextTriggersAndFireDue(TriggerAcquisitionRequest request, ct)`** — the scheduler's call. The
   default interface member calls `AcquireNextTriggers` and returns everything in `Pending`, so a store need
   not implement it. One that does fires the triggers already due as `TriggersFired` would, in
   `TriggerAcquisitionResult.Due` and `Fired`, index-aligned, and returns the rest in `Pending`.
2. **`AcquireNextTriggers(TriggerAcquisitionRequest request, ct)`** — reserve triggers. Never return one
   firing later than `request.NoLaterThan`, or more than `request.MaxCount`.
3. **`TriggersFired(triggers, ct)`** — called for the `Pending` triggers once they are due. **Return a list
   the same length as the input, index-aligned**; the caller reads `results[i]` against `triggers[i]`. Use
   `TriggerFiredResult.NotFired` for a trigger that should not fire after all and
   `TriggerFiredResult.Failed(exception)` for one that could not be processed.
4. **`TriggeredJobComplete(trigger, jobDetail, instruction, ct)`** — the firing is over. This releases a
   `[DisallowConcurrentExecution]` job's siblings, and is called even when the job never ran.
   `ReleaseAcquiredTrigger` is only for a trigger acquired and never fired.

`TimeSpan GetAcquireRetryDelay(int failureCount)` is called after repeated `AcquireNextTriggers` failures.
Return between 20 milliseconds and 10 minutes.

### Trigger state

Every store stores `StoredTriggerState` (nine members) and reports `TriggerState` through one function, so
stores agree:

<!-- snippet: sample_custom_job_store_trigger_state_resolver -->
```csharp
TriggerState reported = TriggerStateResolver.Resolve(stored, isExecuting);
```
<!-- endSnippet -->

* Precedence: **`None > Error > Paused > Executing > Blocked > Complete > Normal`**. Paused and error win
  because an operator must act on them; executing beats blocked to tell the running trigger from siblings
  gated behind it.
* An unrecognised stored value reads as `Waiting`, reported as `Normal`.
* A missing trigger reads as `Deleted`, reported as `TriggerState.None`.
* `StoredTriggerStates.ToStoredValue()` / `FromStoredValue()` map to and from the persisted strings.

### Queries

The six paged `Query…` members are abstract:

* **Order by group, then name, ordinal.** Fire instances add fire instance id as a third key, since one
  trigger can have several in flight.
* **`HasMore` is exact.** Read one row past `Take`.
* **`TotalCount` only when asked.** `Take = 0` with `IncludeTotalCount = true` skips the row query.

`QueryFireInstances` covers the cluster if firings are stored durably, otherwise this process.
`FireInstance.JobKey` is `null` while a firing is only `Acquired`.

### Cluster nodes

`QueryClusterNodes(ct)` returns `ClusterNode`s, unpaged:

* **The current node is always first, and the only one with `IsCurrentNode = true`**, whether or not the
  store has a record of it. The rest follow by instance id, ordinal.
* **A store without membership returns only that node**, `ClusterNodeState.Alive`, with `LastCheckInUtc` and
  `CheckInInterval` `null`, so callers need not check `Clustered` first.
* A store with membership lists every recorded node, including dead ones not yet swept, and decides
  `State` with **the same predicate as its failover pass**. `Overdue` is a missed check-in; `Failed` is
  when the store takes over the node's work.

### Interrupt requests

From 4.6, two default interface members carry an interrupt asked of a firing another node runs:

| Member | The scheduler calls it | Default |
|---|---|---|
| `ValueTask<bool> RequestInterrupt(fireInstanceId)` | From `Interrupt` and `InterruptFireInstance` when `Clustered` is `true`, for each executing firing it did not interrupt itself. Answer `true` when the request was recorded | `false` |
| `ValueTask<List<string>> GetInterruptRequests()` | To find this node's firings that carry a request, which it then interrupts | an empty list |

* Record the request on the firing's own record, so it goes when the firing completes.
* Answer only executing firings, and only this node's from `GetInterruptRequests`.
* In 4.6 the scheduler reads `GetInterruptRequests` only after a check-in of the ADO.NET store. A store of
  your own is not asked, so a request it records is not delivered by the scheduler.
* From 4.9 the scheduler skips that read while it runs no firing.
* From 4.7, `QueryFireInstances` can set `FireInstance.InterruptRequestedUtc` on a firing that carries a request,
  so the dashboard and the HTTP API show it pending. Left `null`, nothing is shown.
* `DelegatingJobStore` forwards both.

### Bulk members

Key-set members such as `PauseJobs(keys)`, `ResumeTriggers(keys)` and `DeleteJobs(keys)` default to looping
the single-key member (one lock or round trip per key). Override those your store can do in one pass.

### Storing a trigger paused

From 4.4, `AddTriggerOptions` and `ScheduleJobOptions` carry `Paused`, `PauseReason` and `PauseRequestedBy`.

| `bool SupportsStoringPaused` | What the scheduler does |
|---|---|
| `false`, the default | Hands the store `Replace` alone, then pauses each trigger with `PauseTriggerWith`. A due trigger can fire in between |
| `true` | Hands the store the options; the store stores each trigger paused |

To answer `true`, store each trigger paused in the same operation as the rest of `AddTrigger` or `ScheduleJobs`:

* Paused-blocked while a `[DisallowConcurrentExecution]` job of it is running.
* With its record, cut and stamped as `PauseTriggerWith` writes one. Over a replaced trigger, it replaces the old
  record.
* A continuation stays awaiting; the scheduler refuses one before it reaches the store.

`DelegatingJobStore` answers what its inner store answers.

### Replacing a trigger, keeping its pause

From 4.11, `ReplaceTriggerWith(key, trigger, RescheduleJobOptions)` is what `RescheduleJobWith` calls, and what
a start re-applies a declared trigger through, keeping its pause. The scheduler calls `ReplaceTrigger` for options
that ask for nothing.

| Your store | What happens |
|---|---|
| Does not override it, the default | Reads `GetTriggerState` and `GetTriggerPause`, calls `ReplaceTrigger`, then pauses the replacement with `PauseTriggerWith`. The replacement can be acquired in between, and the pause is dated anew |
| Overrides it | Decides the pause in the same operation as the replace |

To override it, decide from the trigger being replaced, under the lock the replace holds:

* `Paused` or a text: store the replacement paused with that record, stamped as `PauseTriggerWith` stamps one.
* `KeepPause`, when the trigger replaced is paused: store the replacement paused with the record `GetTriggerPause`
  answers for it, its time included.
* Otherwise, what `ReplaceTrigger` does. Paused-blocked while the job runs; a continuation stays awaiting.

`DelegatingJobStore` forwards it. A store that wraps another without deriving from `DelegatingJobStore` forwards
it too, or every start keeps a paused trigger's pause in three calls.

### Two properties that are answers, not settings

`bool Clustered` and `bool SupportsPersistence` are read-only: they describe what the store *is*. A store
that cannot cluster returns `false`.

## Narrowing what a node picks up

`TriggerAcquisitionRequest` is a record, so a `DelegatingJobStore` can rewrite it with `with`, for example to
take at most five triggers at a time:

<!-- snippet: sample_custom_job_store_acquisition_budget -->
```csharp
public sealed class BudgetedJobStore(IJobStore inner, int nodeBudget) : DelegatingJobStore(inner)
{
    public override ValueTask<List<IOperableTrigger>> AcquireNextTriggers(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        return base.AcquireNextTriggers(Narrow(request), cancellationToken);
    }

    // The same request, rewritten the same way, so the inner store still fires what is due on acquisition.
    public override ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        return InnerJobStore.AcquireNextTriggersAndFireDue(Narrow(request), cancellationToken);
    }

    private TriggerAcquisitionRequest Narrow(TriggerAcquisitionRequest request)
    {
        return request with { MaxCount = Math.Min(request.MaxCount, nodeBudget) };
    }
}
```
<!-- endSnippet -->

::: warning The MaxCount rule
**Lower** `MaxCount`, never raise it. Lock-free or locked acquisition is chosen from the original request,
so a raised count is caught only afterwards and the surplus released and retried: a silent performance
cost, not corruption.
:::

The decorator runs on every acquisition attempt, so time-based rules (like the maintenance window below)
take effect without a restart.

### Excluding job types from acquisition

Set `ExcludedJobTypeNames` to decline whole job types. **Every shipped store honours it** before rows count
against `MaxCount`: the ADO.NET store in SQL, `RAMJobStore` by skipping candidates.

<!-- snippet: sample_custom_job_store_excluded_job_types -->
```csharp
public sealed class MaintenanceWindowJobStore(IJobStore inner, IMaintenanceWindow window)
    : DelegatingJobStore(inner)
{
    // JobType.FullName is the spelling the store persists - "Namespace.TypeName, AssemblyName".
    // Type.FullName carries no assembly name and would never match a stored row.
    private static readonly string reportingJobTypeName = new JobType(typeof(ReportingJob)).FullName;

    public override ValueTask<List<IOperableTrigger>> AcquireNextTriggers(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        // Asked again on every acquisition, so a window that opens between two of them takes effect on
        // the next one without restarting anything.
        if (!window.IsOpen)
        {
            return base.AcquireNextTriggers(request, cancellationToken);
        }

        return base.AcquireNextTriggers(
            request with { ExcludedJobTypeNames = [reportingJobTypeName] },
            cancellationToken);
    }
}
```
<!-- endSnippet -->

* **Use `JobType.FullName`** (`Namespace.TypeName, AssemblyName`), the string in
  `TriggerAcquireResult.JobTypeName` and `JOB_CLASS_NAME`. `Type.FullName` lacks the assembly and never
  matches.
* **Matching is exact**, with no prefix or wildcard. In SQL it follows the `JOB_CLASS_NAME` collation; in
  memory it is ordinal.
* Rows written by Quartz 2.x or 3.x may use an older spelling, which is never rewritten and will not match.
* At most 1000 non-blank entries (Oracle's `IN` list limit), checked when the request is built.

## The ADO.NET store is not a base class

`AdoJobStoreBase`, `LocalTransactionJobStore` and `ExternalTransactionJobStore` are internal.
`quartz.jobStore.type` still names them, so configuration files need no change. In code, `UsePersistentStore()`
builds the local-transaction store and `store.UseAmbientTransactions()` inside its callback the other.

Deriving never worked well: each `protected` member below the two abstract ones is the connection-taking twin
of a public member (`AddJob(conn, …)` beside `AddJob(job, …)`); the public one locks and the twin does the
work, so overriding one changes half an operation.

| What you were overriding for | What to do |
|---|---|
| Narrowing acquisition | `DelegatingJobStore`, rewriting the request — see [Narrowing what a node picks up](#narrowing-what-a-node-picks-up) |
| Logging, metrics, tenant routing, fault injection | `DelegatingJobStore` — see [Decorating a store](#decorating-a-store) |
| A relational database Quartz ships no dialect for | [A Driver Delegate for a New Database](dialect-delegate.md) |
| Classifying one more of your driver's failures as retryable | `AdoJobStoreOptions.IsTransient` — see [What counts as transient](../operations.md#what-counts-as-transient) |
| A different transaction model from either shipped store | implement `IJobStore`; if the shipped stores nearly fit, [open an issue](https://github.com/quartznet/quartznet/issues) |

## Rebuilding jobs and triggers

A store that reads data back reconstructs `IJobDetail` and `IOperableTrigger`:

* **Jobs go through `JobBuilder`**, the only supported path (`JobDetailImpl` is internal), as in the ADO
  store.
* **Triggers can be constructed directly.** `Quartz.Impl.Triggers.*TriggerImpl` and the abstract
  `TriggerBase` are public, and all five are subclassable. Pair a subclassed trigger with a serializer
  derived from its public, unsealed built-in serializer; `BuiltInTriggerSerializerDerivationTest` guards
  both, in both JSON packages. See [Persisting a Custom Trigger Type](trigger-persistence-delegate.md).

## Testing one

* **Behaviour**: run a real scheduler over your store with `UseJobStore<MyStore>()` and assert through
  `IScheduler`; only this exercises the fire cycle's ordering.
* **The contract**: ordering, `HasMore` and the `Take = 0` count are testable on the store alone.
* **Fault handling**: wrap *your* store in a `DelegatingJobStore` to make one member fail.

See [Testing](../tutorial/testing.md).

## See also

* [Job Stores](../tutorial/job-stores.md) — the shipped stores and what they guarantee
* [A Driver Delegate for a New Database](dialect-delegate.md) — the right seam for a relational database
* [Querying Jobs and Triggers](../tutorial/querying-jobs-and-triggers.md) — the query contract, from the caller's side
