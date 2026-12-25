---
title: Upgrade a 3.x schema
description: The two 4.0 scripts, when to run each, and what the 3.x migrations have to do with them.
---

4.x does not start on a 3.x database until you have run one script. A second script makes the indexes faster, and waits until the last 3.x server is gone.

| Script in `database/migrations/4.0/` | Mandatory | When |
|---|---|---|
| `schema_30_to_40_upgrade_<db>.sql` | Yes | Before the first 4.x server starts. 3.x servers can keep running |
| `schema_30_to_40_indexes_<db>.sql` | No, for speed | After the last 3.x server has stopped |

[Database schema changes](index.md) says how to choose the file for your database and run it. If you go further than 4.1, continue with [the scripts of the later releases](4x-releases.md).

## The upgrade script

It adds, and changes nothing that 3.x uses:

| Table | New |
|---|---|
| `QRTZ_TRIGGERS` | `RETRY_POLICY`, `RETRY_ATTEMPT` |
| `QRTZ_PAUSED_JOB_GRPS` | The whole table |
| `QRTZ_TRIGGERS`, `QRTZ_FIRED_TRIGGERS` | The columns of [the 3.x migrations](#the-3x-migrations), if they are missing |

:::caution[SQLite]
SQLite cannot check for a column first. If you ran some of the 3.x migrations, leave out their columns. List them with `PRAGMA table_info(QRTZ_TRIGGERS)` and `PRAGMA table_info(QRTZ_FIRED_TRIGGERS)`.
:::

### Paused job groups

3.x did not store which job groups were paused. The triggers stay paused after the upgrade, but a job you add to the group later is not. Pause the group again, once, from 4.x:

<!-- snippet: sample_upgrade_schema_pause_job_group -->
```csharp
await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("nightly"));
```
<!-- endSnippet -->

## The index script

It gives the database the indexes of a new 4.x install:

| Index | Change |
|---|---|
| `IDX_QRTZ_J_G_N`, `IDX_QRTZ_T_G_N` | Added, if missing |
| `IDX_QRTZ_T_NFT_ST` | Gets the priority and the misfire instruction. On Firebird it keeps its three columns |
| `IDX_QRTZ_T_NFT_ST_MISFIRE` | Removed. 3.x finds its misfires with it, so do not run the script too early |
| Other indexes of older versions | Removed, because no query uses them |

- Run it from top to bottom. The new index has to exist before the old one goes.
- On a busy PostgreSQL database, run the statements one by one, with `CREATE INDEX CONCURRENTLY` and `DROP INDEX CONCURRENTLY`.

If you go back to 3.x afterward, run `3.20/index_alignment_<db>.sql` to get its indexes back.

## Two schemas in one SQLite file

New databases give their four SQLite triggers the table prefix, for example `QRTZ_DELETE_CRON_TRIGGER`. Yours are called `DELETE_CRON_TRIGGER` and so on, and keep working. Only to put a second Quartz schema in the same file, drop the four and create them again from `tables_sqlite.sql`.

## The 3.x migrations

3.x releases had migrations too. All were optional, and 4.0 includes them. You do not have to run them before the upgrade:

| Script | Adds | In 4.0 |
|---|---|---|
| `3.17/add_misfire_orig_fire_time_<db>.sql` | `MISFIRE_ORIG_FIRE_TIME` | Upgrade script |
| `3.18/add_execution_group_<db>.sql` | `EXECUTION_GROUP`, in two tables | Upgrade script |
| `3.19/add_preferred_node_<db>.sql` | `PREFERRED_NODE`, `PREFERRED_NODE_AUTO` | Upgrade script |
| `3.20/index_alignment_<db>.sql` | Indexes | Index script |

If you stay on 3.x, run them in this order. Without a column, 3.x logs a warning and turns the feature off.

Even a 3.x database with all four needs the 4.0 upgrade script.

## Next

- [Schema changes in 4.x releases](4x-releases.md)
- [Run 3.x and 4.x side by side](../rolling-from-3x.md)
- [Convert binary job data](../binary-job-data.md): needed before 4.x if you used the binary serializer
