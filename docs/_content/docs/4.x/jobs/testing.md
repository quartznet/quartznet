---
title: Test jobs and schedules
description: Test a job without a scheduler, a schedule without waiting, and the rest with a scheduler in memory.
moved_from: [/tutorial/testing/]
---

Most tests need no running scheduler:

| You want to know | Test | Takes |
|---|---|---|
| Does the job do its work? | [Call the job](#job) | Milliseconds |
| When does it run? | [Compute the times](#schedule) | Milliseconds |
| Are job, trigger and listener connected? | [Run a scheduler in memory](#scheduler) | Milliseconds |
| Does it work with the database? | [Use SQLite or a container](#database) | Seconds |

The samples use NUnit, AwesomeAssertions and `FakeTimeProvider` from the package `Microsoft.Extensions.TimeProvider.Testing`.

## Test a job {#job}

Create the job with fakes, build a context and call `Execute` (4.3 and later):

<!-- snippet: sample_jobs_testing_job -->
```csharp
ImportOrders job = new(fakeOrders);
using JobExecutionContextImpl context = JobExecutionContextBuilder.For(job)
    .WithInput("webshop")
    .Build();

await job.Execute(context, "webshop", context.CancellationToken);
```
<!-- endSnippet -->

Then check what the job did with the fake. `JobExecutionContextBuilder` is in the namespace `Quartz.Extensibility`. Set only what the job reads:

| Method | What it sets | Default |
|---|---|---|
| `WithJob(detail)` | The job's key and data | A job of this class |
| `WithTrigger(trigger)` | The trigger, whose data wins | One that fires once |
| `WithInput(input)` | The typed input | None |
| `FiredAt(time)` | The time of the run | Now |
| `WithScheduler(scheduler)` | `context.Scheduler` | `null` |
| `WithTimeProvider(clock)` | The clock | The system's |
| `WithRetryAttempt(n)` | `RetryAttempt` (4.6 and later) | `0` |
| `Recovering()` | `Recovering` (4.6 and later) | `false` |
| `WithCancellation(token)` | A token that stops the job (4.6 and later) | None |

### The last attempt {#last-attempt}

This job moves a message aside when no [retry](retries.md) is left:

<!-- snippet: sample_testing_delivery_job -->
```csharp
[RetryPolicy(3, "00:05:00")]
public sealed class DeliveryJob(IOutbox outbox) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await outbox.Deliver(cancellationToken);
        }
        catch (HttpRequestException) when (IsLastAttempt(context))
        {
            await outbox.DeadLetter(cancellationToken);
            throw;
        }
    }

    // No retry follows the last attempt: the policy's attempts are spent, or there is no policy.
    private static bool IsLastAttempt(IJobExecutionContext context)
        => context.RetryPolicy is not { } policy || context.RetryAttempt >= policy.MaxAttempts;
}
```
<!-- endSnippet -->

Test it with the number of its last retry:

<!-- snippet: sample_testing_last_attempt -->
```csharp
DeliveryJob job = new(outbox);
using JobExecutionContextImpl context = JobExecutionContextBuilder.For(job)
    .WithRetryAttempt(3)
    .Build();

Func<Task> deliver = async () => await job.Execute(context, context.CancellationToken);
```
<!-- endSnippet -->

Run the same test with `2` to check that the message stays.

## Test a schedule {#schedule}

Build the trigger and compute its times. Nothing runs, so you can test next year in a millisecond:

<!-- Not a compiled sample: it needs a test framework, an assertion library and FakeTimeProvider, which the samples project does not reference. -->

```csharp
[Test]
public void Skips_the_weekend()
{
    // a Friday
    FakeTimeProvider clock = new(new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.Zero));

    ITrigger trigger = TriggerBuilder.Create(clock)
        .WithCronSchedule("0 0 9 ? * MON-FRI", cron => cron.InTimeZone(TimeZoneInfo.Utc))
        .Build();

    List<DateTimeOffset> times = TriggerFireTimes.Compute(
        trigger,
        calendar: null,
        numberOfTimes: 2);

    times[0].Day.Should().Be(6);
    times[1].Day.Should().Be(9); // Monday
}
```

`TriggerFireTimes.ComputeBetween` returns all times between two dates.

:::caution[Pass the clock]
`TriggerBuilder.Create()` without a clock starts at the real time, even in a test with a fake one.
:::

### Daylight saving {#dst}

If the job runs at night in a time zone with daylight saving, test the two days when the clock changes. Clocks in Helsinki jump from 03:00 to 04:00 on March 29, 2026:

<!-- Not a compiled sample: it needs a test framework, an assertion library and FakeTimeProvider, which the samples project does not reference. -->

```csharp
[Test]
public void Runs_once_when_the_clock_jumps()
{
    TimeZoneInfo helsinki = TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki");
    DateTimeOffset from = new(2026, 3, 28, 22, 0, 0, TimeSpan.Zero);

    ITrigger trigger = TriggerBuilder.Create(new FakeTimeProvider(from))
        .WithCronSchedule("0 30 3 * * ?", cron => cron.InTimeZone(helsinki))
        .Build();

    List<DateTimeOffset> times = TriggerFireTimes.ComputeBetween(
        trigger,
        calendar: null,
        from,
        from.AddHours(23));

    times.Should().ContainSingle();
}
```

[Time zones and daylight saving](../triggers/time-zones.md) lists the rules.

## Run a scheduler in a test {#scheduler}

<!-- snippet: sample_jobs_testing_scheduler -->
```csharp
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q => q
        .UseInMemoryStore()
        .ConfigureScheduler(options =>
            options.InstanceName = $"test-{Guid.NewGuid():N}"))
    .Build();

IScheduler scheduler = await factory.GetScheduler();
await scheduler.Start();
```
<!-- endSnippet -->

- `await using` shuts the scheduler down. A forgotten one keeps running through the other tests.
- Give each test its own scheduler and its own name. Tests can then run in parallel.

### Wait for the job {#wait}

Never sleep in a test. Let a listener tell you that the job is done:

<!-- snippet: sample_jobs_testing_completion -->
```csharp
public sealed class CompletionListener : IJobListener
{
    private readonly TaskCompletionSource<JobExecutionException?> completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<JobExecutionException?> Completed => completed.Task;

    public ValueTask JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken = default)
    {
        completed.TrySetResult(jobException);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endSnippet -->

<!-- Not a compiled sample: it needs a test framework, an assertion library and FakeTimeProvider, which the samples project does not reference. -->

```csharp
CompletionListener listener = new();
scheduler.ListenerManager.AddJobListener(listener);

await scheduler.ScheduleJob(job, trigger);

JobExecutionException? failure = await listener.Completed.WaitAsync(TimeSpan.FromSeconds(30));
failure.Should().BeNull();
```

The 30 seconds are a safety net. The test ends as soon as the job does.

For a stored job, [`TriggerJobAndWait`](run-once.md#wait) does this in one call (4.9 and later).

### Move the clock {#clock}

Give the scheduler a fake clock, and advance it:

<!-- Not a compiled sample: it needs a test framework, an assertion library and FakeTimeProvider, which the samples project does not reference. -->

```csharp
FakeTimeProvider clock = new();
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q => q.UseInMemoryStore().UseTimeProvider(clock))
    .Build();

// add the listener, start the scheduler, and schedule a job in one hour

clock.Advance(TimeSpan.FromHours(1));
await listener.Completed.WaitAsync(TimeSpan.FromSeconds(30));
```

- The job runs on another thread, so still wait for it.
- Advance to the time of the run, not far past it. A jump beyond it by more than the misfire threshold makes it a misfire.
- To test a [misfire](../triggers/misfires.md), put the scheduler in standby, advance the clock past the run and start it again. The run must be late by more than the threshold, five seconds in memory.

## Test with a database {#database}

SQLite in a file is a real database store, and needs no server:

<!-- snippet: sample_jobs_testing_sqlite -->
```csharp
await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
    .Create(q => q
        .ConfigureScheduler(options =>
            options.InstanceName = $"test-{Guid.NewGuid():N}")
        .UsePersistentStore(store =>
        {
            store.UseSqlite($"Data Source={databasePath}");
            store.ProvisionSchema();
        }))
    .Build();
```
<!-- endSnippet -->

Use a file, not `:memory:`: each connection would get an empty database. Delete the file after the test.

This shows that jobs and their data survive a restart. It says nothing about another database, and it cannot test a cluster. For those, start your database with [Testcontainers](https://dotnet.testcontainers.org/), once for all tests, and create the tables with [the script for it](../stores/database.md#2-create-the-tables), run with the database's own client. Schedulers with different names can share one database.

## Test the whole app {#app}

`WebApplicationFactory<Program>` starts your app with its scheduler and all its jobs:

<!-- Not a compiled sample: it needs a test framework, an assertion library and FakeTimeProvider, which the samples project does not reference. -->

```csharp
await using WebApplicationFactory<Program> app = new();
IScheduler scheduler = app.Services.GetRequiredService<IScheduler>();

IJobDetail? job = await scheduler.GetJobDetail(new JobKey("send-digest"));
job.Should().NotBeNull();
```

This also finds mistakes in the configuration, because they fail the start.

## Simulate a failing store {#faults}

Derive from [](api:Quartz.Impl.DelegatingJobStore), override a method and throw. Register it with `q.UseJobStore(…)`.

## Next

- [Control the clock](../configuration/time-provider.md)
- [Run without a host](../configuration/without-a-host.md)
- [Retry failed jobs](retries.md)
