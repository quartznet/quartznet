---
title: History, timeline and action log
description: Look up past runs, see what runs next, follow live events, and find out who changed what.
liquid: true
---

| You want to know | Open |
|---|---|
| How a run ended, and why it failed | [Execution History](#find-runs) |
| How runs line up in time | [Timeline](#timeline) |
| What will run tonight | [Agenda](#agenda) |
| What happens right now | [Live Logs](#live-logs) |
| Who paused a trigger | [Action Log](#action-log) |

## Keep the history

The history fills by itself, but by default it lives in memory. Each node keeps only its own runs, for 24 hours and at most 2000 of them, and forgets them when it stops.

With a database store, call `UseExecutionHistory()` on it. The dashboard then shows the runs of all nodes, also after a restart. [Execution history](../operations/history.md) shows how, and how to set how long runs are kept.

## Find runs

{% screenshot "history", alt: "Execution History with the chart open: runs per hour, their durations, and the list of runs with a failed one.", height: 1108 %}

Execution History lists runs with the newest first. A line above the list counts what the filters match: runs, success rate, failures and the longest run. **Chart** shows them over time.

Choose a column of the chart to see its runs (4.11 and later). The other filters stay, and **Any time** goes back to all the history. The chart on a job's page and on the Overview opens History in the same way.

| Result | Meaning |
|---|---|
| Succeeded | The job returned |
| Skipped | The job said that it had nothing to do. See [Report a job's result](../jobs/results.md) |
| Failed (retrying) | It failed, and another attempt follows |
| Failed | It failed, and no attempt follows |
| Cancelled | It was stopped |

A badge marks runs that no schedule started: *Manual* or *Backfill*. *Late* says how long after its planned time a run started.

Every filter is part of the address, so you can share what you see:

| Filter | Parameter |
|---|---|
| Time | `window=1h`, `24h`, `7d` or `30d` |
| A range of fire times, instead of `window` | `from=2026-12-30T10:00:00Z` and `before=2026-12-30T11:00:00Z` (4.11 and later) |
| Job or trigger, by a part of the name | `job`, `trigger` |
| Exactly one job | `jobGroup` and `jobName` |
| Exactly one trigger, with its backfills | `triggerGroup` and `triggerName` |
| Node | `node` |
| Result | `result=failed,cancelled` |
| Failed after all retries | `outcome=failed` |
| Why it ran | `origin=schedule`, `manual` or `backfill` (4.9 and later) |
| Exception | `exceptionType=System.TimeoutException` (4.9 and later) |
| Some items failed | `items=failed` (4.10 and later) |

**By job** shows the ten jobs behind the runs you filtered (4.11 and later). Choose **Most failures** or **Longest total time**. Select a job to list only its runs. The other filters stay.

- It is read again every 30 seconds and when a filter changes.
- It is not there with the *Origin*, *Exception* or *Items* filter.
- A scheduler in another process needs Quartz 4.11 there.

To count failures without counting each attempt, use `outcome=failed`: a job with three retries writes four failed runs for one bad night.

### Look at one run

Select the time of a run to open it. Its page shows the exception, the attempt, the node, who asked for it, its [result and items](../jobs/results.md), and its [log lines](../jobs/progress.md) if the scheduler keeps them.

{% screenshot "execution", alt: "The page of one run: node, times, result, a summary, and a table of the items it processed.", height: 1100 %}

### Run it again

**Run again** starts the job once more. It is offered on runs that failed for good.

- It passes the original input if the history recorded it. See `RecordInput` in [Report a job's result](../jobs/results.md). Otherwise the job runs with its own stored data, and the message says *without input*.
- Running with input needs the *administer* role.
- The job must still exist. A job that is not durable is deleted with its last trigger. `ScheduleJob<TJob, TInput>` creates durable jobs, so you can run those again.

### Runs that did not happen

Below the runs, **misfires** lists times when a job should have run and did not:

| Reason | Meaning |
|---|---|
| `Misfire` | The scheduler was down or too busy. See [Misfires](../triggers/misfires.md) |
| `Overlap` | The previous run was still going. See [Overlap policies](../triggers/overlap.md) |
| `Vetoed` | A trigger listener refused it |

:::note[No chart with an old database server]
The chart over a history in the database needs SQL Server 2012, MySQL 8.0, SQLite 3.25, Firebird 3, PostgreSQL or Oracle.
:::

## Timeline

The Timeline draws the runs of each job on a time axis, from the last ten minutes to seven days, and marks the next runs. Use it to see overlaps, gaps and jobs that take longer than before.

{% screenshot "timeline", alt: "The Timeline: a row for each job, with green and red bars for its runs and marks for the next ones.", height: 1000 %}

- **Older** and **Newer** move the window.
- The menu of a row runs, pauses or resumes the job or trigger.
- Only jobs that ran in the window have a row.
- It draws the latest 500 runs of the window and says so when there are more. Choose a shorter window or one job group.

**More filters** sets how often it refreshes. The default is 30 seconds for jobs and 5 seconds for triggers.

## Agenda

The Agenda lists every run that is due in a window, grouped by hour (4.9 and later). Use it before maintenance: choose the window, select what should not run, and press **Pause selected**.

:::caution[Nothing resumes them for you]
The triggers stay paused until you resume them. When you do, the [misfire instruction](../triggers/misfires.md) of each one decides whether the missed runs are made up.
:::

| Limit | Value |
|---|---|
| Length of the window | 7 days |
| How far ahead it may end | 30 days |
| Runs in the list | 1000. The page says where it stops |
| Triggers due in the window | 10,000. Above that, filter by group |

The list shows planned times. It does not know about overlaps, limits or a scheduler on standby. Paused triggers are listed and marked. A trigger that counts its interval from the end of the last run shows only its next one.

## Live Logs

Live Logs shows events as they happen: jobs that start and end, misfires, pauses, errors. It starts when you open the page, keeps the last hundred events, and is empty after a reload. A paused or resumed group is one row (4.11 and later).

- For a cluster, you see the events of the node the dashboard reaches, and the page names it. Give each node [its own target](remote.md#nodes-of-a-cluster) to see all of them.
- It has nothing to show for a scheduler that is only [attached through the database](database.md).

For anything you need later, use the history, or [traces, metrics and logs](../operations/telemetry.md).

## Action Log

The Action Log lists the changes made through this app, with the user, the time, the target and whether it worked. A pause shows its reason.

**Via** says where a change came from: *Dashboard*, *HTTP API* or *MCP* (4.9 and later). Changes that were refused are listed too.

:::caution[Not an audit trail]
The Action Log keeps the last 250 actions, in memory, of this app only. A restart empties it.
:::

For a record that lasts:

- **Your application log** gets every action as well. Dashboard actions are events `9100` (done), `9101` (failed) and `9118` (refused). HTTP API actions are `9007` and `9009`. See [Log events](../reference/log-events.md).
- **An auditor** writes each change to your own database, and can refuse it (4.10 and later). See [Secure the dashboard, HTTP API and MCP](../operations/security.md).

The user is the name your sign-in gives. With `AllowAnonymous()`, it is always `(anonymous)`.

## Next

- [Execution history](../operations/history.md): retention, the database, reading it in code
- [Report a job's result](../jobs/results.md)
- [Find out what is wrong](triage.md)
