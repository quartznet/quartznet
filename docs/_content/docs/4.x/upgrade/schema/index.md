---
title: Database schema changes
description: Which migration scripts to run on an existing Quartz database, in which order, and how.
moved_from: [/db/schema-changes/]
---

Quartz never changes a schema that exists. When a new version needs a new column, you run a script, before or during the upgrade.

A new database needs none of this: [the table scripts](../../stores/database.md) already create everything.

## Which scripts to run

Find your version, and run every row from there down to the version you upgrade to.

| From | To | Run the scripts in | Mandatory |
|---|---|---|---|
| 1.x, 2.x | 3.x | [2.0, 2.2, 2.6 and 3.0](#from-1x-or-2x) | Yes |
| 3.x | 4.0, 4.1 | [4.0](from-3x.md) | Yes |
| 4.0, 4.1 | 4.2 | [4.2](4x-releases.md#version-42) | Yes |
| 4.2 | 4.3 | [4.3](4x-releases.md#version-43) | Yes |
| 4.3 | 4.4, 4.5 | [4.4](4x-releases.md#version-44) | With history |
| 4.4, 4.5 | 4.6 | [4.6](4x-releases.md#version-46) | Yes |
| 4.6 | 4.7, 4.8 | [4.7](4x-releases.md#version-47) | Yes |
| 4.7, 4.8 | 4.9 | [4.9](4x-releases.md#version-49) | Yes |
| 4.9 | 4.10 | [4.10](4x-releases.md#version-410) | With history |

"With history" means that you need the scripts only when you call [`UseExecutionHistory()`](../../operations/history.md). Some folders hold optional scripts too. The linked sections say which.

:::caution[Skip no version]
Each folder holds only what that version added. If you go from 4.2 to 4.9, run 4.3, 4.6, 4.7 and 4.9, in that order.
:::

## How to run them

1. Get the scripts from [`database/migrations/`](https://github.com/quartznet/quartznet/tree/main/database/migrations). There is one folder for each version.
2. In each folder, take the files for your database:

   | Database | File name ends with |
   |---|---|
   | SQL Server | `_sqlServer` |
   | PostgreSQL | `_postgres` |
   | MySQL | `_mysql_innodb` |
   | Oracle | `_oracle` |
   | SQLite | `_sqlite` |
   | Firebird | `_firebird` |

3. Replace `QRTZ_` if you use another table prefix.
4. Run them on a copy of your production database first.
5. Back up, then run them on the real one.
6. Start the new version. It [checks the schema](#what-the-check-at-startup-finds) before it runs a job.

The 4.x scripts only add things that older servers ignore, so you can run them while the old version works. The one exception is [the 4.0 index script](from-3x.md#the-index-script). To replace the servers one by one, see [Rolling updates](../../operations/rolling-updates.md).

:::caution[Do not run the table scripts]
The scripts in `database/tables/` are for a new database. They drop the existing tables first, with all jobs and triggers.
:::

### Run a script again

A script checks what exists before it acts. You can run it again, also after it stopped halfway. There are two exceptions:

- **SQLite** cannot add a column only when it is missing, so the second run fails with `duplicate column name`. See which columns you have with `PRAGMA table_info(QRTZ_TRIGGERS)`, and run the statements that are left.
- **The 2.0 script** drops and creates objects without a check.

## What the check at startup finds

A 4.x scheduler looks for every table and column it needs. If one is missing, it does not start, and the error names the column and the script to run.

The check does not see the type or the length of a column. Run whole scripts, not only the statement for the column in the error.

[`ProvisionSchema()`](../../stores/database.md) does not help here. It creates the tables in an empty database, but it never adds a column to a table that exists.

## From 1.x or 2.x

Run these before the scripts for 4.x:

| Script | Needed from | Databases |
|---|---|---|
| `2.0/schema_10_to_20_upgrade_sqlServer.sql` | 1.x | SQL Server. For others it is a sample to adapt |
| `2.2/schema_20_to_22_upgrade_<db>.sql` | 2.1 and older | All |
| `2.6/schema_25_to_26_upgrade_<db>.sql` | 2.5 and older | All |
| `3.0/schema_26_to_30_upgrade_sqlServer.sql` | 2.6 and older | SQL Server only |

- **2.0:** the script names the scheduler `TestScheduler`. Change that to your `quartz.scheduler.instanceName` before you run it. Run it once, on a database you can restore.
- **2.2:** stop the scheduler and empty the table of running jobs first, or the script fails:

  ```sql
  DELETE FROM QRTZ_FIRED_TRIGGERS;
  ```

- **2.6:** old copies of this script forgot a table. Check that both `QRTZ_CRON_TRIGGERS` and `QRTZ_SIMPROP_TRIGGERS` have a `TIME_ZONE_ID` column.
- **3.0:** changes the `IMAGE` columns to `VARBINARY(MAX)`.

## Next

- [Upgrade a 3.x schema](from-3x.md)
- [Schema changes in 4.x releases](4x-releases.md)
- [Tables and indexes](../../stores/schema.md)
