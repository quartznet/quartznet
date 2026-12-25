---
title: .NET client
description: Control a scheduler in another process through the same IScheduler interface.
moved_from: [/packages/http-client/]
---

`Quartz.HttpClient` gives you an [`IScheduler`](api:Quartz.IScheduler) whose calls go to the [HTTP API](index.md) of another app. Use it to run, pause and inspect jobs that live elsewhere. The jobs run in that app, never in yours.

## Register the client

```shell
dotnet add package Quartz.HttpClient
```

<!-- snippet: sample_http_api_client_register -->
```csharp title="Program.cs"
builder.Services.AddTransient<BearerTokenHandler>();

builder.Services
    .AddHttpClient("reports", client =>
    {
        // the site plus the API path, with a slash at the end
        client.BaseAddress = new Uri("https://reports.example.com/quartz-api/");
        client.Timeout = TimeSpan.FromSeconds(10);
    })
    .AddHttpMessageHandler<BearerTokenHandler>();

builder.Services.AddQuartzHttpClient(
    schedulerName: "Reports",
    httpClientName: "reports");
```
<!-- endSnippet -->

- **The address** is the site plus the API path, and ends with a slash. Without the slash, you get an `ArgumentException`.
- **The scheduler name** is the one the other app uses. `GET /quartz-api/schedulers` lists the names. With a wrong name, every call fails with a `404`.

Then inject the scheduler as usual:

<!-- snippet: sample_http_api_client_use -->
```csharp
public sealed class ReportOperations(IScheduler scheduler)
{
    public async ValueTask RunNow(CancellationToken cancellationToken)
    {
        await scheduler.TriggerJob(
            new JobKey("nightly-report", "reports"),
            cancellationToken: cancellationToken);
    }
}
```
<!-- endSnippet -->

## Sign in

The client sends what your `HttpClient` sends. Add the token in a handler, so that it is fresh on each request:

<!-- snippet: sample_http_api_client_token -->
```csharp
public sealed class BearerTokenHandler(ITokenSource tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string token = await tokens.GetToken(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
```
<!-- endSnippet -->

`ITokenSource` stands for your own way to get a token. The [role](../operations/security.md) of that token decides what the client may do.

:::caution[Take care with automatic retries]
A handler that repeats failed requests can run a job twice: the first request may have arrived although its answer did not. Retry reads only.
:::

## Options

| Option | Default | What it does |
|---|---|---|
| `SchedulerName` | required | The scheduler in the other app |
| `HttpClientName` | none | The named `HttpClient` to use |
| `CreateHttpClient` | none | Creates the `HttpClient` instead |
| `JsonSerializerOptions` | none | Your JSON settings. Quartz adds its own converters to a copy |
| `Target` | none | A name in your app, for two schedulers with the same name (4.5 and later) |
| `GatewayTarget` | none | A scheduler [behind a dashboard host](#through-the-dashboard-host) (4.9 and later) |

Set exactly one of `HttpClientName` and `CreateHttpClient`.

## Several schedulers

Each client is registered under its scheduler name as a key. The first one is also the plain `IScheduler`, unless your app has a scheduler of its own.

With a local scheduler, register that first. The other order throws:

<!-- snippet: sample_http_api_client_beside_local -->
```csharp
builder.AddQuartz(q => q.AddDeclaredJobs());                // IScheduler
builder.Services.AddQuartzHttpClient("Reports", "reports"); // by its key only
```
<!-- endSnippet -->

<!-- snippet: sample_http_api_client_keyed -->
```csharp
public sealed class ReportController(
    [FromKeyedServices("Reports")] IScheduler reports);
```
<!-- endSnippet -->

Two apps often use the same scheduler name. Give each client a `Target`, such as `w1`, and that becomes its key: `[FromKeyedServices("w1")]`. The name may not contain `/` or `+`.

## Without a container

<!-- snippet: sample_http_api_client_without_container -->
```csharp
using HttpClient http = new()
{
    BaseAddress = new Uri("https://reports.example.com/quartz-api/")
};
IScheduler scheduler = new HttpScheduler("Reports", http);

await scheduler.TriggerJob(new JobKey("nightly-report", "reports"));
```
<!-- endSnippet -->

For [your own trigger and calendar types](#your-own-trigger-and-calendar-types), pass a `SystemTextJsonSerializerRegistry` to the constructor.

## Through the dashboard host

One [dashboard host](../dashboard/host.md) can pass your calls on to the schedulers it shows. You then need one address and one token for all of them:

<!-- snippet: sample_http_api_client_gateway -->
```csharp
// The scheduler the dashboard host lists as w1/QuartzScheduler
builder.Services.AddQuartzHttpClient(options =>
{
    options.SchedulerName = "QuartzScheduler";
    options.GatewayTarget = "w1";
    options.HttpClientName = "quartz-host";
});
```
<!-- endSnippet -->

`GatewayTarget` goes to the host as [`?target=`](targets.md), so the errors of that page apply. The host must be 4.9 or later: an older one ignores the target and changes its own scheduler.

## What differs from a local scheduler

| Member | Over HTTP |
|---|---|
| `Context`, `ListenerManager` | Throw `NotSupportedException`. They are objects in the other process |
| `Status`, `SchedulerInstanceId` | Block the thread while they ask the server |
| `GetJobKeys` and other full lists | Throw when the server has more than its [`MaxPageSize`](index.md#options) |
| `GetJobDetails` and other reads by key | Take at most 1000 keys |

Use the async methods instead of the two blocking properties:

<!-- snippet: sample_http_api_client_status -->
```csharp
SchedulerStatus status = await scheduler.GetStatus(cancellationToken);
string node = await scheduler.GetSchedulerInstanceId(cancellationToken);

// both, and more, in one request
SchedulerMetadata metadata = await scheduler.GetMetadata(cancellationToken);
```
<!-- endSnippet -->

Use queries instead of the full lists:

<!-- snippet: sample_http_api_client_query -->
```csharp
PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(
    new TriggerQuery
    {
        Group = GroupMatcher<TriggerKey>.GroupStartsWith("reports-"),
        State = TriggerState.Error,
        Take = 100
    },
    cancellationToken);
```
<!-- endSnippet -->

Some values need care:

- **Names.** A job or trigger whose name or group contains `/`, or is `.` or `..`, throws `ArgumentException` when it goes in the path. The methods that take several keys accept it.
- **Typed inputs.** Pass a string or a simple value. An object throws `JsonSerializationException`: pass its JSON text instead.
- **Job types.** Your app does not need the job class. The client sends the name and never loads it.

### Your own trigger and calendar types

Register their serializers in both apps:

<!-- snippet: sample_http_api_client_serializers -->
```csharp
builder.Services.AddSingleton(_ =>
{
    SystemTextJsonSerializerRegistry registry = new();
    registry.AddTriggerSerializer<MyTrigger>(new MyTriggerSerializer());
    return registry;
});
```
<!-- endSnippet -->

## Handle errors

An error arrives as the exception a local scheduler would throw, so your `catch` blocks keep working. A duplicate key is an [`ObjectAlreadyExistsException`](api:Quartz.ObjectAlreadyExistsException), for example.

| What happened | What you get |
|---|---|
| The scheduler refused the call | The same `SchedulerException` type as in the other app |
| Any other error answer from the API | `HttpClientException`, which is a `SchedulerException` |
| No connection, or an answer that is not from Quartz | `HttpRequestException` |
| The timeout of the `HttpClient` | `TaskCanceledException` |
| `GetJobDetail` or `GetTrigger` for a key that does not exist | `null` |

The inner exception of an `HttpClientException` has the status code (4.9 and later). For a `500`, the reason is only in the log of the server.

## Read history

The client also registers a history store under the same key. It only reads:

<!-- snippet: sample_http_api_client_history -->
```csharp
IExecutionHistoryStore history =
    provider.GetRequiredKeyedService<IExecutionHistoryStore>("Reports");

PagedResult<ExecutionHistoryEntry> failures = await history.QueryExecutions(
    new ExecutionHistoryQuery
    {
        SchedulerName = "Reports",
        Results = [JobRunResult.Failed]
    },
    cancellationToken);
```
<!-- endSnippet -->

A read throws `NotSupportedException` when the other app is too old for it or its store cannot answer. [Read execution history](history.md) lists the version each filter needs.

[`TriggerJobAndWait` and `WaitForFiring`](../jobs/run-once.md#wait) also work over HTTP (4.9 and later). They ask the other app again and again, up to 5 seconds apart. It must be 4.6 or later and keep a history.

For live events, read the [event stream](events.md) with `SseParser`. The client has no public API for it.

## Versions

The client and the other app may have different versions. A client from 4.4 on reads values it does not know as unknown, or leaves the item out of a list, and logs that once. An older client fails on them. So update clients before servers.

## Servers you do not control

The client never loads a type that a server names. The connection is yours to protect:

- Set a `Timeout`, and `MaxResponseContentBufferSize` to limit the size of an answer.
- Turn off `AllowAutoRedirect`, so that a redirect cannot carry your request to another address.

## Next

- [Set up the HTTP API](index.md) in the other app
- [Query jobs and triggers](../triggers/query.md)
- [Set up the dashboard](../dashboard/index.md): see all your schedulers in one place
