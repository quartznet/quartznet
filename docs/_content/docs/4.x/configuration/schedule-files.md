---
title: Schedule from JSON and XML files
description: Declare jobs and triggers in appsettings.json or in a file of their own, and change them without a rebuild.
---

Put a `Schedule` section in `appsettings.json`, and `builder.AddQuartz(…)` schedules what it declares when the app starts:

```json title="appsettings.json"
{
  "Quartz": {
    "Schedule": {
      "Jobs": [
        {
          "Name": "send-digest",
          "JobType": "Digest.SendDigest, Digest",
          "JobDataMap": { "language": "en" }
        }
      ],
      "Triggers": [
        {
          "Name": "send-digest",
          "JobName": "send-digest",
          "Cron": {
            "Expression": "0 0 7 ? * MON-FRI",
            "TimeZone": "Europe/Helsinki"
          }
        }
      ]
    }
  }
}
```

The job itself is still code: `JobType` is the class name with its namespace, a comma and the assembly. If only the schedule should be configurable, keep the job in code and [read its cron expression from the configuration](../jobs/attributes.md#configuration). That is less to write, and a rename of the class cannot break it.

## Jobs

| Field | Default | Meaning |
|---|---|---|
| `Name` | Required | Unique within the group |
| `Group` | `DEFAULT` | |
| `JobType` | Required | `Namespace.Class, Assembly` |
| `Description` | None | |
| `Durable` | `false` | Keep the job without a trigger. A job that has none needs `true` |
| `Recover` | `false` | [Run again](../jobs/idempotency.md#recovery) if the process dies during a run |
| `JobDataMap` | Empty | [Job data](../jobs/data.md). Values are strings |

## Triggers

A trigger names its job and has **exactly one** schedule:

| Schedule | Fields |
|---|---|
| `Cron` | `Expression`, `TimeZone` |
| `Simple` | `Interval`, `RepeatCount` (`-1` repeats forever, `0` runs once), `MeasureIntervalFromCompletion` (4.7 and later) |
| `CalendarInterval` | `RepeatInterval`, `RepeatIntervalUnit` (`Second` to `Year`) |
| `DailyTimeInterval` | `RepeatInterval`, `RepeatIntervalUnit`, `RepeatCount`, `StartTimeOfDay`, `EndTimeOfDay`, `DaysOfWeek`, `TimeZone` |
| `Recurrence` | `Rule`, an [RRULE](../triggers/recurrence.md) counted from the trigger's `StartTime`, and `TimeZone` |

Each also takes a [`MisfireInstruction`](../triggers/misfires.md). Without a `TimeZone`, the scheduler's `DefaultTimeZone` applies, or else the zone of the machine.

```json title="Two triggers"
[
  {
    "Name": "poll-orders",
    "JobName": "poll-orders",
    "Simple": { "Interval": "00:00:30", "RepeatCount": -1 }
  },
  {
    "Name": "check-stock",
    "JobName": "check-stock",
    "DailyTimeInterval": {
      "RepeatInterval": 15,
      "RepeatIntervalUnit": "Minute",
      "StartTimeOfDay": "08:00:00",
      "EndTimeOfDay": "17:00:00",
      "DaysOfWeek": ["Monday", "Wednesday", "Friday"]
    }
  }
]
```

These fields fit every trigger. Only `Name` and `JobName` are required:

| Field | Meaning |
|---|---|
| `Name`, `Group` | The trigger's own key |
| `JobName`, `JobGroup` | The job to run |
| `Description`, `Priority` | |
| `StartTime`, `EndTime` | `"2027-01-05T09:00:00Z"` |
| `StartTimeSecondsInFuture` | Instead of `StartTime` |
| `JobDataMap` | Data for this trigger, as strings |
| `CalendarName` | A [calendar](../triggers/calendars.md) with excluded days |
| `ExecutionGroup` | The group a [limit](../jobs/execution-groups.md) counts |
| `RetryPolicy` | A [retry policy](../jobs/retries.md), such as `"fixed;3;00:00:30"` |
| `OverlapPolicy` (4.3 and later) | `Skip`, `BufferOne`, `CancelPrevious` or `AllowAll`, see [overlap](../triggers/overlap.md) |
| `PreferredNode` (4.1 and later) | An instance id or `"*"`, see [preferred nodes](../operations/node-affinity.md) |
| `ContinuesAfter` (4.2 and later) | `{ "Name": …, "Group": … }` of the trigger to [wait for](../triggers/continuations.md) |
| `ContinuationCondition` | `OnSuccess` (default), `OnFailure`, `OnCancellation`, `OnVeto` or `OnAnyOutcome`, joined with `\|` |
| `MisfireThreshold` (4.6 and later) | How late a run may be, such as `"00:15:00"` |
| `JobTimeout` (4.10 and later) | A [time limit](../jobs/timeouts.md). It needs `AddJobTimeout()` in code |
| `ExistingTriggerHandling` (4.11 and later) | `Keep` or `Replace`, see [restarts](restarts.md#keep-what-was-changed-at-run-time). Only in `appsettings.json` |

### Switch a trigger off

Set its `Expression`, `Interval` or `Rule` to `"-"` (4.7 and later). An environment variable can do that for one environment:

```shell
Quartz__Schedule__Triggers__0__Cron__Expression=-
```

A copy already in the database is removed at the start. An empty string is an error. This works in `appsettings.json`, not in a file of its own.

## A file of its own

A separate file can be read again while the app runs. Add the package `Quartz.Plugins` and name the file:

<!-- snippet: sample_configuration_schedule_files_json -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseJsonSchedulingConfiguration(options =>
{
    options.Files.Add("~/quartz_jobs.json");
    options.ScanInterval = TimeSpan.FromMinutes(1);
    options.FailOnSchedulingError = true;
}));
```
<!-- endSnippet -->

`Jobs` and `Triggers` are the same as above:

```json title="quartz_jobs.json"
{
  "ProcessingDirectives": {
    "OverwriteExistingData": true
  },
  "Schedule": {
    "Jobs": [
      { "Name": "send-digest", "JobType": "Digest.SendDigest, Digest" }
    ],
    "Triggers": [
      {
        "Name": "send-digest",
        "JobName": "send-digest",
        "Cron": { "Expression": "0 0 7 ? * MON-FRI" }
      }
    ]
  }
}
```

| Option | Default | Meaning |
|---|---|---|
| `Files` | Empty | `~/` is the content root |
| `ScanInterval` | Zero | How often to look for changes. Zero reads the file once |
| `FailOnFileNotFound` | `true` | A missing file stops the app's start |
| `FailOnSchedulingError` | `false` | `true`: a file with errors stops the scheduler's start. `false`: they are logged |

:::caution[Errors in the file are easy to miss]
By default, the scheduler starts without the schedule of a faulty file. Set `FailOnSchedulingError = true`. Then also decide [what a failed start does to the app](../operations/startup.md).
:::

:::caution[No scanning in a cluster]
`ScanInterval` is not supported with clustering. Restart the nodes to apply a change.
:::

### What happens to stored jobs

`ProcessingDirectives` in the file decide what happens to a job or trigger that already exists. The settings under `Quartz:Scheduling` do not apply to files.

| Directive | Default | Effect |
|---|---|---|
| `OverwriteExistingData` | `true` | Replace it |
| `IgnoreDuplicates` | `false` | `true`: keep what is stored. This turns the first one off |
| `ScheduleTriggerRelativeToReplacedTrigger` | `false` | Count the next run from the last one |

To delete stored jobs first, add `PreProcessingCommands` with `DeleteJobs`, `DeleteTriggers` (lists of `Name` and `Group`), `DeleteJobsInGroup` or `DeleteTriggersInGroup` (lists of groups, `"*"` for all). They run each time the file is read.

The same key twice in one file is always an error. A file is not applied as one transaction: after an error, the part before it stays.

## XML files

XML files from 3.x keep working:

<!-- snippet: sample_configuration_schedule_files_xml -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseXmlSchedulingConfiguration(options =>
{
    options.Files.Add("~/quartz_jobs.xml");
    options.FailOnSchedulingError = true;
}));
```
<!-- endSnippet -->

```xml title="quartz_jobs.xml"
<?xml version="1.0" encoding="UTF-8"?>
<job-scheduling-data xmlns="http://quartznet.sourceforge.net/JobSchedulingData"
                     version="2.0">
  <schedule>
    <job>
      <name>send-digest</name>
      <job-type>Digest.SendDigest, Digest</job-type>
    </job>
    <trigger>
      <cron>
        <name>send-digest</name>
        <job-name>send-digest</job-name>
        <retry-policy>fixed;3;00:00:30</retry-policy>
        <cron-expression>0 0 7 ? * MON-FRI</cron-expression>
      </cron>
    </trigger>
  </schedule>
</job-scheduling-data>
```

- The options and the rules for stored jobs are the same as for JSON.
- XML knows the triggers `simple`, `cron` and `calendar-interval`, and will not get more. Use JSON for the others.
- The settings of a trigger have the names of the JSON fields in lower case with hyphens, such as `<preferred-node>`.
- The order of the elements matters. [The schema](https://github.com/quartznet/quartznet/blob/main/src/Quartz/Xml/job_scheduling_data_2_0.xsd) defines it.

## Trimmed and native apps

Register each job class that a file names, with `AddJobType<T>()`. See [Publish trimmed or native AOT](native-aot.md).

## Next

- [What a restart changes](restarts.md)
- [Triggers](../triggers/index.md)
- [Rename or move a job class](../jobs/rename.md)
- [Plugins](../integrations/plugins.md)
