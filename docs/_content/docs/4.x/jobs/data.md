---
title: Job data
description: Give a job typed input, named values or a memory of its last run.
moved_from: [/tutorial/job-data-map/]
---

Declare the input as a type. The job gets it as a parameter, and the compiler checks both sides:

<!-- snippet: sample_jobs_data_typed_job -->
```csharp
public sealed record ReportRequest(string Region, int Days);

public sealed class SendReport(IReports reports) : IJob<ReportRequest>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        ReportRequest input,
        CancellationToken cancellationToken = default)
    {
        return reports.Send(input.Region, input.Days, cancellationToken);
    }
}
```
<!-- endSnippet -->

Put the input on the trigger. One job can then run with several inputs:

<!-- snippet: sample_jobs_data_typed_schedule -->
```csharp
builder.AddQuartz(q =>
{
    q.AddJob<SendReport>(job => job
        .WithIdentity("send-report")
        .StoreDurably());

    q.AddTrigger<SendReport>(trigger => trigger
        .ForJob("send-report")
        .WithIdentity("send-report-emea")
        .UsingInput(new ReportRequest("emea", 7))
        .WithCronSchedule("0 0 7 ? * MON"));

    q.AddTrigger<SendReport>(trigger => trigger
        .ForJob("send-report")
        .WithIdentity("send-report-apac")
        .UsingInput(new ReportRequest("apac", 30))
        .WithCronSchedule("0 0 7 1 * ?"));
});
```
<!-- endSnippet -->

For a single run, pass the input to [`ScheduleJob<TJob, TInput>`](run-once.md).

- Quartz stores the input as JSON text, so it works with every store and serializer.
- An input on the trigger wins over an input on the job.
- A run without an input fails with a `SchedulerException`. It never starts with an empty value.
- A job that is not an `IJob<TInput>` can read the input with `context.GetInput<T>()`.
- The type of the variable decides what is stored. If you hold the input as a base type, name the real one: `UsingInput<SendReport, ReportRequest>(value)`.
- An app published trimmed or as native AOT must [declare its input types](../configuration/native-aot.md).

:::caution[Changing an input type]
Stored triggers keep the old JSON. Add optional properties freely. Before you rename or remove one, make sure that no waiting trigger needs it.
:::

## Use named values

For one or two simple values, a job can read a [](api:Quartz.JobDataMap) instead:

<!-- snippet: sample_jobs_data_map_job -->
```csharp
public sealed class ExportOrders(IReports reports) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        JobDataMap data = context.MergedJobDataMap;
        string region = data.GetString("region") ?? "emea";
        int days = data.GetInt("days");

        return reports.Send(region, days, cancellationToken);
    }
}
```
<!-- endSnippet -->

The job and the trigger each have a map. `MergedJobDataMap` holds both, and the trigger wins when a key is in both:

<!-- snippet: sample_jobs_data_map_schedule -->
```csharp
builder.AddQuartz(q =>
{
    q.AddJob<ExportOrders>(job => job
        .WithIdentity("export-orders")
        .UsingJobData("days", "7"));

    q.AddTrigger<ExportOrders>(trigger => trigger
        .ForJob("export-orders")
        .WithIdentity("export-orders-apac")
        .UsingJobData("region", "apac")
        .UsingJobData("days", "30") // wins over the job's 7
        .WithCronSchedule("0 0 2 * * ?"));
});
```
<!-- endSnippet -->

The merged map is a copy for this run. What you write to it is lost.

### Read values

| Method | Missing key | Wrong type |
|---|---|---|
| `GetInt`, `GetLong`, `GetDouble`, `GetFloat`, `GetBoolean`, `GetDateTimeOffset` | Throws | Throws |
| `GetString` | `null` | `null` |
| `Get<T>` | `KeyNotFoundException` | `InvalidCastException` |
| `TryGetInt`, `TryGet<T>` and the other `TryGet…` | `false` | `false` |
| `GetValueOrDefault<T>` | The default | The default |

A value stored as text is parsed, so `GetInt` reads both `30` and `"30"`. The reverse is not true: `GetString` returns `null` for a stored number.

### Write values as text

`PutAsString` writes dates, times, GUIDs and numbers in a form that reads back unchanged in every culture:

<!-- snippet: sample_jobs_data_put_as_string -->
```csharp
data.PutAsString("batchId", batchId);
data.PutAsString("window", TimeSpan.FromHours(6));

Guid batch = data.Get<Guid>("batchId");
TimeSpan window = data.Get<TimeSpan>("window");
```
<!-- endSnippet -->

## Set properties of the job {#properties}

A public property with a public setter and the name of a key is set before `Execute` runs:

<!-- snippet: sample_jobs_data_properties -->
```csharp
public sealed class ExportOrders(IReports reports) : IJob
{
    public string Region { get; set; } = "emea";

    public int Days { get; set; } = 7;

    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return reports.Send(Region, Days, cancellationToken);
    }
}
```
<!-- endSnippet -->

Name the property when you schedule, and a rename becomes a compile error instead of a value that is silently ignored:

<!-- snippet: sample_jobs_data_properties_schedule -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<ExportOrders>(trigger => trigger
    .WithIdentity("export-orders-apac")
    .UsingJobData(job => job.Region, "apac")
    .WithCronSchedule("0 0 2 * * ?")));
```
<!-- endSnippet -->

A key without a matching property is ignored, and so is a value that does not convert. To get a warning or an error instead, derive a job factory from [](api:Quartz.Impl.MicrosoftDependencyInjectionJobFactory), set its `PropertyMismatchBehavior` to `Warn` or `Throw`, and register it with `UseJobFactory<T>()`.

## Remember something between runs {#persist}

With `[PersistJobDataAfterExecution]`, Quartz saves the job's own map after each run, also after one that threw:

<!-- snippet: sample_jobs_data_persist -->
```csharp
[PersistJobDataAfterExecution]
[DisallowConcurrentExecution]
public sealed class CopyOrders(IOrderFeed feed) : IJob
{
    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        JobDataMap data = context.JobDetail.JobDataMap;
        DateTimeOffset? since = data.TryGetDateTimeOffset("copiedUntil", out DateTimeOffset last)
            ? last
            : null;

        DateTimeOffset until = await feed.CopySince(since, cancellationToken);
        data.PutAsString("copiedUntil", until);
    }
}
```
<!-- endSnippet -->

- Write to `context.JobDetail.JobDataMap`, not to the merged map.
- Always add `[DisallowConcurrentExecution]`. Otherwise two runs overwrite each other's values.
- If you change an object inside the map, set `data[SchedulerConstants.ForceJobDataMapDirty] = "true"`. Quartz does not notice such a change by itself.

## Store data as text {#strings}

With a database store, turn on `StoreJobDataAsStrings` when you start a project:

<!-- snippet: sample_jobs_data_store_as_strings -->
```csharp
builder.AddQuartz(q => q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
}));
```
<!-- endSnippet -->

The data is then readable in the database, and a changed class cannot make it unreadable. In return, every value in a map must be a string. Typed inputs already are.

Without it, a map can hold text, numbers, `bool`, `char`, dates and times, `Guid`, enums and `Dictionary<string, string>`. Any other type is refused when you schedule the job. [Job data serialization](../stores/serialization.md) shows how to add your own types, and what to check before you turn the option on for existing data.

## What to keep out

:::caution[No secrets in job data]
Job data is in the database, its backups, the dashboard and the HTTP API. Get passwords, tokens and connection strings from configuration or a secret store.
:::

- **Large values.** Store an id and load the rest in the job. The data is read at each run and may be old by then.
- **Services and connections.** Take them in the job's constructor.
- **Settings for all jobs.** Use your app's options.

## Next

- [Run a job once](run-once.md)
- [Job data serialization](../stores/serialization.md)
- [Rename or move a job class](rename.md)
