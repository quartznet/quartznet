---
title: Plugins
description: Log every run of a job, or load schedules from a file, with the Quartz.Plugins package.
moved_from: [/packages/quartz-plugins/]
---

A plugin starts and stops with the scheduler. `Quartz.Plugins` has two kinds: one writes a log line for each run, the other reads jobs and triggers from a file.

```shell
dotnet add package Quartz.Plugins
```

| You want | Call | Name |
|---|---|---|
| A log line per run of a job | `UseStructuredJobLogging` | `structuredJobHistory` |
| A log line per firing and misfire of a trigger | `UseStructuredTriggerLogging` | `structuredTriggerHistory` |
| Schedules from a JSON file | `UseJsonSchedulingConfiguration` | `json` |
| Schedules from an XML file | `UseXmlSchedulingConfiguration` | `xml` |

:::caution[This package brings NativeJob]
`Quartz.Plugins` depends on `Quartz.Jobs`, which can run any command on the server. Read [who may schedule it](quartz-jobs.md#security) before you open the HTTP API or the dashboard to others.
:::

## Log every run

<!-- snippet: sample_integrations_plugins_logging -->
```csharp
builder.AddQuartz(q =>
{
    q.UseStructuredJobLogging();
    q.UseStructuredTriggerLogging();
});
```
<!-- endSnippet -->

A failed run is logged as a warning with its exception, everything else as information. The values are named properties, so a structured log can filter by `JobName` or `TriggerGroup`.

Do you need to look runs up later? [Execution history](../operations/history.md) keeps them in the database and needs no plugin.

### Change a message

Each message is an option. One that you leave unset keeps its default:

<!-- snippet: sample_integrations_plugins_template -->
```csharp
q.UseStructuredJobLogging(options =>
{
    options.JobFailedMessage =
        "{JobGroup}.{JobName} failed at {FireTime} "
        + "({TriggerGroup}.{TriggerName}): {ExceptionMessage}";
});
```
<!-- endSnippet -->

:::caution[Keep the order]
Values are matched by position, not by name. Use the placeholders in the order of these tables. You can leave out the last ones, but not one in the middle.
:::

| Job message | Placeholders, in order |
|---|---|
| `JobToBeFiredMessage` | `JobGroup`, `JobName`, `TriggerGroup`, `TriggerName`, `FireTime`, `ScheduledFireTime`, `NextFireTime`, `RefireCount` |
| `JobSuccessMessage` | `JobGroup`, `JobName`, `FireTime`, `TriggerGroup`, `TriggerName`, `Result` |
| `JobFailedMessage` | `JobGroup`, `JobName`, `FireTime`, `TriggerGroup`, `TriggerName`, `ExceptionMessage` |
| `JobWasVetoedMessage` | `JobGroup`, `JobName`, `TriggerGroup`, `TriggerName`, `FireTime` |

| Trigger message | Placeholders, in order |
|---|---|
| `TriggerFiredMessage` | `TriggerGroup`, `TriggerName`, `JobGroup`, `JobName`, `FireTime`, `ScheduledFireTime`, `NextFireTime`, `RefireCount` |
| `TriggerMisfiredMessage` | `TriggerGroup`, `TriggerName`, `JobGroup`, `JobName`, `FireTime`, `ScheduledFireTime`, `NextFireTime` |
| `TriggerCompleteMessage` | `TriggerGroup`, `TriggerName`, `JobGroup`, `JobName`, `CompletedTime`, `ScheduledFireTime`, `NextFireTime`, `TriggerInstructionCode` |

### Older message templates

`UseJobHistoryLogging` and `UseTriggerHistoryLogging` write the same messages with numbered placeholders, such as `{0}`. Use them only to keep templates you already have.

## Load schedules from a file

<!-- snippet: sample_integrations_plugins_schedule_file -->
```csharp
builder.AddQuartz(q => q.UseJsonSchedulingConfiguration("quartz_jobs.json"));
```
<!-- endSnippet -->

The file is read when the scheduler starts. Choose JSON: it can describe every kind of trigger, and XML cannot. [Schedule from JSON and XML files](../configuration/schedule-files.md) has the formats and the options.

:::caution[Clusters]
Do not set `ScanInterval` in a cluster. Reading a changed file again is not supported there.
:::

## Set options from configuration

The options are ordinary named options of the scheduler. Bind a section with `services.Configure<JobHistoryLoggingOptions>(section)`, or `Configure<…>("reporting", section)` for a scheduler named `reporting`. A callback in code wins over the section.

| Options | For |
|---|---|
| [](api:Quartz.JobHistoryLoggingOptions) | Job messages |
| [](api:Quartz.TriggerHistoryLoggingOptions) | Trigger messages |
| [](api:Quartz.FileSchedulingOptions) | Schedule files |

The older `quartz.plugin.<name>.<property>` keys work too, with the name from the first table. In a trimmed or native app they are refused, so use the methods there.

## Next

- [Schedule from JSON and XML files](../configuration/schedule-files.md)
- [Write a plugin](../extend/plugins.md)
- [Log events](../reference/log-events.md) that Quartz writes without a plugin
- [Execution history](../operations/history.md)
