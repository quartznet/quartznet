---
title: Upgrade between 4.x releases
description: Which 4.x releases have a database migration, and what to check in each.
---

Code written for one 4.x release compiles on the next. The exceptions are a logging package you may have to add (4.1) and new compiler checks (4.2 and 4.6). What can bite is the database, or a behavior that changed.

1. Find your version in the table. Read each page below it, up to the version you are going to.
2. Run the migrations of all those versions in ascending order, and skip none. Run them before the first node with the new version starts. If [Weasel](../stores/weasel.md) or [EF Core](../stores/ef-core.md#upgrade-quartz) manages your tables, use that instead.
3. Install the newest patch of the version you chose. Give all `Quartz` packages the same version.
4. Replace the nodes one by one. [Rolling updates](../operations/rolling-updates.md) describes the order.

| Upgrade to | Database migration | Check first |
|---|---|---|
| [4.1](4.1.md) | None | `MON-FRI/2` and `MON/2` in cron expressions, a missing logging package |
| [4.2](4.2.md) | **Required** | Continuations only when every node runs 4.2 |
| [4.3](4.3.md) | **Required** | Stores fire in batches. Braces in execution group names |
| [4.4](4.4.md) | With history only | Triggers that keep failing go to `Error`. Alerts on exception messages |
| [4.5](4.5.md) | None | Nothing for most applications |
| [4.6](4.6.md) | **Required** | Trimmed applications, names in configuration sections |
| [4.7](4.7.md) | **Required** | `CronExpressionBuilder` without a second |
| [4.8](4.8.md) | None | History stores that cannot be built, dashboard agents that refuse operations |
| [4.9](4.9.md) | **Required** | Status codes of the HTTP API behind a dashboard host |
| [4.10](4.10.md) | With history only | Month names in cron expressions, jobs that report `Failed` |
| [4.11](4.11.md) (not released yet) | None | Alerts on job timeouts, stores that are not clustered |

"With history only" means that your store calls `UseExecutionHistory()`.

:::caution
Quartz never adds a column to an existing table by itself, not even with `ProvisionSchema()`. A node whose database lacks a required column refuses to start, and its error names the script.
:::

## Next

- [Schema changes in 4.x releases](schema/4x-releases.md): every script and column
- [Upgrade to Quartz.NET 4](index.md): when you come from 3.x
- [Release notes](https://github.com/quartznet/quartznet/releases): the fixes in each patch
