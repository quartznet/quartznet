---
title: Compiler diagnostics (QZ)
description: What each QZ error, warning and hint from the compiler means, and how to fix it.
moved_from: [/tutorial/compile-time-checks/]
---

The `Quartz` package checks your code while it compiles (4.2 and later). You do not need to install or turn on anything.

| Id | Severity | Problem |
|---|---|---|
| [QZ0001](#qz0001-invalidcronexpression) | Error | A cron expression cannot be read |
| [QZ0002](#qz0002-invalidjobtimeout) | Error | A job timeout is not a time span |
| [QZ0003](#qz0003-persistjobdatawithoutdisallowconcurrent) | Warning | Runs can overwrite each other's data |
| [QZ0004](#qz0004-cancellationtokennotobserved) | Info | A job ignores its cancellation token |
| [QZ0005](#qz0005-invalidsimpletriggerschedule) | Error | `[SimpleTrigger]` has a wrong interval or count |
| [QZ0006](#qz0006-invalidretrypolicydelay) | Error | A retry delay is not a time span |
| [QZ0007](#qz0007-wildcardsecondsfield) | Warning | A cron expression runs every second |
| [QZ0008](#qz0008-invalidmisfirethreshold) | Error | A misfire threshold is not a time span |
| [QZ1001](#qz1001-declaredjobtypenotschedulable) | Error | `[QuartzJob]` is on a class that cannot be a job |
| [QZ1002](#qz1002-duplicatedeclaredidentity) | Error | Two jobs or triggers have the same name |
| [QZ1003](#qz1003-crontriggerwithoutquartzjob) | Error | A trigger attribute without `[QuartzJob]` |
| [QZ1004](#qz1004-declaredjobsregistrationrenamed) | Info | `AddDeclaredJobs()` adds another project's jobs |
| [QZ1005](#qz1005-configurationkeywithoutconfiguration) | Error | A configuration key that cannot be read |

Only values the compiler knows are checked: text in the code and constants. What comes from configuration or a variable is checked when it is used.

## Change the severity or turn a check off

Use `.editorconfig`:

```ini title=".editorconfig"
[*.cs]
dotnet_diagnostic.QZ0004.severity = none
dotnet_diagnostic.QZ0007.severity = error
```

`<DisableQuartzAnalyzers>true</DisableQuartzAnalyzers>` in the project file removes all checks. It also removes the generated `AddDeclaredJobs()`, so prefer `.editorconfig`.

## Time spans in attributes

QZ0002, QZ0005, QZ0006 and QZ0008 have the same cause. An attribute takes a time span as text, in the form `hours:minutes:seconds`:

| Time | Write |
|---|---|
| 30 seconds | `"00:00:30"` |
| 10 minutes | `"00:10:00"` |
| 2 days | `"2.00:00:00"` |

`"10 minutes"` and `"10m"` do not work.

<!-- Not a compiled sample: the C# on this page is the code the analyzer refuses, so a project that
     contained it would not build. -->

## QZ0001: invalid cron expression {#qz0001-invalidcronexpression}

> '0 0 12 \* \*' is not a valid cron expression: …

```csharp
q.AddTrigger<SendReport>(t => t.WithCronSchedule("0 0 12 * *"));   // QZ0001
q.AddTrigger<SendReport>(t => t.WithCronSchedule("0 0 12 * * ?")); // correct
```

The message says what is wrong. The usual causes:

- **Five fields.** Add the seconds, or pass [`CronFormat.Unix`](cron-dialects.md).
- **`H` in `CronExpression.Parse`.** There is no trigger name to compute it from. Use `ParseWithHash`.
- **A form that has no meaning**, such as `1-5W`. See [What is refused](cron.md#what-is-refused).

`TryParse` is checked too, because it could only return `false`.

## QZ0002: invalid job timeout {#qz0002-invalidjobtimeout}

> '5 minutes' is not a TimeSpan. …

```csharp
[JobTimeout("5 minutes")] // QZ0002
[JobTimeout("00:05:00")]  // correct
```

Use the [time span form](#time-spans-in-attributes). A negative value is refused. `"00:00:00"` means no timeout. See [Limit how long a job runs](../jobs/timeouts.md).

## QZ0003: persistent job data and concurrent runs {#qz0003-persistjobdatawithoutdisallowconcurrent}

> 'CountOrders' carries [PersistJobDataAfterExecution] without [DisallowConcurrentExecution], so two firings can write the same job data map and the later one wins

Each run stores its job data when it ends. Two runs at once start from the same data, and one result is lost. Add the second attribute:

```csharp
[PersistJobDataAfterExecution]
[DisallowConcurrentExecution]
public sealed class CountOrders : IJob
```

## QZ0004: cancellation token not used {#qz0004-cancellationtokennotobserved}

> 'SendReport' awaits or loops without reading its cancellation token, so shutdown and Interrupt cannot stop it

Pass the token to what the job awaits, or check it in the loop:

```csharp
await Task.Delay(TimeSpan.FromMinutes(5));                    // QZ0004
await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken); // correct
```

This is only a hint. A job that ends within milliseconds can ignore it. See [Stop a running job](../jobs/stop.md).

## QZ0005: invalid simple trigger {#qz0005-invalidsimpletriggerschedule}

> '10 minutes' is not a TimeSpan. …

```csharp
[SimpleTrigger("10 minutes")] // QZ0005
[SimpleTrigger("00:10:00")]   // correct
```

Use the [time span form](#time-spans-in-attributes). The interval must be longer than zero. `RepeatCount` must be 0 or more, or -1 for "forever". If you lower the severity, the trigger is not created.

## QZ0006: invalid retry delay {#qz0006-invalidretrypolicydelay}

> '5 minutes' is not a TimeSpan. …

```csharp
[RetryPolicy(3, "5 minutes")] // QZ0006
[RetryPolicy(3, "00:05:00")]  // correct
```

Use the [time span form](#time-spans-in-attributes). This covers every delay of the attribute and `MaxDelay`. Negative values are refused. See [Retry failed jobs](../jobs/retries.md).

## QZ0007: runs every second {#qz0007-wildcardsecondsfield}

> '\* \*/5 \* ? \* \*' fires 60 times in each minute it matches, because its seconds field is '\*'; write '0 \*/5 \* ? \* \*' to fire once in each of those minutes, or '0-59' for the seconds if every second is intended

The first field is the seconds. Write `0` there:

```csharp
.WithCronSchedule("* */5 * ? * *") // QZ0007: every second of every fifth minute
.WithCronSchedule("0 */5 * ? * *") // correct: every five minutes
```

If you do want every second, write `0-59`. `* * * * * ?` is not reported. For an expression from configuration or a database, the scheduler writes [log event](log-events.md) 5112 instead.

## QZ0008: invalid misfire threshold {#qz0008-invalidmisfirethreshold}

> '5 minutes' is not a TimeSpan. …

```csharp
[CronTrigger("0 0 * * * ?", MisfireThreshold = "5 minutes")] // QZ0008
[CronTrigger("0 0 * * * ?", MisfireThreshold = "00:05:00")]  // correct
```

Use the [time span form](#time-spans-in-attributes). The value must be longer than zero, in whole milliseconds. If you lower the severity, the trigger uses the threshold of the store. See [Misfires](../triggers/misfires.md#allow-a-run-to-be-late).

## QZ1001: class cannot be a declared job {#qz1001-declaredjobtypenotschedulable}

> 'SendReport' carries [QuartzJob] but …, so no registration can be generated for it

The class must implement `IJob`. It cannot be abstract, generic, a `private` nested class or a `file` class. Change it, or remove `[QuartzJob]`.

## QZ1002: two declarations with one name {#qz1002-duplicatedeclaredidentity}

> More than one declared job resolves to the key 'reports.send'; give one of them a different Name or Group

The second would replace the first. Set `Name` or `Group` on one of the attributes. The same name in two different schedulers is fine.

## QZ1003: trigger without a job {#qz1003-crontriggerwithoutquartzjob}

> 'SendReport' carries [CronTrigger] without [QuartzJob], so the schedule declares a trigger for a job that is never registered

Add `[QuartzJob]` to the class:

```csharp
[QuartzJob]
[CronTrigger("0 0 7 * * ?")]
public sealed class SendReport : IJob
```

## QZ1004: registration has another name {#qz1004-declaredjobsregistrationrenamed}

> AddDeclaredJobs() in this assembly resolves to 'MyApp.Jobs''s declared jobs, which are visible through InternalsVisibleTo; call AddDeclaredJobsFromMyApp\_Worker() for this assembly's own

Two projects declare jobs, and one can see the internals of the other. In that project, `AddDeclaredJobs()` means the other project's jobs. Call each by its full name (4.3 and later):

```csharp
q.AddDeclaredJobsFromMyApp_Jobs();
q.AddDeclaredJobsFromMyApp_Worker();
```

The hint stays after that. Turn it off in `.editorconfig`. See [Declare jobs with attributes](../jobs/attributes.md).

## QZ1005: configuration key cannot be read {#qz1005-configurationkeywithoutconfiguration}

> 'SendReport' declares a schedule read from the configuration key 'Schedules:Report', but Microsoft.Extensions.Configuration.IConfiguration is not referenced here, so the key could never be read; …

Reference the package `Microsoft.Extensions.Configuration.Abstractions`, or remove `ConfigurationKey`. `Quartz` normally brings the package along, so look for an `ExcludeAssets` on its reference.

## What is not checked

- Recurrence rules
- Time zone ids, because the server can know other zones than the build machine
- Values from configuration

The first two throw when the trigger is created.

## Next

- [Declare jobs with attributes](../jobs/attributes.md)
- [Cron expressions](cron.md)
- [Log events](log-events.md)
