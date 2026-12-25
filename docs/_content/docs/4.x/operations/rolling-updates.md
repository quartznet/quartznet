---
title: Rolling updates
description: Deploy a new version to a cluster, one node at a time, without stopping the schedule.
---

Nodes with the old and the new version of your app can share the database during a deployment. The order matters when you also update Quartz: **the database first, then the nodes**.

## Steps

1. **Read the notes of the new version** in [Upgrade between 4.x releases](../upgrade/releases.md).
2. **Run the migrations.** Take every folder between your version and the new one from [`database/migrations`](https://github.com/quartznet/quartznet/tree/main/database/migrations), in order. [Database schema changes](../upgrade/schema/index.md) lists them.
3. **Replace the nodes one by one.** Give each node [time to finish its jobs](shutdown.md).
4. **Check the cluster**: every new node is `Alive`, and the old ones are gone. See [Clustering](clustering.md#see-what-each-node-does).

Skip steps 1 and 2 when only your own code changes.

- Old nodes keep working with the new schema: migrations add columns and tables.
- A new node refuses to start with an old schema. It logs what is missing and which script to run.
- A script can run a second time without harm, except on SQLite.

:::caution[Do not run the table scripts]
The scripts in `database/tables` create a new schema and **drop the existing one first**. For an update, use only `database/migrations`.
:::

`ProvisionSchema()` does not migrate. It creates the tables of an empty database.

## What happens to the work

| When a node stops | |
|---|---|
| Triggers it had reserved | Another node runs them |
| Running jobs, with `WaitForJobsToComplete` | Finish, within the shutdown timeout |
| Jobs still running at the end | Lost, or [recovered](../jobs/idempotency.md#recovery) by another node after about 15 seconds |

To hand interrupted jobs to another node at once, see [Shutdown](shutdown.md).

## When your schedule changes

Each new node writes the schedule from your code when it starts. While both versions run:

| Change | What to know |
|---|---|
| A changed trigger | The new version replaces it for all nodes (4.8 and later). A run due at that moment can be up to 30 seconds late |
| A new job class | Old nodes can pick it up and fail to load it. Deploy the class first and schedule it in the next deployment, or [route it](routing.md) to new nodes |
| A removed job | An old node that restarts writes it back. Once all nodes are new, delete it or let Quartz [remove what the code no longer declares](../configuration/restarts.md#remove-what-the-code-no-longer-declares) |
| A renamed job class | See [Rename or move a job class](../jobs/rename.md) |

## When versions differ

New features may not work until the last old node is gone:

| From | While old nodes run |
|---|---|
| Before 4.4 | They delete [execution history](history.md) by their own single retention. Raise it on them to the longest age you keep. Failure counts per job start at the update |
| Before 4.6 | They ignore [routing](routing.md) and serve every group. They do not react to an interrupt from another node. [Lock-free firing](locking.md) stays off for all nodes |
| Before 4.7, on SQL Server | Lock-free firing stays off for all nodes |

A stopped old node counts as alive for up to about 15 seconds.

Coming from 3.x, read [Run 3.x and 4.x side by side](../upgrade/rolling-from-3x.md) first. More rules apply.

## Go back

Deploy the old version again, and leave the schema as it is. Changes that only the new version knows, such as a new trigger option, have no effect on the old nodes.

## Next

- [Shutdown](shutdown.md)
- [When a start fails or waits](startup.md)
- [Upgrade between 4.x releases](../upgrade/releases.md)
