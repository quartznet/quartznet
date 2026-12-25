---
title: Database drivers and connections
description: Choose a driver and say where the store gets its connections.
---

A `Use…` method chooses both the SQL dialect and the driver. Add the driver's package to your app yourself.

| Method | Database | Package |
|---|---|---|
| `UseSqlServer` | SQL Server, Azure SQL | `Microsoft.Data.SqlClient` |
| `UsePostgres` | PostgreSQL | `Npgsql` |
| `UseMySqlConnector` | MySQL | `MySqlConnector` |
| `UseMySql` | MySQL, Oracle's driver | `MySql.Data` |
| `UseOracle` | Oracle | `Oracle.ManagedDataAccess.Core` |
| `UseFirebird` | Firebird | `FirebirdSql.Data.FirebirdClient` |
| `UseSqlite` | SQLite | `Microsoft.Data.Sqlite` |
| `UseSystemDataSqlite` | SQLite, older driver | `System.Data.SQLite.Core` |
| `UseGenericDatabase` | Any other | The one you describe |

If the package is missing, the scheduler fails to start:

```text
System.ArgumentException: Provider 'Npgsql' needs the Npgsql package: dotnet add package Npgsql.
```

## Use a connection string from configuration

<!-- snippet: sample_stores_drivers_connection_string_name -->
```csharp
store.UseSqlServer(db => db.ConnectionStringName = "Scheduler");
```
<!-- endSnippet -->

The name is looked up in `ConnectionStrings`. If you also set `ConnectionString`, that one wins.

## Use a registered DbDataSource

When your app already registers a `DbDataSource`, for example with `AddNpgsqlDataSource`, let the store use it. Its pool, logging and credentials then apply to Quartz as well.

<!-- snippet: sample_stores_drivers_registered -->
```csharp
store.UsePostgres(db => db.UseRegisteredDataSource = true);
```
<!-- endSnippet -->

With several data sources in the container, name the key of the right one:

<!-- snippet: sample_stores_drivers_keyed -->
```csharp
store.UsePostgres(db => db.DataSourceServiceKey = "scheduler");
```
<!-- endSnippet -->

`DataSourceFactory` takes a function that returns a `DbDataSource`, and wins over both.

## Trimmed and native AOT apps

The methods above find the driver by the name of its types, which trimming removes. Pass the driver's factory instead:

<!-- snippet: sample_stores_drivers_factory -->
```csharp
store.UseSqlite(SqliteFactory.Instance, connectionString);
```
<!-- endSnippet -->

Every method has this overload. A registered `DbDataSource` works too.

:::caution[Oracle needs more than the factory]
Use the overload of `UseOracle` that also takes `configureCommand`, `configureBinaryParameter` and `configureLargeTextParameter`. Set `BindByName = true`, `OracleDbType.Blob` and `OracleDbType.Clob` in them. Without the first, the store reads the wrong columns.
:::

[Publish trimmed or native AOT](../configuration/native-aot.md) covers the rest of the app.

## Use another driver

Describe a driver that Quartz does not know:

<!-- snippet: sample_stores_drivers_described -->
```csharp
store.UseGenericDatabase(acmeFactory, connectionString, new DbMetadata
{
    ProductName = "Acme Database",
    ParameterNamePrefix = "@",
    UseParameterNamePrefixInParameterCollection = true,
    BindByName = true,
});
```
<!-- endSnippet -->

`UseGenericDatabase` writes portable SQL that cannot limit a result, so it reads every candidate trigger. `ProvisionSchema()` does not work with it: adapt one of the [table scripts](database.md#2-create-the-tables). With many triggers, [write a delegate for your database](../extend/database.md).

## Create the connections yourself

For anything a `DbDataSource` cannot do, implement `IDbProvider`:

<!-- snippet: sample_stores_drivers_provider -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);               // the SQL dialect
    store.UseConnectionProvider<RotatingDbProvider>();  // the connections
}));
```
<!-- endSnippet -->

It replaces the connections of the `Use…` method, whichever you call first.

## PostgreSQL: save a round trip

Npgsql sends `DISCARD ALL` each time a connection returns to the pool. PostgreSQL counts it as a transaction, so you see about twice as many as Quartz opens. Turn it off in the connection string:

```text
Host=db;Database=quartz;Username=quartz;No Reset On Close=true
```

Do this only when nothing but Quartz uses the connection string. Settings that other code makes on a connection would stay on it.

## Next

- [Set up a database store](database.md)
- [Size the pools](../operations/sizing.md)
- [Database timeouts and retries](../operations/timeouts.md)
- [Database store options](../reference/configuration/database.md)
