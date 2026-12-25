---
title: HTTP API
---

[Quartz.AspNetCore](https://www.nuget.org/packages/Quartz.AspNetCore) serves scheduler management endpoints from
an ASP.NET Core application. This page covers the server and the wire format; to call the endpoints from .NET,
see [HTTP Client](http-client.md), whose `HttpScheduler` implements `IScheduler` over this contract.

## Installation

`Quartz.AspNetCore` depends on `Quartz`, so one reference is enough:

```shell
dotnet add package Quartz.AspNetCore
```

## Basic setup

Configure Quartz and enable the HTTP API:

<!-- snippet: sample_httpapi_registration -->
```csharp
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddQuartz(q => { });
builder.Services.AddQuartzHttpApi();
builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
```
<!-- endSnippet -->

- One set of endpoints serves every scheduler in the container; each request names its scheduler. So the API
  is added to the container, and there is no `IQuartzBuilder` form.
- The order of the three calls does not matter: nothing is built until the service provider is.

Map endpoints:

<!-- snippet: sample_httpapi_pipeline -->
```csharp
WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapQuartzHttpApi("/quartz-api").RequireAuthorization();
```
<!-- endSnippet -->

Quartz authorizes but does not authenticate. `UseAuthentication` needs a scheme the application registered, such
as `AddAuthentication(…).AddJwtBearer()` or an API-key handler. Calling `UseAuthentication()` with no scheme
registered fails at startup, resolving `IAuthenticationSchemeProvider`.

::: danger A mapping that says nothing about authorization does not start
The API has no authentication or authorization of its own, and its endpoints mutate schedulers, `shutdown` and
`clear` included. A scheduled job's type is a **string from the request**, resolved later with `Type.GetType`
against the host's probing path. With [`Quartz.Jobs`](quartz-jobs.md#nativejob) there (`Quartz.Plugins` depends
on it), the string can name `NativeJob`, which starts a process: an unauthenticated endpoint is remote code
execution.

So `app.MapQuartzHttpApi()` with no authorization statement fails at startup, in
`IHostedLifecycleService.StartingAsync` (before the server binds its listener). The message names the three
statements:

- `app.MapQuartzHttpApi().RequireAuthorization()` authorizes the whole API;
- `QuartzHttpApiOptions.SchedulerAuthorizationPolicy` authorizes each scheduler; see
  [Authorizing per scheduler](#authorizing-per-scheduler);
- `app.MapQuartzHttpApi().AllowAnonymous()` serves it to anyone, deliberately.

Also accepted: a non-null `AuthorizationOptions.FallbackPolicy`, or `RequireAuthorization()` on a `MapGroup` the
API is mapped into (group metadata flows into the endpoints). An application that calls `AddQuartzHttpApi()` and
maps nothing is not checked.

**`AllowAnonymous()` on a group counts, and it wins.** With `app.MapGroup("/ops").AllowAnonymous()`, the API
mapped into it starts and serves the whole mutating API to anyone, *even if* the mapping also says
`RequireAuthorization()`. ASP.NET Core's authorization middleware gives `IAllowAnonymous` precedence over any
`IAuthorizeData`, in any order. The guard cannot tell a deliberate `AllowAnonymous()` from an inherited one.

**Some mappings are checked a moment late.** At `StartingAsync` the guard sees only endpoints reachable from the
route builder `Map*` was called on, and a `RouteGroupBuilder`'s endpoints do not yet carry the group's
conventions. A `MapGroup(...).MapQuartzHttpApi()`, and anything mapped from `Startup.Configure`/`UseEndpoints`,
is checked in `StartedAsync` instead. The host still stops, but an unauthorized API of that shape answers
requests between the web host starting and the guard throwing. Map it on the application directly to avoid that
window.
:::

### Where the API is served

The default is `/quartz-api`. Change it at the map site or at registration:

<!-- snippet: sample_httpapi_path -->
```csharp
// at the map site, beside the application's other routes
app.MapQuartzHttpApi("/ops/api").RequireAuthorization();

// or at registration
builder.Services.AddQuartzHttpApi(options => options.ApiPath = "/ops/api");
```
<!-- endSnippet -->

- If both are given, **the pattern passed to `MapQuartzHttpApi` wins**. The parameterless overload uses
  `ApiPath`.
- A map-site pattern must start with `/`, the same rule as `ApiPath`.

## Every endpoint

Seventy-eight routes in four groups.

- `{ApiPath}` is `/quartz-api` unless changed. `{name}` is the scheduler; every route but the first has one.
- Every route with `{name}` is subject to [`SchedulerAuthorizationPolicy`](#authorizing-per-scheduler) when set.
- From 4.9, every route with `{name}` also takes `?target=`, naming a scheduler behind a target of the host; see
  [Through the dashboard host](#through-the-dashboard-host-target).
- An unknown scheduler is `404` on every route.
- **Answers** uses the [response-shape conventions](#response-shape-conventions): *empty* is `200` with no body;
  `{ applied }` is the one-flag form; `{ groups }` / `{ jobs }` / `{ triggers }` are the group-matcher and
  key-set forms; *paged* is the [paged envelope](#listing-endpoints-are-paged).

### Schedulers — 24

| Method | Path | Answers |
|---|---|---|
| `GET` | `{ApiPath}/schedulers` | Every scheduler the container knows, built or only registered ([below](#the-scheduler-listing-carries-registrations)); names no scheduler, so it filters itself |
| `GET` | `{ApiPath}/schedulers/{name}` | The scheduler and its `SchedulerMetadata` |
| `GET` | `{ApiPath}/schedulers/{name}/context` | `{ context }`, [every value as text](#the-scheduler-context-travels-as-text) |
| `POST` | `{ApiPath}/schedulers/{name}/start` | empty; `?delay=00:00:30` delays; `400` for a negative delay or a [store-attached window](dashboard.md#what-a-window-can-and-cannot-do) |
| `POST` | `{ApiPath}/schedulers/{name}/standby` | empty; `400` for a store-attached window |
| `POST` | `{ApiPath}/schedulers/{name}/shutdown` | empty; `?waitForJobsToComplete=true` waits for running jobs; `400` for a store-attached window |
| `POST` | `{ApiPath}/schedulers/{name}/clear` | empty; deletes every job, trigger and calendar |
| `POST` | `{ApiPath}/schedulers/{name}/pause-all` | empty; optional [reason body](#a-pause-can-say-why) |
| `POST` | `{ApiPath}/schedulers/{name}/resume-all` | empty |
| `GET` | `{ApiPath}/schedulers/{name}/nodes` | The cluster's nodes ([below](#cluster-nodes)) |
| `GET` | `{ApiPath}/schedulers/{name}/events` | Live events as `text/event-stream` ([below](#the-event-stream)) |
| `GET` | `{ApiPath}/schedulers/{name}/history/executions` | A page of what the scheduler ran ([below](#execution-history)) |
| `GET` | `{ApiPath}/schedulers/{name}/history/executions/{entryId}` | One execution with its captured `log`; `404` when there is no such row |
| `GET` | `{ApiPath}/schedulers/{name}/history/misfires` | A page of missed firings |
| `GET` | `{ApiPath}/schedulers/{name}/history/misfires/count` | `{ count }` since `?since=` |
| `GET` | `{ApiPath}/schedulers/{name}/history/job-status` | *paged* [job run statuses](#job-run-status) |
| `GET` | `{ApiPath}/schedulers/{name}/history/job-status/{jobGroup}/{jobName}` | One job's run status; `404` when no run is recorded |
| `POST` | `{ApiPath}/schedulers/{name}/history/job-status/fetch` | The run statuses of up to 1000 jobs; a read |
| `GET` | `{ApiPath}/schedulers/{name}/history/trigger-status` | *paged* [trigger run statuses](#trigger-run-status), from 4.9 |
| `POST` | `{ApiPath}/schedulers/{name}/history/trigger-status/fetch` | The run statuses of up to 1000 triggers; a read, from 4.9 |
| `GET` | `{ApiPath}/schedulers/{name}/history/statistics` | [Runs per bucket](#run-statistics), by result, with duration percentiles |
| `GET` | `{ApiPath}/schedulers/{name}/execution-limits` | `{ limits, useTriggerGroupWhenUnset }`; `limits` is `null` when nothing is limited. Keys are configuration's: a group, `_`, `*`, or a [prefix](../tutorial/execution-groups.md#per-tenant-limits) such as `tenant:*` |
| `POST` | `{ApiPath}/schedulers/{name}/execution-limits` | empty; replaces the whole set |
| `DELETE` | `{ApiPath}/schedulers/{name}/execution-limits` | empty; same as posting an empty set |

### Jobs — 24

Every path below is prefixed `{ApiPath}/schedulers/{name}`.

| Method | Path | Answers |
|---|---|---|
| `GET` | `…/jobs` | paged job headers |
| `POST` | `…/jobs/fetch` | Whole job details for a page of keys, at most 1000 |
| `GET` | `…/jobs/{jobGroup}/{jobName}` | The job detail |
| `GET` | `…/jobs/{jobGroup}/{jobName}/exists` | `{ exists }` |
| `GET` | `…/jobs/{jobGroup}/{jobName}/triggers` | Every trigger pointing at that job |
| `GET` | `…/jobs/fire-instances` | paged fire instances ([below](#fire-instances)) |
| `GET` | `…/jobs/fire-instances/{fireInstanceId}/log` | The lines a running firing logged after `?after=`, read where it runs ([below](#a-running-firing-s-log)) |
| `GET` | `…/jobs/health` | The jobs that [need attention](#jobs-that-need-attention), gravest first. From 4.10 |
| `POST` | `…/jobs/health/fetch` | Whether up to 1000 jobs need attention; a read. From 4.10 |
| `POST` | `…/jobs/{jobGroup}/{jobName}/pause` | `{ applied }`; optional [reason body](#a-pause-can-say-why) |
| `POST` | `…/jobs/pause` | `{ groups }`; group matcher in the query string; optional reason body |
| `POST` | `…/jobs/keys/pause` | `{ jobs }`; key set in the body, with an optional [reason](#a-pause-can-say-why) |
| `POST` | `…/jobs/{jobGroup}/{jobName}/resume` | `{ applied }` |
| `POST` | `…/jobs/resume` | `{ groups }` |
| `POST` | `…/jobs/keys/resume` | `{ jobs }` |
| `POST` | `…/jobs/{jobGroup}/{jobName}/trigger` | empty; fires the job now; body may carry a `JobDataMap` for this firing, and from 4.10 [who asked](#who-asked-for-a-run) |
| `POST` | `…/jobs/{jobGroup}/{jobName}/interrupt` | `{ applied }`; every execution of the job |
| `POST` | `…/jobs/interrupt/{fireInstanceId}` | `{ applied }`; the one firing |
| `DELETE` | `…/jobs/{jobGroup}/{jobName}` | `{ applied }` |
| `POST` | `…/jobs/delete` | `{ jobs }` |
| `POST` | `…/jobs/delete-by-group` | `{ jobs }`; group matcher in the query string |
| `POST` | `…/jobs` | empty; adds the job; `replace` and `storeNonDurableWhileAwaitingScheduling` are body fields |
| `GET` | `…/jobs/groups` | paged job groups; the four `name*` filters, `paused` |
| `GET` | `…/jobs/groups/{jobGroup}/paused` | `{ paused, pause }` |

### Triggers — 25

| Method | Path | Answers |
|---|---|---|
| `GET` | `…/triggers` | paged trigger headers |
| `POST` | `…/triggers/fetch` | Whole triggers for a page of keys, at most 1000 |
| `GET` | `…/triggers/{triggerGroup}/{triggerName}` | The trigger |
| `GET` | `…/triggers/{triggerGroup}/{triggerName}/exists` | `{ exists }` |
| `GET` | `…/triggers/{triggerGroup}/{triggerName}/state` | `{ state, pause, declaredAtStartup }`; `state` is the `TriggerState` name. `declaredAtStartup`, from 4.9: whether the next start stores the trigger again over a change made to it; `null` when the scheduler cannot say. See [A trigger declared at start-up](dashboard.md#a-trigger-declared-at-start-up) |
| `GET` | `…/triggers/{triggerGroup}/{triggerName}/fire-times` | `{ fireTimesUtc }`; `?count=` 1 to 100, `10` by default; [below](#upcoming-fire-times). From 4.7 |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/reset-from-error-state` | `{ applied }` |
| `POST` | `…/triggers/keys/reset-from-error-state` | `{ triggers }` |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/pause` | `{ applied }`; optional [reason body](#a-pause-can-say-why) |
| `POST` | `…/triggers/pause` | `{ groups }`; optional reason body |
| `POST` | `…/triggers/keys/pause` | `{ triggers }`; optional reason beside the keys |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/resume` | `{ applied }` |
| `POST` | `…/triggers/resume` | `{ groups }` |
| `POST` | `…/triggers/keys/resume` | `{ triggers }` |
| `GET` | `…/triggers/groups` | paged trigger groups; the four `name*` filters, `paused` |
| `GET` | `…/triggers/groups/{triggerGroup}/paused` | `{ paused, pause }` |
| `GET` | `…/triggers/upcoming-fires` | Every fire of every trigger in a window, earliest first; `?to=` required; [below](#upcoming-fires-between-two-times). From 4.9 |
| `POST` | `…/triggers/schedule` | `{ firstFireTimeUtc }`; one job and its trigger. A trigger alone may carry `onConflict` (`Throw`, `Replace`, `Keep`, `KeepEarlier`); the answer then adds `outcome` (`Created`, `Replaced`, `Kept`). See [One-off job](../how-tos/one-off-job.md#scheduling-over-a-firing-that-is-already-there). May store it [paused](#a-trigger-can-be-scheduled-paused) |
| `POST` | `…/triggers/schedule-multiple` | empty; several jobs and their triggers; may store them [paused](#a-trigger-can-be-scheduled-paused) |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/unschedule` | `{ applied }` |
| `POST` | `…/triggers/unschedule` | `{ triggers }` |
| `POST` | `…/triggers/unschedule-by-group` | `{ triggers }`; group matcher in the query string |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/reschedule` | `{ firstFireTimeUtc }`; **`null`** when the trigger did not exist. From 4.11 it may [keep a pause](#a-reschedule-can-keep-a-pause) |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/update-details` | `{ applied }`; edits the trigger [as a patch](#editing-a-trigger-in-place) |
| `POST` | `…/triggers/{triggerGroup}/{triggerName}/backfill` | What it found and scheduled; [below](#backfilling-a-trigger). From 4.3 |

### Calendars — 5

| Method | Path | Answers |
|---|---|---|
| `GET` | `…/calendars` | paged calendar names |
| `GET` | `…/calendars/{calendarName}` | The calendar |
| `GET` | `…/calendars/{calendarName}/exists` | `{ exists }` |
| `POST` | `…/calendars` | empty; adds or replaces; `replace` and `updateTriggers` are body fields |
| `DELETE` | `…/calendars/{calendarName}` | `{ applied }` |

::: tip Why `schedule-multiple` is not `schedule`
`POST …/triggers/schedule` answers with one first fire time. Several jobs have several, so the plural form is a
separate route with an empty body.
:::

## Names in a path

Names, groups, the scheduler name and fire instance ids go into the path percent-encoded. ASP.NET Core decodes
the path before routing, so every character arrives as written, with two exceptions:

| Value | The server reads | `HttpScheduler` |
|---|---|---|
| contains `/`, such as `a/b` | `a%2Fb`: routing leaves `%2F` encoded | refuses it |
| `.` or `..` | nothing: the segment is removed, and another route answers | refuses it |

- A name spelled `a%2Fb` also arrives as `a%2Fb`, so the server cannot tell the two apart.
- The refusal is an `ArgumentException` naming the value, its route parameter and the route. Nothing is sent.
- Members that take a set of keys send them in the body, where any name works: `PauseJobs(keys)`,
  `ResumeJobs(keys)`, `DeleteJobs(keys)`, `UnscheduleJobs(keys)`, `GetJobDetails(keys)`, `GetTriggers(keys)` and
  the trigger forms. See [A whole set of keys in one call](#a-whole-set-of-keys-in-one-call).
- Matcher values in the query string, such as `?groupEquals=`, are percent-encoded too, and any character works.

## The scheduler listing carries registrations

`GET {ApiPath}/schedulers` lists every scheduler the container has *registered* or *built*, ordered by name. It is
not paged.

```json
[
  {
    "name": "acme",
    "schedulerInstanceId": null,
    "status": null,
    "origin": "Container",
    "target": null,
    "members": [],
    "lastSeenUtc": null
  },
  {
    "name": "core",
    "schedulerInstanceId": "web-01",
    "status": "Running",
    "origin": "Container",
    "target": null,
    "members": [],
    "lastSeenUtc": null
  }
]
```

- `status` and `schedulerInstanceId` are both `null` for a registration nothing has built; listing does not
  build it. This is the only way to tell "this tenant has not started" from "no such tenant": the scheduler's
  own routes answer `404` for both.
- `origin` says where the scheduler came from:

  | `origin` | The scheduler |
  |---|---|
  | `Container` | registered by `AddQuartz()` or `AddQuartz(name, …)` |
  | `Runtime` | bound into the repository by hand, such as one built by `QuartzSchedulerBuilder` |
  | `Remote` | an `HttpScheduler` from `AddQuartzHttpClient`; it runs in another process. `target` is its `HttpClientOptions.Target`, or `null` |
  | `Window` | a never-started scheduler over a [store the dashboard attached](dashboard.md#store-attached-targets); `target` names the store |
  | `Agent` | reached through an agent that dialed in; `target` is the agent's name and `lastSeenUtc` when it last spoke (4.5) |
  | `Cluster` | several targets fronting [one cluster](dashboard.md#a-cluster-behind-several-targets); `target` is `a+b+c` and `members` lists the targets (4.5) |

- `target`, `members` and `lastSeenUtc` were added in 4.2 and 4.5; a client built against the four original
  fields keeps reading the listing.
- `{name}` in every other route is a bare scheduler name, which resolves to the scheduler reached through no
  target. A name held only by targets answers `404` naming them; the API does not address a targeted scheduler
  in 4.5.

## Enums travel as names

Every enum on the wire (`status`, `state`, `repeatIntervalUnit`, a `daysOfWeek` entry, …) is spelled as its C#
member name:

```json
{ "status": "Running" }
{ "state": "Paused" }
```

- The names are the contract and are stable across versions.
- Numeric forms are still *accepted* on input, so an older client's `?state=1` works.
- Query-string filters take a name too: `?state=Paused`.
- A name the server does not know, in a request, is `400`.

**A new name and an older client.** A later release can add a member to an enum on the wire.

| Client | A name it does not know |
|---|---|
| `Quartz.HttpClient` 4.4 or later, which a dashboard's HTTP target uses | Reads it: see [A host newer than the client](http-client.md#a-host-newer-than-the-client). A new name needs no hiding |
| `Quartz.HttpClient` 4.3 or earlier | Fails the whole call, or ends the event stream. A host keeps `Vetoed` misfires from it, [listed only when asked for](#vetoes-are-listed-when-asked-for). It does not keep the event kinds of 4.11 from it: a paused or resumed group ends its [event stream](#the-event-stream) |
| Your own | Should skip what it does not know, because a later host may send it |

## A job type is a name, and its two attribute flags may be absent

`jobType` is an assembly-qualified type name, treated as text. The server resolves neither incoming nor outgoing
names; the type is loaded only when the job fires and when a store derives the job's attributes.

`concurrentExecutionDisallowed` and `persistJobDataAfterExecution` are therefore **nullable**:

- **stated** (`true` / `false`): your value, overriding the type's attributes;
- **omitted or `null`**: whatever `[DisallowConcurrentExecution]` and `[PersistJobDataAfterExecution]` on the
  type say, decided by the side that resolves the type.

```json
{
  "job": {
    "name": "nightly", "group": "reports",
    "jobType": "Acme.Jobs.NightlyReport, Acme.Jobs",
    "durable": true,
    "jobDataMap": {}
  },
  "replace": true
}
```

That request keeps the job's `[DisallowConcurrentExecution]`. Before 4.0 rc.1 the fields were plain booleans,
so an omitted field stored `false` and a job declared unsafe to run concurrently was stored as safe.

A job whose type the answering process cannot resolve reports both flags as `null`, instead of a `500`, for
example on a node without the job's assembly.

## Durations travel as `TimeSpan`

Every duration, in bodies and query strings, is a `TimeSpan` in its invariant form, for example
`"repeatIntervalTimeSpan": "120.02:30:59.9990000"`:

```text
POST {ApiPath}/schedulers/{name}/start?delay=00:00:30
```

## The scheduler context travels as text

`GET {ApiPath}/schedulers/{name}/context` returns **every value as a string**: a non-string value as its invariant
text, a null as null.

```json
{
  "context": {
    "activeFrom": "2025-06-01T12:30:00.0000000+00:00",
    "nothing": null,
    "retries": "4352",
    "tenant": "acme"
  }
}
```

- Instants (`DateTimeOffset`, `DateTime`) use the round-trip `"O"` format, as elsewhere on the wire.
- Entries are ordered by key, ordinally.
- A client gets strings whatever the types were in the scheduler's process. A value whose type a caller must act
  on belongs in its own endpoint.

::: warning The scheduler context is not a secret store
**Every** entry is returned, falling back to `Convert.ToString`. For a record or struct with a compiler-generated
`ToString`, that is every field. One authorized `GET` dumps the whole map, including any connection strings or
API keys, and [Jobs](quartz-jobs.md#directoryscanjob) puts shared instances there. Any authorized caller can read
the context, as with a job's data map. Keep secrets in `IConfiguration`, a key vault or the container, and put a
*name* in the context if a job needs to find one.
:::

## Response-shape conventions

A `200` has a body only when the operation has something to report that the caller could not work out: a
computed value, or whether it applied.

| Operation | Answers |
|---|---|
| A read that found its target | `200` with the object |
| A read whose target does not exist | `404` with RFC 7807 problem details |
| A mutation that always acts | `200` with an **empty body** |
| A mutation that may be a no-op | `200` with `{ "applied": … }` |
| …the same, for a group matcher or key set | `200` with what it applied to: `{ "groups": [ … ] }`, `{ "jobs": [ … ] }`, `{ "triggers": [ … ] }` |
| A mutation that computed something | `200` with that value, e.g. `{ "firstFireTimeUtc": … }` |
| Any operation on an unknown scheduler | `404` |

- Always-acting mutations: `AddJob`, `TriggerJob`, `PauseAll`, `ScheduleJobs`, `AddCalendar`, `Start`, `Standby`,
  `Shutdown`, `Clear`, the execution-limit writes.
- `{ "firstFireTimeUtc": … }` comes from schedule and reschedule.
- `applied` is the only flag: the entity existed and the operation changed it. An operation that cannot answer
  that about one entity is a key-set form and answers with keys.
- A key-set delete or unschedule **still acts on the keys it found** on a partial hit, so it answers with those
  keys; a boolean could not tell "some missing" from "nothing happened".

### Errors are one shape per kind

Every error is RFC 7807 problem details. A **client-actionable** error (every `400` and `404`) carries `type`,
`title`, `status`, `detail` and `Quartz-ExceptionType`, the exception the server raised:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "The scheduler has been shut down",
  "Quartz-ExceptionType": "SchedulerException"
}
```

A client maps Quartz exception names (`SchedulerException`, `JobPersistenceException`,
`ObjectAlreadyExistsException`, …) back to typed exceptions and treats other values as opaque; `HttpScheduler`
does this. `Quartz-ExceptionStackTrace` is added only when `IncludeStackTraceInProblemDetails` is on.

A `501` carries the same members, naming `NotSupportedException`: what serves the route cannot answer it, such
as a history store that [cannot read its rows](#execution-history) or keeps no [run status](#job-run-status).

A **`500` carries neither `Quartz-ExceptionType` nor the exception's message**, because a driver's message can
name the server, database, login or constraint. `detail` is a fixed sentence; the real message is logged:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.1",
  "title": "An error occurred while processing your request.",
  "status": 500,
  "detail": "The scheduler failed to handle the request. The failure is recorded in the server's log."
}
```

`IncludeStackTraceInProblemDetails` puts the message back beside the stack trace.

::: warning
The `500` `detail` is a constant: match a client on the status code only.
:::

One `400` has **no** body: a query parameter the framework cannot bind (`?skip=not-a-number`,
`?includeTotalCount=maybe`) is rejected before the endpoint. Anything the endpoint rejects (`?skip=-1`,
`?take=lots`, `?state=not-a-state`, a job with no name, unparseable JSON) answers with problem details.

## Listing endpoints are paged

Every listing (jobs, triggers, calendars, the two group listings) takes `skip`, `take` and `includeTotalCount` and
returns a paged envelope:

```json
{
  "items": [ /* ... */ ],
  "hasMore": true,
  "totalCount": 4213
}
```

| Parameter | Default | Notes |
|---|---|---|
| `take` | 250 (`PagedQuery.DefaultTake`) | **`?take=all`** (`PagedQuery.All` in code) asks for as many as the server allows |
| `includeTotalCount` | `false` | `totalCount` is `null` unless requested; it costs a second query |

- `hasMore` is exact.
- A count without rows: `?take=0&includeTotalCount=true`, answered with the count query alone.

`QuartzHttpApiOptions.MaxPageSize` bounds one request, default **1000**, the same as the
[bulk key fetch](#a-whole-set-of-keys-in-one-call).

- A **number** above the cap is a `400` naming the cap and the setting that raises it. That includes
  `?take=2147483647`, the number behind the old sentinel.
- **`all`** is *capped*, not refused. A listing under the cap answers as if there were no cap; `hasMore` says when
  it was cut. This keeps the 3.x-compatible listings (`GetJobKeys` and its neighbours) working through
  [`HttpScheduler`](http-client.md), which throws on a truncated answer instead of returning a short list.
- Set `MaxPageSize` to `0` for an export or migration that must take everything in one call.

::: tip `take` is a string in the OpenAPI document
It accepts a number or `all`, so the six listing operations describe `take` as
`"A page size, or \"all\" for everything up to MaxPageSize"`. A generated client takes a string: pass the number
as text.
:::

| Endpoint | Returns | Filters (besides paging) |
|---|---|---|
| `GET {ApiPath}/schedulers/{name}/jobs` | Job headers¹ | `groupEquals`, `groupContains`, `groupStartsWith`, `groupEndsWith`, and the four `name*` filters |
| `GET {ApiPath}/schedulers/{name}/jobs/groups` | Job groups: `name`, `paused` | `nameEquals`, `nameContains`, `nameStartsWith`, `nameEndsWith`, `paused` |
| `GET {ApiPath}/schedulers/{name}/triggers` | Trigger headers² | the four `group*` and four `name*` filters, `jobName` + `jobGroup` (both or neither), `calendarName`, `state` |
| `GET {ApiPath}/schedulers/{name}/triggers/groups` | Trigger groups: `name`, `paused` | `nameEquals`, `nameContains`, `nameStartsWith`, `nameEndsWith`, `paused` |
| `GET {ApiPath}/schedulers/{name}/calendars` | Calendar names | `nameEquals`, `nameContains`, `nameStartsWith`, `nameEndsWith` |
| `GET {ApiPath}/schedulers/{name}/jobs/fire-instances` | Fire instances³ | the four `group*` and four `name*` filters (on the *trigger*), `jobName` + `jobGroup` (both or neither), `schedulerInstanceId`, `state` |

¹ Key, description, `jobType` (the assembly-qualified name the detail body carries), durable,
concurrent-execution-disallowed, persist-job-data, requests-recovery.
² Key, job key, description, trigger type, state, start/end/next/previous fire times, calendar name, priority,
execution group, retry policy and attempt, and [what the trigger is waiting for](#continuations). From 4.8,
`scheduleDescription`, the schedule in words
([`DescribeSchedule`](../tutorial/more-about-triggers.md#describing-a-schedule), for display only), and
`scheduleExpression`, the cron expression or recurrence rule (`null` for the other kinds). Both are `null` for a
trigger the host could not read, and absent from an older host. The host reads the page's triggers in one batch
to fill them.
³ `fireInstanceId`, trigger key, job key (`null` while only reserved), `schedulerInstanceId`, `state`,
`fireTimeUtc`, `scheduledFireTimeUtc`, `executionGroup`, and what the job
[last reported](../how-tos/progress-and-execution-logs.md#report-progress): `progress` (0–100) and
`progressMessage`, both `null` until it reports. From 4.7, `interruptRequestedUtc`: when another node asked the
firing to stop, `null` when no request is pending or the host is older.

- Results are ordered by group, then name, on every page. Fire instances add the fire instance id, since one
  trigger can have several firings at once.
- At most one `name*` filter per request; more is a `400`.
- Filter text is literal, not a wildcard: a calendar named `50%` matches `?nameStartsWith=50%25`.

### Fire instances

`GET {ApiPath}/schedulers/{name}/jobs/fire-instances` lists firings, not job-execution contexts. It is
store-backed, so with a persistent store it covers the whole cluster.

| `state` | Lists |
|---|---|
| none (default) | running firings (`Executing`) |
| `Any` | everything |
| `Acquired` | reservations |
| anything else | `400` |

Caveats for a UI:

- A firing an `ITriggerListener` vetoes completes when the veto is applied. It can be listed only between the
  store recording the firing and the veto decision.
- Elapsed time is your clock minus `fireTimeUtc`, written by the firing node's clock. With skewed clocks it can be
  negative; clamp at zero.
- `scheduledFireTimeUtc` is the schedule the owning node recorded; after a misfire, the *rescheduled* time. Its gap
  to `fireTimeUtc` is not misfire lateness.

`POST {ApiPath}/schedulers/{name}/jobs/interrupt/{fireInstanceId}` interrupts one firing;
`POST …/jobs/{group}/{name}/interrupt` interrupts every execution of the job.

| The firing runs on | `applied: true` means |
|---|---|
| The server's node | Its token was cancelled |
| Another node, with a clustered persistent store (4.6) | A request was recorded; that node cancels the token after its next check-in |

`applied` does not say the job has stopped. Cancellation is cooperative, and a remote one lands within one
check-in interval. See [Interrupting a firing on another node](../tutorial/advanced-enterprise-features.md#interrupting-a-firing-on-another-node).
Before 4.6 both were node-local on the server.

### A running firing's log

From 4.9. `GET …/jobs/fire-instances/{fireInstanceId}/log?after=12&take=500&schedulerInstanceId=node-b` answers the
lines a running firing has logged after the reader's cursor. They are the ones
[`UseExecutionLogCapture()`](../how-tos/progress-and-execution-logs.md#keep-a-job-s-log-lines) keeps, read in the
process that serves the route, where the firing runs. Once the run ends they are on
`GET …/history/executions/{entryId}` as `log`.

```json
{
  "status": "Running",
  "schedulerInstanceId": "node-b",
  "entries": ["2026-11-24T10:00:01.000Z info Reports.ExportJob: Step 13 of 20"],
  "next": 13,
  "missed": 0,
  "hasMore": false
}
```

| Query | Meaning |
|---|---|
| `after` | How many entries the reader has: the `next` of its last answer, `0` at first. One entry is one log call, with its exception |
| `take` | `500` by default, from `1` to `1000`. `MaxPageSize` does not apply: the answer stops before the entry that would take it past 64 KB, and carries one entry at least |
| `schedulerInstanceId` | The node the firing's row names. A [cluster of targets](dashboard.md#a-cluster-behind-several-targets) asks that node alone |

| `status` | When | `schedulerInstanceId` |
|---|---|---|
| `Running` | The firing runs here and the scheduler captures; no entries yet is still `Running` | this node |
| `NotCaptured` | The firing runs here and the scheduler does not call `UseExecutionLogCapture()` | this node |
| `NotRunning` | This node runs no firing of that id: it ended, or runs on another node | this node |
| `Unreachable` | Through a [store-attached target](#what-a-store-attached-target-serves): no process here runs it | `null` |

- `missed` counts the entries the capture dropped after `after` and before this read: it keeps its newest
  `MaxLines` and `MaxBytes`. `hasMore` says more are kept than this answer carried: read again now.
- `after` below `0`, or `take` outside 1 to 1000, is a `400`. An unknown scheduler is a `404`. A scheduler that
  cannot read a running firing's log, one the host did not build, is a `501` naming `NotSupportedException`, as is a
  target behind the host that does not serve the route.
- `View`, and served by a `ReadOnly` API. A scheduler that captures shows its running firings' lines to whoever
  may view it, whether or not it keeps history.
- `HttpScheduler` sends this one request. A host older than 4.9 answers `404` without problem details, and the
  client raises `NotSupportedException`: nothing can be read in its place. A `501` is raised as
  `NotSupportedException` too, with the host's detail.

To get whole objects for a page of headers, post the keys back:

- `POST {ApiPath}/schedulers/{name}/jobs/fetch`: body is an array of `{ "name": …, "group": … }`; returns job
  details;
- `POST {ApiPath}/schedulers/{name}/triggers/fetch`: the same, returning triggers.

Missing keys are absent from the response. At most 1000 keys per call. These are the only non-`GET` routes that
are reads, so `ReadOnly` serves them; see [Serving reads only](#serving-reads-only).

::: warning Changed in 4.x
Listings used to return bare arrays of keys, or `{ "names": [ … ] }` for group and calendar listings. All now
return the paged envelope. `GET {ApiPath}/schedulers/{name}/triggers/groups/paused` was removed; use
`GET {ApiPath}/schedulers/{name}/triggers/groups?paused=true`.
:::

## Cluster nodes

`GET {ApiPath}/schedulers/{name}/nodes` returns the scheduler's nodes: the node that handled the request first,
then the rest by instance id. It is not paged.

```json
[
  {
    "instanceId": "web-01",
    "lastCheckInUtc": "2026-08-26T09:14:57+00:00",
    "checkInInterval": "00:00:15",
    "state": "Alive",
    "isCurrentNode": true
  },
  {
    "instanceId": "web-02",
    "lastCheckInUtc": "2026-08-26T09:09:12+00:00",
    "checkInInterval": "00:00:15",
    "state": "Failed",
    "isCurrentNode": false
  }
]
```

| `state` | Meaning |
|---|---|
| `Alive` | Checking in |
| `Overdue` | Missed a check-in; nothing more |
| `Failed` | The store's recovery sweep will take over its in-flight work; then it is no longer listed |

- `checkInInterval` is a `TimeSpan`, the interval *that* node was configured with.
- Both times are `null` when the store keeps no check-in history (in-memory store, or persistent without
  clustering). The answer is then one node: `isCurrentNode: true`, `Alive`, no times. `null` is not zero; do not
  fall back to `DateTimeOffset.MinValue`.
- The verdicts are the answering node's, on its own clock; with skewed clocks two nodes can disagree.
- Join to `GET {ApiPath}/schedulers/{name}/jobs/fire-instances` on `schedulerInstanceId` to see what each node
  runs.

## The event stream

`GET {ApiPath}/schedulers/{name}/events` streams the scheduler's events as
[server-sent events](https://developer.mozilla.org/docs/Web/API/Server-sent_events), one frame per event, until
the caller disconnects. Use it for a live view from another process: a dashboard, a terminal, a browser
`EventSource`.

```text
event: JobExecuted
data: {"kind":"JobExecuted","schedulerName":"QuartzScheduler","schedulerInstanceId":"web-01","occurredAtUtc":"2026-09-12T10:30:00+00:00","jobKey":{"name":"nightly","group":"reports"},"triggerKey":{"name":"at-midnight","group":"reports"},"group":null,"fireInstanceId":"fire-1","fireTimeUtc":"2026-09-12T10:29:55+00:00","runTime":"00:00:01.5000000","vetoed":false,"exceptionMessage":"the job threw","status":null,"message":null,"cause":null}
id: 7

```

- `event:` is the event's **kind**, so a reader can subscribe by kind without parsing:
  `EventSource.addEventListener("JobExecuted", …)`.
- `data:` is one line of the API's usual JSON.
- `id:` counts this stream's frames. It is **not** a cursor: nothing is replayed.

Eighteen kinds:

| Kind | What happened | Carries, beyond the common four |
|---|---|---|
| `JobExecuting` | a job began running | `jobKey`, `triggerKey`, `fireTimeUtc`, `fireInstanceId` |
| `JobExecuted` | a job finished, threw, or was vetoed before it ran | the same, plus `runTime`, `vetoed`, `exceptionMessage` |
| `TriggerFired` | a trigger fired | `triggerKey`, `jobKey`, `fireTimeUtc`, `fireInstanceId` |
| `TriggerCompleted` | its firing completed | the same |
| `TriggerMisfired` | a firing was missed and the misfire instruction applied | `triggerKey`, `jobKey`; no `fireTimeUtc` |
| `TriggerPaused`, `TriggerResumed` | a trigger was paused or resumed | `triggerKey` |
| `TriggersPaused`, `TriggersResumed` | from 4.11: a trigger group, or everything, was paused or resumed | `group`, a trigger group; `null` is every group |
| `JobPaused`, `JobResumed` | a job, and every trigger that fires it, was paused or resumed | `jobKey` |
| `JobsPaused`, `JobsResumed` | from 4.11: a job group, and every trigger that fires its jobs, was paused or resumed | `group`, a job group; `null` is every group |
| `JobInterrupted` | one firing of a job was interrupted | `jobKey`, `fireInstanceId` |
| `TriggerInError` | a trigger entered the error state; it will not fire until reset | `triggerKey` |
| `SchedulerStateChanged` | one node's scheduler entered a new lifecycle state | `status` |
| `SchedulerError` | the scheduler handled an error itself | `message`, `cause`, and the `triggerKey` / `jobKey` where known |
| `Heartbeat` | nothing; the connection is still open | nothing; see below |

- Every event carries `kind`, the raising node's `schedulerName` and `schedulerInstanceId`, and `occurredAtUtc`.
  In a cluster each node raises its own events, so the instance id tells a local event from a peer's.
- Every member is always present; facets a kind does not carry are `null`.
- A group is one event, with none for each trigger or job in it. `PauseAll` and `ResumeAll` are `TriggersPaused` and
  `TriggersResumed` with a `null` group.
- A later release may add a kind. Skip one you do not know; `Quartz.HttpClient` does from 4.4.

**Heartbeats are not events.** One is sent when the stream opens (which sends the response headers), then one
whenever [`EventStreamHeartbeatInterval`](#configuration-options) (fifteen seconds) passes with nothing to send.
They keep intermediaries from closing an idle connection and let the reader tell a quiet scheduler from a dead
socket. A reader should drop them; `Quartz.HttpClient` does.

**Authorized once, when the stream opens.** The route names `{schedulerName}`, so
[`SchedulerAuthorizationPolicy`](#authorizing-per-scheduler) runs before the handler. A refused caller gets `403`
with problem details and no frames; an unknown scheduler gets `404`. The open stream is not re-authorized: close
it and reopen to re-check rights.

**No replay, and no `Last-Event-ID`.** A subscription gets only later events. After a reconnect, read the gap
from the [execution history](#execution-history).

::: warning A reverse proxy must not buffer this
A buffering proxy delivers frames in bursts, and an idle timeout shorter than the heartbeat keeps cutting the
connection. For nginx, set `proxy_buffering off;` and a `proxy_read_timeout` above the heartbeat interval for this
route. The response already sends `Cache-Control: no-cache,no-store` and `Content-Encoding: identity`.
:::

From .NET, `AddQuartzHttpClient` registers a reader for this route that reconnects by itself; see
[Events](http-client.md#events).

## Execution history

A job store holds what is *scheduled*. What *happened* (what ran, for how long, what it achieved, what was
missed) is in the container's `IExecutionHistoryStore`, served by eight routes:

| Path | Query | Answers |
|---|---|---|
| `GET {ApiPath}/schedulers/{name}/history/executions` | `skip`, `take`, `includeTotalCount`, `schedulerInstanceId`, `jobContains`, `triggerContains`, `failedFinally`, `origin`, `exceptionType`, and the [exact filters](#filtering-by-job-time-and-result) | A page of executions, newest first |
| `GET {ApiPath}/schedulers/{name}/history/executions/{entryId}` | none | One execution, `log`, `input` and `items` included |
| `GET {ApiPath}/schedulers/{name}/history/misfires` | `skip`, `take`, `includeTotalCount`, `schedulerInstanceId`, `triggerContains`, `jobGroup` + `jobName`, `triggerGroup` + `triggerName`, [`reasons`](#vetoes-are-listed-when-asked-for) | A page of misfires, newest first |
| `GET {ApiPath}/schedulers/{name}/history/misfires/count` | `since`: a `DateTimeOffset`, required | `{ "count": 3 }`, `Missed` rows only |
| `GET {ApiPath}/schedulers/{name}/history/job-status` | `skip`, `take`, `includeTotalCount`, `failing` | A page of [run statuses](#job-run-status) |
| `GET {ApiPath}/schedulers/{name}/history/job-status/{jobGroup}/{jobName}` | none | One job's run status |
| `POST {ApiPath}/schedulers/{name}/history/job-status/fetch` | body: `{ "jobs": [ { "name", "group" } ] }` | The statuses of those jobs |
| `GET {ApiPath}/schedulers/{name}/history/trigger-status` | `skip`, `take`, `includeTotalCount`, `failing` | A page of [trigger run statuses](#trigger-run-status) |
| `POST {ApiPath}/schedulers/{name}/history/trigger-status/fetch` | body: `{ "triggers": [ { "name", "group" } ] }` | The statuses of those triggers |
| `GET {ApiPath}/schedulers/{name}/history/statistics` | the listing's filters, `jobGroup` alone, `bucket` | [Runs per bucket](#run-statistics) |

```json
{
  "items": [
    {
      "schedulerInstanceId": "web-01",
      "jobGroup": "billing",
      "jobName": "release-stale",
      "triggerGroup": "billing",
      "triggerName": "hourly",
      "firedAtUtc": "2026-08-26T00:00:00+00:00",
      "duration": "00:00:00.2500000",
      "succeeded": true,
      "exceptionMessage": null,
      "retryAttempt": 0,
      "retryScheduled": false,
      "entryId": "8c3f2a0e5b7d4f1a9e6c2d4b8a0f3e71",
      "log": null,
      "result": "Skipped",
      "summary": "no stale reservations",
      "metrics": { "scanned": 1200, "released": 0 },
      "manual": false,
      "fireInstanceId": "web-01-17",
      "input": null,
      "inputTooLarge": false,
      "dueTimeUtc": "2026-08-25T23:59:58+00:00",
      "startDelay": "00:00:02",
      "origin": "Schedule",
      "exceptionType": null
    }
  ],
  "hasMore": false,
  "totalCount": 1
}
```

- Rows carry the **node's** id, not the scheduler name (the route has it). `schedulerInstanceId` narrows to one
  node.
- `entryId` names the row for `…/history/executions/{entryId}`. `log` and `input` are `null` on every listing
  row; that route carries them, when the scheduler [captures its jobs' logs](../how-tos/progress-and-execution-logs.md#keep-a-job-s-log-lines)
  and its history [records inputs](../how-tos/job-outcomes.md#record-a-run-s-input).
- `jobContains` and `triggerContains` match a key's group, name, or `group.name`, case-insensitively.
- `failedFinally=true` lists the failures that were not retried; `false`, everything else.
- Paging uses the usual envelope, bounded by [`MaxPageSize`](#listing-endpoints-are-paged).

**What a run reported**, from 4.4. See [Job Outcomes](../how-tos/job-outcomes.md).

| Member | What |
|---|---|
| `result` | `Succeeded`, `Failed`, `Cancelled` or `Skipped`; `null` on a row written before 4.4 |
| `summary` | The job's one line, or `null` |
| `metrics` | A JSON object, or `null`. `HttpExecutionHistoryStore` hands it back as the text the recorder wrote |
| `manual` | `true` for a run `TriggerJob` asked for |
| `fireInstanceId` | The firing's id, as on its span and log scope |
| `input` | The run's input, on `…/history/executions/{entryId}` only; `null` when none was recorded |
| `inputTooLarge` | `true` when the input was over the history's cap and not kept |

A 4.3 client ignores the seven members, and a 4.3 host sends none: its rows have no input.

**When a run was due, how late it started and why it ran**, from 4.9. See
[Execution history and misfires](dashboard.md#execution-history-and-misfires).

| Member | What |
|---|---|
| `dueTimeUtc` | When the run was due: the occurrence it serves, so a backfill is due when its slot was, and a retry when its occurrence was; `null` on a row written before 4.9 |
| `startDelay` | How late the run's job started, from when the attempt was due until the job was called; `null` on a row written before 4.9 |
| `origin` | `Schedule`, `Manual` or `Backfill`; `null` on a row written before 4.9 |
| `exceptionType` | The full name of the type of what the job threw; `null` on a row written before 4.9, and on a run that did not throw |

A 4.8 client ignores the four members, and a 4.8 host sends none.

**Who asked for the run**, from 4.10: `requestedBy`, a user name or an application's own audit entry id, on a manual
or backfill run; `null` on a scheduled run, on one nobody named, and on a row written before 4.10. See
[Who asked for the run](../how-tos/one-off-job.md#who-asked-for-the-run).

**What the run achieved for each item**, from 4.10. See [Report items](../how-tos/job-outcomes.md#report-items).

| Member | What |
|---|---|
| `itemCount` | How many items the run reported, every one; `null` on a run with no items, and on a row written before 4.10 |
| `failedItemCount` | How many of them failed; `null` as `itemCount` is |
| `items` | The items, failed first, on `…/history/executions/{entryId}` only: `[{ "key": "acme", "result": "Failed", "message": "timed out" }]`; `null` on every listing row |

- `itemCount` above the length of `items` means the row kept only the items that fit 16 KB.
- A 4.9 client ignores the three members, and a 4.9 host sends none. `HttpExecutionHistoryStore` leaves out an
  item whose `result` a newer host names and it cannot, and logs it once.

To run a failure again with its input, `POST …/jobs/{jobGroup}/{jobName}/trigger` with `input` under the
`QRTZ_JOB_INPUT` key of the body's `JobDataMap`. The dashboard does this through `AddQuartzHttpClient`.

### Filtering by job, time and result

On `…/history/executions`, from 4.4 unless the row says otherwise:

| Parameter | Matches |
|---|---|
| `jobGroup` and `jobName` | One job exactly. Both or neither; one alone is `400` |
| `triggerGroup` and `triggerName` | One trigger exactly. Both or neither; one alone is `400`. From 4.6 |
| `includeBackfills` | `true`: that trigger and the slots [backfilled](../how-tos/backfill.md) for it, which run under triggers of their own. Ignored without a trigger. From 4.9 |
| `fireInstanceId` | One firing exactly: `?fireInstanceId=web-01-17`. From 4.6 |
| `firedFrom` | Fired at or after, a `DateTimeOffset` |
| `firedBefore` | Fired before, exclusive |
| `results` | A result in the set: `?results=Failed,Cancelled` or `?results=Failed&results=Cancelled`. A row before 4.4 matches `Succeeded` or `Failed` |
| `origin` | One origin: `?origin=Backfill`. From 4.9 |
| `exceptionType` | The failures of one exception type, matched exactly by its full name: `?exceptionType=System.InvalidOperationException`. From 4.9 |
| `failedItems` | `true`: the runs with at least one failed item, whatever their result; `false`: the others, a run with no items among them. Not `true` or `false` is `400`. From 4.10 |

- A name that is no result is `400`, naming the ones that are. A name that is no origin is `400`, naming the ones that are.
- `jobGroup` and `jobName`, and `triggerGroup` and `triggerName` with `includeBackfills`, narrow `…/history/misfires` too.
- **A host before 4.4 ignores these parameters**, and one before 4.6 ignores the trigger and the firing, one before 4.9 the origin, the exception type and `includeBackfills`, and one before 4.10 `failedItems`; each
  answers every row. `HttpExecutionHistoryStore` reads the host's version from `GET {ApiPath}/schedulers/{name}`
  before its first filtered read, and throws `NotSupportedException` for an older host instead of sending the
  filter.

### Vetoes are listed when asked for

`…/history/misfires` lists `Missed` and `Overlap` rows unless `reasons` names others:

```http
GET /quartz-api/schedulers/QuartzScheduler/history/misfires?reasons=Missed,Overlap,Vetoed
```

- A 4.3 client reads `reason` through an enum with no `Vetoed`, and one such row fails its whole listing. The
  default keeps that client working against a 4.4 host.
- A 4.4 client names every reason it can read. `HttpExecutionHistoryStore` and the dashboard do.
- `…/history/misfires/count` counts `Missed` rows only, as before.

### Job run status

From 4.4. A status per job, folded from every execution the store records, so it outlives the rows. See
[Read a job's status](../how-tos/job-outcomes.md#read-a-job-s-status).

```json
{
  "job": { "name": "release-stale", "group": "billing" },
  "lastFiredAtUtc": "2026-08-26T12:00:00+00:00",
  "lastResult": "Failed",
  "lastDuration": "00:00:00.2500000",
  "lastSchedulerInstanceId": "web-01",
  "lastEntryId": "3f2a0e5b7d4f1a9e",
  "lastSummary": null,
  "lastSucceededAtUtc": "2026-08-26T11:00:00+00:00",
  "lastFailedAtUtc": "2026-08-26T12:00:00+00:00",
  "lastFailureMessage": "the job threw",
  "consecutiveFailures": 1,
  "runCount": 2,
  "failureCount": 1,
  "firstFiredAtUtc": "2026-08-26T11:00:00+00:00"
}
```

| Route | Answers |
|---|---|
| `GET …/history/job-status` | A page by job group, then name. `?failing=true` lists `consecutiveFailures > 0`; `false`, the rest |
| `GET …/history/job-status/{jobGroup}/{jobName}` | One status; `404` with problem details when no run is recorded |
| `POST …/history/job-status/fetch` | The statuses of the jobs named, at most 1000; a job with no recorded run is absent. A read, served when `ReadOnly` |

| Case | Answer |
|---|---|
| The store keeps no status (an `IDashboardHistoryStore` of your own) | `501`, `Quartz-ExceptionType: NotSupportedException`, the store's reason as `detail` |
| A host before 4.4 | `404` without problem details: no such route |

`HttpExecutionHistoryStore` raises `NotSupportedException` for both.

### Trigger run status

From 4.9. A status per trigger, with the job status's members and `trigger` for `job`. See
[Read a trigger's status](../how-tos/job-outcomes.md#read-a-trigger-s-status).

| Route | Answers |
|---|---|
| `GET …/history/trigger-status` | A page by trigger group, then name. `?failing=true` lists `consecutiveFailures > 0`; `false`, the rest |
| `POST …/history/trigger-status/fetch` | The statuses of the triggers named, at most 1000; a trigger with no recorded run is absent. A read, served when `ReadOnly` |

A store that keeps none answers `501`, as above. A host before 4.9 answers `404` without problem details.

**`AddQuartzHttpApi()` records the history.** It calls `AddQuartzExecutionHistory()`, which installs one recorder
into every scheduler in the container and keeps history in an in-memory store bounded by age and count, as the
dashboard's always has. To record nothing:

```csharp
services.AddQuartzExecutionHistory(options => options.MaxEntriesPerScheduler = 0);
```

**A scheduler on a persistent store can keep history in the database.**
[`UsePersistentStore(store => store.UseExecutionHistory())`](../tutorial/job-stores.md#execution-history-in-the-database)
writes both feeds to `QRTZ_EXECUTION_HISTORY` and `QRTZ_MISFIRE_HISTORY`. They survive a restart, and a whole
cluster writes one history, so the routes answer for every node.

Which history a route reads follows the [dashboard's rule](dashboard.md#execution-history-and-misfires):

- a named scheduler that called `UseExecutionHistory()`: its own database;
- any other scheduler: the container's shared store;
- a [store-attached window](dashboard.md#store-attached-targets): the database it is a window onto. If that
  store keeps no history, the routes answer `400` with the dashboard's explanation, not an empty page.

To keep history elsewhere, register your own `IExecutionHistoryStore` before `AddQuartzHttpApi()`. The shipped
registration is a `TryAdd`, and `UseExecutionHistory()` replaces only the in-memory default. A dashboard in the
same process reads the same store. When your store throws `NotSupportedException` from a read, every history
route answers `501` naming `NotSupportedException`, with the store's message as `detail`.
`HttpExecutionHistoryStore` raises it again as `NotSupportedException`.

### Jobs that need attention

From 4.10. What `scheduler.GetJobHealth()` answers in the host's process: each job that is failing, has a trigger in
`ERROR`, or has not succeeded within the window declared for it, and why. See
[Jobs that need attention](../how-tos/job-outcomes.md#jobs-that-need-attention).

| Route | Answers |
|---|---|
| `GET …/jobs/health` | The jobs that need attention, gravest first, then by group and name. Never the healthy: how a page of jobs is, every job of it, is the fetch's |
| `POST …/jobs/health/fetch` | Body `{ "jobs": [ { "name", "group" } ], "includeHealthy": false }`, at most 1000 jobs; `true` answers the healthy of them too. A read, served when `ReadOnly` |

```json
[
  {
    "job": { "name": "nightly-report", "group": "reports" },
    "status": "Unhealthy",
    "reasons": [
      {
        "kind": "NoSuccessWithin",
        "status": "Unhealthy",
        "consecutiveFailures": 0,
        "succeededWithin": "1.02:00:00",
        "lastSucceededAtUtc": "2026-11-30T01:00:00+00:00",
        "judgedFromUtc": "2026-11-30T01:00:00+00:00"
      }
    ],
    "requirement": { "within": "1.02:00:00", "status": "Unhealthy" },
    "runStatus": { "job": { "name": "nightly-report", "group": "reports" }, "lastResult": "Succeeded" }
  }
]
```

- `status` and `kind` travel as names. A kind a reader does not know comes from a newer host; leave it out.
- `runStatus` is the [job run status](#job-run-status) the verdict was made from (cut short above), `null` with no
  recorded run. `requirement` is `null` for a job held to no window.
- The host judges with its own health-check requirements and its own first-evaluation instants.

| Case | Answer |
|---|---|
| The history keeps no per-job status | `501`, `Quartz-ExceptionType: NotSupportedException` |
| A host before 4.10 | `404` without problem details to the listing; `404` or `405` to the fetch |

`HttpScheduler` raises `NotSupportedException` for all three.

### Run statistics

From 4.4. A scheduler's runs counted by result and timed, per bucket of fire time. See
[Count runs over time](../how-tos/job-outcomes.md#count-runs-over-time).

```http
GET /quartz-api/schedulers/QuartzScheduler/history/statistics?jobGroup=billing&jobName=release-stale&firedFrom=2026-08-26T10:00:00Z&bucket=01:00:00
```

```json
{
  "bucketSize": "01:00:00",
  "buckets": [
    {
      "startUtc": "2026-08-26T10:00:00+00:00",
      "runCount": 2,
      "succeededCount": 1,
      "failedCount": 1,
      "cancelledCount": 0,
      "skippedCount": 0,
      "p50Duration": "00:00:00.2000000",
      "p95Duration": "00:00:00.2900000",
      "maxDuration": "00:00:00.3000000"
    }
  ],
  "truncated": false
}
```

| Parameter | Matches |
|---|---|
| `schedulerInstanceId`, `jobContains`, `triggerContains`, `failedFinally`, `triggerGroup` + `triggerName`, `includeBackfills`, `fireInstanceId`, `firedFrom`, `firedBefore`, `results` | As on `…/history/executions` |
| `jobGroup` and `jobName` | One job exactly. `jobGroup` alone counts the group; `jobName` alone is `400` |
| `bucket` | A `TimeSpan`: `01:00:00` when absent, `1.00:00:00` for a day. Under `00:01:00` is `400` |

- A bucket starts at a whole multiple of `bucket`: an hour on the hour, a day at midnight UTC. One with no run
  is left out.
- `truncated` is `true` when the host's store stopped counting at its row limit; the shipped stores never do.

| Case | Answer |
|---|---|
| The store cannot count | `501`, `Quartz-ExceptionType: NotSupportedException` |
| A host before 4.4 | `404` without problem details: no such route |

`HttpExecutionHistoryStore` reads the host's version first and does not ask a host before 4.4. It raises
`NotSupportedException` for that host and for both answers above.

## Pause and resume report what they did

Every single-key mutation that can be a no-op answers `{ "applied": … }`:

- `POST …/jobs/{group}/{name}/pause`, `…/resume`
- `POST …/triggers/{group}/{name}/pause`, `…/resume`
- `POST …/triggers/{group}/{name}/reset-from-error-state`
- `POST …/triggers/{group}/{name}/unschedule`
- `POST …/jobs/{group}/{name}/interrupt`, `POST …/jobs/interrupt/{fireInstanceId}`
- `DELETE …/jobs/{group}/{name}`
- `DELETE …/calendars/{name}`

```json
{ "applied": true }
```

`applied` is `false` when the key does not exist or nothing changed (pausing a paused trigger, resuming one that
was not paused, resetting one not in the error state). `POST …/jobs/delete` and `POST …/triggers/unschedule` take
a key set and answer with keys, [like every key-set form](#a-whole-set-of-keys-in-one-call).

The group-matcher forms, `POST …/jobs/pause`, `…/jobs/resume`, `…/triggers/pause` and `…/triggers/resume`, are
the wire form of `PauseJobGroups`, `ResumeJobGroups`, `PauseTriggerGroups` and `ResumeTriggerGroups`. They return
the groups they recorded:

```json
{ "groups": [ "reporting", "imports" ] }
```

The `…/keys/pause` and `…/keys/resume` routes beside them return the keys they moved.

### A pause can say why

From 4.3. These routes take an optional body:

- `POST …/triggers/{group}/{name}/pause`, `…/triggers/pause`
- `POST …/jobs/{group}/{name}/pause`, `…/jobs/pause`
- `POST {ApiPath}/schedulers/{name}/pause-all`

```json
{ "reason": "vendor API is down until 18:00", "requestedBy": "alice" }
```

- **No body is the pause a 4.2 client makes.** It calls the reasonless `IScheduler` member, records nothing,
  and does not name the caller.
- Both members are optional. With a body, `requestedBy` left out is the authenticated user's name, the one the
  [mutation audit](#production-hardening) logs.
- A body that says nothing (no reason, no requester, nobody authenticated) is the reasonless pause too.

From 4.4, the key-set `POST …/triggers/keys/pause` and `…/jobs/keys/pause` take the same two members beside
the keys:

```json
{ "triggers": [ { "name": "nightly", "group": "reports" } ], "reason": "vendor API is down until 18:00" }
```

- **A key-set body with neither `reason` nor `requestedBy` is the reasonless pause, even from an authenticated
  caller.** It is the body every 4.3 client sends, so it is never put in the caller's name.
- With either, `requestedBy` left out is the authenticated user's name, as above.
- A 4.3 host reads the keys and ignores the rest, so it pauses the set without the reason.

The record is read back as `pause`:

| Where | Member |
|---|---|
| `GET …/triggers/{group}/{name}/state` | `"pause"`: the trigger's record while it is `Paused`, else `null` |
| `GET …/triggers/groups/{group}/paused`, `…/jobs/groups/{group}/paused` | `"pause"`: the group's record while it is paused, else `null` |
| Trigger listing header | `"pause"`: the trigger's own record, else `null` |

```json
{
  "state": "Paused",
  "pause": {
    "reason": "vendor API is down until 18:00",
    "requestedBy": "alice",
    "pausedAtUtc": "2031-06-17T10:00:00+00:00"
  }
}
```

`pause` is `null` for a pause that said nothing; in a record, either text may be `null`. A 4.2 client ignores
`pause`; a 4.2 host ignores the body. See [Pausing with a Reason](../how-tos/pausing-with-a-reason.md).

### A trigger can be scheduled paused

From 4.4. The `…/triggers/schedule` and `…/triggers/schedule-multiple` bodies take the members of
`ScheduleJobOptions` that store the triggers paused, in the call that stores them:

```http
POST /quartz-api/schedulers/core/triggers/schedule
Content-Type: application/json

{ "trigger": { … }, "job": { … }, "pauseReason": "awaiting approval", "pauseRequestedBy": "alice" }
```

| Member | Means |
|---|---|
| `paused` | Store the triggers paused. Either text sets it too |
| `pauseReason` | The record's `reason` |
| `pauseRequestedBy` | The record's `requestedBy`. Beside a reason, left out is the authenticated user's name |

- **`paused` with neither text is the reasonless pause, even from an authenticated caller.**
- `onConflict` beside any of them is `400`: `ScheduleTrigger` takes no options.
- A 4.3 host ignores all three and stores the triggers unpaused. `AddQuartzHttpClient` reads the host's version
  first and throws `NotSupportedException` against one older than 4.4, having sent nothing.

See [Scheduling a trigger paused](../how-tos/pausing-with-a-reason.md#scheduling-a-trigger-paused).

### A reschedule can keep a pause

From 4.11. The `…/reschedule` body takes the members of `RescheduleJobOptions` beside `newTrigger`:

```http
POST /quartz-api/schedulers/core/triggers/reports/nightly/reschedule
Content-Type: application/json

{ "newTrigger": { … }, "keepPause": true }
```

| Member | Means |
|---|---|
| `keepPause` | When the trigger replaced is paused, store the replacement paused with its record: reason, who asked and when |
| `paused` | Store the replacement paused, whatever the trigger replaced was. Wins over `keepPause`. Either text sets it too |
| `pauseReason` | The record's `reason` |
| `pauseRequestedBy` | The record's `requestedBy`. Beside a reason, left out is the authenticated user's name |

- The host's store decides the pause in the replace. See [Keeping a pause](../how-tos/rescheduling-jobs.md#keeping-a-pause).
- A host older than 4.11 ignores all four, and the replacement takes the state its groups give it.
  `AddQuartzHttpClient` reads the host's version first, and against an older host keeps the pause in separate
  calls: it reads the pause, reschedules, and pauses again.

### A whole set of keys in one call

The key-set forms take many keys in one request (one round trip and one scheduling signal) and answer with the
keys they applied to:

| Endpoint | Body | Answers |
|---|---|---|
| `POST …/jobs/keys/pause`, `…/jobs/keys/resume` | `{ "jobs": [ { "name": …, "group": … } ] }`; a pause may add [`reason`, `requestedBy`](#a-pause-can-say-why) | `{ "jobs": [ … ] }` |
| `POST …/triggers/keys/pause`, `…/triggers/keys/resume` | `{ "triggers": [ { "name": …, "group": … } ] }`; a pause may add `reason`, `requestedBy` | `{ "triggers": [ … ] }` |
| `POST …/triggers/keys/reset-from-error-state` | `{ "triggers": [ … ] }` | `{ "triggers": [ … ] }` |
| `POST …/jobs/delete` | `{ "jobs": [ { "name": …, "group": … } ] }` | `{ "jobs": [ … ] }` |
| `POST …/triggers/unschedule` | `{ "triggers": [ { "name": …, "group": … } ] }` | `{ "triggers": [ … ] }` |

- A key the operation did not apply to (names nothing, already paused, not in the error state) is **absent**
  from the answer, never an error.
- The answer keeps the request's order. `answer.length === request.length` means every key applied; otherwise
  the list shows which did.
- Pause, resume and reset are under `keys/` because the collection-level `pause` and `resume` are the
  group-matcher forms. `delete` and `unschedule` keep the plain path; their group forms are `delete-by-group` and
  `unschedule-by-group`.
- The server applies the whole set in one pass (one lock and one transaction on the ADO store) and signals the
  scheduling change once.
- Listener events stay per key: one `TriggerPaused` / `JobPaused` / `TriggerResumed` / `JobResumed` /
  `JobDeleted` / `JobUnscheduled` per applied key, none for the rest. There is no key-set listener event:
  `TriggersPaused(null)` means *every group*, and a monitoring listener would read it as a total outage.

### A whole group in one call

Delete by group to cancel everything sharing a trigger group (a saga, a tenant, a conversation) without listing
keys first, which would leave a window for another node to add one.

| Endpoint | Selects by | Answers |
|---|---|---|
| `POST …/jobs/delete-by-group` | `?groupEquals=`, `?groupStartsWith=`, `?groupEndsWith=`, `?groupContains=` | `{ "jobs": [ … ] }` |
| `POST …/triggers/unschedule-by-group` | the same four | `{ "triggers": [ … ] }` |

- The parameters are those of `…/jobs/pause` and `…/triggers/pause`. None given means *every group*.
- The answer is the removed keys, not group names.
- A non-durable job left with no triggers is removed with them but not named: an unschedule answers with
  triggers.
- The group is resolved inside the lock that empties it, and the scheduling change is signalled once.
- Listener events are per key: one `JobDeleted` or `JobUnscheduled` per removed key, none for an empty group.

## Editing a trigger in place

`POST …/triggers/{triggerGroup}/{triggerName}/update-details` changes a trigger's metadata and settings without
rescheduling it. Fire times, fire count and state are unchanged; only the fields in the body change. It is the
wire form of [`IScheduler.UpdateTriggerDetails`](../how-tos/rescheduling-jobs.md). It answers
`{ "applied": … }`, `false` (not `404`) when no trigger has the key, as for
[every single-trigger mutation](#response-shape-conventions).

**The body is a patch: an omitted member is left alone; a member present as `null` is cleared.** Sending every
member as `null` clears them all.

```json
{
  "description": "nightly export",
  "priority": 8,
  "calendarName": null
}
```

This sets the description and priority, removes the calendar, and leaves job data, misfire instruction, node
pin, execution group, retry policy, overlap policy and misfire threshold unchanged.

| Member | Type | Meaning |
|---|---|---|
| `description` | string or `null` | The trigger's description |
| `priority` | number | The trigger's priority |
| `jobDataMap` | object or `null` | Replaces the trigger's job data; `null` empties it |
| `calendarName` | string or `null` | Calendar to observe (must exist); `null` removes it |
| `misfireInstruction` | number | Misfire instruction code, as in a trigger body |
| `misfireInstructionFamily` | string or `null` | The schedule family of the code; see below |
| `preferredNode` | string or `null` | Node pin: `null` clears, `"*"` requests an automatic pin, else a scheduler instance id |
| `preferredNodeAuto` | bool | Sent with `preferredNode`: whether the pin was assigned automatically |
| `executionGroup` | string or `null` | The [execution group](../tutorial/execution-groups.md) whose thread limit applies; `null` leaves every group |
| `retryPolicy` | string or `null` | The [retry policy](../how-tos/retrying-failed-jobs.md) in stored form, e.g. `"fixed;3;00:00:30"`; `"none"` never retries; `null` removes the trigger's own, so it inherits the job type's or the scheduler's |
| `overlapPolicy` | string or `null` | The [overlap policy](../how-tos/overlap-policy.md) by name: `Skip`, `BufferOne`, `CancelPrevious`, `AllowAll`, `Default`; `null` is `Default`. From 4.3 |
| `misfireThreshold` | string or `null` | The trigger's [own misfire threshold](../tutorial/more-about-triggers.md#a-trigger-s-own-misfire-threshold) as a `TimeSpan`, `"00:15:00"`; `null` puts it back on the store's. From 4.6; an older host ignores it |
| `measureIntervalFromCompletion` | boolean or `null` | Whether a simple trigger is [measured from completion](../tutorial/simpletriggers.md#measured-from-completion); `null` is `false`. Refused for any other trigger. From 4.7; an older host ignores it |

**Name the misfire instruction's family.** `misfireInstructionFamily` is `Simple`, `Cron`, `CalendarInterval`,
`DailyTimeInterval` or `Recurrence`. The same number means a different policy per family (`2` is *do nothing*
for cron, *reschedule now with existing repeat count* for simple), so the scheduler refuses a code aimed at
another family. Omit the family to skip that check; that is the only way to set a code on a custom trigger type,
which belongs to none of the five.

::: warning A calendar name or a misfire instruction changes firing
Unlike the other fields, these change when the trigger fires. Neither recomputes fire times; the new value
applies at the next scheduling evaluation.
:::

A continuation cannot be edited here: what a trigger waits for is set when it is scheduled, and changing it is a
reschedule.

## Who asked for a run

From 4.10. `POST …/jobs/{jobGroup}/{jobName}/trigger` takes `requestedBy` beside `jobData`:

```json
{ "jobData": { "region": "eu-west" }, "requestedBy": "alice" }
```

- The run records it as its history row's [`requestedBy`](#execution-history), and the job reads it as
  `context.GetOccurrence().RequestedBy`. Left out or blank, the host records the authenticated user's name, as a
  pause does; a dashboard calling with a service identity names its visitor in the body.
- It is the caller's word: the host does not check it against the authenticated user, as with a pause's
  `requestedBy`. The audit line [`9007`](#production-hardening) names the authenticated caller.
- It is not job data: a body with `requestedBy` and no `jobData` needs `Operate`, as an empty body does.
- `HttpScheduler` sends `TriggerJobOptions.RequestedBy` here. A host older than 4.10 ignores the member: the run
  happens, recorded without a requester.
- Cut to 200 characters.

## Backfilling a trigger

From 4.3. `POST …/triggers/{triggerGroup}/{triggerName}/backfill` schedules one firing per slot the trigger had
in `[from, to)`. It runs [`Backfill`](../how-tos/backfill.md) on the host.

```json
{
  "from": "2026-09-09T00:00:00+00:00",
  "to": "2026-09-09T03:00:00+00:00",
  "maxSlots": 10,
  "spacing": "00:00:30",
  "executionGroup": "backfills",
  "requestedBy": "alice"
}
```

`from` and `to` are required; the rest are optional, with `BackfillOptions`' defaults. `requestedBy`, from 4.10,
is who asked for the backfill; left out, the host records the authenticated user, as for a
[trigger-now](#who-asked-for-a-run). The answer:

```json
{
  "slotsFound": 3,
  "scheduled": 2,
  "alreadyScheduled": 1,
  "firstSlot": "2026-09-09T00:00:00+00:00",
  "lastSlot": "2026-09-09T02:00:00+00:00",
  "triggers": [
    { "name": "hourly@2026-09-09T00:00:00Z", "group": "backfill:reports" },
    { "name": "hourly@2026-09-09T02:00:00Z", "group": "backfill:reports" }
  ]
}
```

| Case | Answer |
|---|---|
| No such trigger | `404` |
| `from` or `to` missing | `400` |
| `to` not after `from` | `400` |
| `to` after now on the host's clock | `400` |
| More slots than `maxSlots` | `400` |
| An option out of range | `400` |
| `ReadOnly` | `403` |

A `400` schedules nothing and carries the refusal as `detail`, with `Quartz-ExceptionType: BadHttpRequestException`.
A success is [audited](#production-hardening) once, as `BackfillTrigger`, however many slots it stored.

`Backfill` on an `HttpScheduler` is this one request. The host's refusals arrive as `ArgumentException`, with the
same words, and a missing trigger as `ObjectDoesNotExistException`, as in process. A host older than 4.3 answers
the route `404` without problem details; `HttpScheduler` then backfills through the routes that host has, a
request per slot.

## Upcoming fire times

From 4.7. `GET …/triggers/{triggerGroup}/{triggerName}/fire-times?count=3` answers the trigger's next fire times.
It runs [`GetUpcomingFireTimes`](../tutorial/more-about-triggers.md#upcoming-fire-times) on the host, for every
trigger type: in the trigger's own time zone, less what its calendar excludes, up to its end time.

```json
{
  "fireTimesUtc": [
    "2026-10-05T03:15:00+00:00",
    "2026-10-06T03:15:00+00:00",
    "2026-10-08T03:15:00+00:00"
  ]
}
```

| Case | Answer |
|---|---|
| No `count` | ten times |
| A trigger that does not fire again | an empty array |
| A simple trigger [measured from completion](../tutorial/simpletriggers.md#measured-from-completion) | its next fire time only |
| No such trigger | `404` |
| `count` outside 1 to 100, or not a number | `400` |
| `ReadOnly` | served: a read |

`GetUpcomingFireTimes` on an `HttpScheduler` is this one request. A host older than 4.7 answers the route `404`
without problem details; `HttpScheduler` then reads the trigger and its calendar and computes the times itself.

## Upcoming fires between two times

From 4.9. `GET …/triggers/upcoming-fires?from=&to=&take=&groupContains=` answers every fire of every trigger in
[`from`, `to`), earliest first, ties by trigger group then name. It is the dashboard's
[Agenda](dashboard.md#agenda). The host computes it from its store: each trigger's schedule advances from its next
fire time, in its own time zone, less what its calendar excludes, up to its end time.

| Parameter | Meaning |
|---|---|
| `to` | The window's end, excluded. Required |
| `from` | The window's start. Absent, or before the scheduler's now, it is now; `fromUtc` says which was used |
| `take` | The most fires to answer: 1 to 1000, `1000` by default. `MaxPageSize`, when lower, lowers both; `all` is that most |
| `groupContains` | Only triggers whose group contains this |

```json
{
  "fromUtc": "2026-11-25T00:00:00+00:00",
  "toUtc": "2026-11-25T02:00:00+00:00",
  "fires": [
    { "fireTimeUtc": "2026-11-25T00:15:00+00:00", "trigger": { "name": "nightly", "group": "reports" },
      "job": { "name": "export", "group": "reports" }, "state": "Normal", "executionGroup": null,
      "scheduleDescription": "Every day at 02:15 (Europe/Helsinki)", "onlyTheNext": false }
  ],
  "cut": false,
  "cutAtUtc": null,
  "triggersNotComputed": 0
}
```

| Case | Answer |
|---|---|
| A paused, blocked or error trigger | listed, with its `state` |
| A trigger with no next fire time | not listed |
| A simple trigger [measured from completion](../tutorial/simpletriggers.md#measured-from-completion) | its next fire only, `onlyTheNext: true` |
| A trigger whose calendar is missing, or that cannot be advanced | not listed; counted in `triggersNotComputed` |
| `take` fires listed and more in the window, or the step budget spent | `cut: true`; `cutAtUtc` is the last fire listed, and fires at or after it may be missing |
| `to` not after now | `400`: *The agenda lists what will fire; History lists what ran* |
| `to` more than 30 days ahead, or more than 7 days after the start | `400` |
| `take` outside 1 to 1000, above `MaxPageSize`, or not a number | `400` |
| More than 10,000 triggers due before `to` | `400`, naming the group filter |
| `ReadOnly` | served: a read |

- **The cost is bounded.** The host lists the triggers due before `to` a thousand headers at a time. It reads them a
  hundred at a time, in order of their next fire time, and only while one could still fire before the earliest
  fire not yet listed. All their walks share a budget of 1,000,000 steps, each a schedule step or a calendar check.
- **The fires are the schedules' times.** No misfire handling of an overdue trigger, `[DisallowConcurrentExecution]`,
  execution-group limit, standby or choice of node is simulated. An overdue trigger is listed at its schedule's times
  after the window starts. The answer is as of the read: a trigger added while it runs may be missing.
- Through an `HttpScheduler` it is this one request. A host older than 4.9 answers `404` without problem details;
  `HttpScheduler` then lists, reads and computes over the host's other routes, on its own clock.

## Overlap policies

From 4.3. A trigger's [overlap policy](../how-tos/overlap-policy.md) travels by name:

| Where | Member |
|---|---|
| Trigger body | `"overlapPolicy": "Skip"`, beside `continuationCondition`; absent for `Default` |
| Listing header | `"overlapPolicy"`, always present |
| `update-details` | `overlapPolicy`, [above](#editing-a-trigger-in-place) |
| Misfire history | `"reason"`: `Missed`, or `Overlap` for a firing `Skip` dropped; from 4.4, `Vetoed` [when asked for](#vetoes-are-listed-when-asked-for) |

A 4.2 client ignores the members, and a 4.2 host ignores `overlapPolicy` in a trigger body it is sent.

## Misfire thresholds

From 4.6. A trigger's [own misfire threshold](../tutorial/more-about-triggers.md#a-trigger-s-own-misfire-threshold)
travels as a `TimeSpan` string:

| Where | Member |
|---|---|
| Trigger body | `"misfireThreshold": "00:15:00"`; absent for a trigger on the store's |
| `update-details` | `misfireThreshold`, [above](#editing-a-trigger-in-place) |

A 4.5 client ignores the member, and a 4.5 host ignores it in a trigger body or an update it is sent.
A trigger scheduled through the API arrives deserialized, so its misfire instruction is stated and the
host's [default instruction](../tutorial/more-about-triggers.md#the-scheduler-s-default-instruction) does
not apply to it.

## Intervals measured from completion

From 4.7. A simple trigger [measured from completion](../tutorial/simpletriggers.md#measured-from-completion)
carries it as a boolean:

| Where | Member |
|---|---|
| Trigger body | `"measureIntervalFromCompletion": true`; absent on a fixed-rate trigger |
| `update-details` | `measureIntervalFromCompletion`, [above](#editing-a-trigger-in-place) |

A 4.6 client ignores the member and reads such a trigger as a fixed-rate one; a 4.6 host ignores it in a
trigger body or an update it is sent.

## Continuations

A [continuation](../how-tos/job-continuations.md) is a trigger that waits for another trigger's firing. It
travels wherever a trigger does: in a trigger body, in the listing header, and through `POST …/schedule-job`.

In a trigger body (what `GET …/triggers/{group}/{name}` returns and `schedule-job` accepts), three members sit
beside `retryPolicy`:

```json
{
  "continuesAfterTriggerName": "import",
  "continuesAfterTriggerGroup": "nightly",
  "continuationCondition": 6
}
```

`continuationCondition` is the stored integer there: `1` on success, `2` on failure, `4` on cancellation, `8` on
veto, `15` however it ends. All three are `null` on a trigger that waits for nothing.

A **listing header** uses the same members, with the condition as names, like
[every enum](#enums-travel-as-names) in a body the API composes:

```json
{
  "name": "reconcile", "group": "nightly",
  "state": "Awaiting",
  "continuesAfterTriggerName": "import",
  "continuesAfterTriggerGroup": "nightly",
  "continuationCondition": "OnFailure, OnCancellation"
}
```

`?state=Awaiting` lists waiting triggers; `GET …/triggers/{group}/{name}/state` answers `{ "state": "Awaiting" }`
for one.

::: warning `Awaiting` is a state a 4.1 client does not know
A **4.1** client reading a trigger listing or state from a **4.2** host meets `"Awaiting"` and throws, as a 4.0
client did with `SchedulerOrigin.Remote` from a 4.1 host. It only happens once continuations are scheduled, so
follow the [rolling-upgrade order](../how-tos/job-continuations.md#upgrading-a-running-cluster): migrate, roll
every node and client, then schedule continuations.
:::

## Configuration options

`QuartzHttpApiOptions`:

| Option | Default | What it does |
|---|---|---|
| `ApiPath` | `/quartz-api` | Base path of every endpoint; see [Where the API is served](#where-the-api-is-served) |
| `IncludeStackTraceInProblemDetails` | `false` | Adds `Quartz-ExceptionStackTrace` to errors, and a `500`'s real message to `detail` |
| `MaxPageSize` | `1000` | Most items one paged request returns; `0` is unbounded; see [Listing endpoints are paged](#listing-endpoints-are-paged) |
| `ReadOnly` | `false` | Refuses every mutating route with `403`; see [Serving reads only](#serving-reads-only) |
| `SchedulerAuthorizationPolicy` | none | Policy for every route naming a scheduler, evaluated against it; see [Authorizing per scheduler](#authorizing-per-scheduler) |
| `OperationAuthorizationPolicy` | none | Policy for every operation, at the operator role it needs; see [Operator roles](#operator-roles) |
| `IsJobTypeAllowed` | none | Predicate over a request's job type *name*; refused is `403`; see [Narrowing which job types may be named](#narrowing-which-job-types-may-be-named) |
| `EventStreamHeartbeatInterval` | `00:00:15` | Idle time before the [event stream](#the-event-stream) sends a `Heartbeat` |
| `AllowedOrigins` | empty | Origins a browser may call from; any other `Origin` is `403`. Empty checks nothing; see [Refusing cross-site requests](#refusing-cross-site-requests) |

- Set `EventStreamHeartbeatInterval` below the idle read timeout of any proxy in front of the API: nginx's
  `proxy_read_timeout` defaults to 60 seconds, Azure's front doors to 90.
- There is one set of options per process, not per scheduler. Calling `services.AddQuartzHttpApi(configure)`
  twice configures the same options; the last callback wins for settings both touch.

### Serving reads only

`ReadOnly = true` refuses every route that changes something:

```csharp
services.AddQuartzHttpApi(options => options.ReadOnly = true);
```

- A refusal is `403` with problem details reading *The Quartz HTTP API is configured as read-only.* It is decided
  **before** the handler: no body is read and no scheduler looked up, so refusals reveal nothing about which
  schedulers exist. It carries no `Quartz-ExceptionType`.
- Use it where the API only feeds a dashboard, a monitoring tool or a report. Route-level authorization would have
  to name thirty-odd routes.
- **Mutation is decided per route, not per verb.** The fetches, `POST {ApiPath}/schedulers/{name}/jobs/fetch`,
  `POST …/triggers/fetch`, `POST …/history/job-status/fetch`, `POST …/history/trigger-status/fetch` and
  `POST …/jobs/health/fetch`, are reads and are served. Every other non-`GET`
  is refused, including pause, resume, interrupt and reset-from-error-state.
- It binds only this API. The scheduler keeps firing, and a dashboard mapped beside it has its own
  [`QuartzDashboardOptions.ReadOnly`](dashboard.md#read-only-mode). A dashboard *fronting* this API from another
  process is bound by this setting and reports its refusal.

### Authorizing per scheduler

`RequireAuthorization(...)` on the mapping covers the whole API, which fits when every caller may reach every
scheduler. Otherwise, set `SchedulerAuthorizationPolicy`. Each request is then evaluated as
`IAuthorizationService.AuthorizeAsync(user, new SchedulerResource(name), policy)` against the route's
`{schedulerName}`.

- A refused caller gets `403` with problem details, decided **before** the scheduler lookup, so a `404` only
  answers names the caller may ask about.
- `GET {ApiPath}/schedulers` is filtered to the schedulers the caller may act on.
- The application writes one `AuthorizationHandler<TRequirement, SchedulerResource>`.
  `QuartzDashboardOptions.SchedulerAuthorizationPolicy` uses the same resource, so one handler serves both. Worked
  example: [Multi-tenancy](../multi-tenancy.md#authorizing-a-tenant-on-its-own-scheduler).
- Setting it without authorization services in the container fails at startup.
- It authorizes and never authenticates: an anonymous caller gets whatever the policy says (a `403` if refused).
  Keep `RequireAuthorization()` on the mapped group to challenge with a `401` first.

### Operator roles

From 4.8, `OperationAuthorizationPolicy` holds every route to the operator role it needs. Each request is
evaluated as `AuthorizeAsync(user, new SchedulerResource(name) { Operation = …, Access = … }, policy)`.
`RequireSchedulerRoles` builds the policy from the application's own roles:

<!-- snippet: sample_httpapi_operator_roles -->
```csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("QuartzOperators", policy => policy
        .RequireAuthenticatedUser()
        .RequireSchedulerRoles(roles =>
        {
            // The application's own roles, as ClaimsPrincipal.IsInRole reads them
            roles.Viewers.Add("ops-readonly");
            roles.Operators.Add("ops-oncall");
            roles.Administrators.Add("ops-admin");

            // Optional: move an operation that changes something to the other level
            roles.Operations["AddCalendar"] = SchedulerAccess.Operate;
        }));

builder.Services.AddQuartzHttpApi(options => options.OperationAuthorizationPolicy = "QuartzOperators");
```
<!-- endSnippet -->

| Role | Operations |
|---|---|
| `View` | Every `GET`, and the five reads that take a body of keys: `FetchJobs`, `FetchTriggers`, `FetchJobRunStatuses`, `FetchTriggerRunStatuses`, `FetchJobHealth` |
| `Operate` | `Start`, `Standby`, `PauseAll`, `ResumeAll`, `PauseJob`, `PauseJobs`, `PauseJobKeys`, `ResumeJob`, `ResumeJobs`, `ResumeJobKeys`, `PauseTrigger`, `PauseTriggers`, `PauseTriggerKeys`, `ResumeTrigger`, `ResumeTriggers`, `ResumeTriggerKeys`, `ResetTriggerFromErrorState`, `ResetTriggerKeysFromErrorState`, `InterruptJob`, `InterruptJobInstance`, `BackfillTrigger`, and `TriggerJob` without job data |
| `Administer` | `Shutdown`, `Clear`, `SetExecutionLimits`, `ClearExecutionLimits`, `AddJob`, `DeleteJob`, `DeleteJobs`, `DeleteJobsByGroup`, `ScheduleJob`, `ScheduleJobs`, `UnscheduleJob`, `UnscheduleJobs`, `UnscheduleJobsByGroup`, `RescheduleJob`, `UpdateTriggerDetails`, `AddCalendar`, `DeleteCalendar`, and `TriggerJob` with job data |

- Each role includes the ones below it. A caller in none of them may do nothing, reads included.
- The names are the endpoints' names, which the OpenAPI document publishes as operation ids.
- **`TriggerJob` with a non-empty job-data map needs `Administer`**: a stored `NativeJob` reads the command it
  runs from its job data. It is asked once the body is read, and no override lowers it. So neither a viewer nor
  an operator can name a job type or supply job data.
- A refusal is `403` with problem details: *Not authorized for DeleteJob on scheduler reporting: it needs
  Administer*, without `Quartz-ExceptionType`. It is decided after `SchedulerAuthorizationPolicy` and before
  `ReadOnly` and the handler, so no body is read and no scheduler looked up. Each is logged as event `9009` at
  `Warning`, with the user.
- `GET {ApiPath}/schedulers` lists the schedulers the caller may view.
- A handler that refuses `GetExecution` by name to keep captured logs from a caller refuses `GetFireInstanceLog`
  too: from 4.9 it reads the same lines while the firing runs. `SchedulerRoles.Operations` cannot move a read, so
  this takes a handler of your own reading `SchedulerResource.Operation`.
- `SchedulerRoles.Operations` moves an operation that changes something to `Operate` or `Administer`. A name the
  API does not publish, a read, or `View` is refused when the policy is built.
- The policies compose: `SchedulerAuthorizationPolicy` decides which schedulers a caller reaches, this one what
  they may do there, and `ReadOnly` bounds everybody.
- A handler of your own is an `AuthorizationHandler<TRequirement, SchedulerResource>` reading
  `SchedulerResource.Operation` and `SchedulerResource.Access`. The [dashboard](dashboard.md#operator-roles) asks
  its own `OperationAuthorizationPolicy` with the same resource, so one policy serves both. The
  [MCP endpoint](mcp.md#roles) (4.9) asks the same policy by these route names, so an override moves an MCP tool
  where it moves the route.
- Setting it without authorization services in the container fails at startup. It authorizes and never
  authenticates: add `RequireAuthenticatedUser()` to the policy, or `RequireAuthorization()` on the mapping, to
  challenge an anonymous caller with a `401`.

### Auditing every change

From 4.10, every `IOperatorActionAuditor` the application registers is asked before each request that changes
something, and told how it ended. The dashboard's [Auditing every change](dashboard.md#auditing-every-change) is the
reference; over HTTP:

- It is asked after the roles and `ReadOnly`, once the body is read, and before the scheduler is looked up, in the
  request's scope. Reads never reach it.
- A refusal is the `403` a role refusal is, with the reason where the role would be: *Not authorized for
  PauseTrigger on scheduler reporting: change freeze*. Event `9015` at `Warning`, and an Action Log entry where the
  dashboard is mapped.
- The outcome follows the answer: `Done` for a `2xx`, `NotApplied` for `{ "applied": false }` or a `404`,
  `Refused` for a `403`, `Failed` otherwise, and `Failed` for a caller that went away, whose change may have been
  made. A role's refusal is recorded as `Refused` with the role it needed.
- `RequestedBy` is the body's [`requestedBy`](#who-asked-for-a-run), else the caller. It is the caller's word:
  compare it with `User` to refuse a caller naming somebody else, keeping a dashboard's credential, which names its
  visitor.
- An auditor that throws while deciding refuses with *the audit could not be written* (`9016`); one that throws
  while recording leaves the answer as it was (`9017`).

### Refusing cross-site requests

::: warning
Do not authenticate the HTTP API with a cookie the browser sends on its own. Routes such as
`POST …/shutdown`, `start`, `standby`, and pause or resume without a body, take no body, so a plain HTML form on
any page the operator visits reaches them with no CORS preflight, carrying the cookie wherever it is
`SameSite=None` or the page is on a sibling of the API's site. Authenticate with a bearer token or an API-key
header, which a browser does not attach by itself, or set `AllowedOrigins`.
:::

From 4.9, `AllowedOrigins` lists the origins a browser may call the API from:

<!-- snippet: sample_httpapi_allowed_origins -->
```csharp
builder.Services.AddQuartzHttpApi(options =>
{
    // The pages that may call the API from a browser, as scheme://host[:port].
    // A request from any other page is refused with 403; a script sends no Origin and is unaffected.
    options.AllowedOrigins.Add("https://ops.example.com");
});
```
<!-- endSnippet -->

- A request whose `Origin` header is present and not listed is `403` with problem details, logged as `9005` at
  `Warning`. It is decided before anything else: before both policies, `ReadOnly` and the body.
- A request with no `Origin` passes: scripts, pipelines and `HttpScheduler` send none. A same-origin page's `GET`
  sends none either; list the API's own origin when a page of it posts.
- The comparison is exact on `scheme://host[:port]`, ignoring case, as a browser writes the header. A default
  port is left out, and `Origin: null` matches nothing. An entry that is not an origin fails at startup.
- Empty, the default, checks nothing, so no existing caller changes.

### Narrowing which job types may be named

Add-job, schedule and schedule-multiple take a job type name in the body. An authorized caller can name any
`IJob`, including `NativeJob` (which starts the executable its job data names) when `Quartz.Jobs` is on the
probing path. `IsJobTypeAllowed` restricts the names:

<!-- snippet: sample_httpapi_job_type_allow_list -->
```csharp
builder.Services.AddQuartzHttpApi(options =>
{
    // The predicate sees the job type name exactly as the request spelled it. A namespace
    // prefix therefore covers every spelling of the same type - with or without the
    // assembly's version, culture and public key token.
    options.IsJobTypeAllowed = jobType => jobType.StartsWith("Acme.Jobs.", StringComparison.Ordinal);
});
```
<!-- endSnippet -->

- A refused name is `403` with problem details whose `detail` names only the requested type.
- The refusal is per *request*: `schedule-multiple` stores none of its batch if one job is refused.
- Each refusal is logged as event `9005` at `Warning`.
- **The predicate sees a name, not a `Type`.** Nothing resolves it first, which would be the assembly probe this
  API avoids ([A job type is a name](#a-job-type-is-a-name-and-its-two-attribute-flags-may-be-absent)).
- **One type has several spellings**: `Acme.Jobs.Nightly, Acme.Jobs`, or with `Version`, `Culture` and
  `PublicKeyToken`. A namespace prefix covers them all; a set of exact strings is easy to get wrong.
- **A malformed name is still a `400`**, not a `403`.
- It is one predicate per process and does not receive the scheduler name, so it cannot allow a type for one
  scheduler only. The [dashboard](dashboard.md#narrowing-which-job-types-may-be-named) has its own
  `QuartzDashboardOptions.IsJobTypeAllowed`, configured separately.

## Through the dashboard host: `?target=`

From 4.9 a host that fronts other processes serves each target's schedulers through its one API: the
[dashboard host](dashboard-host.md#the-http-api), or any application that registers targets with
`AddQuartzHttpClient(options => options.Target = "w1")`, agents or attached stores, and maps this API. A request
names the target in the query; the route keeps the scheduler's own name:

```http
GET  /quartz-api/schedulers/QuartzScheduler/jobs?target=w1
POST /quartz-api/schedulers/reporting/triggers/nightly/at-midnight/pause?target=prod
```

- Without `target` a request is for the host's own scheduler of that name, as before 4.9. A name only targets hold
  is `404`, naming the `?target=` that would reach it.
- `target` blank, given twice, or containing `/` is `400`.
- `GET {ApiPath}/schedulers` lists every target's schedulers, each with `target`, `members` and `lastSeenUtc`.
- The host answers with its own handler, run against the `HttpScheduler` it reaches the target with — over HTTP
  or an agent's connection — or the window onto an attached store. No bytes are relayed, so the host must know
  any custom trigger or calendar type: register its serializer in the host.
- **Every answer to a request with `target` carries `Quartz-Target: <target>`**, percent-encoded. A host older
  than 4.9 ignores `?target=` and answers for its own scheduler of the bare name; check the header.
  `HttpScheduler` with a [gateway target](http-client.md#through-the-dashboard-host) checks it itself.

### Who may do what through a target

- Both policies are asked with `SchedulerResource { SchedulerName, Target }` before anything is resolved or sent. A
  refused caller gets the same `403` for a target that exists and one that does not, and the listing is filtered
  per name and target.
- The target is asked about in its own spelling: `?target=W1` is asked about as `w1`. A store window named by its bare
  name, with no `?target=`, is asked about with its store's target: a policy refusing `prod` refuses
  `…/schedulers/alpha` as it refuses `…/schedulers/alpha?target=prod`. [MCP](mcp.md#roles) and the dashboard ask by
  the same rule.
- **The target sees the host's credential**, not the caller's: an HTTP target its `BearerToken`, an agent the agent
  token. The caller's identity is not forwarded. What they did is in the host's audit line, `9007` naming the key,
  and in its dashboard's [Action Log](dashboard.md#action-log). A pause without `requestedBy` is recorded at the
  target in the caller's name.
- An agent's `MaxAccess` and the target's own policies still apply; their refusal is `403`.

### What a store-attached target serves

| Routes | Through `?target=<store>` |
|---|---|
| Reads: details, jobs, triggers, groups, states, pauses, calendars, fire times, upcoming fires, fire instances, cluster nodes | Served from the shared tables |
| History, misfires, statistics, run statuses, jobs needing attention | Served when the store was attached with `UseExecutionHistory()`; otherwise `400` saying so |
| `GET …/events` | `501`: a database carries no event feed |
| `GET …/jobs/fire-instances/{fireInstanceId}/log` | `Unreachable`: no process here runs the firing |
| Pause, resume, trigger now, interrupt, reset from error, schedule, reschedule, unschedule, backfill, add or delete a job, calendars, `Clear` | Served: writes to the shared tables, honoured by whichever node picks the work up |
| `Start`, `Standby`, `Shutdown` | `400`: they belong to one process. The bare name refuses them alike |

### When the target does not serve it

| Situation | Status | `detail` |
|---|---|---|
| Unknown target, or no such scheduler behind it | `404` | `Unknown scheduler w1/QuartzScheduler` |
| Nothing was sent: an agent offline, a refused connection, a name that did not resolve, a failed TLS handshake | `503` | `Target 'w1' is not reachable.` |
| No answer within the transport's timeout | `504` | `Target 'w1' did not answer in time.` A mutating route adds: *The change may or may not have been applied; read before retrying.* |
| The target refused the host's credential (`401`) | `502` | `Target 'w1' refused this host's credential.` |
| The target refused the operation (`403`) | `403` | `Target 'w1' refused:` and the target's own detail |
| The target's scheduler refused (`400` with `Quartz-ExceptionType`) | `400` | As the target answered |
| A route the target is too old to serve | `501` | Names `NotSupportedException` |
| The target failed (`5xx`), or answered something unreadable | `502` | `Target 'w1' failed.` |
| The connection broke after the request went: the answer ended early, was not HTTP, or broke the protocol | `502` | `Target 'w1' failed.` A mutating route adds the *may or may not have been applied* sentence: the target may have run it |

- No `detail` carries the target's address. The host logs `9010` (not reachable), `9011` (timed out), `9012`
  (refused, `Warning`) and `9014` (failed or refused the credential, `Error`), naming the target and the reason's
  class, never the address.
- None of these names a `Quartz-ExceptionType`.
- **There is no gateway timeout of its own.** An agent's `OperationTimeout` (30 s) or an HTTP target's `Timeout`
  applies; keep an HTTP target's at or below 30 s. The caller's cancellation reaches the target.

## Calling it from .NET

`Quartz.HttpClient` is the client half of this contract. Its `HttpScheduler` implements `IScheduler` over these
endpoints:

```shell
dotnet add package Quartz.HttpClient
```

<!-- snippet: sample_httpapi_client -->
```csharp
IScheduler scheduler = new HttpScheduler("MyScheduler", httpClient);
await scheduler.TriggerJob(new JobKey("nightly-report"));
```
<!-- endSnippet -->

With a container, register it and inject `IScheduler`, naming the `IHttpClientFactory` client that carries the base
address and authentication.

**The base address is the site root plus `ApiPath`, ending with `/`.** A base address of the site root alone
answers `404` on every call; one without the trailing slash is refused by the `HttpScheduler` constructor.

<!-- snippet: sample_httpapi_client_registration -->
```csharp
// The base address is the site root *plus the API path*, and it must end with "/"
builder.Services.AddHttpClient("quartz", client => client.BaseAddress = new Uri("https://scheduler.example.com/quartz-api/"));
builder.Services.AddQuartzHttpClient(schedulerName: "MyScheduler", httpClientName: "quartz");
```
<!-- endSnippet -->

Any HTTP client can speak this wire format. [HTTP Client](http-client.md) covers registration, authentication,
serializer matching and what does not travel.

## The wire contract is source-generated

The API's bodies are a closed set, described by a source-generated `JsonSerializerContext` shared by the server
and `Quartz.HttpClient`: schedulers, job details, trigger pages, problem details and every request body. A new
body must be added there.

Three things stay open:

- `ITrigger` and `ICalendar` are read and written by converters that consult the scheduler's serializer
  registry, so custom trigger and calendar types can travel;
- the values in a `JobDataMap` are whatever the application stored.

The generated contract is asked first and reflection second, so reflection covers only the payload, never the
contract.

The server writes its errors from generated `ProblemDetails` metadata, behind reflection, so a trimmed or native
AOT host answers them without it. The endpoints describe themselves to an OpenAPI generator the same way, so
such a host generates its OpenAPI document from 4.9.2. A native canary runs the server and the client on every
pull request; see [Publishing Trimmed and Native AOT](../how-tos/trimming-and-native-aot.md#the-worked-example).

## Production hardening

- Require authentication and authorization on `MapQuartzHttpApi()`. Startup refuses a mapping that states
  nothing, but also accepts `AllowAnonymous()`: do not use it just to silence the error.
- Do not expose this API or the [dashboard](dashboard.md) to a network you would not give a shell. A job's type
  is a string from the request, and `Quartz.Jobs` puts `NativeJob` within reach. Set `IsJobTypeAllowed` wherever
  the deployment's job types are known in advance; see
  [Narrowing which job types may be named](#narrowing-which-job-types-may-be-named).
- Keep `IncludeStackTraceInProblemDetails` off in production: it returns the stack trace *and* a `500`'s real
  message.
- Give each caller the least operator role it needs with `OperationAuthorizationPolicy`: a viewer reads, an
  operator pauses, resumes, triggers and interrupts, and only an administrator adds, deletes, reschedules, shuts
  down or triggers with job data; see [Operator roles](#operator-roles). Without it, **a caller who passes
  authorization is trusted with the whole API**, including every job's data map. `SchedulerAuthorizationPolicy`
  limits *which schedulers*, `IsJobTypeAllowed` *which job types*.
- **Every successful mutation is logged** at `Information` as event `9007`:
  `"Api user {User} performed {Operation} on scheduler {SchedulerName}: {Route}"`.
  - `{User}` is `HttpContext.User.Identity.Name`, or `(anonymous)`; authenticate the API for it to mean anything.
  - `{Operation}` is the endpoint's name; `{Route}` is the request path, which spells the target key.
  - One line per request, after the handler, for `2xx` answers only. A refusal is `9005`, or `9009` for a
    caller's role; a failure is `9003` or `9004`.
  - For a request with `?target=`, `{SchedulerName}` is the key, `w1/QuartzScheduler`: the route is the path and
    leaves the query out.
  - It is this process's log. From 4.9, a process that maps the [dashboard](dashboard.md#action-log) also enters
    every API change and role refusal in its Action Log, with *Via HTTP API*; dashboard actions are not here. All
    events: [Log Events](../log-events.md).
- Set `ReadOnly` where nothing should write through the API, such as a process that only feeds a dashboard,
  monitoring or reports; see [Serving reads only](#serving-reads-only).
- Leave `MaxPageSize` set, so one request cannot load an unbounded result.
- In a cluster, API calls are scheduler control operations with cluster-wide effect.
- There is **no rate limiting**. ASP.NET Core's rate limiter middleware applies as to any endpoint; Quartz
  configures none.
