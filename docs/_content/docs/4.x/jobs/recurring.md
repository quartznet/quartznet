---
title: "Run a job on a schedule: three ways"
description: Declare a recurring job with attributes, fluent code or a lambda, and choose between them.
---

All three ways run, persist and cluster alike. They differ in where the schedule lives and what it can say. This job sends a digest every weekday at seven:

::::tabs[Declare a job]

:::tab[Attributes]

<!-- snippet: sample_recurring_attributes_job -->
```csharp title="SendDigest.cs"
[QuartzJob(Name = "send-digest")]
[CronTrigger("0 0 7 ? * MON-FRI")]
public sealed class SendDigest(IEmailSender email) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return email.SendDigest(cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_recurring_attributes -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.AddDeclaredJobs());
```
<!-- endSnippet -->

:::

:::tab[Fluent]

<!-- snippet: sample_recurring_fluent_job -->
```csharp title="SendDigest.cs"
public sealed class SendDigest(IEmailSender email) : IJob
{
    public ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        return email.SendDigest(cancellationToken);
    }
}
```
<!-- endSnippet -->

<!-- snippet: sample_recurring_fluent -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
    .WithIdentity("send-digest")
    .WithCronSchedule("0 0 7 ? * MON-FRI")));
```
<!-- endSnippet -->

:::

:::tab[Lambda]

<!-- snippet: sample_recurring_lambda -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.ScheduleJob(
    "send-digest",
    static (IEmailSender email, CancellationToken cancellationToken) =>
        email.SendDigest(cancellationToken),
    trigger => trigger.WithCronSchedule("0 0 7 ? * MON-FRI")));
```
<!-- endSnippet -->

:::

::::

Add `builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true)` once, whichever you choose. It starts and stops the scheduler with your app.

## Choose one

| | Attributes | Fluent | Lambda |
|---|---|---|---|
| Choose it when | Each job has its own fixed schedule | A trigger needs more, or is built from data | The job is a few lines |
| The schedule is | On the job | In one place, with all others | In one place, with its job |
| Good | Names are stable. Configuration can replace or switch off a schedule | Every trigger feature | Least code. Services arrive as parameters |
| Not so good | No job data, calendar, start or end time | You must name each trigger | No typed input. Harder to find and to test |
| In history and metrics | The job's class | The job's class | `DelegateJob` |

:::caution[Name your fluent triggers]
Without `WithIdentity`, a trigger gets a new random name each time the app starts. A database store then keeps the old one as well, and the job runs once more for every restart.
:::

:::caution[Lambdas on several servers]
The database stores the name of a lambda job, not its code. Every server that runs the scheduler must register it, or the run fails there.
:::

The compiler checks the cron expression in all three. [Compiler diagnostics](../reference/diagnostics.md) lists what else it finds.

## Mix them

Use one style for most jobs and another where it fits better. A trigger added in code works for a job declared with attributes:

<!-- snippet: sample_recurring_mixed -->
```csharp
builder.AddQuartz(q =>
{
    q.AddDeclaredJobs();

    // SendDigest runs on its own schedule, and once more when the application starts
    q.AddTrigger<SendDigest>(trigger => trigger
        .ForJob("send-digest")
        .WithIdentity("send-digest-at-start")
        .StartNow());
});
```
<!-- endSnippet -->

## Next

- [Declare jobs with attributes](attributes.md): intervals, time zones, schedules from configuration
- [Delegate jobs](delegates.md): what a lambda can take and return
- [Triggers](../triggers/index.md): every kind of schedule
- [What a restart changes](../configuration/restarts.md): how a changed schedule reaches the database
- [Run a job once](run-once.md)
