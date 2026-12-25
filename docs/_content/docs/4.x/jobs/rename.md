---
title: Rename or move a job class
description: Change a job's class name, namespace or assembly without breaking the jobs in the database.
---

A database store keeps the full name of the job class. After a rename, map the old name to the new class:

<!-- snippet: sample_jobs_rename_alias -->
```csharp
builder.AddQuartz(q => q.UseTypeLoader(types =>
    types.Map("Acme.Jobs.NightlyReport, Acme.Jobs", typeof(SendDailyReport))));
```
<!-- endSnippet -->

Deploy this together with the rename. Stored jobs then run as before.

:::caution[Rolling updates]
A job that your app adds at startup gets its new class name in the database when the first updated server starts. Servers with the old build cannot load it, and its triggers go to the `Error` state. Stop the old servers first, or first deploy a release that maps the *new* name to the *old* class.
:::

Without the mapping, the job cannot be created, and its triggers go to the `Error` state instead of firing.

You need none of this for the in-memory store, or when the job's name is all that changes. A new *job name* is a new job: see [What a restart changes](../configuration/restarts.md).

## Map names in configuration {#configuration}

```json title="appsettings.json"
{
  "Quartz": {
    "TypeLoader": {
      "Aliases": {
        "Acme.Jobs.NightlyReport, Acme.Jobs": "Acme.Reports.SendDailyReport, Acme.Reports"
      }
    }
  }
}
```

- Leave out the assembly in the old name to match it in any assembly.
- If the new class does not exist, the app fails at startup.
- The mapping applies to all schedulers of the app, and to job names in [schedule files](../configuration/schedule-files.md).

## Update the database {#database}

The mapping does not change stored rows. Once every server runs the new build, you can update them and remove the mapping:

```sql
UPDATE QRTZ_JOB_DETAILS
SET JOB_CLASS_NAME = 'Acme.Reports.SendDailyReport, Acme.Reports'
WHERE JOB_CLASS_NAME = 'Acme.Jobs.NightlyReport, Acme.Jobs';
```

Jobs that your app adds at each start are updated by that start.

## Repair triggers in error {#repair}

If you deployed without the mapping, add it, then reset the triggers:

<!-- snippet: sample_jobs_rename_reset -->
```csharp
await scheduler.ResetTriggerFromErrorState(
    new TriggerKey("daily-report"),
    cancellationToken);
```
<!-- endSnippet -->

The dashboard can do the same. [Reschedule and edit triggers](../triggers/reschedule.md) shows how to reset many at once.

## Rename an input or data type {#data}

A renamed property of an [`IJob<TInput>`](data.md) input is a different problem: the mapping covers class names only. Keep the old JSON name with `[JsonPropertyName]`.

## Load types your own way {#type-loader}

If a list of names is not enough, for example with plugins in their own `AssemblyLoadContext`, implement [](api:Quartz.Extensibility.ITypeLoader) and register it with `q.UseTypeLoader<T>()`. It replaces the built-in one and its mappings. Throw for a name you cannot find; do not return `null`.

## Next

- [What a restart changes](../configuration/restarts.md)
- [Job data](data.md)
- [Rolling updates](../operations/rolling-updates.md)
