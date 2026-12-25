---
title: Backup and restore
description: Back up the Quartz tables with your own, and know what a restore brings back.
---

Back up the Quartz tables together with the rest of your database. Quartz keeps no state anywhere else.

## Restore

1. Stop every node.
2. Restore the database.
3. Start the nodes. Each one cleans up the runs that the backup shows as unfinished.

:::caution[Jobs can run again]
Triggers continue from the time of the backup. A job that ran after the backup can run again, so make it [safe to run twice](../jobs/idempotency.md). Everything scheduled after the backup is gone.
:::

An unfinished run in the backup starts again if its job [requests recovery](failover.md#what-a-takeover-does). Until it is cleaned up, it blocks a job with `[DisallowConcurrentExecution]`.

## Jobs declared in code

By default, the next start writes declared jobs and triggers back as your code has them. To keep the triggers from the backup, set `ExistingTriggers` to `Keep` (4.11 and later). [What a restart changes](../configuration/restarts.md) explains both.

## Next

- [What a restart changes](../configuration/restarts.md)
- [Tables and indexes](../stores/schema.md)
