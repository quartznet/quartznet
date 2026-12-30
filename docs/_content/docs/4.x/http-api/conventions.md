---
title: Names, paging and errors
description: What the requests and answers of the HTTP API have in common.
---

Bodies are JSON with camel-case names. Your own client should ignore members and names it does not know, because a newer host may send more.

## Names in a path

Percent-encode every group, name and id you put in a path: `nightly report` becomes `nightly%20report`.

Two kinds of name do not work in a path: one that contains `/`, and the names `.` and `..`. Send such keys in a body, with the routes that take [a set of keys](jobs-and-triggers.md#change-many-at-once).

## Values

| Kind | Form | Example |
|---|---|---|
| Date and time | ISO 8601 with an offset | `2026-10-05T03:15:00+00:00` |
| Duration | `d.hh:mm:ss` | `00:00:30`, `1.02:00:00` |
| Enum | Its C# name | `"state": "Paused"`, `?state=Paused` |
| Key | Name and group | `{ "name": "nightly", "group": "reports" }` |
| Job type | Type and assembly | `Acme.Jobs.NightlyReport, Acme.Jobs` |

Encode the `+` of an offset in a query string as `%2B`, or write the time in UTC with `Z`.

The API does not load a job type. A misspelled one is accepted, and fails when the job runs.

## Answers

| Request | Answer |
|---|---|
| A read | `200` with the object, or `404` |
| A change to one job, trigger or calendar | `{ "applied": true }` |
| A change to a set of keys | The keys it changed: `{ "jobs": […] }` or `{ "triggers": […] }` |
| Pausing or resuming groups | The groups: `{ "groups": […] }` |
| Scheduling or rescheduling | `{ "firstFireTimeUtc": "…" }` |
| Any other change | `200` with an empty body |

`applied` is `false` when the key does not exist or there was nothing to do, such as pausing a paused trigger. That is not an error.

## Paging

Lists of jobs, triggers, groups, calendars, running jobs and history come in pages:

```http
GET /quartz-api/schedulers/QuartzScheduler/triggers?groupEquals=reports&skip=0&take=100
```

```jsonc
{
  "items": [ /* … */ ],
  "hasMore": true,
  "totalCount": null
}
```

| Parameter | Default | Meaning |
|---|---|---|
| `skip` | `0` | How many items to leave out |
| `take` | `250` | How many to return. `all` means as many as the server allows |
| `includeTotalCount` | `false` | Fill `totalCount`, which costs one more query |

- Add `skip` until `hasMore` is `false`.
- The server allows [`MaxPageSize`](index.md#options) items, 1000 by default. A larger number is a `400`. `take=all` returns that many and sets `hasMore` when there are more.
- `?take=0&includeTotalCount=true` only counts.
- Jobs and triggers are sorted by group, then name. History is sorted newest first.

A list has the main fields of each item. For the whole objects, post their keys to `…/jobs/fetch` or `…/triggers/fetch`. A key that does not exist is missing from the answer.

## Filters

| Filter | On |
|---|---|
| `groupEquals`, `groupStartsWith`, `groupEndsWith`, `groupContains` | Jobs, triggers, running jobs |
| `nameEquals`, `nameStartsWith`, `nameEndsWith`, `nameContains` | The same, and groups and calendars |
| `ignoreCase=true` | Jobs, triggers. The two filters above then ignore upper and lower case (4.11.1 and later) |
| `jobGroup` with `jobName` | Triggers, running jobs |
| `state` | Triggers, running jobs |
| `calendarName`, `nextFireTimeBefore` | Triggers |
| `schedulerInstanceId` | Running jobs |
| `paused` | Groups |

Use at most one `group…` and one `name…` filter in a request. On running jobs, they match the trigger. The text is taken literally, so there are no wildcards. Without `ignoreCase`, the [job store](../triggers/query.md#queries) decides whether case matters.

Routes that change whole groups take the same four `group…` filters.

:::caution[No filter means every group]
`POST …/jobs/delete-by-group` without a filter deletes all jobs. The same holds for pausing, resuming and unscheduling groups.
:::

## Errors

An error is [problem details](https://www.rfc-editor.org/rfc/rfc9457):

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "The scheduler has been shut down",
  "Quartz-ExceptionType": "SchedulerException"
}
```

| Status | Meaning |
|---|---|
| `400` | The request is wrong, or the scheduler refused it |
| `401` | The caller is not signed in. This comes from your app, without a Quartz body |
| `403` | Not allowed: the role, the scheduler, the job type, the page's origin, or a read-only API |
| `404` | No such scheduler, job, trigger, calendar or run |
| `500` | The scheduler failed. The reason is in the log of the server, not in the answer |
| `501` | The scheduler cannot do this. A history store without run statuses is one case |

`Quartz-ExceptionType` names the .NET exception behind a `400`, `404` or `501`. Use it, not `detail`, to tell errors apart: a job that exists already is an `ObjectAlreadyExistsException`.

A parameter that is not a number or not a boolean, such as `?skip=abc`, gives a `400` without a body.

Requests with [`?target=`](targets.md#errors) can also answer `502`, `503` and `504`.

## Next

- [Change jobs and triggers](jobs-and-triggers.md)
- [Read execution history](history.md)
- [Routes](routes.md)
