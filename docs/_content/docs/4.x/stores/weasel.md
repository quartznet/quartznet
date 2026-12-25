---
title: Weasel schema management
description: Let Weasel, the schema tool of Marten and Wolverine, create and upgrade the Quartz tables.
moved_from: [/packages/weasel/]
---

If your app already uses Marten or Wolverine, [Weasel](https://weasel.jasperfx.net/) can manage the Quartz tables too. They are created and upgraded with the same commands as your own. Without that stack, use the [scripts or `ProvisionSchema()`](database.md).

```shell
dotnet add package Quartz.Weasel.PostgreSQL
```

<!-- snippet: sample_stores_weasel_setup -->
```csharp title="Program.cs"
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UsePostgres(connectionString);
    store.UseWeaselForPostgres();
}));
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

IHost host = builder.Build();

// Adds the commands db-apply, db-assert, db-patch and resources
return await host.RunJasperFxCommands(args);
```
<!-- endSnippet -->

The tables are now created and upgraded when the app starts, before any scheduler runs. Do not call `ProvisionSchema()` as well: that fails at startup.

| Database | Package | Methods |
|---|---|---|
| PostgreSQL | `Quartz.Weasel.PostgreSQL` | `UsePostgres`, `UseWeaselForPostgres` |
| SQL Server 2016 or later | `Quartz.Weasel.SqlServer` | `UseSqlServer`, `UseWeaselForSqlServer` |
| MySQL 8.0 or later (4.4) | `Quartz.Weasel.MySQL` | `UseMySqlConnector`, `UseWeaselForMySql` |
| Oracle (4.4) | `Quartz.Weasel.Oracle` | `UseOracle`, `UseWeaselForOracle` |
| Firebird 3 to 5 (4.4) | `Quartz.Weasel.Firebird` | `UseFirebird`, `UseWeaselForFirebird` |
| SQLite | `Quartz.Weasel.SQLite` | `UseSqlite`, `UseWeaselForSqlite` |

The packages need Quartz 4.3 or later, and Weasel 9.39 or later or Weasel 10 (4.9 and later). Another driver for the same database, such as `UseMySql`, is refused at startup.

## Apply at deployment instead

In production, turn off the change at startup and run a command:

<!-- snippet: sample_stores_weasel_production -->
```csharp
builder.Services.AddJasperFx(options =>
    options.Production.ResourceAutoCreate = AutoCreate.None);
```
<!-- endSnippet -->

```shell
dotnet run -- db-apply
```

If you forget the command, the store finds the missing table when it starts and names it.

| Command | What it does |
|---|---|
| `db-apply` | Applies all changes |
| `db-assert` | Fails when the database differs from what Quartz needs |
| `db-patch <file>` | Writes the SQL to a file, and the way back to a `.drop.sql` |
| `db-list` | Lists the databases, one for each scheduler |
| `resources setup`, `resources check` | The same as `db-apply` and `db-assert` |

Each scheduler counts as one database with its own name: `db-patch -d <name>` picks one. `resources clear` and `resources teardown` leave the Quartz tables alone.

The setting is `AutoCreate`. A value you set with `UseWeaselForPostgres(weasel => …)` wins, then the JasperFx profile as above, then `CreateOrUpdate`.

## What Weasel changes

| In the database | Weasel |
|---|---|
| A missing table, column, index or key | Creates it |
| An index with other columns than Quartz needs | Replaces it |
| An index that only 3.x used | Drops it |
| A column, index or key you added to a Quartz table | Keeps it |
| Your own tables | Does not look at them |
| A change that would need to drop a table | Refuses it |

Tables created by the scripts or by `ProvisionSchema()` are recognized, so you can switch to Weasel at any time. If applying fails, the app does not start. With `ResourceMigrationFailureMode` set to `ContinueOnFailures`, Weasel logs event 10003 and the store's own check decides.

## Schema and lock

The schema comes from the table prefix. Without one it is the usual default:

<!-- snippet: sample_stores_weasel_options -->
```csharp
store.ConfigureStore(options => options.TablePrefix = "quartz.qrtz_");
store.UseWeaselForPostgres(weasel => weasel.LockTimeout = TimeSpan.FromMinutes(5));
```
<!-- endSnippet -->

When several servers start together, they take turns:

| Database | Schema from the prefix | How servers take turns |
|---|---|---|
| PostgreSQL | Yes, else `public` | An advisory lock, `LockId` |
| SQL Server | Yes, else `dbo` | An application lock, `LockResource` |
| MySQL | Yes, as the database name | A user lock, `LockName`, for the whole server |
| Oracle | Yes, else the session's schema | No lock. A server that loses a race reads the tables again |
| Firebird | No, a dot is refused | As Oracle |
| SQLite | No | The file allows one writer |

`LockTimeout` is one minute. Quartz has lock names of its own, so it does not wait for Marten or Wolverine.

## Limits of each database

- **SQL Server:** memory-optimized tables are refused. Use their script.
- **MySQL:** 5.7 is not supported. A database named in the prefix is created when it is missing, which needs the `CREATE` privilege. Without one there, the connection string must name the database. If several databases on one server are changed at once, give each a `LockName`.
- **Oracle:** for tables in another user's schema, the login needs `CREATE ANY TABLE`, `ALTER ANY TABLE`, `CREATE ANY INDEX`, `SELECT ANY TABLE` and `SELECT ANY DICTIONARY`.
- **Firebird:** a prefix has at most 6 characters. Where Firebird 3 never opens the database, set `MaxIdentifierLength = 63` for up to 38. A UTF8 database needs a page size of 16384. A Quartz column you widened is refused.
- **SQLite:** some changes rebuild a table. Your rows, columns and indexes are kept, and a rebuild that fails changes nothing.

## Inside a Marten store

Marten can own the tables instead. Add them to its storage, and leave out `UseWeaselForPostgres()`:

<!-- Not a compiled sample: this repository does not reference Marten. -->

```csharp
builder.Services.AddMarten(connectionString).ApplyAllDatabaseChangesOnStartup();

builder.Services.ConfigureMarten((services, options) =>
    options.Storage.Add(QuartzPostgresFeatureSchema.ForScheduler(services)));
```

- Marten's own `AutoCreate` and lock then apply.
- Keep `ApplyAllDatabaseChangesOnStartup()`, or run `db-apply` before the first start. Otherwise the tables are missing and the scheduler does not start.
- Do not use `Storage.ExtendedSchemaObjects` for this. Marten's `CompletelyRemoveAllAsync` would then drop the tables.
- One Marten store can hold the tables of one scheduler.

## Move to Weasel 10

Marten 10 and Wolverine 7 use Weasel 10. Your Quartz code stays the same. Upgrade all `Weasel.*` packages, Marten and Wolverine in one step, because the versions cannot be mixed. These drivers move with them:

| Package | At least |
|---|---|
| `JasperFx` | 3.15.0 |
| `Npgsql` | 11.0.0. Remove `Multiplexing=true` from the connection string |
| `MySqlConnector` | 3.0.0 |
| `Microsoft.Data.SqlClient` | 7.1.2 |
| `Oracle.ManagedDataAccess.Core` | 23.26.401 |

Weasel's [migration guide](https://weasel.jasperfx.net/migration-guide-10) has the rest.

## Move from Weasel.Quartz.Postgres

[Weasel.Quartz.Postgres](https://github.com/Hawxy/Weasel.Quartz) was the first Weasel integration for Quartz.NET. The names of the tables are the same, so nothing is renamed or rebuilt.

1. Remove the package `Weasel.Quartz.Postgres`.
2. Replace `QuartzSchema.Create(…)` with `UseWeaselForPostgres()` on the store.
3. With Marten, replace `ExtendedSchemaObjects.AddRange(QuartzSchema.AllTables())` with the feature shown above.

:::caution[All servers in one deployment]
The old package drops columns it does not know. A server that still runs it would remove the columns of 4.x.
:::

## Next

- [Wolverine](../integrations/wolverine.md)
- [Set up a database store](database.md)
- [Tables and indexes](schema.md)
- [Database schema changes](../upgrade/schema/index.md)
