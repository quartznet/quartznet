---
title: Routes
description: Every endpoint of the HTTP API, with its method, its path and what it does.
---

`…` stands for `/quartz-api/schedulers/{scheduler}`, where `/quartz-api` is the [base path](index.md#options) you set. An unknown scheduler answers `404`. Every route with a scheduler also takes [`?target=`](targets.md).

*Operation* is the name you use to [move an operation to another role](../operations/security.md#operator-roles) or to [refuse it in an agent](../dashboard/agent.md#3-limit-what-the-dashboard-may-do). It is also the `operationId` in OpenAPI.

[Answers](conventions.md#answers) says what a change returns. The role each route needs is on [Secure the dashboard, HTTP API and MCP](../operations/security.md).

## Schedulers

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `/quartz-api/schedulers` | `GetAllSchedulers` | List all [schedulers](#the-list-of-schedulers) |
| `GET` | `…` | `GetSchedulerDetails` | Status, thread pool, store and version |
| `GET` | `…/nodes` | `GetClusterNodes` | List the [nodes of the cluster](#nodes) |
| `GET` | `…/context` | `GetSchedulerContext` | The scheduler context, each value as text |
| `GET` | `…/events` | `StreamEvents` | [Stream events](events.md) |
| `POST` | `…/start` | `Start` | Start. `?delay=00:00:30` waits first |
| `POST` | `…/standby` | `Standby` | Stop firing, without a shutdown |
| `POST` | `…/shutdown` | `Shutdown` | Shut down. `?waitForJobsToComplete=true` waits for running jobs |
| `POST` | `…/pause-all`, `…/resume-all` | `PauseAll`, `ResumeAll` | Pause or resume every trigger |
| `POST` | `…/clear` | `Clear` | Delete every job, trigger and calendar |
| `GET` | `…/execution-limits` | `GetExecutionLimits` | Read the [execution limits](../jobs/execution-groups.md) |
| `POST` | `…/execution-limits` | `SetExecutionLimits` | Replace all limits |
| `DELETE` | `…/execution-limits` | `ClearExecutionLimits` | Remove all limits |

:::caution[The context is readable]
`…/context` shows every value in the scheduler context to anyone who may read. Keep passwords and keys out of it.
:::

## Jobs

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `…/jobs` | `QueryJobs` | List jobs |
| `POST` | `…/jobs` | `AddJob` | [Add a job](jobs-and-triggers.md#add-a-job) without a trigger |
| `POST` | `…/jobs/fetch` | `FetchJobs` | Read up to 1000 jobs by key |
| `GET` | `…/jobs/{group}/{name}` | `GetJobDetails` | Read a job |
| `DELETE` | `…/jobs/{group}/{name}` | `DeleteJob` | Delete a job and its triggers |
| `GET` | `…/jobs/{group}/{name}/exists` | `CheckJobExists` | Whether it exists |
| `GET` | `…/jobs/{group}/{name}/triggers` | `GetJobTriggers` | Read its triggers |
| `POST` | `…/jobs/{group}/{name}/trigger` | `TriggerJob` | [Run it now](jobs-and-triggers.md#run-a-job-now) |
| `POST` | `…/jobs/{group}/{name}/pause` or `/resume` | `PauseJob`, `ResumeJob` | Pause or resume it |
| `POST` | `…/jobs/{group}/{name}/interrupt` | `InterruptJob` | Interrupt all its runs |
| `POST` | `…/jobs/pause`, `…/jobs/resume` | `PauseJobs`, `ResumeJobs` | Pause or resume groups |
| `POST` | `…/jobs/keys/pause`, `…/jobs/keys/resume` | `PauseJobKeys`, `ResumeJobKeys` | Pause or resume a set of keys |
| `POST` | `…/jobs/delete` | `DeleteJobs` | Delete a set of keys |
| `POST` | `…/jobs/delete-by-group` | `DeleteJobsByGroup` | Delete groups |
| `GET` | `…/jobs/groups` | `QueryJobGroups` | List groups. `?paused=true` filters |
| `GET` | `…/jobs/groups/{group}/paused` | `IsJobGroupPaused` | Whether a group is paused, and why |
| `GET` | `…/jobs/health` | `QueryJobHealth` | [Jobs that need attention](history.md#jobs-that-need-attention) (4.10 and later) |
| `POST` | `…/jobs/health/fetch` | `FetchJobHealth` | The same for up to 1000 jobs by key |

## Running jobs

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `…/jobs/fire-instances` | `QueryFireInstances` | List what [runs now](#runs) |
| `GET` | `…/jobs/fire-instances/{fireInstanceId}/log` | `GetFireInstanceLog` | [Read its log](history.md#the-log-of-a-running-job) (4.9 and later) |
| `POST` | `…/jobs/interrupt/{fireInstanceId}` | `InterruptJobInstance` | Interrupt one run |

## Triggers

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `…/triggers` | `QueryTriggers` | List triggers |
| `POST` | `…/triggers/schedule` | `ScheduleJob` | [Schedule a trigger](jobs-and-triggers.md#schedule-a-job), with or without its job |
| `POST` | `…/triggers/schedule-multiple` | `ScheduleJobs` | Schedule several jobs with their triggers |
| `POST` | `…/triggers/fetch` | `FetchTriggers` | Read up to 1000 triggers by key |
| `GET` | `…/triggers/{group}/{name}` | `GetTrigger` | Read a trigger |
| `GET` | `…/triggers/{group}/{name}/exists` | `CheckTriggerExists` | Whether it exists |
| `GET` | `…/triggers/{group}/{name}/state` | `GetTriggerState` | Its state, and why it is paused |
| `GET` | `…/triggers/{group}/{name}/fire-times` | `GetTriggerFireTimes` | Its [next fire times](jobs-and-triggers.md#look-ahead) (4.7 and later) |
| `GET` | `…/triggers/upcoming-fires` | `QueryUpcomingFires` | [All fires](jobs-and-triggers.md#look-ahead) between two times (4.9 and later) |
| `POST` | `…/triggers/{group}/{name}/pause` or `/resume` | `PauseTrigger`, `ResumeTrigger` | Pause or resume it |
| `POST` | `…/triggers/{group}/{name}/reset-from-error-state` | `ResetTriggerFromErrorState` | Let it fire again after an error |
| `POST` | `…/triggers/{group}/{name}/reschedule` | `RescheduleJob` | [Replace it](jobs-and-triggers.md#replace-a-trigger) |
| `POST` | `…/triggers/{group}/{name}/update-details` | `UpdateTriggerDetails` | [Edit it](jobs-and-triggers.md#edit-a-trigger) and keep its schedule |
| `POST` | `…/triggers/{group}/{name}/backfill` | `BackfillTrigger` | [Run past fire times](jobs-and-triggers.md#backfill) (4.3 and later) |
| `POST` | `…/triggers/{group}/{name}/unschedule` | `UnscheduleJob` | Delete it |
| `POST` | `…/triggers/pause`, `…/triggers/resume` | `PauseTriggers`, `ResumeTriggers` | Pause or resume groups |
| `POST` | `…/triggers/keys/pause`, `…/triggers/keys/resume` | `PauseTriggerKeys`, `ResumeTriggerKeys` | Pause or resume a set of keys |
| `POST` | `…/triggers/keys/reset-from-error-state` | `ResetTriggerKeysFromErrorState` | Reset a set of keys |
| `POST` | `…/triggers/unschedule` | `UnscheduleJobs` | Delete a set of keys |
| `POST` | `…/triggers/unschedule-by-group` | `UnscheduleJobsByGroup` | Delete groups |
| `GET` | `…/triggers/groups` | `QueryTriggerGroups` | List groups. `?paused=true` filters |
| `GET` | `…/triggers/groups/{group}/paused` | `IsTriggerGroupPaused` | Whether a group is paused, and why |

## Calendars

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `…/calendars` | `QueryCalendarNames` | List calendar names |
| `POST` | `…/calendars` | `AddCalendar` | Add a calendar. `replace` and `updateTriggers` are in the body |
| `GET` | `…/calendars/{name}` | `GetCalendar` | Read a calendar |
| `DELETE` | `…/calendars/{name}` | `DeleteCalendar` | Delete a calendar |
| `GET` | `…/calendars/{name}/exists` | `CheckCalendarExists` | Whether it exists |

## History

[Read execution history](history.md) shows the filters and answers.

| Method | Path | Operation | What it does |
|---|---|---|---|
| `GET` | `…/history/executions` | `QueryExecutionHistory` | List runs |
| `GET` | `…/history/executions/{entryId}` | `GetExecution` | Read a run with its log, input and items |
| `GET` | `…/history/misfires` | `QueryMisfireHistory` | List misfires |
| `GET` | `…/history/misfires/count` | `CountMisfires` | Count misfires. `?since=` is required |
| `GET` | `…/history/job-status` | `QueryJobRunStatuses` | List the status of each job (4.4 and later) |
| `GET` | `…/history/job-status/{group}/{name}` | `GetJobRunStatus` | Read the status of one job |
| `POST` | `…/history/job-status/fetch` | `FetchJobRunStatuses` | Read the status of up to 1000 jobs |
| `GET` | `…/history/trigger-status` | `QueryTriggerRunStatuses` | List the status of each trigger (4.9 and later) |
| `POST` | `…/history/trigger-status/fetch` | `FetchTriggerRunStatuses` | Read the status of up to 1000 triggers |
| `GET` | `…/history/statistics` | `QueryExecutionStatistics` | Count and time runs per hour or day (4.4 and later) |
| `GET` | `…/history/job-statistics` | `QueryJobExecutionStatistics` | Rank jobs by failures or total run time (4.11 and later) |

## Details of some answers

### The list of schedulers

`status` and `schedulerInstanceId` are `null` for a scheduler that is registered but not built yet. Its other routes answer `404` until it is.

| `origin` | The scheduler |
|---|---|
| `Container` | Registered with `AddQuartz` |
| `Runtime` | Built and added by your own code |
| `Remote` | In another process, reached with `AddQuartzHttpClient` |
| `Agent` | In another process that [connected itself](../dashboard/agent.md) |
| `Window` | Read [from its database](../dashboard/database.md) |
| `Cluster` | One cluster behind several targets, named in `members` |

### Nodes

| `state` | Meaning |
|---|---|
| `Alive` | Checks in on time |
| `Overdue` | Missed a check-in |
| `Failed` | Other nodes take over its work, then it leaves the list |

The node that answered has `isCurrentNode: true` and comes first. Without clustering it is the only one, and its check-in times are `null`.

### Runs

With a database store, `…/jobs/fire-instances` shows the whole cluster.

- `?state=Any` adds runs that are only reserved, and `?state=Acquired` shows only those.
- `progress` and `progressMessage` are what the job [last reported](../jobs/progress.md).
- An interrupt only asks the job to stop. A run on another node hears it at that node's next check-in (4.6 and later). [Stop a running job](../jobs/stop.md) explains more.

## Next

- [Names, paging and errors](conventions.md)
- [Change jobs and triggers](jobs-and-triggers.md)
- [Read execution history](history.md)
