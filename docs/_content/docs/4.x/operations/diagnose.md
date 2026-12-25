---
title: Nothing is firing
description: Find out why a job does not run, by what you see.
moved_from: [/troubleshooting/]
---

Open the trigger on the [dashboard](../dashboard/triage.md). *Why isn't it firing?* runs most of the checks on this page and names the cause. Without the dashboard, start with what you see:

| What you see | Go to |
|---|---|
| No job runs at all | [The scheduler is not running](#the-scheduler-is-not-running) |
| Every node stopped at the same moment, and the log is silent | [A lock held by a dead connection](stale-locks.md) |
| One job or one group does not run | [The state of the trigger](#the-state-of-the-trigger) |
| The trigger fires, but the job does not run | [A listener stops the run](#a-listener-stops-the-run) |
| Jobs run late or in bursts | [All workers are busy](#all-workers-are-busy) |
| Jobs run twice, or nodes come and go | [Clocks differ](#clocks-differ-between-nodes) |
| A job runs, but at the wrong hour | [Time zones and daylight saving](../triggers/time-zones.md) |

For all of these, set the log level of `Quartz` to `Debug`. It shows which triggers the scheduler picks up.

## The scheduler is not running

Look at [](api:Quartz.IScheduler.Status), the [health check](health.md) or the dashboard:

| Status | Cause | Fix |
|---|---|---|
| `Created` | Nothing started it, or the start failed | Add `AddQuartzHostedService`. For a failure, see [When a start fails or waits](startup.md) |
| `Standby` | Someone paused the scheduler | Call `Start()` |
| `Shutdown` | It was stopped, and cannot start again | Restart the app. Under IIS, set the app pool to *Always Running* and turn on preload |
| `Running`, log event `3534` without `3535` | A cluster node cannot check in | Read event `3514`, and fix the database connection |
| `Running`, and there are no triggers | It reads other tables than you think | Compare `TablePrefix`, the connection string and `InstanceName` with the rows in the database |

The last one starts without an error when the other tables exist but are empty.

## The state of the trigger

```sql
SELECT TRIGGER_GROUP, TRIGGER_NAME, TRIGGER_STATE, NEXT_FIRE_TIME
FROM QRTZ_TRIGGERS
WHERE SCHED_NAME = 'QuartzScheduler' AND JOB_NAME = 'send-digest';
```

`NEXT_FIRE_TIME` is in .NET ticks, UTC. From code, use [](api:Quartz.IScheduler.GetTriggerState).

| State | Meaning | Fix |
|---|---|---|
| No row | It has fired for the last time, or was never stored | Check its end time and repeat count, and that the job is declared |
| `WAITING` | It waits for its time | If that has passed, [all workers are busy](#all-workers-are-busy), or no node [serves its group](routing.md) |
| `PAUSED`, `PAUSED_BLOCKED` | It, its group or its job was paused | [Resume it](../triggers/pause.md). A pause survives a restart |
| `BLOCKED` | Another run of the job is still going, and the job does not allow two | [A job never ends](#a-job-never-ends) |
| `ACQUIRED` | A node has reserved it | [Stuck in ACQUIRED](#a-trigger-is-stuck-in-acquired) |
| `ERROR` | It could not fire | [A trigger is in ERROR](#a-trigger-is-in-error) |

A group that was paused can hold back new triggers too: they are stored as `PAUSED`. `QRTZ_PAUSED_TRIGGER_GRPS` and `QRTZ_PAUSED_JOB_GRPS` list the paused groups.

## A trigger is in ERROR

Quartz could not create the job or fire the trigger. The usual causes:

- The constructor of the job throws, or a service it needs is not registered.
- The class was [renamed or moved](../jobs/rename.md).
- The trigger [failed to fire](timeouts.md#a-trigger-that-cannot-fire) five times in a row.

A job that throws while it runs does *not* end here. Find the error in the log, fix it, and reset the trigger:

<!-- snippet: sample_operations_diagnose_reset -->
```csharp
await scheduler.ResetTriggerFromErrorState(
    new TriggerKey("send-digest"), cancellationToken);
```
<!-- endSnippet -->

## A listener stops the run

A trigger fires, but the job does not run. The log says `Job will NOT be executed!`: a [listener](../jobs/listeners.md) threw before the job started. Fix the listener, or catch the exception in it.

## A job never ends

List what is running, the oldest first:

<!-- snippet: sample_operations_diagnose_fired -->
```csharp
// State = null also lists triggers that are reserved but have not fired yet
PagedResult<FireInstance> firings = await scheduler.QueryFireInstances(
    new FireInstanceQuery { State = null, Take = 500 },
    cancellationToken);

foreach (FireInstance firing in firings.Items.OrderBy(item => item.FireTimeUtc))
{
    Console.WriteLine(
        $"{firing.FireTimeUtc:u} {firing.State} {firing.TriggerKey} "
        + $"on {firing.SchedulerInstanceId}");
}
```
<!-- endSnippet -->

An old `Executing` entry is a job that hangs, often in a call without a timeout. [Stop it](../jobs/stop.md), and give the job a [timeout](../jobs/timeouts.md). If it ignores its `CancellationToken`, restart that node.

An entry of a node that no longer exists is cleaned up when a node of the cluster starts.

## A trigger is stuck in ACQUIRED

Wait two or three minutes. A node frees its own triggers by itself, and the cluster frees those of a node that is gone. If nothing changes, restart the node that holds it. The code above shows which one that is.

:::caution[Do not edit the tables]
Changing `TRIGGER_STATE` by hand while a node is running can lose a run or start it twice.
:::

## All workers are busy

A scheduler runs ten jobs at once by default. Further ones wait, and become [misfires](../triggers/misfires.md) after one minute in a database store or five seconds in memory.

- Use the code above to see what takes the workers.
- Raise `MaxConcurrency`, and the connection pool of your database with it. [Size the pools](sizing.md) has the numbers.
- Keep one kind of job from taking all workers with [execution groups](../jobs/execution-groups.md).

A job in a group that is at its limit waits in the same way.

## Clocks differ between nodes

A node whose clock is more than a few seconds ahead takes the others for dead and runs their jobs again. The log says `This scheduler instance (…) is still active but was recovered by another instance in the cluster`, event `3501`.

Synchronize the clocks of all nodes with NTP. The clock of the database does not matter. A node that gets no CPU time for many seconds looks the same. [Check-in and failover](failover.md) says how much is tolerated.

## Common exceptions

| Exception | Cause | Fix |
|---|---|---|
| `ObjectAlreadyExistsException` | A job or trigger with this key exists | [Replace it](../triggers/reschedule.md), or choose another key |
| `JobPersistenceException` | The database reported an error | Read the inner exception. See [Database timeouts and retries](timeouts.md) |
| `SchedulerException`, *shutdown* | The scheduler was used after its shutdown | Let the host stop it |
| `TypeLoadException` | A job class was renamed or moved | [Rename or move a job class](../jobs/rename.md) |

## Next

- [Find out what is wrong](../dashboard/triage.md) on the dashboard
- [Jobs that need attention](job-health.md)
- [Log events](../reference/log-events.md)
