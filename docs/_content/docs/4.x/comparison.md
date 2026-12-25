---
title: Compare Quartz.NET with other schedulers
description: When Quartz.NET fits, when Hangfire, TickerQ, Wolverine or Coravel fits better, and how they differ point by point.
---

All five libraries run background work inside your .NET app. Start with what you need most.

| You need | Choose |
|---|---|
| Schedules with time zones, holidays and rules for missed runs | Quartz.NET |
| Each run on one of several servers, with limits counted over all of them | Quartz.NET |
| A queue of jobs, with a list of failed ones to retry by hand | Hangfire |
| .NET Framework | Hangfire, or [Quartz.NET 3](/docs/3.x/) |
| Workflows where one job waits for several others | TickerQ, or Hangfire with its commercial batches |
| A message sent on a schedule in an app that already uses Wolverine | Wolverine |
| A few simple tasks on one server, with nothing to store | Coravel, or a `PeriodicTimer` |

The facts below were checked in December 2026 against each project's documentation and source: Hangfire 1.8.25, TickerQ 10.6.1, Wolverine 7.4.3 and Coravel 6.0.2. If something has changed, please [open an issue](https://github.com/quartznet/quartznet/issues).

## When Quartz.NET fits

- **The schedule matters.** Cron with seconds, intervals, calendar rules, dates to leave out, and a choice per trigger of what happens after downtime.
- **Several servers share the work.** The database decides which server runs a trigger. A limit such as "two reports at a time" can hold for all servers together.
- **Schedules change while the app runs.** They are rows in your database, and you can change them from code, over HTTP or in the dashboard.
- **You want everything under one license.** Dashboard, clustering, HTTP API and all database stores are Apache-2.0.

## When something else fits better

- **You want a work queue first.** Hangfire keeps a record for each job with its state, and retries by default. In Quartz you turn retries and history on.
- **Your jobs form a graph.** A Quartz [continuation](triggers/continuations.md) follows one parent. It cannot wait for several.
- **You already have a message bus.** A second scheduler with tables of its own is rarely worth it for "send this message every weekday". See [Wolverine](integrations/wolverine.md) for using the two together.
- **You need very little.** A database store means a driver, a connection string and tables. For one task at a fixed interval, that is too much.
- **You run many thousands of tiny one-time jobs.** Each one costs several database writes. A queue does this better.

## Quartz.NET, Hangfire and TickerQ {#main}

### Jobs and schedules

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| A job is | A class, or a lambda | A method call, stored | A function or a class |
| Schedules | Cron, intervals, daily times, RRULE, once | Cron, delayed, at once | Cron, once |
| Schedules come from | Attributes, code, a file or configuration | Code | Code or configuration |
| Wrong cron expression | Fails the build, if it is a constant | Fails when the code runs | Fails when the code runs |
| Dates to leave out | [Six kinds of calendar](triggers/calendars.md) | No | [Business calendars](https://tickerq.net/docs/guides/schedule-policies/business-calendars) |
| Priority | Per trigger | [No](https://github.com/HangfireIO/Hangfire/issues/2109), queues instead | Per function |

### Cron and time zones {#cron}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Fields | 6 or 7, or 5 in the Unix form | 5 or 6 | 5 or 6 |
| `L`, `W`, `#` | Yes | Yes | No |
| Shortest interval | No fixed limit | [One minute](https://docs.hangfire.io/en/latest/background-methods/performing-recurrent-tasks.html) by design | About a second |
| Default time zone | The server's | UTC | The server's |
| Own time zone | Per trigger | Per job | [Per schedule](https://tickerq.net/docs/guides/scheduling/cron-ticker) |

### Missed runs {#misfires}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| By default | One run to catch up | One run to catch up | [Skipped](https://tickerq.net/docs/guides/schedule-policies/late-starts), unless already created |
| Skip them | Yes | Yes | Yes |
| Run all of them | Yes | Yes | No |
| Past dates on demand | [Backfill](triggers/backfill.md) | No | No |

### Several servers {#servers}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Who runs a job | The server that claims its trigger | The server that takes it from the queue | The server that claims its row |
| A server crashes | Runs again if the job asks for it | Runs again | [Runs again](https://tickerq.net/docs/guides/reliability), can be turned off |
| Send work to certain servers | [Execution groups](operations/routing.md), preferred server | [Queues](https://docs.hangfire.io/en/latest/background-processing/configuring-queues.html) | No |

None of them promises that a job runs exactly once. Write jobs so that [a second run does no harm](jobs/idempotency.md).

### Limits and overlap {#limits}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Jobs at once per server | 10 | 5 per processor, at most 20 | One per processor |
| Limit for a kind of work | Per server or [over all servers](operations/cluster-limits.md) | [Commercial add-on](https://docs.hangfire.io/en/latest/background-processing/throttling.html) | Per server |
| No overlap of one job | Over all servers | Over all servers | [Per server](https://tickerq.net/docs/guides/cron-overlap) |
| The run that would overlap | Waits, is skipped, or replaces the current one | Holds a worker, fails after a time-out | Is skipped or waits |

### Retries {#retries}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| By default | None | [Ten attempts](https://docs.hangfire.io/en/latest/background-processing/dealing-with-exceptions.html) | [None](https://tickerq.net/docs/guides/progress-retries-testing) |
| The wait is kept in | The store | The store | The process |
| Set per | Trigger, job or scheduler | Job or app | Job |
| After the last attempt | Goes on with its schedule, or pauses | Stays in the failed list | Is marked as failed |
| Time limit per run | [Yes](jobs/timeouts.md) | No | Yes |

### Follow-up jobs {#chains}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Run B after A | [Yes](triggers/continuations.md) | Yes | [Yes](https://tickerq.net/docs/guides/job-chaining) |
| Depending on the outcome | Yes | Yes | Yes |
| Wait for several jobs | No | [Commercial batches](https://docs.hangfire.io/en/latest/background-methods/using-batches.html) | Yes |

### Storage {#storage}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| In memory | Default | Separate package | Default |
| SQL databases | SQL Server, PostgreSQL, MySQL, Oracle, SQLite, Firebird | SQL Server; others from the community | Through [EF Core](https://tickerq.net/docs/entity-framework) |
| Redis | [For locks only](stores/redis-locks.md) | [Commercial add-on](https://docs.hangfire.io/en/latest/configuration/using-redis.html) | Yes |
| MongoDB | [Community, for 3.x only](integrations/community.md) | Community | Yes |
| In one transaction with your data | [Yes](stores/transactions.md) | With SQL Server, on Windows | [Yes](https://tickerq.net/docs/entity-framework/transactional-scheduling) |

### Operations {#operations}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Dashboard | [Yes](dashboard/index.md) | Yes | Yes |
| Dashboard without access rules | The app does not start | [Local requests only](https://docs.hangfire.io/en/latest/configuration/using-dashboard.html) | [The app does not start](https://tickerq.net/docs/dashboard/authentication) |
| HTTP API for your tools | [Yes](http-api/index.md) | No | That of the dashboard |
| Traces and metrics | [Built in](operations/telemetry.md) | Traces from the community | [Separate package](https://tickerq.net/docs/opentelemetry) |
| Health check | [Built in](operations/health.md) | No | No |
| .NET Aspire | [Yes](integrations/aspire/index.md) | No | No |

Hangfire's dashboard has a page for each state of a job, which is handy for working through failures. Quartz's shows the cluster, the schedules and past runs.

### Platform and license {#license}

| | Quartz.NET 4 | Hangfire 1.8 | TickerQ 10.6 |
|---|---|---|---|
| Frameworks | .NET 10 and later | .NET Framework 4.5.1 and later, .NET Standard 1.3 and 2.0 | .NET 8 to 11 |
| Native AOT | [Yes](configuration/native-aot.md) | [No](https://github.com/HangfireIO/Hangfire/issues/2478) | [Yes](https://tickerq.net/docs/guides/native-aot), without EF Core and MongoDB |
| License | Apache-2.0 | [LGPL v3 or commercial](https://github.com/HangfireIO/Hangfire/blob/v1.8.25/LICENSE.md) | [Commercial, source available](https://github.com/Arcenox-co/TickerQ/blob/v10.6.1/LICENSE.md) |

:::note[TickerQ changed its license]
Since version 10.5 (8.5, 9.5 and 11.5 for the other .NET versions), jobs run only with a license certificate. Some users qualify for a free one. Version 10.4 and earlier stay under MIT or Apache-2.0, and [their documentation](https://tickerq.net/docs/legacy) is kept. They lack some of what this page lists, such as business calendars, and their dashboard is open by default.
:::

## Wolverine and Coravel {#others}

[Wolverine](https://wolverinefx.net/guide/messaging/recurring.html) is a message bus that can also send a message on a schedule. [Coravel](https://docs.coravel.net/Scheduler/) is a small set of helpers that includes an in-memory scheduler.

| | Wolverine 7.4 | Coravel 6.0 |
|---|---|---|
| A job is | A message and its handler | A class or a lambda |
| Schedule | Cron with 5 or 6 fields, in code | Methods such as `EveryTenMinutes()`, or cron with 5 fields |
| Default time zone | UTC | UTC |
| Several servers | One of them sends the message | Every server runs every job |
| Missed runs | Skipped | Skipped |
| No overlap | `SkipWhileRunning()` | `PreventOverlapping`, per server |
| Retries | Those of the message | None |
| Change a schedule at run time | Pause, resume, run now | Add and remove, in memory |
| Dashboard | None included | None |
| License | MIT | MIT |

## What Quartz.NET asks of you

- **Turn on what others have on.** Retries need a [policy](jobs/retries.md), and running again after a crash needs `RequestRecovery()`.
- **Set up the database.** Quartz creates its tables only if you [ask for it](stores/schema.md).
- **Learn its cron.** It has a field for seconds, and Sunday is `1`. [Other dialects](reference/cron-dialects.md) can be read too.
- **Set a time zone.** The default is that of the server.

## Next

- [Quick start](quick-start.md)
- [Coming from Hangfire](from-hangfire.md)
- [Coming from TickerQ](from-tickerq.md)
- [Packages](reference/packages.md)
