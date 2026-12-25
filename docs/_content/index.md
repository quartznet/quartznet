---
title: Quartz.NET
description: The open-source job scheduler for .NET. Cron and calendar schedules, database persistence, clustering with failover, retries, a dashboard and telemetry.
layout: theme/home.html
hero:
  eyebrow: Open source · every feature included
  title: Job scheduling for .NET.
  title_accent: From one app to a cluster.
  text: "Quartz.NET runs your code when it should run: every weekday at seven, in five minutes, or when another job is done. It keeps schedules in your database, shares the work between servers, and hands it over when one fails."
  actions:
    - { label: Get started, link: /docs/4.x/quick-start/ }
    - { label: Compare with alternatives, link: /docs/4.x/comparison/ }
  runtimes:
    - { version: "4.x", link: /docs/4.x/, text: ".NET 10 and later" }
    - { version: "3.x", link: /docs/3.x/, text: ".NET Framework 4.6.2 and later, .NET 8 and later, .NET Standard 2.0" }
  works_with: [SQL Server, PostgreSQL, MySQL, Oracle, SQLite, Firebird]
features_title: Built in, not bolted on
features:
  - { icon: "M5 5h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM3 10h18M8 3v4M16 3v4", title: Any schedule, link: /docs/4.x/triggers/, text: "Cron, fixed intervals, iCalendar rules and holiday calendars, in any time zone, with daylight saving handled." }
  - { icon: "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", title: Survives restarts, link: /docs/4.x/stores/, text: "Keeps jobs in SQL Server, PostgreSQL, MySQL, Oracle, SQLite or Firebird. You choose what happens to a run that was missed." }
  - { icon: "M5 4h14a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1zM5 14h14a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1zM8 7h.01M8 17h.01", title: Clusters and fails over, link: /docs/4.x/operations/clustering/, text: "Add servers to share the work. Each firing runs on one of them, and the others take over when a server dies." }
  - { icon: "M4 12a8 8 0 0 1 14-5.3L20 9M20 4v5h-5M20 12a8 8 0 0 1-14 5.3L4 15M4 20v-5h5", title: Handles failure, link: /docs/4.x/jobs/retries/, text: "Retry policies with backoff, job timeouts, and follow-up jobs that run on success or on failure." }
  - { icon: "M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2zM3 9h18M9 9v11", title: Shows what is going on, link: /docs/4.x/dashboard/, text: "A web dashboard with history and live logs, an HTTP API, and an MCP endpoint for AI agents." }
  - { icon: "M3 12h4l3-8 4 16 3-8h4", title: Fits your monitoring, link: /docs/4.x/operations/telemetry/, text: "OpenTelemetry traces and metrics, health checks, and an event id on every log message." }
  - { icon: "M13 2L4 14h7l-1 8 9-12h-7z", title: Built for modern .NET, link: /docs/4.x/reference/diagnostics/, text: "Dependency injection and hosting built in. Wrong cron expressions fail the build. Works with native AOT." }
  - { icon: "M4 18a9 9 0 1 1 16 0M12 14l4-5", title: Keeps load in check, link: /docs/4.x/jobs/execution-groups/, text: "Limit how many jobs of a kind run at once, on one server or in the whole cluster, and separate your tenants." }
---

::::tabs[Declare a job]

:::tab[Attributes]

<!-- snippet: sample_recurring_attributes_job -->
```csharp title="SendDigest.cs"
[QuartzJob(Name = "send-digest")]
[CronTrigger("0 0 7 ? * MON-FRI")]
public sealed class SendDigest(IEmailSender email) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return email.SendDigest(cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_recurring_attributes -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddDeclaredJobs());
```
<!-- endSnippet -->

:::

:::tab[Fluent]

<!-- snippet: sample_recurring_fluent_job -->
```csharp title="SendDigest.cs"
public sealed class SendDigest(IEmailSender email) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return email.SendDigest(cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_recurring_fluent -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
    .WithIdentity("send-digest")
    .WithCronSchedule("0 0 7 ? * MON-FRI")));
```
<!-- endSnippet -->

:::

:::tab[Lambda]

<!-- snippet: sample_recurring_lambda -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob(
    "send-digest",
    static (IEmailSender email, CancellationToken cancellationToken) =>
        email.SendDigest(cancellationToken),
    trigger => trigger.WithCronSchedule("0 0 7 ? * MON-FRI")));
```
<!-- endSnippet -->

:::

::::

<!-- hero -->

## One job, three ways to declare it

Attributes, fluent code or a lambda: all three run, persist and cluster alike. [Choose the one that fits](/docs/4.x/jobs/recurring/).

| | Attributes | Fluent | Lambda |
|---|---|---|---|
| Choose it when | Each job has its own fixed schedule | A trigger needs more, or is built from data | The job is a few lines |
| Good | Names are stable. Configuration can replace a schedule | Every trigger feature, all schedules in one place | Least code. Services arrive as parameters |
| Not so good | No job data, calendar or start time | You must name each trigger | Every server must register it |

## How it works

- A **job** is your code.
- A **trigger** says when it runs: a schedule, a time zone, and what to do about a missed run.
- The **scheduler** fires triggers on time and runs the jobs, inside your application or on servers of their own.

Start with the in-memory store and one process. Add a database when schedules must survive a restart, and more servers when one is not enough. The jobs stay the same. When the built-in parts are not enough, [extend it](/docs/4.x/extend/) with middleware, listeners, plugins or a job store of your own.

## Latest

{% assign posts = collections.post | reverse %}
{%- for post in posts limit: 1 %}
- [{{ post.data.title }}]({{ post.url | replace: "index.html", "" }}), {{ post.date | date: "%B %-d, %Y" }}
{%- endfor %}

New versions are on [GitHub releases](https://github.com/quartznet/quartznet/releases).

Still on 3.x? It is [maintained](/docs/3.x/quick-start/), and the [upgrade guide](/docs/4.x/upgrade/) takes you to 4.x.
