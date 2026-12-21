---

title: 3rd Party Plugins for Quartz
---

Open-source packages by community authors that integrate with Quartz.NET. The Quartz.NET project does not
maintain them; each states its own Quartz version compatibility.

## Migrations

### [AppAny.Quartz.EntityFrameworkCore.Migrations](https://github.com/appany/AppAny.Quartz.EntityFrameworkCore.Migrations)

Creates and migrates the Quartz.NET schema with EF Core migrations, for Quartz 3.x and 4.x.

On 4.9 and later, use the official [Quartz.EntityFrameworkCore](entity-framework-core.md), whose model is
generated from Quartz's own schema for PostgreSQL, SQL Server, MySQL, SQLite, Oracle and Firebird.
[Moving off AppAny](entity-framework-core.md#moving-off-appany) is one migration.

### [Weasel.Quartz](https://github.com/Hawxy/Weasel.Quartz)

Runtime PostgreSQL migration support for non-EF and Marten projects, for Quartz 3.x.

On 4.x, use the official [Quartz.Weasel packages](weasel.md), which cover PostgreSQL, SQL Server, MySQL, Oracle, Firebird and SQLite
with a model generated from Quartz's own schema. [Moving off Weasel.Quartz.Postgres](weasel.md#moving-off-weasel-quartz-postgres)
says what the first apply changes.

## Database Implementations

### [Quartz.NET-CosmosDB](https://github.com/Oriflame/cosmosdb-quartznet)

Job store on Azure Cosmos DB.

### [Quartz.NET-MongoDB](https://github.com/glucaci/mongodb-quartz-net)

Job store on MongoDB.

::: warning Neither has a Quartz.NET 4.0 release yet
As of 2026-12-21, both latest releases are built against 3.x:

- `Quartz.Spi.CosmosDbJobStore` 1.1.0 depends on `Quartz` 3.6.2.
- `Quartz.Spi.MongoDbJobStore` 3.1.0 depends on `Quartz` 3.0.4.

A 3.x store implements `Quartz.Spi.IJobStore`. 4.0
[moved the interface to `Quartz.Extensibility`](../migration-guide.md#quartz-spi-and-quartz-simpl-were-renamed)
and changed its members, so a 3.x store does not load into a 4.x scheduler.
[Custom Job Store](../how-tos/custom-job-store.md) shows the 4.x interface.
:::

## Dependency Injection

### [Autofac.Extras.Quartz](https://github.com/alphacloud/Autofac.Extras.Quartz)

Autofac integration.

## Dashboards

### [CrystalQuartz](https://github.com/guryanovev/CrystalQuartz)

A pluggable web UI, hosted inside the application whose scheduler it watches.

### [SilkierQuartz](https://github.com/MaiKeBing/SilkierQuartz)

Web management tools, with its own execution-history plugin and EF Core stores for that history.

::: warning Neither has a Quartz.NET 4.0 release yet
As of 2026-08-30, neither had published a release built against 4.0:

- SilkierQuartz 10.0.0 depends on `Quartz` 3.18.0.
- CrystalQuartz 7.3.0's Quartz 3 adapter is compiled against the 3.x interface.

Both call `IScheduler.GetMetaData()`, `IScheduler.GetCurrentlyExecutingJobs()` and `IsStarted` /
`InStandbyMode` / `IsShutdown`, all renamed or removed in 4.0; the
[migration guide appendix](../migration-guide.md#appendix-what-happened-to-a-name) lists the replacements. Both
bind to the host's `Quartz` assembly, so the mismatch fails when the dashboard is served, not at compile time.

[`Quartz.Dashboard`](dashboard.md), from this repository, is built against 4.0.
:::

## Schedules

### [NaturalCron.Quartz](https://github.com/hugoj0s3/NaturalCron)

Human-readable schedules. `WithNaturalCronSchedule(...)` replaces `WithCronSchedule(...)` on a `TriggerBuilder`
and takes a sentence, such as "Every day between monday and friday at 6:00pm", or a fluent builder. Cron
expressions keep working alongside it.
