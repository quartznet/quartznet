---
title: Jobs that need attention
description: Say how often a job must succeed, and find the jobs that fail or have stopped.
---

A job that never runs reports no error. Say how often it must succeed, and Quartz tells you when it does not (4.10 and later):

<!-- snippet: sample_operations_job_health_declare -->
```csharp title="Program.cs"
builder.AddQuartz(q =>
{
    q.UsePersistentStore(store =>
    {
        store.UseSqlServer(connectionString);
        store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        store.UseExecutionHistory();
    });

    q.AddJob<CloseLedger>(job => job
        .WithIdentity("close-ledger", "billing")
        .StoreDurably()
        .RequireSuccessWithin(TimeSpan.FromHours(26)));

    q.AddTrigger<CloseLedger>(trigger => trigger
        .ForJob("close-ledger", "billing")
        .WithIdentity("close-ledger-nightly", "billing")
        .WithCronSchedule("0 0 2 * * ?"));
});
```
<!-- endSnippet -->

Leave room for a slow run and its retries: 26 hours for a daily job, not 24. This needs an [execution history](history.md).

## Where it shows

| Place | What you see |
|---|---|
| [Health check](health.md) | *Degraded*, with the job and the reason |
| [Dashboard](../dashboard/triage.md) | *Needs attention* on the first page, and the health of each job |
| [HTTP API](../http-api/history.md) and [MCP](../mcp.md) | The same list |

## Ask from code

<!-- snippet: sample_operations_job_health_ask -->
```csharp
List<JobHealth> jobs = await scheduler.GetJobHealth(
    cancellationToken: cancellationToken);

foreach (JobHealth job in jobs)
{
    string reasons = string.Join(", ", job.Reasons.Select(reason => reason.Kind));
    Console.WriteLine($"{job.Job} is {job.Status}: {reasons}");
}
```
<!-- endSnippet -->

The list has the worst first and leaves out healthy jobs. `JobHealthQuery` limits it to some jobs with `Jobs`, or adds the healthy ones with `IncludeHealthy`.

| Reason | When | Status |
|---|---|---|
| `Failing` | The latest run failed, and no retry is left | Degraded |
| `TriggerInError` | A trigger of the job is in `ERROR` and does not fire | Degraded |
| `NoSuccessWithin` | The last success is too long ago | The one you chose |

The first two need no declaration. [Nothing is firing](diagnose.md#a-trigger-is-in-error) explains a trigger in `ERROR`.

What counts as a success:

- A run that [reports](../jobs/results.md) `Skipped`, because there was nothing to do, counts.
- A run that reports `Failed` does not, even though it did not throw.
- A job that has never succeeded gets one full period from the start of the process.

## Require jobs in the health check

A job with `RequireSuccessWithin` is part of the health check already. You can also name jobs there, for example with a stricter status. This replaces what the job itself declares:

<!-- snippet: sample_operations_job_health_check -->
```csharp
builder.Services.AddHealthChecks().AddQuartz(options =>
    options.RequireSuccessWithin(
        new JobKey("send-digest"),
        TimeSpan.FromHours(2),
        HealthStatus.Unhealthy));
```
<!-- endSnippet -->

Or in the configuration:

```json title="appsettings.json"
{
  "HealthChecks": {
    "Quartz": {
      "RequiredJobs": [
        { "Name": "send-digest", "SucceededWithin": "02:00:00", "Status": "Unhealthy" },
        { "Name": "close-ledger", "Group": "billing", "SucceededWithin": "1.02:00:00" }
      ]
    }
  }
}
```

`1.02:00:00` is one day and two hours. Bind the section with `builder.Services.Configure<QuartzHealthCheckOptions>(builder.Configuration.GetSection("HealthChecks:Quartz"))`.

- A required job that fails, or has a trigger in `ERROR`, makes the check degraded at once.
- Other jobs never change the health check.
- `Unhealthy` can take a node out of rotation. Every node of a cluster reports the same job, so all of them can leave together.

## Limits

- **No history:** the app does not start when `RequiredJobs` has entries. When only jobs declare a period, the check leaves them out and logs event `4037` once.
- **History in memory:** each node knows its own runs only. In a cluster, use the one in the database.
- **A new declaration** made on another node is noticed within a minute.
- **Tens of thousands of jobs:** the check reads the declarations of all of them once a minute. Set `ReadDeclaredWindows` to `false` and use `RequiredJobs` instead.
- **A job that clears its own job data** loses its declaration, which is stored there.

## Next

- [Health checks and probes](health.md)
- [Retry failed jobs](../jobs/retries.md)
- [Find out what is wrong](../dashboard/triage.md) on the dashboard
