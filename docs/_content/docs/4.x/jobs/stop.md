---
title: Stop a running job
description: Ask a job to stop, on whichever server it runs.
---

Interrupt the job by its key, or one run by its id:

<!-- snippet: sample_jobs_stop -->
```csharp
// every run of the job
bool found = await scheduler.Interrupt(new JobKey("import-feed"), cancellationToken);

// one run
PagedResult<FireInstance> running = await scheduler.QueryFireInstances(
    new FireInstanceQuery(),
    cancellationToken);
await scheduler.InterruptFireInstance(
    running.Items[0].FireInstanceId,
    cancellationToken);
```
<!-- endSnippet -->

This cancels the job's `CancellationToken`. A job that ignores the token runs to its end, and nothing else can stop it.

- The result is `false` if no such run was found.
- The run is recorded as canceled and is not retried. The trigger keeps its schedule. To stop future runs as well, [pause the trigger](../triggers/pause.md).
- In a cluster, this reaches every server (4.6 and later). A run on another server stops at that server's next check-in, within 7.5 seconds by default.

Inside the job, `context.GetCancellationCause()` says [why the token was canceled](timeouts.md#cause).

The [dashboard](../dashboard/pages.md) and the [HTTP API](../http-api/routes.md) can stop a job too. To stop jobs that take too long automatically, set a [timeout](timeouts.md).

## Next

- [Job timeouts](timeouts.md)
- [Shutdown](../operations/shutdown.md)
- [Run a job once: cancel runs](run-once.md#cancel)
