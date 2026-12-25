---
title: Upgrade a 3.x database
description: The scripts to run before 4.x can start on a database that 3.x has used, and what to check afterwards.
---

Every 3.x database needs the scripts, even one that has all optional 3.x columns. 4.x reads columns and tables that 3.x never had, and it refuses to start without them.

Your jobs and triggers stay in place. The scripts only add columns and tables, so 3.x nodes can keep running on the new schema.

:::caution[Try it on a copy first]
Make a backup, and run the scripts against a copy of the production database before you touch the real one.
:::

## Run the scripts

They are in [`database/migrations`](https://github.com/quartznet/quartznet/tree/main/database/migrations), one file per database: `sqlServer`, `postgres`, `mysql_innodb`, `oracle`, `sqlite` and `firebird`. Run them in this order:

1. `4.0/schema_30_to_40_upgrade_<database>.sql`
2. The required scripts of each later version, up to the one you install:

   | Folder | Files |
   |---|---|
   | `4.2` | `add_continuations` |
   | `4.3` | `add_fire_progress`, `add_overlap_policy`, `add_pause_reason` |
   | `4.6` | `add_scheduler_version`, `add_fired_trigger_interrupt`, `add_trigger_misfire_threshold` |
   | `4.7` | `add_trigger_fixed_delay` |
   | `4.9` | `add_fired_trigger_occurrence` |

3. The scripts for the execution history, only if you use `UseExecutionHistory()`. See [Schema changes in 4.x](schema/4x-releases.md).

The script of step 1 can be run twice, except on SQLite. If your tables do not start with `QRTZ_`, replace the prefix in the files first.

[Upgrade a 3.x schema](schema/from-3x.md) shows what each column is for, and which optional 3.x scripts you can skip.

## What 4.x checks at startup

Quartz looks for each table and for each column that was added. If one is missing, the start fails and the message names the column and the script.

- **It does not check types and widths.** A column you added by hand with the wrong type passes, and the first statement that uses it fails. Run the scripts instead.
- **`ProvisionSchema()` does not upgrade.** It creates tables in an empty database and refuses a 3.x one.

## Paused job groups

3.x does not store that a job group is paused. The triggers that are paused stay paused, but a trigger you add to the group later runs. If you rely on it, pause the group again once you are on 4.x:

<!-- snippet: sample_upgrade_database_pause_group -->
```csharp
await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("nightly"));
```
<!-- endSnippet -->

Paused trigger groups are kept.

## Indexes

`4.0/schema_30_to_40_indexes_<database>.sql` is optional. It adds the indexes that 4.x uses to find due triggers and to list jobs, and it drops those that only 3.x uses.

- Run it **after the last 3.x node has stopped**, because 3.x still needs the old indexes.
- Run the whole file from top to bottom. You can run it again.

On a large trigger table it makes a clear difference.

## Next

- [Behavior that changes silently](behavior.md): the scheduler name decides which rows a node sees
- [Binary job data](binary-job-data.md)
- [Run 3.x and 4.x side by side](rolling-from-3x.md)
- [The schema](../stores/schema.md)
