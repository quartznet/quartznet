---
title: Change jobs and triggers
description: Schedule, run, pause, edit and backfill over the HTTP API, with the body of each request.
---

`$API` is the address of one scheduler and `$TOKEN` is a token of your app, as in [Set up the HTTP API](index.md#try-it):

```shell
API=http://localhost:5000/quartz-api/schedulers/QuartzScheduler
```

## Run a job now

```shell
curl -X POST -H "Authorization: Bearer $TOKEN" $API/jobs/reports/nightly-report/trigger
```

The body is optional:

```json
{
  "jobData": { "region": "eu" },
  "requestedBy": "alice"
}
```

- `jobData` is added to the data of the job for this run. Sending it needs the Administer role. For a job with a typed input, put the input under the key `QRTZ_JOB_INPUT`, as a string: an object as JSON text.
- `requestedBy` is kept in the history (4.10 and later). Without it, Quartz records the signed-in user. It is a note, not proof: a caller can write any name.

## Schedule a job

`POST …/triggers/schedule` stores a job and its trigger together:

```json
{
  "job": {
    "name": "nightly-report",
    "group": "reports",
    "jobType": "Acme.Jobs.NightlyReport, Acme.Jobs",
    "description": null,
    "durable": true,
    "requestsRecovery": false,
    "jobDataMap": {}
  },
  "trigger": {
    "triggerType": "CronTrigger",
    "key": { "name": "nightly-report", "group": "reports" },
    "jobKey": { "name": "nightly-report", "group": "reports" },
    "description": null,
    "calendarName": null,
    "jobDataMap": {},
    "misfireInstruction": 0,
    "startTimeUtc": "2026-10-01T00:00:00Z",
    "endTimeUtc": null,
    "priority": 5,
    "cronExpressionString": "0 0 3 * * ?",
    "timeZone": "Europe/Helsinki"
  },
  "replace": true
}
```

```json
{ "firstFireTimeUtc": "2026-10-01T00:00:00+00:00" }
```

**Send every trigger member shown here**, with `null` where you have no value. A missing one is an error. To see the members of the other types, create such a trigger in code and read it with `GET …/triggers/{group}/{name}`. The types are `CronTrigger`, `SimpleTrigger`, `CalendarIntervalTrigger`, `DailyTimeIntervalTrigger` and `RecurrenceTrigger`.

- Leave `job` out when the job is stored already.
- `misfireInstruction` always counts as set, so the scheduler's [`DefaultMisfireHandling`](../triggers/misfires.md#set-a-default-for-all-triggers) does not apply.
- Without `"replace": true`, a key that exists is a `400` with the type `ObjectAlreadyExistsException`.
- To start paused, add `"paused": true`, with `pauseReason` and `pauseRequestedBy` if you like (4.4 and later).
- `concurrentExecutionDisallowed` and `persistJobDataAfterExecution` on the job replace the attributes of its class. Leave them out to keep the attributes.

A trigger can also carry these:

| Member | Example | About |
|---|---|---|
| `retryPolicy` | `"fixed;3;00:00:30"` | [Retries](../jobs/retries.md) |
| `executionGroup` | `"reports"` | [Limits](../jobs/execution-groups.md) |
| `preferredNode` | `"node-1"` | [Preferred nodes](../operations/node-affinity.md) |
| `overlapPolicy` | `"Skip"` | [Overlapping runs](../triggers/overlap.md) (4.3 and later) |
| `misfireThreshold` | `"00:10:00"` | [Missed fire times](../triggers/misfires.md) (4.6 and later) |
| `measureIntervalFromCompletion` | `true` | [Intervals](../triggers/intervals.md) (4.7 and later) |

To run a trigger [after another one](../triggers/continuations.md), set `continuesAfterTriggerName`, `continuesAfterTriggerGroup` and `continuationCondition` (4.2 and later). The condition is a number: `1` after success, `2` after a failure, `4` after a cancellation, `8` after a veto, `15` always.

### When the trigger may exist

For a trigger whose job is stored, `onConflict` says what to do if the key is taken: `Throw`, `Replace`, `Keep` or `KeepEarlier`. The answer then has an `outcome`: `Created`, `Replaced` or `Kept`. It does not work together with `job` or `paused`.

### Several jobs at once

`POST …/triggers/schedule-multiple` takes `{ "jobsAndTriggers": [ { "job": …, "triggers": [ … ] } ], "replace": true }`. If one job type is not allowed, nothing is stored.

## Add a job

`POST …/jobs` stores a job without a trigger. Its body is `job`, as above, and `replace`. The job must be `durable`, or the scheduler refuses it. Set `storeNonDurableWhileAwaitingScheduling` to `true` when a trigger will follow.

## Pause and resume

```shell
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{ "reason": "Database upgrade", "requestedBy": "alice" }' \
  $API/triggers/reports/nightly-report/pause
```

The body is optional (4.3 and later). Without `requestedBy`, Quartz records the signed-in user, but a pause without a body records nobody. `reason` is cut to 250 characters and `requestedBy` to 200. You find both under `pause` in `…/state`, in the list of triggers, and in `…/paused` for a group.

[Pause and resume](../triggers/pause.md) explains what happens to the fire times in between.

## Replace a trigger

`POST …/triggers/{group}/{name}/reschedule` puts a new trigger in the place of the old one. The body is `{ "newTrigger": … }`, with the same members as above. `firstFireTimeUtc` is `null` when the old trigger did not exist, and nothing is stored then.

The new trigger is not paused, even when you had paused the old one. Only a paused group still holds it. Add `"keepPause": true` to keep its pause, or `"paused": true` to pause the new one (4.11 and later).

## Edit a trigger

`POST …/triggers/{group}/{name}/update-details` changes a trigger and keeps its schedule. A member you leave out stays as it is, and `null` clears it:

```json
{
  "description": "Paused in August",
  "priority": 7,
  "calendarName": null
}
```

You can edit `description`, `priority`, `jobDataMap`, `calendarName`, `misfireInstruction`, `executionGroup`, `preferredNode`, `retryPolicy`, `overlapPolicy`, `misfireThreshold` and `measureIntervalFromCompletion`.

- Send `misfireInstruction` with `misfireInstructionFamily`: `Simple`, `Cron`, `CalendarInterval`, `DailyTimeInterval` or `Recurrence`.
- A new calendar does not move the next fire time. It counts from the one after.
- A cron expression, an interval or a continuation needs a new trigger.

## Change many at once

These take a list of keys and work in one transaction:

```json
{
  "triggers": [
    { "name": "nightly-report", "group": "reports" },
    { "name": "weekly-report", "group": "reports" }
  ]
}
```

| Route | Body |
|---|---|
| `…/triggers/keys/pause`, `/resume`, `/reset-from-error-state` | `triggers` |
| `…/triggers/unschedule` | `triggers` |
| `…/jobs/keys/pause`, `/resume` | `jobs` |
| `…/jobs/delete` | `jobs` |

The answer lists the keys that changed. The two pause routes also take `reason` and `requestedBy` (4.4 and later).

To change whole groups, use a [filter](conventions.md#filters): `POST …/triggers/pause?groupStartsWith=reports`.

## Look ahead

`GET …/triggers/{group}/{name}/fire-times?count=5` answers the next fire times of one trigger as `fireTimesUtc`. `count` is 10 by default and at most 100.

`GET …/triggers/upcoming-fires?to=2026-10-02T00:00:00Z` answers the fires of all triggers up to a time:

| Parameter | Default | Limit |
|---|---|---|
| `from` | now | |
| `to` | required | 7 days after `from`, 30 days from now |
| `take` | `1000` | 1 to 1000 |
| `groupContains` | all groups. Ignores case (4.11.1 and later) | |

`cut` is `true` when there are more fires, and `cutAtUtc` says where the list ends. If more than 10,000 triggers are due, the answer is a `400`: filter by group. Both routes show the schedule only. They do not know about misfires, limits or overlaps.

## Backfill

`POST …/triggers/{group}/{name}/backfill` runs the fire times of a past period again:

```json
{
  "from": "2026-09-01T00:00:00Z",
  "to": "2026-09-08T00:00:00Z",
  "spacing": "00:01:00"
}
```

- `from` and `to` are required and may not be in the future.
- `maxSlots` is 1000 by default. A period with more fire times is a `400`, and nothing is scheduled.
- `spacing` is the time between the runs. Without it, all start now.
- `executionGroup` and `requestedBy` are optional.

The answer counts `slotsFound`, `scheduled` and `alreadyScheduled`, and lists the new `triggers`. See [Backfill](../triggers/backfill.md).

## Next

- [Read execution history](history.md): see what your change did
- [Names, paging and errors](conventions.md)
- [Secure the dashboard, HTTP API and MCP](../operations/security.md): the role each change needs
