---
title: What a restart changes
description: How a changed schedule, a renamed job or an edit in the dashboard ends up in the database when your app starts.
---

Change the schedule in your code and deploy. At the next start, Quartz replaces the stored job and trigger **of the same name** with what the code declares. There is no script to run.

This applies to a [database store](../stores/database.md), and to everything you declare: attributes, `ScheduleJob`, `AddJob`, `AddTrigger` and the `Schedule` section of `appsettings.json`. The in-memory store starts empty each time.

| You changed | What happens at the start | What you do |
|---|---|---|
| A schedule | The new one replaces the stored one | Nothing |
| The name or group of a job or trigger | The new one is added. **The old one keeps running** | [Remove the old one](#remove-what-the-code-no-longer-declares) |
| You deleted a job or trigger from the code | It keeps running | [Remove it](#remove-what-the-code-no-longer-declares) |
| The job class was renamed or moved | The declared job gets the new class name | See [Rename or move a job class](../jobs/rename.md) for jobs that were scheduled at run time |
| Nothing | The trigger goes on where it was | Nothing |
| Someone edited the trigger in the dashboard | The edit is undone | [Keep the edits](#keep-what-was-changed-at-run-time) if you want them |

Jobs and triggers that your code scheduled while it ran, such as with `scheduler.ScheduleJob(…)`, are not touched.

:::caution[Always give names]
A job or trigger without `WithIdentity` gets a new random name at each start. The old one stays in the database, so the job runs once more for every restart. Look for warning `4030` in your log.
:::

## What a trigger keeps

| | Same schedule | Changed schedule |
|---|---|---|
| Pause, with its reason (4.7 and later) | Kept | Kept |
| Time of the last run (4.6 and later) | Kept | Kept |
| Number of runs so far (4.7 and later) | Kept | Starts at zero |
| A waiting retry (4.7 and later) | Kept | Dropped |

- A trigger in the `ERROR` state is scheduled anew. So a deploy that fixes the job also revives its trigger.
- A trigger that had finished is gone from the database, so the start schedules it from the beginning.
- After a changed interval, the next run counts from the start of the app. To count from the last run, set `ScheduleTriggerRelativeToReplacedTrigger` to `true`.

## Keep what was changed at run time

Set `ExistingTriggers` to `Keep` (4.11 and later) when people adjust schedules in the dashboard and a deploy must not undo it:

<!-- snippet: sample_configuration_restarts_keep -->
```csharp
builder.Services.Configure<QuartzOptions>(options =>
    options.Scheduling.ExistingTriggers = ExistingTriggerHandling.Keep);
```
<!-- endSnippet -->

- The code then only creates triggers that are missing. That includes one that somebody deleted. To remove a trigger for good, remove it from the code.
- A changed schedule in the code **no longer reaches** a stored trigger.
- Jobs are still replaced, with their settings and data.
- Set it on every node. A node without it undoes the edits when it starts.

One trigger can differ. This one always follows the code:

<!-- snippet: sample_configuration_restarts_replace_one -->
```csharp
builder.AddQuartz(q => q.ScheduleJob<AuditImports>(trigger => trigger
    .WithIdentity("audit-imports")
    .WithCronSchedule("0 0 3 * * ?")
    .WithExistingTriggerHandling(ExistingTriggerHandling.Replace)));
```
<!-- endSnippet -->

## Remove what the code no longer declares

List the groups that belong to your code alone (4.9 and later). At the start, every stored job and trigger in them that the code does not declare is deleted:

<!-- snippet: sample_configuration_restarts_prune -->
```csharp
builder.Services.Configure<QuartzOptions>(options =>
    options.Scheduling.PruneUndeclaredInGroups.Add("imports"));
```
<!-- endSnippet -->

- A trigger of a declared job in such a group is deleted as well, whatever the trigger's own group.
- Runs that somebody requested stay: `TriggerJob`, one-time jobs with an input, recovery and backfills.
- Each deletion is logged as warning `4034` for a job and `4035` for a trigger.
- If the clean-up fails, the scheduler starts anyway and logs error `4036`. A missing or faulty schedule file counts as a failure, and nothing is deleted.

:::caution[Check the group first]
A job that somebody added to the group at run time is deleted too. Apps that share a database and scheduler name but declare different jobs need different groups, or each deletes the jobs of the other. During a rolling update, an old node that starts puts its jobs back until the next new node starts.
:::

Without this option, delete the job once with [](api:Quartz.IScheduler.DeleteJob) or in the dashboard.

## All settings

They are in the section `Quartz:Scheduling`, or in code under `QuartzOptions.Scheduling`:

```json title="appsettings.json"
{
  "Quartz": {
    "Scheduling": {
      "ExistingTriggers": "Keep",
      "PruneUndeclaredInGroups": ["imports"]
    }
  }
}
```

With `IgnoreDuplicates` set to `true`, stored jobs and triggers both stay as they are, and the code only adds missing ones. [Configuration options](../reference/configuration/index.md#scheduling) lists all of them.

[Schedule files](schedule-files.md) do not use these settings, except for `PruneUndeclaredInGroups`. They have their own.

## Next

- [Reschedule and edit triggers](../triggers/reschedule.md): change a schedule while the app runs
- [Rename or move a job class](../jobs/rename.md)
- [Rolling updates](../operations/rolling-updates.md)
- [Change triggers in the dashboard](../dashboard/edit.md)
