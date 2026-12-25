---
title: Run a job once
description: Run a job now or later with its own input, then cancel, replace or wait for the run.
moved_from: [/how-tos/one-off-job/]
---

Write a job with a typed input:

<!-- snippet: sample_jobs_run_once_job -->
```csharp
public sealed record Reminder(string InvoiceId, string CustomerId);

public sealed class SendReminder(IInvoices invoices) : IJob<Reminder>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        Reminder input,
        CancellationToken cancellationToken = default)
    {
        return invoices.Remind(input.InvoiceId, input.CustomerId, cancellationToken);
    }
}
```
<!-- endSnippet -->

Then hand the input and a time to the scheduler. This plans a reminder in seven days and cancels it when the invoice is paid:

<!-- snippet: sample_jobs_run_once_schedule -->
```csharp
public sealed class Invoicing(IScheduler scheduler)
{
    public async ValueTask InvoiceSent(Reminder reminder, CancellationToken cancellationToken)
    {
        await scheduler.ScheduleJob<SendReminder, Reminder>(
            reminder,
            TimeSpan.FromDays(7),
            new OneOffJobOptions
            {
                Name = $"reminder-{reminder.InvoiceId}",
                Group = $"customer-{reminder.CustomerId}"
            },
            cancellationToken);
    }

    public async ValueTask InvoicePaid(Reminder reminder, CancellationToken cancellationToken)
    {
        await scheduler.UnscheduleJob(
            new TriggerKey(
                $"reminder-{reminder.InvoiceId}",
                $"customer-{reminder.CustomerId}"),
            cancellationToken);
    }
}
```
<!-- endSnippet -->

The time is a `TimeSpan` from now or a `DateTimeOffset`. Use `TimeSpan.Zero` to run the job at once. You do not register the job first.

:::caution[Runs that must survive a restart]
The in-memory store forgets planned runs when the app stops. Use a [database store](../stores/database.md) for anything later than now.
:::

## Options

All members of [](api:Quartz.OneOffJobOptions) are optional:

| Option | Default | What it sets |
|---|---|---|
| `Name` | A new id | The name of the run, to cancel or replace it |
| `Group` | The name of the job class | What the run belongs to: a customer, an order |
| `OnConflict` | `Throw` | What to do when [the name is taken](#avoid-duplicates) (4.3 and later) |
| `Priority` | `5` | Who goes first when all workers are busy |
| `ExecutionGroup` | The job's | The [group whose limit](execution-groups.md) applies |
| `MisfireInstruction` | Run as soon as possible | What to do when the time was missed |
| `RequestRecovery` | `false` | Run again [after a crash](idempotency.md#recovery) |
| `Description` | None | A text for people |

The call returns the `TriggerKey` of the run and its `FirstFireTimeUtc`.

:::caution[RequestRecovery belongs to the job]
All runs of a job class share one stored job. The first call after the app starts decides `RequestRecovery` for all of them, so pass the same value everywhere.
:::

## Cancel runs {#cancel}

`UnscheduleJob` cancels one run by its key, as shown above. It returns `false` if there was nothing to cancel. Pass the group as well: without it, the key means the group `DEFAULT`, where these runs are not.

To cancel everything for one customer, cancel the group:

<!-- snippet: sample_jobs_run_once_cancel_group -->
```csharp
List<TriggerKey> canceled = await scheduler.UnscheduleJobs(
    GroupMatcher<TriggerKey>.GroupEquals($"customer-{customerId}"),
    cancellationToken);
```
<!-- endSnippet -->

This does not stop a run that has started. See [Stop a running job](stop.md).

:::caution
Do not use `DeleteJob` to cancel a run. It deletes the shared job and with it the planned runs of every customer.
:::

## Avoid duplicates

`OnConflict` says what happens when a run with the same name is waiting:

<!-- snippet: sample_jobs_run_once_conflict -->
```csharp
ScheduledOneOffJob scheduled = await scheduler.ScheduleJob<SendReminder, Reminder>(
    reminder,
    TimeSpan.FromMinutes(5),
    new OneOffJobOptions
    {
        Name = $"reminder-{reminder.InvoiceId}",
        OnConflict = TriggerConflict.Keep
    },
    cancellationToken);

if (scheduled.Outcome == ScheduleOutcome.Kept)
{
    logger.LogInformation("Already planned for {At}", scheduled.FirstFireTimeUtc);
}
```
<!-- endSnippet -->

| Value | Effect | Use it to |
|---|---|---|
| `Throw` | `ObjectAlreadyExistsException` | Find mistakes |
| `Keep` | The waiting run stays | Make sure that a run is planned |
| `Replace` | The new run takes its place | Wait until changes have settled |
| `KeepEarlier` | The earlier of the two stays | The same, with a deadline |

The store decides, so this is safe when two servers call at the same time. A run that has started no longer counts as waiting, and a finished one leaves nothing behind.

## Run one job after another

Pass a `Continuation` instead of a time. The second job runs when the first has succeeded:

<!-- snippet: sample_jobs_run_once_after -->
```csharp
ScheduledOneOffJob first = await scheduler.ScheduleJob<SendReminder, Reminder>(
    reminder,
    TimeSpan.FromMinutes(5),
    cancellationToken: cancellationToken);

await scheduler.ScheduleJob<CloseReminder, Reminder>(
    reminder,
    Continuation.After(first.TriggerKey),
    cancellationToken: cancellationToken);
```
<!-- endSnippet -->

[Continuations](../triggers/continuations.md) covers failures, cleanup and longer chains.

## Run a stored job now

`TriggerJob` runs a job that is already stored, beside its normal schedule:

<!-- snippet: sample_jobs_run_once_trigger -->
```csharp
// a stored job, with its own data
await scheduler.TriggerJob(new JobKey("rebuild-search-index"), cancellationToken);

// a stored IJob<Reminder>, with an input for this run
TriggerKey run = await scheduler.TriggerJob(
    new JobKey("send-reminder"),
    reminder,
    cancellationToken);
```
<!-- endSnippet -->

- The job must be stored: it has a trigger, or it is [durable](index.md#durable). If not, the call throws `JobPersistenceException`.
- To pass named values instead of an input, pass a `JobDataMap`. They win over the job's own values.
- The two calls above need 4.7. Before that, name the token: `cancellationToken: token`.

`TriggerJob` returns when the run is stored, not when it has finished.

### Record who asked

Set `RequestedBy` (4.10 and later). The [execution history](../operations/history.md) and the dashboard show it:

<!-- snippet: sample_jobs_run_once_requested_by -->
```csharp
app.MapPost("/admin/jobs/{name}/run", async (
    string name,
    HttpContext http,
    IScheduler scheduler,
    CancellationToken cancellationToken) =>
{
    await scheduler.TriggerJob(
        new JobKey(name),
        new TriggerJobOptions { RequestedBy = http.User.Identity?.Name },
        cancellationToken);
});
```
<!-- endSnippet -->

The job reads it from `context.GetOccurrence().RequestedBy`, and other code from the trigger with `trigger.GetRequestedBy()` (4.11 and later). A text over 200 characters is cut. To keep it in a database history, run the [4.10 scripts](../upgrade/schema/4x-releases.md).

### Accept a request only once

Use the id of the request as the key of the run (4.10 and later):

<!-- snippet: sample_jobs_run_once_named_key -->
```csharp
TriggerKey run = new(requestId, "report-requests");
try
{
    await scheduler.TriggerJob(
        new JobKey("monthly", "reports"),
        new TriggerJobOptions { TriggerKey = run },
        cancellationToken);
}
catch (ObjectAlreadyExistsException)
{
    // the first request is still waiting or running
}
```
<!-- endSnippet -->

This protects only while the first run is stored. Once it has finished, the same key starts the job again.

## Wait for the result {#wait}

`TriggerJobAndWait` runs a stored job and waits for its end (4.9 and later). The timeout ends the wait, not the job:

<!-- snippet: sample_jobs_run_once_wait -->
```csharp
app.MapPost("/reports/{name}/run", async (
    string name,
    IScheduler scheduler,
    CancellationToken cancellationToken) =>
{
    FiringResult result = await scheduler.TriggerJobAndWait(
        new JobKey(name, "reports"),
        TimeSpan.FromSeconds(30),
        cancellationToken);

    return result switch
    {
        { Status: FiringWaitStatus.Pending } =>
            Results.Accepted($"/reports/runs/{result.TriggerKey.Name}"),
        { Outcome: ExecutionOutcome.Succeeded } => Results.Ok(),
        _ => Results.Problem(result.Execution?.ExceptionMessage ?? result.Message)
    };
});

app.MapGet("/reports/runs/{run}", async (
    string run,
    IScheduler scheduler,
    CancellationToken cancellationToken) =>
{
    // a wait of zero looks once
    FiringResult result = await scheduler.WaitForFiring(
        new TriggerKey(run),
        TimeSpan.Zero,
        cancellationToken);

    return Results.Ok(new { result.Status, result.Outcome });
});
```
<!-- endSnippet -->

| `Status` | Meaning |
|---|---|
| `Ended` | `Outcome` says how: `Succeeded`, `Failed`, `Cancelled`, `Vetoed` or `NotExecuted` |
| `Pending` | The timeout came first. Ask again with `WaitForFiring` |
| `Unknown` | The run is gone, and no history says how it ended |

- A run that is retried ends with its last attempt.
- `Execution` holds the history row of the run, if there is one.
- To look up runs that have already ended, turn on the [execution history](../operations/history.md).
- In a cluster, turn on `store.UseExecutionHistory()` on every server. Without it, both methods throw `NotSupportedException`.

## Run a job at each start {#startup}

`RunAtStartup` runs a job once whenever the scheduler starts, beside its normal schedule (4.4 and later):

<!-- snippet: sample_jobs_run_once_startup -->
```csharp
builder.AddQuartz(q =>
{
    q.ScheduleJob<IndexSamples.RebuildSearchIndex>(
        trigger => trigger
            .WithIdentity("rebuild-search-index-nightly")
            .WithCronSchedule("0 0 3 * * ?"),
        job => job.WithIdentity("rebuild-search-index"));

    q.RunAtStartup(new JobKey("rebuild-search-index"));
});
```
<!-- endSnippet -->

- In a cluster, it runs once for each server that starts.
- Leaving standby is not a start.
- The job must be stored, or the start fails.

## Build the job and trigger yourself {#builders}

Do this when the options above are not enough, for example for a job without input or a trigger with a calendar:

<!-- snippet: sample_jobs_run_once_builders -->
```csharp
IJobDetail job = JobBuilder.Create<IndexSamples.ExpireCarts>()
    .WithIdentity("expire-carts-once")
    .Build();

ITrigger trigger = TriggerBuilder.Create(scheduler.TimeProvider)
    .WithIdentity("expire-carts-once")
    .StartAt(scheduler.TimeProvider.GetUtcNow().AddMinutes(5))
    .Build();

await scheduler.ScheduleJob(
    job,
    trigger,
    cancellationToken: cancellationToken);
```
<!-- endSnippet -->

A trigger without a schedule fires once, at its start time. Both the job and the trigger are deleted afterwards.

To give a job you run once a schedule too, point a trigger at `SchedulerConstants.ScheduledJobKey<TJob>()` with `ForJob`. That job exists after the first call to `ScheduleJob<TJob, TInput>`.

To replace a trigger you built, pass `new ScheduleJobOptions { Replace = true }`. For the other choices of [`OnConflict`](#avoid-duplicates), use [](api:Quartz.IScheduler.ScheduleTrigger).

## Next

- [Job data](data.md)
- [Continuations](../triggers/continuations.md)
- [Retry failed jobs](retries.md)
- [Reschedule and edit triggers](../triggers/reschedule.md)
- [Recovery and duplicate runs](idempotency.md)
