---
title: 'Rescheduling Jobs'
---

# Rescheduling Jobs

Three operations get called rescheduling. Pick the wrong one and a trigger loses its fire history, or a
priority change resets the next fire time.

| You want to | Use | Fire times |
|---|---|---|
| Change **when** the job runs | `RescheduleJob` | recomputed from the new trigger |
| Change the trigger's **metadata** | `UpdateTriggerDetails` | preserved |
| Retry **this firing** | `JobExecutionException { RefireImmediately = true }` | untouched |

## Changing the schedule: RescheduleJob

`RescheduleJob` deletes the old trigger and stores the new one, which must name the same job:

<!-- snippet: sample_rescheduling_replace_trigger -->
```csharp
ITrigger replacement = TriggerBuilder.Create()
    .WithIdentity("nightly", "reports")
    .ForJob(new JobKey("build-report", "reports"))
    .WithCronSchedule("0 30 2 * * ?")
    .Build();

DateTimeOffset? firstFire = await scheduler.RescheduleJob(
    new TriggerKey("nightly", "reports"),
    replacement,
    cancellationToken);
```
<!-- endSnippet -->

* A different `WithIdentity` renames the trigger.
* The new trigger must carry a job key; the old one is gone before it is stored.
* It returns the first fire time, or **`null` if the old trigger was not found**, in which case nothing is
  stored. To handle a missing trigger:

<!-- snippet: sample_rescheduling_missing_trigger -->
```csharp
DateTimeOffset? next = await scheduler.RescheduleJob(key, replacement, cancellationToken);
if (next is null)
{
    // the old trigger was gone; store the new one on its own terms
    await scheduler.ScheduleJob(replacement, cancellationToken: cancellationToken);
}
```
<!-- endSnippet -->

Everything derived from the old trigger resets: `PreviousFireTimeUtc` is empty, a `SimpleTrigger`'s repeat
count starts over, and a pending retry is dropped. The replacement takes the state its groups give it, so a
trigger paused on its own is resumed unless the call [keeps the pause](#keeping-a-pause). A process start keeps
most of it: see [What a start keeps](#what-a-start-keeps).

A firing already running is not touched: it completes as the old trigger, and in a persistent store its
fired-trigger record stays until then, so a job that requested recovery is still recovered if the node dies.
This matters because `AddJob` and `AddTrigger` registrations are re-applied as a reschedule on every process
start, before the scheduler starts and recovery runs. Unscheduling, by contrast, removes its executions'
records, and nothing is recovered.

In a cluster, a node may hold the old trigger acquired for its next fire time. The reschedule cancels that
acquisition (4.8): the node does not fire its copy of the old trigger, and the replacement fires on the next
acquisition of any node. A `ScheduleJob` or `ScheduleTrigger` that replaces a stored trigger does the same.
The old trigger never fires after `RescheduleJob` returns, and is never written back.

### Keeping a pause

From 4.11, `RescheduleJobWith` takes `RescheduleJobOptions`. `KeepPause` keeps the pause of the trigger it
replaces:

<!-- snippet: sample_rescheduling_keep_pause -->
```csharp
// A paused trigger stays paused, with its reason, who asked and when; one that is not paused is
// rescheduled as RescheduleJob reschedules it.
DateTimeOffset? firstFire = await scheduler.RescheduleJobWith(
    new TriggerKey("nightly", "reports"),
    replacement,
    RescheduleJobOptions.KeepingPause,
    cancellationToken);
```
<!-- endSnippet -->

`Paused`, `PauseReason` and `PauseRequestedBy` store the replacement paused with a record of its own, and win
over `KeepPause`:

<!-- snippet: sample_rescheduling_store_paused -->
```csharp
// Paused with a record of its own, whatever the trigger it replaces was.
await scheduler.RescheduleJobWith(
    new TriggerKey("nightly", "reports"),
    replacement,
    new RescheduleJobOptions { PauseReason = "new schedule under review", PauseRequestedBy = "alice" },
    cancellationToken);
```
<!-- endSnippet -->

| The trigger replaced | With `KeepPause` | With `Paused` or a text |
|---|---|---|
| Paused, on its own or through its group | Paused, with the record `GetTriggerPause` answered: reason, who asked and when | Paused, with the call's record |
| Not paused: normal, blocked, in error or complete | As `RescheduleJob` stores it | Paused, with the call's record |

* **The store decides in the replace**, under its lock. A pause or resume made while the call runs is not lost,
  and the replacement is never acquirable unpaused.
* A replacement whose job is running is paused-blocked. A continuation waits for its parent: `KeepPause` leaves it
  awaiting, and `Paused` is refused.
* A trigger paused only through its group stays paused under its own key either way. Renamed into a group that
  is not paused, it is paused on its own.
* `Paused` announces `TriggerPaused` to scheduler listeners. A kept pause is not announced again.
* Default options are `RescheduleJob`.
* A scheduler or a store written against an earlier 4.x keeps the pause in three calls: read it, reschedule,
  pause again. A due trigger can fire in between, and the pause is dated anew. `HttpScheduler` does the same
  for a host older than 4.11.

## What a start keeps

With `OverwriteExistingData` on, the default, every start re-applies each `AddTrigger` and `ScheduleJob`
registration, and each scheduling file, over the trigger the store holds, unless the trigger is
[kept](#keeping-what-an-operator-changed). The trigger keeps what it has done:

| State | Kept |
|---|---|
| `PreviousFireTimeUtc` | Always (4.6) |
| `TimesTriggered` of a simple, daily time interval, calendar interval or recurrence trigger | While the schedule is unchanged (4.7) |
| A pending retry: `RetryAttempt` and its fire time | While the schedule is unchanged (4.7) |
| A pause on the trigger itself, with its reason | Always (4.7) |
| The whole row, its state and an acquisition of it included | While the registration describes the stored trigger exactly (4.8) |

* The schedule is what the trigger's schedule builder sets: the interval and repeat count, the cron
  expression or recurrence rule, the time zone, and so on. Start and end times are not part of it, and
  neither is a zone the registration does not name: that one comes from
  [`DefaultTimeZone`](../tutorial/more-about-triggers.md#the-scheduler-s-default-time-zone) when stored.
* A changed schedule, or another kind of trigger, starts fresh: the count starts over and a pending retry is
  dropped. Its pause is kept.
* A trigger in a paused group stays paused, as any trigger stored into the group does.
* `ScheduleTriggerRelativeToReplacedTrigger` still decides the next fire time. A pending retry wins over it.
* A trigger that has finished is no longer in the store, so a start schedules it from the beginning.
* "Exactly" is every field the registration sets, the fire times and the count included. With
  `ScheduleTriggerRelativeToReplacedTrigger` on, an unchanged registration works out the stored fire times
  again, and the start leaves the row as it is: another node's acquisition of the trigger stays valid. With
  it off, the start time is the start's own, so the trigger is stored afresh. A trigger in `ERROR` is always
  stored afresh, which is how a redeploy that fixes its job brings it back.
* The start reads the stored trigger before it replaces it. When another node fires the trigger in between,
  the replace finds it moved and the start reads it again (4.8), so a fire time that ran is never put back.
  A trigger that fires between the read and the replace eight times in a row is left as stored, with warning
  `5038`; the start goes on, and the registration applies at the next start.

## Keeping what an operator changed

From 4.11, `SchedulingOptions.ExistingTriggers = ExistingTriggerHandling.Keep` leaves a declared trigger the
store holds as it is, and declared jobs are still replaced. A trigger is the code's until its first start and
the operator's after it, so a schedule changed in the dashboard survives a redeploy.

<!-- snippet: sample_rescheduling_keep_existing_triggers -->
```csharp
services.AddQuartz(q =>
{
    q.UsePersistentStore(store => store.UseSqlServer(connectionString));

    q.AddJob<ImportJob>(job => job.WithIdentity("import", "imports"));

    // Created at the first start, the operator's from then on.
    q.AddTrigger(trigger => trigger
        .WithIdentity("import-hourly", "imports")
        .ForJob("import", "imports")
        .WithCronSchedule("0 0 * * * ?"));

    // Stored over at every start, whatever the scheduler says.
    q.AddTrigger(trigger => trigger
        .WithIdentity("import-audit", "imports")
        .ForJob("import", "imports")
        .WithCronSchedule("0 0 3 * * ?")
        .WithExistingTriggerHandling(ExistingTriggerHandling.Replace));
});

// Declared jobs are still replaced at every start; a declared trigger already stored is kept as it is.
services.Configure<QuartzOptions>(options => options.Scheduling.ExistingTriggers = ExistingTriggerHandling.Keep);
```
<!-- endSnippet -->

| `ExistingTriggerHandling` | A declared trigger the store holds |
|---|---|
| `Default` | As `OverwriteExistingData` and `IgnoreDuplicates` say, as for its job: replaced, passed over or refused |
| `Replace` | Stored over at every start, keeping [what a start keeps](#what-a-start-keeps) |
| `Keep` | Left as it is: schedule, state, pause, data, calendar and the job it fires |

* **Set it on every node.** A node started without `Keep`, or on a version before 4.11, stores the declarations
  over the operators' edits at its start, as every start did before.
* **Jobs are not affected.** `OverwriteExistingData` and `IgnoreDuplicates` still decide for jobs, so `Keep`
  alone replaces each declared job's type, durability, flags and data at every start. A job type that gains
  `[DisallowConcurrentExecution]`, or a job that gains `RequireSuccessWithin`, reaches the stored job, and its
  kept triggers fire it.
* **One trigger can say otherwise**, in either direction: `WithExistingTriggerHandling(…)` in `AddTrigger` or
  `ScheduleJob`, or `ExistingTriggerHandling` on a `Quartz:Schedule` trigger. `Default` takes the scheduler's
  answer, and so does a `[CronTrigger]` or `[SimpleTrigger]` trigger.
* **A missing trigger is created**: a trigger added to the code, and one an operator deleted. To remove a
  trigger for good, remove its declaration.
* **A trigger no declaration names is not touched.** Own its group with
  [`PruneUndeclaredInGroups`](#removing-what-the-code-no-longer-declares) to delete it.
* **A trigger keeps its stored job.** A kept trigger whose declaration names another job is warned of with
  `5039`. A replaced one keeps its stored job too, with `5029`.
* **A non-durable job declared without a trigger is refused**, whatever triggers the store holds for it.
  Declare a job whose triggers are the operator's durable: deleting its last trigger deletes a non-durable job.
* **The dashboard** shows no [declared at start-up](../packages/dashboard.md#a-trigger-declared-at-start-up)
  warning for a kept trigger.
* **Scheduling files are not affected.** An XML or JSON file's own processing directives decide for what it
  declares.
* The in-memory store keeps nothing across starts, so every declared trigger is created at each start.

In `appsettings.json`, `Quartz:Scheduling:ExistingTriggers` takes `Default`, `Replace` or `Keep`, in any case,
and so does a `Quartz:Schedule` trigger's `ExistingTriggerHandling`. The flat key is
`quartz.scheduler.existingTriggers`. An undefined value is refused at start-up.

```json
{
  "Quartz": {
    "Scheduling": {
      "ExistingTriggers": "Keep"
    },
    "Schedule": {
      "Triggers": [
        {
          "Name": "import-audit",
          "Group": "imports",
          "JobName": "import",
          "JobGroup": "imports",
          "Cron": { "Expression": "0 0 3 * * ?" },
          "ExistingTriggerHandling": "Replace"
        }
      ]
    }
  }
}
```

## Removing what the code no longer declares

A start stores what the declarations name and deletes nothing, so a job or trigger renamed or removed in
code keeps firing from a persistent store. From 4.9, `SchedulingOptions.PruneUndeclaredInGroups` lists the
groups the declarations own. At the first start, a stored job or trigger there that no declaration names is
deleted:

<!-- snippet: sample_rescheduling_prune_undeclared -->
```csharp
services.AddQuartz(q =>
{
    q.UsePersistentStore(store => store.UseSqlServer(connectionString));

    q.AddJob<ImportJob>(job => job.WithIdentity("import", "imports"));
    q.AddTrigger(trigger => trigger
        .WithIdentity("import-hourly", "imports")
        .ForJob("import", "imports")
        .WithCronSchedule("0 0 * * * ?"));
});

// "imports" is the declarations' own: at the first start, a stored job or trigger there that none
// of them names is deleted.
services.Configure<QuartzOptions>(options => options.Scheduling.PruneUndeclaredInGroups.Add("imports"));
```
<!-- endSnippet -->

In `appsettings.json`, `Quartz:Scheduling:PruneUndeclaredInGroups` is an array; the flat key
`quartz.scheduler.pruneUndeclaredInGroups` is comma-separated.

```json
{
  "Quartz": {
    "Scheduling": {
      "PruneUndeclaredInGroups": [ "imports" ]
    }
  }
}
```

Deleted at the first start, unless a declaration names it:

* a stored job in an owned group, with all its triggers;
* a stored trigger in an owned group, whatever its job's group;
* a trigger of a declared job in an owned group, whatever the trigger's group.

Kept, whatever group it is in:

* a pending manual firing (`TriggerJob`);
* a pending one-off of `ScheduleJob<TJob, TInput>`;
* the scheduler's own triggers: recovery, fail-over, `RunAtStartup`, backfills.

* **Declarations** are the `AddJob`, `AddTrigger` and `ScheduleJob` registrations, `AddDeclaredJobs`, the
  `Quartz:Schedule` section, and every job and trigger an XML or JSON scheduling file loads at start-up. A
  key `IgnoreDuplicates` passed over and a trigger
  [switched off](../tutorial/declaring-jobs-with-attributes.md#switching-one-trigger-off) with `-` count,
  and a declared trigger declares its job.
* **A persistent store, the first `Start` only.** It runs after the plugins have started and before the
  scheduler fires anything, so a stale trigger that is due never fires on that node. `Start` after `Standby`
  prunes nothing, and the in-memory store never does.
* **Each deletion is a warning**: event `4034` for a job, whose triggers go with it, and `4035` for a
  trigger. Scheduler listeners hear `JobDeleted` and `JobUnscheduled`, as from any delete. The execution
  history keeps its rows.
* **A failure is logged and the start goes on**: event `4036`, an error. A scheduling file that is listed
  and not found, does not load, or is not read because its plugin failed to start is one: what it declares
  is not known, so nothing is pruned at that start. To remove what a file declares, take the file out of
  `Files`.
* **A running firing is not waited for.** It completes against the deleted trigger, as after any
  `DeleteJob`.
* **Refused at start-up**: a blank name, `*`, `RECOVERING_JOBS`, `FAILED_OVER_JOBS`, `QRTZ_SCHEDULED`,
  `QRTZ_STARTUP` and any group starting `backfill:`.

::: warning One version at a time
Pruning belongs to a deploy that runs one version. During a rolling deploy, a node starting with older
declarations stores again what they name, and the next start of a newer node removes it. Each removal is
logged. Nodes that declare different content by design, such as two roles, must own different groups, or
each prunes the other's at every start.
:::

An operator's job in an owned group is deleted at the next start. Before turning the option on, list what
the owned groups hold and compare it with the code:

<!-- snippet: sample_rescheduling_prune_check -->
```csharp
// What "imports" holds now. A key here that no declaration names is deleted at the first start
// with the option on, and so is a trigger in another group that fires a declared job of "imports".
List<JobKey> jobs = await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("imports"), cancellationToken);
List<TriggerKey> triggers = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.GroupEquals("imports"), cancellationToken);
```
<!-- endSnippet -->

## Changing metadata in place: UpdateTriggerDetails

`UpdateTriggerDetails` patches a stored trigger; fire times and state are kept (paused stays paused, due in
ten minutes stays due in ten minutes):

<!-- snippet: sample_rescheduling_update_details -->
```csharp
bool applied = await scheduler.UpdateTriggerDetails(
    new TriggerKey("nightly", "reports"),
    new TriggerDetailsUpdate()
        .WithPriority(10)
        .WithDescription("moved up ahead of the invoice run"),
    cancellationToken);
```
<!-- endSnippet -->

`TriggerDetailsUpdate` is a **patch**: only properties you set change. `WithCalendarName(null)` removes the
calendar; not calling `WithCalendarName` keeps it.

| Method | Changes |
|---|---|
| `WithDescription(string?)` | the description |
| `WithPriority(int)` | acquisition priority |
| `WithJobDataMap(JobDataMap)` | the trigger's job data map, wholesale |
| `WithCalendarName(string?)` | the associated calendar; `null` or blank disassociates |
| `WithMisfireInstruction(…)` | the misfire policy — five family-typed overloads |
| `WithMisfireInstructionCode(int)` | the same, as a raw code |
| `WithExecutionGroup(string?)` | the execution group; `null` removes it from every group |
| `WithPreferredNode(PreferredNode)` | the cluster node pin |

* Returns `true` if the trigger was found and updated, `false` if the key names nothing.
* A new misfire instruction applies the next time the trigger is late.
* A new execution group applies from the next acquisition cycle; a running job keeps counting against the
  group it was acquired under.

### Misfire instructions are validated against the trigger's family

The same code means different policies per family (`1` is `FireNow` on a simple trigger, `FireOnceNow` on a
cron trigger). The typed overloads carry the family, and the store rejects a mismatch:

<!-- snippet: sample_rescheduling_typed_misfire_instruction -->
```csharp
// fine — the key resolves to a cron trigger
await scheduler.UpdateTriggerDetails(cronKey, new TriggerDetailsUpdate()
    .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing));

// rejected — the key resolves to a cron trigger, not a simple one
await scheduler.UpdateTriggerDetails(cronKey, new TriggerDetailsUpdate()
    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow));
```
<!-- endSnippet -->

`WithMisfireInstructionCode(int)`, for a bare number from the wire, configuration or
`ITrigger.MisfireInstructionCode`, skips the check. Prefer the typed overloads.

::: warning Changed in 4.x
All five schedule builders spell this `WithMisfireInstruction`. `WithMisfireHandlingInstruction…` and the
`MisfireInstruction.*` constant class are gone. The typed enums (`SimpleTriggerMisfireInstruction`,
`CronTriggerMisfireInstruction`, and the three others) are the public vocabulary.
:::

## Choosing between them

* The **schedule** changed (cron expression, interval, end date): `RescheduleJob`. A schedule cannot be
  edited in place; it is the trigger.
* Anything in the table above: `UpdateTriggerDetails`, one statement, no fire-time change, no rebuilt
  trigger.

Reading, rebuilding `GetJobBuilder`-style and storing back is a `RescheduleJob` and resets the same state.

## Retrying inside the job

A job can ask to run again immediately after a transient failure:

<!-- snippet: sample_rescheduling_refire -->
```csharp
public sealed class ImportJob(IImportService importer) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await importer.Run(cancellationToken);
        }
        catch (TransientImportException ex) when (context.RefireCount < 3)
        {
            throw new JobExecutionException(ex) { RefireImmediately = true };
        }
    }
}
```
<!-- endSnippet -->

`RefireImmediately` re-runs the same firing at once, on the same thread-pool slot. Guard on
`context.RefireCount`, or a job that always fails becomes a hot loop.

For failures not worth retrying:

* `UnscheduleFiringTrigger = true` removes the trigger that fired
* `UnscheduleAllTriggers = true` removes every trigger of the job

<!-- snippet: sample_rescheduling_unschedule_all_triggers -->
```csharp
throw new JobExecutionException($"account {id} no longer exists")
{
    UnscheduleAllTriggers = true,
};
```
<!-- endSnippet -->

::: warning Changed in 4.x
`JobExecutionException` has four constructors — `()`, `(Exception)`, `(string)` and
`(string, Exception)` — and the three flags are **init-only properties** rather than constructor
parameters. The 3.x `new JobExecutionException(msg, cause, refireImmediately)` shapes are gone;
write `new JobExecutionException(ex) { RefireImmediately = true }`.
:::

### Backoff without holding a thread

An in-job retry loop (`Task.Delay`, Polly, a sleeping `while`) holds a pool slot through the backoff: three
jobs backing off for a minute on a pool of ten take a third of the scheduler. If the retry can wait, schedule
a one-off trigger and return:

<!-- snippet: sample_rescheduling_retry_trigger -->
```csharp
public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
{
    try
    {
        await importer.Run(cancellationToken);
    }
    catch (TransientImportException) when (context.RefireCount == 0)
    {
        ITrigger retry = TriggerBuilder.Create()
            .WithIdentity($"{context.Trigger.Key.Name}-retry-{context.FireInstanceId}", "retries")
            .ForJob(context.JobDetail.Key)
            .StartAt(DateTimeOffset.UtcNow.AddMinutes(5))
            .Build();

        await context.Scheduler.ScheduleJob(retry, cancellationToken: cancellationToken);
    }
}
```
<!-- endSnippet -->

* Name each retry trigger uniquely (the fire instance id is a good suffix). A fixed name makes the second
  retry throw `ObjectAlreadyExistsException` inside the job.
* The store removes a fired one-off trigger with no next fire time, and a non-durable job with it, so
  retries do not pile up.

## Recovering triggers that failed

A trigger whose job failed in a way the scheduler could not handle goes to `TriggerState.Error` and stops.
Query for them, looping over pages:

<!-- snippet: sample_rescheduling_reset_error_state -->
```csharp
TriggerQuery broken = new() { State = TriggerState.Error, Take = 250 };

while (true)
{
    PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(broken, cancellationToken);
    if (page.Items.Count == 0)
    {
        break;
    }

    List<TriggerKey> keys = page.Items.Select(h => h.Key).ToList();
    List<TriggerKey> reset = await scheduler.ResetTriggersFromErrorState(keys, cancellationToken);
    logger.LogInformation("Reset {Count} triggers", reset.Count);

    if (!page.HasMore)
    {
        break;
    }
}
```
<!-- endSnippet -->

* `ResetTriggerFromErrorState(key)` returns `true` only if the trigger exists *and* was in error; `false`
  otherwise, the same missing-key rule as `PauseTrigger`, `ResumeTrigger` and `UnscheduleJob`.
* `ResetTriggersFromErrorState(keys)` resets the set in one pass (one lock and transaction on the ADO store)
  and returns the keys it reset, in the given order; others are simply absent.
* A reset raises no scheduler-listener event and signals nothing; the next acquisition cycle picks it up.
* The trigger returns to `Normal`, or `Paused` if its group is paused.

::: tip
Reset is not a fix. Fix the cause first (most often a job type that no longer resolves), or the trigger
returns to error on its next fire.
:::

## See also

* [Job Template](job-template.md) — the job skeleton these snippets fit into
* [Querying Jobs and Triggers](../tutorial/querying-jobs-and-triggers.md) — paging, filters and the counting idiom
* [More About Triggers](../tutorial/more-about-triggers.md) — misfire instructions in full
