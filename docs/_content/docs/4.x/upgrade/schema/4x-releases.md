---
title: Schema changes in 4.x releases
description: The migration scripts of each 4.x release, which are mandatory, and what to wait for until every server is updated.
---

Run the scripts of every version between yours and the new one, oldest first. [Database schema changes](index.md) says how to run them. 4.1, 4.5 and 4.8 changed nothing.

In the tables below:

- **Mandatory**: 4.x does not start without it.
- **With history**: needed only when you call [`UseExecutionHistory()`](../../operations/history.md). Then it is mandatory.
- **Optional**: makes some queries faster.

You can run every script while servers of the previous version work. Update all servers before you use a new feature, because an older server ignores the new columns.

## Version 4.2

| Script in `4.2/` | Needed | Adds |
|---|---|---|
| `add_continuations_<db>.sql` | Mandatory | `CONTINUES_TRIGGER_NAME`, `CONTINUES_TRIGGER_GROUP`, `CONTINUATION_CONDITION` |
| `add_execution_history_<db>.sql` | With history | Tables `QRTZ_EXECUTION_HISTORY` and `QRTZ_MISFIRE_HISTORY` |

**Until all servers run 4.2,** schedule no [continuations](../../triggers/continuations.md#before-you-use-it-in-an-older-cluster). A 4.1 server does not start them, and must not pause, resume or reschedule one.

### History columns missing in 4.2.0

In 4.2.0, two table scripts for SQL Server forgot two columns: `tables_sqlServerMOT.sql` and `tables_sqlServer_Below2016.sql`. If you created your database with one of them and use the history, writing to it fails with `Invalid column name 'RETRY_ATTEMPT'`. Add the columns:

```sql
IF COL_LENGTH('dbo.QRTZ_EXECUTION_HISTORY', 'RETRY_ATTEMPT') IS NULL
    ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [RETRY_ATTEMPT] int NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.QRTZ_EXECUTION_HISTORY', 'RETRY_SCHEDULED') IS NULL
    ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [RETRY_SCHEDULED] bit NOT NULL DEFAULT 0;
```

## Version 4.3

| Script in `4.3/` | Needed | Adds |
|---|---|---|
| `add_fire_progress_<db>.sql` | Mandatory | `PROGRESS`, `PROGRESS_MESSAGE` |
| `add_overlap_policy_<db>.sql` | Mandatory | `OVERLAP_POLICY` |
| `add_pause_reason_<db>.sql` | Mandatory | `PAUSE_REASON`, `PAUSED_BY`, `PAUSED_AT`, in three tables |
| `add_execution_log_<db>.sql` | With history | `EXECUTION_LOG` |
| `add_misfire_reason_<db>.sql` | With history | `REASON` |

The two history scripts need the tables of 4.2.

**Until all servers run 4.3:**

- Set no [overlap policy](../../triggers/overlap.md). A 4.2 server lets the runs overlap.
- Do not rely on [pause reasons](../../triggers/pause.md#in-an-older-cluster). A 4.2 server stores none, and leaves an old one behind when it resumes a trigger.

## Version 4.4

| Script in `4.4/` | Needed | Adds |
|---|---|---|
| `add_execution_outcome_<db>.sql` | With history | Result, summary, metrics and input of a run, an index, and the table `QRTZ_JOB_STATUS` |

It needs the history scripts of 4.2 and 4.3.

**Until all servers run 4.4,** the [job status](../../operations/history.md#the-state-of-a-job) counts only the runs of the 4.4 servers.

## Version 4.6

| Script in `4.6/` | Needed | Adds |
|---|---|---|
| `add_scheduler_version_<db>.sql` | Mandatory | `QUARTZ_VERSION` |
| `add_fired_trigger_interrupt_<db>.sql` | Mandatory | `INTERRUPT_REQUESTED_TIME` |
| `add_trigger_misfire_threshold_<db>.sql` | Mandatory | `MISFIRE_THRESHOLD` |
| `add_execution_history_lookup_indexes_<db>.sql` | Optional | Two indexes for the history of one run or one trigger |

The index script needs the 4.4 script. On SQLite, run it only if you have the history tables.

**Until all servers run 4.6:**

- The servers use the cluster lock when they start jobs, as before. [Lock-free rounds](../../operations/locking.md) begin by themselves after the last update.
- [Stopping a run](../../jobs/stop.md) on another server does not work yet.
- A 4.5 server ignores the [misfire threshold](../../triggers/misfires.md#allow-a-run-to-be-late) of a trigger.

## Version 4.7

| Script in `4.7/` | Needed | Adds |
|---|---|---|
| `add_trigger_fixed_delay_<db>.sql` | Mandatory | `FIXED_DELAY` |

**Until all servers run 4.7,** create no trigger that [counts its interval from the end of a run](../../triggers/simple.md#wait-between-runs). A 4.6 server counts from the start, and can overlap a run.

## Version 4.9

| Script in `4.9/` | Needed | Adds |
|---|---|---|
| `add_fired_trigger_occurrence_<db>.sql` | Mandatory | `OCCURRENCE_TIME`, `RETRY_ATTEMPT` |
| `add_trigger_status_<db>.sql` | With history | Table `QRTZ_TRIGGER_STATUS` |
| `add_execution_due_delay_origin_<db>.sql` | With history | `DUE_TIME`, `START_DELAY`, `ORIGIN`, `EXCEPTION_TYPE` |
| `add_misfire_history_trigger_index_<db>.sql` | Optional | `IDX_QRTZ_MH_TRIG_TIME` |

- Run the index script too when you use the history. Without it, the History page reads the misfires of a trigger more slowly than in 4.8.
- On SQL Server, the index script blocks writes to the misfire history while it runs. If your edition supports it, add `WITH (ONLINE = ON)`.
- On SQLite, run the index script only if you have the history tables.

**Until all servers run 4.9:**

- A run that [failed over](../../operations/failover.md#what-a-takeover-does) from a 4.8 server starts again with attempt 0, and with the time its last attempt was due.
- The status of a trigger counts only the runs of the 4.9 servers.

### Larger job data on MySQL

This is optional. The `BLOB` columns of older databases hold 65,535 bytes. If your [job data](../../jobs/data.md) or a calendar can be larger, MySQL refuses it with `Data too long for column 'JOB_DATA'`. New databases use `MEDIUMBLOB`, up to 16 MB.

There is no script. Run the statements you need:

```sql
ALTER TABLE QRTZ_JOB_DETAILS MODIFY JOB_DATA MEDIUMBLOB NULL;
ALTER TABLE QRTZ_TRIGGERS MODIFY JOB_DATA MEDIUMBLOB NULL;
ALTER TABLE QRTZ_BLOB_TRIGGERS MODIFY BLOB_DATA MEDIUMBLOB NULL;
ALTER TABLE QRTZ_CALENDARS MODIFY CALENDAR MEDIUMBLOB NOT NULL;
```

:::caution[Use a maintenance window]
Each statement copies the table and blocks writes until it is done. On `QRTZ_TRIGGERS`, no server can start a job meanwhile.
:::

If you use [Weasel](../../stores/weasel.md), wait until every server runs 4.9. An older one makes the columns small again when it starts.

## Version 4.10

| Script in `4.10/` | Needed | Adds |
|---|---|---|
| `add_execution_requested_by_<db>.sql` | With history | `REQUESTED_BY` |
| `add_execution_items_<db>.sql` | With history | `ITEMS`, `ITEM_COUNT`, `FAILED_ITEM_COUNT` |

Run both, in any order.

**Until all servers run 4.10,** a run on a 4.9 server is stored without the name of who asked for it.

## Next

- [Rolling updates](../../operations/rolling-updates.md)
- [Upgrade between 4.x releases](../releases.md)
- [Tables and indexes](../../stores/schema.md)
