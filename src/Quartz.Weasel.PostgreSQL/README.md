# Quartz.Weasel.PostgreSQL

[Quartz.Weasel.PostgreSQL](https://www.nuget.org/packages/Quartz.Weasel.PostgreSQL) hands a PostgreSQL job
store's schema to [Weasel](https://weasel.jasperfx.net/). Weasel then creates and migrates Quartz's tables
at startup and from JasperFx's `db-apply`, `db-assert`, `db-patch` and `resources` commands.

## Installation

```shell
dotnet add package Quartz.Weasel.PostgreSQL
```

## Usage

<!-- snippet: sample_readme_weasel_postgres -->
```csharp
builder.Services.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UsePostgres(connectionString);
    store.UseWeaselForPostgres();
}));
```
<!-- endSnippet -->

* Weasel 9.39.0 or later, and Weasel 10, the major Marten 10 and Wolverine 7 are built on.
* The tables are add-only: columns, indexes and foreign keys you added to them are kept.
* Every apply takes a PostgreSQL advisory lock first, `0x5152545A` unless you set another.
* To let a Marten store own the tables instead, add `QuartzPostgresFeatureSchema.ForScheduler(services)` to
  `opts.Storage` and leave `UseWeaselForPostgres()` out.

[Weasel.Quartz.Postgres](https://github.com/Hawxy/Weasel.Quartz) was the first Weasel integration for
Quartz.NET — thanks to Jaedyn for building it.

## Documentation

<https://www.quartz-scheduler.net/documentation/quartz-4.x/packages/weasel.html>
