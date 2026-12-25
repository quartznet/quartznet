---
title: Event stream
description: Follow runs, pauses and errors live over server-sent events.
---

```shell
curl -N -H "Authorization: Bearer $TOKEN" \
  http://localhost:5000/quartz-api/schedulers/QuartzScheduler/events
```

```text
id: 7
event: JobExecuted
data: {"kind":"JobExecuted","occurredAtUtc":"2026-10-05T00:00:04.14+00:00", …}
```

The connection stays open. `event` is the kind, and `data` is JSON with the job, the trigger and the time.

:::caution[Events can be missed]
A new connection starts at the present, and `id` is only a counter. After a break, read what you missed from the [history](history.md). Do not count or bill from events.
:::

## Kinds

| Kind | When |
|---|---|
| `JobExecuting`, `JobExecuted` | A run starts or ends. The end has `runTime`, `vetoed` and `exceptionMessage` |
| `JobInterrupted` | Somebody asked a run to stop |
| `JobPaused`, `JobResumed` | One job was paused or resumed |
| `JobsPaused`, `JobsResumed` | A job group was paused or resumed. `group` names it, and `null` means every group. From 4.11 |
| `TriggerFired`, `TriggerCompleted` | A trigger fired, or its run ended |
| `TriggerMisfired` | A fire time was missed |
| `TriggerPaused`, `TriggerResumed` | One trigger was paused or resumed |
| `TriggersPaused`, `TriggersResumed` | A trigger group, or everything, was paused or resumed. `group` names it, and `null` means every group. From 4.11 |
| `TriggerInError` | A trigger stopped after an error |
| `SchedulerStateChanged` | The scheduler started, stood by or shut down |
| `SchedulerError` | The scheduler reported an error |
| `Heartbeat` | The stream is alive |

A paused or resumed group is one event, with none for each job or trigger in it.

Ignore kinds you do not know. `Quartz.HttpClient` does from 4.4; in 4.3 or earlier, a group event ends the stream. The first heartbeat comes at once, then one after every 15 seconds of silence. Change that with [`EventStreamHeartbeatInterval`](index.md#options).

## Things to know

- **In a cluster, each node streams only its own events.** Connect to every node, not to the load balancer.
- **A proxy must not buffer the answer.** For nginx, set `proxy_buffering off` and a `proxy_read_timeout` above the heartbeat.
- **A browser's `EventSource` cannot send a bearer token.** Read the stream with `fetch` instead. In .NET, use `SseParser`.
- **Permission is checked when the stream opens.** A caller who loses it keeps reading until the connection closes.

## Next

- [Read execution history](history.md)
- [Listeners](../jobs/listeners.md): the same events inside your app
- [Telemetry](../operations/telemetry.md): metrics and traces for your monitoring
