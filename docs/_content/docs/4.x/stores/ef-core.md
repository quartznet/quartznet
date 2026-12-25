---
title: EF Core migrations
description: Create and upgrade the Quartz tables with the migrations of your own DbContext.
moved_from: [/packages/entity-framework-core/]
---

`Quartz.EntityFrameworkCore` adds the Quartz tables to your `DbContext`. `dotnet ef` then creates them with your own tables, and upgrades them when you upgrade Quartz. It needs Quartz 4.9 and EF Core 10 or later.

EF Core only manages the tables. The store still reads and writes them itself, so [set up the store](database.md) as usual, without `ProvisionSchema()`.

## 1. Add the tables to your model

```shell
dotnet add package Quartz.EntityFrameworkCore
```

<!-- snippet: sample_efcore_dbcontext -->
```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // your own entities, then Quartz's tables: the dialect follows the context's provider
        modelBuilder.AddQuartzTables(Database.ProviderName);
    }
}
```
<!-- endSnippet -->

## 2. Create the migration

```shell
dotnet ef migrations add AddQuartz
```

Add one line at the end of its `Up` method:

<!-- snippet: sample_efcore_first_migration -->
```csharp
public partial class AddQuartz : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ... the CreateTable and CreateIndex calls dotnet ef wrote ...

        // what the model cannot say: SQLite's delete triggers, MySQL's descending index column
        migrationBuilder.CompleteQuartzSchema();
    }
}
```
<!-- endSnippet -->

It adds what a model cannot express: triggers on SQLite and a sort direction on MySQL. On the other databases it does nothing, so you can always call it.

## 3. Apply it

```shell
dotnet ef database update
```

## Upgrade Quartz

Keep this package on the same version as `Quartz`. After an upgrade, add a migration and apply it before you deploy:

```shell
dotnet ef migrations add UpgradeQuartz
```

If a release changed the tables and you forget this, `Migrate()` throws `PendingModelChangesWarning`. Within 4.x, these migrations only add columns, tables and indexes, so servers on the previous minor version keep working.

## Use a schema or another prefix

<!-- snippet: sample_efcore_schema -->
```csharp
modelBuilder.AddQuartzTables(Database.ProviderName, tables =>
{
    tables.Schema = "quartz";      // PostgreSQL and SQL Server; unset: the model's default schema
    tables.TablePrefix = "QRTZ_";  // the default
});
```
<!-- endSnippet -->

Give the store the same name, as schema, dot, prefix:

<!-- snippet: sample_stores_efcore_store -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.ConfigureStore(options => options.TablePrefix = "quartz.QRTZ_");
}));
```
<!-- endSnippet -->

| Option | Default | Notes |
|---|---|---|
| `TablePrefix` | `QRTZ_` | Start of every table and index name |
| `Schema` | The model's default schema | PostgreSQL and SQL Server only |
| `MaxIdentifierLength` | 31 | Firebird only. Set 63 when Firebird 3 never opens the database |

Pass the same options to `CompleteQuartzSchema`. For two schedulers with two prefixes, call `AddQuartzTables` twice.

## When the tables already exist

If the scripts, `ProvisionSchema()` or Weasel created them, record the first migration without running it:

1. Bring the tables to the version of your package with the [upgrade scripts](../upgrade/schema/index.md).
2. Run `dotnet ef migrations add AddQuartz` with no other change in your model.
3. Empty its `Up` and `Down` methods.
4. Run `dotnet ef database update`.

Later migrations then only add what is new. Your constraints keep the names from the scripts, which does no harm.

## Databases

| Database | EF Core provider | Notes |
|---|---|---|
| SQL Server | `Microsoft.EntityFrameworkCore.SqlServer` | |
| PostgreSQL | `Npgsql.EntityFrameworkCore.PostgreSQL` | |
| MySQL | `MySql.EntityFrameworkCore` | |
| SQLite | `Microsoft.EntityFrameworkCore.Sqlite` | If your own migration changes a column of a Quartz table, end it with `CompleteQuartzSchema()` |
| Oracle | `Oracle.EntityFrameworkCore` | The tables go into the schema of the user who migrates |
| Firebird 3 to 5 | `FirebirdSql.EntityFrameworkCore.Firebird` | A prefix has at most 6 characters, or 38 with `MaxIdentifierLength = 63`. `script --idempotent` is not supported |

:::caution[Oracle: migrate from one place]
The Oracle provider takes no lock while it migrates. Do not call `Migrate()` when each server starts. Run `dotnet ef database update` or a migration bundle once, as a step of your deployment.
:::

## Move from AppAny

This package replaces [AppAny.Quartz.EntityFrameworkCore.Migrations](https://github.com/appany/AppAny.Quartz.EntityFrameworkCore.Migrations), which had EF Core migrations for Quartz first. The table names stay the same, and no table is rebuilt.

1. Upgrade AppAny to 0.6.3 and apply its migrations.
2. Replace its `AddQuartz` call in your model with `AddQuartzTables`. On PostgreSQL and SQL Server, set `Schema = "quartz"`, which is AppAny's default.
3. Remove the AppAny packages.
4. Run `dotnet ef migrations add MoveToQuartzEntityFrameworkCore` and replace what it wrote:

   <!-- snippet: sample_efcore_move -->
   ```csharp
   public partial class MoveToQuartzEntityFrameworkCore : Migration
   {
       protected override void Up(MigrationBuilder migrationBuilder)
       {
           // replaces everything dotnet ef wrote here; the options are AddQuartzTables's,
           // and Schema is for PostgreSQL and SQL Server only
           migrationBuilder.MoveQuartzTablesFromAppAny(tables => tables.Schema = "quartz");
       }
   
       // one-way: what dotnet ef wrote here would undo the repairs, and rebuild every table on SQLite
       protected override void Down(MigrationBuilder migrationBuilder)
       {
       }
   }
   ```
   <!-- endSnippet -->

5. Stop the schedulers and run `dotnet ef database update`.

The move also repairs what AppAny had wrong, such as missing indexes. On SQL Server it makes three columns nullable, without which calendar-interval and recurrence triggers cannot be stored.

:::caution[Columns newer than 4.9]
The move brings the tables to 4.9 only. On Quartz 4.10 or later, keep the `AddColumn` calls for `QRTZ_EXECUTION_HISTORY` that `dotnet ef` wrote: `REQUESTED_BY`, `ITEMS`, `ITEM_COUNT` and `FAILED_ITEM_COUNT`. Put them after the move. Without them, a store with `UseExecutionHistory()` does not start.
:::

The move is one way, so leave `Down` empty.

## Next

- [Set up a database store](database.md)
- [Schedule in your own transaction](transactions.md) of EF Core
- [Tables and indexes](schema.md)
- [Database schema changes](../upgrade/schema/index.md)
