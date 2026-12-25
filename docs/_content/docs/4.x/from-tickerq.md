---
title: Coming from TickerQ
description: What TickerQ functions, tickers and settings become in Quartz.NET 4, and the differences to check.
moved_from: [/how-tos/coming-from-tickerq/]
---

A TickerQ job is a function that is scheduled by name. A Quartz job is a class that is scheduled by its type. This page covers TickerQ 10.4, the last release under MIT or Apache-2.0, and 10.6, which has [another license](https://github.com/Arcenox-co/TickerQ/blob/v10.6.1/LICENSE.md) and partly another API. Not sure yet? [Compare the two](comparison.md) first.

## Turn a function into a job

<!-- snippet: sample_start_from_tickerq_job -->
```csharp title="Cleanup.cs"
// 10.4: [TickerFunction("cleanup", "0 */6 * * *")]
// 10.5: options.SeedCronTickers(crons => crons.Add("cleanup", "0 */6 * * *"))
// Both: Retries = 3, RetryIntervals = [30, 120, 600]
[QuartzJob(Name = "cleanup")]
[CronTrigger("0 0 0/6 * * ?")]
[RetryPolicy("00:00:30", "00:02:00", "00:10:00")]
public sealed class Cleanup(ISessionStore sessions) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return sessions.DeleteExpired(cancellationToken);
    }
}
```
<!-- endSnippet -->

A source generator writes the registration, as in TickerQ:

<!-- snippet: sample_start_from_tickerq_register -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddDeclaredJobs());
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

A one-time job takes its input and a delay or a time:

<!-- snippet: sample_start_from_tickerq_once -->
```csharp
// await timeTickers.AddAsync<SendWelcomeEmail, string>(executionTime, email)
await scheduler.ScheduleJob<SendWelcomeEmail, string>(
    "ada@example.com",
    TimeSpan.FromSeconds(30),
    cancellationToken: cancellationToken);
```
<!-- endSnippet -->

The attributes need 4.2, and `[RetryPolicy]` needs 4.4. A wrong cron expression in an attribute fails the build. If you prefer a lambda to a class, see [Delegate jobs](jobs/delegates.md) (4.3 and later).

## Find the matching call

| TickerQ | Quartz.NET |
|---|---|
| `[TickerFunction]`, `MapTicker` | `[QuartzJob]`, or `q.AddJob<T>()` |
| `TimeTickerEntity` | `scheduler.ScheduleJob<TJob, TInput>(input, at)` |
| `CronTickerEntity`, `SeedCronTickers` | `[CronTrigger]`, or `WithCronSchedule` on a trigger |
| `%Jobs:Cleanup%` as expression | `ConfigurationKey` of `[CronTrigger]` (4.3 and later) |
| `Retries`, `RetryIntervals` | [`[RetryPolicy]`](jobs/retries.md), or a policy on the trigger |
| `RunCondition` | [`StartAfter(parentTriggerKey, condition)`](triggers/continuations.md) |
| `TickerTaskPriority` | `WithPriority` on the trigger |
| `TickerFunctionContext` | `IJobExecutionContext` |

| TickerQ | Quartz.NET |
|---|---|
| `AddTickerQ` | `builder.AddQuartz` |
| `UseTickerQ` | `AddQuartzHostedService`. For `TickerQStartMode.Manual`, set `AutoStart = false` |
| `MaxConcurrency` | `q.UseDefaultThreadPool(maxConcurrency: n)`, 10 by default |
| `SchedulerTimeZone` | `q.UseDefaultTimeZone(…)` (4.7 and later) |
| `AddOperationalStore` | [`UsePersistentStore`](stores/database.md) |
| `AddDashboard` | `AddQuartzDashboard` and [`MapQuartzDashboard`](dashboard/index.md) |
| `AddOpenTelemetryInstrumentation` | [No package](operations/telemetry.md): add the source and the meter |
| `WithJsonContext` | [`q.AddJsonTypeInfoResolver(…)`](configuration/native-aot.md) |

## Check these differences

### Cron expressions {#cron}

- Quartz reads six or seven fields, seconds first. Put `0` in front of a five-field expression: `0 */6 * * *` becomes `0 0 0/6 * * ?`.
- Or keep five fields with [`CronFormat.Unix`](reference/cron-dialects.md).
- Write weekdays as names. Sunday is `0` in TickerQ and `1` in Quartz.
- If day of month and day of week are both set, Quartz runs when either matches. TickerQ needs both.
- Both use the time zone of the server unless you set one.

### Limits {#limits}

`maxConcurrency` on a function counts per server. In Quartz the limit belongs to an [execution group](jobs/execution-groups.md), and it can count over all servers:

<!-- snippet: sample_start_from_tickerq_limits -->
```csharp
builder.AddQuartz(q =>
{
    // scheduler.MaxConcurrency = 16
    q.UseDefaultThreadPool(maxConcurrency: 16);

    // maxConcurrency: 2 on the function, but counted over all servers
    q.UseExecutionLimits(limits =>
        limits.ForGroup("cleanup", maxConcurrent: 2, ExecutionLimitScope.Cluster));
});
```
<!-- endSnippet -->

Put the job in the group with `[ExecutionGroup("cleanup")]` on the class (4.3 and later), or a single trigger with `WithExecutionGroup`. For one run at a time, `[DisallowConcurrentExecution]` is enough. With a database store it holds for all servers, unlike `SkipIfAlreadyRunning`. It makes the next run wait. To skip that run, use an [overlap policy](triggers/overlap.md).

### Retries {#retries}

Both retry only when you ask. TickerQ waits inside the process, and Quartz stores the next attempt with the trigger. So a retry survives a restart, and another server can run it. A retry that would come at or after the next planned run is dropped: a wait of ten minutes does nothing on a schedule of five.

### Missed runs {#misfires}

A cron trigger runs once to catch up, then goes on. To skip what was missed, as `SkipStaleCronOccurrencesOnStartup` and `WhenMissed` do, choose `DoNothing` as the trigger's [misfire instruction](triggers/misfires.md).

### A server that crashes {#recovery}

TickerQ 10.6 restarts its jobs by default. Quartz does so only for jobs with `RequestRecovery()`. Write those so that [a second run does no harm](jobs/idempotency.md).

### Chains {#chains}

| `RunCondition` | `ContinuationCondition` |
|---|---|
| `OnSuccess` | `OnSuccess`, the default |
| `OnFailure` | `OnFailure` |
| `OnCancelled` | `OnCancellation` |
| `OnFailureOrCancelled` | `OnFailure \| OnCancellation` |
| `OnAnyCompletedStatus` | `OnAnyOutcome` |
| `InProgress` | None |

A continuation has one parent. Quartz has nothing like TickerQ's groups, where a job waits for several others. If you depend on them, keep those chains where they are.

### The store {#store}

Quartz uses ADO.NET and tables of its own, not your `DbContext`.

- To create the tables with your EF Core migrations, use [Quartz.EntityFrameworkCore](stores/ef-core.md) (4.9 and later).
- To save data and schedule a job in one transaction, see [Transactions](stores/transactions.md).
- There is no Redis or MongoDB store from the project.

### Dashboard access {#dashboard}

The dashboard of TickerQ 10.4 is open by default. Quartz's stops the app at startup until you call `RequireAuthorization`, or `AllowAnonymous` if you mean it.

## Move step by step

Both can run in one app, with tables of their own. Move one function at a time, and let TickerQ finish the one-time jobs it already has.

:::caution[Not in both]
A schedule that is registered in both runs twice, and nothing warns you. Remove it from TickerQ before you add it to Quartz.
:::

## Next

- [Quick start](quick-start.md)
- [Schedule a recurring job](jobs/recurring.md)
- [Cron expressions](reference/cron.md)
