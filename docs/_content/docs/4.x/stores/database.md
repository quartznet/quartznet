---
title: Set up a database store
description: Keep jobs, triggers and history in your database, in four steps.
---

With a database store, schedules survive a restart and several servers can share the work. This is the setup to start from:

<!-- snippet: sample_stores_database_recommended -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.ConfigureScheduler(options => options.InstanceName = "orders");

    q.UsePersistentStore(store =>
    {
        store.UsePostgres(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseClustering();
        store.UseExecutionHistory();

        if (builder.Environment.IsDevelopment())
        {
            store.ProvisionSchema();
        }
    });
});

builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

| Line | Why |
|---|---|
| `InstanceName` | Every row in the database belongs to this name. Choose it once: under a new name, the scheduler no longer finds its jobs |
| `StoreJobDataAsStrings` | [Job data](serialization.md) stays readable and survives changes to your classes. Set it the same in every process |
| `UseClustering` | Several servers [share the work](../operations/clustering.md). Leave it out with SQLite |
| `UseExecutionHistory` | Keeps the [history](../operations/history.md) in the database, for all servers (4.2 and later) |
| `ProvisionSchema` | Creates the tables during development |

## 1. Add the driver

Quartz does not bring a database driver. Without the package, your app compiles but the scheduler fails to start, with a message that names it.

::::tabs[Database]

:::tab[SQL Server]

```shell
dotnet add package Microsoft.Data.SqlClient
```

<!-- snippet: sample_stores_database_sqlserver -->
```csharp
store.UseSqlServer(connectionString);
```
<!-- endSnippet -->

:::

:::tab[PostgreSQL]

```shell
dotnet add package Npgsql
```

<!-- snippet: sample_stores_database_postgres -->
```csharp
store.UsePostgres(connectionString);
```
<!-- endSnippet -->

:::

:::tab[MySQL]

```shell
dotnet add package MySqlConnector
```

<!-- snippet: sample_stores_database_mysql -->
```csharp
store.UseMySqlConnector(connectionString);
```
<!-- endSnippet -->

:::

:::tab[Oracle]

```shell
dotnet add package Oracle.ManagedDataAccess.Core
```

<!-- snippet: sample_stores_database_oracle -->
```csharp
store.UseOracle(connectionString);
```
<!-- endSnippet -->

:::

:::tab[SQLite]

```shell
dotnet add package Microsoft.Data.Sqlite
```

<!-- snippet: sample_stores_database_sqlite -->
```csharp
store.UseSqlite("Data Source=quartz.db");
```
<!-- endSnippet -->

:::

:::tab[Firebird]

```shell
dotnet add package FirebirdSql.Data.FirebirdClient
```

<!-- snippet: sample_stores_database_firebird -->
```csharp
store.UseFirebird(connectionString);
```
<!-- endSnippet -->

:::

::::

[Database drivers and connections](drivers.md) covers named connection strings, a `DbDataSource` from your container, and other drivers.

## 2. Create the tables

| Where | How |
|---|---|
| Development and tests | `ProvisionSchema()`, as above |
| Production | The script for your database, from [`database/tables`](https://github.com/quartznet/quartznet/tree/main/database/tables) |
| An app with EF Core | [EF Core migrations](ef-core.md) |
| An app with Marten or Wolverine | [Weasel](weasel.md) |

:::caution[The scripts delete existing tables]
Each script first drops the Quartz tables, with all jobs in them. To keep them, set `DropDb` to `0` at the top of the script. The SQLite script has no such switch: delete its marked `DROP` section.
:::

In the SQL Server script, replace `[enter_db_name_here]` with the name of your database.

`ProvisionSchema()` needs the permission to create tables. It only creates what is missing, so it is safe to run again and on several servers at once. It never changes a table, so it cannot upgrade one.

## 3. Start the app

The store checks its tables when it starts. If a table or a column is missing, the scheduler refuses to start and names it. The setting is `SchemaProvisioning`:

| Value | At startup |
|---|---|
| `Validate` | Checks the tables and the columns that 4.x added. The default |
| `CreateIfMissing` | Creates what is missing, then checks. `ProvisionSchema()` sets this |
| `None` | Does nothing. A missing table fails the first statement that needs it |

## 4. Name what you schedule

A database store keeps triggers between starts and recognizes them by name. Give every trigger a name with `WithIdentity`. Otherwise each start adds another one, and the job runs once more for each.

At every start, the jobs and triggers in your code replace the stored ones with the same name. [What a restart changes](../configuration/restarts.md) says what is kept.

## Upgrade the tables

A new release of Quartz can add columns or tables. Run its scripts before you deploy it: [Database schema changes](../upgrade/schema/index.md) lists them.

A database from Quartz 3.x is refused until you [upgrade it](../upgrade/schema/from-3x.md).

## Options

Set them with `store.ConfigureStore(…)`, or in the section `Quartz:JobStore` of your configuration. These are the ones to know:

| Option | Default | Meaning |
|---|---|---|
| `TablePrefix` | `QRTZ_` | Start of each table name, and the schema when there is one |
| `MisfireThreshold` | 1 minute | How late a run may start before it is a [misfire](../triggers/misfires.md) |
| `CommandTimeout` | The driver's | Time limit for each statement. See [Database timeouts](../operations/timeouts.md) |
| `AcceptEnlistedTransactions` | `false` | Lets you [schedule in your own transaction](transactions.md) |

[Database store options](../reference/configuration/database.md) lists all of them.

To put the tables into a schema of their own, name it in the prefix. The scripts and the prefix must agree:

<!-- snippet: sample_stores_database_prefix -->
```csharp
store.ConfigureStore(options => options.TablePrefix = "quartz.QRTZ_");
```
<!-- endSnippet -->

:::caution[One name, one cluster]
Schedulers with the same `InstanceName` in one database take each other's triggers. That is what a cluster does, and it is only safe when all of them call `UseClustering()`. Give unrelated apps different names.
:::

## Limits

- **SQLite** cannot be clustered: `UseClustering()` with it fails at startup. A relative path such as `quartz.db` depends on the directory the app starts in.
- **SQL Server** needs [one database option](schema.md#sql-server-read_committed_snapshot) for the best throughput in a cluster.
- **Oracle and Firebird** can count text in bytes. See [Text length](schema.md#text-length-on-oracle-and-firebird).
- **SQL Server before 2016** needs the script `tables_sqlServer_Below2016.sql`. `ProvisionSchema()` does not work there.
- **SQL Server memory-optimized tables** have a script of their own, `tables_sqlServerMOT.sql`. They also need `UseLockHandler<SqlServerMemoryOptimizedUpdateRowLockHandler>()`, and `ProvisionSchema()` does not create them.

## Next

- [Clustering](../operations/clustering.md)
- [Size the pools](../operations/sizing.md): connections and threads
- [Execution history](../operations/history.md)
- [Before you go live](../operations/index.md)
