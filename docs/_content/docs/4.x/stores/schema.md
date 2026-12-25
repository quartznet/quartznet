---
title: Tables and indexes
description: What each Quartz table holds, how to read a trigger's row, and the database settings that matter.
moved_from: [/db/]
---

You need this page to look into the database, to review the scripts, or to tune them. To create the tables, see [Set up a database store](database.md). To upgrade them, see [Database schema changes](../upgrade/schema/index.md).

:::caution[Read, do not write]
Query the tables as you like, but change jobs and triggers through `IScheduler`. A row changed by hand can leave a trigger that never fires.
:::

## Tables

Every name starts with the table prefix, `QRTZ_` by default. The first column of every key is `SCHED_NAME`, the `InstanceName` of the scheduler. That is how several schedulers share one set of tables.

| Table | Holds |
|---|---|
| `JOB_DETAILS` | Jobs: name, class, settings and data |
| `TRIGGERS` | What all triggers have in common: times, state, priority |
| `CRON_TRIGGERS` | The cron expression and time zone |
| `SIMPLE_TRIGGERS` | Repeat count and interval |
| `SIMPROP_TRIGGERS` | Calendar-interval, daily and recurrence triggers |
| `BLOB_TRIGGERS` | Custom trigger types without a mapping of their own |
| `CALENDARS` | [Calendars](../triggers/calendars.md) that exclude dates |
| `FIRED_TRIGGERS` | Runs in progress, and triggers a server has picked up |
| `PAUSED_TRIGGER_GRPS`, `PAUSED_JOB_GRPS` | Paused groups, with who paused them and why |
| `SCHEDULER_STATE` | The servers of a cluster and their last check-in |
| `LOCKS` | The rows a cluster locks |

These are used only with [`UseExecutionHistory()`](../operations/history.md). The scripts create them in any case:

| Table | Holds |
|---|---|
| `EXECUTION_HISTORY` | One row for each finished run |
| `MISFIRE_HISTORY` | One row for each misfire |
| `JOB_STATUS` | Last result and failure count of each job |
| `TRIGGER_STATUS` | The same for each trigger (4.9 and later) |

## The TRIGGERS table

| Column | Holds |
|---|---|
| `TRIGGER_NAME`, `TRIGGER_GROUP` | The key of the trigger |
| `JOB_NAME`, `JOB_GROUP` | The job it runs |
| `NEXT_FIRE_TIME`, `PREV_FIRE_TIME` | Next and last planned time |
| `START_TIME`, `END_TIME` | When the schedule is in force |
| `TRIGGER_STATE` | See [States](#states) |
| `TRIGGER_TYPE` | `CRON`, `SIMPLE`, `CAL_INT`, `DAILY_I`, `RECUR` or `BLOB`: which table has the rest |
| `PRIORITY` | Which of two triggers due at the same time goes first |
| `CALENDAR_NAME` | The calendar that excludes dates |
| `MISFIRE_INSTR`, `MISFIRE_THRESHOLD` | What to do about a [misfire](../triggers/misfires.md), and after how many milliseconds (4.6) |
| `MISFIRE_ORIG_FIRE_TIME` | The time that was missed |
| `EXECUTION_GROUP` | The [execution group](../jobs/execution-groups.md) |
| `PREFERRED_NODE`, `PREFERRED_NODE_AUTO` | The [preferred server](../operations/node-affinity.md) |
| `RETRY_POLICY`, `RETRY_ATTEMPT` | The [retry policy](../jobs/retries.md), and the retries so far |
| `CONTINUES_TRIGGER_NAME`, `CONTINUES_TRIGGER_GROUP`, `CONTINUATION_CONDITION` | What a [continuation](../triggers/continuations.md) waits for (4.2) |
| `OVERLAP_POLICY` | The [overlap policy](../triggers/overlap.md) (4.3) |
| `PAUSE_REASON`, `PAUSED_BY`, `PAUSED_AT` | Why, by whom and when it was [paused](../triggers/pause.md) (4.3) |
| `FIXED_DELAY` | Whether the interval counts from the end of a run (4.7) |
| `JOB_DATA` | The trigger's own [data](serialization.md) |

Times are .NET ticks in UTC, not dates. Convert one with `new DateTimeOffset(ticks, TimeSpan.Zero)`.

This lists the triggers that need a look:

```sql
SELECT TRIGGER_GROUP, TRIGGER_NAME, TRIGGER_STATE
FROM QRTZ_TRIGGERS
WHERE SCHED_NAME = 'orders' AND TRIGGER_STATE IN ('ERROR', 'PAUSED', 'BLOCKED');
```

### States

[](api:Quartz.IScheduler.GetTriggerState) returns a simpler value than the column holds:

| `TRIGGER_STATE` | Meaning | In code |
|---|---|---|
| `WAITING` | Waits for its next time | `Normal` |
| `ACQUIRED` | A server has picked it up and is about to run it | `Normal` |
| `AWAITING` | A continuation that waits for another trigger | `Awaiting` |
| `BLOCKED` | Its job may not overlap, and a run is in progress | `Blocked` |
| `PAUSED` | Paused | `Paused` |
| `PAUSED_BLOCKED` | Paused, and a run of its job is in progress | `Paused` |
| `COMPLETE` | Will not run again | `Complete` |
| `ERROR` | Could not run. Fix the cause, then call `ResetTriggerFromErrorState` | `Error` |

A trigger with a run in progress answers `Executing`, unless it is paused, in error or awaiting. One that does not exist answers `None`.

[Nothing is firing](../operations/diagnose.md) goes through the causes.

## Indexes

The scripts create every index Quartz needs. If you compare your database with them, one index matters most. It finds the next trigger to run:

```sql
-- SQL Server, PostgreSQL, MySQL, Oracle, SQLite
CREATE INDEX IDX_QRTZ_T_NFT_ST ON QRTZ_TRIGGERS
  (SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME ASC, PRIORITY DESC, MISFIRE_INSTR);

-- Firebird
CREATE INDEX IDX_QRTZ_T_NFT_ST ON QRTZ_TRIGGERS
  (SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME);
```

- **Keep the order and the directions.** With them the database reads the first entry instead of sorting all candidates.
- **MySQL before 8.0.1 and MariaDB before 10.8** ignore `DESC`. That is harmless, but the index does not help as much.
- **Oracle** shows the descending column as `SYS_NC…$`. That is normal.
- **`IDX_QRTZ_T_NFT_ST_MISFIRE`** comes from 3.x and is no longer used. The [upgrade from 3.x](../upgrade/schema/from-3x.md) removes it.

You can add indexes and columns of your own. Quartz ignores them, but each index makes every run a little slower. An index on `PREFERRED_NODE` does not make picking up triggers faster.

## SQL Server: READ_COMMITTED_SNAPSHOT

Turn this option on for a cluster on SQL Server. The servers can then pick up triggers [without a shared lock](../operations/locking.md). Azure SQL Database has it on already. SQL Server and Azure SQL Managed Instance have it off.

Check it:

```sql
SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID();
```

Stop the schedulers, turn it on, and start them again:

```sql
ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
```

:::caution[It affects the whole database]
- The statement disconnects every other session and rolls back its work. Use a maintenance window.
- Every application on the database then reads the last committed version of a row instead of waiting for a writer. Check that they can live with that.
- The row versions need space in `tempdb`.
:::

Without the option everything still runs correctly, only with more waiting. Quartz logs event 3056 once at startup. It reads the option only then, so a change needs a restart.

## Text length on Oracle and Firebird

These two can count the length of a column in bytes. Letters outside ASCII take two to four bytes, so a `VARCHAR(250)` may hold far fewer than 250 of them.

| Database | Counts bytes when | Counts characters when |
|---|---|---|
| Oracle | `NLS_LENGTH_SEMANTICS` is `BYTE`, the default | The table was created under `CHAR` |
| Firebird | The database has no character set | It was created with `UTF8` |

- **Names, groups and descriptions** that do not fit are refused, with `ORA-12899` or `string right truncation`.
- **Messages** are cut to fit: pause reasons, progress messages, summaries and error messages.

Avoid the problem when you create the database.

::::tabs[Database]

:::tab[Oracle]

Use the character set `AL32UTF8`, and run this before the script, in the same session:

```sql
ALTER SESSION SET NLS_LENGTH_SEMANTICS = CHAR;
```

To check a table, look for `C` (characters) or `B` (bytes):

```sql
SELECT COLUMN_NAME, CHAR_USED FROM USER_TAB_COLUMNS WHERE TABLE_NAME = 'QRTZ_TRIGGERS';
```

:::

:::tab[Firebird]

Create the database with a character set. It cannot be changed later:

```sql
CREATE DATABASE 'localhost:/data/quartz.fdb' USER 'SYSDBA' PASSWORD '…'
  DEFAULT CHARACTER SET UTF8;
```

Add `Charset=UTF8` to the connection string. To check a database:

```sql
SELECT RDB$CHARACTER_SET_NAME FROM RDB$DATABASE;
```

:::

::::

## Next

- [Database schema changes](../upgrade/schema/index.md)
- [Backup and restore](../operations/backup.md)
- [Lock-free firing](../operations/locking.md)
- [Database store options](../reference/configuration/database.md)
