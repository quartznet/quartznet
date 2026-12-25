---
title: Wolverine
description: Publish messages on a schedule, schedule jobs from handlers, and share one transaction.
moved_from: [/how-tos/wolverine/]
---

[Wolverine](https://wolverinefx.net) moves messages, and it can also publish one on a schedule. Quartz adds what a schedule needs beyond that. Both run in one host, and there is no integration package: the code on this page is all you need.

The code is built with Wolverine 6.64.2, and the facts are checked against 7.4.3. The complete app is in [`src/Quartz.Examples.Wolverine`](https://github.com/quartznet/quartznet/tree/main/src/Quartz.Examples.Wolverine).

## Which one should own the schedule {#choose}

| You need | Use |
|---|---|
| A delayed message or a saga timeout | Wolverine: `ScheduleAsync`, `TimeoutMessage` |
| A message on a cron schedule, where a missed one does not matter | Wolverine: [`opts.Schedules`](#wolverine-schedules) |
| A decision about [missed runs](../triggers/misfires.md) | Quartz |
| Schedules that change while the app runs | Quartz |
| [Dates to skip](../triggers/calendars.md), or a [past period to repeat](../triggers/backfill.md) | Quartz |
| [Retries](../jobs/retries.md) or an [overlap policy](../triggers/overlap.md) for each schedule | Quartz |
| To cancel everything for one order or customer | Quartz |

## Set up both {#setup}

```shell
dotnet add package Quartz
dotnet add package WolverineFx
dotnet add package WolverineFx.RuntimeCompilation
```

`WolverineFx.RuntimeCompilation` compiles the handler code when the app starts. Without it, Wolverine 6 and later fail at startup, unless you generate that code before.

:::caution[Wolverine 7 outside Development]
There, the app starts only if the code was generated before. Run `dotnet run -- codegen write` in your build, or [turn this off](https://wolverinefx.net/guide/codegen.html).
:::

Call `builder.UseWolverine(…)` first, and `builder.AddQuartz(…)` and `builder.AddQuartzHostedService(…)` after it. Services start in this order, so the bus is ready before the first job publishes.

In production, keep the jobs in the database that Wolverine uses. This goes into `AddQuartz`:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Program.cs:55 — WolverineHowToTest compares the two. -->

```csharp
q.UsePersistentStore(store =>
{
    store.UsePostgres(options.PostgresConnectionString!);
    store.UseSystemTextJsonSerializer();

    // Weasel creates and migrates Quartz's tables with Wolverine's: at startup, and from
    // db-apply and resources setup. Quartz.Weasel.PostgreSQL; ProvisionSchema() without it.
    store.UseWeaselForPostgres();

    // Part 6 throws without this, rather than silently scheduling outside the caller's
    // transaction.
    store.ConfigureStore(o => o.AcceptEnlistedTransactions = true);
});
```

`UseWeaselForPostgres` comes from the package `Quartz.Weasel.PostgreSQL`. It creates and updates the Quartz tables together with those of Wolverine: see [Weasel](../stores/weasel.md). `AcceptEnlistedTransactions` is needed only to [share a transaction](#transaction).

:::caution[In memory, a restart loses what is planned]
This is true for both libraries. Use a database when a reminder or a delayed message must not get lost.
:::

## Publish a message on a schedule {#publish}

Write a job that publishes. `IMessageBus` comes from the constructor:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part1RecurringPublishing.cs:57 — WolverineHowToTest compares the two. -->

```csharp
public async ValueTask Execute(
    IJobExecutionContext context,
    ReconciliationWindow input,
    CancellationToken cancellationToken = default)
{
    // The occurrence this firing serves, not the clock: the same instant on a retry, a late
    // misfire catch-up and a recovery, and the slot on a backfill. The window is the one it names.
    FiringOccurrence occurrence = context.GetOccurrence();
    DateTimeOffset to = occurrence.OccurrenceUtc;

    RunReconciliation message = new(to - input.Length, to);
    await bus.PublishAsync(message, WolverineOccurrence.For(ScheduleName, context, occurrence));

    logger.LogInformation("Published {Message} for the window ending {To:O}", nameof(RunReconciliation), to);
}
```

`GetOccurrence()` gives the time that the run is for. It stays the same when the run is late or repeated, so the message always describes the right day. [`WolverineOccurrence.For`](#telemetry) is optional.

Then add the schedule:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part1RecurringPublishing.cs:149 — WolverineHowToTest compares the two. -->

```csharp
q.ScheduleJob<ReconciliationJob>(trigger => trigger
    .WithIdentity("reconciliation", "recurring")
    .WithCronSchedule(cron, x => x
        // The expression is read in this zone, so a deployment that means "03:00 local" says
        // so here rather than hoping the host agrees.
        .InTimeZone(TimeZoneInfo.Utc)
        // What happens when the process was down at 03:00. DoNothing skips to the next
        // firing, which is what part 7's schedule does and all it does; FireAndProceed
        // publishes one catch-up message, which is the choice Wolverine's own schedules do
        // not offer.
        .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))
    .UsingInput(new ReconciliationWindow(TimeSpan.FromDays(1))));
```

`DoNothing` skips a run that was missed. `FireAndProceed` publishes one message to catch up.

## Schedule a job from a handler {#handler}

A handler can take an `IScheduler` as a parameter. This one plans a reminder when an order arrives:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part2OneOffFromHandler.cs:45 — WolverineHowToTest compares the two. -->

```csharp
ScheduledOneOffJob scheduled = await scheduler.ScheduleJob<PaymentReminderJob, PaymentReminder>(
    new PaymentReminder(message.OrderId, message.Amount),
    ExampleOptions.Current.ReminderDelay,
    new OneOffJobOptions { Group = OrderGroup.For(message.OrderId) },
    cancellationToken);
```

The group ties the run to the order. When the order is paid, one call cancels everything planned for it:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part2OneOffFromHandler.cs:68 — WolverineHowToTest compares the two. -->

```csharp
List<TriggerKey> cancelled = await scheduler.UnscheduleJobs(
    GroupMatcher<TriggerKey>.GroupEquals(OrderGroup.For(message.OrderId)),
    cancellationToken);
```

It returns the runs that it canceled. If the list is empty, the reminder was already sent. When its time comes, the job publishes a message, as above. [Run a job once](../jobs/run-once.md) has the other options.

## Share the outbox's transaction {#transaction}

Your row, the outgoing message and the planned job can be saved together, or not at all. All three must be in the same PostgreSQL database.

Open a transaction and give it to Wolverine's outbox:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part6EnlistedTransaction.cs:77 — WolverineHowToTest compares the two. -->

```csharp
IMessageDatabase database = (IMessageDatabase) runtime.Storage;

await using NpgsqlConnection connection = new(ExampleOptions.Current.PostgresConnectionString!);
await connection.OpenAsync(cancellationToken);
await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

// Wolverine's outgoing envelopes are now written into this transaction rather than sent
// immediately. This is the manual form of what [Transactional] does for a Marten or EF Core
// application.
await context.EnlistInOutboxAsync(new DatabaseEnvelopeTransaction(database, transaction));
```

Save your row and publish the message with it. Then schedule, commit and send:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part6EnlistedTransaction.cs:102 — WolverineHowToTest compares the two. -->

```csharp
// 3. the trigger, in the same transaction as both, with the commit inside the scope so the
// scheduler is signalled once the trigger is visible to it
using (scheduler.EnlistTransaction(transaction))
{
    await scheduler.ScheduleJob<PaymentReminderJob, PaymentReminder>(
        new PaymentReminder(message.OrderId, message.Amount),
        TimeSpan.FromDays(7),
        new OneOffJobOptions { Group = OrderGroup.For(message.OrderId) },
        cancellationToken);

    await transaction.CommitAsync(cancellationToken);
}

// Releases the envelopes the outbox held back. Nothing left the process before the commit.
await context.FlushOutgoingMessagesAsync();
```

- **Commit inside the `using` block.** Its end wakes the scheduler. If you commit later, the scheduler does not see the job yet, and it can start late by up to `IdleWaitTime`.
- **Keep the transaction short.** Other servers may have to wait for its locks.
- **Do not let Wolverine commit.** With `[Transactional]` for Marten or EF Core, or `[SqlTransaction]` for plain SQL (Wolverine 7.4 and later), the commit comes after your handler returns. The job can then start late, as above. `[Transactional]` gives a handler with plain SQL no transaction.

[Schedule in your own transaction](../stores/transactions.md) has all the rules.

## Store a finished message {#raw}

A job normally creates its message when it runs. To fix the content now instead, store the serialized message as the job's input:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part3RawMessageData.cs:66 — WolverineHowToTest compares the two. -->

```csharp
// Serialized here, at the moment the decision was made, rather than at fire time.
DeferredEnvelope envelope = new(
    EndpointName,
    typeof(TMessage).ToMessageTypeName(),
    runtime.Options.DefaultSerializer.WriteMessage(message));

ScheduledOneOffJob scheduled = await scheduler.ScheduleJob<DeferredEnvelopeJob, DeferredEnvelope>(
    envelope,
    delay,
    new OneOffJobOptions { Group = "deferred-envelopes" },
    cancellationToken);
```

When the job runs, it hands the bytes to Wolverine:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part3RawMessageData.cs:99 — WolverineHowToTest compares the two. -->

```csharp
IDestinationEndpoint endpoint = bus.EndpointFor(input.EndpointName);

await endpoint.SendRawMessageAsync(input.Data, configure: envelope =>
{
    // The stored name rather than SetMessageType<T>(): the type this envelope describes is
    // whatever was serialized, which this job has no static knowledge of.
    envelope.MessageType = input.MessageTypeName;

    // Setting Destination is not optional, and Wolverine 6.64.2 does not do it for you.
    // DestinationEndpoint.SendRawMessageAsync assigns Sender but leaves Destination null, and
    // Executor.ExecuteAsync logs both success and failure through envelope.Destination!, so a
    // raw message that is handled perfectly still ends the pipeline with a
    // NullReferenceException out of the logging call. One line here avoids it.
    envelope.Destination = endpoint.Uri;
});
```

- **Set `Destination` yourself.** Wolverine does not, also in 7.4.3, and logs a `NullReferenceException` although the message arrives.
- **Use `ToMessageTypeName()`**, not the name of the class. It respects `[MessageIdentity]`.

## Start the scheduler from Wolverine {#start}

You need this only when the scheduler should run on one server that Wolverine picks. Turn off the automatic start:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Program.cs:76 — WolverineHowToTest compares the two. -->

```csharp
builder.Services.AddQuartzHostedService(hosted =>
{
    hosted.AutoStart = false;
    hosted.WaitForJobsToComplete = true;
});
```

**With a message store**, write a Wolverine agent. It runs on one server at a time, and Wolverine moves it when that server is gone. Register it with `AddSingularAgent<QuartzSchedulerAgent>()`:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part5StartedByWolverine.cs:97 — WolverineHowToTest compares the two. -->

```csharp
protected override async Task startAsync(CancellationToken cancellationToken)
{
    started = await schedulerFactory.GetScheduler(cancellationToken);
    await started.Start(cancellationToken);

    logger.LogInformation("Scheduler '{Name}' started on this node by Wolverine", started.SchedulerName);
    Ledger.Record(Events.SchedulerStartedByWolverine, "Wolverine SingularAgent");
}

protected override async Task stopAsync(CancellationToken cancellationToken)
{
    // The scheduler the agent started, not a fresh ISchedulerFactory.GetScheduler(): on host
    // shutdown Wolverine stops its agents after the Quartz hosted service has already shut the
    // scheduler down, and asking the factory for it again throws rather than handing back the
    // shut-down instance. Holding the reference and checking Status keeps the stop quiet.
    if (started is null || started.Status is SchedulerStatus.ShuttingDown or SchedulerStatus.Shutdown)
    {
        return;
    }

    // Standby rather than Shutdown: the agent may be re-assigned to this node later, and a
    // shut-down scheduler cannot be started again in the same container.
    await started.Standby(cancellationToken);
}
```

- Wolverine prefers a server that is *not* the leader.
- The agent must not use `Shutdown`, because a scheduler that was shut down cannot start again.
- A [cluster](../operations/clustering.md) does not need the agent. There, all servers run the scheduler, and each trigger still fires once.

**Without a message store**, Wolverine never starts your agents, and does not tell you. Call `Start` in an `IHostedService` that you register after `UseWolverine`.

## Tune the scheduler {#latency}

You rarely have to. A job that this app schedules starts on time with the default values, also from a handler. `IdleWaitTime` (30 seconds) is not a delay for each message. It only limits how late a server notices work that *another* one scheduled for soon.

If many jobs are due at the same moment, a server can take several in one step:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part4TunedLatency.cs:57 — WolverineHowToTest compares the two. -->

```csharp
// Default automatic: the pool on a persistent store, clustered or not, 1 in memory.
// Must not exceed ThreadPoolOptions.MaxConcurrency, which defaults to 10.
options.MaxBatchSize = 10;

// Default TimeSpan.Zero, which batches only triggers already due. This also batches
// triggers due up to half a second after the first, and fires them that much early.
options.BatchTriggerAcquisitionFireAheadTimeWindow = TimeSpan.FromMilliseconds(500);
```

`MaxBatchSize` must not be larger than the thread pool. The time window lets jobs start early by that much. [Size the pools](../operations/sizing.md) has more.

## Use Wolverine's own schedules {#wolverine-schedules}

Wolverine publishes on a cron schedule by itself (Wolverine 6.34 and later). Add this in `UseWolverine`:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part7WolverineSchedules.cs:74 — WolverineHowToTest compares the two. -->

```csharp
CronSchedule schedule = new(cron, TimeZoneInfo.Utc);

// The factory is handed the occurrence time, which is this feature's answer to reading
// context.ScheduledFireTimeUtc rather than the clock: the message describes the window the
// schedule says it is for. Without a name the schedule is named for its message type, and
// ScheduleRecurring<T>(cron) is the whole registration for a message with a parameterless
// constructor.
opts.Schedules.ScheduleRecurring(ScheduleName, schedule, occurrence => new ExpireUnpaidOrders(occurrence));
```

- **Another cron format:** five fields, or six with seconds first. When both a day of the month and a weekday are set, both must match.
- **Missed times are skipped**, also while a schedule is paused. With 15 minutes or more between two times, the next message is stored ahead, and that one is still sent.
- **At most once a second** (Wolverine 6.61 and later).
- **`SkipWhileRunning()`** (6.61 and later) drops a message while the last one is still handled. The handler then runs without a queue: a message that fails is logged, with no retry from the queue's rules and no dead letter.
- **Without a message store**, a restart loses the messages that were due. In the modes `Serverless`, `ServerlessWithOutbox` and `MediatorOnly`, an app with a schedule does not start.
- `IRecurringScheduleControl` pauses, resumes and starts a schedule at run time.

[Wolverine's documentation](https://wolverinefx.net/guide/messaging/recurring.html) has the details.

## Look like a Wolverine schedule {#telemetry}

Wolverine marks the messages of its own schedules. If your job sets the same marks, its messages show the schedule in traces, metrics and dead letters, and duplicates can be dropped:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part1RecurringPublishing.cs:84 — WolverineHowToTest compares the two. -->

```csharp
string at = occurrence.OccurrenceUtc.ToString("O", CultureInfo.InvariantCulture);

DeliveryOptions options = new()
{
    DeduplicationId = occurrence.Origin switch
    {
        // RecurringMessage.DeduplicationIdFor's form: a republish collapses at consumption.
        FiringOrigin.Schedule => $"{scheduleName}:{at}",

        // ManualDeduplicationIdFor's form: a run asked for by TriggerJob is a run of its own.
        FiringOrigin.Manual => $"{scheduleName}:manual:{at}",

        // A form of its own. The scheduled form would collapse a backfill into the run it
        // repeats; when each backfill started tells two backfills of one slot apart.
        FiringOrigin.Backfill => $"{scheduleName}:backfill:{at}:{context.ScheduledFireTimeUtc:O}",

        _ => throw new UnreachableException()
    }
};

// wolverine.schedule.name on the handler's span and schedule.name on its metrics, and what
// DeadLetterEnvelopeQuery.Header filters dead letters by.
options.Headers[RecurringMessage.HeaderKey] = scheduleName;

// wolverine.schedule.occurrence on the handler's span.
options.Headers[RecurringMessage.OccurrenceHeaderKey] = at;
```

The id tells three cases apart: a normal run, a run that someone started by hand, and a backfill. Only a repeated normal run counts as a duplicate.

Wolverine drops duplicates only where you ask for it. Put `[Deduplicated]` on the handler, or set a policy:

<!-- Not a compiled sample: the samples project does not reference `WolverineFx`.
     Copied from src/Quartz.Examples.Wolverine/Part1RecurringPublishing.cs:172 — WolverineHowToTest compares the two. -->

```csharp
opts.Durability.MessageDeduplicationMode = MessageDeduplicationMode.CompareByHash;
opts.Policies.RequireDeduplicationId(chain => chain.MessageType == typeof(RunReconciliation));
```

- **It needs a message store that supports it.** Without one, the handler throws at the first message.
- **Do not reuse the name of a schedule in `opts.Schedules`.** Their ids and metrics would mix.
- **Check this code when you update Wolverine.** It copies internals that Wolverine does not document for others.

## Next

- [Schedule in your own transaction](../stores/transactions.md)
- [Run a job once](../jobs/run-once.md)
- [Use Quartz inside a library](../extend/libraries.md)
- [Compare Quartz with others](../comparison.md)
