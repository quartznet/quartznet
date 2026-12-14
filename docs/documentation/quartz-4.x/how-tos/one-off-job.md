---

title: One-Off Job
---

# One-Off Job

To run a job once, now or at a chosen time, trigger a stored job on demand or schedule a job and trigger
built on the spot.

## A job registered ahead of time, triggered on demand

Register the job at startup:

<!-- snippet: sample_one_off_job_durable_registration -->
```csharp
builder.Services.AddQuartz(q =>
{
    q.AddJob<AnExampleJob>(j => j
        .WithIdentity("name", "group")
        .StoreDurably());
});
```
<!-- endSnippet -->

`StoreDurably()` keeps a job with no triggers in the store; otherwise it is deleted when it has none.

Trigger it from anywhere with the scheduler. `TriggerJob` fires it once, immediately, and leaves nothing
behind:

<!-- snippet: sample_one_off_job_trigger_now -->
```csharp
public async ValueTask RunNow(IScheduler scheduler, CancellationToken cancellationToken)
{
    await scheduler.TriggerJob(new JobKey("name", "group"), cancellationToken: cancellationToken);
}
```
<!-- endSnippet -->

A `JobDataMap` passed to it is merged over the job's data for this firing only:

<!-- snippet: sample_one_off_job_trigger_now_with_data -->
```csharp
public async ValueTask RunNow(IScheduler scheduler, string customer, CancellationToken cancellationToken)
{
    JobDataMap data = new() { { "CustomerId", customer } };
    await scheduler.TriggerJob(new JobKey("name", "group"), data, cancellationToken);
}
```
<!-- endSnippet -->

For a job not registered at startup, use `AddJob`:

<!-- snippet: sample_one_off_job_add_job -->
```csharp
IJobDetail job = JobBuilder.Create<AnExampleJob>()
    .WithIdentity("name", "group")
    .StoreDurably()
    .Build();

await scheduler.AddJob(job, new AddJobOptions { Replace = true }, cancellationToken);
```
<!-- endSnippet -->

* `Replace` allows re-registering a taken name; without it the call throws `ObjectAlreadyExistsException`.
* `StoreNonDurableWhileAwaitingScheduling` stores a *non*-durable job with no trigger, expecting one. Once a
  trigger arrives the job is ordinary, deleted when it has no triggers left.

## A job and a trigger built on the spot

<!-- snippet: sample_one_off_job_schedule_once -->
```csharp
public async ValueTask ScheduleOnce(IScheduler scheduler, CancellationToken cancellationToken)
{
    IJobDetail job = JobBuilder.Create<AnExampleJob>()
        .WithIdentity("name", "group")
        .Build();

    ITrigger trigger = TriggerBuilder.Create()
        .WithIdentity("name", "group")
        .StartAt(DateTimeOffset.UtcNow.AddMinutes(5))
        .Build();

    await scheduler.ScheduleJob(job, trigger, cancellationToken: cancellationToken);
}
```
<!-- endSnippet -->

No `StoreDurably()`: both are removed once the trigger has fired and has nothing left to do.

A trigger with no schedule fires once, at its start time; `StartNow()` means as soon as the scheduler gets to
it. A bare `.WithSimpleSchedule()` changes nothing, so add one only to configure it:

<!-- snippet: sample_one_off_job_misfire_instruction -->
```csharp
ITrigger trigger = TriggerBuilder.Create()
    .WithIdentity("name", "group")
    .StartNow()
    .WithSimpleSchedule(x => x
        .WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
    .Build();
```
<!-- endSnippet -->

::: tip Misfire behaviour
A one-shot trigger on the default `SmartPolicy` resolves to `FireNow`: a firing missed while the scheduler
was down runs when it returns. See [SimpleTriggers](../tutorial/simpletriggers.md#simpletrigger-misfire-instructions).
:::

## A payload and a time, in one call

For a job with [a typed input](../tutorial/job-data-map.md#a-typed-input-the-third-read-side), pass the job
type, the input and the time:

<!-- snippet: sample_one_off_job_typed_one_liner -->
```csharp
public sealed record SendInvoice(string CustomerId, decimal Amount);

public sealed class SendInvoiceJob : IJob<SendInvoice>
{
    public ValueTask Execute(IJobExecutionContext context, SendInvoice input, CancellationToken cancellationToken = default)
    {
        // input.CustomerId, input.Amount
        return default;
    }
}

public sealed class Invoicing
{
    public async ValueTask Remind(IScheduler scheduler, ILogger logger, SendInvoice invoice, CancellationToken cancellationToken)
    {
        ScheduledOneOffJob firing = await scheduler.ScheduleJob<SendInvoiceJob, SendInvoice>(
            invoice,
            TimeSpan.FromDays(7),
            // Named, so it can be replaced or cancelled; grouped by the thing it is about, so the
            // whole conversation can be cancelled at once. Replacing(name) is the preset for the
            // pair, because a firing with no name of its own has nothing to replace.
            OneOffJobOptions.Replacing($"invoice-{invoice.CustomerId}") with { Group = invoice.CustomerId },
            cancellationToken);

        // What was arranged: the trigger's key, and when the store says it will first fire.
        logger.LogInformation("Reminder {Trigger} scheduled for {At}", firing.TriggerKey, firing.FirstFireTimeUtc);

        // ... and to call it off:
        await scheduler.UnscheduleJob(firing.TriggerKey, cancellationToken);
    }
}
```
<!-- endSnippet -->

One overload takes a `DateTimeOffset`, the other a `TimeSpan` from now. Both return a `ScheduledOneOffJob`:

| Member | Meaning |
|---|---|
| `TriggerKey` | the stored firing; cancel it with this, or replace it by scheduling the same name again |
| `FirstFireTimeUtc` | when the store says it will fire; for a kept firing, when that one fires |
| `Outcome` | `Created`, `Replaced` or `Kept`; see [Scheduling the same name twice](#scheduling-the-same-name-twice) |

Read anything else with `GetTrigger`.

What is stored:

* **One durable job per job type** at `SchedulerConstants.ScheduledJobKey<TJob>()`, which is
  `(typeof(TJob).Name, SchedulerConstants.ScheduledJobGroup)`, plus one trigger per call, so there is no job
  churn however many firings are pending.
* The job is stored idempotently on the first call on a scheduler, then remembered: safe from several nodes
  at once, and one round trip instead of two from the second call.
* It stays after the last firing is cancelled: one row per job type.

`OneOffJobOptions` holds the `TriggerBuilder` settings: `Name` and `Group` (by default a generated
identifier, in a group named after the job type), `Description`, `Priority`, `ExecutionGroup`,
`MisfireInstruction`, and `OnConflict`. **The group is the correlation axis**: give one saga, tenant or
conversation one group to list, pause or unschedule its firings together.

## A stored typed job, run now

From 4.7. Pass `TriggerJob` the input instead of a `JobDataMap`. It fires a stored `IJob<TInput>` now and
returns the key of the trigger that fires it:

<!-- snippet: sample_one_off_job_trigger_now_typed -->
```csharp
public async ValueTask RunNow(IScheduler scheduler, ILogger logger, SendInvoice invoice, CancellationToken cancellationToken)
{
    // A durable SendInvoiceJob stored under this key, fired now with its input.
    TriggerKey firing = await scheduler.TriggerJob(new JobKey("send-invoice", "billing"), invoice, cancellationToken);

    // The manual run's trigger: ExecutionHistoryQuery.Trigger finds the run once it has ended.
    logger.LogInformation("Invoice run {Trigger} requested", firing);
}
```
<!-- endSnippet -->

* It is the firing `TriggerJob(jobKey)` makes: a one-shot trigger in the default group, recorded as manual,
  in the job's [execution group](../tutorial/execution-groups.md).
* The input is stored as `UsingInput` stores it, by the scheduler's `IJobInputSerializer`.
* Find the run with the key: `ExecutionHistoryQuery.Trigger` in the
  [history](job-outcomes.md#read-one-firing-s-outcome), or `FireInstanceQuery.TriggerName` while it runs.
* Trimmed or native AOT: declare the input type with `q.AddJsonTypeInfoResolver(…)`; see
  [Declare your own job-data and input types](trimming-and-native-aot.md#declare-your-own-job-data-and-input-types).
* Over `HttpScheduler`, pass a string. A structured input is refused before it is sent, because the wire
  carries it as a job data value. Serialize it to the JSON the host's serializer reads.
* `TriggerJob(jobKey, token)` fires the job with no input, as `TriggerJob(jobKey, cancellationToken: token)` does.

## Trigger it and wait for the outcome

From 4.9. `TriggerJobAndWait` fires a stored job now and waits for how its run ended. The timeout stops the
wait, never the job: a wait that runs out answers `Pending` with the key to ask again with.

<!-- snippet: sample_one_off_job_trigger_and_wait -->
```csharp
app.MapPost("/reports/{name}/run", async (string name, IScheduler scheduler, CancellationToken cancellationToken) =>
{
    // Fires the stored job now and waits up to 30 seconds. The timeout stops the wait, never the job.
    FiringResult result = await scheduler.TriggerJobAndWait(new JobKey(name, "reports"), TimeSpan.FromSeconds(30), cancellationToken);

    return result.Status switch
    {
        // Still running: hand back the key to ask again with.
        FiringWaitStatus.Pending => Results.Accepted($"/reports/runs/{result.TriggerKey.Name}"),
        FiringWaitStatus.Ended when result.Outcome == ExecutionOutcome.Succeeded => Results.Ok(result.Execution?.Summary),
        _ => Results.Problem(result.Execution?.ExceptionMessage ?? result.Message)
    };
});
```
<!-- endSnippet -->

`WaitForFiring` waits for a firing already triggered, by its trigger's key:

<!-- snippet: sample_one_off_job_wait_for_firing -->
```csharp
app.MapGet("/reports/runs/{run}", async (string run, IScheduler scheduler, CancellationToken cancellationToken) =>
{
    // TimeSpan.Zero looks once. A run that has ended is read from the execution history.
    FiringResult result = await scheduler.WaitForFiring(new TriggerKey(run), TimeSpan.Zero, cancellationToken);

    return result.Status == FiringWaitStatus.Pending
        ? Results.Accepted()
        : Results.Ok(new { result.Status, result.Outcome, result.Execution?.Summary });
});
```
<!-- endSnippet -->

Both answer a `FiringResult`:

| Member | Meaning |
|---|---|
| `TriggerKey` | the trigger that fires: the `MT_` one-off, or the key `WaitForFiring` was given |
| `Status` | `Ended`; `Pending`: the timeout ran out first; `Unknown`: the trigger is gone and nothing says how its firing ended |
| `Outcome` | how it ended: `Succeeded`, `Failed`, `Cancelled`, `Vetoed` or `NotExecuted` |
| `Execution` | the run's [history row](job-outcomes.md#read-one-firing-s-outcome), when the job ran |
| `Misfire` | the row of a veto, a misfire or an overlap skip |
| `Message` | why the job never ran, for `NotExecuted` |

* **What ends a wait:** the trigger's next final completion after the wait begins. For a trigger already gone,
  its newest final row in the history. A retried occurrence ends at its last attempt. A veto, and a job that
  could not be built, end it too.
* **`Outcome` is what the history records.** A job that reported `JobRunReport.Failed` without throwing is
  `Failed`, as one that threw is; its `Execution.ExceptionMessage` is `null` and its `Summary` says why.
* **In process** the completion answers the wait as the store commits it, so when it returns the one-off is gone.
* `TimeSpan.Zero` looks once, and `Timeout.InfiniteTimeSpan` has no limit. Both use the system clock. The
  token throws `OperationCanceledException` and leaves the job running.
* **A wait still open at shutdown** throws `SchedulerException` once running firings have had the shutdown's
  window to end.
* **`Unknown`**: the trigger was unscheduled or its job deleted, it ended before the wait began on a scheduler
  without an [execution history](job-outcomes.md), or retention trimmed its row.
* A scheduler of your own, not built by Quartz, is refused with `NotSupportedException`. A
  `DelegatingScheduler` over Quartz's is not.

### On a cluster

The firing may run on another node. The wait then reads the
[execution history in the database](../tutorial/job-stores.md#execution-history-in-the-database) and the
trigger's state, polling 200 ms apart at first and doubling to 5 s.

* Call `store.UseExecutionHistory()` on every node. A clustered scheduler without it refuses both calls with
  `NotSupportedException`, before anything is stored.
* A row [written behind](../tutorial/job-stores.md#write-behind) is waited for: a trigger seen gone is looked at
  again for 5 s plus twice `WriteBehindInterval`.
* Each waiting caller reads the database at most twice per poll.
* Over [`HttpScheduler`](../packages/http-client.md#history) the wait polls the host's history and trigger
  routes the same way.

### Naming the trigger's key

`TriggerJob(jobKey, data, triggerKey)` stores the firing under a key the caller names. A key still stored, waiting or
running, is refused with `ObjectAlreadyExistsException` and never re-keyed. A finished run's trigger is gone, so the
same key fires the job again: keep the work idempotent.

<!-- snippet: sample_one_off_job_trigger_named_key -->
```csharp
public async ValueTask<FiringResult> RunOnce(IScheduler scheduler, string requestId, CancellationToken cancellationToken)
{
    // The request's id is the trigger's key: a retry is refused while the first run is still stored.
    TriggerKey firing = new(requestId, "report-requests");
    try
    {
        await scheduler.TriggerJob(new JobKey("monthly", "reports"), data: null, firing, cancellationToken);
    }
    catch (ObjectAlreadyExistsException)
    {
        // The first attempt is still stored: wait for it rather than firing again.
    }

    return await scheduler.WaitForFiring(firing, TimeSpan.FromSeconds(30), cancellationToken);
}
```
<!-- endSnippet -->

## Who asked for the run

From 4.10. `TriggerJobOptions` names who asked for a manual run. The history row records it as `RequestedBy`,
and the dashboard shows it on History and the run's page.

<!-- snippet: sample_one_off_job_requested_by -->
```csharp
app.MapPost("/admin/jobs/{group}/{name}/run", async (string group, string name, HttpContext http, IScheduler scheduler, CancellationToken cancellationToken) =>
{
    // Who asked: the signed-in user here, or your own audit entry's id. Recorded on the run's history row.
    TriggerJobOptions options = new() { RequestedBy = http.User.Identity?.Name };
    await scheduler.TriggerJob(new JobKey(name, group), options, cancellationToken);
    return Results.Accepted();
});
```
<!-- endSnippet -->

The job reads it from its occurrence:

<!-- snippet: sample_one_off_job_requested_by_in_the_job -->
```csharp
public sealed class AuditedExportJob(ILogger<AuditedExportJob> logger) : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        FiringOccurrence occurrence = context.GetOccurrence();
        if (occurrence.Origin != FiringOrigin.Schedule)
        {
            // A manual run or a backfill: who asked for it, or null when nobody was named.
            logger.LogInformation("Export asked for by {RequestedBy}", occurrence.RequestedBy ?? "(nobody named)");
        }

        return default;
    }
}
```
<!-- endSnippet -->

A page listing the runs still queued reads them from the stored triggers:

<!-- snippet: sample_one_off_job_requested_by_queued -->
```csharp
public static async ValueTask<List<string>> Describe(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
{
    List<string> queued = [];
    foreach (ITrigger trigger in await scheduler.GetTriggersOfJob(jobKey, cancellationToken))
    {
        FiringOrigin origin = trigger.GetFiringOrigin();
        if (origin != FiringOrigin.Schedule)
        {
            // A manual run or a backfill slot not yet fired: who asked for it, or null when nobody was named.
            queued.Add($"{trigger.Key}: {origin}, asked for by {trigger.GetRequestedBy() ?? "(nobody named)"}");
        }
    }

    return queued;
}
```
<!-- endSnippet -->

| `TriggerJobOptions` | Meaning |
|---|---|
| `RequestedBy` | a user name, or your application's own audit entry id: opaque to Quartz, cut to 200 characters. Blank records nobody |
| `Data` | the firing's own job data, copied onto its trigger |
| `TriggerKey` | the key the trigger is stored under, refused when taken, as in [Naming the trigger's key](#naming-the-trigger-s-key); `null` for an `MT_` one |

* **Every way of asking takes it:** `TriggerJob(jobKey, options)`, `TriggerJob(jobKey, input, options)`,
  `TriggerJobAndWait(jobKey, options, timeout)` and `TriggerJobAndWait(jobKey, input, options, timeout)`.
  `default` options is `TriggerJob` with no data.
* **It rides on the trigger's own data**, under `QRTZ_REQUESTED_BY`, beside the manual mark: every store keeps it,
  and every retry and recovery of the run names the same requester. `MergedJobDataMap` shows it.
* **`FiringOccurrence.RequestedBy`** names it for a manual run and a backfill, and is `null` for a scheduled
  firing. It takes no part in the occurrence's equality: who asked is not which occurrence it is.
* **A stored trigger says the same before it fires**, from 4.11: `trigger.GetFiringOrigin()` and
  `trigger.GetRequestedBy()` answer what the firing's occurrence will. A trigger read through `HttpScheduler`
  carries its data, so they read the same there.
* **The HTTP API, MCP and the dashboard fill it in.** The HTTP API records the body's `requestedBy`, else the
  authenticated user; MCP its caller, as `<name> via MCP`; the dashboard its visitor. It is not job data, so a
  run that names a requester and carries no data stays at the `Operate` role.
* **A backfill records its own:** [`BackfillOptions.RequestedBy`](backfill.md#options).
* With the database history, run [`4.10/add_execution_requested_by_<db>.sql`](../../database/schema-changes.md#version-4-10).

## Scheduling the same name twice

`OnConflict` decides what a call does when a firing is already scheduled under its `Name`:

<!-- snippet: sample_one_off_job_on_conflict -->
```csharp
public async ValueTask SyncAccount(IScheduler scheduler, ILogger logger, string accountId, CancellationToken cancellationToken)
{
    // Idempotent enqueue: "make sure a sync is scheduled". A second call while one is pending
    // stores nothing and answers with the pending one.
    ScheduledOneOffJob sync = await scheduler.ScheduleJob<SendInvoiceJob, SendInvoice>(
        new SendInvoice(accountId, 0m),
        TimeSpan.FromMinutes(5),
        new OneOffJobOptions { Name = $"sync-{accountId}", OnConflict = TriggerConflict.Keep },
        cancellationToken);

    if (sync.Outcome == ScheduleOutcome.Kept)
    {
        logger.LogInformation("A sync was already pending, at {At}", sync.FirstFireTimeUtc);
    }
}
```
<!-- endSnippet -->

| `OnConflict` | A firing already pending under the name | Use it for |
|---|---|---|
| `Throw` (default) | the call throws `ObjectAlreadyExistsException` | a name that must be new |
| `Replace` | the new firing replaces it; `Outcome` is `Replaced` | **debounce**: only the last call fires |
| `Keep` | it stays, nothing is stored; `Outcome` is `Kept` | **idempotent enqueue**: "make sure this is scheduled" |
| `KeepEarlier` | whichever fires first stays | debounce with a deadline that only moves closer |

* **The store decides under its lock.** Two calls with one name at once store one firing; one is told
  `Created`, the other `Kept`.
* **Pending means a fire time ahead.** A paused firing is pending. A firing that has started running is
  not, so `Keep` stores a new one after it.
* `Replace = true` is the older spelling of `OnConflict = TriggerConflict.Replace`, and
  `OneOffJobOptions.Replacing(name)` sets `OnConflict`. `Replace = true` beside another `OnConflict`
  throws `ArgumentException`.
* A kept call raises no `JobScheduled`, because nothing was scheduled.
* "Unique for a period after the job ran" is not covered: a finished firing leaves nothing to conflict
  with.

::: warning A group default that a cancellation contract has to know about
`Group` defaults to the job type's name, not `TriggerKey.DefaultGroup`. Code cancelling with
`new TriggerKey(id)` targets the *default* group, so it silently finds nothing for firings scheduled here
without `Group = TriggerKey.DefaultGroup`. An integration moving to the one-liner under an existing
trigger-key contract must set the group its callers expect.
:::

For a per-tenant [execution limit](../tutorial/execution-groups.md#per-tenant-limits), name the tenant's
group at the call site: `new OneOffJobOptions { ExecutionGroup = $"tenant:{invoice.CustomerId}" }`.
`ExecutionGroup` is stored as written. A job type's `[ExecutionGroup]` applies when `ExecutionGroup` is not set, if it has no placeholders; with
placeholders the call throws `FormatException`, because a one-off trigger's job data is its input.

`RequestRecovery` describes the durable job, not the trigger: the job is marked `RequestsRecovery`, so a
firing cut short by a hard shutdown re-runs when the scheduler returns:

<!-- snippet: sample_one_off_job_request_recovery -->
```csharp
public async ValueTask Remind(IScheduler scheduler, SendInvoice invoice, CancellationToken cancellationToken)
{
    await scheduler.ScheduleJob<SendInvoiceJob, SendInvoice>(
        invoice,
        TimeSpan.FromDays(7),
        new OneOffJobOptions { RequestRecovery = true },
        cancellationToken);
}
```
<!-- endSnippet -->

The job is stored once per scheduler instance, so **the first call's value wins for the life of the
process**, like the job's description, durability and type.

## A schedule of your own on the same job

Point a recurring trigger of your own at `ScheduledJobKey<TJob>()`; do not add your own job to the reserved
group:

<!-- snippet: sample_one_off_job_scheduled_job_key -->
```csharp
public async ValueTask Nightly(IScheduler scheduler, CancellationToken cancellationToken)
{
    // A schedule of its own, pointed at the job the one-liner keeps rather than at a second job
    // built here: same job, same payload shape, one more trigger.
    ITrigger nightly = TriggerBuilder.Create<SendInvoiceJob>(scheduler.TimeProvider)
        .WithIdentity("nightly", "invoicing")
        .ForJob(SchedulerConstants.ScheduledJobKey<SendInvoiceJob>())
        .WithCronSchedule("0 0 2 * * ?")
        .UsingInput(new SendInvoice("all", 0m))
        .Build();

    await scheduler.ScheduleJob(nightly, cancellationToken: cancellationToken);
}
```
<!-- endSnippet -->

* `SchedulerConstants.ScheduledJobGroup` is reserved for the one-liner's jobs, but its job is meant to be
  pointed at.
* The key comes from the type, so it is known before anything is scheduled; the job appears on the first
  one-call overload.
* A store refuses a trigger whose job is missing. If your path can run first, store the job yourself with
  `AddJob` under the same key and `AddJobOptions.Replacing`, which is idempotent with the one-liner.

## A firing whose time is another firing's completion

The third overload takes the `TriggerKey` of an earlier firing instead of a time, and stores a
[continuation](job-continuations.md): held in `TriggerState.Awaiting`, never acquired, and released or
discarded by the first firing's outcome.

<!-- snippet: sample_one_off_job_continuation -->
```csharp
public sealed class InvoiceRun
{
    public async ValueTask Send(IScheduler scheduler, ImportRequest request, CancellationToken cancellationToken)
    {
        ScheduledOneOffJob import = await scheduler.ScheduleJob<DataImportJob, ImportRequest>(
            request,
            TimeSpan.FromMinutes(5),
            cancellationToken: cancellationToken);

        // The second firing's time is the first firing's completion, so the overload takes a
        // Continuation where the others take a DateTimeOffset or a TimeSpan.
        await scheduler.ScheduleJob<ReconcileJob, ImportRequest>(
            request,
            Continuation.After(import.TriggerKey, ContinuationCondition.OnSuccess),
            cancellationToken: cancellationToken);
    }
}
```
<!-- endSnippet -->

* `Continuation.After(parent)` waits for success; pass a
  [`ContinuationCondition`](job-continuations.md#declaring-one) for others, such as `OnAnyOutcome` for a
  cleanup.
* For a floor ("and never before nine"), build the trigger by hand with `StartAfter` and `StartAt`.

## Reading input written by an older schema

`IJob<TInput>` fails a firing whose input is missing. Midway through converting a 3.x job, the store still
holds triggers with the payload in flat `JobDataMap` keys and nothing under `QRTZ_JOB_INPUT`, so each would
throw. Keep the job an `IJob` while both shapes exist:

<!-- snippet: sample_one_off_job_try_get_input -->
```csharp
public sealed class SendInvoiceCompatJob : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        // A firing scheduled by 4.x carries the whole payload under one key. One scheduled before the
        // upgrade carries the flat keys the 3.x job wrote, and there is nothing to read there — which
        // is an answer here, where an IJob<SendInvoice> would have failed the firing instead.
        if (!context.TryGetInput(out SendInvoice? invoice) || invoice is null)
        {
            invoice = new SendInvoice(
                context.MergedJobDataMap.GetString("CustomerId")!,
                context.MergedJobDataMap.Get<decimal>("Amount"));
        }

        return Send(invoice, cancellationToken);
    }

    private static ValueTask Send(SendInvoice invoice, CancellationToken cancellationToken) => default;
}
```
<!-- endSnippet -->

`TryGetInput` returns `false` only when the key is absent; a present but unreadable value still throws.
Once the old triggers have drained, switch to `IJob<TInput>`.

## Calling off a whole correlation

<!-- snippet: sample_one_off_job_cancel_by_group -->
```csharp
public async ValueTask<int> CustomerWentAway(IScheduler scheduler, string customerId, CancellationToken cancellationToken)
{
    // Every firing scheduled under this customer's group goes in one call: the group the one-liner
    // put them in is the handle for calling all of them off, and nothing has to list the keys first.
    List<TriggerKey> calledOff = await scheduler.UnscheduleJobs(
        GroupMatcher<TriggerKey>.GroupEquals(customerId),
        cancellationToken);

    // The answer names what went, so "there was nothing left to cancel" is a count, not a guess.
    return calledOff.Count;
}
```
<!-- endSnippet -->

* `UnscheduleJobs(GroupMatcher<TriggerKey>)` removes every trigger in the matching groups and returns the
  removed keys (empty if none).
* The store resolves the group under the lock that empties it, so a firing another node added a moment
  earlier is removed too.
* `DeleteJobs(GroupMatcher<JobKey>)` does the same for jobs and their triggers. Do not use it to cancel a
  correlation: the one-liner's durable job is shared by every firing of its type.

::: warning A matcher is required
Both throw `ArgumentNullException` on a `null` matcher, unlike the pause and resume group forms, which read
it as the default group. A mistaken pause can be resumed; a delete cannot.
:::

## Scheduling over a firing that is already there

The `ScheduleJob` overloads taking `ScheduleJobOptions` replace an existing trigger in one call, inside the
store's lock:

```csharp
// Trigger only - the job it names is already stored.
await scheduler.ScheduleJob(trigger, new ScheduleJobOptions { Replace = true }, cancellationToken);

// Job and trigger together, in one store operation.
await scheduler.ScheduleJob(job, trigger, new ScheduleJobOptions { Replace = true }, cancellationToken);
```

* They replace `CheckExists` → `UnscheduleJob` → `ScheduleJob`: three round trips and a race with other
  nodes.
* `options` has no default here, or `scheduler.ScheduleJob(trigger)` would be ambiguous.
* A replaced trigger **keeps its previous fire time**, so `context.PreviousFireTimeUtc` survives the
  rewrite. Set `PreviousFireTimeUtc` on the new trigger to override it.

For the other conflict modes on a trigger you built yourself, use `ScheduleTrigger`:

<!-- snippet: sample_one_off_job_schedule_trigger_on_conflict -->
```csharp
public async ValueTask<ScheduleOutcome> ScheduleOnce(IScheduler scheduler, ITrigger trigger, CancellationToken cancellationToken)
{
    // Any trigger, not only the one-liner's: the store decides under its lock.
    ScheduleTriggerResult result = await scheduler.ScheduleTrigger(trigger, TriggerConflict.KeepEarlier, cancellationToken);

    // Created, Replaced or Kept; result.NextFireTimeUtc is when the stored trigger fires.
    return result.Outcome;
}
```
<!-- endSnippet -->

It takes the same four [`TriggerConflict`](#scheduling-the-same-name-twice) values and answers with the
outcome and the stored trigger's next fire time. Over HTTP it is `onConflict` on
[`…/triggers/schedule`](../packages/http-api.md).
