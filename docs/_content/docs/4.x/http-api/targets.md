---
title: "Reach other processes with ?target="
description: Use the HTTP API of one host to control schedulers that run in other processes.
---

A [dashboard host](../dashboard/host.md) can show schedulers of other processes. Its HTTP API reaches them too (4.9 and later):

```shell
curl -i -H "Authorization: Bearer $TOKEN" \
  "https://ops.example.com/quartz-api/schedulers/QuartzScheduler/jobs?target=w1"
```

`w1` is the `target` that `GET /quartz-api/schedulers` shows. Without the parameter, you get the scheduler of the host itself. The parameter works on every route with a scheduler in its path.

For trigger or calendar types of your own, [register their serializers](../stores/serialization.md#custom-calendars-and-triggers) in the host too.

:::caution[Check the answer of an older host]
A host before 4.9 ignores `?target=` and uses its own scheduler. An answer that came through a target has the header `Quartz-Target`. Check it once with a read before you send changes.
:::

## Who may do what

The host asks its policies with the name of the scheduler and the target. The other process sees the credential of the host, not that of the caller. So limit callers on the host.

## A target that is a database

A host can also be [attached to a database](../dashboard/database.md), with no process behind it. Then:

| Request | Answer |
|---|---|
| Reads, and changes to jobs and triggers | Work as usual |
| Start, standby, shutdown | `400` |
| Events | `501` |
| History | Needs `UseExecutionHistory()` for the attached store |
| The log of a running job | Status `Unreachable` |

## Errors

| Status | Meaning | Was the change made? |
|---|---|---|
| `400` | `target` is empty, repeated or has a `/` | No |
| `403` | The target refused | No |
| `404` | No such target or scheduler | No |
| `501` | The target is too old for this | No |
| `502` | The target failed, refused the host's credential, or the connection broke | Perhaps |
| `503` | The target is not connected | No |
| `504` | No answer in time | Perhaps |

After a `502` or `504`, read the state before you repeat a change.

The host waits 30 seconds for an [agent](../dashboard/agent.md), and as long as its `HttpClient` allows for a scheduler reached over HTTP.

## Next

- [.NET client](client.md#through-the-dashboard-host): the same from code
- [Set up the dashboard](../dashboard/index.md)
