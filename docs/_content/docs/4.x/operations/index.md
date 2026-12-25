---
title: Before you go live
description: A checklist for the settings, schema, alerts and rehearsals of a production scheduler.
moved_from: [/best-practices/, /production-checklist/]
---

Go through the list once before the first deployment. Each link explains the setting. Skip what does not apply: an in-memory scheduler has no schema, and a worker without a web server has no endpoints to secure.

## Configuration

- [ ] **`InstanceName` is set, and is the same on every node.** Two names in one database are two schedulers, and each runs every job of its own. [Clustering](clustering.md)
- [ ] **Clustering is on for every node that shares the database**, and each node has its own id. [Node ids in containers](node-ids.md)
- [ ] **Clocks are synchronized** on all nodes. [Check-in and failover](failover.md)
- [ ] **Every job and trigger has a name you chose.** A generated name adds a new row to the database at each start. [What a restart changes](../configuration/restarts.md)
- [ ] **`StoreJobDataAsStrings` is on**, from the first deployment. [Job data serialization](../stores/serialization.md)
- [ ] **`MaxConcurrency` is a number you chose.** The default is 10. [Size the pools](sizing.md)
- [ ] **The connection pool is larger than `MaxConcurrency` plus three.** [Size the pools](sizing.md#size-the-connection-pool)
- [ ] **`CommandTimeout` is set.** Otherwise the driver decides, usually 30 seconds. [Database timeouts and retries](timeouts.md)
- [ ] **`WaitForJobsToComplete` is on**, and the shutdown timeouts of the host and the platform are longer than your longest job. [Shutdown](shutdown.md)
- [ ] **Cron triggers name their time zone.** A container often runs in UTC. [Time zones and daylight saving](../triggers/time-zones.md)
- [ ] **Each important trigger has a misfire instruction you chose.** [Misfires](../triggers/misfires.md)

## Jobs

- [ ] **A job can run twice without harm.** A failover, a retry or a person can repeat a run. [Recovery and duplicate runs](../jobs/idempotency.md#key)
- [ ] **Jobs that must not be lost request recovery.** It is off by default. [Recovery and duplicate runs](../jobs/idempotency.md#recovery)
- [ ] **Jobs pass on their `CancellationToken`**, so that a timeout, an interrupt or a shutdown can stop them. [Stop a running job](../jobs/stop.md)
- [ ] **Job data holds no secrets.** It is readable in the database, the dashboard and the HTTP API. [Job data](../jobs/data.md#what-to-keep-out)

## Schema

- [ ] **Your deployment applies the schema**, and `SchemaProvisioning` stays at `Validate`. [Set up a database store](../stores/database.md)
- [ ] **The drop switch in the table script is `0`.** It defaults to dropping existing Quartz tables. [Set up a database store](../stores/database.md)
- [ ] **On SQL Server, `READ_COMMITTED_SNAPSHOT` is on** if you run a cluster. [Lock-free firing](locking.md#sql-server)
- [ ] **When you come from 3.x**, you have checked your cron expressions and run the 4.0 migration. [Upgrade to Quartz.NET 4](../upgrade/index.md)

## Monitoring

- [ ] **The health check is registered** and tells a standby node from a broken one. [Health checks and probes](health.md)
- [ ] **There is an alert on a job you expect to see.** A scheduler with nothing to run is healthy. [Jobs that need attention](job-health.md)
- [ ] **There are alerts on** `quartz.trigger.misfire` and `quartz.cluster.recovery.trigger`. Both normally stay flat. [Traces, metrics and logs](telemetry.md)
- [ ] **There is an alert on event 3716**, a long wait for a database lock. [Database timeouts and retries](timeouts.md)
- [ ] **Execution history is on**, with a retention you chose. [Execution history](history.md)
- [ ] **Log alerts use event ids**, not message texts. [Log events](../reference/log-events.md)

## Security

- [ ] **The dashboard, the HTTP API and MCP require authorization**, or are read-only. They can start, stop and delete. [Secure the dashboard, HTTP API and MCP](security.md)
- [ ] **Users cannot choose a job type.** Some ready-made jobs run any command. [Secure the dashboard, HTTP API and MCP](security.md)

## Rehearsal

- [ ] **Tests check the fire times** of important schedules, including a daylight saving change. [Test jobs and schedules](../jobs/testing.md)
- [ ] **You have killed a node in the middle of a job**, seen another take over, and checked the result. [Check-in and failover](failover.md)
- [ ] **You have cut a node's network while it worked.** Unlike a kill, this can leave a database lock behind. [A lock held by a dead connection](stale-locks.md)
- [ ] **You have restored a backup** to a copy. [Backup and restore](backup.md)

## Next

- [Clustering](clustering.md)
- [Rolling updates](rolling-updates.md)
- [Nothing is firing](diagnose.md)
