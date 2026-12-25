---
title: Database Schema Changes
description: Every Quartz.NET release up to 3.x that changed the database schema, with the migration to run and what skipping it costs.
---

Every Quartz.NET release up to 3.x that changed the database schema, in order, with the
migration to run and what happens if you skip it.

Quartz.NET never migrates your schema. Read from your current version down to your target
version and run what each section lists.

:::caution
Always run migration scripts in a test environment against a copy of your production database
first.
:::

## How to use this page

Scripts live in [`database/migrations/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations),
one folder per version. In each folder, run the file whose suffix matches your database: `_sqlServer`,
`_postgres`, `_mysql_innodb`, `_oracle`, `_sqlite`, `_firebird`. Each file runs as is, with no
editing.

- **Apply every version between where you are and where you are going, in ascending order, and skip
  none.** Some migrations are optional (you can defer them), but they are *cumulative*, not
  alternatives. Skipping 3.17 and later running 3.19 leaves you without the 3.17 column; nothing
  goes back and adds it.
- **Re-running is safe.** Every script except the SQL Server 1.0→2.0 one checks before it acts, so
  re-running a migration is a no-op and a half-applied migration can be re-run. The exception is
  SQLite `ADD COLUMN`: SQLite has no conditional DDL, so those statements fail on a second run.
- **A fresh install needs none of this.** The scripts in
  [`database/tables/`](https://github.com/quartznet/quartznet/tree/3.x/database/tables) already
  create everything below.

## What do I need?

| Coming from | Going to | What to run |
|---|---|---|
| 1.x | any 2.x/3.x | [2.0](#version-2-0), [2.2](#version-2-2), [2.6](#version-2-6), then 3.x as below |
| 2.0 / 2.1 | 3.x | [2.2](#version-2-2), [2.6](#version-2-6), [3.0](#version-3-0), then the optional 3.x ones |
| 2.2–2.5 | 3.x | [2.6](#version-2-6), [3.0](#version-3-0), then the optional 3.x ones |
| 2.6 | 3.x | [3.0](#version-3-0), then the optional 3.x ones |
| 3.0–3.16 | latest 3.x | [3.17](#version-3-17), [3.18](#version-3-18), [3.19](#version-3-19), [3.20](#version-3-20) — all optional |

The 3.x columns are optional because a 3.x scheduler probes for `MISFIRE_ORIG_FIRE_TIME`,
`EXECUTION_GROUP`, `PREFERRED_NODE` and `PREFERRED_NODE_AUTO` when it starts. If a column is missing, it
logs that and turns the feature off.

## Version 2.0 {#version-2-0}

**Required** when upgrading from 1.x. Nothing later applies until this has run.

The 1.x → 2.x schema overhaul:

- the listener tables are dropped;
- `varchar(1)` flag columns become real `bit` columns;
- `IS_STATEFUL` is replaced by `IS_NONCONCURRENT` and `IS_UPDATE_DATA`;
- `SCHED_NAME` is added to every table, with the primary keys and indexes rebuilt around it.

- Script: [`migrations/2.0/schema_10_to_20_upgrade_sqlServer.sql`](https://github.com/quartznet/quartznet/blob/3.x/database/migrations/2.0/schema_10_to_20_upgrade_sqlServer.sql)
- SQL Server only. It is a sample, and needs adapting for other databases.
- **Not idempotent.** It drops and recreates objects unconditionally, so it fails on a
  partially-migrated database. Run it once, on a restorable copy.

:::caution
The script defaults `SCHED_NAME` to `TestScheduler`. If you have existing data, change it to
match your `quartz.scheduler.instanceName`.
:::

## Version 2.2 {#version-2-2}

**Required** when upgrading from 2.0 or 2.1.

Adds `SCHED_TIME` to `QRTZ_FIRED_TRIGGERS`, so recovery jobs can see both the scheduled and the
actual fire time ([#113](https://github.com/quartznet/quartznet/issues/113)).

- Scripts: [`migrations/2.2/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/2.2) — all databases

The column is `NOT NULL` with no default, so the `ALTER` fails on a table that holds rows.
`QRTZ_FIRED_TRIGGERS` only holds in-flight entries, so stop the scheduler and clear it first:

```sql
DELETE FROM QRTZ_FIRED_TRIGGERS;
```

## Version 2.6 {#version-2-6}

**Required** when upgrading from 2.5 or earlier.

Adds `TIME_ZONE_ID` to `QRTZ_SIMPROP_TRIGGERS` and `QRTZ_CRON_TRIGGERS`, so a trigger's time zone
survives a restart ([#136](https://github.com/quartznet/quartznet/issues/136)).

- Scripts: [`migrations/2.6/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/2.6) — all databases

:::tip
Older copies of this migration only altered `QRTZ_SIMPROP_TRIGGERS`. `QRTZ_CRON_TRIGGERS` needs the
column too ([#1985](https://github.com/quartznet/quartznet/issues/1985)). If you upgraded 2.5→2.6
some time ago, check that both tables have it.
:::

## Version 3.0 {#version-3-0}

**Required** when upgrading a SQL Server database from 2.6.

Converts the deprecated `IMAGE` columns to `VARBINARY(MAX)`
([#291](https://github.com/quartznet/quartznet/issues/291)):
`QRTZ_CALENDARS.CALENDAR`, `QRTZ_JOB_DETAILS.JOB_DATA`, `QRTZ_BLOB_TRIGGERS.BLOB_DATA` and
`QRTZ_TRIGGERS.JOB_DATA`.

- Script: [`migrations/3.0/schema_26_to_30_upgrade_sqlServer.sql`](https://github.com/quartznet/quartznet/blob/3.x/database/migrations/3.0/schema_26_to_30_upgrade_sqlServer.sql)
- SQL Server only; no other dialect used `IMAGE`.

## Version 3.17 {#version-3-17}

**Optional.**

Adds `MISFIRE_ORIG_FIRE_TIME` to `QRTZ_TRIGGERS`
([#2899](https://github.com/quartznet/quartznet/issues/2899)). It stores the original scheduled fire
time before misfire handling overwrites it.

- Scripts: [`migrations/3.17/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/3.17) — all databases

**If you skip it:** AdoJobStore keeps working, but for misfired triggers under the "fire now" misfire
policies `ScheduledFireTimeUtc` equals `FireTimeUtc`, instead of the time the trigger was *supposed*
to fire. `RAMJobStore` is unaffected.

```sql
-- SQL Server
ALTER TABLE QRTZ_TRIGGERS ADD MISFIRE_ORIG_FIRE_TIME bigint NULL;
```

## Version 3.18 {#version-3-18}

**Optional.**

Adds `EXECUTION_GROUP` to `QRTZ_TRIGGERS` *and* `QRTZ_FIRED_TRIGGERS`
([#3004](https://github.com/quartznet/quartznet/pull/3004)). It carries the execution group tag that
per-node thread limits are enforced against. 3.x reads and writes the column of `QRTZ_TRIGGERS` only;
the one of `QRTZ_FIRED_TRIGGERS` is reserved.

- Scripts: [`migrations/3.18/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/3.18) — all databases

**If you skip it:** [execution groups](../tutorial/execution-groups.md) are not stored. A trigger read
back from the database has no group, so the limit of its group does not hold it back.

```sql
-- SQL Server
ALTER TABLE QRTZ_TRIGGERS ADD EXECUTION_GROUP nvarchar(200) NULL;
ALTER TABLE QRTZ_FIRED_TRIGGERS ADD EXECUTION_GROUP nvarchar(200) NULL;
```

## Version 3.19 {#version-3-19}

**Optional.**

Adds `PREFERRED_NODE` and `PREFERRED_NODE_AUTO` to `QRTZ_TRIGGERS`
([#3013](https://github.com/quartznet/quartznet/pull/3013),
[#3144](https://github.com/quartznet/quartznet/pull/3144)), which back
[node affinity](../tutorial/node-affinity.md).

- Scripts: [`migrations/3.19/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/3.19) — all databases

**Add both columns together.** Quartz enables node affinity only when both are present.

**If you skip it:** node affinity is unavailable. The scheduler logs a warning at startup and
otherwise behaves exactly as in 3.18.

```sql
-- SQL Server
ALTER TABLE QRTZ_TRIGGERS ADD PREFERRED_NODE nvarchar(200) NULL;
ALTER TABLE QRTZ_TRIGGERS ADD PREFERRED_NODE_AUTO bit NOT NULL DEFAULT 0;
```

## Version 3.20 {#version-3-20}

**Optional, performance only.**

Realigns the index set with the statements AdoJobStore issues
([#3203](https://github.com/quartznet/quartznet/pull/3203)).

- Scripts: [`migrations/3.20/`](https://github.com/quartznet/quartznet/tree/3.x/database/migrations/3.20) — all databases

- Every Quartz statement filters `SCHED_NAME` first, but several shipped indexes did not lead with it
  and could not serve a single-scheduler lookup. PostgreSQL was worst: 9 of 11 indexes were affected,
  and `IDX_QRTZ_T_NFT_ST` had its columns in the wrong order.
- Indexes that are a leftmost prefix of a wider one, or that no statement can drive a scan from, are
  dropped.
- SQLite previously had no secondary indexes, so every acquire poll was a full table scan; this adds
  them.

**If you skip it:** everything works, with more index maintenance on writes and worse plans on
reads. A database created from the current `tables/` script already matches.

:::tip
On a busy PostgreSQL database use `CREATE INDEX CONCURRENTLY` / `DROP INDEX CONCURRENTLY`.
Neither can run inside a transaction block, so run those statements one at a time.
:::

## Upgrading to 4.x

4.x needs a schema of its own, whichever of the optional migrations above you have applied. See
[Database schema changes](../../4.x/upgrade/schema/index.md) of 4.x for what to run.

## See also

- [`database/README.md`](https://github.com/quartznet/quartznet/blob/3.x/database/README.md): the same table, in the repository
- [Database Schema](index.md): what each table holds
- [Migration Guide](../migration-guide.md): the rest of an upgrade to 3.x
