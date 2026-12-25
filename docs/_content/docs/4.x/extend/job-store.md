---
title: Write a job store
description: Keep jobs and triggers in a system of your own, or add behavior to a built-in store.
moved_from: [/how-tos/custom-job-store/]
---

You rarely need a whole store. Look here first:

| You want to | Do this |
|---|---|
| Add logging, metrics, rules or test failures | [Decorate a store](#decorate-a-store) |
| Use a relational database that Quartz has no support for | [Write a driver delegate](database.md) |
| Use your own transactions with the database store | [Enlist them](../stores/transactions.md) |
| Decide which database errors are worth a retry | Set `AdoJobStoreOptions.IsTransient` |
| Keep jobs in a document database, a key-value store or a service | [Implement `IJobStore`](#implement-ijobstore) |

## Decorate a store

Derive from `DelegatingJobStore` and override what you need. This one measures how long the store takes to find work:

<!-- snippet: sample_extend_job_store_decorator -->
```csharp
public sealed class MeteredJobStore(IJobStore inner, IMeterFactory meters)
    : DelegatingJobStore(inner)
{
    private readonly Histogram<double> duration = meters
        .Create("MyApp.Quartz")
        .CreateHistogram<double>("myapp.quartz.acquire.duration", "s");

    public override async ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            return await InnerJobStore.AcquireNextTriggersAndFireDue(
                request, cancellationToken);
        }
        finally
        {
            duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_extend_job_store_register_decorator -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseJobStore(services => new MeteredJobStore(
    ActivatorUtilities.CreateInstance<RAMJobStore>(services),
    services.GetRequiredService<IMeterFactory>())));
```
<!-- endSnippet -->

`InnerJobStore` is the store you wrap. The built-in database stores are internal, so you can wrap only `RAMJobStore` or a store of your own this way.

:::caution[AcquireNextTriggersAndFireDue is not forwarded]
All members go to the inner store, except this one. It calls your own `AcquireNextTriggers`, so an override of that always works, but every round then costs a second step in the store. Forward it yourself, as the sample does, to keep the single step.
:::

### Narrow what a server picks up {#narrow}

The request is a record. Change it before you pass it on, for example to keep heavy reports away during maintenance:

<!-- snippet: sample_extend_job_store_exclude -->
```csharp
public sealed class MaintenanceJobStore(IJobStore inner, IMaintenanceWindow window)
    : DelegatingJobStore(inner)
{
    // "Namespace.TypeName, AssemblyName", as the store keeps it
    private static readonly string reports = new JobType(typeof(ReportingJob)).FullName;

    public override ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
        TriggerAcquisitionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (window.IsOpen)
        {
            request = request with
            {
                ExcludedJobTypeNames = [.. request.ExcludedJobTypeNames ?? [], reports]
            };
        }

        return InnerJobStore.AcquireNextTriggersAndFireDue(request, cancellationToken);
    }
}
```
<!-- endSnippet -->

- **The rule is asked every round**, so it can change while the app runs.
- **Use `JobType.FullName`.** `Type.FullName` lacks the assembly and never matches. The comparison is exact, so rows that an older Quartz wrote in another spelling do not match either.
- **At most 1000 types** can be excluded.
- **`MaxCount` may only go down.** A higher number makes the store pick up triggers and give them back.

## Implement IJobStore {#implement-ijobstore}

Register the store *instead of* `UseInMemoryStore` or `UsePersistentStore`. The first one wins:

<!-- snippet: sample_extend_job_store_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseJobStore<DocumentJobStore, DocumentStoreOptions>(
    options => options.Collection = "schedules"));
```
<!-- endSnippet -->

The container creates it, once for each scheduler. In the constructor, ask for what you need:

| Type | For |
|---|---|
| `IOptions<DocumentStoreOptions>` | The settings from `UseJobStore`. In a trimmed app, the class needs a public constructor without parameters |
| `ISchedulerSignaler` | Telling the scheduler [what happened](#signal) |
| `TimeProvider` | The time. Never read the clock yourself |
| `ITypeLoader` | Turning a stored type name into a type |

The members without a default implementation are required. The defaults of the others work, and the next sections say which are worth replacing.

## Start and stop {#lifecycle}

| Member | Called |
|---|---|
| `Initialize` | Once, before the plugins. Gives you the name of the scheduler and the id of this server |
| `SchedulerStarted` | On the first start. Again on the next start if it threw |
| `SchedulerPaused` | On standby, and when a shutdown begins |
| `SchedulerResumed` | On a start after standby |
| `Shutdown` | Once, always |

- **Keep the instance id with each run**, so that you can tell which server runs what.
- **If `SchedulerStarted` throws, release what it set up**, such as a timer (4.10.1 and later).
- **Pass its token on.** A shutdown cancels it and waits for the method to return.

## The path of a run {#firing}

```mermaid
flowchart LR
    accTitle: The calls to a job store for one run
    A[AcquireNextTriggersAndFireDue] -->|due now| R[The job runs]
    A -->|due soon| F[TriggersFired]
    A -->|given back| L[ReleaseAcquiredTrigger]
    F --> R
    R --> C[FiringComplete]
```

1. **`AcquireNextTriggersAndFireDue`** reserves the next triggers for this server. The default calls `AcquireNextTriggers` and returns all of them as `Pending`. Replace it if you can reserve and fire in one step: return the fired ones in `Due` and `Fired`, in the same order.
2. **`TriggersFired`** is called for the pending ones when their time has come. Return one result for each trigger, *in the same order*. Use `TriggerFiredResult.NotFired` if it should no longer run, and `Failed(exception)` if you could not process it.
3. **`FiringComplete`** is called at the end, even if the job never ran. Here you release the other triggers of a job with `[DisallowConcurrentExecution]`. The default calls `TriggeredJobComplete`, which does not learn how the job ended. If you support [continuations](../triggers/continuations.md), replace it.

After `TriggersFired`, never call `ReleaseAcquiredTrigger`. It is only for triggers that did not fire.

`AcquireNextTriggers` must respect the whole request:

| Property | Rule |
|---|---|
| `NoLaterThan`, `TimeWindow` | Return no trigger that is due later than both together |
| `MaxCount` | Return no more than this |
| `ExecutionLimits` | Respect [the limits](../jobs/execution-groups.md) of each group. Limits for the cluster arrive as configured: subtract what the cluster already runs |
| `ExcludedJobTypeNames` | Skip these jobs before you count |
| `ServedExecutionGroups`, `RefusedExecutionGroups` | Return only, or never, triggers of these groups (4.6 and later) |

If acquiring fails again and again, the scheduler asks `GetAcquireRetryDelay` how long to wait. Return 20 milliseconds to 10 minutes.

## Report the state of a trigger {#state}

Store a `StoredTriggerState`, and let Quartz turn it into the state that users see:

<!-- snippet: sample_extend_job_store_state -->
```csharp
TriggerState state = TriggerStateResolver.Resolve(stored, isExecuting);
```
<!-- endSnippet -->

If several apply, the first of these is reported: `None`, `Error`, `Paused`, `Awaiting`, `Executing`, `Blocked`, `Complete`, `Normal`. `None` means that the trigger does not exist. To store the state as text, use `StoredTriggerStates.ToStoredValue` and `FromStoredValue`.

## Tell the scheduler what happened {#signal}

Call `ISchedulerSignaler` when:

- a trigger misfired, was skipped, went to the `Error` state or will never fire again
- you deleted a job because its last trigger is gone
- the schedule changed, so the scheduler must look again: `SignalSchedulingChange`
- something failed in the background: `NotifySchedulerListenersError`

Do it after you have released your locks. Otherwise a listener that calls the scheduler can block your store.

## Answer queries {#queries}

- **Sort by group, then by name**, comparing characters by value (`StringComparer.Ordinal`). For runs, the fire instance id comes third.
- **`HasMore` must be exact.** Read one row more than `Take`.
- **Fill `TotalCount` only when asked.** With `Take = 0`, return only the count.
- **Do not load job data for a list.**
- **`FireInstance.JobKey` is `null`** while a trigger is only reserved.
- **`QueryClusterNodes` returns this server first**, and marks only this one with `IsCurrentNode`. A store without a cluster returns only this one, as `Alive` and without check-in times. A cluster also lists its dead servers, and decides about them as its failover does.

## Create jobs and triggers again {#rebuild}

Build jobs with `JobBuilder`. Create triggers with the classes in `Quartz.Impl.Triggers`, such as `CronTriggerImpl`. A [trigger class of your own](trigger-type.md) needs a serializer.

## Members worth replacing {#optional}

The defaults are correct, but slower or with gaps:

| Member | The default | Since |
|---|---|---|
| `PauseJobs`, `ResumeTriggers`, `DeleteJobs` and others for many keys | One call for each key | 4.0 |
| `StoreTrigger` with a `TriggerConflict` | Looks, then stores. Another server can act in between | 4.3 |
| `SupportsStoringPaused` | `false`: stores the trigger, then pauses it. It can run in between | 4.4 |
| `PauseTriggerWith`, `GetTriggerPause` and the others with `PauseDetails` or `PauseInfo` | Pauses, but drops the [reason](../triggers/pause.md) | 4.3 |
| `ReplaceTriggerWith` | Replaces, then pauses again. It can run in between, and the pause gets a new date | 4.11 |
| `UpdateFireInstanceProgress` | Drops the [progress](../jobs/progress.md) of jobs | 4.3 |
| `RequestInterrupt`, `GetInterruptRequests` | Cannot stop a job on another server | 4.6 |

- **Paused triggers:** if you return `true` for `SupportsStoringPaused`, store the trigger, its paused state and the reason in one operation.
- **Interrupts:** `RequestInterrupt` is called only if `Clustered` is `true`. The scheduler does not ask a store of your own for `GetInterruptRequests`. To stop jobs on another server, you must deliver the request yourself.

`Clustered` and `SupportsPersistence` state facts about your store. They are not settings.

## Test it {#test}

- Run a real scheduler on your store and check the results through `IScheduler`. Only this tests the order of the calls.
- Test sorting, `HasMore` and `Take = 0` on the store alone.
- Wrap your store in a `DelegatingJobStore` that throws, to test failures.

[Test jobs and schedules](../jobs/testing.md) shows how to control the time.

## Next

- [Support another database](database.md)
- [Choose a job store](../stores/index.md)
- [Extension points](index.md)
