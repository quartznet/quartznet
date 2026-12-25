---
title: Publish trimmed or native AOT
description: What to change in your app so that Quartz.NET works after PublishTrimmed or PublishAot.
moved_from: [/how-tos/trimming-and-native-aot/]
---

Quartz.NET runs in trimmed and native apps, and its own packages report no trim warnings. Trimming removes code that is only reached by name, so three things must be said in code: the database driver, the job classes and your own data types.

<!-- snippet: sample_configuration_native_aot_program -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.UsePersistentStore(store =>
    {
        store.UseSqlite(SqliteFactory.Instance, connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
    });

    q.AddJsonTypeInfoResolver(AppJsonContext.Default);

    q.ScheduleJob<BuildReport>(trigger => trigger
        .WithIdentity("build-report")
        .WithCronSchedule("0 0 2 * * ?")
        .UsingInput(new ReportRequest("Daily sales", ReportFormat.Pdf)));
});
```
<!-- endSnippet -->

<!-- snippet: sample_configuration_native_aot_json_context -->
```csharp title="AppJsonContext.cs"
public enum ReportFormat { Csv, Pdf }

public sealed record ReportRequest(string Title, ReportFormat Format);

[JsonSerializable(typeof(ReportRequest))]
[JsonSerializable(typeof(ReportFormat))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
```
<!-- endSnippet -->

Then publish as usual:

```xml title="Digest.csproj"
<PropertyGroup>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

With `PublishTrimmed` or `PublishAot` in the project file, `dotnet run` applies the same rules. So you see most problems while you develop.

## Pass the driver's factory

`UseSqlServer(connectionString)` finds the driver by name, which fails at the start of a trimmed app. Pass the factory of the driver first:

| Database | Call |
|---|---|
| SQL Server | `UseSqlServer(SqlClientFactory.Instance, …)` |
| PostgreSQL | `UsePostgres(NpgsqlFactory.Instance, …)` |
| MySQL, MariaDB | `UseMySqlConnector(MySqlConnectorFactory.Instance, …)` |
| SQLite | `UseSqlite(SqliteFactory.Instance, …)` |

Oracle needs a few settings besides its factory. [Database drivers](../stores/drivers.md#trimmed-and-native-aot-apps) has them, and the other drivers.

### With a registered data source

If a `DbDataSource` is in the service container, for example from `AddNpgsqlDataSource` or Aspire, use these two calls:

<!-- snippet: sample_configuration_native_aot_data_source -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseDriverDelegate<PostgreSQLDelegate>();
    store.UseDataSource(db =>
    {
        db.Provider = DataSourceOptions.Providers.Npgsql;
        db.UseRegisteredDataSource = true;
    });
}));
```
<!-- endSnippet -->

The shorter `UsePostgres(db => db.UseRegisteredDataSource = true)` works as well, but the compiler warns about it.

## Register the job classes

The database stores the class name of each job. In a trimmed app, Quartz only finds classes that your code has registered. These calls register one:

- `ScheduleJob<T>`, `AddJob<T>` and `AddDeclaredJobs()` for [attributes](../jobs/attributes.md)
- `JobBuilder.Create<T>()` and `TriggerBuilder.Create<T>()`, once they have run

Add `AddJobType<T>()` for a class that is only named elsewhere: in a [schedule file](schedule-files.md), in the `Schedule` section, in a request to the [HTTP API](../http-api/index.md), or in a row that is already in the database.

<!-- snippet: sample_configuration_native_aot_job_type -->
```csharp
builder.AddQuartz(q => q.AddJobType<BuildReport>());
```
<!-- endSnippet -->

This includes the jobs in the package `Quartz.Jobs`, and `NoOpJob`.

:::caution[A missing class shows up at the first run]
A stored job of an unregistered class loads and is listed. Its first run fails with a `TypeLoadException` that names the call to add, and the trigger goes to the `ERROR` state.
:::

If you wrap one of these calls in a generic method of your own, annotate its type parameter as the compiler warning says.

## Describe your own data types

A trimmed app has no reflection in `System.Text.Json`. Your own types therefore need a [source-generated context](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/source-generation), given to `AddJsonTypeInfoResolver` as above. This applies to:

- the input of an `IJob<TInput>`, also with the in-memory store
- an enum or a class of yours in the [job data](../jobs/data.md), with a database store

Call it once for each context. Without trimming it changes nothing, so leave it in. In an app with several schedulers, it applies to the one you call it on.

Triggers, calendars and job data of simple types need nothing: `string`, `bool`, `char`, numbers, `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `Guid` and `Dictionary<string, string>`. For your own trigger or calendar class, see [Serialization](../stores/serialization.md#custom-calendars-and-triggers).

An object in the job data comes back as a `Dictionary<string, string>` of its members. A collection in it is refused. A typed input comes back as its own type, so prefer that.

:::caution[Do not turn reflection back on]
`JsonSerializerIsReflectionEnabledByDefault` does not help. The trimmer has already removed what reflection needs.
:::

## Configuration

The `Quartz` section of `appsettings.json` works without changes. Of the flat [`quartz.*` keys](../reference/property-keys.md), those with a plain value work. Those that name a class are refused at the start, and the message names the call to use instead.

## Job data on properties

Quartz can set the public properties of a job from its data. In a trimmed app, these conversions remain:

| From | To |
|---|---|
| `string` | Numbers, `bool`, `char`, enums, `Guid`, `Uri`, date and time types, and their nullable forms |
| A number | Another number, an enum, `string` |
| An enum | `string`, a number |
| `bool`, `char`, `Guid`, `TimeSpan`, `Uri` | `string` |

For any other pair, such as a `string` to a `Version`, the property keeps the value from the constructor. Look for warning `4009` in the log. An enum with its own `[TypeConverter]` counts as "any other" too.

## Bring the old behavior back

Three properties in the project file turn the lookup by name on again:

```xml title="Digest.csproj"
<PropertyGroup>
  <QuartzTypeNameResolutionSupport>true</QuartzTypeNameResolutionSupport>
  <QuartzLegacyComponentKeysSupport>true</QuartzLegacyComponentKeysSupport>
  <QuartzJobDataTypeConverterSupport>true</QuartzJobDataTypeConverterSupport>
</PropertyGroup>
```

| Property | Allows |
|---|---|
| `QuartzTypeNameResolutionSupport` | Job classes and drivers found by name |
| `QuartzLegacyComponentKeysSupport` | `quartz.*` keys that name a class |
| `QuartzJobDataTypeConverterSupport` | Job data converted with a `TypeConverter` |

They are `true` by default, and `false` when you publish trimmed or native. With `true`, the publish reports `IL2026` warnings, and rightly so: the class may be gone, and you only find out at run time. Prefer registering.

## Packages

| Package | Trimmed | Native AOT |
|---|---|---|
| `Quartz`, `Quartz.Jobs`, `Quartz.Plugins`, `Quartz.Plugins.TimeZoneConverter` | Yes | Yes |
| `Quartz.AspNetCore`, `Quartz.HttpClient`, `Quartz.Mcp`, `Quartz.Dashboard.Agent` | Yes | Yes |
| `Quartz.Weasel.SQLite` | Yes | Yes |
| `Quartz.Weasel` for other databases, `Quartz.Extensions.Redis`, `Quartz.Aspire`, `Quartz.EntityFrameworkCore` | Yes | Not tested |
| `Quartz.Serialization.Newtonsoft`, `Quartz.Dashboard` | **No** | **No** |

- Instead of the Newtonsoft serializer, use the built-in one. See [Serialization](../stores/serialization.md) for a database that has old data.
- To see a trimmed app in the dashboard, run the dashboard in another process and connect the app with the [agent](../dashboard/agent.md).
- `Quartz.Aspire` reports a warning where you call `AddQuartzPersistentStore`, because it names the driver.

## Check the result

A publish without warnings can still lack a class, so start the published app and let each job run once, against a real database. To see every warning rather than one per package:

```xml
<TrimmerSingleWarn>false</TrimmerSingleWarn>
```

Your driver may report warnings of its own. If a warning names a member of Quartz and the three properties are not set, [report it](https://github.com/quartznet/quartznet/issues).

## Next

- [Database drivers](../stores/drivers.md)
- [Job data and input](../jobs/data.md)
- [Serialization](../stores/serialization.md)
- [Attributes](../jobs/attributes.md): job registration generated by the compiler
