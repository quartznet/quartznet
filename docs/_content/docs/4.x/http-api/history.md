---
title: Read execution history
description: List runs, find failing jobs, count runs over time and read the log of a running job over HTTP.
---

`AddQuartzHttpApi()` turns on a history in memory: the last 2000 runs of each scheduler on this node, for 24 hours, and lost on a restart. Add `UseExecutionHistory()` to keep it in the database for the whole cluster. [Execution history](../operations/history.md) shows how.

`$API` and `$TOKEN` are those of [Change jobs and triggers](jobs-and-triggers.md).

## List runs

```shell
curl -H "Authorization: Bearer $TOKEN" "$API/history/executions?results=Failed&take=20"
```

```jsonc
{
  "items": [
    {
      "entryId": "8412",
      "jobGroup": "reports",
      "jobName": "nightly-report",
      "triggerGroup": "reports",
      "triggerName": "nightly-report",
      "schedulerInstanceId": "node-1",
      "firedAtUtc": "2026-10-05T00:00:00.02+00:00",
      "duration": "00:00:04.1200000",
      "result": "Failed",
      "exceptionType": "System.TimeoutException",
      "exceptionMessage": "The report server did not answer."
      // … and more
    }
  ],
  "hasMore": false,
  "totalCount": null
}
```

The newest run comes first, in [pages](conventions.md#paging). Other useful members:

| Member | Meaning |
|---|---|
| `summary`, `metrics` | What the job [reported](../jobs/results.md) |
| `retryAttempt`, `retryScheduled` | Which retry this was, and whether another follows |
| `dueTimeUtc`, `startDelay` | When it should have started, and how late it was |
| `origin`, `requestedBy` | Why it ran, and who asked |
| `itemCount`, `failedItemCount` | How many items it handled |

`GET …/history/executions/{entryId}` adds the `log`, the `input` and the `items` of one run.

## Filter runs

| Filter | Keeps |
|---|---|
| `jobContains`, `triggerContains` | Names that contain a text |
| `jobGroup` with `jobName` | One job (4.4 and later) |
| `triggerGroup` with `triggerName` | One trigger (4.6 and later) |
| `fireInstanceId` | One run (4.6 and later) |
| `results` | `Succeeded`, `Failed`, `Cancelled`, `Skipped`. Several with commas (4.4 and later) |
| `failedFinally=true` | Failures with no retry to come |
| `failedItems=true` | Runs with a failed item (4.10 and later) |
| `exceptionType` | One type of exception (4.9 and later) |
| `firedFrom`, `firedBefore` | A period (4.4 and later) |
| `origin` | `Schedule`, `Manual` or `Backfill` (4.9 and later) |
| `includeBackfills=true` | With `triggerGroup` and `triggerName`: also the backfills of that trigger (4.9 and later) |
| `schedulerInstanceId` | One node |

Send both halves of a key. One without the other is a `400`.

## Find failing jobs

`GET …/history/job-status?failing=true` has one row for each job whose last run failed with no retry to come (4.4 and later):

```jsonc
{
  "job": { "name": "nightly-report", "group": "reports" },
  "lastResult": "Failed",
  "lastFiredAtUtc": "2026-10-05T00:00:00.02+00:00",
  "lastSucceededAtUtc": "2026-10-02T00:00:00.01+00:00",
  "lastFailureMessage": "The report server did not answer.",
  "consecutiveFailures": 3,
  "runCount": 214,
  "failureCount": 5
  // … and more
}
```

- `…/history/job-status/{group}/{name}` reads one job. `404` means that it has no recorded run.
- `POST …/history/job-status/fetch` with `{ "jobs": [ … ] }` reads up to 1000.
- `…/history/trigger-status` answers the same for triggers (4.9 and later). It takes `{ "triggers": [ … ] }`.

## Jobs that need attention

`GET …/jobs/health` lists only the jobs with a problem, the worst first (4.10 and later). Each has a `status` and its `reasons`:

| `kind` of a reason | Meaning |
|---|---|
| `Failing` | The last runs failed |
| `TriggerInError` | A trigger is in the error state and does not fire |
| `NoSuccessWithin` | No success in the time you set for the job |

`POST …/jobs/health/fetch` with `{ "jobs": [ … ], "includeHealthy": true }` checks up to 1000 jobs you name. [Job health](../operations/job-health.md) shows how to set the rules.

## Count and time runs

`GET …/history/statistics?firedFrom=2026-10-01T00:00:00Z&bucket=1.00:00:00` answers one bucket per day (4.4 and later). Each has `startUtc`, `runCount`, a count for each result, and `p50Duration`, `p95Duration` and `maxDuration`.

- `bucket` is one hour by default and at least one minute.
- `jobGroup` alone counts a whole group. Add `jobName` for one job.
- A bucket without runs is left out. Draw it as zero.

`GET …/history/job-statistics?firedFrom=2026-10-01T00:00:00Z` answers the jobs that failed most (4.11 and later). Each has `job`, `runCount`, `failedCount`, `averageDuration`, `maxDuration` and `totalDuration`.

- `order` is `MostFailures` by default, or `LongestTotalDuration`.
- `take` is 10 by default and at most 100.
- The filters are those of `…/history/statistics`.

## Misfires

`GET …/history/misfires` lists fire times that were missed, or skipped because the last run was still going. Add `?reasons=Vetoed` to see the runs a listener vetoed.

`GET …/history/misfires/count?since=2026-10-05T00:00:00Z` counts the missed ones only. `since` is required.

## The log of a running job

`GET …/jobs/fire-instances/{fireInstanceId}/log` reads what a job has logged so far (4.9 and later). Turn on `UseExecutionLogCapture()` first. The id comes from `…/jobs/fire-instances`.

```json
{
  "status": "Running",
  "schedulerInstanceId": "node-1",
  "entries": ["Read 400 rows", "Read 800 rows"],
  "next": 2,
  "missed": 0,
  "hasMore": false
}
```

To follow the log, send `next` back as `?after=2`. If `hasMore` is `true`, ask again at once. `missed` counts lines that were dropped before you read them. One answer has up to 500 lines (`take`, at most 1000) and 64 KB.

| `status` | What to do |
|---|---|
| `Running` | Ask again for more |
| `NotCaptured` | The job runs, but its log is not captured |
| `NotRunning` | The run ended. Read the log from the history |
| `Unreachable` | The job runs on another node. Ask the node in `schedulerInstanceId` |

:::caution[A log can hold secrets]
Everyone who may read the scheduler can read the logs and inputs of its jobs.
:::

## When history is not there

A history store of your own may not support statuses, statistics or a newer filter. Those requests then answer `501`.

## Next

- [Event stream](events.md): hear about runs as they happen
- [Execution history](../operations/history.md): what is kept, and for how long
- [Routes](routes.md#history)
